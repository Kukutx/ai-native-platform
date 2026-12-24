using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AiNative.Application.Ai;
using AiNative.Application.Chat;
using AiNative.Domain.Chat;
using AiNative.Infrastructure.Ai;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiNative.UnitTests.Infrastructure;

/// <summary>
/// 看真正发出去的请求：经过官方 SDK 到达（本机的）接口时是什么样。
/// </summary>
public sealed class ClaudeChatClientTests
{
    private static readonly ChatMessage[] History =
    [
        new(ChatRole.System, "你是助手。"),
        new(ChatRole.User, "建个任务"),
        new(ChatRole.Assistant, [new TextReasoningContent(string.Empty) { ProtectedData = "signature" }, new FunctionCallContent("toolu_1", "tasks_create", new Dictionary<string, object?> { ["title"] = "纪要" })]),
        new(ChatRole.Tool, [new FunctionResultContent("toolu_1", "ok")]),
    ];

    private static readonly ChatOptions WithTools = new()
    {
        MaxOutputTokens = 500,
        Tools = [AIFunctionFactory.CreateDeclaration("tasks_create", "建任务", JsonDocument.Parse("""{"type":"object","properties":{"title":{"type":"string"}}}""").RootElement)],
    };

    [Theory]
    [InlineData("claude-opus-5-6")]
    [InlineData("claude-haiku-5-5")]
    [InlineData("claude-opus-10-1")]
    [InlineData("anthropic/claude-opus-5-6")]
    [InlineData("us.anthropic.claude-sonnet-5-6")]
    public async Task Steps_that_continue_are_cached_and_survive_an_edited_history(string model)
    {
        var (headers, body, response) = await SendAsync(model, WithTools);

        headers["anthropic-beta"].Should().Contain("thinking-binding-controls-2026-08-01");
        body.GetProperty("model").GetString().Should().Be(model);
        body.GetProperty("max_tokens").GetInt32().Should().Be(500);
        body.GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");
        body.GetProperty("thinking").GetProperty("type").GetString().Should().Be("adaptive");
        body.GetProperty("thinking").GetProperty("block_binding").GetProperty("prefix_mismatch_behavior").GetString().Should().Be("drop_block");
        body.GetProperty("tools").GetArrayLength().Should().Be(1);

        var system = body.GetProperty("system").EnumerateArray().Should().ContainSingle().Subject;
        system.GetProperty("text").GetString().Should().Be("你是助手。");
        system.GetProperty("cache_control").GetProperty("type").GetString().Should().Be("ephemeral");
        body.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("role").GetString()).Should().Equal("user", "assistant", "user");
        body.GetProperty("messages")[1].GetProperty("content")[0].GetProperty("signature").GetString().Should().Be("signature");

        // 用量里的缓存部分要能被计价认出来：10 普通 + 1000 读 + 200 写。
        response.Usage!.InputTokenCount.Should().Be(1210);
        using var client = new AnthropicChatClientFactory().Create(new ModelProviderOptions { ApiKey = "test" }, model);
        var gateway = new ModelGateway(
            Options.Create(new AiOptions { Pricing = { [model] = new ModelPrice { InputPerMillion = 100m, OutputPerMillion = 0m, CachedInputPerMillion = 10m } } }), [], TimeProvider.System, NullLogger<ModelGateway>.Instance);
        gateway.EstimateCostUsd(new ModelSelection("anthropic", model), response.Usage).Should().Be((10 * 100m + 1000 * 10m + 200 * 125m) / 1_000_000m);
        History[0].Contents.Should().ContainSingle().Which.AdditionalProperties.Should().BeNull("调用方手里的消息不改");
        WithTools.RawRepresentationFactory.Should().BeNull();
    }

    [Fact]
    public async Task A_single_request_is_not_cached()
    {
        var (_, body, _) = await SendAsync("claude-sonnet-5-6", new ChatOptions { MaxOutputTokens = 500 });

        body.GetRawText().Should().NotContain("cache_control").And.Contain("drop_block");
    }

    [Theory]
    [InlineData("claude-haiku-4-5")]
    [InlineData("claude-3-5-haiku-20241022")]
    public async Task Models_before_the_fifth_generation_get_no_thinking_settings(string model)
    {
        var (headers, body, _) = await SendAsync(model, WithTools);

        body.TryGetProperty("thinking", out _).Should().BeFalse();
        body.TryGetProperty("cache_control", out _).Should().BeTrue();
        headers.Should().NotContain(h => h.Value.Contains("thinking-binding"));
    }

    [Theory]
    [InlineData("deepseek-chat", true)]
    [InlineData("not-claude-5", true)]
    [InlineData("claude-opus-5-6", false)]
    public async Task Other_models_and_gateways_that_ask_for_it_get_a_plain_request(string model, bool extensions)
    {
        var (headers, body, _) = await SendAsync(model, WithTools, extensions);

        body.TryGetProperty("thinking", out _).Should().BeFalse();
        body.GetRawText().Should().NotContain("cache_control");
        headers.Should().NotContainKey("anthropic-beta");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refusal_is_recognised_as_one(bool streaming)
    {
        await using var server = new AnthropicStub { Refuses = true };
        using var client = Client("claude-opus-5-6", server);

        var answer = streaming
            ? await client.GetStreamingResponseAsync(History, WithTools, TestContext.Current.CancellationToken).ToChatResponseAsync(TestContext.Current.CancellationToken)
            : await client.GetResponseAsync(History, WithTools, TestContext.Current.CancellationToken);

        answer.FinishReason.Should().Be(ChatFinishReason.ContentFilter);
    }

    [Fact]
    public async Task A_stored_conversation_goes_back_exactly_as_it_was_first_sent()
    {
        await using var server = new AnthropicStub();
        using var client = Client("claude-opus-5-6", server);
        List<ChatMessage> turn = [new(ChatRole.System, "你是助手。"), TimedMessage.Create("建个任务", "2026-12-24 09:30（星期四，Europe/Rome）", "EUR")];
        var answer = await client.GetStreamingResponseAsync(turn, WithTools, TestContext.Current.CancellationToken).ToChatResponseAsync(TestContext.Current.CancellationToken);
        turn.AddRange(answer.Messages);
        var call = answer.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Should().ContainSingle().Subject;
        turn.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, """{"status":"succeeded","title":"纪要 <1>"}""")]));

        await client.GetResponseAsync(turn, WithTools, TestContext.Current.CancellationToken);
        await client.GetResponseAsync(
            [turn[0], .. turn.Skip(1).Select(m => ChatMapping.Deserialize(new ConversationMessage { Role = m.Role.Value, ContentJson = ChatMapping.Serialize(m) })!)], WithTools, TestContext.Current.CancellationToken);

        var first = server.Requests[0].Body;
        var inTurn = server.Requests[1].Body;
        inTurn.GetProperty("messages")[1].GetRawText().Should().Contain("\"signature\":\"sig-1\"").And.Contain("toolu_9");
        inTurn.GetProperty("messages")[0].GetProperty("content")[0].GetProperty("text").GetString()
            .Should().Be(first.GetProperty("messages")[0].GetProperty("content")[0].GetProperty("text").GetString());
        server.Requests[2].Body.GetRawText().Should().Be(inTurn.GetRawText());
    }

    private static IChatClient Client(string model, AnthropicStub server, bool extensions = true)
        => new AnthropicChatClientFactory().Create(new ModelProviderOptions { ApiKey = "test", BaseUrl = server.Url, ClaudeExtensions = extensions }, model);

    private static async Task<(Dictionary<string, string> Headers, JsonElement Body, ChatResponse Response)> SendAsync(string model, ChatOptions options, bool extensions = true)
    {
        await using var server = new AnthropicStub();
        using var client = Client(model, server, extensions);

        var response = await client.GetResponseAsync(History, options, TestContext.Current.CancellationToken);
        var (headers, body) = server.Requests.Should().ContainSingle().Subject;
        return (headers, body, response);
    }

    /// <summary>
    /// 本机的 Anthropic 接口：记下收到的请求；流式请求回一段推理、一句话和一个工具调用，其余回一句话。
    /// </summary>
    private sealed class AnthropicStub : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _serving;

        public AnthropicStub()
        {
            using (var free = new TcpListener(IPAddress.Loopback, 0))
            {
                free.Start();
                Url = $"http://localhost:{((IPEndPoint)free.LocalEndpoint).Port}";
            }

            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            _serving = ServeAsync();
        }

        public string Url { get; }

        public bool Refuses { get; init; }

        public List<(Dictionary<string, string> Headers, JsonElement Body)> Requests { get; } = [];

        public async ValueTask DisposeAsync()
        {
            _listener.Close();
            await _serving;
        }

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var body = JsonDocument.Parse(await reader.ReadToEndAsync()).RootElement;
                Requests.Add((context.Request.Headers.AllKeys.ToDictionary(k => k!.ToLowerInvariant(), k => context.Request.Headers[k]!), body));
                var streaming = body.TryGetProperty("stream", out var stream) && stream.GetBoolean();
                context.Response.ContentType = streaming ? "text/event-stream" : "application/json";
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Refuses ? Refused(streaming ? Streamed : Whole) : streaming ? Streamed : Whole));
                context.Response.Close();
            }
        }

        private static string Refused(string answer) => answer.Replace("\"end_turn\"", "\"refusal\"", StringComparison.Ordinal).Replace("\"tool_use\",\"stop_sequence\"", "\"refusal\",\"stop_sequence\"", StringComparison.Ordinal);

        private const string Whole = """
            {"id":"msg_1","type":"message","role":"assistant","model":"claude","content":[{"type":"text","text":"好"}],"stop_reason":"end_turn","stop_sequence":null,
             "usage":{"input_tokens":10,"cache_read_input_tokens":1000,"cache_creation_input_tokens":200,"output_tokens":5}}
            """;

        private static readonly string Streamed = string.Concat(new[]
        {
            """{"type":"message_start","message":{"id":"msg_2","type":"message","role":"assistant","model":"claude","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":1}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig-1"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"我来"}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"建。"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_9","name":"tasks_create","input":{}}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"title\":\"纪要\",\"a\":{\"z\":1,"}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"\"b\":[2.50]}}"}}""",
            """{"type":"content_block_stop","index":2}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use","stop_sequence":null},"usage":{"output_tokens":9}}""",
            """{"type":"message_stop"}""",
        }.Select(e => $"event: {JsonDocument.Parse(e).RootElement.GetProperty("type").GetString()}\ndata: {e}\n\n"));
    }
}
