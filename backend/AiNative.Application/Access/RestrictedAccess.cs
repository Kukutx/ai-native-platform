using AiNative.Application.Tenancy;

namespace AiNative.Application.Access;

/// <summary>
/// 限制访问的内容不只在它自己的页面里：智能体或工作流读写过它，运行过程、结果和审批单里就带着它的内容。
/// 所以读写时用 <see cref="Touch"/> 登记看它还需要什么权限，动作执行完随结果带出，记在运行和审批单的 RestrictedTo 上；
/// 要给出这些过程和结果时先问 <see cref="Reveal"/>。
/// </summary>
public sealed class RestrictedAccess(ITenantContext tenant)
{
    private readonly HashSet<string> _touched = new(StringComparer.Ordinal);

    private readonly HashSet<string> _inherited = new(StringComparer.Ordinal);

    /// <summary>
    /// 本作用域里读写过的内容需要的权限。
    /// </summary>
    public IReadOnlyCollection<string> Touched => _touched;

    /// <summary>
    /// 连同发起当前动作的运行之前读写过的：参数是据此写出来的，动作要是把参数交给另一次运行，那次运行也要带上同样的限制。
    /// </summary>
    public List<string> Carried => Union([.. _inherited.Order(StringComparer.Ordinal)], _touched);

    public void Touch(string feature) => _touched.Add(feature);

    public void Inherit(IEnumerable<string> restrictedTo) => _inherited.UnionWith(restrictedTo);

    /// <summary>
    /// 当前身份能不能看这份内容。能看就同时登记：接下来它会进入当前的运行。
    /// </summary>
    public bool Reveal(IReadOnlyCollection<string> restrictedTo)
    {
        if (!restrictedTo.All(tenant.Can))
        {
            return false;
        }

        _touched.UnionWith(restrictedTo);
        return true;
    }

    /// <summary>
    /// 合并两份登记；没有新增时返回原来的那份，调用方据此判断要不要写库。
    /// </summary>
    public static List<string> Union(List<string> current, IEnumerable<string> added)
    {
        var missing = added.Except(current, StringComparer.Ordinal).ToList();
        return missing.Count == 0 ? current : [.. current, .. missing.Order(StringComparer.Ordinal)];
    }
}
