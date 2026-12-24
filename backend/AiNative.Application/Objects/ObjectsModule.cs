using AiNative.Application.Access;
using AiNative.Application.Modules;

namespace AiNative.Application.Objects;

public static class ObjectFeatures
{
    public const string View = "objects.view";
    public const string Manage = "objects.manage";
    public const string Configure = "objects.configure";

    /// <summary>
    /// 限制访问的对象，除 <see cref="View"/> 外还需要的权限。
    /// </summary>
    public static string ViewOf(string objectKey) => $"{View}.{objectKey}";

    /// <summary>
    /// 限制访问的对象，除 <see cref="Manage"/> 外还需要的权限。
    /// </summary>
    public static string ManageOf(string objectKey) => $"{Manage}.{objectKey}";

    /// <summary>
    /// 旧的执行记录和审批单上，已经删除的对象的查看权限换成它：对象标识里不会有点号，所以没有人能单独得到。
    /// </summary>
    public static string RetiredViewOf(string objectKey) => $"{ViewOf(objectKey)}.{Guid.CreateVersion7():N}";
}

public static class ObjectEventKeys
{
    public const string RecordCreated = "objects.record_created";
    public const string RecordUpdated = "objects.record_updated";
    public const string RecordDeleted = "objects.record_deleted";
}

/// <summary>
/// 业务对象推送给客户端的实体变化类型。
/// </summary>
public static class ObjectRealtime
{
    public const string Definition = "object_definition";
    public const string Record = "object_record";
}

/// <summary>
/// 业务对象：平台自带模块覆盖不到的业务，由空间自己定义数据长什么样。
/// 定义好就有列表、表单、权限、自动化事件和智能体工具，不需要写代码。
/// </summary>
internal sealed class ObjectsModule : IPlatformModule
{
    public const string ModuleKey = "objects";

    private const string PayloadNote = "trigger.object 为所属对象（key、name），trigger.actor 为操作者（kind、id、name）。限制访问的对象只给 trigger.record.id，不带内容，需要时用 objects.get_record 读取。";

    public string Key => ModuleKey;

    public string Name => "业务对象";

    public string Description => "自己定义业务数据：设备、租赁单、会员、预约……定义字段后就有列表、表单、权限和自动化，智能体也能直接查询和登记。";

    public bool IsCore => false;

    public bool EnabledByDefault => true;

    public IReadOnlyList<string> DependsOn { get; } = [];

    public IReadOnlyList<FeatureDefinition> Features { get; } =
    [
        new(ObjectFeatures.View, "查看业务对象和记录", ModuleKey),
        new(ObjectFeatures.Manage, "新建、编辑、删除业务对象的记录", ModuleKey),
        new(ObjectFeatures.Configure, "定义业务对象和字段", ModuleKey),
    ];

    public IReadOnlyList<PlatformEventDefinition> Events { get; } =
    [
        new(
            ObjectEventKeys.RecordCreated,
            "业务对象：新记录",
            ModuleKey,
            ObjectFeatures.View,
            $"新建业务对象的记录时触发。载荷：trigger.record 为新记录（id、title、values 按字段标识取值），{PayloadNote}只关心某个对象可以用过滤条件 trigger.object.key == 'equipment'。"),
        new(
            ObjectEventKeys.RecordUpdated,
            "业务对象：记录变化",
            ModuleKey,
            ObjectFeatures.View,
            $"编辑业务对象的记录并且内容确实变了时触发。载荷：trigger.record 为变化后的记录，trigger.changed 为变化的字段标识列表（标题为 title），trigger.previous 为这些字段原来的值，{PayloadNote}"),
        new(
            ObjectEventKeys.RecordDeleted,
            "业务对象：删除记录",
            ModuleKey,
            ObjectFeatures.View,
            $"删除业务对象的记录时触发。载荷：trigger.record 为被删除的记录，{PayloadNote}"),
    ];
}
