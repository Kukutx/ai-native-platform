using System.Text.Json;

namespace AiNative.Contracts.Chat;

public sealed record ConversationDto(Guid Id, string Title, Guid? AgentId, DateTimeOffset LastMessageAt, DateTimeOffset CreatedAt);

public sealed record CreateConversationRequest
{
    public Guid? AgentId { get; init; }

    public string? Title { get; init; }
}

public sealed record SendMessageRequest
{
    public required string Text { get; init; }
}

/// <summary>
/// 成员对一次等待确认的工具调用的答复。
/// </summary>
public sealed record ConfirmToolCallRequest
{
    /// <summary>
    /// true 执行，false 不执行。
    /// </summary>
    public required bool Approve { get; init; }
}

/// <param name="Status">
/// 动作结果的状态；needs_confirmation 表示等成员确认，expired 表示没有确认就继续了对话，declined 表示成员选择不执行，
/// unknown 表示已确认但结果没有写回（执行中断），需要核实。
/// </param>
public sealed record ToolCallDto(string CallId, string ActionKey, JsonElement Arguments, JsonElement? Result, string? Status);

public sealed record ChatMessageDto(Guid Id, int Seq, string Role, string Text, IReadOnlyList<ToolCallDto> ToolCalls, DateTimeOffset CreatedAt);

/// <summary>
/// 对话流式事件（实时通道推送）：text_delta / tool_call / tool_result / done / error。
/// </summary>
public sealed record ChatStreamEvent(
    string Type,
    string? Text = null,
    string? CallId = null,
    string? ActionKey = null,
    JsonElement? Data = null,
    Guid? MessageId = null);
