namespace AiNative.Domain.Common;

/// <summary>
/// 自定义字段的类型，各模块共用一套取值规则。每种类型怎么存、接受哪些写法，见应用层的 CustomFieldValues。
/// </summary>
public enum CustomFieldType
{
    /// <summary>
    /// 一行文字。
    /// </summary>
    Text = 0,

    Number = 1,

    /// <summary>
    /// 日期，存为 yyyy-MM-dd。
    /// </summary>
    Date = 2,

    /// <summary>
    /// 从选项里选一个。
    /// </summary>
    Select = 3,

    /// <summary>
    /// 从选项里选多个。
    /// </summary>
    MultiSelect = 4,

    /// <summary>
    /// 是或否。
    /// </summary>
    Checkbox = 5,

    /// <summary>
    /// 多行文字，例如备注。
    /// </summary>
    LongText = 6,

    /// <summary>
    /// 关联另一条记录或一位成员，存对方的 ID。
    /// </summary>
    Link = 7,
}

/// <summary>
/// 空间自己定义的字段。标识是数据里的键，创建后不变；名称给人看，可以随时改。
/// </summary>
public interface ICustomField
{
    string Key { get; }

    string Label { get; }

    CustomFieldType Type { get; }

    /// <summary>
    /// 单选、多选的选项。
    /// </summary>
    IReadOnlyList<string> Options { get; }

    bool Required { get; }
}
