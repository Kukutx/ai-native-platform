using AiNative.Domain.Common;

namespace AiNative.Domain.Tenancy;

/// <summary>
/// 租户：数据与权限的最外层边界（个人空间、团队或企业）。
/// </summary>
public sealed class Tenant : Entity
{
    public required string Name { get; set; }

    public required string Slug { get; set; }

    /// <summary>
    /// 工作项编号计数器，按租户递增（T-1、T-2……），通过原子 UPDATE 分配。
    /// </summary>
    public int WorkItemSequence { get; set; }

    /// <summary>
    /// 空间时区（IANA 名称，如 Asia/Shanghai）。按天统计、"今天""本月"这类日期都按它计算。
    /// </summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>
    /// 默认货币（ISO 4217 代码）。新建商机、产品和订单时没有指明货币就用它；已有的记录各自带着自己的货币，不受影响。
    /// </summary>
    public required string DefaultCurrency { get; set; }
}
