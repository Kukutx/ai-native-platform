using System.ClientModel;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using AiNative.Application.Ai;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AiNative.Infrastructure.Ai;

internal sealed record ModelCandidate(ModelSelection Target, IChatClient Client);

/// <summary>
/// 刚出过故障的模型先歇一会儿：这段时间里排到最后，免得每次请求都先等它失败。
/// </summary>
internal sealed class ModelRests(TimeSpan duration, TimeProvider clock)
{
    private readonly ConcurrentDictionary<ModelSelection, DateTimeOffset> _until = new();

    public void Start(ModelSelection target) => _until[target] = clock.GetUtcNow() + duration;

    public bool Contains(ModelSelection target) => _until.TryGetValue(target, out var until) && until > clock.GetUtcNow();
}

/// <summary>
/// 一个模型加上它的备用模型。前一个出错就把同一个请求交给下一个；已经开始输出内容的回复不会换，否则内容会重复。
/// 全部失败时抛出第一个错误。
/// </summary>
/// <param name="candidates">按顺序排列，第一个是主模型。</param>
internal sealed class FallbackChatClient(IReadOnlyList<ModelCandidate> candidates, ModelRests rests, ILogger logger) : IChatClient
{
    // 推理内容带有原模型的签名，别的模型会拒绝，所以记下是谁写的。
    private const string ReasoningByKey = "reasoningBy";

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        List<ChatMessage> history = [.. messages];
        ExceptionDispatchInfo? firstError = null;
        foreach (var candidate in InOrder())
        {
            try
            {
                var response = await candidate.Client.GetResponseAsync(HistoryFor(candidate, history), OptionsFor(candidate, options), cancellationToken).ConfigureAwait(false);
                (response.AdditionalProperties ??= [])[ModelAnswers.ServedByKey] = candidate.Target;
                SignReasoning(candidate, response.Messages.SelectMany(m => m.Contents));
                return response;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Failed(candidate, ex);
                firstError ??= ExceptionDispatchInfo.Capture(ex);
            }
        }

        firstError!.Throw();
        throw new InvalidOperationException("Unreachable.");
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        List<ChatMessage> history = [.. messages];
        ExceptionDispatchInfo? firstError = null;
        foreach (var candidate in InOrder())
        {
            // 内容出现之前的更新先留着：流刚打开就断掉时还能换下一个，调用方不会看到两次开头。
            var held = new List<ChatResponseUpdate>();
            var started = false;
            var failed = false;
            await using var updates = candidate.Client.GetStreamingResponseAsync(HistoryFor(candidate, history), OptionsFor(candidate, options), cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                bool more;
                try
                {
                    more = await updates.MoveNextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    Failed(candidate, ex);
                    if (started)
                    {
                        throw;
                    }

                    firstError ??= ExceptionDispatchInfo.Capture(ex);
                    failed = true;
                    break;
                }

                if (more)
                {
                    var update = updates.Current;
                    (update.AdditionalProperties ??= [])[ModelAnswers.ServedByKey] = candidate.Target;
                    SignReasoning(candidate, update.Contents);
                    if (!started && !HasContent(update))
                    {
                        held.Add(update);
                        continue;
                    }

                    held.Add(update);
                }

                started = true;
                foreach (var ready in held)
                {
                    yield return ready;
                }

                held.Clear();
                if (!more)
                {
                    break;
                }
            }

            if (!failed)
            {
                yield break;
            }
        }

        firstError!.Throw();
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : candidates[0].Client.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        // 各个客户端由网关缓存并共用。
    }

    private IEnumerable<ModelCandidate> InOrder() => candidates.OrderBy(c => rests.Contains(c.Target)).ToList();

    private void Failed(ModelCandidate candidate, Exception exception)
    {
        // 请求本身被拒绝（例如太长）不代表模型不可用：这一次交给下一个，之后的请求照常先用它。
        var status = StatusOf(exception);
        if (status is not (400 or 413 or 422))
        {
            rests.Start(candidate.Target);
        }

        logger.LogWarning(exception, "Model {Provider}/{Model} failed (status {Status}).", candidate.Target.Provider, candidate.Target.Model, status);
    }

    private static int? StatusOf(Exception exception) => exception switch
    {
        AnthropicApiException api => (int)api.StatusCode,
        ClientResultException result => result.Status,
        HttpRequestException { StatusCode: { } code } => (int)code,
        _ => null,
    };

    private static ChatOptions? OptionsFor(ModelCandidate candidate, ChatOptions? options)
    {
        if (options is null)
        {
            return null;
        }

        options = options.Clone();
        options.ModelId = candidate.Target.Model;
        return options;
    }

    private List<ChatMessage> HistoryFor(ModelCandidate candidate, List<ChatMessage> history)
    {
        var prepared = new List<ChatMessage>(history.Count);
        foreach (var message in history)
        {
            var own = message;
            if (message.Contents.Any(IsForeignReasoning))
            {
                own = message.Clone();
                own.Contents = [.. message.Contents.Where(c => !IsForeignReasoning(c))];
                if (own.Contents.Count == 0)
                {
                    continue;
                }
            }

            prepared.Add(own);
        }

        return prepared;

        // 没有记号的来自配置备用模型之前，按主模型写的算。
        bool IsForeignReasoning(AIContent content) => content is TextReasoningContent
            && (content.AdditionalProperties is { } properties && properties.TryGetValue(ReasoningByKey, out var by)
                ? by?.ToString() != NameOf(candidate)
                : candidate != candidates[0]);
    }

    private static void SignReasoning(ModelCandidate candidate, IEnumerable<AIContent> contents)
    {
        foreach (var reasoning in contents.OfType<TextReasoningContent>())
        {
            (reasoning.AdditionalProperties ??= [])[ReasoningByKey] = NameOf(candidate);
        }
    }

    private static string NameOf(ModelCandidate candidate) => $"{candidate.Target.Provider}/{candidate.Target.Model}";

    private static bool HasContent(ChatResponseUpdate update)
        => update.Contents.Any(c => c is not UsageContent and not TextContent { Text.Length: 0 });
}
