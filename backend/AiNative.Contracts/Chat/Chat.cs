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
    /// 发起调用的消息。模型给的调用编号在对话里可能重复，要和消息一起才能确定是哪一次。
    /// </summary>
    public required Guid MessageId { get; init; }

    public required string CallId { get; init; }

    /// <summary>
    /// true 执行，false 不执行。
    /// </summary>
    public required bool Approve { get; init; }
}

/// <param name="Arguments">模型给的参数；等成员确认时是检查过、确认后会执行的那份。</param>
/// <param name="Status">
/// 动作结果的状态；needs_confirmation 表示等成员确认，expired 表示没有确认就继续了对话，declined 表示成员选择不执行，
/// unknown 表示已确认、还没有结果（正在执行，或者执行中断需要核实）。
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
