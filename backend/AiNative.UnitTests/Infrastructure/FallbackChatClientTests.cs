using System.ClientModel;
using System.Runtime.CompilerServices;
using AiNative.Application.Ai;
using AiNative.Infrastructure.Ai;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiNative.UnitTests.Infrastructure;

public sealed class FallbackChatClientTests
{
    private static readonly ChatMessage[] Question = [new(ChatRole.User, "你好")];

    private readonly SettableClock _clock = new();
    private readonly FakeModel _first = new("first");
    private readonly FakeModel _second = new("second");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_next_model_answers_the_same_request_when_the_first_one_fails(bool streaming)
    {
        _first.Fail = () => new HttpRequestException("overloaded");

        var response = await AskAsync(Client(), streaming);

        response.Text.Should().Be("answer of second");
        response.ServedBy("a", "first").Should().Be(new ModelSelection("b", "second"));
        _second.Requests.Should().ContainSingle().Which.Options!.ModelId.Should().Be("second");
        _second.Requests[0].Options!.MaxOutputTokens.Should().Be(7, "其余选项原样带过去");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_healthy_first_model_is_the_only_one_asked(bool streaming)
    {
        var response = await AskAsync(Client(), streaming);

        response.Text.Should().Be("answer of first");
        response.ServedBy("x", "y").Should().Be(new ModelSelection("a", "first"));
        _second.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_model_rests_and_then_comes_first_again()
    {
        _first.Fail = () => new HttpRequestException("down");
        var client = Client();
        await AskAsync(client);
        _first.Fail = null;

        (await AskAsync(client)).Text.Should().Be("answer of second");
        _first.Requests.Should().HaveCount(1, "休息期间不再先等它失败");

        _clock.Now += TimeSpan.FromMinutes(1);
        (await AskAsync(client)).Text.Should().Be("answer of first");
    }

    [Fact]
    public async Task A_resting_model_is_still_tried_when_the_others_fail()
    {
        _first.Fail = () => new HttpRequestException("down");
        var client = Client();
        await AskAsync(client);
        _first.Fail = null;
        _second.Fail = () => new HttpRequestException("down too");

        (await AskAsync(client)).Text.Should().Be("answer of first");
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(413, false)]
    [InlineData(401, true)]
    [InlineData(429, true)]
    [InlineData(503, true)]
    public async Task Only_a_refused_request_leaves_the_model_first_in_line(int status, bool rests)
    {
        _first.Fail = () => new HttpRequestException("refused", null, (System.Net.HttpStatusCode)status);
        var client = Client();
        (await AskAsync(client)).Text.Should().Be("answer of second");
        _first.Fail = null;

        (await AskAsync(client)).Text.Should().Be(rests ? "answer of second" : "answer of first");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_first_error_is_reported_when_every_model_fails(bool streaming)
    {
        _first.Fail = () => new ClientResultException("first is down", null);
        _second.Fail = () => new HttpRequestException("second is down");

        var ask = () => AskAsync(Client(), streaming);

        (await ask.Should().ThrowAsync<ClientResultException>()).WithMessage("first is down");
        _second.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_asks_no_other_model(bool streaming)
    {
        using var cancelled = new CancellationTokenSource();
        _first.Fail = () =>
        {
            cancelled.Cancel();
            return new OperationCanceledException(cancelled.Token);
        };

        var ask = () => AskAsync(Client(), streaming, cancelled.Token);

        await ask.Should().ThrowAsync<OperationCanceledException>();
        _second.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task An_answer_that_already_started_is_not_started_again_by_another_model()
    {
        _first.FailAfter = 2;
        _first.Fail = () => new IOException("connection lost");
        var client = Client();
        var seen = new List<string>();

        var ask = async () =>
        {
            await foreach (var update in client.GetStreamingResponseAsync(Question, null, Ct))
            {
                seen.Add(update.Text);
            }
        };

        await ask.Should().ThrowAsync<IOException>();
        string.Concat(seen).Should().Be("answer ");
        _second.Requests.Should().BeEmpty();
        (await AskAsync(client)).Text.Should().Be("answer of second", "重试时先用没出故障的");
    }

    [Fact]
    public async Task A_stream_that_breaks_before_any_content_moves_on_without_a_trace()
    {
        _first.FailAfter = 1;
        _first.Fail = () => new IOException("connection lost");

        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in Client().GetStreamingResponseAsync(Question, null, Ct))
        {
            updates.Add(update);
        }

        updates.Should().OnlyContain(u => u.ModelId == "second");
        updates.ToChatResponse().Text.Should().Be("answer of second");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Each_model_gets_only_its_own_reasoning_back(bool streaming)
    {
        var client = Client();
        var unsigned = new ChatMessage(ChatRole.Assistant, [new TextReasoningContent("before fallbacks were configured") { ProtectedData = "sig" }]);
        List<ChatMessage> history = [.. Question, unsigned, .. (await AskAsync(client, streaming)).Messages, new(ChatRole.User, "继续")];

        await AskAsync(client, streaming, history: history);
        Reasoning(_first.Requests[^1]).Should().Equal("before fallbacks were configured", "thoughts of first");

        _first.Fail = () => new HttpRequestException("down");
        var answer = await AskAsync(client, streaming, history: history);
        Reasoning(_second.Requests[^1]).Should().BeEmpty("另一个模型写的推理带着它自己的签名");
        _second.Requests[^1].Messages.Select(m => m.Text).Should().Equal("你好", "answer of first", "继续");
        history[2].Contents.OfType<TextReasoningContent>().Should().ContainSingle("调用方手里的历史不改");

        _first.Fail = null;
        _clock.Now += TimeSpan.FromMinutes(1);
        history.AddRange(answer.Messages);
        await AskAsync(client, streaming, history: history);
        Reasoning(_first.Requests[^1]).Should().Equal("before fallbacks were configured", "thoughts of first");
    }

    [Fact]
    public void Fallbacks_come_from_the_provider_and_unusable_ones_are_skipped()
    {
        ModelProviderOptions Local(params ModelFallbackOptions[] fallbacks) => new() { Kind = "openai", BaseUrl = "http://localhost:1/v1", Fallbacks = [.. fallbacks] };
        var gateway = new ModelGateway(
            Options.Create(new AiOptions
            {
                DefaultProvider = "main",
                DefaultModel = "m",
                Providers =
                {
                    ["main"] = Local(new ModelFallbackOptions { Provider = "spare", Model = "s" }),
                    ["spare"] = Local(),
                    ["alone"] = Local(new ModelFallbackOptions { Provider = "missing", Model = "x" }, new ModelFallbackOptions { Provider = "spare" }, new ModelFallbackOptions { Provider = "alone", Model = "m" }),
                },
            }),
            [new OpenAiChatClientFactory(), new DemoChatClientFactory()],
            _clock,
            NullLogger<ModelGateway>.Instance);

        gateway.GetClient("main", "m").Should().BeOfType<FallbackChatClient>().And.BeSameAs(gateway.GetClient("MAIN", "m"));
        gateway.GetClient("spare", "s").Should().NotBeOfType<FallbackChatClient>("没给它配备用模型，内容就不会发给别处");
        gateway.GetClient("alone", "m").Should().NotBeOfType<FallbackChatClient>();
    }

    private static IEnumerable<string> Reasoning(FakeModel.Request request)
        => request.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().Select(r => r.Text);

    private static async Task<ChatResponse> AskAsync(IChatClient client, bool streaming = false, CancellationToken? cancellationToken = null, IEnumerable<ChatMessage>? history = null)
    {
        var options = new ChatOptions { ModelId = "first", MaxOutputTokens = 7 };
        return streaming
            ? await client.GetStreamingResponseAsync(history ?? Question, options, cancellationToken ?? Ct).ToChatResponseAsync(Ct)
            : await client.GetResponseAsync(history ?? Question, options, cancellationToken ?? Ct);
    }

    private FallbackChatClient Client() => new(
        [new ModelCandidate(new ModelSelection("a", "first"), _first), new ModelCandidate(new ModelSelection("b", "second"), _second)],
        new ModelRests(TimeSpan.FromMinutes(1), _clock),
        NullLogger.Instance);

    private sealed class SettableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeModel(string name) : IChatClient
    {
        public sealed record Request(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options);

        public List<Request> Requests { get; } = [];

        public Func<Exception>? Fail { get; set; }

        /// <summary>
        /// 流式时先给出这么多次更新再失败：第 1 次还没有内容。
        /// </summary>
        public int FailAfter { get; set; }

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(new Request([.. messages], options));
            await Task.Yield();
            return Fail is { } fail
                ? throw fail()
                : new ChatResponse(new ChatMessage(ChatRole.Assistant, [Thoughts(), new TextContent($"answer of {name}")])) { ModelId = name };
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(new Request([.. messages], options));
            await Task.Yield();
            AIContent[][] parts = [[new TextContent(string.Empty)], [new TextContent("answer ")], [new TextContent("of "), new TextContent(name)], [Thoughts()], [new UsageContent(new UsageDetails { InputTokenCount = 1 })]];
            for (var i = 0; i < parts.Length; i++)
            {
                if (Fail is { } fail && i == FailAfter)
                {
                    throw fail();
                }

                yield return new ChatResponseUpdate(ChatRole.Assistant, [.. parts[i]]) { ModelId = name };
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        private TextReasoningContent Thoughts() => new($"thoughts of {name}") { ProtectedData = "sig" };
    }
}
