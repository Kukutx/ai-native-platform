using System.Net.Http.Json;
using AiNative.Application.Common;
using AiNative.Contracts.Chat;
using AiNative.Contracts.Work;
using AiNative.Contracts.Workflows;
using AiNative.Domain.Agents;
using AiNative.Domain.Workflows;
using AiNative.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace AiNative.IntegrationTests;

/// <summary>
/// 主模型出故障时，智能体、对话和工作流都改用配置的备用模型，用量和花费记在备用模型名下。
/// </summary>
public sealed class ModelFallbackTests(PostgresFixture postgres) : IntegrationTest(postgres)
{
    private const string Spare = "spare";
    private const string SpareModel = "spare-model";

    protected override IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>
    {
        [$"Ai:Providers:{ApiFactory.Provider}:Fallbacks:0:Provider"] = Spare,
        [$"Ai:Providers:{ApiFactory.Provider}:Fallbacks:0:Model"] = SpareModel,
        [$"Ai:Providers:{Spare}:Kind"] = ApiFactory.Provider,
        [$"Ai:Pricing:{SpareModel}:InputPerMillion"] = "30",
    };

    [Fact]
    public async Task A_refused_model_step_fails_instead_of_passing_on_an_empty_answer()
    {
        Factory.Script.Handler = (_, _) =>
        {
            var refused = ScriptedModel.Reply(string.Empty);
            refused.FinishReason = ChatFinishReason.ContentFilter;
            return Task.FromResult(refused);
        };
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var workflow = await PostAsync<WorkflowDto>(client, "/api/workflows", new SaveWorkflowRequest
        {
            Name = "总结",
            Trigger = new WorkflowTriggerDto { Kind = WorkflowTriggerKind.Manual },
            Steps = [new WorkflowStep { Key = "sum", Name = "总结", Kind = WorkflowStepKind.Llm, Prompt = "总结一下" }],
        });

        var started = await PostAsync<WorkflowRunSummaryDto>(client, $"/api/workflows/{workflow.Id}/runs", new StartWorkflowRunRequest());
        var finished = await EventuallyAsync(
            () => GetAsync<WorkflowRunDto>(client, $"/api/workflows/runs/{started.Id}"),
            r => r.Summary.Status is WorkflowRunStatus.Succeeded or WorkflowRunStatus.Failed);

        finished.Summary.Status.Should().Be(WorkflowRunStatus.Failed);
        finished.StepRuns.Should().ContainSingle().Which.Error.Should().Contain("拒绝了");
        (await WithDbAsync(db => db.CostEvents.IgnoreQueryFilters().CountAsync(Ct))).Should().Be(1, "被拒绝的那次也算用量");
    }

    [Fact]
    public async Task Agents_chat_and_workflows_go_on_with_the_spare_model_and_its_price()
    {
        Factory.Script.Handler = (_, options) => options?.ModelId == ApiFactory.Model
            ? throw new HttpRequestException("overloaded")
            : Task.FromResult(ScriptedModel.Reply("备用模型的回答。"));
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var agent = await StarterAgentAsync(client);

        await PostAsync<WorkItemDto>(client, "/api/work-items", new CreateWorkItemRequest { Title = "写周报", AssigneeAgentId = agent.Id });
        var run = (await EventuallyAsync(RunsAsync, r => r.Count == 1 && r[0].IsFinished))[0];

        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        var reply = await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new SendMessageRequest { Text = "你好" }, PlatformJson.Options, Ct);
        var streamed = await reply.Content.ReadAsStringAsync(Ct);

        var workflow = await PostAsync<WorkflowDto>(client, "/api/workflows", new SaveWorkflowRequest
        {
            Name = "总结",
            Trigger = new WorkflowTriggerDto { Kind = WorkflowTriggerKind.Manual },
            Steps = [new WorkflowStep { Key = "sum", Name = "总结", Kind = WorkflowStepKind.Llm, Prompt = "总结一下" }],
        });
        var started = await PostAsync<WorkflowRunSummaryDto>(client, $"/api/workflows/{workflow.Id}/runs", new StartWorkflowRunRequest());
        var finished = await EventuallyAsync(
            () => GetAsync<WorkflowRunDto>(client, $"/api/workflows/runs/{started.Id}"),
            r => r.Summary.Status is WorkflowRunStatus.Succeeded or WorkflowRunStatus.Failed);

        run.Should().Match<HeartbeatRun>(r => r.Status == RunStatus.Succeeded && r.Provider == Spare && r.Model == SpareModel && r.CostUsd == 0.003m);
        streamed.Should().Contain("备用模型的回答");
        finished.Summary.Status.Should().Be(WorkflowRunStatus.Succeeded);
        var costs = await WithDbAsync(db => db.CostEvents.IgnoreQueryFilters().AsNoTracking().ToListAsync(Ct));
        costs.Should().HaveCount(3).And.OnlyContain(c => c.Provider == Spare && c.Model == SpareModel && c.CostUsd == 0.003m);
        (await WithDbAsync(db => db.Agents.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == agent.Id, Ct))).Model
            .Should().Be(ApiFactory.Model, "只是这一次换了模型，智能体的设置不变");
    }
}
