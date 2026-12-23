using System.Net;
using System.Net.Http.Json;
using AiNative.Application.Common;
using AiNative.Contracts.Agents;
using AiNative.Contracts.Governance;
using AiNative.Domain.Agents;
using AiNative.Domain.Common;
using AiNative.Domain.Governance;
using AiNative.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace AiNative.IntegrationTests;

/// <summary>
/// 长期没人处理的审批到期关闭。本类的宿主不跑调度器，准备好数据后再启动会巡检的实例。
/// </summary>
public sealed class ApprovalExpiryTests(PostgresFixture postgres) : IntegrationTest(postgres)
{
    private static readonly Dictionary<string, string> Sweeping = new() { ["Scheduler:Enabled"] = "true" };

    protected override IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string> { ["Scheduler:Enabled"] = "false" };

    [Fact]
    public async Task A_request_nobody_decided_for_a_month_is_closed_without_running_and_its_agent_is_told()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var agent = await StarterAgentAsync(client);
        var old = await RequestAsync(auth.Session.Tenant.Id, agent.Id, daysAgo: 31);
        var recent = await RequestAsync(auth.Session.Tenant.Id, agent.Id, daysAgo: 29);

        await using var sweeping = StartPeer(Sweeping);
        var closed = await EventuallyAsync(() => ApprovalAsync(old), a => a.Status != ApprovalStatus.Pending);

        closed.Should().Match<Approval>(a => a.Status == ApprovalStatus.Rejected && a.DecidedByUserId == null && a.ResultJson == null && a.ExecutionError == null && a.DecisionNote == "超过 30 天没有人处理，已自动关闭");
        (await ApprovalAsync(recent)).Status.Should().Be(ApprovalStatus.Pending);
        var late = await client.PostAsJsonAsync($"/api/approvals/{old}/decision", new DecideApprovalRequest { Approve = true }, PlatformJson.Options, Ct);
        late.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await GetAsync<List<AgentDto>>(client, "/api/agents")).Should().ContainSingle("过期的申请不会执行");
        (await ToldAsync(agent.Id)).Should().ContainSingle(i => i.ApprovalId == old).Which.Reason.Should().Contain("没有执行");
    }

    [Fact]
    public async Task A_decision_made_while_the_request_is_being_closed_stands()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var agent = await StarterAgentAsync(client);
        var id = await RequestAsync(auth.Session.Tenant.Id, agent.Id, daysAgo: 31);
        await using var sweeping = await WithDbAsync(async db =>
        {
            // 成员的批准已写入、还没提交：巡检仍看到"待审批"，它的更新要等这一行的锁。
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await db.Approvals.IgnoreQueryFilters().Where(a => a.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApprovalStatus.Approved).SetProperty(a => a.DecidedAt, DateTimeOffset.UtcNow).SetProperty(a => a.ResultJson, "null"), Ct);
            var peer = StartPeer(Sweeping);
            await EventuallyAsync(
                () => WithDbAsync(other => other.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'""").SingleAsync(Ct)),
                waiting => waiting > 0);
            await transaction.CommitAsync(Ct);
            return peer;
        });

        // 之后又过期的一条被关闭，说明上面那次更新已经处理完。
        var next = await RequestAsync(auth.Session.Tenant.Id, agent.Id, daysAgo: 31);
        await EventuallyAsync(() => ApprovalAsync(next), a => a.Status == ApprovalStatus.Rejected);
        (await ApprovalAsync(id)).Should().Match<Approval>(a => a.Status == ApprovalStatus.Approved && a.DecisionNote == null);
        (await ToldAsync(agent.Id)).Should().NotContain(i => i.ApprovalId == id, "已批准的申请不能又通知说没有执行");
    }

    [Fact]
    public async Task A_request_that_cannot_be_closed_does_not_hold_up_the_others()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var agent = await StarterAgentAsync(client);
        // 前后各一条正常的，无论先处理哪一条，出错的那条都有机会挡住别人。
        var before = await RequestAsync(auth.Session.Tenant.Id, agent.Id, daysAgo: 33);
        var broken = await RequestAsync(auth.Session.Tenant.Id, agent.Id, daysAgo: 32, actionKey: "broken");
        var after = await RequestAsync(auth.Session.Tenant.Id, agent.Id, daysAgo: 31);
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE approvals ADD CONSTRAINT cannot_be_closed CHECK (action_key <> 'broken' OR status = 'Pending')", Ct));

        await using var sweeping = StartPeer(Sweeping);
        await EventuallyAsync(() => ApprovalAsync(before), a => a.Status == ApprovalStatus.Rejected);
        await EventuallyAsync(() => ApprovalAsync(after), a => a.Status == ApprovalStatus.Rejected);

        (await ApprovalAsync(broken)).Status.Should().Be(ApprovalStatus.Pending);
    }

    private async Task<List<WakeupItem>> ToldAsync(Guid agentId)
        => [.. (await WithDbAsync(db => db.WakeupRequests.IgnoreQueryFilters().AsNoTracking().Where(w => w.AgentId == agentId).ToListAsync(Ct))).SelectMany(w => w.Items)];

    private Task<Approval> ApprovalAsync(Guid id)
        => WithDbAsync(db => db.Approvals.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == id, Ct));

    private Task<Guid> RequestAsync(Guid tenantId, Guid agentId, int daysAgo, string actionKey = "agents.hire") => WithDbAsync(async db =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(Ct);
        var approval = new Approval { TenantId = tenantId, ActionKey = actionKey, InputJson = """{ "name": "小研", "title": "研究员", "instructions": "负责市场调研。" }""", RequestedBy = Actor.ForAgent(agentId) };
        db.Approvals.Add(approval);
        await db.SaveChangesAsync(Ct);
        await db.Approvals.IgnoreQueryFilters().Where(a => a.Id == approval.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, DateTimeOffset.UtcNow.AddDays(-daysAgo)), Ct);
        await transaction.CommitAsync(Ct);
        return approval.Id;
    });
}
