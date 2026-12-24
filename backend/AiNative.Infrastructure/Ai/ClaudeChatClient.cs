using System.Globalization;
using System.Text.RegularExpressions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.AI;

namespace AiNative.Infrastructure.Ai;

/// <summary>
/// 给 Claude 的请求加上两项设置（其他服务商的 Anthropic 兼容接口不一定认识，只对名为 claude-… 的模型使用，网关加的前缀不算）：
/// <list type="bullet">
/// <item>提示缓存：带工具的请求（对话、智能体）会接着发下一步，前面相同的部分按缓存价计费、响应也更快。
/// 只发一次的请求（工作流里的模型步骤）没有下一步可用，写缓存反而多收费，所以不开。</item>
/// <item>前文变了就丢掉之前的推理：推理内容和它前面的全部内容绑定。正常的改动（确认高风险操作后写回结果、
/// 换了智能体的岗位说明或权限、去掉太早的历史）会让它们对不上，默认整个请求都被拒绝，对话就再也接不下去。</item>
/// </list>
/// </summary>
internal sealed partial class ClaudeChatClient(IChatClient inner, string model) : DelegatingChatClient(inner)
{
    private const int DefaultMaxOutputTokens = 16_000;

    public static bool IsClaude(string model) => ClaudeName().IsMatch(model);

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => base.GetResponseAsync(Prepare(messages, options), Prepare(options), cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(Prepare(messages, options), Prepare(options), cancellationToken);

    private static bool Continues(ChatOptions? options) => options?.Tools is { Count: > 0 };

    /// <summary>
    /// 在系统提示词末尾也留一个缓存点：工具和系统提示词在不同对话、不同轮次之间相同，历史变了也还能用上。
    /// </summary>
    private static IEnumerable<ChatMessage> Prepare(IEnumerable<ChatMessage> messages, ChatOptions? options)
        => Continues(options)
            ? messages.Select((message, i) => i == 0 && message.Role == ChatRole.System && message.Text.Length > 0
                ? new ChatMessage(ChatRole.System, [new TextContent(message.Text).WithCacheControl(new Anthropic.Models.Messages.CacheControlEphemeral())])
                : message)
            : messages;

    private ChatOptions Prepare(ChatOptions? options)
    {
        var prepared = options?.Clone() ?? new ChatOptions();
        var request = new MessageCreateParams
        {
            Model = model,
            MaxTokens = prepared.MaxOutputTokens ?? DefaultMaxOutputTokens,
            Messages = [],
        };
        if (Continues(options))
        {
            request = request with { CacheControl = new BetaCacheControlEphemeral() };
        }

        if (BindsReasoning(model))
        {
            request = request with
            {
                Thinking = new BetaThinkingConfigAdaptive
                {
                    BlockBinding = new BetaThinkingBlockBinding { PrefixMismatchBehavior = BetaThinkingPrefixMismatchBehavior.DropBlock },
                },
                Betas = [AnthropicBeta.ThinkingBindingControls2026_08_01],
            };
        }

        prepared.RawRepresentationFactory = _ => request;
        return prepared;
    }

    /// <summary>
    /// 从第 5 代起自适应思考默认开启，并检查推理和前文是否对得上；更早的模型有的不接受自适应思考。
    /// </summary>
    private static bool BindsReasoning(string model)
        => ClaudeName().Match(model) is { Groups: [_, { Success: true }] } match && int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) >= 5;

    // 可以带网关的前缀，例如 anthropic/claude-opus-5-6、us.anthropic.claude-opus-5-6；第一组是第几代（旧的命名没有）。
    [GeneratedRegex("(?:^|[./])claude-(?:[a-z]+-([0-9]{1,3})(?![0-9]))?", RegexOptions.IgnoreCase)]
    private static partial Regex ClaudeName();
}
