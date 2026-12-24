using System.Diagnostics;

namespace AiNative.Application.Common;

/// <summary>
/// 平台自己的追踪：智能体的一次运行、工作流的一次执行、每次调用动作各是一段，模型调用和数据库查询挂在它们下面。
/// 名称按 OpenTelemetry 的生成式 AI 约定。只记编号和状态，不记名称、参数和内容。
/// </summary>
public static class Telemetry
{
    public const string SourceName = "AiNative";

    private static readonly ActivitySource Source = new(SourceName);

    internal static Activity? StartAgentRun(Guid tenantId, Guid agentId, Guid runId)
        => Source.StartActivity("invoke_agent")?
            .SetTag("gen_ai.operation.name", "invoke_agent")
            .SetTag("gen_ai.agent.id", agentId)
            .SetTag("ainative.tenant.id", tenantId)
            .SetTag("ainative.run.id", runId);

    internal static Activity? StartWorkflowRun(Guid tenantId, Guid workflowId, Guid runId)
        => Source.StartActivity("invoke_workflow")?
            .SetTag("gen_ai.operation.name", "invoke_workflow")
            .SetTag("ainative.workflow.id", workflowId)
            .SetTag("ainative.tenant.id", tenantId)
            .SetTag("ainative.run.id", runId);

    internal static Activity? StartAction(string key)
        => Source.StartActivity($"execute_tool {key}")?
            .SetTag("gen_ai.operation.name", "execute_tool")
            .SetTag("gen_ai.tool.name", key);

    /// <summary>
    /// 标记这一段失败。原因可能带有业务内容，只记类别，详情看执行记录。
    /// </summary>
    internal static void Fail(this Activity? activity, string kind) => activity?.SetTag("error.type", kind).SetStatus(ActivityStatusCode.Error);
}
