using System.Text.Json;
using AiNative.Application.Actions;
using AiNative.Application.Common;
using Microsoft.Extensions.AI;

namespace AiNative.UnitTests.Application;

public sealed class ActionToolsetTests
{
    [Theory]
    [InlineData("tasks.create", "tasks_create")]
    [InlineData("tasks.update_status", "tasks_update_status")]
    public void Tool_names_are_model_safe(string key, string expected)
        => ActionToolset.ToToolName(key).Should().Be(expected);

    [Fact]
    public void Pending_approval_is_explained_to_the_model()
    {
        var text = ActionToolset.FormatForModel(new ActionInvocationResult(ActionInvocationStatus.PendingApproval, ApprovalId: Guid.NewGuid()));

        text.Should().Contain("审批");
    }

    [Fact]
    public void Oversized_results_are_truncated_but_stay_valid_json()
    {
        var output = JsonSerializer.SerializeToElement(new { rows = Enumerable.Range(0, 5_000).Select(i => $"第 {i} 行 😀") });
        var text = ActionToolset.FormatForModel(new ActionInvocationResult(ActionInvocationStatus.Succeeded, Output: output));

        text.Length.Should().BeLessThanOrEqualTo(ActionToolset.MaxModelOutputChars);
        var parsed = PlatformJson.Parse(text);
        parsed.GetProperty("status").GetString().Should().Be("succeeded");
        parsed.GetProperty("truncated").GetBoolean().Should().BeTrue();
        parsed.GetProperty("message").GetString().Should().Contain("缩小范围");
    }

    [Fact]
    public void Small_results_are_passed_through()
    {
        var text = ActionToolset.FormatForModel(new ActionInvocationResult(ActionInvocationStatus.Succeeded, Output: JsonSerializer.SerializeToElement(new { id = 1 })));

        PlatformJson.Parse(text).TryGetProperty("truncated", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("demo_read", true)]
    [InlineData("demo_count", false)]
    [InlineData("mcp_gone_tool", true)]
    public async Task Outside_text_is_assumed_unless_a_known_action_rules_it_out(string tool, bool expected)
    {
        var toolset = await ActionToolset.CreateAsync(new FixedActions(new DemoAction("demo.read", true), new DemoAction("demo.count", false)), TestContext.Current.CancellationToken);
        List<ChatMessage> messages = [new(ChatRole.User, "查一下"), new(ChatRole.Assistant, [new FunctionCallContent("1", tool, null)])];

        toolset.HasOutsideText(messages).Should().Be(expected);
    }

    private sealed class DemoAction(string key, bool returnsOutsideText) : PlatformAction<object, string>
    {
        public override string Key => key;

        public override string ModuleKey => "demo";

        public override string Title => key;

        public override string Description => key;

        public override string RequiredFeature => "demo.view";

        public override bool ReturnsOutsideText => returnsOutsideText;

        protected override Task<string> ExecuteAsync(object input, ActionContext context, CancellationToken cancellationToken) => Task.FromResult(key);
    }

    private sealed class FixedActions(params IPlatformAction[] actions) : IActionInvoker
    {
        public Task<IReadOnlyList<IPlatformAction>> GetAllAsync(CancellationToken cancellationToken = default) => GetAvailableAsync(cancellationToken);

        public Task<IPlatformAction?> FindAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(actions.FirstOrDefault(a => a.Key == key));

        public Task<IReadOnlyList<IPlatformAction>> GetAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<IPlatformAction>>(actions);

        public JsonElement GetInputSchema(IPlatformAction action) => JsonSerializer.SerializeToElement(new { type = "object" });

        public Task<ActionInvocationResult> InvokeAsync(string key, JsonElement input, ActionInvocationOptions options, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
