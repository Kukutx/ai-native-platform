using System.Text.RegularExpressions;
using AiNative.Application.Abstractions;
using AiNative.Application.Access;
using AiNative.Application.Common;
using AiNative.Application.CustomFields;
using AiNative.Application.Platform;
using AiNative.Application.Realtime;
using AiNative.Application.Tenancy;
using AiNative.Contracts.Objects;
using AiNative.Domain.Common;
using AiNative.Domain.Objects;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Application.Objects;

/// <param name="WithCounts">同时统计每个对象有多少条记录。</param>
/// <param name="Keys">只要这些标识的对象；不给就是看得到的全部。</param>
[RequireFeature(ObjectFeatures.View)]
public sealed record ListObjectDefinitionsQuery(bool WithCounts = false, IReadOnlyCollection<string>? Keys = null) : IQuery<IReadOnlyList<ObjectDefinitionDto>>;

[RequireFeature(ObjectFeatures.Configure)]
public sealed record CreateObjectDefinitionCommand(SaveObjectDefinitionRequest Request) : ICommand<ObjectDefinitionDto>;

[RequireFeature(ObjectFeatures.Configure)]
public sealed record UpdateObjectDefinitionCommand(Guid Id, SaveObjectDefinitionRequest Request) : ICommand<ObjectDefinitionDto>;

[RequireFeature(ObjectFeatures.Configure)]
public sealed record DeleteObjectDefinitionCommand(Guid Id) : ICommand<Unit>;

[RequireFeature(ObjectFeatures.Configure)]
public sealed record ReorderObjectDefinitionsCommand(ReorderObjectDefinitionsRequest Request) : ICommand<IReadOnlyList<ObjectDefinitionDto>>;

/// <summary>
/// 用过的全部标识，包括自己看不到的和已经删除的；新建时据此挑一个没用过的。
/// </summary>
[RequireFeature(ObjectFeatures.Configure)]
public sealed record ListObjectKeysQuery : IQuery<IReadOnlyList<string>>;

/// <summary>
/// 可以关联的目标（定义字段时选）。
/// </summary>
[RequireFeature(ObjectFeatures.View)]
public sealed record ListObjectLinkTargetsQuery : IQuery<IReadOnlyList<ObjectLinkTargetDto>>;

/// <summary>
/// 记录里字段值的批量清理（删除字段、删除选项时），在数据库里直接改，不把记录逐条读出来。
/// 只改值，不动 UpdatedAt：这是定义变化，不算编辑记录，也不让别人手里的编辑版本失效。
/// </summary>
public interface IObjectValueStore
{
    /// <param name="unsearchable">不参与关键字搜索的字段标识，重新拼搜索文字时跳过。</param>
    Task RemoveValuesAsync(Guid objectId, string key, IReadOnlyCollection<string> unsearchable, CancellationToken cancellationToken);

    /// <summary>
    /// 去掉已删除选项的值：单选直接清空，多选去掉对应项（去完为空则清空）。
    /// </summary>
    Task RemoveOptionsAsync(Guid objectId, string key, bool multiple, IReadOnlyCollection<string> options, IReadOnlyCollection<string> unsearchable, CancellationToken cancellationToken);

    /// <summary>
    /// 选项改了写法（只差大小写）：记录里的值跟着改，过滤和以后的删除才能对上。
    /// </summary>
    Task RenameOptionsAsync(Guid objectId, string key, bool multiple, IReadOnlyDictionary<string, string> renamed, IReadOnlyCollection<string> unsearchable, CancellationToken cancellationToken);
}

public static partial class ObjectLimits
{
    public const int MaxObjects = 100;
    public const int MaxFields = 60;

    /// <summary>
    /// 排序、过滤和接口里已经有固定含义的名字，不能当字段标识。
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedFieldKeys = new HashSet<string>(StringComparer.Ordinal) { "id", "title", "created_at", "updated_at" };

    /// <summary>
    /// 在后面加序号，直到没有用过。
    /// </summary>
    public static string FreeKey(string key, IReadOnlySet<string> taken)
    {
        for (var n = 2; ; n++)
        {
            var suffix = $"_{n}";
            var candidate = key[..Math.Min(key.Length, 40 - suffix.Length)] + suffix;
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    [GeneratedRegex("^[A-Z][A-Z0-9]{0,9}$")]
    public static partial Regex NumberPrefixPattern();
}

public sealed class SaveObjectDefinitionRequestValidator : AbstractValidator<SaveObjectDefinitionRequest>
{
    public SaveObjectDefinitionRequestValidator()
    {
        RuleFor(x => x.Key).Must(k => CustomFieldLimits.KeyPattern().IsMatch(k)).WithMessage("对象标识以小写字母开头，只能包含小写字母、数字和下划线，最多 40 个字符。")
            .OverridePropertyName("key");
        RuleFor(x => x.Name).Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("请填写对象名称。").Text(50, "对象名称").OverridePropertyName("name");
        RuleFor(x => x.Description).Text(1_000, "说明").OverridePropertyName("description");
        RuleFor(x => x.Icon).Text(40, "图标名").OverridePropertyName("icon");
        RuleFor(x => x.TitleLabel).Must(l => !string.IsNullOrWhiteSpace(l)).WithMessage("请填写标题字段的名称。").Text(50, "标题字段的名称").OverridePropertyName("titleLabel");
        RuleFor(x => x.NumberPrefix).Must(p => p.Length == 0 || ObjectLimits.NumberPrefixPattern().IsMatch(p)).WithMessage("编号前缀以大写字母开头，只能包含大写字母和数字，最多 10 个字符。")
            .OverridePropertyName("numberPrefix");
        RuleFor(x => x.Fields).Must(f => f.Count <= ObjectLimits.MaxFields).WithMessage($"字段最多 {ObjectLimits.MaxFields} 个。").OverridePropertyName("fields");
        RuleFor(x => x.Fields).Custom((fields, context) =>
        {
            for (var i = 0; i < fields.Count && i < ObjectLimits.MaxFields; i++)
            {
                foreach (var (property, message) in Check(fields, i))
                {
                    context.AddFailure($"fields[{i}].{property}", message);
                }
            }
        });
    }

    private static IEnumerable<(string Property, string Message)> Check(IReadOnlyList<SaveObjectFieldItem> fields, int index)
    {
        var field = fields[index];
        if (!CustomFieldLimits.KeyPattern().IsMatch(field.Key))
        {
            yield return ("key", "字段标识以小写字母开头，只能包含小写字母、数字和下划线，最多 40 个字符。");
        }
        else if (ObjectLimits.ReservedFieldKeys.Contains(field.Key))
        {
            yield return ("key", $"「{field.Key}」是系统保留的标识，请换一个。");
        }
        else if (fields.Take(index).Any(f => f.Key == field.Key))
        {
            yield return ("key", $"字段标识「{field.Key}」重复了。");
        }

        var label = field.Label.Trim();
        if (label.Length == 0)
        {
            yield return ("label", "请填写字段名称。");
        }
        else if (label.Length > 50)
        {
            yield return ("label", "字段名称最多 50 个字。");
        }
        else if (fields.Take(index).Any(f => string.Equals(f.Label.Trim(), label, StringComparison.OrdinalIgnoreCase)))
        {
            yield return ("label", $"已经有名为「{label}」的字段。");
        }

        if (field.Description.Length > 500)
        {
            yield return ("description", "说明最多 500 个字。");
        }

        if (!Enum.IsDefined(field.Type))
        {
            yield return ("type", "字段类型不正确。");
        }

        if (field.Type == CustomFieldType.Checkbox && field.Required)
        {
            yield return ("required", "“是否”类字段不能设为必填。");
        }

        if (field.Type == CustomFieldType.Link && string.IsNullOrWhiteSpace(field.LinkTarget))
        {
            yield return ("linkTarget", "请选择关联哪类记录。");
        }

        if (!CustomFieldLimits.HasOptions(field.Type))
        {
            yield break;
        }

        var options = field.Options.Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        if (options.Count == 0)
        {
            yield return ("options", "请至少填写一个选项。");
        }
        else if (options.Count > CustomFieldLimits.MaxOptions)
        {
            yield return ("options", $"选项最多 {CustomFieldLimits.MaxOptions} 个。");
        }
        else if (options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Count)
        {
            yield return ("options", "选项不能重复。");
        }
        else if (options.Any(o => o.Length > CustomFieldLimits.MaxOptionLength))
        {
            yield return ("options", $"单个选项最多 {CustomFieldLimits.MaxOptionLength} 个字。");
        }
    }
}

public sealed class CreateObjectDefinitionCommandValidator : AbstractValidator<CreateObjectDefinitionCommand>
{
    public CreateObjectDefinitionCommandValidator() => RuleFor(x => x.Request).SetValidator(new SaveObjectDefinitionRequestValidator());
}

public sealed class UpdateObjectDefinitionCommandValidator : AbstractValidator<UpdateObjectDefinitionCommand>
{
    public UpdateObjectDefinitionCommandValidator() => RuleFor(x => x.Request).SetValidator(new SaveObjectDefinitionRequestValidator());
}

internal sealed class ObjectDefinitionHandlers(
    IAppDbContext db,
    ITenantContext tenant,
    ObjectCatalog objects,
    RecordLinks links,
    IObjectValueStore values,
    ITransactionLock locks,
    IdentityCache cache,
    IPostCommitActions postCommit,
    IClusterBus cluster,
    IChangeFeed changes,
    TimeProvider clock) :
    IRequestHandler<ListObjectDefinitionsQuery, IReadOnlyList<ObjectDefinitionDto>>,
    IRequestHandler<CreateObjectDefinitionCommand, ObjectDefinitionDto>,
    IRequestHandler<UpdateObjectDefinitionCommand, ObjectDefinitionDto>,
    IRequestHandler<DeleteObjectDefinitionCommand, Unit>,
    IRequestHandler<ReorderObjectDefinitionsCommand, IReadOnlyList<ObjectDefinitionDto>>,
    IRequestHandler<ListObjectKeysQuery, IReadOnlyList<string>>,
    IRequestHandler<ListObjectLinkTargetsQuery, IReadOnlyList<ObjectLinkTargetDto>>
{
    public async Task<IReadOnlyList<ObjectDefinitionDto>> HandleAsync(ListObjectDefinitionsQuery request, CancellationToken cancellationToken)
    {
        var visible = (await objects.VisibleAsync(cancellationToken).ConfigureAwait(false)).Where(d => request.Keys?.Contains(d.Key) ?? true).ToList();
        if (!request.WithCounts)
        {
            return [.. visible.Select(d => objects.ToDto(d))];
        }

        var ids = visible.Select(d => d.Id).ToList();
        var counts = await db.ObjectRecords.AsNoTracking().Where(r => ids.Contains(r.ObjectId)).GroupBy(r => r.ObjectId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken).ConfigureAwait(false);
        return [.. visible.Select(d => objects.ToDto(d, counts.GetValueOrDefault(d.Id)))];
    }

    public async Task<IReadOnlyList<string>> HandleAsync(ListObjectKeysQuery request, CancellationToken cancellationToken)
        => [.. (await TakenKeysAsync(cancellationToken).ConfigureAwait(false)).Order(StringComparer.Ordinal)];

    public Task<IReadOnlyList<ObjectLinkTargetDto>> HandleAsync(ListObjectLinkTargetsQuery request, CancellationToken cancellationToken)
        => links.TargetsAsync(cancellationToken);

    public async Task<ObjectDefinitionDto> HandleAsync(CreateObjectDefinitionCommand request, CancellationToken cancellationToken)
    {
        var r = request.Request;
        await LockAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.ObjectDefinitions.AsNoTracking().Select(d => new { d.Key, d.Position }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (existing.Count >= ObjectLimits.MaxObjects)
        {
            throw new ConflictException("object.limit_reached", $"每个空间最多 {ObjectLimits.MaxObjects} 个业务对象。");
        }

        var taken = await TakenKeysAsync(cancellationToken).ConfigureAwait(false);
        if (taken.Contains(r.Key))
        {
            throw new ConflictException("object.key_taken", $"标识「{r.Key}」已经用过了（删除过的也算），请换一个，例如 {ObjectLimits.FreeKey(r.Key, taken)}。");
        }

        var definition = new ObjectDefinition
        {
            Key = r.Key,
            Name = r.Name.Trim(),
            Position = existing.Count == 0 ? 0 : existing.Max(d => d.Position) + 1,
        };
        await ApplyAsync(definition, r, cancellationToken).ConfigureAwait(false);
        db.ObjectDefinitions.Add(definition);
        changes.Publish(ObjectRealtime.Definition, definition.Id, RealtimeChangeKind.Created);
        return objects.ToDto(definition);
    }

    /// <summary>
    /// 整体保存定义。没有提交的字段会被删除，值从所有记录里清掉；删掉的选项同样清掉。
    /// </summary>
    public async Task<ObjectDefinitionDto> HandleAsync(UpdateObjectDefinitionCommand request, CancellationToken cancellationToken)
    {
        var r = request.Request;
        await LockAsync(cancellationToken).ConfigureAwait(false);
        var definition = await EditableAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (definition.Key != r.Key)
        {
            throw Invalid("key", "对象标识创建后不能修改。");
        }

        await objects.LockForDefiningAsync(definition.Key, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        if (r.ExpectedUpdatedAt is { } expected)
        {
            await OptimisticConcurrency.EnsureUnchangedAsync(
                db.ObjectDefinitions, definition.Id, expected, now, "object.modified", "这个业务对象刚被其他人修改过，已刷新为最新内容，请确认后再保存。", cancellationToken)
                .ConfigureAwait(false);
        }

        var previous = definition.Fields;
        await ApplyAsync(definition, r, cancellationToken).ConfigureAwait(false);
        if (await CleanValuesAsync(definition, previous, cancellationToken).ConfigureAwait(false))
        {
            changes.Publish(ObjectRealtime.Record, definition.Id, RealtimeChangeKind.Updated);
        }

        // 显式写入，返回的 UpdatedAt 就是落库值，可直接作为下一次编辑的版本。
        definition.UpdatedAt = now;
        changes.Publish(ObjectRealtime.Definition, definition.Id, RealtimeChangeKind.Updated);
        return objects.ToDto(definition);
    }

    /// <summary>
    /// 删除对象和它的全部记录。还有别的对象关联着它时先要去掉那个字段，免得留下打不开的关联。
    /// 授予过的专属权限一起收回；标识从此停用，原因见 <see cref="RetiredObjectKey"/>。
    /// </summary>
    public async Task<Unit> HandleAsync(DeleteObjectDefinitionCommand request, CancellationToken cancellationToken)
    {
        await LockAsync(cancellationToken).ConfigureAwait(false);
        var definition = await EditableAsync(request.Id, cancellationToken).ConfigureAwait(false);
        if (!objects.CanManage(definition))
        {
            throw new ForbiddenException($"没有删除「{definition.Name}」记录的权限，不能删除这个业务对象。");
        }

        var target = RecordLinks.TargetOf(definition.Key);
        var others = await db.ObjectDefinitions.AsNoTracking().Where(d => d.Id != definition.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (others.FirstOrDefault(d => d.Fields.Any(f => f.LinkTarget == target)) is { } dependent)
        {
            throw new ConflictException("object.linked", objects.CanView(dependent)
                ? $"「{dependent.Name}」的「{dependent.Fields.First(f => f.LinkTarget == target).Label}」字段关联着它，请先删除那个字段。"
                : "有你看不到的业务对象关联着它，请联系管理员处理。");
        }

        await objects.LockForDefiningAsync(definition.Key, cancellationToken).ConfigureAwait(false);
        await RevokeFeaturesAsync([ObjectFeatures.ViewOf(definition.Key), ObjectFeatures.ManageOf(definition.Key)], cancellationToken).ConfigureAwait(false);
        db.RetiredObjectKeys.Add(new RetiredObjectKey { Key = definition.Key });
        db.ObjectDefinitions.Remove(definition);
        changes.Publish(ObjectRealtime.Definition, definition.Id, RealtimeChangeKind.Deleted);
        changes.Publish(ObjectRealtime.Record, definition.Id, RealtimeChangeKind.Deleted);
        return Unit.Value;
    }

    /// <summary>
    /// 只调整自己看得到的对象之间的先后；看不到的对象位置不变。
    /// </summary>
    public async Task<IReadOnlyList<ObjectDefinitionDto>> HandleAsync(ReorderObjectDefinitionsCommand request, CancellationToken cancellationToken)
    {
        await LockAsync(cancellationToken).ConfigureAwait(false);
        var all = await db.ObjectDefinitions.AsNoTracking().OrderBy(d => d.Position).ThenBy(d => d.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var visible = all.Where(objects.CanView).ToDictionary(d => d.Id);
        var ids = request.Request.Ids;
        if (ids.Count != visible.Count || ids.Distinct().Count() != ids.Count || ids.Any(id => !visible.ContainsKey(id)))
        {
            throw Invalid("ids", "业务对象已经变化，请刷新后再调整顺序。");
        }

        var ordered = new Queue<Guid>(ids);
        var position = 0;
        foreach (var slot in all)
        {
            var definition = visible.ContainsKey(slot.Id) ? visible[ordered.Dequeue()] : slot;
            if (definition.Position != position)
            {
                // 直接改这一列，不动 UpdatedAt：它是编辑定义时的并发版本，调整顺序不影响正在编辑的人保存。
                var target = position;
                await db.ObjectDefinitions.Where(d => d.Id == definition.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Position, target), cancellationToken).ConfigureAwait(false);
                definition.Position = position;
            }

            position++;
        }

        changes.Publish(ObjectRealtime.Definition, tenant.TenantId, RealtimeChangeKind.Updated);
        return [.. ids.Select(id => objects.ToDto(visible[id]))];
    }

    private async Task<HashSet<string>> TakenKeysAsync(CancellationToken cancellationToken)
        => [.. await db.ObjectDefinitions.Select(d => d.Key).Union(db.RetiredObjectKeys.Select(k => k.Key)).ToListAsync(cancellationToken).ConfigureAwait(false)];

    private async Task RevokeFeaturesAsync(string[] features, CancellationToken cancellationToken)
    {
        var roles = await db.Roles.Where(r => r.Features.Any(f => features.Contains(f))).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var role in roles)
        {
            role.Features = [.. role.Features.Except(features, StringComparer.Ordinal)];
        }

        var roleIds = roles.Select(r => r.Id).ToList();
        var holders = await db.Memberships.Where(m => m.RoleIds.Any(id => roleIds.Contains(id))).Select(m => m.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        AccessResolver.InvalidateAfterCommit(cache, postCommit, cluster, holders);

        foreach (var agent in await db.Agents.Where(a => a.Permissions.Any(p => features.Contains(p))).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            agent.Permissions = [.. agent.Permissions.Except(features, StringComparer.Ordinal)];
        }
    }

    private async Task<ObjectDefinition> EditableAsync(Guid id, CancellationToken cancellationToken)
    {
        var definition = await db.ObjectDefinitions.FirstOrDefaultAsync(d => d.Id == id, cancellationToken).ConfigureAwait(false);
        if (definition is null || !objects.CanView(definition))
        {
            throw new NotFoundException("object", id, "这个业务对象不存在或已被删除。");
        }

        // 限制访问的对象，定义它的人也得有它自己的管理权限，否则关掉限制就绕过去了。
        return !definition.Restricted || objects.CanManage(definition)
            ? definition
            : throw new ForbiddenException($"没有修改「{definition.Name}」的权限。");
    }

    private async Task ApplyAsync(ObjectDefinition definition, SaveObjectDefinitionRequest r, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var current = definition.Fields.ToDictionary(f => f.Key, StringComparer.Ordinal);
        for (var i = 0; i < r.Fields.Count; i++)
        {
            var item = r.Fields[i];
            var target = item.Type == CustomFieldType.Link ? item.LinkTarget!.Trim() : null;
            if (current.TryGetValue(item.Key, out var field))
            {
                if (field.Type != item.Type)
                {
                    errors[$"fields[{i}].type"] = ["字段类型创建后不能修改，可以新建一个字段。"];
                }
                else if (field.LinkTarget != target)
                {
                    errors[$"fields[{i}].linkTarget"] = ["关联哪类记录创建后不能修改，可以新建一个字段。"];
                }
            }
            else if (target is not null && target != RecordLinks.TargetOf(definition.Key) && !await links.IsAvailableAsync(target, cancellationToken).ConfigureAwait(false))
            {
                errors[$"fields[{i}].linkTarget"] = [$"没有「{target}」这类可以关联的记录，或者没有查看它的权限。"];
            }
        }

        definition.Name = r.Name.Trim();
        definition.Description = r.Description.Trim();
        definition.Icon = r.Icon.Trim();
        definition.TitleLabel = r.TitleLabel.Trim();
        definition.NumberPrefix = r.NumberPrefix;
        definition.Restricted = r.Restricted ?? definition.Restricted;
        if (definition.Restricted && !objects.CanManage(definition))
        {
            errors["restricted"] = ["限制访问以后你自己也会打不开它，请让拥有全部业务对象权限的管理员来设置。"];
        }

        if (errors.Count > 0)
        {
            throw new ValidationFailedException(errors);
        }

        definition.Fields =
        [
            .. r.Fields.Select(f => new ObjectField
            {
                Key = f.Key,
                Label = f.Label.Trim(),
                Type = f.Type,
                Options = CustomFieldLimits.HasOptions(f.Type) ? [.. f.Options.Select(o => o.Trim()).Where(o => o.Length > 0)] : [],
                Required = f.Required,
                Description = f.Description.Trim(),
                LinkTarget = f.Type == CustomFieldType.Link ? f.LinkTarget!.Trim() : null,
                ShowInList = f.ShowInList,
            }),
        ];
    }

    /// <summary>
    /// 清掉已删除的字段和选项的值，改了写法的选项跟着改写。
    /// </summary>
    private async Task<bool> CleanValuesAsync(ObjectDefinition definition, List<ObjectField> previous, CancellationToken cancellationToken)
    {
        var unsearchable = ObjectRecords.Unsearchable(definition.Fields);
        var cleaned = false;
        foreach (var key in previous.Select(f => f.Key).Except(definition.Fields.Select(f => f.Key), StringComparer.Ordinal))
        {
            await values.RemoveValuesAsync(definition.Id, key, unsearchable, cancellationToken).ConfigureAwait(false);
            cleaned = true;
        }

        foreach (var field in previous.Where(f => CustomFieldLimits.HasOptions(f.Type)))
        {
            if (definition.Fields.FirstOrDefault(f => f.Key == field.Key) is not { } kept)
            {
                continue;
            }

            var (removed, renamed) = CustomFieldValues.CompareOptions(field.Options, kept.Options);
            var multiple = field.Type == CustomFieldType.MultiSelect;
            if (renamed.Count > 0)
            {
                await values.RenameOptionsAsync(definition.Id, field.Key, multiple, renamed, unsearchable, cancellationToken).ConfigureAwait(false);
                cleaned = true;
            }

            if (removed.Count > 0)
            {
                await values.RemoveOptionsAsync(definition.Id, field.Key, multiple, removed, unsearchable, cancellationToken).ConfigureAwait(false);
                cleaned = true;
            }
        }

        return cleaned;
    }

    // 同一空间的对象定义串行修改：数量上限、标识唯一和关联检查都基于最新的状态判断。
    private Task LockAsync(CancellationToken cancellationToken) => locks.AcquireAsync($"objects:{tenant.TenantId}", cancellationToken);

    private static ValidationFailedException Invalid(string property, string message) => new(new Dictionary<string, string[]> { [property] = [message] });
}
