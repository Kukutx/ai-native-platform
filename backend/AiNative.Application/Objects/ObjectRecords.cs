using System.Text;
using System.Text.Json;
using AiNative.Application.Abstractions;
using AiNative.Application.Access;
using AiNative.Application.Common;
using AiNative.Application.CustomFields;
using AiNative.Application.Modules;
using AiNative.Application.Realtime;
using AiNative.Application.Tenancy;
using AiNative.Contracts.Common;
using AiNative.Contracts.Objects;
using AiNative.Domain.Common;
using AiNative.Domain.Objects;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Application.Objects;

[RequireFeature(ObjectFeatures.View)]
public sealed record SearchObjectRecordsQuery(string ObjectKey, QueryObjectRecordsRequest Request) : IQuery<PagedResult<ObjectRecordDto>>;

[RequireFeature(ObjectFeatures.View)]
public sealed record GetObjectRecordQuery(string ObjectKey, Guid Id) : IQuery<ObjectRecordDto>;

[RequireFeature(ObjectFeatures.Manage)]
public sealed record CreateObjectRecordCommand(string ObjectKey, SaveObjectRecordRequest Request) : ICommand<ObjectRecordDto>;

[RequireFeature(ObjectFeatures.Manage)]
public sealed record UpdateObjectRecordCommand(string ObjectKey, Guid Id, SaveObjectRecordRequest Request) : ICommand<ObjectRecordDto>;

[RequireFeature(ObjectFeatures.Manage)]
public sealed record DeleteObjectRecordCommand(string ObjectKey, Guid Id) : ICommand<Unit>;

/// <summary>
/// 填写关联字段时查找对方。
/// </summary>
[RequireFeature(ObjectFeatures.View)]
public sealed record SearchObjectLinksQuery(string Target, string? Search = null, int Limit = 20) : IQuery<IReadOnlyList<ObjectLinkOptionDto>>;

/// <summary>
/// 哪些业务对象的记录关联到了指定的记录，例如某个客户名下的设备和租赁单。
/// </summary>
[RequireFeature(ObjectFeatures.View)]
public sealed record ListObjectBacklinksQuery(string Target, Guid Id) : IQuery<IReadOnlyList<ObjectBacklinkDto>>;

/// <summary>
/// 已经按字段定义检查过的一条过滤条件。
/// </summary>
public sealed record ObjectCondition(string Key, CustomFieldType Type, ObjectFilterOperator Operator, JsonElement? Value);

/// <param name="Field">按字段排序时的字段；按标题或时间排序时为空。</param>
public sealed record ObjectSort(string Key, ObjectField? Field, bool Descending);

public sealed record ObjectCriteria(Guid ObjectId, string? Search, IReadOnlyList<ObjectCondition> Conditions, ObjectSort Sort, int Offset, int Limit);

/// <summary>
/// 按字段的值过滤和排序。值存在 jsonb 里，由基础设施层翻译成参数化的 SQL。
/// </summary>
public interface IObjectRecordFinder
{
    Task<(IReadOnlyList<Guid> Ids, int Total)> FindAsync(ObjectCriteria criteria, CancellationToken cancellationToken);
}

public sealed class SearchObjectRecordsQueryValidator : AbstractValidator<SearchObjectRecordsQuery>
{
    public const int MaxFilters = 20;

    public SearchObjectRecordsQueryValidator()
    {
        RuleFor(x => x.Request.Filters).Must(f => f.Count <= MaxFilters).WithMessage($"过滤条件最多 {MaxFilters} 个。").OverridePropertyName("filters");
        RuleFor(x => x.Request.Search).MaximumLength(200).WithMessage("关键字最多 200 个字。").OverridePropertyName("search");
    }
}

/// <summary>
/// 业务对象记录的取值、映射和事件，界面、接口和智能体动作都走这里。
/// </summary>
internal sealed class ObjectRecords(IAppDbContext db, RecordLinks links, IPlatformEvents events, ITenantContext tenant)
{
    public const int MaxTitleLength = 200;

    /// <summary>
    /// 搜索文字的长度上限，免得很长的备注把索引撑大。
    /// </summary>
    private const int MaxSearchTextLength = 20_000;

    /// <summary>
    /// 不参与关键字搜索的字段：关联存的是 ID，“是否”存的是 true。
    /// </summary>
    public static IReadOnlyCollection<string> Unsearchable(IEnumerable<ObjectField> fields)
        => [.. fields.Where(f => f.Type is CustomFieldType.Link or CustomFieldType.Checkbox).Select(f => f.Key)];

    /// <summary>
    /// 变化通知发给空间里的所有人：限制访问的对象不带记录 ID，只说有变化。界面收到后按自己的权限重新读取。
    /// </summary>
    public static Guid PublicId(ObjectDefinition definition, ObjectRecord record) => definition.Restricted ? Guid.Empty : record.Id;

    public static string SearchTextOf(string title, IReadOnlyList<ObjectField> fields, IReadOnlyDictionary<string, JsonElement> values)
    {
        var text = new StringBuilder(title);
        var skipped = Unsearchable(fields);
        foreach (var field in fields.Where(f => !skipped.Contains(f.Key)))
        {
            if (values.TryGetValue(field.Key, out var value))
            {
                text.Append('\n').Append(CustomFieldValues.Display(value));
            }
        }

        return text.Length <= MaxSearchTextLength ? text.ToString() : text.ToString(0, MaxSearchTextLength);
    }

    /// <summary>
    /// 规范并检查提交的值（整体替换）。关联字段换了对方时，对方必须存在并且自己看得到；没换的不再检查，
    /// 这样别人关联的、自己看不到的记录不会妨碍编辑其他字段。
    /// </summary>
    public async Task<Dictionary<string, JsonElement>> NormalizeAsync(
        ObjectDefinition definition,
        IReadOnlyDictionary<string, JsonElement> submitted,
        IReadOnlyDictionary<string, JsonElement>? current,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var values = CustomFieldValues.Merge(definition.Fields, null, submitted, errors);
        var changed = definition.Fields.Where(f => f.Type == CustomFieldType.Link && values.TryGetValue(f.Key, out var value)
                                                   && !(current?.TryGetValue(f.Key, out var old) == true && JsonElement.DeepEquals(old, value)))
            .Select(f => (Field: f, Target: f.LinkTarget!, Id: values[f.Key].GetGuid()))
            .ToList();
        if (changed.Count > 0)
        {
            var resolved = await links.ResolveAsync(changed.Select(c => (c.Target, c.Id)), cancellationToken).ConfigureAwait(false);
            foreach (var (field, target, id) in changed.Where(c => resolved[(c.Target, c.Id)].Status != ObjectLinkStatus.Found))
            {
                errors[field.Key] = $"{field.Label}关联的记录不存在，或者没有查看它的权限。";
            }
        }

        return errors.Count == 0
            ? values
            : throw new ValidationFailedException(errors.ToDictionary(e => $"values.{e.Key}", e => new[] { e.Value }));
    }

    /// <summary>
    /// 关联的标题和创建者一次查齐，列表不逐条查询。定义里已经没有的字段不会带出来。
    /// </summary>
    public async Task<IReadOnlyList<ObjectRecordDto>> MapAsync(ObjectDefinition definition, IReadOnlyList<ObjectRecord> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
        {
            return [];
        }

        var linkFields = definition.Fields.Where(f => f.Type == CustomFieldType.Link).ToList();
        var resolved = await links.ResolveAsync(
            records.SelectMany(r => linkFields.Where(f => r.FieldValues.ContainsKey(f.Key)).Select(f => (f.LinkTarget!, r.FieldValues[f.Key].GetGuid()))),
            cancellationToken).ConfigureAwait(false);
        var actors = await ActorNames.ResolveAsync(db, records.Select(r => r.CreatedBy), cancellationToken).ConfigureAwait(false);
        return
        [
            .. records.Select(r => new ObjectRecordDto(
                r.Id,
                definition.Key,
                r.Title,
                definition.Fields.Where(f => r.FieldValues.ContainsKey(f.Key)).ToDictionary(f => f.Key, f => r.FieldValues[f.Key]),
                linkFields.Where(f => r.FieldValues.ContainsKey(f.Key)).ToDictionary(f => f.Key, f => resolved[(f.LinkTarget!, r.FieldValues[f.Key].GetGuid())]),
                actors(r.CreatedBy),
                r.CreatedAt,
                r.UpdatedAt)),
        ];
    }

    /// <summary>
    /// 限制访问的对象：订阅的工作流所有者还要有这个对象自己的权限，触发的运行也只有拥有它的人能看内容；
    /// 载荷仍然只给 ID，需要内容的步骤自己去读，读的时候按最新的权限检查。
    /// </summary>
    public Task PublishAsync(string eventType, ObjectDefinition definition, ObjectRecordDto record, IReadOnlyDictionary<string, object?>? extra, CancellationToken cancellationToken)
        => events.PublishAsync(
            eventType,
            record.Id,
            async () =>
            {
                var actor = await ActorNames.ResolveAsync(db, [tenant.Actor], cancellationToken).ConfigureAwait(false);
                var payload = new Dictionary<string, object?>
                {
                    ["object"] = new { definition.Key, definition.Name },
                    ["record"] = definition.Restricted ? new { record.Id } : new { record.Id, record.Title, record.Values },
                    ["actor"] = actor(tenant.Actor),
                };
                foreach (var (key, value) in definition.Restricted ? new Dictionary<string, object?>() : extra ?? new Dictionary<string, object?>())
                {
                    payload[key] = value;
                }

                return payload;
            },
            definition.Restricted ? ObjectFeatures.ViewOf(definition.Key) : null,
            cancellationToken);
}

internal sealed class ObjectRecordHandlers(
    IAppDbContext db,
    ITenantContext tenant,
    ObjectCatalog objects,
    ObjectRecords records,
    RecordLinks links,
    IObjectRecordFinder finder,
    ISequenceAllocator sequences,
    IChangeFeed changes,
    TimeProvider clock) :
    IRequestHandler<SearchObjectRecordsQuery, PagedResult<ObjectRecordDto>>,
    IRequestHandler<GetObjectRecordQuery, ObjectRecordDto>,
    IRequestHandler<CreateObjectRecordCommand, ObjectRecordDto>,
    IRequestHandler<UpdateObjectRecordCommand, ObjectRecordDto>,
    IRequestHandler<DeleteObjectRecordCommand, Unit>,
    IRequestHandler<SearchObjectLinksQuery, IReadOnlyList<ObjectLinkOptionDto>>,
    IRequestHandler<ListObjectBacklinksQuery, IReadOnlyList<ObjectBacklinkDto>>
{
    private const int BacklinkLimit = 20;

    private static readonly ObjectSort NewestFirst = new("created_at", null, Descending: true);

    public async Task<PagedResult<ObjectRecordDto>> HandleAsync(SearchObjectRecordsQuery request, CancellationToken cancellationToken)
    {
        var r = request.Request;
        var definition = await objects.RequireAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var (page, pageSize) = Paging.Normalize(r.Page, r.PageSize);
        return await FindAsync(
            definition,
            new ObjectCriteria(definition.Id, r.Search, Conditions(definition, r.Filters), Sort(definition, r), (page - 1) * pageSize, pageSize),
            page,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ObjectRecordDto> HandleAsync(GetObjectRecordQuery request, CancellationToken cancellationToken)
    {
        var definition = await objects.RequireAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var record = await db.ObjectRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.Id && x.ObjectId == definition.Id, cancellationToken).ConfigureAwait(false)
                     ?? throw Missing(definition, request.Id);
        return await ToDtoAsync(definition, record, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ObjectRecordDto> HandleAsync(CreateObjectRecordCommand request, CancellationToken cancellationToken)
    {
        await objects.LockForWritingAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var definition = await objects.RequireManageableAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var values = await records.NormalizeAsync(definition, request.Request.Values, null, cancellationToken).ConfigureAwait(false);
        var title = await TitleAsync(definition, request.Request.Title, null, cancellationToken).ConfigureAwait(false);
        var record = new ObjectRecord
        {
            ObjectId = definition.Id,
            Title = title,
            FieldValues = values,
            SearchText = ObjectRecords.SearchTextOf(title, definition.Fields, values),
            CreatedBy = tenant.Actor,
        };
        db.ObjectRecords.Add(record);
        changes.Publish(ObjectRealtime.Record, ObjectRecords.PublicId(definition, record), RealtimeChangeKind.Created);
        var dto = await ToDtoAsync(definition, record, cancellationToken).ConfigureAwait(false);
        await records.PublishAsync(ObjectEventKeys.RecordCreated, definition, dto, null, cancellationToken).ConfigureAwait(false);
        return dto;
    }

    public async Task<ObjectRecordDto> HandleAsync(UpdateObjectRecordCommand request, CancellationToken cancellationToken)
    {
        await objects.LockForWritingAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var definition = await objects.RequireManageableAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var record = await RequireRecordAsync(definition, request.Id, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (request.Request.ExpectedUpdatedAt is { } expected)
        {
            await OptimisticConcurrency.EnsureUnchangedAsync(
                db.ObjectRecords, record.Id, expected, now, "object_record.modified", "这条记录刚被其他人修改过，已刷新为最新内容，请确认后再保存。", cancellationToken)
                .ConfigureAwait(false);
        }

        var values = await records.NormalizeAsync(definition, request.Request.Values, record.FieldValues, cancellationToken).ConfigureAwait(false);
        var title = await TitleAsync(definition, request.Request.Title, record.Title, cancellationToken).ConfigureAwait(false);
        var previous = new Dictionary<string, object?>();
        if (title != record.Title)
        {
            previous["title"] = record.Title;
        }

        foreach (var key in definition.Fields.Select(f => f.Key))
        {
            var had = record.FieldValues.TryGetValue(key, out var old);
            var has = values.TryGetValue(key, out var value);
            if (had != has || (had && !JsonElement.DeepEquals(old, value)))
            {
                previous[key] = had ? old : null;
            }
        }

        record.Title = title;
        record.FieldValues = values;
        record.SearchText = ObjectRecords.SearchTextOf(title, definition.Fields, values);

        // 显式写入，返回的 UpdatedAt 就是落库值，可直接作为下一次编辑的版本。
        record.UpdatedAt = now;
        changes.Publish(ObjectRealtime.Record, ObjectRecords.PublicId(definition, record), RealtimeChangeKind.Updated);
        var dto = await ToDtoAsync(definition, record, cancellationToken).ConfigureAwait(false);
        if (previous.Count > 0)
        {
            await records.PublishAsync(
                ObjectEventKeys.RecordUpdated,
                definition,
                dto,
                new Dictionary<string, object?> { ["changed"] = previous.Keys.ToList(), ["previous"] = previous },
                cancellationToken).ConfigureAwait(false);
        }

        return dto;
    }

    public async Task<Unit> HandleAsync(DeleteObjectRecordCommand request, CancellationToken cancellationToken)
    {
        await objects.LockForWritingAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var definition = await objects.RequireManageableAsync(request.ObjectKey, cancellationToken).ConfigureAwait(false);
        var record = await RequireRecordAsync(definition, request.Id, cancellationToken).ConfigureAwait(false);
        var dto = await ToDtoAsync(definition, record, cancellationToken).ConfigureAwait(false);
        db.ObjectRecords.Remove(record);
        changes.Publish(ObjectRealtime.Record, ObjectRecords.PublicId(definition, record), RealtimeChangeKind.Deleted);
        await records.PublishAsync(ObjectEventKeys.RecordDeleted, definition, dto, null, cancellationToken).ConfigureAwait(false);
        return Unit.Value;
    }

    public Task<IReadOnlyList<ObjectLinkOptionDto>> HandleAsync(SearchObjectLinksQuery request, CancellationToken cancellationToken)
        => links.SearchAsync(request.Target, request.Search, Math.Clamp(request.Limit, 1, 50), cancellationToken);

    public async Task<IReadOnlyList<ObjectBacklinkDto>> HandleAsync(ListObjectBacklinksQuery request, CancellationToken cancellationToken)
    {
        // 看不到这条记录的人，也不能靠“谁关联了它”打听它。
        var target = (await links.ResolveAsync([(request.Target, request.Id)], cancellationToken).ConfigureAwait(false))[(request.Target, request.Id)];
        if (target.Status != ObjectLinkStatus.Found)
        {
            throw new NotFoundException("record", request.Id, "这条记录不存在，或者没有查看它的权限。");
        }

        var result = new List<ObjectBacklinkDto>();
        var value = JsonSerializer.SerializeToElement(request.Id, PlatformJson.Options);
        foreach (var definition in await objects.VisibleAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var field in definition.Fields.Where(f => f.LinkTarget == request.Target))
            {
                objects.Touch(definition);
                var found = await FindAsync(
                    definition,
                    new ObjectCriteria(definition.Id, null, [new ObjectCondition(field.Key, field.Type, ObjectFilterOperator.Equals, value)], NewestFirst, 0, BacklinkLimit),
                    1,
                    cancellationToken).ConfigureAwait(false);
                result.Add(new ObjectBacklinkDto(definition.Key, definition.Name, definition.Icon, field.Key, field.Label, found.Total, found.Items));
            }
        }

        return result;
    }

    private async Task<PagedResult<ObjectRecordDto>> FindAsync(ObjectDefinition definition, ObjectCriteria criteria, int page, CancellationToken cancellationToken)
    {
        var (ids, total) = await finder.FindAsync(criteria, cancellationToken).ConfigureAwait(false);
        var rows = ids.Count == 0
            ? []
            : await db.ObjectRecords.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken).ConfigureAwait(false);
        var items = await records.MapAsync(definition, [.. ids.Where(rows.ContainsKey).Select(id => rows[id])], cancellationToken).ConfigureAwait(false);
        return new PagedResult<ObjectRecordDto>(items, total, page, criteria.Limit);
    }

    private static List<ObjectCondition> Conditions(ObjectDefinition definition, IReadOnlyList<ObjectRecordFilter> filters)
    {
        var errors = new Dictionary<string, string[]>();
        var conditions = new List<ObjectCondition>();
        for (var i = 0; i < filters.Count; i++)
        {
            var filter = filters[i];
            if (definition.Fields.FirstOrDefault(f => f.Key == filter.Field) is not { } field)
            {
                errors[$"filters[{i}].field"] = [$"「{definition.Name}」没有标识为「{filter.Field}」的字段。"];
            }
            else if (!Supports(field.Type, filter.Operator))
            {
                errors[$"filters[{i}].operator"] = [$"「{field.Label}」不支持这种比较方式。"];
            }
            else if (filter.Operator is ObjectFilterOperator.Empty or ObjectFilterOperator.NotEmpty)
            {
                conditions.Add(new ObjectCondition(field.Key, field.Type, filter.Operator, null));
            }
            else if (field.Type == CustomFieldType.Checkbox)
            {
                // “否”和没填存的是同一件事（都不存），按有没有值来比较。
                var flag = CustomFieldValues.TryNormalize(field, filter.Value ?? default, out var normalized, out var error) ? normalized is not null : (bool?)null;
                if (flag is null)
                {
                    errors[$"filters[{i}].value"] = [error!];
                }
                else
                {
                    var wanted = flag.Value == (filter.Operator == ObjectFilterOperator.Equals);
                    conditions.Add(new ObjectCondition(field.Key, field.Type, wanted ? ObjectFilterOperator.NotEmpty : ObjectFilterOperator.Empty, null));
                }
            }
            else if (!CustomFieldValues.TryNormalize(field, filter.Value ?? default, out var value, out var error))
            {
                errors[$"filters[{i}].value"] = [error];
            }
            else if (value is null)
            {
                errors[$"filters[{i}].value"] = [$"请给出「{field.Label}」要比较的值。"];
            }
            else
            {
                conditions.Add(new ObjectCondition(field.Key, field.Type, filter.Operator, value));
            }
        }

        return errors.Count == 0 ? conditions : throw new ValidationFailedException(errors);
    }

    private static bool Supports(CustomFieldType type, ObjectFilterOperator op) => op switch
    {
        ObjectFilterOperator.Empty or ObjectFilterOperator.NotEmpty => true,
        ObjectFilterOperator.Equals or ObjectFilterOperator.NotEquals => type != CustomFieldType.MultiSelect,
        ObjectFilterOperator.Contains => type is CustomFieldType.Text or CustomFieldType.LongText or CustomFieldType.MultiSelect,
        ObjectFilterOperator.AtLeast or ObjectFilterOperator.AtMost => type is CustomFieldType.Number or CustomFieldType.Date,
        _ => false,
    };

    private static ObjectSort Sort(ObjectDefinition definition, QueryObjectRecordsRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.SortBy))
        {
            return NewestFirst with { Descending = r.Descending };
        }

        if (r.SortBy is "title" or "created_at" or "updated_at")
        {
            return new ObjectSort(r.SortBy, null, r.Descending);
        }

        return definition.Fields.FirstOrDefault(f => f.Key == r.SortBy) is { } field
            ? new ObjectSort(field.Key, field, r.Descending)
            : throw new ValidationFailedException(new Dictionary<string, string[]> { ["sortBy"] = [$"「{definition.Name}」没有标识为「{r.SortBy}」的字段。"] });
    }

    /// <summary>
    /// 标题留空时：编辑保留原来的，新建且设置了自动编号就取下一个编号，否则要求填写。
    /// </summary>
    private async Task<string> TitleAsync(ObjectDefinition definition, string submitted, string? current, CancellationToken cancellationToken)
    {
        var title = submitted.Trim();
        if (title.Length > ObjectRecords.MaxTitleLength)
        {
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["title"] = [$"{definition.TitleLabel}最多 {ObjectRecords.MaxTitleLength} 个字。"] });
        }

        if (title.Length > 0)
        {
            return title;
        }

        if (current is null && definition.NumberPrefix.Length > 0)
        {
            return $"{definition.NumberPrefix}-{await sequences.NextAsync($"objects.{definition.Id:N}", cancellationToken).ConfigureAwait(false):D4}";
        }

        return current is not null && definition.NumberPrefix.Length > 0
            ? current
            : throw new ValidationFailedException(new Dictionary<string, string[]> { ["title"] = [$"请填写{definition.TitleLabel}。"] });
    }

    private async Task<ObjectRecord> RequireRecordAsync(ObjectDefinition definition, Guid id, CancellationToken cancellationToken)
        => await db.ObjectRecords.FirstOrDefaultAsync(x => x.Id == id && x.ObjectId == definition.Id, cancellationToken).ConfigureAwait(false)
           ?? throw Missing(definition, id);

    private async Task<ObjectRecordDto> ToDtoAsync(ObjectDefinition definition, ObjectRecord record, CancellationToken cancellationToken)
        => (await records.MapAsync(definition, [record], cancellationToken).ConfigureAwait(false))[0];

    private static NotFoundException Missing(ObjectDefinition definition, Guid id) => new("object_record", id, $"「{definition.Name}」里没有这条记录，可能已被删除。");
}
