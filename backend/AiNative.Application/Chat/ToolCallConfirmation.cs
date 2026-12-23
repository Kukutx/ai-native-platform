using System.Text.Json;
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
public sealed record ConfirmToolCallCommand(Guid ConversationId, string CallId, bool Approve) : IRequest<ToolCallDto>;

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
        var conversation = await db.Conversations.AsNoTracking()
                               .FirstOrDefaultAsync(c => c.Id == request.ConversationId && c.UserId == userId, cancellationToken).ConfigureAwait(false)
                           ?? throw new NotFoundException("conversation", request.ConversationId);

        // 和对话的一轮用同一把锁：确认期间不会有新消息让它作废，两次点击也只有一次能执行。
        await using var turn = await locks.TryAcquireAsync(ChatTurnRunner.LockKey(conversation.Id), cancellationToken).ConfigureAwait(false)
                               ?? throw new ConflictException("conversation.busy", "这段对话还在处理中，请稍后再试。");

        var lastUserSeq = await db.ConversationMessages.Where(m => m.ConversationId == conversation.Id && m.Role == ChatRole.User.Value)
            .MaxAsync(m => (int?)m.Seq, cancellationToken).ConfigureAwait(false) ?? -1;
        var rows = await db.ConversationMessages.Where(m => m.ConversationId == conversation.Id && m.Seq > lastUserSeq).OrderBy(m => m.Seq)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var call = rows.Where(r => r.Role == ChatRole.Assistant.Value)
            .SelectMany(r => ChatMapping.Deserialize(r)?.Contents.OfType<FunctionCallContent>() ?? [])
            .FirstOrDefault(c => c.CallId == request.CallId);
        var row = rows.FirstOrDefault(r => r.Role == ChatRole.Tool.Value && FindResult(ChatMapping.Deserialize(r), request.CallId) is not null);
        if (call is null || row is null)
        {
            throw new ConflictException("tool_call.expired", "对话已经继续，这个操作没有执行。还需要的话，让助手重新提交。");
        }

        if (ChatMapping.StatusOf(ChatMapping.ResultElement(FindResult(ChatMapping.Deserialize(row), request.CallId)!.Result)) != ToolCallStatus.NeedsConfirmation)
        {
            throw new ConflictException("tool_call.already_decided", "这个操作已经处理过。");
        }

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
                : await ActionToolset.InvokeAsync(scopes, tenant.TenantId, tenant.Actor, tenant.Features, actionKey, call.Arguments, new ActionInvocationOptions(), cancellationToken)
                    .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Confirmed tool call {CallId} ({ActionKey}) crashed", request.CallId, actionKey);
            result = new ActionInvocationResult(ActionInvocationStatus.Failed, Error: "执行出错，请先核实有没有生效。");
        }

        return await RecordAsync(ActionToolset.FormatForModel(result)).ConfigureAwait(false);

        async Task<ToolCallDto> RecordAsync(string resultJson)
        {
            var message = ChatMapping.Deserialize(row)!;
            var index = message.Contents.IndexOf(FindResult(message, request.CallId)!);
            message.Contents[index] = new FunctionResultContent(request.CallId, resultJson);
            row.ContentJson = ChatMapping.Serialize(message);
            changes.Publish(RealtimeEntities.Conversation, conversation.Id, RealtimeChangeKind.Updated);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            var element = PlatformJson.Parse(resultJson);
            return new ToolCallDto(
                request.CallId,
                actionKey ?? call.Name,
                JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, object?>(), AIJsonUtilities.DefaultOptions),
                element,
                ChatMapping.StatusOf(element));
        }
    }

    private static FunctionResultContent? FindResult(ChatMessage? message, string callId)
        => message?.Contents.OfType<FunctionResultContent>().FirstOrDefault(r => r.CallId == callId);
}
