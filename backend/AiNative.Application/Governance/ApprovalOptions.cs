namespace AiNative.Application.Governance;

public sealed class ApprovalOptions
{
    public const string SectionName = "Approvals";

    /// <summary>
    /// 申请多久没人处理就自动关闭（按拒绝处理，动作不执行）。过了很久才批准，会按早已过时的参数执行。0 表示不过期。
    /// </summary>
    public TimeSpan ExpiresAfter { get; set; } = TimeSpan.FromDays(30);
}
