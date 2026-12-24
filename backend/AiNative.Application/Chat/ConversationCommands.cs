using System.Text.Json;
using AiNative.Application.Abstractions;
using AiNative.Application.Access;
using AiNative.Application.Actions;
using AiNative.Application.Common;
using AiNative.Application.Tenancy;
using AiNative.Contracts.Chat;
using AiNative.Domain.Chat;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace AiNative.Application.Chat;

[RequireFeature(Features.Chat.Use)]
public sealed record ListConversationsQuery : IQuery<IReadOnlyList<ConversationDto>>;

[RequireFeature(Features.Chat.Use)]
public sealed record CreateConversationCommand(CreateConversationRequest Request) : ICommand<ConversationDto>;

[RequireFeature(Features.Chat.Use)]
public sealed record DeleteConversationCommand(Guid Id) : ICommand<Unit>;

public sealed class CreateConversationCommandValidator : AbstractValidator<CreateConversationCommand>
{
    public CreateConversationCommandValidator() => RuleFor(x => x.Request.Title).MaximumLength(200);
}

[RequireFeature(Features.Chat.Use)]
public sealed record GetConversationMessagesQuery(Guid ConversationId) : IQuery<IReadOnlyList<ChatMessageDto>>;

internal static class ChatMapping
{
    public static ConversationDto ToDto(this Conversation c) => new(c.Id, c.Title, c.AgentId, c.LastMessageAt, c.CreatedAt);

    /// <summary>
    /// 工具结果保存时是一段 JSON 文本；从数据库读回后变成字符串类型的 JsonElement，两种情况都还原成对象。
    /// 不是合法 JSON 的旧数据原样作为字符串返回。
    /// </summary>
    public static JsonElement ResultElement(object? value)
    {
        var text = value switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null,
        };
        if (text is null)
        {
            return value is JsonElement json ? json : JsonSerializer.SerializeToElement(value, AIJsonUtilities.DefaultOptions);
        }

        try
        {
            return PlatformJson.Parse(text);
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(text);
        }
    }

    public static string? StatusOf(JsonElement result)
        => result.ValueKind == JsonValueKind.Object && result.TryGetProperty("status", out var status) ? status.GetString() : null;

    /// <summary>
    /// 一次工具调用的结果。模型给的编号在后面的步骤或轮次里可能重复，所以只认发起调用的消息之后、下一条用户消息之前的第一个。
    /// </summary>
    /// <param name="rows">按序号排列。</param>
    public static (ConversationMessage Row, ChatMessage Message, FunctionResultContent Result)? FindResult(
        IReadOnlyList<ConversationMessage> rows, ConversationMessage caller, string callId)
    {
        foreach (var row in rows.SkipWhile(r => r.Seq <= caller.Seq).TakeWhile(r => r.Role != ChatRole.User.Value).Where(r => r.Role == ChatRole.Tool.Value))
        {
            var message = Deserialize(row);
            if (message?.Contents.OfType<FunctionResultContent>().FirstOrDefault(r => r.CallId == callId) is { } result)
            {
                return (row, message, result);
            }
        }

        return null;
    }

    /// <summary>
    /// 把存储的模型消息转换成界面消息：工具结果并入对应的工具调用，工具消息本身不单独展示。
    /// </summary>
    public static IReadOnlyList<ChatMessageDto> ToDtos(IReadOnlyList<ConversationMessage> rows, Func<string, string> actionKeyOf)
    {
        var lastUserSeq = rows.Where(r => r.Role == ChatRole.User.Value).Select(r => r.Seq).DefaultIfEmpty(-1).Max();
        var dtos = new List<ChatMessageDto>();
        foreach (var row in rows.Where(r => r.Role != ChatRole.Tool.Value && r.Role != ChatRole.System.Value))
        {
            var message = Deserialize(row);
            var calls = message?.Contents.OfType<FunctionCallContent>()
                .Select(c =>
                {
                    var arguments = JsonSerializer.SerializeToElement(c.Arguments ?? new Dictionary<string, object?>(), AIJsonUtilities.DefaultOptions);
                    if (FindResult(rows, row, c.CallId) is not { } found)
                    {
                        return new ToolCallDto(c.CallId, actionKeyOf(c.Name), arguments, null, null);
                    }

                    var result = ResultElement(found.Result.Result);
                    var status = StatusOf(result);
                    if (status == ToolCallStatus.NeedsConfirmation)
                    {
                        // 给成员看的是确认后真正执行的那份参数。没有确认就继续发了消息，这次操作作废，不能再从旧卡片上执行。
                        arguments = result.GetProperty("input");
                        status = row.Seq < lastUserSeq ? ToolCallStatus.Expired : status;
                    }

                    return new ToolCallDto(c.CallId, actionKeyOf(c.Name), arguments, result, status);
                })
                .ToList() ?? [];
            if (string.IsNullOrWhiteSpace(row.Text) && calls.Count == 0)
            {
                continue;
            }

            dtos.Add(new ChatMessageDto(row.Id, row.Seq, row.Role, row.Text, calls, row.CreatedAt));
        }

        return dtos;
    }

    /// <summary>
    /// 以前的消息存成 jsonb 时被 PostgreSQL 重排过对象键，多态内容的 $type 不一定是第一个属性，读取时需要放宽这一限制。
    /// </summary>
    private static readonly JsonSerializerOptions MessageJson = new(AIJsonUtilities.DefaultOptions)
    {
        AllowOutOfOrderMetadataProperties = true,
        WriteIndented = false,
    };

    /// <summary>
    /// 带给模型的历史。执行工具时被停止（或服务中断）的那一轮只存下了调用；模型服务要求每个调用后面都有结果，
    /// 缺了之后的每条消息都会被拒绝，所以补上一条说明。
    /// </summary>
    public static IEnumerable<ChatMessage> ToModelMessages(IReadOnlyList<ConversationMessage> rows)
    {
        List<FunctionCallContent> open = [];
        foreach (var message in rows.Select(Deserialize).OfType<ChatMessage>())
        {
            if (open.Count > 0 && message.Role != ChatRole.Tool)
            {
                yield return Interrupted(open);
            }

            open = [.. message.Contents.OfType<FunctionCallContent>()];
            yield return message;
        }

        if (open.Count > 0)
        {
            yield return Interrupted(open);
        }

        static ChatMessage Interrupted(IEnumerable<FunctionCallContent> calls) => new(ChatRole.Tool, [.. calls.Select(c => new FunctionResultContent(
            c.CallId, """{"status":"interrupted","error":"执行到一半被停止，不知道有没有完成。需要时先查看当前状态，再决定要不要重做。"}"""))]);
    }

    /// <summary>
    /// 读回来的消息发给模型时要和当时发的一模一样。工具结果保存前是字符串，读回后是 JSON 值，
    /// 直接交给模型客户端会多一层引号和转义，所以还原成字符串。
    /// </summary>
    public static ChatMessage? Deserialize(ConversationMessage row)
    {
        var message = JsonSerializer.Deserialize<ChatMessage>(row.ContentJson, MessageJson);
        foreach (var result in message?.Contents.OfType<FunctionResultContent>() ?? [])
        {
            if (result.Result is JsonElement { ValueKind: JsonValueKind.String } text)
            {
                result.Result = text.GetString();
            }
        }

        return message;
    }

    public static string Serialize(ChatMessage message) => JsonSerializer.Serialize(message, MessageJson);
}

internal sealed class ConversationHandlers(IAppDbContext db, ITenantContext tenant, IActionInvoker actions, TimeProvider clock) :
    IRequestHandler<ListConversationsQuery, IReadOnlyList<ConversationDto>>,
    IRequestHandler<CreateConversationCommand, ConversationDto>,
    IRequestHandler<DeleteConversationCommand, Unit>,
    IRequestHandler<GetConversationMessagesQuery, IReadOnlyList<ChatMessageDto>>
{
    public async Task<IReadOnlyList<ConversationDto>> HandleAsync(ListConversationsQuery request, CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        var rows = await db.Conversations.AsNoTracking().Where(c => c.UserId == userId).OrderByDescending(c => c.LastMessageAt).Take(100)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(c => c.ToDto())];
    }

    public async Task<ConversationDto> HandleAsync(CreateConversationCommand request, CancellationToken cancellationToken)
    {
        if (request.Request.AgentId is { } agentId && !await db.Agents.AnyAsync(a => a.Id == agentId, cancellationToken).ConfigureAwait(false))
        {
            throw new NotFoundException("agent", agentId);
        }

        var conversation = new Conversation
        {
            UserId = CurrentUserId(),
            AgentId = request.Request.AgentId,
            Title = string.IsNullOrWhiteSpace(request.Request.Title) ? "新对话" : request.Request.Title.Trim(),
            LastMessageAt = clock.GetUtcNow(),
        };
        db.Conversations.Add(conversation);
        return conversation.ToDto();
    }

    public async Task<Unit> HandleAsync(DeleteConversationCommand request, CancellationToken cancellationToken)
    {
        var conversation = await FindOwnedAsync(request.Id, cancellationToken).ConfigureAwait(false);
        await db.ConversationMessages.Where(m => m.ConversationId == conversation.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        db.Conversations.Remove(conversation);
        return Unit.Value;
    }

    public async Task<IReadOnlyList<ChatMessageDto>> HandleAsync(GetConversationMessagesQuery request, CancellationToken cancellationToken)
    {
        var conversation = await FindOwnedAsync(request.ConversationId, cancellationToken).ConfigureAwait(false);
        var rows = await db.ConversationMessages.AsNoTracking().Where(m => m.ConversationId == conversation.Id).OrderBy(m => m.Seq)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var all = await actions.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var keys = all.ToDictionary(a => ActionToolset.ToToolName(a.Key), a => a.Key, StringComparer.Ordinal);
        return ChatMapping.ToDtos(rows, name => keys.GetValueOrDefault(name, name));
    }

    private async Task<Conversation> FindOwnedAsync(Guid id, CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        return await db.Conversations.FirstOrDefaultAsync(c => c.Id == id && c.UserId == userId, cancellationToken).ConfigureAwait(false)
               ?? throw new NotFoundException("conversation", id);
    }

    private Guid CurrentUserId() => tenant.Actor is { IsUser: true, Id: { } id } ? id : throw new ForbiddenException("只有成员可以使用对话。");
}
