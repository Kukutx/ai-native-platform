using AiNative.Domain.Workflows;

namespace AiNative.Application.Access;

/// <summary>
/// 直接改库里的限制访问标记（见 <see cref="RestrictedAccess"/>）。
/// </summary>
public interface IRestrictionStore
{
    /// <summary>
    /// 在数据库里取并集，不以内存里的那份为准：标记只会变多。
    /// </summary>
    Task AddAsync(WorkflowRun run, IReadOnlyCollection<string> added, CancellationToken cancellationToken);

    /// <summary>
    /// 把已有记录上的一个权限换成谁也得不到的另一个，之后只有拥有全部权限的人能看。
    /// 用于标识被重新使用：旧记录属于已经删除的对象，不能因为得到新对象的权限就看到。
    /// </summary>
    Task RetireAsync(string feature, string retired, CancellationToken cancellationToken);
}
