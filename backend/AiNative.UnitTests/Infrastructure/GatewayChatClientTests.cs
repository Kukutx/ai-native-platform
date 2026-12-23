using System.ClientModel;
using System.Runtime.CompilerServices;
using AiNative.Application.Ai;
using AiNative.Infrastructure.Ai;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiNative.UnitTests.Infrastructure;

public sealed class GatewayChatClientTests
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
        response.Messages.Should().ContainSingle().Which.AdditionalProperties.Should().BeNullOrEmpty("消息会随对话保存，不该夹带网关的记号");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_model_that_gives_no_sign_of_life_is_given_up_when_another_one_is_left(bool streaming)
    {
        _first.Hang = true;
        _second.Delay = TimeSpan.FromMilliseconds(150);
        var client = Client(patience: TimeSpan.FromMilliseconds(50));

        (await AskAsync(client, streaming)).Text.Should().Be("answer of second", "最后一个没有时限");
        _second.Delay = TimeSpan.Zero;
        await AskAsync(client, streaming);

        _first.Requests.Should().HaveCount(1, "没有回应也算故障，要休息");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_slow_answer_is_not_cut_off_once_the_model_has_responded(bool streaming)
    {
        _first.DelayAfterFirst = TimeSpan.FromMilliseconds(150);

        (await AskAsync(Client(patience: TimeSpan.FromMilliseconds(50)), streaming)).Text.Should().Be("answer of first");
    }

    [Fact]
    public async Task Without_a_limit_a_slow_model_is_waited_for()
    {
        _first.Delay = TimeSpan.FromMilliseconds(150);

        (await AskAsync(Client(patience: TimeSpan.Zero))).Text.Should().Be("answer of first");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task An_answer_that_ends_without_being_finished_counts_as_a_failure(bool streaming, int updates)
    {
        _first.EndAfter = updates;
        var client = Client();

        (await AskAsync(client, streaming)).Text.Should().Be("answer of second");
        _second.EndAfter = 0;
        var ask = () => AskAsync(client, streaming);

        await ask.Should().ThrowAsync<IOException>().WithMessage("*b/second*不完整*", "正在休息的排在后面，先报排在前面的错");
    }

    [Fact]
    public async Task A_stream_that_ends_halfway_keeps_what_was_shown()
    {
        _first.EndAfter = 3;

        var response = await AskAsync(Client(), streaming: true);

        response.Text.Should().Be("answer of first");
        response.ServedBy("x", "x").Should().Be(new ModelSelection("a", "first"));
        _second.Requests.Should().BeEmpty("已经显示的内容不能重来一遍");
    }

    [Fact]
    public async Task An_empty_answer_that_was_finished_is_an_answer()
    {
        _first.Empty = true;

        (await AskAsync(Client(), streaming: true)).Text.Should().BeEmpty();
        (await AskAsync(Client())).Text.Should().BeEmpty();

        _second.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_provider_that_timed_out_is_reported_as_a_timeout_and_not_as_a_cancellation()
    {
        _first.Fail = () => new TaskCanceledException("the provider's own limit");
        _second.Fail = () => new TaskCanceledException("the provider's own limit");

        var ask = () => AskAsync(Client());

        await ask.Should().ThrowAsync<TimeoutException>().WithMessage("*a/first*");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_client_that_fails_before_it_streams_is_replaced_too(bool streaming)
    {
        _first.FailOnCall = true;

        (await AskAsync(Client(), streaming)).Text.Should().Be("answer of second");
    }

    [Fact]
    public async Task A_whole_answer_that_breaks_halfway_is_asked_again()
    {
        _first.FailAfter = 2;
        _first.Fail = () => new IOException("connection lost");

        (await AskAsync(Client())).Text.Should().Be("answer of second", "还没交出去的半截回复不算数");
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

        updates.Where(u => u.Contents.Count > 0).Should().OnlyContain(u => u.ModelId == "second");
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
    public async Task Call_ids_of_other_models_are_made_acceptable_to_anthropic()
    {
        var client = new SafeCallIdsChatClient(_first);
        ChatMessage[] history =
        [
            new(ChatRole.Assistant, [new FunctionCallContent("functions.search:0", "search"), new FunctionCallContent("toolu_01-a", "search")]),
            new(ChatRole.Tool, [new FunctionResultContent("functions.search:0", "found"), new FunctionResultContent("toolu_01-a", "found")]),
        ];

        await AskAsync(client, streaming: true, history: history);
        await AskAsync(client, history: history);

        foreach (var contents in _first.Requests.Select(r => r.Messages.SelectMany(m => m.Contents).ToList()))
        {
            contents.OfType<FunctionCallContent>().Select(c => c.CallId).Should().Equal("functions_search_0", "toolu_01-a");
            contents.OfType<FunctionResultContent>().Select(c => c.CallId).Should().Equal("functions_search_0", "toolu_01-a");
        }

        history[0].Contents.OfType<FunctionCallContent>().First().CallId.Should().Be("functions.search:0", "调用方手里的历史不改");
        new AnthropicChatClientFactory().Create(new ModelProviderOptions { Kind = "anthropic", ApiKey = "test" }, "m").Should().BeOfType<SafeCallIdsChatClient>();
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
                    ["wrong"] = new ModelProviderOptions { Kind = "openai", BaseUrl = "spare.example.com/v1" },
                    ["Alone"] = Local(
                        new ModelFallbackOptions { Provider = "missing", Model = "x" },
                        new ModelFallbackOptions { Provider = "wrong", Model = "x" },
                        new ModelFallbackOptions { Provider = "spare" },
                        new ModelFallbackOptions { Provider = "alone", Model = "m" }),
                },
            }),
            [new OpenAiChatClientFactory(), new DemoChatClientFactory()],
            _clock,
            NullLogger<ModelGateway>.Instance);

        Targets("MAIN", "m").Should().Equal([new ModelSelection("main", "m"), new ModelSelection("spare", "s")], "名称统一成配置里的写法");
        gateway.GetClient("main", "m").Should().BeSameAs(gateway.GetClient("MAIN", "m"));
        Targets("spare", "s").Should().Equal([new ModelSelection("spare", "s")], "没给它配备用模型，内容就不会发给别处");
        Targets("alone", "m").Should().Equal(new ModelSelection("Alone", "m"));

        IEnumerable<ModelSelection> Targets(string provider, string model) => gateway.GetClient(provider, model).Should().BeOfType<GatewayChatClient>().Subject.Targets;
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

    private GatewayChatClient Client(TimeSpan? patience = null) => new(
        [new ModelCandidate(new ModelSelection("a", "first"), _first), new ModelCandidate(new ModelSelection("b", "second"), _second)],
        new ModelRests(TimeSpan.FromMinutes(1), _clock),
        patience ?? TimeSpan.FromMinutes(5),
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
        /// 先给出这么多次更新再失败：第 1 次还没有内容。
        /// </summary>
        public int FailAfter { get; set; }

        /// <summary>
        /// 给出这么多次更新后正常结束，但没有结束标记。
        /// </summary>
        public int? EndAfter { get; set; }

        public bool Empty { get; set; }

        public bool FailOnCall { get; set; }

        public bool Hang { get; set; }

        public TimeSpan Delay { get; set; }

        public TimeSpan DelayAfterFirst { get; set; }

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests.Add(new Request([.. messages], options));
            return FailOnCall ? throw new InvalidOperationException("cannot build the request") : StreamAsync(cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        // 和真实的服务一样，每次更新都带消息编号。
        private async IAsyncEnumerable<ChatResponseUpdate> StreamAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var id = Guid.NewGuid().ToString("N");
            AIContent[][] parts = [[new TextContent(string.Empty)], [new TextContent("answer ")], [new TextContent("of "), new TextContent(name)], [Thoughts()], [new UsageContent(new UsageDetails { InputTokenCount = 1 })]];
            await Task.Delay(Hang ? Timeout.InfiniteTimeSpan : Delay, cancellationToken);
            if (Empty)
            {
                parts = [parts[0], parts[^1]];
            }

            for (var i = 0; i < parts.Length; i++)
            {
                if (i == EndAfter)
                {
                    yield break;
                }

                if (Fail is { } fail && i == FailAfter)
                {
                    throw fail();
                }

                if (i == 1)
                {
                    await Task.Delay(DelayAfterFirst, cancellationToken);
                }

                yield return new ChatResponseUpdate(ChatRole.Assistant, [.. parts[i]]) { ModelId = name, MessageId = id, FinishReason = i == parts.Length - 1 ? ChatFinishReason.Stop : null };
            }
        }

        private TextReasoningContent Thoughts() => new($"thoughts of {name}") { ProtectedData = "sig" };
    }
}
