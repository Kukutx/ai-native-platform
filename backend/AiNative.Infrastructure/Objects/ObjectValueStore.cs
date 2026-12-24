using AiNative.Application.Objects;
using AiNative.Application.Tenancy;
using AiNative.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Infrastructure.Objects;

/// <summary>
/// 一条语句处理一个业务对象的全部记录，搜索文字按改过的值重新拼。所有值都走参数。
/// 先算出新值再整体写回，期间不能有别人在保存记录，所以调用方要先取得 ObjectCatalog.LockForDefiningAsync。
/// </summary>
#pragma warning disable EF1002
internal sealed class ObjectValueStore(AppDbContext db, ITenantContext tenant) : IObjectValueStore
{
    private const string Values = "r.field_values";

    public Task RemoveValuesAsync(Guid objectId, string key, IReadOnlyCollection<string> unsearchable, CancellationToken cancellationToken)
        => ChangeAsync($"{Values} - {{0}}", $"{Values} ? {{0}}", objectId, key, [], [], unsearchable, cancellationToken);

    public Task RemoveOptionsAsync(Guid objectId, string key, bool multiple, IReadOnlyCollection<string> options, IReadOnlyCollection<string> unsearchable, CancellationToken cancellationToken)
        => ChangeAsync(
            multiple ? CustomFieldSql.WithoutSelected(Values, "{0}", "{1}") : $"{Values} - {{0}}",
            Selected(multiple),
            objectId, key, options, [], unsearchable, cancellationToken);

    public Task RenameOptionsAsync(Guid objectId, string key, bool multiple, IReadOnlyDictionary<string, string> renamed, IReadOnlyCollection<string> unsearchable, CancellationToken cancellationToken)
        => ChangeAsync(
            multiple ? CustomFieldSql.RenameInList(Values, "{0}", "{1}", "{5}") : CustomFieldSql.RenameSelected(Values, "{0}", "{1}", "{5}"),
            Selected(multiple),
            objectId, key, [.. renamed.Keys], [.. renamed.Values], unsearchable, cancellationToken);

    private static string Selected(bool multiple)
        => multiple ? CustomFieldSql.HasAnySelected(Values, "{0}", "{1}") : CustomFieldSql.HasSelected(Values, "{0}", "{1}");

    private Task ChangeAsync(
        string changed,
        string condition,
        Guid objectId,
        string key,
        IReadOnlyCollection<string> options,
        IReadOnlyCollection<string> replacements,
        IReadOnlyCollection<string> unsearchable,
        CancellationToken cancellationToken)
        => db.Database.ExecuteSqlRawAsync(
            $$"""
            WITH changed AS (
                SELECT r.id, {{changed}} AS field_values
                FROM object_records r
                WHERE r.tenant_id = {2} AND r.object_id = {3} AND {{condition}})
            UPDATE object_records t
            SET field_values = c.field_values,
                search_text = concat_ws(E'\n', t.title, (
                    SELECT string_agg(CASE WHEN jsonb_typeof(v.value) = 'array'
                                           THEN (SELECT string_agg(item, '、') FROM jsonb_array_elements_text(v.value) item)
                                           ELSE c.field_values ->> v.key END, E'\n')
                    FROM jsonb_each(c.field_values - {4}) v))
            FROM changed c
            WHERE t.id = c.id
            """,
            [key, options.ToArray(), tenant.TenantId, objectId, unsearchable.ToArray(), replacements.ToArray()],
            cancellationToken);
}
#pragma warning restore EF1002
