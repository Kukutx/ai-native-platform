using AiNative.Application.Ai;
using AiNative.Infrastructure.Ai;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AiNative.UnitTests.Infrastructure;

public sealed class ModelGatewayTests
{
    private static ModelGateway Create(AiOptions options)
        => new(Options.Create(options), [new AnthropicChatClientFactory(), new OpenAiChatClientFactory(), new DemoChatClientFactory()], TimeProvider.System, NullLogger<ModelGateway>.Instance);

    [Fact]
    public void Falls_back_to_demo_when_default_provider_has_no_key()
    {
        var previous = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        try
        {
            var gateway = Create(new AiOptions
            {
                DefaultProvider = "anthropic",
                Providers = { ["anthropic"] = new ModelProviderOptions { Kind = "anthropic" } },
            });

            gateway.Default.Provider.Should().Be(ModelGateway.DemoProvider);
            gateway.HasProvider("anthropic").Should().BeFalse();
            gateway.GetClient("demo", "demo").GetService(typeof(DemoChatClient)).Should().NotBeNull();
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", previous);
        }
    }

    [Fact]
    public void Uses_configured_provider_and_caches_clients()
    {
        var gateway = Create(new AiOptions
        {
            DefaultProvider = "local",
            DefaultModel = "qwen3",
            Providers = { ["local"] = new ModelProviderOptions { Kind = "openai", BaseUrl = "http://localhost:11434/v1" } },
        });

        gateway.Default.Should().Be(new ModelSelection("local", "qwen3"));
        gateway.GetClient("local", "qwen3").Should().BeSameAs(gateway.GetClient("LOCAL", "qwen3"));
    }

    [Fact]
    public void Estimates_cost_from_builtin_and_configured_prices()
    {
        var gateway = Create(new AiOptions { Pricing = { ["my-model"] = new ModelPrice { InputPerMillion = 1m, OutputPerMillion = 2m } } });

        Cost(gateway, "claude-opus-5-6", 1_000_000, 100_000).Should().Be(6m);
        Cost(gateway, "my-model", 500_000, 500_000).Should().Be(1.5m);
        Cost(gateway, "unknown", 1_000, 1_000).Should().Be(0m);
        gateway.EstimateCostUsd(new ModelSelection("x", "my-model"), null).Should().Be(0m);
    }

    [Fact]
    public void Cached_input_and_long_prompts_have_their_own_price()
    {
        var gateway = Create(new AiOptions { Pricing = { ["my-model"] = new ModelPrice { InputPerMillion = 1m, OutputPerMillion = 2m } } });

        // 100 万输入里 60 万读缓存（0.2）、20 万写缓存（4 × 1.25）、20 万普通（4）。
        Cost(gateway, "claude-opus-5-6", 1_000_000, 0, read: 600_000, written: 200_000).Should().Be(0.12m + 1m + 0.8m);
        Cost(gateway, "my-model", 1_000_000, 0, read: 600_000).Should().Be(1m, "没有配缓存价的按普通输入算");

        Cost(gateway, "claude-haiku-5-5", 100_000, 1_000).Should().Be(0.0105m);
        Cost(gateway, "claude-haiku-5-5", 200_000, 1_000, read: 100_000).Should().Be(0.05m + 0.005m + 0.0025m, "输入超过 10 万 token 时各项都是 5 倍");
    }

    private static decimal Cost(ModelGateway gateway, string model, long input, long output, long read = 0, long written = 0)
        => gateway.EstimateCostUsd(new ModelSelection("x", model), new UsageDetails
        {
            InputTokenCount = input,
            OutputTokenCount = output,
            CachedInputTokenCount = read,
            AdditionalCounts = written == 0 ? null : new() { [nameof(BetaUsage.CacheCreationInputTokens)] = written },
        });

    [Fact]
    public async Task Demo_client_comments_on_focus_task_then_summarizes()
    {
        using var client = new DemoChatClient();
        var taskId = Guid.NewGuid();
        var tools = new ChatOptions { Tools = [AIFunctionFactory.CreateDeclaration("tasks_comment", "comment", System.Text.Json.JsonDocument.Parse("{}").RootElement)] };
        List<ChatMessage> messages = [new(ChatRole.System, "sys"), new(ChatRole.User, $"focus_task_id: {taskId}")];

        var first = await client.GetResponseAsync(messages, tools, TestContext.Current.CancellationToken);
        var call = first.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Single();
        call.Name.Should().Be("tasks_comment");
        call.Arguments!["taskId"].Should().Be(taskId.ToString());

        messages.AddRange(first.Messages);
        messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "ok")]));
        var second = await client.GetResponseAsync(messages, tools, TestContext.Current.CancellationToken);
        second.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().Should().BeEmpty();
        second.Text.Should().NotBeNullOrWhiteSpace();
    }
}
