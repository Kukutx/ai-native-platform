using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AiNative.Application.Common;
using AiNative.Contracts.Agents;
using AiNative.Contracts.Chat;
using AiNative.Contracts.Common;
using AiNative.Contracts.Governance;
using AiNative.Contracts.Objects;
using AiNative.Contracts.Platform;
using AiNative.Contracts.Realtime;
using AiNative.Contracts.Workflows;
using AiNative.Domain.Agents;
using AiNative.Domain.Common;
using AiNative.Domain.Governance;
using AiNative.Domain.Workflows;
using AiNative.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace AiNative.IntegrationTests;

/// <summary>
/// 限制访问的业务对象被智能体或工作流读写之后，运行过程、结果和审批单里也有它的内容，看不到它的人在这些地方同样看不到。
/// </summary>
public sealed class RestrictedContentTests(PostgresFixture postgres) : IntegrationTest(postgres)
{
    private const string Secret = "9317";

    [Fact]
    public async Task Agent_runs_and_approvals_hide_restricted_content_from_people_without_its_permission()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recordId = Guid.Empty;
        var turn = 0;
        Factory.Script.Handler = async (_, _) =>
        {
            switch (Interlocked.Increment(ref turn))
            {
                case 1:
                    await gate.Task;
                    return ScriptedModel.CallTool("objects_search_records", new Dictionary<string, object?> { ["object"] = "薪资" });
                case 2:
                    return ScriptedModel.CallTool("objects_delete_record", new Dictionary<string, object?> { ["object"] = "salary", ["recordId"] = recordId }, text: $"十二月的 {Secret} 录重了，需要删除。");
                default:
                    return ScriptedModel.Reply($"十二月是 {Secret}。");
            }
        };
        using var owner = Client((await RegisterAsync()).AccessToken);
        recordId = await SalaryAsync(owner);
        var agent = await StarterAgentAsync(owner);
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest
        {
            Name = agent.Name,
            Title = agent.Title,
            Permissions = [.. agent.Permissions, "objects.view.salary", "objects.manage.salary"],
        });
        var approver = await PostAsync<RoleDto>(owner, "/api/roles", new SaveRoleRequest { Key = "approver", Name = "审批人", Features = ["agents.view", "runs.view", "approvals.view", "approvals.decide", "objects.view", "objects.manage"] });
        var token = await AddMemberAsync(owner, "approver@example.com", approver.Id);
        using var outsider = Client(token);

        await PostAsync<WakeupDto>(owner, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "清理重复记录" });
        var run = (await EventuallyAsync(RunsAsync, r => r.Count == 1 && r[0].Status == RunStatus.Running))[0];
        await using var hub = Hub(token);
        var pushed = new List<RunEventDto>();
        hub.On<RunEventDto>(RealtimeMethods.RunEvent, e => { lock (pushed) { pushed.Add(e); } });
        await hub.StartAsync(Ct);
        await hub.InvokeAsync("SubscribeRun", run.Id, Ct);
        gate.SetResult();
        await EventuallyAsync(RunsAsync, r => r.Count == 1 && r[0].Status == RunStatus.Succeeded);
        await WaitForIdleAsync();

        // 能看的人看到完整过程；看不到薪资的人只看到有过这次运行。
        var full = await GetAsync<RunDetailDto>(owner, $"/api/runs/{run.Id}");
        full.Run.ContentHidden.Should().BeFalse();
        full.Run.Summary.Should().Contain(Secret);
        full.Events.Should().Contain(e => e.Type == RunEventType.ToolResult && e.Data.GetRawText().Contains(Secret));
        var hidden = await GetAsync<RunDetailDto>(outsider, $"/api/runs/{run.Id}");
        hidden.Run.ContentHidden.Should().BeTrue();
        hidden.Run.Steps.Should().Be(full.Run.Steps);
        hidden.Run.Summary.Should().BeNull();
        hidden.Events.Should().BeEmpty();
        hidden.Wakeup.Should().BeNull();
        (await TextAsync(outsider, "/api/runs")).Should().NotContain(Secret).And.Contain("\"contentHidden\":true");
        lock (pushed)
        {
            pushed.Select(e => e.Data.GetRawText()).Should().NotContain(d => d.Contains(Secret) || d.Contains("薪资") || d.Contains("salary"));
        }

        // 审批单同样：理由里写着金额，看不到薪资的人既看不到内容，也不能处理。
        (await GetAsync<List<ApprovalDto>>(owner, "/api/approvals")).Single().Rationale.Should().Contain(Secret);
        var blank = (await GetAsync<List<ApprovalDto>>(outsider, "/api/approvals")).Single();
        blank.ContentHidden.Should().BeTrue();
        blank.ActionKey.Should().Be("objects.delete_record");
        blank.Rationale.Should().BeNull();
        blank.Input.EnumerateObject().Should().BeEmpty();
        var refused = await outsider.PostAsJsonAsync($"/api/approvals/{blank.Id}/decision", new DecideApprovalRequest { Approve = true }, PlatformJson.Options, Ct);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PostAsync<PagedResult<ObjectRecordDto>>(owner, "/api/objects/salary/records/query", new QueryObjectRecordsRequest())).Total.Should().Be(1);

        // 批准以后智能体带着结果醒来，新的运行从一开始就带着同样的限制。
        var decided = await PostAsync<ApprovalDto>(owner, $"/api/approvals/{blank.Id}/decision", new DecideApprovalRequest { Approve = true, Note = $"{Secret} 确实重了" });
        decided.ExecutionError.Should().BeNull();
        decided.DecisionNote.Should().Contain(Secret);
        await EventuallyAsync(RunsAsync, r => r.Count == 2 && r.All(x => x.Status == RunStatus.Succeeded));
        (await RunsAsync()).Should().OnlyContain(r => r.RestrictedTo.SequenceEqual(new[] { "objects.view.salary" }));
        (await TextAsync(outsider, "/api/approvals")).Should().NotContain(Secret);
        (await TextAsync(outsider, "/api/runs")).Should().NotContain(Secret);
    }

    [Fact]
    public async Task Runs_that_never_touch_restricted_objects_stay_open()
    {
        var turn = 0;
        Factory.Script.Handler = (_, _) => Task.FromResult(Interlocked.Increment(ref turn) == 1
            ? ScriptedModel.CallTool("objects_list_types", new Dictionary<string, object?>())
            : ScriptedModel.Reply("看过了。"));
        using var owner = Client((await RegisterAsync()).AccessToken);
        await SalaryAsync(owner);
        await PostAsync<ObjectDefinitionDto>(owner, "/api/objects/definitions", new SaveObjectDefinitionRequest { Key = "equipment", Name = "设备", Fields = [] });
        var agent = await StarterAgentAsync(owner);
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest { Name = agent.Name, Title = agent.Title, Permissions = [.. agent.Permissions, "objects.view.salary"] });
        var viewer = (await GetAsync<List<RoleDto>>(owner, "/api/roles")).Single(r => r.Key == "viewer");
        using var outsider = Client(await AddMemberAsync(owner, "viewer@example.com", viewer.Id));

        await PostAsync<WakeupDto>(owner, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "看看有哪些业务对象" });
        var run = (await EventuallyAsync(RunsAsync, r => r.Count == 1 && r[0].Status == RunStatus.Succeeded))[0];

        // 总表里限制访问的对象只有标识，所以看过总表的运行仍然人人可看。
        var detail = await GetAsync<RunDetailDto>(outsider, $"/api/runs/{run.Id}");
        detail.Run.ContentHidden.Should().BeFalse();
        var types = detail.Events.Single(e => e.Type == RunEventType.ToolResult).Data.GetProperty("output");
        types.GetProperty("types").EnumerateArray().Select(t => t.GetProperty("key").GetString()).Should().Equal("equipment");
        types.GetProperty("restricted").EnumerateArray().Select(t => t.GetString()).Should().Equal("salary");
        types.GetRawText().Should().NotContain("薪资").And.NotContain("金额");

        // 单独查看它的定义、或者搜索时报出的名称，都算看过。
        var single = await InvokeAsync(owner, "objects.list_types", new { @object = "salary" });
        single.GetProperty("types").EnumerateArray().Single().GetProperty("name").GetString().Should().Be("薪资");
    }

    [Fact]
    public async Task A_failed_run_does_not_put_restricted_content_on_the_agent_card()
    {
        var turn = 0;
        Factory.Script.Handler = (_, _) => Interlocked.Increment(ref turn) == 1
            ? Task.FromResult(ScriptedModel.CallTool("objects_search_records", new Dictionary<string, object?> { ["object"] = "salary" }))
            : throw new InvalidOperationException($"模型服务出错，请求里有 {Secret}");
        using var owner = Client((await RegisterAsync()).AccessToken);
        await SalaryAsync(owner);
        var agent = await StarterAgentAsync(owner);
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest { Name = agent.Name, Title = agent.Title, Permissions = [.. agent.Permissions, "objects.view.salary"] });

        await PostAsync<WakeupDto>(owner, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "查一下" });
        var run = (await EventuallyAsync(RunsAsync, r => r.Count == 1 && r[0].Status == RunStatus.Failed))[0];

        run.Error.Should().Contain(Secret);
        (await StarterAgentAsync(owner)).LastError.Should().Be("上次执行失败，原因见执行记录。");
    }

    [Fact]
    public async Task Workflow_runs_hide_restricted_content_and_pass_the_restriction_on()
    {
        using var owner = Client((await RegisterAsync()).AccessToken);
        var recordId = await SalaryAsync(owner);
        var member = (await GetAsync<List<RoleDto>>(owner, "/api/roles")).Single(r => r.Key == "member");
        using var outsider = Client(await AddMemberAsync(owner, "member@example.com", member.Id));
        var child = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual("子流程", Step("note", "tasks.create", new { title = "收到" })));
        var parent = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual(
            "汇总",
            Step("read", "objects.get_record", new { @object = "salary", recordId }),
            Step("next", "workflows.run", new { workflowId = child.Id, input = new { amount = "{{ steps.read.output.values.amount }}" } }),
            new WorkflowStep
            {
                Key = "check",
                Name = "check",
                Kind = WorkflowStepKind.Branch,
                Branches = [new WorkflowBranch { Name = "偏高", When = "steps.read.output.values.amount > 5000", Steps = [Step("high", "tasks.create", new { title = "复核" })] }],
            }));
        var failing = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual("写错", Step("write", "objects.create_record", new { @object = "salary", title = $"错 {Secret}", values = new { nothing = Secret } })));
        var harmless = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual("普通", Step("note", "tasks.create", new { title = "普通任务" })));

        foreach (var workflow in new[] { parent, failing, harmless })
        {
            await PostAsync<WorkflowRunSummaryDto>(owner, $"/api/workflows/{workflow.Id}/runs", new { });
        }

        await WaitForIdleAsync();
        var runs = await WithDbAsync(db => db.WorkflowRuns.IgnoreQueryFilters().AsNoTracking().ToListAsync(Ct));
        runs.Should().HaveCount(4);
        runs.Single(r => r.WorkflowId == parent.Id).Status.Should().Be(WorkflowRunStatus.Succeeded);
        runs.Single(r => r.WorkflowId == failing.Id).Status.Should().Be(WorkflowRunStatus.Failed);
        foreach (var workflow in new[] { parent, child, failing })
        {
            var run = runs.Single(r => r.WorkflowId == workflow.Id);
            run.RestrictedTo.Should().Equal("objects.view.salary");
            var full = await TextAsync(owner, $"/api/workflows/runs/{run.Id}");
            full.Should().Contain(Secret);
            var hidden = await GetAsync<WorkflowRunDto>(outsider, $"/api/workflows/runs/{run.Id}");
            hidden.Summary.ContentHidden.Should().BeTrue();
            hidden.Summary.Error.Should().BeNull();
            hidden.StepRuns.Should().NotBeEmpty().And.OnlyContain(s => s.Input == null && s.Output == null && s.Error == null);
            hidden.Trigger.EnumerateObject().Should().BeEmpty();
            hidden.Input.EnumerateObject().Should().BeEmpty();
        }

        // 走了哪个分支也是内容（金额超过了多少），看不到薪资的人只看到最外层的步骤。
        var branched = runs.Single(r => r.WorkflowId == parent.Id).Id;
        (await GetAsync<WorkflowRunDto>(owner, $"/api/workflows/runs/{branched}")).StepRuns.Should().Contain(s => s.Path.Contains('.'));
        (await GetAsync<WorkflowRunDto>(outsider, $"/api/workflows/runs/{branched}")).StepRuns.Select(s => s.StepKey).Should().BeEquivalentTo(["read", "next", "check"]);

        // 工作流定义是作者自己写的，人人可看；运行列表和定义上的最近一次运行不能带出内容。
        (await TextAsync(outsider, "/api/workflows/runs")).Should().NotContain(Secret);
        var listed = await GetAsync<List<WorkflowDto>>(outsider, "/api/workflows");
        listed.Single(w => w.Id == failing.Id).LastRun!.ContentHidden.Should().BeTrue();
        listed.Single(w => w.Id == failing.Id).LastRun!.Error.Should().BeNull();
        listed.Single(w => w.Id == harmless.Id).LastRun!.ContentHidden.Should().BeFalse();

        var open = await GetAsync<WorkflowRunDto>(outsider, $"/api/workflows/runs/{runs.Single(r => r.WorkflowId == harmless.Id).Id}");
        open.Summary.ContentHidden.Should().BeFalse();
        open.StepRuns.Single().Output.Should().NotBeNull();
    }

    [Fact]
    public async Task Handing_over_restricted_content_to_another_agent_keeps_the_restriction()
    {
        AgentDto? colleague = null;
        var turn = 0;
        Factory.Script.Handler = (_, _) => Task.FromResult(Interlocked.Increment(ref turn) switch
        {
            1 => ScriptedModel.CallTool("objects_search_records", new Dictionary<string, object?> { ["object"] = "salary" }),
            2 => ScriptedModel.CallTool("agents_wake", new Dictionary<string, object?> { ["agentId"] = colleague!.Id, ["reason"] = $"核对 {Secret}" }),
            _ => ScriptedModel.Reply("好的。"),
        });
        using var owner = Client((await RegisterAsync()).AccessToken);
        await SalaryAsync(owner);
        var agent = await StarterAgentAsync(owner);
        colleague = await PostAsync<AgentDto>(owner, "/api/agents", new SaveAgentRequest { Name = "小核", Title = "核对", ReportsToId = agent.Id });
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest { Name = agent.Name, Title = agent.Title, Permissions = [.. agent.Permissions, "objects.view.salary"] });
        var viewer = (await GetAsync<List<RoleDto>>(owner, "/api/roles")).Single(r => r.Key == "viewer");
        using var outsider = Client(await AddMemberAsync(owner, "viewer@example.com", viewer.Id));

        await PostAsync<WakeupDto>(owner, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "找人核对" });
        var runs = await EventuallyAsync(RunsAsync, r => r.Count == 2 && r.All(x => x.Status == RunStatus.Succeeded));

        var handed = runs.Single(r => r.AgentId == colleague.Id);
        handed.RestrictedTo.Should().Equal("objects.view.salary");
        (await TextAsync(owner, $"/api/runs/{handed.Id}")).Should().Contain(Secret);
        (await TextAsync(outsider, $"/api/runs/{handed.Id}")).Should().NotContain(Secret);
    }

    [Fact]
    public async Task A_run_is_restricted_by_what_a_tool_returns_not_only_by_what_it_was_asked()
    {
        var recordId = Guid.Empty;
        var turn = 0;
        Factory.Script.Handler = (_, _) => Task.FromResult(Interlocked.Increment(ref turn) == 1
            ? ScriptedModel.CallTool("objects_get_record", new Dictionary<string, object?> { ["object"] = "contract", ["recordId"] = recordId })
            : ScriptedModel.Reply("看过了。"));
        using var owner = Client((await RegisterAsync()).AccessToken);
        recordId = await ContractAsync(owner, await SalaryAsync(owner));
        var agent = await StarterAgentAsync(owner);
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest { Name = agent.Name, Title = agent.Title, Permissions = [.. agent.Permissions, "objects.view.salary"] });

        await PostAsync<WakeupDto>(owner, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "看看合同" });

        (await EventuallyAsync(RunsAsync, r => r.Count == 1 && r[0].Status == RunStatus.Succeeded))[0].RestrictedTo.Should().Equal("objects.view.salary");
    }

    [Fact]
    public async Task A_confirmed_action_restricts_the_conversation()
    {
        var recordId = Guid.Empty;
        Factory.Script.Handler = (messages, _) => Task.FromResult(ScriptedModel.HasToolResult(messages)
            ? ScriptedModel.Reply("等你确认。")
            : ScriptedModel.CallTool("objects_delete_record", new Dictionary<string, object?> { ["object"] = "salary", ["recordId"] = recordId }));
        using var owner = Client((await RegisterAsync()).AccessToken);
        recordId = await SalaryAsync(owner);
        var conversation = await PostAsync<ConversationDto>(owner, "/api/conversations", new CreateConversationRequest());
        await (await owner.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new SendMessageRequest { Text = "删掉重复的那条" }, PlatformJson.Options, Ct)).Content.ReadAsStringAsync(Ct);
        var message = (await GetAsync<List<ChatMessageDto>>(owner, $"/api/conversations/{conversation.Id}/messages")).Single(m => m.ToolCalls.Count == 1);
        message.ToolCalls[0].Status.Should().Be("needs_confirmation");

        await PostAsync<ToolCallDto>(owner, $"/api/conversations/{conversation.Id}/tool-calls/confirmation", new ConfirmToolCallRequest { MessageId = message.Id, CallId = message.ToolCalls[0].CallId, Approve = true });

        (await WithDbAsync(db => db.Conversations.IgnoreQueryFilters().AsNoTracking().SingleAsync(Ct))).RestrictedTo.Should().Equal("objects.view.salary");
    }

    [Fact]
    public async Task An_approved_action_passes_the_restriction_on()
    {
        WorkflowDto? child = null;
        var turn = 0;
        Factory.Script.Handler = (_, _) => Task.FromResult(Interlocked.Increment(ref turn) switch
        {
            1 => ScriptedModel.CallTool("objects_search_records", new Dictionary<string, object?> { ["object"] = "salary" }),
            2 => ScriptedModel.CallTool("workflows_run", new Dictionary<string, object?> { ["workflowId"] = child!.Id, ["input"] = new { amount = Secret } }),
            _ => ScriptedModel.Reply("好的。"),
        });
        using var owner = Client((await RegisterAsync()).AccessToken);
        await SalaryAsync(owner);
        child = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual("登记", Step("note", "tasks.create", new { title = "收到" })));
        var agent = await StarterAgentAsync(owner);
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest { Name = agent.Name, Title = agent.Title, Permissions = [.. agent.Permissions, "objects.view.salary", "workflows.run"] });
        var member = (await GetAsync<List<RoleDto>>(owner, "/api/roles")).Single(r => r.Key == "member");
        using var outsider = Client(await AddMemberAsync(owner, "member@example.com", member.Id));

        await PostAsync<WakeupDto>(owner, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "登记工资" });
        var approval = (await EventuallyAsync(() => GetAsync<List<ApprovalDto>>(owner, "/api/approvals?status=pending"), a => a.Count == 1)).Single();
        (await PostAsync<ApprovalDto>(owner, $"/api/approvals/{approval.Id}/decision", new DecideApprovalRequest { Approve = true })).ExecutionError.Should().BeNull();
        await WaitForIdleAsync();

        var run = await WithDbAsync(db => db.WorkflowRuns.IgnoreQueryFilters().AsNoTracking().SingleAsync(Ct));
        run.InputJson.Should().Contain(Secret);
        run.RestrictedTo.Should().Equal("objects.view.salary");
        (await TextAsync(outsider, $"/api/workflows/runs/{run.Id}")).Should().NotContain(Secret);
    }

    [Fact]
    public async Task What_a_step_reads_restricts_the_steps_after_it()
    {
        using var owner = Client((await RegisterAsync()).AccessToken);
        var secret = await SalaryAsync(owner);
        await PostAsync<ObjectDefinitionDto>(owner, "/api/objects/definitions", new SaveObjectDefinitionRequest { Key = "bonus", Name = "奖金", Restricted = true, Fields = [] });

        var contract = await ContractAsync(owner, secret);
        var child = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual("子流程", Step("note", "tasks.create", new { title = "收到" })));
        var parent = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual(
            "汇总",
            Step("read", "objects.get_record", new { @object = "contract", recordId = contract }),
            Step("next", "workflows.run", new { workflowId = child.Id, input = new { title = "{{ steps.read.output.title }}" } }),
            Step("other", "objects.create_record", new { @object = "bonus", title = "年终" })));

        await PostAsync<WorkflowRunSummaryDto>(owner, $"/api/workflows/{parent.Id}/runs", new { });
        await WaitForIdleAsync();

        var runs = await WithDbAsync(db => db.WorkflowRuns.IgnoreQueryFilters().AsNoTracking().ToListAsync(Ct));
        runs.Should().OnlyContain(r => r.Status == WorkflowRunStatus.Succeeded);
        runs.Single(r => r.WorkflowId == child.Id).RestrictedTo.Should().Equal("objects.view.salary");
        runs.Single(r => r.WorkflowId == parent.Id).RestrictedTo.Should().BeEquivalentTo(["objects.view.salary", "objects.view.bonus"]);
    }

    [Fact]
    public async Task A_conversation_passes_the_restriction_on_to_agents_and_workflows()
    {
        AgentDto? colleague = null;
        WorkflowDto? workflow = null;
        const string question = "查十二月的薪资，让小核核对，再登记";
        Factory.Script.Handler = (messages, _) => Task.FromResult(!messages.Any(m => m.Text.Contains(question, StringComparison.Ordinal))
            ? ScriptedModel.Reply("好的。")
            : messages.Count(m => m.Role == ChatRole.Tool) switch
            {
                0 => ScriptedModel.CallTool("objects_search_records", new Dictionary<string, object?> { ["object"] = "salary" }),
                1 => ScriptedModel.CallTool("agents_wake", new Dictionary<string, object?> { ["agentId"] = colleague!.Id, ["reason"] = $"核对 {Secret}" }),
                2 => ScriptedModel.CallTool("workflows_run", new Dictionary<string, object?> { ["workflowId"] = workflow!.Id, ["input"] = new { amount = Secret } }),
                _ => ScriptedModel.Reply("交代好了。"),
            });
        using var owner = Client((await RegisterAsync()).AccessToken);
        await SalaryAsync(owner);
        colleague = await PostAsync<AgentDto>(owner, "/api/agents", new SaveAgentRequest { Name = "小核", Title = "核对" });
        workflow = await PostAsync<WorkflowDto>(owner, "/api/workflows", Manual("登记", Step("note", "tasks.create", new { title = "收到" })));
        var viewer = (await GetAsync<List<RoleDto>>(owner, "/api/roles")).Single(r => r.Key == "viewer");
        using var outsider = Client(await AddMemberAsync(owner, "viewer@example.com", viewer.Id));

        var conversation = await PostAsync<ConversationDto>(owner, "/api/conversations", new CreateConversationRequest());
        (await (await owner.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new SendMessageRequest { Text = question }, PlatformJson.Options, Ct)).Content.ReadAsStringAsync(Ct)).Should().Contain("\"done\"");
        var pending = (await GetAsync<List<ChatMessageDto>>(owner, $"/api/conversations/{conversation.Id}/messages"))
            .SelectMany(m => m.ToolCalls.Select(c => (Message: m.Id, Call: c))).Where(c => c.Call.Status == "needs_confirmation").ToList();
        foreach (var (message, call) in pending)
        {
            (await PostAsync<ToolCallDto>(owner, $"/api/conversations/{conversation.Id}/tool-calls/confirmation", new ConfirmToolCallRequest { MessageId = message, CallId = call.CallId, Approve = true })).Status.Should().Be("succeeded");
        }

        await WaitForIdleAsync();
        var run = (await RunsAsync()).Single();
        run.RestrictedTo.Should().Equal("objects.view.salary");
        (await TextAsync(owner, $"/api/runs/{run.Id}")).Should().Contain(Secret);
        (await TextAsync(outsider, $"/api/runs/{run.Id}")).Should().NotContain(Secret);
        var started = await WithDbAsync(db => db.WorkflowRuns.IgnoreQueryFilters().AsNoTracking().SingleAsync(Ct));
        started.InputJson.Should().Contain(Secret);
        started.RestrictedTo.Should().Equal("objects.view.salary");
    }

    [Fact]
    public async Task A_new_object_under_an_old_key_opens_neither_itself_nor_the_old_records()
    {
        var turn = 0;
        Factory.Script.Handler = (_, _) => Task.FromResult(Interlocked.Increment(ref turn) == 1
            ? ScriptedModel.CallTool("objects_search_records", new Dictionary<string, object?> { ["object"] = "salary" })
            : ScriptedModel.Reply($"十二月是 {Secret}。"));
        using var owner = Client((await RegisterAsync()).AccessToken);
        await SalaryAsync(owner);
        var agent = await StarterAgentAsync(owner);
        await PutAsync<AgentDto>(owner, $"/api/agents/{agent.Id}", new SaveAgentRequest { Name = agent.Name, Title = agent.Title, Permissions = [.. agent.Permissions, "objects.view.salary"] });
        var role = await PostAsync<RoleDto>(owner, "/api/roles", new SaveRoleRequest { Key = "payroll", Name = "薪资", Features = ["agents.view", "runs.view", "objects.view", "objects.view.salary"] });
        using var payroll = Client(await AddMemberAsync(owner, "payroll@example.com", role.Id));
        await PostAsync<WakeupDto>(owner, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "查一下" });
        var run = (await EventuallyAsync(RunsAsync, r => r.Count == 1 && r[0].Status == RunStatus.Succeeded))[0];
        (await TextAsync(payroll, $"/api/runs/{run.Id}")).Should().Contain(Secret);

        // 删除对象时有人正开着角色编辑页，之后又保存，把已经收回的权限写了回去。
        var salary = (await GetAsync<List<ObjectDefinitionDto>>(owner, "/api/objects/definitions")).Single();
        (await owner.DeleteAsync(new Uri($"/api/objects/definitions/{salary.Id}", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE roles SET features = features || ARRAY['objects.view.salary'] WHERE id = {role.Id}", Ct));
        await WithDbAsync(db => db.Database.ExecuteSqlAsync($$"""UPDATE wakeup_requests SET items = '[{"source": "on_demand", "reason": "甲", "requestedAt": "2026-12-24T08:00:00+00:00", "restrictedTo": ["objects.view.other", "objects.view.salary"]}, {"source": "on_demand", "reason": "乙", "requestedAt": "2026-12-24T08:00:00+00:00", "restrictedTo": []}]'""", Ct));

        await SalaryAsync(owner);
        (await GetAsync<List<ObjectDefinitionDto>>(payroll, "/api/objects/definitions")).Should().BeEmpty();
        var renewed = await PutAsync<RoleDto>(owner, $"/api/roles/{role.Id}", new SaveRoleRequest { Key = "payroll", Name = "薪资", Features = ["agents.view", "runs.view", "objects.view", "objects.view.salary"] });
        renewed.Features.Should().Contain("objects.view.salary");
        (await GetAsync<List<ObjectDefinitionDto>>(payroll, "/api/objects/definitions")).Should().ContainSingle();
        (await TextAsync(payroll, $"/api/runs/{run.Id}")).Should().NotContain(Secret);
        (await TextAsync(owner, $"/api/runs/{run.Id}")).Should().Contain(Secret);

        var items = (await WithDbAsync(db => db.WakeupRequests.IgnoreQueryFilters().AsNoTracking().SingleAsync(Ct))).Items;
        items.Select(i => i.Reason).Should().Equal("甲", "乙");
        items[0].RestrictedTo.Should().HaveCount(2).And.Contain("objects.view.other").And.NotContain("objects.view.salary").And.Contain(f => f.StartsWith("objects.view.salary."));
        items[1].RestrictedTo.Should().BeEmpty();
    }

    [Fact]
    public async Task Change_notifications_do_not_carry_the_id_of_a_restricted_record()
    {
        using var owner = Client((await RegisterAsync()).AccessToken);
        var viewer = (await GetAsync<List<RoleDto>>(owner, "/api/roles")).Single(r => r.Key == "viewer");
        await using var hub = Hub(await AddMemberAsync(owner, "viewer@example.com", viewer.Id));
        var changes = new List<RealtimeChangeDto>();
        hub.On<RealtimeChangeDto>(RealtimeMethods.Change, c => { lock (changes) { changes.Add(c); } });
        await hub.StartAsync(Ct);

        var secret = await SalaryAsync(owner);
        await PostAsync<ObjectDefinitionDto>(owner, "/api/objects/definitions", new SaveObjectDefinitionRequest { Key = "equipment", Name = "设备", Fields = [] });
        var open = await PostAsync<ObjectRecordDto>(owner, "/api/objects/equipment/records", new SaveObjectRecordRequest { Title = "塔吊", Values = new Dictionary<string, JsonElement>() });

        List<Guid> Records()
        {
            lock (changes) { return [.. changes.Where(c => c.Entity == "object_record").Select(c => c.Id)]; }
        }

        (await EventuallyAsync(() => Task.FromResult(Records()), r => r.Contains(open.Id))).Should().Contain(Guid.Empty).And.NotContain(secret);
    }

    /// <summary>
    /// 人人可看的「合同」，关联着一条薪资：读它的结果里带着那条薪资的标题，而参数里看不出来。返回合同的 ID。
    /// </summary>
    private static async Task<Guid> ContractAsync(HttpClient owner, Guid salary)
    {
        await PostAsync<ObjectDefinitionDto>(owner, "/api/objects/definitions", new SaveObjectDefinitionRequest
        {
            Key = "contract",
            Name = "合同",
            Fields = [new SaveObjectFieldItem { Key = "pay", Label = "薪资", Type = CustomFieldType.Link, LinkTarget = "object.salary" }],
        });
        return (await PostAsync<ObjectRecordDto>(owner, "/api/objects/contract/records", new SaveObjectRecordRequest
        {
            Title = "合同甲",
            Values = new Dictionary<string, JsonElement> { ["pay"] = JsonSerializer.SerializeToElement(salary) },
        })).Id;
    }

    /// <summary>
    /// 限制访问的「薪资」和一条记录，返回记录的 ID。
    /// </summary>
    private static async Task<Guid> SalaryAsync(HttpClient owner)
    {
        await PostAsync<ObjectDefinitionDto>(owner, "/api/objects/definitions", new SaveObjectDefinitionRequest
        {
            Key = "salary",
            Name = "薪资",
            Restricted = true,
            Fields = [new SaveObjectFieldItem { Key = "amount", Label = "金额", Type = CustomFieldType.Number }],
        });
        var record = await PostAsync<ObjectRecordDto>(owner, "/api/objects/salary/records", new SaveObjectRecordRequest
        {
            Title = "十二月",
            Values = new Dictionary<string, JsonElement> { ["amount"] = JsonSerializer.SerializeToElement(9317) },
        });
        return record.Id;
    }

    private static SaveWorkflowRequest Manual(string name, params WorkflowStep[] steps) => new()
    {
        Name = name,
        Trigger = new WorkflowTriggerDto { Kind = WorkflowTriggerKind.Manual },
        Steps = steps,
    };

    private static WorkflowStep Step(string key, string action, object input)
        => new() { Key = key, Name = key, Kind = WorkflowStepKind.Action, ActionKey = action, Input = JsonSerializer.SerializeToElement(input) };

    private static Task<string> TextAsync(HttpClient client, string url) => client.GetStringAsync(new Uri(url, UriKind.Relative), Ct);

    private HubConnection Hub(string token) => new HubConnectionBuilder()
        .WithUrl(new Uri(Factory.Server.BaseAddress, "/hubs/realtime"), options =>
        {
            options.HttpMessageHandlerFactory = _ => Factory.Server.CreateHandler();
            options.Transports = HttpTransportType.LongPolling;
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
        })
        .AddJsonProtocol(options => PlatformJson.Apply(options.PayloadSerializerOptions))
        .Build();
}
