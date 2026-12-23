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
/// 网关交给上层的客户端：一个模型加上它的备用模型（可以没有）。前一个出错就把同一个请求交给下一个；
/// 已经交出去内容的回复不会换，否则内容会重复。全部失败时抛出第一个错误。
/// </summary>
/// <param name="candidates">按顺序排列，第一个是主模型。</param>
/// <param name="patience">后面还有别的模型时，多久没有任何回应就换下一个；0 为一直等。</param>
internal sealed class GatewayChatClient(IReadOnlyList<ModelCandidate> candidates, ModelRests rests, TimeSpan patience, ILogger logger) : IChatClient
{
    // 推理内容带有原模型的签名，别的模型会拒绝，所以记下是谁写的。
    private const string ReasoningByKey = "reasoningBy";

    internal IEnumerable<ModelSelection> Targets => candidates.Select(c => c.Target);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => AnswerAsync(messages, options, whole: true, cancellationToken).ToChatResponseAsync(cancellationToken);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => AnswerAsync(messages, options, whole: false, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : candidates[0].Client.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        // 各个客户端由网关缓存并共用。
    }

    /// <param name="whole">整段回复完成才交出去，这样中途断掉也还能换下一个。</param>
    private async IAsyncEnumerable<ChatResponseUpdate> AnswerAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options,
        bool whole,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        List<ChatMessage> history = [.. messages];
        ExceptionDispatchInfo? firstError = null;
        var order = candidates.OrderBy(c => rests.Contains(c.Target)).ToList();
        foreach (var candidate in order)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (candidate != order[^1] && patience > TimeSpan.Zero)
            {
                limit.CancelAfter(patience);
            }

            // 出现内容之前的更新先留着：流刚打开就断掉时还能换下一个，调用方不会看到两次开头。
            var held = new List<ChatResponseUpdate>();
            var started = false;
            var finished = false;
            var failed = false;
            IAsyncEnumerator<ChatResponseUpdate>? updates = null;
            try
            {
                while (true)
                {
                    bool more;
                    try
                    {
                        updates ??= candidate.Client.GetStreamingResponseAsync(HistoryFor(candidate, history), OptionsFor(candidate, options), limit.Token)
                            .GetAsyncEnumerator(limit.Token);
                        more = await updates.MoveNextAsync().ConfigureAwait(false);
                        if (!more && !finished && !started)
                        {
                            // 有的服务在流里报错，或干脆不按流式回答：连接正常结束，却没有完整的回复。
                            cancellationToken.ThrowIfCancellationRequested();
                            throw new IOException($"模型 {candidate.Target.Provider}/{candidate.Target.Model} 的回复不完整。");
                        }
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        // 调用方没有取消，那就是等不到回应。
                        var error = ex is OperationCanceledException
                            ? new TimeoutException($"模型 {candidate.Target.Provider}/{candidate.Target.Model} 没有及时回应。", ex)
                            : ex;
                        Failed(candidate, error);
                        if (started)
                        {
                            ExceptionDispatchInfo.Throw(error);
                        }

                        firstError ??= ExceptionDispatchInfo.Capture(error);
                        failed = true;
                        break;
                    }

                    if (more)
                    {
                        limit.CancelAfter(Timeout.InfiniteTimeSpan);
                        finished |= updates.Current.FinishReason is not null;
                        SignReasoning(candidate, updates.Current.Contents);
                        held.Add(updates.Current);
                        if (whole || (!started && !HasContent(updates.Current)))
                        {
                            continue;
                        }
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
            }
            finally
            {
                if (updates is not null)
                {
                    await updates.DisposeAsync().ConfigureAwait(false);
                }
            }

            if (!failed)
            {
                if (!finished)
                {
                    logger.LogWarning("The answer of model {Provider}/{Model} ended without a finish reason and may be cut off.", candidate.Target.Provider, candidate.Target.Model);
                }

                // 单独放在最后一次更新里：带消息编号的更新，附加内容会归到消息上并随对话保存，而不是归到整个回复上。
                yield return new ChatResponseUpdate { AdditionalProperties = new() { [ModelAnswers.ServedByKey] = candidate.Target } };
                yield break;
            }
        }

        firstError!.Throw();
    }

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

        // 没有记号的是开始做记号之前保存的，按主模型写的算。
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
