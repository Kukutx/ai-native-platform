using AiNative.Application.Access;
using AiNative.Domain.Workflows;
using AiNative.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AiNative.Infrastructure.Access;

internal sealed class RestrictionStore(AppDbContext db) : IRestrictionStore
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
}
