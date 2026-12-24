using AiNative.Domain.Common;

namespace AiNative.Domain.Governance;

public enum ApprovalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
}

/// <summary>
/// 人工审批：智能体（或智能体所有的工作流）想执行需要把关的动作时生成，批准后以申请者身份执行并把结果回传。
/// </summary>
public sealed class Approval : TenantEntity
{
    public required string ActionKey { get; set; }

    public string InputJson { get; set; } = "{}";

    /// <summary>
    /// 智能体给出的执行理由，帮助审批人判断。
    /// </summary>
    public string? Rationale { get; set; }

    public Actor RequestedBy { get; set; }

    public Guid? RunId { get; set; }

    public Guid? WorkItemId { get; set; }

    /// <summary>
    /// 由工作流步骤发起时记录运行，审批结论出来后恢复该运行（而不是唤醒智能体）。
    /// </summary>
    public Guid? WorkflowRunId { get; set; }

    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;

    public Guid? DecidedByUserId { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public string? DecisionNote { get; set; }

    public string? ResultJson { get; set; }

    public string? ExecutionError { get; set; }

    /// <summary>
    /// 批准后执行动作的服务实例。结果没写回且这个实例已失联时，可以立即判定为结果未知。
    /// </summary>
    public Guid? ExecutorId { get; set; }

    /// <summary>
    /// 参数、理由或结果涉及限制访问的内容时，看这些内容还需要的权限；为空表示没有。读取时统一由 RestrictedAccess 检查。
    /// </summary>
    public List<string> RestrictedTo { get; set; } = [];

    public void Decide(bool approve, Guid userId, string? note, DateTimeOffset now)
    {
        if (Status != ApprovalStatus.Pending)
        {
            throw new DomainException("approval.already_decided", "该审批已经处理过。");
        }

        Status = approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        DecidedByUserId = userId;
        DecisionNote = note;
        DecidedAt = now;
    }
}
