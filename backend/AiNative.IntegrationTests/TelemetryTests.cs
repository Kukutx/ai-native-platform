using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AiNative.Application.Common;
using AiNative.Contracts.Agents;
using AiNative.Contracts.Chat;
using AiNative.Contracts.Workflows;
using AiNative.Domain.Workflows;
using AiNative.IntegrationTests.Infrastructure;
using AwesomeAssertions.Execution;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Npgsql;
using OpenTelemetry.Trace;

namespace AiNative.IntegrationTests;

public sealed class TelemetryTests(PostgresFixture postgres) : IntegrationTest(postgres)
{
    private readonly SynchronizedList _spans = new();

    [Fact]
    public async Task One_turn_and_one_agent_run_can_be_followed_without_their_content()
    {
        await using var traced = Factory.WithWebHostBuilder(builder => builder
            .UseSetting("OTEL_EXPORTER_OTLP_ENDPOINT", "http://localhost:9")
            .ConfigureTestServices(services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(_spans))));
        var auth = await RegisterAsync();
        using var client = traced.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Factory.Script.Handler = (messages, _) => Task.FromResult(ScriptedModel.HasToolResult(messages)
            ? ScriptedModel.Reply("机密回答")
            : ScriptedModel.CallTool("tasks_create", new Dictionary<string, object?> { ["title"] = "机密标题" }));

        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        // 追踪整个进程共用，会混进同时在跑的其他测试；自己定链路编号，才分得清是哪一次请求。
        var trace = ActivityTraceId.CreateRandom();
        using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/conversations/{conversation.Id}/messages");
        message.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-00");
        message.Content = JsonContent.Create(new SendMessageRequest { Text = "机密问题" }, options: PlatformJson.Options);
        using var turn = await client.SendAsync(message, Ct);
        (await turn.Content.ReadAsStringAsync(Ct)).Should().Contain("机密回答");
        using var probe = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        probe.Headers.Add("traceparent", $"00-{ActivityTraceId.CreateRandom()}-{ActivitySpanId.CreateRandom()}-01");
        await client.SendAsync(probe, Ct);
        await client.GetAsync(new Uri("/api/work-items?search=机密搜索", UriKind.Relative), Ct);
        await client.PostAsync(new Uri("/hubs/realtime/negotiate?negotiateVersion=1&access_token=机密登录令牌", UriKind.Relative), null, Ct);
        await client.PostAsync(new Uri("/api/hooks/workflows/机密回调令牌", UriKind.Relative), null, Ct);
        await FailOutsideAsync(new Uri("http://localhost:9/机密路径?key=机密密钥"));
        await BreakActionAsync(client);
        Factory.Script.Handler = (_, _) => throw new InvalidOperationException("机密错误");
        using var failed = await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new SendMessageRequest { Text = "再问" }, PlatformJson.Options, Ct);
        await failed.Content.ReadAsStringAsync(Ct);
        var workflow = await FailWorkflowAsync(client);
        var agent = (await GetAsync<List<AgentDto>>(client, "/api/agents")).Single();
        await PostAsync<WakeupDto>(client, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "机密原因" });
        bool IsOurRun(Activity span) => span.OperationName == "invoke_agent" && Equals(span.GetTagItem("gen_ai.agent.id"), agent.Id);
        bool IsOurWorkflow(Activity span) => span.OperationName == "invoke_workflow" && Equals(span.GetTagItem("ainative.workflow.id"), workflow);
        await EventuallyAsync(() => Task.FromResult(_spans.Snapshot()), spans => spans.Any(IsOurRun) && spans.Any(IsOurWorkflow));

        var all = _spans.Snapshot();
        var chat = $"chat {ApiFactory.Model}";
        var inTurn = all.Where(s => s.TraceId == trace).ToList();
        var run = all.First(IsOurRun);
        var texts = all.SelectMany(s => s.TagObjects.Concat(s.Events.SelectMany(e => e.Tags))
            .Select(t => t.Value is Array values ? string.Join(' ', values.Cast<object?>()) : $"{t.Value}")
            .Append(s.DisplayName).Append($"{s.StatusDescription}"));

        using var scope = new AssertionScope();
        inTurn.Where(s => s.Source.Name == Telemetry.SourceName).Select(s => s.DisplayName)
            .Should().Equal([chat, "execute_tool tasks.create", chat], "请求头里写着不记也要记");
        inTurn.Where(s => s.DisplayName == chat).Select(s => $"{s.GetTagItem("gen_ai.usage.input_tokens")}").Should().Contain("100");
        inTurn.Should().Contain(s => s.Source.Name == "Npgsql");
        run.ParentSpanId.Should().Be(default(ActivitySpanId));
        all.Should().Contain(s => s.TraceId == run.TraceId && s.DisplayName == chat);
        all.Should().Contain(s => s.DisplayName.Contains("api/hooks/workflows/{token}", StringComparison.Ordinal));

        all.Should().Contain(s => s.DisplayName == chat && s.Status == ActivityStatusCode.Error);
        all.First(IsOurWorkflow).Status.Should().Be(ActivityStatusCode.Error, "有一步失败，工作流就停在那里");
        all.Where(s => s.DisplayName == "execute_tool tasks.create").Select(s => s.GetTagItem("error.type")).Should().Contain("DbUpdateException");
        foreach (var source in new[] { "System.Net.Http", "Npgsql" })
        {
            all.Where(s => s.Source.Name == source).SelectMany(s => s.Events).Should().Contain(e => e.Name == "exception", $"{source} 出错时会记一个异常事件");
        }

        string.Join('\n', texts.Select(Uri.UnescapeDataString).Where(text => text.Contains("机密", StringComparison.Ordinal)).Distinct())
            .Should().BeEmpty("追踪数据会发到平台之外");
        string.Join('\n', all.SelectMany(s => s.TagObjects).Select(t => t.Key).Distinct().Where(key => key is "client.address" or "db.npgsql.data_source" or "user_agent.original"))
            .Should().BeEmpty("成员的 IP、浏览器和数据库连接信息也不导出");
        string.Join('\n', all.Where(s => s.Kind == ActivityKind.Client && s.ParentSpanId == default).Select(s => s.DisplayName).Distinct())
            .Should().BeEmpty("后台轮询不记");
        all.Select(s => s.DisplayName).Distinct().Should().NotContain(name => name.Contains("health", StringComparison.Ordinal), "请求头里要求记也不记健康检查");
    }

    /// <summary>
    /// 在一段执行里访问外部网址和数据库，都失败：异常也会记进追踪，数据库的异常里带着出错的数据。
    /// </summary>
    private async Task FailOutsideAsync(Uri address)
    {
        using var source = new ActivitySource(Telemetry.SourceName);
        using var span = source.StartActivity("outside");
        using var http = new HttpClient();
        await FluentActions.Awaiting(() => http.GetAsync(address, Ct)).Should().ThrowAsync<HttpRequestException>();

        var broken = """{"title":"机密数据\u0000"}""";
        var error = await FluentActions.Awaiting(() => WithDbAsync(db => db.Database.ExecuteSqlAsync($"SELECT {broken}::jsonb", Ct)))
            .Should().ThrowAsync<PostgresException>();
        error.Which.ToString().Should().Contain("机密数据", "不然这里什么也没有验证");
    }

    /// <summary>
    /// 动作抛出没有预料到的异常：数据库不接受文字里的 NUL。
    /// </summary>
    private async Task BreakActionAsync(HttpClient client)
    {
        Factory.Script.Handler = (messages, _) => Task.FromResult(ScriptedModel.HasToolResult(messages)
            ? ScriptedModel.Reply("好的")
            : ScriptedModel.CallTool("tasks_create", new Dictionary<string, object?> { ["title"] = "机密\0标题" }));
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        using var turn = await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new SendMessageRequest { Text = "建一个" }, PlatformJson.Options, Ct);
        await turn.Content.ReadAsStringAsync(Ct);
    }

    private static async Task<Guid> FailWorkflowAsync(HttpClient client)
    {
        var workflow = await PostAsync<WorkflowDto>(client, "/api/workflows", new SaveWorkflowRequest
        {
            Name = "机密流程",
            Trigger = new WorkflowTriggerDto { Kind = WorkflowTriggerKind.Manual },
            Steps = [new WorkflowStep { Key = "sum", Name = "机密步骤", Kind = WorkflowStepKind.Llm, Prompt = "机密要求" }],
        });
        await PostAsync<WorkflowRunSummaryDto>(client, $"/api/workflows/{workflow.Id}/runs", new StartWorkflowRunRequest());
        return workflow.Id;
    }

    /// <summary>
    /// 导出和读取在不同线程上。
    /// </summary>
    private sealed class SynchronizedList : System.Collections.ObjectModel.Collection<Activity>
    {
        private readonly Lock _gate = new();

        public List<Activity> Snapshot()
        {
            lock (_gate)
            {
                return [.. this];
            }
        }

        protected override void InsertItem(int index, Activity item)
        {
            lock (_gate)
            {
                base.InsertItem(Count, item);
            }
        }
    }
}
