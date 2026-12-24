using System.ComponentModel;
using System.Text.Json;
using AiNative.Contracts.Common;
using AiNative.Domain.Common;

namespace AiNative.Contracts.Objects;

/// <param name="LinkTarget">关联字段指向哪类记录：member、crm_company 等，或 object.对象标识。</param>
public sealed record ObjectFieldDto(
    string Key,
    string Label,
    CustomFieldType Type,
    IReadOnlyList<string> Options,
    bool Required,
    string Description,
    string? LinkTarget,
    bool ShowInList);

/// <param name="NumberPrefix">自动编号的前缀；为空表示标题要自己填。</param>
/// <param name="Restricted">限制访问：还要有这个对象自己的权限才能看到。</param>
/// <param name="CanManage">当前身份能不能新建、编辑和删除它的记录。</param>
/// <param name="RecordCount">记录数，只在要求统计时返回。</param>
public sealed record ObjectDefinitionDto(
    Guid Id,
    string Key,
    string Name,
    string Description,
    string Icon,
    string TitleLabel,
    string NumberPrefix,
    bool Restricted,
    int Position,
    IReadOnlyList<ObjectFieldDto> Fields,
    bool CanManage,
    int? RecordCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveObjectFieldItem
{
    /// <summary>
    /// 字段标识，创建后不能修改。小写字母开头，由小写字母、数字和下划线组成，例如 daily_rate。
    /// </summary>
    public required string Key { get; init; }

    public required string Label { get; init; }

    /// <summary>
    /// 创建后不能修改。
    /// </summary>
    public CustomFieldType Type { get; init; }

    public IReadOnlyList<string> Options { get; init; } = [];

    public bool Required { get; init; }

    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// 关联字段必填，创建后不能修改。可用的目标见 /api/objects/link-targets。
    /// </summary>
    public string? LinkTarget { get; init; }

    public bool ShowInList { get; init; } = true;
}

/// <summary>
/// 整体保存一个业务对象的定义：字段按提交的顺序排列，没有提交的字段会被删除，记录里的值也一并清除。
/// </summary>
public sealed record SaveObjectDefinitionRequest
{
    /// <summary>
    /// 对象标识，创建后不能修改，例如 equipment。
    /// </summary>
    public required string Key { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = string.Empty;

    public string Icon { get; init; } = string.Empty;

    public string TitleLabel { get; init; } = "名称";

    public string NumberPrefix { get; init; } = string.Empty;

    /// <summary>
    /// 限制访问；不给就保持原样（新建时为否），免得没提到它的调用方把它放开。
    /// </summary>
    public bool? Restricted { get; init; }

    public required IReadOnlyList<SaveObjectFieldItem> Fields { get; init; }

    /// <summary>
    /// 编辑时读到的 UpdatedAt。期间被别人改过时拒绝保存，避免互相覆盖。
    /// </summary>
    public DateTimeOffset? ExpectedUpdatedAt { get; init; }
}

public sealed record ReorderObjectDefinitionsRequest
{
    /// <summary>
    /// 自己能看到的全部对象 ID，按新的顺序排列。
    /// </summary>
    public required IReadOnlyList<Guid> Ids { get; init; }
}

public enum ObjectLinkStatus
{
    Found = 0,

    /// <summary>
    /// 对方已被删除。
    /// </summary>
    Missing = 1,

    /// <summary>
    /// 对方存在与否不告诉没有权限的人。
    /// </summary>
    Hidden = 2,
}

/// <summary>
/// 关联字段的展示信息。
/// </summary>
public sealed record ObjectLinkDto(string Target, Guid Id, string? Title, ObjectLinkStatus Status);

/// <param name="Values">按字段标识取值；没填的字段不出现。</param>
/// <param name="Links">关联字段的标题，按字段标识取。</param>
public sealed record ObjectRecordDto(
    Guid Id,
    string ObjectKey,
    string Title,
    IReadOnlyDictionary<string, JsonElement> Values,
    IReadOnlyDictionary<string, ObjectLinkDto> Links,
    ActorDto CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveObjectRecordRequest
{
    /// <summary>
    /// 对象设置了自动编号时可以留空。
    /// </summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>
    /// 按字段标识给值，整体替换；没给的字段视为空。
    /// </summary>
    public Dictionary<string, JsonElement> Values { get; init; } = [];

    public DateTimeOffset? ExpectedUpdatedAt { get; init; }
}

public enum ObjectFilterOperator
{
    Equals = 0,
    NotEquals = 1,

    /// <summary>
    /// 文字包含，或多选里选了这一项。
    /// </summary>
    Contains = 2,

    /// <summary>
    /// 数字、日期不小于。
    /// </summary>
    AtLeast = 3,

    /// <summary>
    /// 数字、日期不大于。
    /// </summary>
    AtMost = 4,

    Empty = 5,
    NotEmpty = 6,
}

public sealed record ObjectRecordFilter
{
    [Description("字段标识")]
    public required string Field { get; init; }

    [Description("equals 等于、not_equals 不等于、contains 文字包含或多选里有这一项、at_least 不小于、at_most 不大于（数字和日期）、empty 没填、not_empty 已填")]
    public ObjectFilterOperator Operator { get; init; }

    [Description("比较的值；empty 和 not_empty 不用给")]
    public JsonElement? Value { get; init; }
}

public sealed record QueryObjectRecordsRequest
{
    /// <summary>
    /// 关键字，匹配标题和各字段的文字。
    /// </summary>
    public string? Search { get; init; }

    /// <summary>
    /// 全部满足才算匹配。
    /// </summary>
    public IReadOnlyList<ObjectRecordFilter> Filters { get; init; } = [];

    /// <summary>
    /// 排序依据：title、created_at、updated_at 或字段标识。默认按新建时间。
    /// </summary>
    public string? SortBy { get; init; }

    public bool Descending { get; init; } = true;

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 50;
}

/// <param name="Key">写进关联字段的 LinkTarget。</param>
public sealed record ObjectLinkTargetDto(string Key, string Name);

public sealed record ObjectLinkOptionDto(Guid Id, string Title);

/// <summary>
/// 哪些记录通过某个字段关联到了指定的记录。
/// </summary>
public sealed record ObjectBacklinkDto(string ObjectKey, string ObjectName, string Icon, string FieldKey, string FieldLabel, int Total, IReadOnlyList<ObjectRecordDto> Records);
