using System.Net;
using AiNative.Application.Tenancy;
using AiNative.Domain.Common;
using AiNative.Infrastructure.Persistence;
using AiNative.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AiNative.IntegrationTests;

/// <summary>
/// 启动时自动迁移：连接串指向的数据库还不存在时（全新的 PostgreSQL），应用要自己建库再迁移。
/// </summary>
public sealed class StartupMigrationTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Creates_the_database_when_it_does_not_exist_yet()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = new NpgsqlConnectionStringBuilder(postgres.AdminConnectionString)
        {
            Database = $"it_missing_{Guid.NewGuid():N}"[..24],
        }.ConnectionString;

        try
        {
            await using var factory = new ApiFactory(connectionString);
            using var client = factory.CreateClient();

            var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct);

            ready.StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await postgres.DropDatabaseAsync(connectionString);
        }
    }

    [Fact]
    public async Task Instances_starting_together_create_and_migrate_the_database_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = new NpgsqlConnectionStringBuilder(postgres.AdminConnectionString)
        {
            Database = $"it_missing_{Guid.NewGuid():N}"[..24],
        }.ConnectionString;

        try
        {
            await using var first = new ApiFactory(connectionString);
            await using var second = new ApiFactory(connectionString);
            await Task.WhenAll(Task.Run(() => first.Server, ct), Task.Run(() => second.Server, ct));
            using var firstClient = first.CreateClient();
            using var secondClient = second.CreateClient();

            (await firstClient.GetAsync(new Uri("/health/ready", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await secondClient.GetAsync(new Uri("/health/ready", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await postgres.DropDatabaseAsync(connectionString);
        }
    }

    /// <summary>
    /// 有数据的空间升级到有业务对象的版本：内置角色和智能体补上权限，自建角色、已终止的智能体不动，旧的审批单照常能读。
    /// </summary>
    [Fact]
    public async Task Upgrading_an_existing_space_grants_the_business_object_permissions()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await postgres.CreateDatabaseAsync();
        try
        {
            var tenant = new TenantContext();
            var options = new DbContextOptionsBuilder<AppDbContext>();
            PersistenceSetup.Configure(options, connectionString);
            await using var db = new AppDbContext(options.Options, tenant, TimeProvider.System);
            var migrations = db.Database.GetMigrations().ToList();
            await db.Database.MigrateAsync(migrations[migrations.FindIndex(m => m.EndsWith("_BusinessObjects", StringComparison.Ordinal)) - 1], ct);

            var tenantId = Guid.NewGuid();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO tenants (id, name, slug, work_item_sequence, created_at, updated_at) VALUES ({tenantId}, '老空间', 'old', 0, now(), now());
                INSERT INTO roles (id, tenant_id, key, name, features, is_system, created_at, updated_at) VALUES
                    (gen_random_uuid(), {tenantId}, 'member', '成员', ARRAY['tasks.*'], true, now(), now()),
                    (gen_random_uuid(), {tenantId}, 'viewer', '只读', ARRAY['tasks.view'], true, now(), now()),
                    (gen_random_uuid(), {tenantId}, 'custom', '自建', ARRAY['tasks.*'], false, now(), now());
                INSERT INTO agents (id, tenant_id, name, title, instructions, model_provider, model, monthly_budget_usd, heartbeat_interval_seconds, permissions, approval_required_actions, status, created_at, updated_at)
                SELECT gen_random_uuid(), {tenantId}, a.name, '', '', 'x', 'x', 0, 0, a.permissions, ARRAY[]::text[], a.status, now(), now()
                FROM (VALUES ('首席', ARRAY['agents.manage', 'tasks.view'], 'Idle'), ('一般', ARRAY['tasks.view'], 'Paused'), ('离职', ARRAY['tasks.view'], 'Terminated')) AS a(name, permissions, status);
                INSERT INTO approvals (id, tenant_id, action_key, input_json, status, requested_by_kind, created_at, updated_at)
                VALUES (gen_random_uuid(), {tenantId}, 'agents.hire', jsonb_build_object(), 'Pending', 'System', now(), now());
                """, ct);
            await db.Database.MigrateAsync(cancellationToken: ct);

            tenant.Enter(tenantId, Actor.System, []);
            var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Key, r => r.Features, ct);
            roles["member"].Should().Equal("tasks.*", "objects.view", "objects.manage");
            roles["viewer"].Should().Equal("tasks.view", "objects.view");
            roles["custom"].Should().Equal("tasks.*");
            var agents = await db.Agents.AsNoTracking().ToDictionaryAsync(a => a.Name, a => a.Permissions, ct);
            agents["首席"].Should().Equal("agents.manage", "tasks.view", "objects.view", "objects.manage", "objects.configure");
            agents["一般"].Should().Equal("tasks.view", "objects.view");
            agents["离职"].Should().Equal("tasks.view");
            (await db.Approvals.AsNoTracking().SingleAsync(ct)).RestrictedTo.Should().BeEmpty();
        }
        finally
        {
            await postgres.DropDatabaseAsync(connectionString);
        }
    }

    /// <summary>
    /// 升级到有默认货币的版本：空间按自己用得最多的货币来，没有金额的是 CNY，RMB 换成标准代码。
    /// </summary>
    [Fact]
    public async Task Upgrading_an_existing_space_takes_the_currency_it_uses_most()
    {
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await postgres.CreateDatabaseAsync();
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>();
            PersistenceSetup.Configure(options, connectionString);
            await using var db = new AppDbContext(options.Options, new TenantContext(), TimeProvider.System);
            var migrations = db.Database.GetMigrations().ToList();
            await db.Database.MigrateAsync(migrations[migrations.FindIndex(m => m.EndsWith("_TenantDefaultCurrency", StringComparison.Ordinal)) - 1], ct);

            foreach (var (slug, currencies) in new (string, string[])[] { ("euro", ["EUR", "EUR", "CNY"]), ("tie", ["EUR", "CNY"]), ("rmb", ["RMB", "RMB", "USD"]), ("empty", []) })
            {
                var tenantId = Guid.NewGuid();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO tenants (id, name, slug, work_item_sequence, created_at, updated_at) VALUES ({tenantId}, {slug}, {slug}, 0, now(), now());
                    INSERT INTO erp_products (id, tenant_id, sku, name, unit, category, description, price, currency, track_inventory, is_active, created_by_kind, created_at, updated_at)
                    SELECT gen_random_uuid(), {tenantId}, 'P' || n, '产品', '件', '', '', 10, c, true, true, 'System', now(), now() FROM unnest({currencies}) WITH ORDINALITY AS u(c, n);
                    INSERT INTO erp_products (id, tenant_id, sku, name, unit, category, description, currency, track_inventory, is_active, created_by_kind, created_at, updated_at)
                    SELECT gen_random_uuid(), {tenantId}, 'N' || n, '没有价格', '件', '', '', 'GBP', true, true, 'System', now(), now() FROM generate_series(1, 5) n;
                    """, ct);
            }

            await db.Database.MigrateAsync(cancellationToken: ct);

            (await db.Tenants.AsNoTracking().ToDictionaryAsync(t => t.Slug, t => t.DefaultCurrency, ct)).Should().BeEquivalentTo(
                new Dictionary<string, string> { ["euro"] = "EUR", ["tie"] = "CNY", ["rmb"] = "CNY", ["empty"] = "CNY" });
            (await db.ErpProducts.IgnoreQueryFilters().AsNoTracking().Select(x => x.Currency).Distinct().ToListAsync(ct)).Should().BeEquivalentTo(["EUR", "CNY", "USD", "GBP"]);
        }
        finally
        {
            await postgres.DropDatabaseAsync(connectionString);
        }
    }
}
