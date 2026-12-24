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
}
