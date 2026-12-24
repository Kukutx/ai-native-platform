using System.Text.Json;
using AiNative.Contracts.Common;
using AiNative.Domain.Governance;

namespace AiNative.Contracts.Governance;

/// <param name="ContentHidden">涉及限制访问的内容而当前身份看不了：参数、理由和结果都不给出，也不能处理。</param>
public sealed record ApprovalDto(
    Guid Id,
    string ActionKey,
    string ActionTitle,
    JsonElement Input,
    string? Rationale,
    ActorDto RequestedBy,
    Guid? RunId,
    Guid? WorkItemId,
    Guid? WorkflowRunId,
    ApprovalStatus Status,
    Guid? DecidedByUserId,
    DateTimeOffset? DecidedAt,
    string? DecisionNote,
    JsonElement? Result,
    string? ExecutionError,
    DateTimeOffset CreatedAt,
    bool ContentHidden);

public sealed record DecideApprovalRequest
{
    public required bool Approve { get; init; }

    public string? Note { get; init; }
}
