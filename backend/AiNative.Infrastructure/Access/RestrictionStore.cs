using AiNative.Application.Access;
using AiNative.Application.Tenancy;
using AiNative.Domain.Workflows;
using AiNative.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Infrastructure.Access;

internal sealed class RestrictionStore(AppDbContext db, ITenantContext tenant) : IRestrictionStore
{
    public Task AddAsync(WorkflowRun run, IReadOnlyCollection<string> added, CancellationToken cancellationToken)
    {
        var features = added.ToArray();
        return db.Database.ExecuteSqlAsync(
            $"""
            UPDATE workflow_runs
            SET restricted_to = restricted_to || ARRAY(SELECT f FROM unnest({features}) f WHERE f <> ALL (restricted_to) ORDER BY f)
            WHERE id = {run.Id} AND tenant_id = {run.TenantId} AND NOT restricted_to @> {features}
            """,
            cancellationToken);
    }

    public async Task RetireAsync(string feature, string retired, CancellationToken cancellationToken)
    {
        foreach (var table in (string[])["heartbeat_runs", "workflow_runs", "approvals", "conversations"])
        {
#pragma warning disable EF1002 // 表名来自上面的常量。
            await db.Database.ExecuteSqlRawAsync(
                $$"""
                UPDATE {{table}} SET restricted_to = array_replace(restricted_to, {0}, {1})
                WHERE tenant_id = {2} AND restricted_to @> ARRAY[{0}]
                """,
                [feature, retired, tenant.TenantId],
                cancellationToken).ConfigureAwait(false);
#pragma warning restore EF1002
        }

        // 唤醒原因存成 JSON 列表，标记在每一条里。
        await db.Database.ExecuteSqlAsync(
            $"""
            UPDATE wakeup_requests w
            SET items = (
                SELECT jsonb_agg(CASE WHEN item -> 'restrictedTo' ? {feature}
                                      THEN jsonb_set(item, ARRAY['restrictedTo'], (item -> 'restrictedTo') - {feature} || to_jsonb({retired}::text))
                                      ELSE item END ORDER BY position)
                FROM jsonb_array_elements(w.items) WITH ORDINALITY AS i(item, position))
            WHERE w.tenant_id = {tenant.TenantId} AND w.items @> jsonb_build_array(jsonb_build_object('restrictedTo', jsonb_build_array({feature}::text)))
            """,
            cancellationToken).ConfigureAwait(false);
    }
}
