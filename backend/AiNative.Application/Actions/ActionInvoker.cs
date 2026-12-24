using System.Collections.Concurrent;
using System.Text.Json;
using AiNative.Application.Abstractions;
using AiNative.Application.Access;
using AiNative.Application.Common;
using AiNative.Application.Modules;
using AiNative.Application.Realtime;
using AiNative.Application.Tenancy;
using AiNative.Application.Workflows;
using AiNative.Domain.Common;
using AiNative.Domain.Governance;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AiNative.Application.Actions;

public enum ActionInvocationStatus
{
    Succeeded = 0,
    PendingApproval = 1,
    Failed = 2,
    Forbidden = 3,
    NotFound = 4,
    InvalidInput = 5,

    /// <summary>
    /// 对话里的高风险动作：参数已检查，等成员本人确认后才执行。
    /// </summary>
    NeedsConfirmation = 6,
}

/// <param name="Input">等成员确认时：检查过的参数（补上默认值、去掉不认识的字段），给成员看的和确认后执行的都是这一份。</param>
public sealed record ActionInvocationResult(
    ActionInvocationStatus Status,
    JsonElement? Output = null,
    string? Error = null,
    Guid? ApprovalId = null,
    JsonElement? Input = null)
{
    public bool IsSuccess => Status == ActionInvocationStatus.Succeeded;

    /// <summary>
    /// 读写过限制访问的内容时，看参数、输出和错误还需要的权限。把它们存下来给别人看的调用方要一起存。
    /// </summary>
    public IReadOnlyCollection<string> RestrictedTo { get; init; } = [];
}

public sealed record ActionInvocationOptions
{
    public Guid? RunId { get; init; }

    public Guid? WorkItemId { get; init; }

    /// <summary>
    /// 由工作流步骤发起时的运行 ID：需要审批时记在审批单上，结论出来后恢复该运行；
    /// 审批通过后执行时据此恢复工作流作用域。
    /// </summary>
    public Guid? WorkflowRunId { get; init; }

    /// <summary>
    /// 发起方给出的理由，进入审批单。
    /// </summary>
    public string? Rationale { get; init; }

    /// <summary>
    /// 审批通过后的执行：不再二次进入审批。
    /// </summary>
    public Guid? ApprovedBy { get; init; }

    /// <summary>
    /// 调用方额外要求审批的动作键（例如智能体自身配置的审批清单）。
    /// </summary>
    public IReadOnlyCollection<string> ExtraApprovalRequired { get; init; } = [];

    /// <summary>
    /// 由模型代成员发起（对话）。模型用的是成员的权限，却分不清成员的要求和它读到的文档、备注、外部系统内容里藏的要求，
    /// 所以高风险动作（和智能体要审批的是同一批）不直接执行，返回 <see cref="ActionInvocationStatus.NeedsConfirmation"/>。
    /// </summary>
    public bool ByModelForMember { get; init; }

    /// <summary>
    /// 发起方的运行已经读写过的限制访问的内容：理由和参数是据此写出来的，审批单要带上同样的限制。
    /// </summary>
    public IReadOnlyCollection<string> RestrictedTo { get; init; } = [];
}

public interface IActionInvoker
{
    /// <summary>
    /// 全部动作：内置动作加上当前租户的动态动作（外部工具），不按权限过滤。
    /// </summary>
    Task<IReadOnlyList<IPlatformAction>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<IPlatformAction?> FindAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// 当前身份可用的动作：所属模块已启用，且拥有所需权限。
    /// </summary>
    Task<IReadOnlyList<IPlatformAction>> GetAvailableAsync(CancellationToken cancellationToken = default);

    JsonElement GetInputSchema(IPlatformAction action);

    /// <summary>
    /// 执行之前先看参数涉及哪些限制访问的内容。调用方要在执行前就把参数记下来时用。
    /// </summary>
    Task<IReadOnlyCollection<string>> GetInputRestrictionsAsync(string key, JsonElement input, CancellationToken cancellationToken = default);

    Task<ActionInvocationResult> InvokeAsync(
        string key,
        JsonElement input,
        ActionInvocationOptions options,
        CancellationToken cancellationToken = default);
}

internal sealed class ActionInvoker(
    IEnumerable<IPlatformAction> actions,
    IEnumerable<IDynamicActionSource> dynamicSources,
    IServiceProvider services,
    ITenantContext tenant,
    IModuleAccess modules,
    IAppDbContext db,
    IChangeFeed changes,
    WorkflowExecutionScope workflowScope,
    RestrictedAccess restricted,
    ILogger<ActionInvoker> logger) : IActionInvoker
{
    private static readonly ConcurrentDictionary<Type, JsonElement> SchemaCache = new();

    private readonly IReadOnlyList<IPlatformAction> _actions = [.. actions.OrderBy(a => a.Key, StringComparer.Ordinal)];

    private readonly IReadOnlyList<IDynamicActionSource> _sources = [.. dynamicSources];

    public async Task<IReadOnlyList<IPlatformAction>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        if (_sources.Count == 0)
        {
            return _actions;
        }

        var all = new List<IPlatformAction>(_actions);
        foreach (var source in _sources)
        {
            all.AddRange(await source.GetActionsAsync(cancellationToken).ConfigureAwait(false));
        }

        return all;
    }

    public async Task<IPlatformAction?> FindAsync(string key, CancellationToken cancellationToken = default)
    {
        foreach (var source in _sources)
        {
            if (source.Owns(key))
            {
                return await source.FindAsync(key, cancellationToken).ConfigureAwait(false);
            }
        }

        return _actions.FirstOrDefault(a => a.Key == key);
    }

    public async Task<IReadOnlyList<IPlatformAction>> GetAvailableAsync(CancellationToken cancellationToken = default)
    {
        var enabled = await modules.GetEnabledAsync(cancellationToken).ConfigureAwait(false);
        var available = _actions.Where(a => enabled.Contains(a.ModuleKey) && tenant.Can(a.RequiredFeature)).ToList();
        foreach (var source in _sources.Where(s => enabled.Contains(s.ModuleKey)))
        {
            var dynamicActions = await source.GetActionsAsync(cancellationToken).ConfigureAwait(false);
            available.AddRange(dynamicActions.Where(a => tenant.Can(a.RequiredFeature)));
        }

        return available;
    }

    public JsonElement GetInputSchema(IPlatformAction action)
        => action is IDynamicPlatformAction dynamic
            ? dynamic.InputSchema
            : SchemaCache.GetOrAdd(action.InputType, static type => AIJsonUtilities.CreateJsonSchema(type, serializerOptions: PlatformJson.Options));

    public async Task<IReadOnlyCollection<string>> GetInputRestrictionsAsync(string key, JsonElement input, CancellationToken cancellationToken = default)
    {
        if (_actions.FirstOrDefault(a => a.Key == key) is IRestrictableAction action)
        {
            await action.TouchAsync(input, cancellationToken).ConfigureAwait(false);
        }

        return restricted.Touched;
    }

    public async Task<ActionInvocationResult> InvokeAsync(
        string key,
        JsonElement input,
        ActionInvocationOptions options,
        CancellationToken cancellationToken = default)
    {
        var action = await FindAsync(key, cancellationToken).ConfigureAwait(false);
        if (action is null || !await modules.IsEnabledAsync(action.ModuleKey, cancellationToken).ConfigureAwait(false))
        {
            return new ActionInvocationResult(ActionInvocationStatus.NotFound, Error: $"动作 {key} 不存在或所属模块未启用。");
        }

        using var span = Telemetry.StartAction(action.Key);
        try
        {
            restricted.Inherit(options.RestrictedTo);
            var result = await InvokeAsync(action, input, options, cancellationToken).ConfigureAwait(false) with { RestrictedTo = restricted.Touched };
            span?.SetTag("ainative.action.status", result.Status.ToString());
            if (result.Status is not (ActionInvocationStatus.Succeeded or ActionInvocationStatus.PendingApproval or ActionInvocationStatus.NeedsConfirmation))
            {
                span.Fail(result.Status.ToString());
            }

            return result;
        }
        catch (Exception ex)
        {
            span.Fail(ex.GetType().Name);
            throw;
        }
    }

    private async Task<ActionInvocationResult> InvokeAsync(IPlatformAction action, JsonElement input, ActionInvocationOptions options, CancellationToken cancellationToken)
    {
        if (!tenant.Can(action.RequiredFeature))
        {
            return new ActionInvocationResult(ActionInvocationStatus.Forbidden, Error: $"缺少权限 {action.RequiredFeature}。");
        }

        object? typedInput;
        try
        {
            typedInput = input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? JsonSerializer.Deserialize("{}", action.InputType, PlatformJson.Options)
                : input.Deserialize(action.InputType, PlatformJson.Options);
        }
        catch (JsonException ex)
        {
            return new ActionInvocationResult(ActionInvocationStatus.InvalidInput, Error: $"输入不合法：{ex.Message}");
        }

        if (typedInput is null)
        {
            return new ActionInvocationResult(ActionInvocationStatus.InvalidInput, Error: "输入不能为空。");
        }

        var validationError = await ValidateAsync(action.InputType, typedInput, cancellationToken).ConfigureAwait(false);
        if (validationError is not null)
        {
            return new ActionInvocationResult(ActionInvocationStatus.InvalidInput, Error: validationError);
        }

        if (options.ByModelForMember && action.ApprovalPolicy == ApprovalPolicy.RequiredForAgents)
        {
            return new ActionInvocationResult(
                ActionInvocationStatus.NeedsConfirmation,
                Input: JsonSerializer.SerializeToElement(typedInput, action.InputType, PlatformJson.Options));
        }

        if (options.ApprovedBy is null && RequiresApproval(action, options))
        {
            await GetInputRestrictionsAsync(action.Key, input, cancellationToken).ConfigureAwait(false);
            var approval = new Approval
            {
                ActionKey = action.Key,
                InputJson = JsonSerializer.Serialize(typedInput, action.InputType, PlatformJson.Options),
                Rationale = options.Rationale,
                RequestedBy = tenant.Actor,
                RunId = options.RunId,
                WorkItemId = options.WorkItemId,
                WorkflowRunId = options.WorkflowRunId,
                RestrictedTo = restricted.Carried,
            };
            db.Approvals.Add(approval);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            changes.Publish(RealtimeEntities.Approval, approval.Id, RealtimeChangeKind.Created);
            return new ActionInvocationResult(ActionInvocationStatus.PendingApproval, ApprovalId: approval.Id);
        }

        // 审批通过后执行的工作流动作不在执行器的作用域里：恢复"正在执行该运行"的标记，
        // 动作引发的事件才能照常防止工作流触发自己、累计触发层数。
        if (options.WorkflowRunId is { } workflowRunId && workflowScope.RunId != workflowRunId)
        {
            var run = await db.WorkflowRuns.AsNoTracking()
                .Where(r => r.Id == workflowRunId)
                .Select(r => new { r.WorkflowId, r.Depth })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (run is not null)
            {
                workflowScope.Enter(workflowRunId, run.WorkflowId, run.Depth);
            }
        }

        try
        {
            var context = new ActionContext(tenant.Actor, options.RunId, WorkItemId: options.WorkItemId);
            var output = await action.ExecuteAsync(typedInput, context, cancellationToken).ConfigureAwait(false);
            return new ActionInvocationResult(ActionInvocationStatus.Succeeded, PlatformJson.ToElement(output));
        }
        catch (ValidationFailedException ex)
        {
            return new ActionInvocationResult(ActionInvocationStatus.InvalidInput, Error: FormatErrors(ex.Errors));
        }
        catch (ForbiddenException ex)
        {
            return new ActionInvocationResult(ActionInvocationStatus.Forbidden, Error: ex.Message);
        }
        catch (NotFoundException ex)
        {
            return new ActionInvocationResult(ActionInvocationStatus.NotFound, Error: ex.Message);
        }
        catch (Exception ex) when (ex is AppException or DomainException)
        {
            logger.LogInformation("Action {ActionKey} rejected: {Message}", action.Key, ex.Message);
            return new ActionInvocationResult(ActionInvocationStatus.Failed, Error: ex.Message);
        }
    }

    private bool RequiresApproval(IPlatformAction action, ActionInvocationOptions options)
    {
        if (!tenant.Actor.IsAgent)
        {
            return false;
        }

        return action.ApprovalPolicy == ApprovalPolicy.RequiredForAgents
               || options.ExtraApprovalRequired.Contains(action.Key, StringComparer.Ordinal);
    }

    private async Task<string?> ValidateAsync(Type inputType, object input, CancellationToken cancellationToken)
    {
        var validatorType = typeof(IValidator<>).MakeGenericType(inputType);
        if (services.GetService(validatorType) is not IValidator validator)
        {
            return null;
        }

        var context = new ValidationContext<object>(input);
        var result = await validator.ValidateAsync(context, cancellationToken).ConfigureAwait(false);
        return result.IsValid ? null : string.Join("；", result.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}"));
    }

    private static string FormatErrors(IReadOnlyDictionary<string, string[]> errors)
        => string.Join("；", errors.Select(kv => $"{kv.Key}: {string.Join("，", kv.Value)}"));
}
