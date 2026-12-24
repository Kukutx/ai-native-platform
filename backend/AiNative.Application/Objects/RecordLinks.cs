using System.Linq.Expressions;
using AiNative.Application.Abstractions;
using AiNative.Application.Access;
using AiNative.Application.Agents.Actions;
using AiNative.Application.Common;
using AiNative.Application.Crm;
using AiNative.Application.Erp;
using AiNative.Application.Modules;
using AiNative.Application.Projects;
using AiNative.Application.Tenancy;
using AiNative.Contracts.Objects;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Application.Objects;

/// <summary>
/// 业务对象的关联字段可以指向的一类记录。模块（包括外部程序集）实现它，自己的数据就能被业务对象关联；按约定扫描注册。
/// 调用前已经检查过 <see cref="RequiredFeature"/> 和模块是否启用。
/// </summary>
public interface IRecordLinkSource
{
    /// <summary>
    /// 写进字段定义的目标，例如 crm_company。不能以 object. 开头，那是留给业务对象之间关联的。
    /// </summary>
    string Key { get; }

    string Name { get; }

    string ModuleKey { get; }

    string RequiredFeature { get; }

    /// <summary>
    /// 查出存在的记录的标题；不存在的 ID 不出现在结果里。
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>
    /// 选择记录时按关键字查找；关键字为空时返回最近的一些。
    /// </summary>
    Task<IReadOnlyList<ObjectLinkOptionDto>> SearchAsync(string? search, int limit, CancellationToken cancellationToken);
}

/// <summary>
/// 关联字段的解析：有哪些目标、对方叫什么、存不存在、当前身份能不能看。
/// </summary>
internal sealed class RecordLinks(
    IAppDbContext db,
    ITenantContext tenant,
    IModuleAccess modules,
    ObjectCatalog objects,
    ITextMatcher text,
    IEnumerable<IRecordLinkSource> sources)
{
    public const string ObjectPrefix = "object.";

    public static string TargetOf(string objectKey) => ObjectPrefix + objectKey;

    /// <summary>
    /// 当前身份能用来关联的目标。
    /// </summary>
    public async Task<IReadOnlyList<ObjectLinkTargetDto>> TargetsAsync(CancellationToken cancellationToken)
    {
        var available = await AvailableSourcesAsync(cancellationToken).ConfigureAwait(false);
        var definitions = await objects.VisibleAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. available.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new ObjectLinkTargetDto(s.Key, s.Name)),
            .. definitions.Select(d => new ObjectLinkTargetDto(TargetOf(d.Key), objects.Touch(d).Name)),
        ];
    }

    public async Task<bool> IsAvailableAsync(string target, CancellationToken cancellationToken)
        => target.StartsWith(ObjectPrefix, StringComparison.Ordinal)
            ? await objects.FindVisibleAsync(target[ObjectPrefix.Length..], cancellationToken).ConfigureAwait(false) is not null
            : (await AvailableSourcesAsync(cancellationToken).ConfigureAwait(false)).Any(s => s.Key == target);

    public async Task<IReadOnlyList<ObjectLinkOptionDto>> SearchAsync(string target, string? search, int limit, CancellationToken cancellationToken)
    {
        if (target.StartsWith(ObjectPrefix, StringComparison.Ordinal))
        {
            var definition = await objects.RequireAsync(target[ObjectPrefix.Length..], cancellationToken).ConfigureAwait(false);
            var query = db.ObjectRecords.AsNoTracking().Where(r => r.ObjectId == definition.Id);
            if (!string.IsNullOrWhiteSpace(search))
            {
                query = text.WhereContains(query, search, r => r.SearchText);
            }

            return await query.OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id).Take(limit)
                .Select(r => new ObjectLinkOptionDto(r.Id, r.Title))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        var source = (await AvailableSourcesAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.Key == target)
                     ?? throw new NotFoundException("link_target", target, $"没有「{target}」这类可以关联的记录，或者没有查看它的权限。");
        return await source.SearchAsync(search, limit, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 批量查标题，同一类目标只查一次。看不到的目标一律返回 Hidden，不透露对方是否存在。
    /// </summary>
    public async Task<IReadOnlyDictionary<(string Target, Guid Id), ObjectLinkDto>> ResolveAsync(IEnumerable<(string Target, Guid Id)> links, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(string, Guid), ObjectLinkDto>();
        IReadOnlyList<IRecordLinkSource>? available = null;
        foreach (var group in links.Distinct().GroupBy(l => l.Target, l => l.Id))
        {
            var ids = group.ToList();
            IReadOnlyDictionary<Guid, string>? titles = null;
            if (group.Key.StartsWith(ObjectPrefix, StringComparison.Ordinal))
            {
                if (await objects.FindVisibleAsync(group.Key[ObjectPrefix.Length..], cancellationToken).ConfigureAwait(false) is { } definition)
                {
                    titles = await db.ObjectRecords.AsNoTracking().Where(r => r.ObjectId == definition.Id && ids.Contains(r.Id))
                        .ToDictionaryAsync(r => r.Id, r => r.Title, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                available ??= await AvailableSourcesAsync(cancellationToken).ConfigureAwait(false);
                if (available.FirstOrDefault(s => s.Key == group.Key) is { } source)
                {
                    titles = await source.TitlesAsync(ids, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var id in ids)
            {
                result[(group.Key, id)] = titles is null
                    ? new ObjectLinkDto(group.Key, id, null, ObjectLinkStatus.Hidden)
                    : titles.TryGetValue(id, out var title)
                        ? new ObjectLinkDto(group.Key, id, title, ObjectLinkStatus.Found)
                        : new ObjectLinkDto(group.Key, id, null, ObjectLinkStatus.Missing);
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<IRecordLinkSource>> AvailableSourcesAsync(CancellationToken cancellationToken)
    {
        var enabled = await modules.GetEnabledAsync(cancellationToken).ConfigureAwait(false);
        return [.. sources.Where(s => enabled.Contains(s.ModuleKey) && tenant.Can(s.RequiredFeature))];
    }
}

/// <summary>
/// 平台自带数据的关联来源：一张带标题的表，按标题搜索，最近的在前。
/// </summary>
internal abstract class TableLinkSource<T>(ITextMatcher text) : IRecordLinkSource
    where T : Domain.Common.Entity
{
    public abstract string Key { get; }

    public abstract string Name { get; }

    public abstract string ModuleKey { get; }

    public abstract string RequiredFeature { get; }

    protected abstract IQueryable<T> Rows { get; }

    protected abstract Expression<Func<T, string>> Title { get; }

    /// <summary>
    /// 除标题外还按哪些内容搜索，例如编号。
    /// </summary>
    protected virtual Expression<Func<T, string>>[] SearchFields => [Title];

    public async Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        => (await Select(Rows.AsNoTracking().Where(r => ids.Contains(r.Id))).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(r => r.Id, r => r.Title);

    public async Task<IReadOnlyList<ObjectLinkOptionDto>> SearchAsync(string? search, int limit, CancellationToken cancellationToken)
    {
        var rows = Rows.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            rows = text.WhereContains(rows, search, SearchFields);
        }

        return await Select(rows.OrderByDescending(r => r.UpdatedAt).ThenByDescending(r => r.Id).Take(limit)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private IQueryable<ObjectLinkOptionDto> Select(IQueryable<T> rows)
    {
        // r => new ObjectLinkOptionDto(r.Id, <标题>)
        var title = Title;
        var row = title.Parameters[0];
        var body = Expression.New(
            typeof(ObjectLinkOptionDto).GetConstructor([typeof(Guid), typeof(string)])!,
            Expression.Property(row, nameof(Domain.Common.Entity.Id)),
            title.Body);
        return rows.Select(Expression.Lambda<Func<T, ObjectLinkOptionDto>>(body, row));
    }
}

internal sealed class CrmCompanyLinkSource(IAppDbContext db, ITextMatcher text) : TableLinkSource<Domain.Crm.CrmCompany>(text)
{
    public override string Key => "crm_company";

    public override string Name => "客户";

    public override string ModuleKey => CrmModule.ModuleKey;

    public override string RequiredFeature => CrmFeatures.View;

    protected override IQueryable<Domain.Crm.CrmCompany> Rows => db.CrmCompanies;

    protected override Expression<Func<Domain.Crm.CrmCompany, string>> Title => c => c.Name;
}

internal sealed class CrmContactLinkSource(IAppDbContext db, ITextMatcher text) : TableLinkSource<Domain.Crm.CrmContact>(text)
{
    public override string Key => "crm_contact";

    public override string Name => "联系人";

    public override string ModuleKey => CrmModule.ModuleKey;

    public override string RequiredFeature => CrmFeatures.View;

    protected override IQueryable<Domain.Crm.CrmContact> Rows => db.CrmContacts;

    protected override Expression<Func<Domain.Crm.CrmContact, string>> Title => c => c.Name;

    protected override Expression<Func<Domain.Crm.CrmContact, string>>[] SearchFields => [c => c.Name, c => c.Email, c => c.Phone];
}

internal sealed class CrmDealLinkSource(IAppDbContext db, ITextMatcher text) : TableLinkSource<Domain.Crm.CrmDeal>(text)
{
    public override string Key => "crm_deal";

    public override string Name => "商机";

    public override string ModuleKey => CrmModule.ModuleKey;

    public override string RequiredFeature => CrmFeatures.View;

    protected override IQueryable<Domain.Crm.CrmDeal> Rows => db.CrmDeals;

    protected override Expression<Func<Domain.Crm.CrmDeal, string>> Title => d => d.Title;
}

internal sealed class ErpProductLinkSource(IAppDbContext db, ITextMatcher text) : TableLinkSource<Domain.Erp.ErpProduct>(text)
{
    public override string Key => "erp_product";

    public override string Name => "产品";

    public override string ModuleKey => ErpModule.ModuleKey;

    public override string RequiredFeature => ErpFeatures.View;

    protected override IQueryable<Domain.Erp.ErpProduct> Rows => db.ErpProducts;

    protected override Expression<Func<Domain.Erp.ErpProduct, string>> Title => p => p.Name;

    protected override Expression<Func<Domain.Erp.ErpProduct, string>>[] SearchFields => [p => p.Name, p => p.Sku];
}

internal sealed class ProjectLinkSource(IAppDbContext db, ITextMatcher text) : TableLinkSource<Domain.Projects.Project>(text)
{
    public override string Key => "project";

    public override string Name => "项目";

    public override string ModuleKey => ProjectsModule.ModuleKey;

    public override string RequiredFeature => ProjectFeatures.View;

    protected override IQueryable<Domain.Projects.Project> Rows => db.Projects;

    protected override Expression<Func<Domain.Projects.Project, string>> Title => p => p.Name;
}

/// <summary>
/// 空间成员。用户表是全平台共用的，只能取当前空间成员里的人。
/// </summary>
internal sealed class MemberLinkSource(IAppDbContext db, ITextMatcher text) : TableLinkSource<Domain.Identity.User>(text)
{
    public override string Key => "member";

    public override string Name => "成员";

    public override string ModuleKey => PlatformCoreModule.ModuleKey;

    public override string RequiredFeature => Features.Platform.MembersView;

    protected override IQueryable<Domain.Identity.User> Rows => db.Users.Where(u => db.Memberships.Any(m => m.UserId == u.Id));

    protected override Expression<Func<Domain.Identity.User, string>> Title => u => u.DisplayName;

    protected override Expression<Func<Domain.Identity.User, string>>[] SearchFields => [u => u.DisplayName, u => u.Email];
}
