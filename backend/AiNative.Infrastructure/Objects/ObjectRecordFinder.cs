using System.Text;
using System.Text.Json;
using AiNative.Application.Common;
using AiNative.Application.Objects;
using AiNative.Application.Tenancy;
using AiNative.Contracts.Objects;
using AiNative.Domain.Common;
using AiNative.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Infrastructure.Objects;

/// <summary>
/// 把过滤和排序条件翻译成 SQL。字段标识和值全部是参数，语句里只有这里写死的片段；
/// 原始 SQL 不经过租户过滤器，所以每条语句都带上租户条件。
/// </summary>
#pragma warning disable EF1002
internal sealed class ObjectRecordFinder(AppDbContext db, ITenantContext tenant) : IObjectRecordFinder
{
    public async Task<(IReadOnlyList<Guid> Ids, int Total)> FindAsync(ObjectCriteria criteria, CancellationToken cancellationToken)
    {
        var where = new SqlBuilder();
        where.Text.Append($"FROM object_records r WHERE r.tenant_id = {where.Parameter(tenant.TenantId)} AND r.object_id = {where.Parameter(criteria.ObjectId)}");
        if (!string.IsNullOrWhiteSpace(criteria.Search))
        {
            where.Text.Append($@" AND r.search_text ILIKE {where.Parameter(PostgresTextMatcher.ContainsPattern(criteria.Search))} ESCAPE '\'");
        }

        foreach (var condition in criteria.Conditions)
        {
            where.Text.Append(" AND ").Append(Condition(where, condition));
        }

        var total = (await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" {where.Text}", [.. where.Parameters])
            .ToListAsync(cancellationToken).ConfigureAwait(false))[0];
        if (total == 0 || criteria.Offset >= total)
        {
            return ([], total);
        }

        var direction = criteria.Sort.Descending ? "DESC" : "ASC";

        // 只有字段会没填；固定列不写 NULLS LAST，否则默认的按新建时间排序用不上索引。
        var nulls = criteria.Sort.Field is null ? string.Empty : " NULLS LAST";
        where.Text.Append($" ORDER BY {SortExpression(where, criteria.Sort)} {direction}{nulls}, r.id {direction}");
        where.Text.Append($" LIMIT {where.Parameter(criteria.Limit)} OFFSET {where.Parameter(criteria.Offset)}");
        var ids = await db.Database.SqlQueryRaw<Guid>($"SELECT r.id AS \"Value\" {where.Text}", [.. where.Parameters])
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return (ids, total);
    }

    private static string Condition(SqlBuilder sql, ObjectCondition condition)
    {
        var key = sql.Parameter(condition.Key);
        return condition.Operator switch
        {
            ObjectFilterOperator.Empty => $"NOT (r.field_values ? {key})",
            ObjectFilterOperator.NotEmpty => $"r.field_values ? {key}",
            ObjectFilterOperator.Equals => Containment(sql, condition.Key, condition.Value!.Value),
            ObjectFilterOperator.NotEquals => $"NOT ({Containment(sql, condition.Key, condition.Value!.Value)})",
            ObjectFilterOperator.Contains when condition.Type == CustomFieldType.MultiSelect => Containment(sql, condition.Key, condition.Value!.Value),
            ObjectFilterOperator.Contains => $@"r.field_values ->> {key} ILIKE {sql.Parameter(PostgresTextMatcher.ContainsPattern(condition.Value!.Value.GetString()!))} ESCAPE '\'",
            ObjectFilterOperator.AtLeast => $"{Comparable(key, condition.Type)} >= {Bound(sql, condition)}",
            ObjectFilterOperator.AtMost => $"{Comparable(key, condition.Type)} <= {Bound(sql, condition)}",
            _ => throw new ArgumentOutOfRangeException(nameof(condition)),
        };
    }

    /// <summary>
    /// 等于某个值、或多选里包含这些项，都写成 jsonb 包含，能用上 GIN 索引。
    /// </summary>
    private static string Containment(SqlBuilder sql, string key, JsonElement value)
        => $"r.field_values @> {sql.Parameter(PlatformJson.Serialize(new Dictionary<string, JsonElement> { [key] = value }))}::jsonb";

    private static string SortExpression(SqlBuilder sql, ObjectSort sort) => sort switch
    {
        { Field: { } field } => Comparable(sql.Parameter(field.Key), field.Type),
        { Key: "title" } => "r.title",
        { Key: "updated_at" } => "r.updated_at",
        _ => "r.created_at",
    };

    /// <summary>
    /// 数字按大小比，日期存成 yyyy-MM-dd，按文字比就是按先后比。类型不符的值（不应该有）当作没填，不让整条查询失败。
    /// </summary>
    private static string Comparable(string key, CustomFieldType type) => type switch
    {
        CustomFieldType.Number => $"(CASE WHEN jsonb_typeof(r.field_values -> {key}) = 'number' THEN (r.field_values ->> {key})::numeric END)",
        CustomFieldType.Date => $"(r.field_values ->> {key}) COLLATE \"C\"",
        _ => $"(r.field_values ->> {key})",
    };

    private static string Bound(SqlBuilder sql, ObjectCondition condition)
        => condition.Type == CustomFieldType.Number
            ? sql.Parameter(condition.Value!.Value.GetDecimal())
            : sql.Parameter(condition.Value!.Value.GetString()!);

    private sealed class SqlBuilder
    {
        public StringBuilder Text { get; } = new();

        public List<object> Parameters { get; } = [];

        public string Parameter(object value)
        {
            Parameters.Add(value);
            return $"{{{Parameters.Count - 1}}}";
        }
    }
}
#pragma warning restore EF1002
