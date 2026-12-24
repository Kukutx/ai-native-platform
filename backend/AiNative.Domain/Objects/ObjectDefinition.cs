using System.Text.Json;
using AiNative.Domain.Common;

namespace AiNative.Domain.Objects;

/// <summary>
/// 已经删除的业务对象用过的标识，不再分给新的对象。
/// 角色和智能体的权限、工作流、执行记录上的限制访问标记都按标识指代对象，同一个标识换了内容，旧的权限和记录就会指到新对象上。
/// </summary>
public sealed class RetiredObjectKey : TenantEntity
{
    public required string Key { get; init; }
}

/// <summary>
/// 业务对象：空间自己定义的一类业务数据，例如「设备」「租赁单」「会员」「预约」。
/// 平台自带的模块覆盖不到的业务，不改代码，定义一个对象就有列表、表单、权限、自动化和智能体工具。
/// </summary>
public sealed class ObjectDefinition : TenantEntity
{
    /// <summary>
    /// 对象标识，接口、权限和智能体按它取用，创建后不变。小写字母开头，由小写字母、数字和下划线组成。
    /// </summary>
    public required string Key { get; init; }

    public required string Name { get; set; }

    /// <summary>
    /// 这类数据是什么、怎么用。智能体判断该不该用它时会读到。
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// 界面上的图标名，取值由界面决定；不认识的图标名显示成默认图标。
    /// </summary>
    public string Icon { get; set; } = string.Empty;

    /// <summary>
    /// 每条记录标题那一栏叫什么，例如「设备名称」「单号」。
    /// </summary>
    public string TitleLabel { get; set; } = "名称";

    /// <summary>
    /// 自动编号的前缀，例如 ZL 得到 ZL-0001。填了以后新建记录可以不写标题。
    /// </summary>
    public string NumberPrefix { get; set; } = string.Empty;

    /// <summary>
    /// 限制访问：除了业务对象的通用权限，还要有这个对象自己的权限才能看到和修改。
    /// </summary>
    public bool Restricted { get; set; }

    public int Position { get; set; }

    /// <summary>
    /// 字段，按显示顺序排列。
    /// </summary>
    public List<ObjectField> Fields { get; set; } = [];
}

/// <summary>
/// 业务对象的一个字段。标识、类型和关联目标创建后不能改，免得已有的值失去意义。
/// </summary>
public sealed class ObjectField : ICustomField
{
    public required string Key { get; init; }

    public required string Label { get; set; }

    public CustomFieldType Type { get; init; }

    public List<string> Options { get; set; } = [];

    IReadOnlyList<string> ICustomField.Options => Options;

    public bool Required { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// 关联字段指向哪类记录，例如 crm_company、member，或 object.设备标识。
    /// </summary>
    public string? LinkTarget { get; init; }

    /// <summary>
    /// 在列表里显示成一列。
    /// </summary>
    public bool ShowInList { get; set; } = true;
}

/// <summary>
/// 业务对象的一条记录。值按字段标识存放，形式由应用层的 CustomFieldValues 统一规范。
/// </summary>
public sealed class ObjectRecord : TenantEntity
{
    public Guid ObjectId { get; init; }

    public required string Title { get; set; }

    public Dictionary<string, JsonElement> FieldValues { get; set; } = [];

    /// <summary>
    /// 标题和各字段的文字拼在一起，供关键字搜索。
    /// </summary>
    public string SearchText { get; set; } = string.Empty;

    public Actor CreatedBy { get; init; }
}
