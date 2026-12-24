using System.Text.RegularExpressions;
using AiNative.Application.Abstractions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Application.Tenancy;

/// <summary>
/// 货币代码（ISO 4217，3 位大写字母）的规范化与校验。只检查写法，不维护一份会过时的名单。
/// </summary>
public static partial class Currencies
{
    public const string InvalidMessage = "货币请填写 3 位字母代码，例如 CNY、USD。";

    /// <summary>
    /// 去掉空白并转成大写；没有填写或写法不对时返回 null。口头常说的 RMB 换成标准代码，否则会和 CNY 分成两种货币统计。
    /// </summary>
    public static string? Normalize(string? code)
    {
        var normalized = code?.Trim().ToUpperInvariant();
        return normalized is null || !CodePattern().IsMatch(normalized) ? null : normalized == "RMB" ? "CNY" : normalized;
    }

    /// <summary>
    /// 可以留空（由处理程序补上默认货币），填了就必须是 3 位字母代码。
    /// </summary>
    public static IRuleBuilderOptions<T, string?> Currency<T>(this IRuleBuilder<T, string?> rule)
        => rule.Must(c => string.IsNullOrWhiteSpace(c) || Normalize(c) is not null).WithMessage(InvalidMessage);

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CodePattern();
}

/// <summary>
/// 当前空间的默认货币：新建商机、产品和订单时没有指明货币就用它。一次请求内只查一次。
/// </summary>
public sealed class TenantCurrency(IAppDbContext db, ITenantContext tenant)
{
    private string? _default;

    public async Task<string> DefaultAsync(CancellationToken cancellationToken)
        => _default ??= await db.Tenants.AsNoTracking().Where(t => t.Id == tenant.TenantId).Select(t => t.DefaultCurrency)
            .FirstAsync(cancellationToken).ConfigureAwait(false);

    public async Task<string> ResolveAsync(string? requested, CancellationToken cancellationToken)
        => Currencies.Normalize(requested) ?? await DefaultAsync(cancellationToken).ConfigureAwait(false);
}
