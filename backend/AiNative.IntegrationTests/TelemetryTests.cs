using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AiNative.Application.Common;
using AiNative.Contracts.Agents;
using AiNative.Contracts.Chat;
using AiNative.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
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
        message.Headers.Add("traceparent", $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");
        message.Content = JsonContent.Create(new SendMessageRequest { Text = "机密问题" }, options: PlatformJson.Options);
        using var turn = await client.SendAsync(message, Ct);
        (await turn.Content.ReadAsStringAsync(Ct)).Should().Contain("机密回答");
        await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);
        await client.GetAsync(new Uri("/api/work-items?search=机密搜索", UriKind.Relative), Ct);
        await client.PostAsync(new Uri("/hubs/realtime/negotiate?negotiateVersion=1&access_token=机密登录令牌", UriKind.Relative), null, Ct);
        await client.PostAsync(new Uri("/api/hooks/workflows/机密回调令牌", UriKind.Relative), null, Ct);
        await CallOutsideAsync(new Uri("http://localhost:9/机密路径?key=机密密钥"));
        Factory.Script.Handler = (_, _) => throw new InvalidOperationException("机密错误");
        using var failed = await client.PostAsJsonAsync($"/api/conversations/{conversation.Id}/messages", new SendMessageRequest { Text = "再问" }, PlatformJson.Options, Ct);
        await failed.Content.ReadAsStringAsync(Ct);
        var agent = (await GetAsync<List<AgentDto>>(client, "/api/agents")).Single();
        await PostAsync<WakeupDto>(client, $"/api/agents/{agent.Id}/wake", new WakeAgentRequest { Reason = "机密原因" });
        bool IsOurRun(Activity span) => span.OperationName == "invoke_agent" && Equals(span.GetTagItem("gen_ai.agent.id"), agent.Id);
        await EventuallyAsync(() => Task.FromResult(_spans.Snapshot()), spans => spans.Any(IsOurRun));

        var all = _spans.Snapshot();
        var inTurn = all.Where(s => s.TraceId == trace).ToList();
        inTurn.Where(s => s.Source.Name == Telemetry.SourceName).Select(s => s.DisplayName)
            .Should().Equal($"chat {ApiFactory.Model}", "execute_tool tasks.create", $"chat {ApiFactory.Model}");
        inTurn.First(s => s.DisplayName.StartsWith("chat", StringComparison.Ordinal)).GetTagItem("gen_ai.usage.input_tokens").Should().Be(100L);
        inTurn.Should().Contain(s => s.Source.Name == "Npgsql");

        var run = all.First(IsOurRun);
        run.ParentSpanId.Should().Be(default(ActivitySpanId));
        all.Should().Contain(s => s.TraceId == run.TraceId && s.DisplayName == $"chat {ApiFactory.Model}");

        all.Should().Contain(s => s.DisplayName == $"chat {ApiFactory.Model}" && s.Status == ActivityStatusCode.Error);
        all.Should().Contain(s => s.Source.Name == "System.Net.Http");
        all.Should().Contain(s => s.DisplayName.Contains("api/hooks/workflows/{token}", StringComparison.Ordinal));
        all.SelectMany(s => s.TagObjects.Concat(s.Events.SelectMany(e => e.Tags)).Select(t => $"{t.Value}").Append(s.DisplayName).Append($"{s.StatusDescription}"))
            .Select(Uri.UnescapeDataString).Where(text => text.Contains("机密", StringComparison.Ordinal))
            .Should().BeEmpty("追踪数据会发到平台之外");
        all.Where(s => s.Kind == ActivityKind.Client && s.ParentSpanId == default).Select(s => s.DisplayName).Should().BeEmpty("后台轮询不记");
        all.Select(s => s.DisplayName).Should().NotContain(name => name.Contains("health", StringComparison.Ordinal), "健康检查不记");
    }

    /// <summary>
    /// 在一段执行里访问外部网址（没有服务在听，只看记下了什么）。
    /// </summary>
    private static async Task CallOutsideAsync(Uri address)
    {
        using var source = new ActivitySource(Telemetry.SourceName);
        using var span = source.StartActivity("outside");
        using var http = new HttpClient();
        await FluentActions.Awaiting(() => http.GetAsync(address, Ct)).Should().ThrowAsync<HttpRequestException>();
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
