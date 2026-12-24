using System.ComponentModel;
using System.Text.Json;
using AiNative.Application.Abstractions;
using AiNative.Application.Actions;
using AiNative.Application.Common;
using AiNative.Contracts.Common;
using AiNative.Contracts.Objects;
using AiNative.Domain.Common;
using AiNative.Domain.Objects;

namespace AiNative.Application.Objects.Actions;

/// <summary>
/// 动作共用：按标识或名称找对象，按标识或名称认字段。模型常常照着用户的话直接写名称，两种写法都接受。
/// </summary>
internal sealed class ObjectRefs(ObjectCatalog objects)
{
    /// <summary>
    /// 参数里指明是哪个对象的属性。
    /// </summary>
    private static readonly HashSet<string> ReferenceProperties = new(StringComparer.OrdinalIgnoreCase) { "object", "key", "target" };

    public async Task<ObjectDefinition> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        var all = await objects.VisibleAsync(cancellationToken).ConfigureAwait(false);
        var text = reference.Trim();
        var matches = Match(all, text);
        return matches.Count switch
        {
            1 => objects.Touch(matches[0]),
            0 => throw new NotFoundException("object", text, all.Count == 0
                ? "这个空间还没有业务对象。"
                : $"没有叫「{text}」的业务对象。可用的有：{string.Join("、", all.Select(d => d.Restricted ? d.Key : $"{d.Name}（{d.Key}）"))}。"),
            _ => throw new ConflictException("object.ambiguous", $"有 {matches.Count} 个业务对象都叫「{text}」，请改用标识：{string.Join("、", matches.Select(d => d.Key))}。"),
        };
    }

    /// <summary>
    /// 登记参数指向的限制访问的对象。参数还没检查过，认不出来就不管，执行时自然会报错。
    /// </summary>
    public async Task TouchAsync(JsonElement input, CancellationToken cancellationToken)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var references = input.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && ReferenceProperties.Contains(p.Name))
            .Select(p => p.Value.GetString()!.Trim())
            .Select(r => r.StartsWith(RecordLinks.ObjectPrefix, StringComparison.Ordinal) ? r[RecordLinks.ObjectPrefix.Length..] : r)
            .ToList();
        if (references.Count == 0)
        {
            return;
        }

        var all = await objects.VisibleAsync(cancellationToken).ConfigureAwait(false);
        foreach (var definition in references.SelectMany(r => Match(all, r)))
        {
            objects.Touch(definition);
        }
    }

    public static string FieldKey(ObjectDefinition definition, string reference)
        => definition.Fields.Any(f => f.Key == reference)
            ? reference
            : definition.Fields.FirstOrDefault(f => string.Equals(f.Label, reference.Trim(), StringComparison.OrdinalIgnoreCase))?.Key ?? reference;

    public static Dictionary<string, JsonElement> Values(ObjectDefinition definition, Dictionary<string, JsonElement>? values)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (reference, value) in values ?? [])
        {
            result[FieldKey(definition, reference)] = value;
        }

        return result;
    }

    // 标识是唯一的，名称可以重复。
    private static List<ObjectDefinition> Match(IReadOnlyList<ObjectDefinition> all, string text)
        => all.FirstOrDefault(d => d.Key == text) is { } exact
            ? [exact]
            : [.. all.Where(d => string.Equals(d.Name, text, StringComparison.OrdinalIgnoreCase))];
}

/// <summary>
/// 业务对象的动作都可能碰到限制访问的对象，参数记进运行过程之前先登记。
/// </summary>
internal abstract class ObjectAction<TInput, TOutput>(ObjectRefs refs) : PlatformAction<TInput, TOutput>, IRestrictableAction
    where TInput : class
{
    protected ObjectRefs Refs => refs;

    public sealed override string ModuleKey => ObjectsModule.ModuleKey;

    public Task TouchAsync(JsonElement input, CancellationToken cancellationToken) => refs.TouchAsync(input, cancellationToken);
}

public sealed class ListObjectTypesInput
{
    [Description("只看一个对象：它的标识或名称。不给就列出全部")]
    public string? Object { get; init; }
}

/// <param name="Restricted">限制访问的对象，这里只给标识；要看定义就用 object 参数单独查。</param>
public sealed record ListObjectTypesResult(IReadOnlyList<ObjectDefinitionDto> Types, IReadOnlyList<string> Restricted);

internal sealed class ListObjectTypesAction(IRequestDispatcher dispatcher, ObjectCatalog objects, ObjectRefs refs) : ObjectAction<ListObjectTypesInput, ListObjectTypesResult>(refs)
{
    public override string Key => "objects.list_types";

    public override string Title => "查看业务对象的定义";

    public override string Description => "列出这个空间自己定义的业务对象（例如设备、租赁单、会员）：标识、用途、字段的标识、类型、选项和是否必填，以及记录数。查询或登记这类数据之前先看它，字段标识和选项以这里为准。限制访问的对象只在 restricted 里列出标识，确实要用时再用 object 参数单独查看。";

    public override string RequiredFeature => ObjectFeatures.View;

    public override bool IsMutation => false;

    protected override async Task<ListObjectTypesResult> ExecuteAsync(ListObjectTypesInput input, ActionContext context, CancellationToken cancellationToken)
    {
        // 总表不带出限制访问的对象，否则看过一次总表的运行就只有能看全部限制对象的人才能打开了。
        IReadOnlyList<ObjectDefinition> wanted = string.IsNullOrWhiteSpace(input.Object)
            ? await objects.VisibleAsync(cancellationToken).ConfigureAwait(false)
            : [await Refs.ResolveAsync(input.Object, cancellationToken).ConfigureAwait(false)];
        var hidden = string.IsNullOrWhiteSpace(input.Object) ? wanted.Where(d => d.Restricted).Select(d => d.Key).ToList() : [];
        var types = await dispatcher.SendAsync(
            new ListObjectDefinitionsQuery(WithCounts: true, Keys: [.. wanted.Select(d => d.Key).Except(hidden)]),
            cancellationToken).ConfigureAwait(false);
        return new ListObjectTypesResult(types, hidden);
    }
}

public sealed class SearchObjectRecordsInput
{
    [Description("业务对象的标识或名称，例如 equipment 或「设备」")]
    public required string Object { get; init; }

    [Description("关键字，匹配标题和各字段的文字")]
    public string? Search { get; init; }

    [Description("按字段过滤，全部满足才算匹配。例如 [{\"field\":\"status\",\"operator\":\"equals\",\"value\":\"维修中\"}]；关联字段的值是对方记录的 ID")]
    public IReadOnlyList<ObjectRecordFilter>? Filters { get; init; }

    [Description("排序依据：title、created_at、updated_at 或字段标识，默认按新建时间")]
    public string? SortBy { get; init; }

    [Description("从大到小、从新到旧排序，默认 true")]
    public bool Descending { get; init; } = true;

    [Description("第几页，从 1 开始")]
    public int Page { get; init; } = 1;

    [Description("每页条数，默认 20，最多 100。结果里的 total 是总数")]
    public int PageSize { get; init; } = 20;
}

internal sealed class SearchObjectRecordsAction(IRequestDispatcher dispatcher, ObjectRefs refs) : ObjectAction<SearchObjectRecordsInput, PagedResult<ObjectRecordDto>>(refs)
{
    public override string Key => "objects.search_records";

    public override string Title => "查询业务对象的记录";

    public override string Description => "按关键字和字段条件查询某个业务对象的记录，支持排序和分页；只想知道有多少条时看返回的 total。登记新记录之前先查一下，避免重复。";

    public override string RequiredFeature => ObjectFeatures.View;

    public override bool IsMutation => false;

    protected override async Task<PagedResult<ObjectRecordDto>> ExecuteAsync(SearchObjectRecordsInput input, ActionContext context, CancellationToken cancellationToken)
    {
        var definition = await Refs.ResolveAsync(input.Object, cancellationToken).ConfigureAwait(false);
        return await dispatcher.SendAsync(
            new SearchObjectRecordsQuery(definition.Key, new QueryObjectRecordsRequest
            {
                Search = input.Search,
                Filters = [.. (input.Filters ?? []).Select(f => f with { Field = ObjectRefs.FieldKey(definition, f.Field) })],
                SortBy = input.SortBy is { } sort ? ObjectRefs.FieldKey(definition, sort) : null,
                Descending = input.Descending,
                Page = input.Page,
                PageSize = Math.Clamp(input.PageSize, 1, 100),
            }),
            cancellationToken).ConfigureAwait(false);
    }
}

public sealed class GetObjectRecordInput
{
    [Description("业务对象的标识或名称")]
    public required string Object { get; init; }

    [Description("记录 ID")]
    public required Guid RecordId { get; init; }
}

internal sealed class GetObjectRecordAction(IRequestDispatcher dispatcher, ObjectRefs refs) : ObjectAction<GetObjectRecordInput, ObjectRecordDto>(refs)
{
    public override string Key => "objects.get_record";

    public override string Title => "查看业务对象的一条记录";

    public override string Description => "查看一条记录的全部字段；links 里是关联字段对应的名称。";

    public override string RequiredFeature => ObjectFeatures.View;

    public override bool IsMutation => false;

    protected override async Task<ObjectRecordDto> ExecuteAsync(GetObjectRecordInput input, ActionContext context, CancellationToken cancellationToken)
    {
        var definition = await Refs.ResolveAsync(input.Object, cancellationToken).ConfigureAwait(false);
        return await dispatcher.SendAsync(new GetObjectRecordQuery(definition.Key, input.RecordId), cancellationToken).ConfigureAwait(false);
    }
}

public sealed class FindObjectLinksInput
{
    [Description("关联目标，即字段定义里的 linkTarget，例如 crm_company、member、object.equipment")]
    public required string Target { get; init; }

    [Description("名称的一部分；不给就返回最近的一些")]
    public string? Search { get; init; }
}

internal sealed class FindObjectLinksAction(IRequestDispatcher dispatcher, ObjectRefs refs) : ObjectAction<FindObjectLinksInput, IReadOnlyList<ObjectLinkOptionDto>>(refs)
{
    public override string Key => "objects.find_links";

    public override string Title => "查找可以关联的记录";

    public override string Description => "填写关联字段之前，用名称找到对方记录的 ID。";

    public override string RequiredFeature => ObjectFeatures.View;

    public override bool IsMutation => false;

    protected override Task<IReadOnlyList<ObjectLinkOptionDto>> ExecuteAsync(FindObjectLinksInput input, ActionContext context, CancellationToken cancellationToken)
        => dispatcher.SendAsync(new SearchObjectLinksQuery(input.Target, input.Search), cancellationToken);
}

public sealed class CreateObjectRecordInput
{
    [Description("业务对象的标识或名称")]
    public required string Object { get; init; }

    [Description("标题；对象设置了自动编号（numberPrefix 不为空）时可以不给")]
    public string? Title { get; init; }

    [Description("字段的值，键是字段标识。日期写 yyyy-MM-dd，单选写选项原文，多选写选项数组，是否写 true 或 false，关联写对方记录的 ID（用 objects.find_links 查）")]
    public Dictionary<string, JsonElement>? Values { get; init; }
}

internal sealed class CreateObjectRecordAction(IRequestDispatcher dispatcher, ObjectRefs refs) : ObjectAction<CreateObjectRecordInput, ObjectRecordDto>(refs)
{
    public override string Key => "objects.create_record";

    public override string Title => "新建业务对象的记录";

    public override string Description => "登记一条业务对象的记录。字段标识、选项和必填项以 objects.list_types 为准。";

    public override string RequiredFeature => ObjectFeatures.Manage;

    protected override async Task<ObjectRecordDto> ExecuteAsync(CreateObjectRecordInput input, ActionContext context, CancellationToken cancellationToken)
    {
        var definition = await Refs.ResolveAsync(input.Object, cancellationToken).ConfigureAwait(false);
        return await dispatcher.SendAsync(
            new CreateObjectRecordCommand(definition.Key, new SaveObjectRecordRequest { Title = input.Title ?? string.Empty, Values = ObjectRefs.Values(definition, input.Values) }),
            cancellationToken).ConfigureAwait(false);
    }
}

public sealed class UpdateObjectRecordInput
{
    [Description("业务对象的标识或名称")]
    public required string Object { get; init; }

    [Description("记录 ID")]
    public required Guid RecordId { get; init; }

    [Description("新标题；不给就不改")]
    public string? Title { get; init; }

    [Description("只给要改的字段，写法同新建；值为 null 表示清空")]
    public Dictionary<string, JsonElement>? Values { get; init; }
}

internal sealed class UpdateObjectRecordAction(IRequestDispatcher dispatcher, ObjectRefs refs) : ObjectAction<UpdateObjectRecordInput, ObjectRecordDto>(refs)
{
    public override string Key => "objects.update_record";

    public override string Title => "修改业务对象的记录";

    public override string Description => "修改一条记录，只改给出的字段，其余保持不变。";

    public override string RequiredFeature => ObjectFeatures.Manage;

    protected override async Task<ObjectRecordDto> ExecuteAsync(UpdateObjectRecordInput input, ActionContext context, CancellationToken cancellationToken)
    {
        var definition = await Refs.ResolveAsync(input.Object, cancellationToken).ConfigureAwait(false);
        var current = await dispatcher.SendAsync(new GetObjectRecordQuery(definition.Key, input.RecordId), cancellationToken).ConfigureAwait(false);
        var values = new Dictionary<string, JsonElement>(current.Values, StringComparer.Ordinal);
        foreach (var (key, value) in ObjectRefs.Values(definition, input.Values))
        {
            values[key] = value;
        }

        return await dispatcher.SendAsync(
            new UpdateObjectRecordCommand(definition.Key, current.Id, new SaveObjectRecordRequest
            {
                Title = input.Title ?? current.Title,
                Values = values,
                ExpectedUpdatedAt = current.UpdatedAt,
            }),
            cancellationToken).ConfigureAwait(false);
    }
}

public sealed class DeleteObjectRecordInput
{
    [Description("业务对象的标识或名称")]
    public required string Object { get; init; }

    [Description("记录 ID")]
    public required Guid RecordId { get; init; }
}

internal sealed class DeleteObjectRecordAction(IRequestDispatcher dispatcher, ObjectRefs refs) : ObjectAction<DeleteObjectRecordInput, Unit>(refs)
{
    public override string Key => "objects.delete_record";

    public override string Title => "删除业务对象的记录";

    public override string Description => "永久删除一条记录，不能恢复。录错或重复时才用；业务上结束了应该改状态而不是删除。";

    public override string RequiredFeature => ObjectFeatures.Manage;

    public override ApprovalPolicy ApprovalPolicy => ApprovalPolicy.RequiredForAgents;

    protected override async Task<Unit> ExecuteAsync(DeleteObjectRecordInput input, ActionContext context, CancellationToken cancellationToken)
    {
        var definition = await Refs.ResolveAsync(input.Object, cancellationToken).ConfigureAwait(false);
        return await dispatcher.SendAsync(new DeleteObjectRecordCommand(definition.Key, input.RecordId), cancellationToken).ConfigureAwait(false);
    }
}

public sealed class DefineObjectField
{
    [Description("字段标识：小写英文字母开头，只含小写字母、数字、下划线，例如 daily_rate。已有字段用它的标识来修改")]
    public required string Key { get; init; }

    [Description("字段名称，例如「日租金」")]
    public required string Label { get; init; }

    [Description("text 一行文字、long_text 多行文字、number 数字、date 日期、select 单选、multi_select 多选、checkbox 是否、link 关联另一条记录。创建后不能改；修改已有字段时可以不给")]
    public CustomFieldType? Type { get; init; }

    [Description("单选、多选的全部选项。修改已有字段时要给完整的列表，不能少掉原有的选项")]
    public IReadOnlyList<string>? Options { get; init; }

    [Description("是否必填；修改已有字段时不给就不改，新字段默认 false")]
    public bool? Required { get; init; }

    [Description("填写说明，可以不给")]
    public string? Description { get; init; }

    [Description("关联字段指向哪类记录：member 成员、crm_company 客户、crm_contact 联系人、crm_deal 商机、erp_product 产品、project 项目，或 object.对象标识")]
    public string? LinkTarget { get; init; }

    [Description("在列表里显示成一列；修改已有字段时不给就不改，新字段默认 true。备注这类长内容给 false")]
    public bool? ShowInList { get; init; }
}

public sealed class DefineObjectInput
{
    [Description("对象标识：小写英文字母开头，例如 equipment、rental_order。已有对象用它的标识来修改")]
    public required string Key { get; init; }

    [Description("对象名称，例如「设备」。新建时必填，修改时不给就不改")]
    public string? Name { get; init; }

    [Description("这类数据是什么、怎么用")]
    public string? Description { get; init; }

    [Description("每条记录标题那一栏叫什么，例如「设备名称」「单号」")]
    public string? TitleLabel { get; init; }

    [Description("需要自动编号时给前缀，例如 ZL 得到 ZL-0001；单据类建议设置")]
    public string? NumberPrefix { get; init; }

    [Description("要新增或修改的字段。没提到的已有字段保持不变")]
    public IReadOnlyList<DefineObjectField>? Fields { get; init; }
}

internal sealed class DefineObjectAction(IRequestDispatcher dispatcher, ObjectRefs refs) : ObjectAction<DefineObjectInput, ObjectDefinitionDto>(refs)
{
    public override string Key => "objects.define";

    public override string Title => "定义业务对象";

    public override string Description => "新建一个业务对象，或给已有的对象增加、修改字段。用户描述了一类平台里还没有的业务数据（例如“我们出租设备，要登记每台设备和每次租赁”）时用它；先用 objects.list_types 看看是不是已经有了。只增加和修改，不会删除字段和数据，删除要由人在界面上做。";

    public override string RequiredFeature => ObjectFeatures.Configure;

    public override ApprovalPolicy ApprovalPolicy => ApprovalPolicy.RequiredForAgents;

    protected override async Task<ObjectDefinitionDto> ExecuteAsync(DefineObjectInput input, ActionContext context, CancellationToken cancellationToken)
    {
        var current = (await dispatcher.SendAsync(new ListObjectDefinitionsQuery(Keys: [input.Key.Trim()]), cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        var fields = current?.Fields.Select(f => new SaveObjectFieldItem
        {
            Key = f.Key,
            Label = f.Label,
            Type = f.Type,
            Options = f.Options,
            Required = f.Required,
            Description = f.Description,
            LinkTarget = f.LinkTarget,
            ShowInList = f.ShowInList,
        }).ToList() ?? [];
        foreach (var field in input.Fields ?? [])
        {
            var index = fields.FindIndex(f => f.Key == field.Key);
            var existing = index >= 0 ? fields[index] : null;
            var item = new SaveObjectFieldItem
            {
                Key = field.Key,
                Label = field.Label,
                Type = field.Type ?? existing?.Type ?? CustomFieldType.Text,
                Options = field.Options ?? existing?.Options ?? [],
                Required = field.Required ?? existing?.Required ?? false,
                Description = field.Description ?? existing?.Description ?? string.Empty,
                LinkTarget = field.LinkTarget ?? existing?.LinkTarget,
                ShowInList = field.ShowInList ?? existing?.ShowInList ?? true,
            };
            if (existing is null)
            {
                fields.Add(item);
                continue;
            }

            // 去掉选项会清掉记录里的值，和删除字段一样留给人在界面上做。
            var dropped = existing.Options.Where(o => !item.Options.Contains(o, StringComparer.OrdinalIgnoreCase)).ToList();
            if (dropped.Count > 0)
            {
                throw new ConflictException("object.option_removal", $"「{field.Label}」不能去掉已有的选项：{string.Join("、", dropped)}。这会清掉记录里的值，请让人在界面上修改。");
            }

            fields[index] = item;
        }

        var request = new SaveObjectDefinitionRequest
        {
            Key = input.Key.Trim(),
            Name = input.Name ?? current?.Name ?? string.Empty,
            Description = input.Description ?? current?.Description ?? string.Empty,
            Icon = current?.Icon ?? string.Empty,
            TitleLabel = input.TitleLabel ?? current?.TitleLabel ?? "名称",
            NumberPrefix = input.NumberPrefix ?? current?.NumberPrefix ?? string.Empty,
            Fields = fields,
            ExpectedUpdatedAt = current?.UpdatedAt,
        };
        return current is null
            ? await dispatcher.SendAsync(new CreateObjectDefinitionCommand(request), cancellationToken).ConfigureAwait(false)
            : await dispatcher.SendAsync(new UpdateObjectDefinitionCommand(current.Id, request), cancellationToken).ConfigureAwait(false);
    }
}
