using System.Net.Http.Json;
using AiNative.Application.Chat;
using AiNative.Application.Common;
using AiNative.Contracts.Agents;
using AiNative.Contracts.Chat;
using AiNative.Contracts.Common;
using AiNative.Contracts.Work;
using AiNative.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace AiNative.IntegrationTests;

public sealed class ChatTests(PostgresFixture postgres) : IntegrationTest(postgres)
{
    [Fact]
    public async Task Second_message_is_rejected_while_the_previous_turn_is_still_replying()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Factory.Script.Handler = async (messages, _) =>
        {
            if (TimedMessage.TextOf(messages[^1]) == "第一条")
            {
                entered.TrySetResult();
                await release.Task;
            }

            return ScriptedModel.Reply("收到。");
        };

        var first = SendAsync(client, conversation.Id, "第一条");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        var second = await SendAsync(client, conversation.Id, "第二条");
        release.SetResult();
        var firstBody = await first;

        second.Should().Contain("上一条消息还在回复中");
        firstBody.Should().Contain("\"done\"");
        var messages = await GetAsync<List<ChatMessageDto>>(client, $"/api/conversations/{conversation.Id}/messages");
        messages.Select(m => m.Text).Should().Equal("第一条", "收到。");
        messages.Select(m => m.Seq).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Long_conversations_drop_the_oldest_half_at_once_and_otherwise_only_grow()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        List<List<string>> requests = [];
        Factory.Script.Handler = (messages, _) =>
        {
            requests.Add([.. messages.Select(m => $"{m.Role}:{m.Text}")]);
            return Task.FromResult(ScriptedModel.Reply("收到。"));
        };

        for (var i = 1; i <= 36; i++)
        {
            (await SendAsync(client, conversation.Id, $"消息 {i}")).Should().Contain("\"done\"");
        }

        // 每一轮都是上一轮原样加上新内容，只有第 32 轮超过 60 条时一次去掉一半。
        var restarted = Enumerable.Range(1, 35).Where(i => !requests[i].Take(requests[i - 1].Count).SequenceEqual(requests[i - 1])).Select(i => i + 1);
        restarted.Should().Equal(32);
        requests[30].Should().HaveCount(62);

        // 系统提示 + 从第 17 条用户消息开始的历史 + 本轮消息。
        requests[^1].Should().HaveCount(40);
        requests[^1][1].Should().StartWith("user:").And.EndWith("）\n消息 17");
        requests[^1][^1].Should().EndWith("）\n消息 36");
        requests.Should().OnlyContain(r => r[0] == requests[0][0], "系统提示词在一段对话里不变");
        var stored = await GetAsync<List<ChatMessageDto>>(client, $"/api/conversations/{conversation.Id}/messages");
        stored.Should().HaveCount(72);
        stored[^1].Seq.Should().Be(72);
    }

    [Fact]
    public async Task One_long_answer_does_not_make_the_model_forget_what_was_just_said()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        List<int> sizes = [];
        Factory.Script.Handler = (messages, _) =>
        {
            sizes.Add(messages.Count);
            return Task.FromResult(ScriptedModel.Reply(new string('长', 70_000)));
        };

        for (var i = 1; i <= 4; i++)
        {
            (await SendAsync(client, conversation.Id, $"消息 {i}")).Should().Contain("\"done\"");
        }

        // 一轮就超过预算的一半：仍然带上最近一轮，而不是什么都不带。汉字按一个字符算，不按保存时的转义算。
        sizes.Should().Equal(2, 4, 4, 4);

        // 三轮加起来刚超过上限、上一轮又特别长：去掉最早的一轮就够了，上一轮还在。
        sizes.Clear();
        var other = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        Factory.Script.Handler = (messages, _) =>
        {
            sizes.Add(messages.Count);
            return Task.FromResult(ScriptedModel.Reply(new string('长', sizes.Count switch { 1 => 30_000, 2 => 85_000, _ => 6_000 })));
        };
        for (var i = 1; i <= 4; i++)
        {
            (await SendAsync(client, other.Id, $"消息 {i}")).Should().Contain("\"done\"");
        }

        sizes.Should().Equal(2, 4, 6, 6);
    }

    [Fact]
    public async Task A_turn_stopped_while_a_tool_was_running_does_not_break_the_conversation()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        IReadOnlyList<ChatMessage> request = [];
        Factory.Script.Handler = (messages, _) =>
        {
            request = messages;
            return Task.FromResult(TimedMessage.TextOf(messages[^1]) == "看看任务"
                ? ScriptedModel.CallTool("tasks_list", new Dictionary<string, object?>())
                : ScriptedModel.Reply("好的。"));
        };
        await SendAsync(client, conversation.Id, "看看任务");

        // 停在执行工具的时候：调用已经存下，结果还没有。
        await WithDbAsync(db => db.ConversationMessages.IgnoreQueryFilters().Where(m => m.ConversationId == conversation.Id && m.Seq > 2).ExecuteDeleteAsync(Ct));
        await SendAsync(client, conversation.Id, "继续");
        await SendAsync(client, conversation.Id, "再继续");

        request.Select(m => m.Role).Should().Equal(ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.User, ChatRole.Assistant, ChatRole.User);
        var call = request[2].Contents.OfType<FunctionCallContent>().Should().ContainSingle().Subject;
        var result = request[3].Contents.OfType<FunctionResultContent>().Should().ContainSingle().Subject;
        result.CallId.Should().Be(call.CallId);
        result.Result.Should().BeOfType<string>().Which.Should().Contain("interrupted");
    }

    [Fact]
    public async Task What_an_agent_is_told_stays_the_same_while_its_team_changes_state()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var lead = (await GetAsync<List<AgentDto>>(client, "/api/agents")).Single();
        var first = await PostAsync<AgentDto>(client, "/api/agents", new SaveAgentRequest { Name = "小李", Title = "分析师", ReportsToId = lead.Id });
        await PostAsync<AgentDto>(client, "/api/agents", new SaveAgentRequest { Name = "小王", Title = "编辑", ReportsToId = lead.Id });
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest { AgentId = lead.Id });
        List<string> told = [];
        Factory.Script.Handler = (messages, _) =>
        {
            told.Add(messages[0].Text);
            return Task.FromResult(ScriptedModel.Reply("好的。"));
        };

        await SendAsync(client, conversation.Id, "你好");
        await PostAsync<AgentDto>(client, $"/api/agents/{first.Id}/pause", new { });
        await SendAsync(client, conversation.Id, "小李在吗");

        told.Should().HaveCount(2);
        told[0].Should().Contain("小李").And.Contain("小王").And.NotMatchRegex(@"\d{4}-\d{2}-\d{2}");
        told[1].Should().Be(told[0]);
    }

    [Fact]
    public async Task A_model_quoting_a_send_time_is_shown_in_full()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        Factory.Script.Handler = (_, _) => Task.FromResult(ScriptedModel.Reply("（发送时间：昨天）\n邮件内容"));

        await SendAsync(client, conversation.Id, "（发送时间：我写的）\n念一下邮件");

        (await GetAsync<List<ChatMessageDto>>(client, $"/api/conversations/{conversation.Id}/messages")).Select(m => m.Text)
            .Should().Equal("（发送时间：我写的）\n念一下邮件", "（发送时间：昨天）\n邮件内容");
    }

    [Fact]
    public async Task The_model_is_told_when_each_message_was_sent_but_the_member_does_not_see_it()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        IReadOnlyList<ChatMessage> request = [];
        Factory.Script.Handler = (messages, _) =>
        {
            request = messages;
            return Task.FromResult(ScriptedModel.Reply("收到。"));
        };

        await SendAsync(client, conversation.Id, " 今天几号 ");

        request[0].Text.Should().Contain("发送时间").And.NotMatchRegex(@"\d{4}-\d{2}-\d{2}");
        request[1].Text.Should().MatchRegex(@"^（发送时间：\d{4}-\d{2}-\d{2} \d{2}:\d{2}（星期.，.+）；默认货币：CNY）\n今天几号$");
        (await GetAsync<List<ChatMessageDto>>(client, $"/api/conversations/{conversation.Id}/messages")).Select(m => m.Text).Should().Equal("今天几号", "收到。");
    }

    [Fact]
    public async Task A_refused_answer_runs_nothing_and_says_so()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        IReadOnlyList<ChatMessage> request = [];
        Factory.Script.Handler = (messages, _) =>
        {
            request = messages;
            if (TimedMessage.TextOf(messages[^1]) == "继续")
            {
                return Task.FromResult(ScriptedModel.Reply("好的。"));
            }

            var refused = ScriptedModel.CallTool("tasks_create", new Dictionary<string, object?> { ["title"] = "写了一半" }, text: "我先");
            refused.FinishReason = ChatFinishReason.ContentFilter;
            return Task.FromResult(refused);
        };

        var streamed = await SendAsync(client, conversation.Id, "做件事");

        streamed.Should().Contain("安全规则拒绝了").And.Contain("\"done\"").And.NotContain("\"tool_call\"");
        (await GetAsync<PagedResult<WorkItemDto>>(client, "/api/work-items")).Items.Should().BeEmpty();
        var stored = await GetAsync<List<ChatMessageDto>>(client, $"/api/conversations/{conversation.Id}/messages");
        stored.Should().HaveCount(2);
        stored[1].ToolCalls.Should().BeEmpty();
        stored[1].Text.Should().StartWith("模型的安全规则拒绝了这次请求");

        (await SendAsync(client, conversation.Id, "继续")).Should().Contain("好的。");
        request.Should().HaveCount(4).And.NotContain(m => m.Contents.OfType<FunctionCallContent>().Any());
        (await WithDbAsync(db => db.CostEvents.IgnoreQueryFilters().CountAsync(Ct))).Should().Be(2, "被拒绝的那次也算用量");
    }

    [Fact]
    public async Task Tool_arguments_go_back_to_the_model_exactly_as_it_wrote_them()
    {
        var auth = await RegisterAsync();
        using var client = Client(auth.AccessToken);
        var conversation = await PostAsync<ConversationDto>(client, "/api/conversations", new CreateConversationRequest());
        string? replayed = null;
        Factory.Script.Handler = (messages, _) =>
        {
            replayed = messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Select(c => System.Text.Json.JsonSerializer.Serialize(c.Arguments, PlatformJson.Options)).LastOrDefault();
            return Task.FromResult(ScriptedModel.HasToolResult(messages)
                ? ScriptedModel.Reply("建好了。")
                : ScriptedModel.CallTool("tasks_create", new Dictionary<string, object?> { ["description"] = "本周", ["title"] = "整理纪要", ["priority"] = "high" }));
        };
        await SendAsync(client, conversation.Id, "建个任务");
        var inTurn = replayed;

        await SendAsync(client, conversation.Id, "谢谢");

        inTurn.Should().MatchRegex("description.*title.*priority", "这不是 jsonb 会排成的顺序");
        replayed.Should().Be(inTurn);
    }

    private static async Task<string> SendAsync(HttpClient client, Guid conversationId, string text)
    {
        var response = await client.PostAsJsonAsync($"/api/conversations/{conversationId}/messages", new SendMessageRequest { Text = text }, PlatformJson.Options, Ct);
        response.EnsureSuccessStatusCode();
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        response.Headers.GetValues("X-Accel-Buffering").Should().Equal("no");
        return await response.Content.ReadAsStringAsync(Ct);
    }
}
