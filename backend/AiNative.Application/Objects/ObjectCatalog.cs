using AiNative.Application.Abstractions;
using AiNative.Application.Access;
using AiNative.Application.Common;
using AiNative.Application.Modules;
using AiNative.Application.Tenancy;
using AiNative.Contracts.Objects;
using AiNative.Domain.Objects;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Application.Objects;

/// <summary>
/// 当前身份能看到哪些业务对象、能不能改它们的记录。限制访问的规则只写在这里，读写记录、关联、搜索都从这里取对象定义。
/// 通用权限（objects.view 等）和模块是否启用由请求管道检查。
/// 给出限制访问的对象的定义或记录时都要登记（<see cref="Touch"/>），这样看过它的运行和审批单也只有能看它的人能打开。
/// </summary>
internal sealed class ObjectCatalog(IAppDbContext db, ITenantContext tenant, RestrictedAccess restricted, ITransactionLock locks)
{
    public bool CanView(ObjectDefinition definition)
        => tenant.Can(ObjectFeatures.View) && (!definition.Restricted || tenant.Can(ObjectFeatures.ViewOf(definition.Key)));

    public bool CanManage(ObjectDefinition definition)
        => CanView(definition) && tenant.Can(ObjectFeatures.Manage) && (!definition.Restricted || tenant.Can(ObjectFeatures.ManageOf(definition.Key)));

    public ObjectDefinition Touch(ObjectDefinition definition)
    {
        if (definition.Restricted)
        {
            restricted.Touch(ObjectFeatures.ViewOf(definition.Key));
        }

        return definition;
    }

    /// <summary>
    /// 写记录之前、读定义之前调用：很多人可以同时写，但不能和改定义同时进行。否则按旧定义保存的记录会把刚删掉的选项写回来，
    /// 或者清理旧值时盖掉刚保存的内容。
    /// </summary>
    public Task LockForWritingAsync(string key, CancellationToken cancellationToken) => locks.AcquireSharedAsync(RecordsLock(key), cancellationToken);

    /// <summary>
    /// 改定义或删除对象之前调用：等正在保存的记录提交，之后的写入等这次改完再读新的定义。
    /// </summary>
    public Task LockForDefiningAsync(string key, CancellationToken cancellationToken) => locks.AcquireAsync(RecordsLock(key), cancellationToken);

    private string RecordsLock(string key) => $"object-records:{tenant.TenantId}:{key}";

    /// <summary>
    /// 每次都读库：智能体一次运行里可能先定义对象再登记记录，限制访问的开关改了也要马上生效。对象数量有上限，代价很小。
    /// </summary>
    public async Task<IReadOnlyList<ObjectDefinition>> VisibleAsync(CancellationToken cancellationToken)
    {
        var all = await db.ObjectDefinitions.AsNoTracking().OrderBy(d => d.Position).ThenBy(d => d.CreatedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. all.Where(CanView)];
    }

    public async Task<ObjectDefinition?> FindVisibleAsync(string key, CancellationToken cancellationToken)
    {
        var definition = await db.ObjectDefinitions.AsNoTracking().FirstOrDefaultAsync(d => d.Key == key, cancellationToken).ConfigureAwait(false);
        return definition is not null && CanView(definition) ? Touch(definition) : null;
    }

    /// <summary>
    /// 看不到的对象和不存在的对象报同样的错，不透露它存在。
    /// </summary>
    public async Task<ObjectDefinition> RequireAsync(string key, CancellationToken cancellationToken)
        => await FindVisibleAsync(key, cancellationToken).ConfigureAwait(false)
           ?? throw new NotFoundException("object", key, $"没有标识为「{key}」的业务对象。");

    public async Task<ObjectDefinition> RequireManageableAsync(string key, CancellationToken cancellationToken)
    {
        var definition = await RequireAsync(key, cancellationToken).ConfigureAwait(false);
        return CanManage(definition) ? definition : throw new ForbiddenException($"没有修改「{definition.Name}」记录的权限。");
    }

    public ObjectDefinitionDto ToDto(ObjectDefinition definition, int? recordCount = null) => new(
        Touch(definition).Id,
        definition.Key,
        definition.Name,
        definition.Description,
        definition.Icon,
        definition.TitleLabel,
        definition.NumberPrefix,
        definition.Restricted,
        definition.Position,
        [.. definition.Fields.Select(f => new ObjectFieldDto(f.Key, f.Label, f.Type, f.Options, f.Required, f.Description, f.LinkTarget, f.ShowInList))],
        CanManage(definition),
        recordCount,
        definition.CreatedAt,
        definition.UpdatedAt);
}

/// <summary>
/// 限制访问的对象各自的权限，显示在角色和智能体的权限清单里。只列出当前身份自己看得到的对象，
/// 名称不会泄露给没有权限的人；自己没有的权限本来也不能授予别人。
/// </summary>
internal sealed class ObjectFeatureSource(ObjectCatalog objects) : IDynamicFeatureSource
{
    public string ModuleKey => ObjectsModule.ModuleKey;

    public async Task<IReadOnlyList<FeatureDefinition>> GetAsync(CancellationToken cancellationToken)
        =>
        [
            .. (await objects.VisibleAsync(cancellationToken).ConfigureAwait(false)).Where(d => d.Restricted).SelectMany(d => new FeatureDefinition[]
            {
                new(ObjectFeatures.ViewOf(d.Key), $"查看「{d.Name}」（限制访问）", ModuleKey),
                new(ObjectFeatures.ManageOf(d.Key), $"新建、编辑、删除「{d.Name}」（限制访问）", ModuleKey),
            }),
        ];
}
