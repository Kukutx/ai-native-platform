using AiNative.Application.Abstractions;
using AiNative.Application.Access;
using AiNative.Application.Actions;
using AiNative.Application.Common;
using AiNative.Application.Realtime;
using AiNative.Application.Tenancy;
using AiNative.Contracts.Chat;
using AiNative.Domain.Chat;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AiNative.Application.Chat;

/// <summary>
/// 只在对话里出现的工具调用状态，其余状态见 <see cref="ActionToolset.StatusName"/>。
/// </summary>
internal static class ToolCallStatus
{
    public const string NeedsConfirmation = "needs_confirmation";
    public const string Expired = "expired";
    public const string Declined = "declined";
    public const string Unknown = "unknown";
}

/// <summary>
/// 成员对自己对话里一次等待确认的高风险动作作出答复。只有最后一轮里还在等待的调用可以确认：继续发消息后旧的就作废。
/// 不走统一事务：先落定答复再执行，执行中断时不会重复执行。
/// </summary>
[RequireFeature(Features.Chat.Use)]
public sealed record ConfirmToolCallCommand(Guid ConversationId, Guid MessageId, string CallId, bool Approve) : IRequest<ToolCallDto>;

internal sealed class ConfirmToolCallHandler(
    IAppDbContext db,
    ITenantContext tenant,
    ITenantScopeFactory scopes,
    IActionInvoker actions,
    IChangeFeed changes,
    IDistributedLock locks,
    ILogger<ConfirmToolCallHandler> logger) : IRequestHandler<ConfirmToolCallCommand, ToolCallDto>
{
    public async Task<ToolCallDto> HandleAsync(ConfirmToolCallCommand request, CancellationToken cancellationToken)
    {
        var userId = tenant.Actor is { IsUser: true, Id: { } id } ? id : throw new ForbiddenException("只有成员可以使用对话。");
        if (!await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.UserId == userId, cancellationToken).ConfigureAwait(false))
        {
            throw new NotFoundException("conversation", request.ConversationId);
        }

        // 和对话的一轮用同一把锁：确认期间不会有新消息让它作废，两次点击也只有一次能执行。
        await using var turn = await locks.TryAcquireAsync(ChatTurnRunner.LockKey(request.ConversationId), cancellationToken).ConfigureAwait(false)
                               ?? throw new ConflictException("conversation.busy", "这段对话还在处理中，请稍后再试。");

        // 拿到锁以后再读：刚结束的一轮可能记下了新接触到的限制访问的内容。
        var conversation = await db.Conversations.FirstOrDefaultAsync(c => c.Id == request.ConversationId, cancellationToken).ConfigureAwait(false)
                           ?? throw new NotFoundException("conversation", request.ConversationId);

        var lastUserSeq = await db.ConversationMessages.Where(m => m.ConversationId == conversation.Id && m.Role == ChatRole.User.Value)
            .MaxAsync(m => (int?)m.Seq, cancellationToken).ConfigureAwait(false) ?? -1;
        var rows = await db.ConversationMessages.Where(m => m.ConversationId == conversation.Id && m.Seq > lastUserSeq).OrderBy(m => m.Seq)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var caller = rows.FirstOrDefault(r => r.Id == request.MessageId);
        var call = caller is null ? null : ChatMapping.Deserialize(caller)?.Contents.OfType<FunctionCallContent>().FirstOrDefault(c => c.CallId == request.CallId);
        if (call is null || ChatMapping.FindResult(rows, caller!, request.CallId) is not { } found)
        {
            throw new ConflictException("tool_call.expired", "对话已经继续，这个操作没有执行。还需要的话，让助手重新提交。");
        }

        var pending = ChatMapping.ResultElement(found.Result.Result);
        if (ChatMapping.StatusOf(pending) != ToolCallStatus.NeedsConfirmation)
        {
            throw new ConflictException("tool_call.already_decided", "这个操作已经处理过。");
        }

        // 执行的就是卡片上显示的这份参数，不再回头读模型写的原文。
        var input = pending.GetProperty("input");
        var position = found.Message.Contents.IndexOf(found.Result);
        var toolset = await ActionToolset.CreateAsync(actions, cancellationToken).ConfigureAwait(false);
        var actionKey = toolset.Resolve(call.Name)?.Key;
        if (!request.Approve)
        {
            return await RecordAsync(PlatformJson.Serialize(new { status = ToolCallStatus.Declined, message = "对方选择不执行。" })).ConfigureAwait(false);
        }

        // 先记下“已确认、结果未知”再执行：进程在执行途中退出时，界面和模型看到的是需要核实，而不是可以再点一次。
        await RecordAsync(PlatformJson.Serialize(new { status = ToolCallStatus.Unknown, error = "已确认，但执行结果没有写回。先核实有没有生效，不要直接重做。" })).ConfigureAwait(false);

        // 答复已经落定，之后不再响应请求取消：客户端断开也要执行完并写回结果。
        cancellationToken = CancellationToken.None;
        ActionInvocationResult result;
        try
        {
            result = actionKey is null
                ? new ActionInvocationResult(ActionInvocationStatus.NotFound, Error: $"没有名为 {call.Name} 的工具，或者已经没有权限使用它。")
                : await scopes.RunAsync(tenant.TenantId, tenant.Actor, tenant.Features, services =>
                    services.GetRequiredService<IActionInvoker>().InvokeAsync(actionKey, input, new ActionInvocationOptions { RestrictedTo = conversation.RestrictedTo }, cancellationToken)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Confirmed action {ActionKey} crashed in conversation {ConversationId}", actionKey, conversation.Id);
            result = new ActionInvocationResult(ActionInvocationStatus.Failed, Error: "执行出错，请先核实有没有生效。");
        }

        conversation.RestrictedTo = RestrictedAccess.Union(conversation.RestrictedTo, result.RestrictedTo);
        return await RecordAsync(ActionToolset.FormatForModel(result)).ConfigureAwait(false);

        async Task<ToolCallDto> RecordAsync(string resultJson)
        {
            found.Message.Contents[position] = new FunctionResultContent(request.CallId, resultJson);
            found.Row.ContentJson = ChatMapping.Serialize(found.Message);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            changes.Publish(RealtimeEntities.Conversation, conversation.Id, RealtimeChangeKind.Updated);
            var element = PlatformJson.Parse(resultJson);
            return new ToolCallDto(request.CallId, actionKey ?? call.Name, input, element, ChatMapping.StatusOf(element));
        }
    }
}
