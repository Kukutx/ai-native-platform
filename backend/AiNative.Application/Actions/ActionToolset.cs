using System.Text.Json;
using AiNative.Application.Common;
using AiNative.Application.Tenancy;
using AiNative.Domain.Common;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace AiNative.Application.Actions;

/// <summary>
/// 把当前身份可用的平台动作转换成模型工具，并负责执行模型发起的工具调用。
/// 工具名只能包含字母、数字、下划线和连字符，因此 "tasks.create" 映射为 "tasks_create"。
/// </summary>
public sealed class ActionToolset
{
    private readonly Dictionary<string, IPlatformAction> _byToolName;

    private ActionToolset(IReadOnlyList<IPlatformAction> actions, IActionInvoker invoker)
    {
        _byToolName = actions.ToDictionary(a => ToToolName(a.Key), StringComparer.Ordinal);
        Tools = [.. actions.Select(a => (AITool)AIFunctionFactory.CreateDeclaration(ToToolName(a.Key), a.Description, invoker.GetInputSchema(a)))];
    }

    public IList<AITool> Tools { get; }

    public static async Task<ActionToolset> CreateAsync(IActionInvoker invoker, CancellationToken cancellationToken)
        => new(await invoker.GetAvailableAsync(cancellationToken).ConfigureAwait(false), invoker);

    public static string ToToolName(string actionKey) => actionKey.Replace('.', '_');

    public IPlatformAction? Resolve(string toolName) => _byToolName.GetValueOrDefault(toolName);

    /// <summary>
    /// 在独立作用域中以给定身份执行一次工具调用。
    /// </summary>
    public static Task<ActionInvocationResult> InvokeAsync(
        ITenantScopeFactory scopes,
        Guid tenantId,
        Actor actor,
        IEnumerable<string> features,
        string actionKey,
        IDictionary<string, object?>? arguments,
        ActionInvocationOptions options,
        CancellationToken cancellationToken)
    {
        var input = arguments is null
            ? JsonSerializer.SerializeToElement(new { })
            : JsonSerializer.SerializeToElement(arguments, AIJsonUtilities.DefaultOptions);
        return scopes.RunAsync(tenantId, actor, features, services =>
            services.GetRequiredService<IActionInvoker>().InvokeAsync(actionKey, input, options, cancellationToken));
    }

    /// <summary>
    /// 工具调用的参数涉及哪些限制访问的内容。只有声明了会涉及的动作才查。
    /// </summary>
    public static async Task<IReadOnlyCollection<string>> GetInputRestrictionsAsync(
        ITenantScopeFactory scopes,
        Guid tenantId,
        Actor actor,
        IEnumerable<string> features,
        IPlatformAction action,
        IDictionary<string, object?>? arguments,
        CancellationToken cancellationToken)
        => action is IRestrictableAction && arguments is not null
            ? await scopes.RunAsync(tenantId, actor, features, services => services.GetRequiredService<IActionInvoker>()
                .GetInputRestrictionsAsync(action.Key, JsonSerializer.SerializeToElement(arguments, AIJsonUtilities.DefaultOptions), cancellationToken)).ConfigureAwait(false)
            : [];

    /// <summary>
    /// 回传给模型的工具结果的字符数上限（约 8 千到 3 万个 token）。超过时只给开头一段并提示缩小范围，
    /// 避免一次查询把上下文撑满、费用失控。
    /// </summary>
    public const int MaxModelOutputChars = 32_000;

    /// <summary>
    /// 回传给模型的工具结果：状态 + 输出或错误，审批中的给出明确说明。结果总是合法的 JSON，超长时截断。
    /// </summary>
    public static string FormatForModel(ActionInvocationResult result)
    {
        var formatted = Format(result);

        // 等确认的参数是模型自己写的，长度有限；截断后就没有完整的参数可以给成员看、可以执行。
        if (formatted.Length <= MaxModelOutputChars || result.Status == ActionInvocationStatus.NeedsConfirmation)
        {
            return formatted;
        }

        // 预览放进字符串后引号等会被转义、变长，按实际长度收缩到上限以内。
        var status = StatusName(result.Status);
        var cut = MaxModelOutputChars;
        while (true)
        {
            if (cut > 0 && char.IsHighSurrogate(formatted[cut - 1]))
            {
                cut--;
            }

            var text = PlatformJson.Serialize(new
            {
                status,
                truncated = true,
                preview = formatted[..cut],
                message = $"结果有 {formatted.Length} 个字符，超过上限，只给出了开头 {cut} 个字符。需要完整信息时请缩小范围（加筛选条件、减小每页条数或分页查询）后再调用。",
            });
            if (text.Length <= MaxModelOutputChars || cut == 0)
            {
                return text;
            }

            cut = Math.Max(0, cut - (text.Length - MaxModelOutputChars) - 16);
        }
    }

    /// <summary>
    /// 工具结果里的状态名，与接口里枚举的序列化一致（snake_case），对话界面按同一套值显示。
    /// </summary>
    public static string StatusName(ActionInvocationStatus status) => status switch
    {
        ActionInvocationStatus.Succeeded => "succeeded",
        ActionInvocationStatus.PendingApproval => "pending_approval",
        ActionInvocationStatus.Failed => "failed",
        ActionInvocationStatus.Forbidden => "forbidden",
        ActionInvocationStatus.NotFound => "not_found",
        ActionInvocationStatus.InvalidInput => "invalid_input",
        ActionInvocationStatus.NeedsConfirmation => "needs_confirmation",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    private static string Format(ActionInvocationResult result) => result.Status switch
    {
        ActionInvocationStatus.Succeeded => PlatformJson.Serialize(new { status = StatusName(result.Status), output = result.Output }),
        ActionInvocationStatus.PendingApproval => PlatformJson.Serialize(new
        {
            status = StatusName(result.Status),
            approvalId = result.ApprovalId,
            message = "该操作需要人工审批，已提交审批单。不要重复提交；审批结果出来后你会被唤醒。",
        }),
        ActionInvocationStatus.NeedsConfirmation => PlatformJson.Serialize(new
        {
            status = StatusName(result.Status),
            input = result.Input,
            message = "还没有执行：这个操作要对方本人确认。对话里已经出现确认卡片，请对方核对参数后点「执行」，不要重复调用，也不要说已经完成。对方没有点就继续发消息的话，这次视为没有执行。",
        }),
        _ => PlatformJson.Serialize(new { status = StatusName(result.Status), error = result.Error }),
    };
}
