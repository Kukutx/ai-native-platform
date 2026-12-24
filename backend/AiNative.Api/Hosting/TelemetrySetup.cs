using System.Collections.Frozen;
using System.Diagnostics;
using AiNative.Application.Common;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AiNative.Api.Hosting;

/// <summary>
/// 追踪和指标用 OpenTelemetry 标准格式（OTLP）发给任何兼容的后端。配置了 OTEL_EXPORTER_OTLP_ENDPOINT 才打开，
/// 其余设置也用标准的 OTEL_ 变量。不用 UseOtlpExporter：它会连日志一起导出，日志里有错误详情。
/// </summary>
internal static class TelemetrySetup
{
    private static readonly string[] Sources = ["Microsoft.AspNetCore", "System.Net.Http", "Npgsql", Telemetry.SourceName];

    public static IServiceCollection AddTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            return services;
        }

        var name = configuration["OTEL_SERVICE_NAME"];
        var work = new WorkSampler();
        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                string.IsNullOrWhiteSpace(name) ? "ainative" : name,
                serviceVersion: typeof(TelemetrySetup).Assembly.GetName().Version?.ToString()))
            .WithTracing(tracing => tracing
                .AddSource(Sources)
                // 请求自带的 traceparent 只用来接上链路，记不记由平台自己定，否则外面的人发个请求头就能让它多记或不记。
                .SetSampler(new ParentBasedSampler(work, remoteParentSampled: work, remoteParentNotSampled: work))
                .AddInstrumentation(Redaction.HideExceptionTexts)
                .AddProcessor(new Redaction())
                .AddOtlpExporter())
            .WithMetrics(metrics => metrics
                .AddMeter(
                    "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "System.Net.Http", "System.Runtime", "Npgsql", Telemetry.SourceName)
                .AddOtlpExporter());
        return services;
    }

    /// <summary>
    /// 决定一条链路要不要记：接口请求、智能体和工作流的执行要记；网页文件、健康检查和后台轮询数据库的查询
    /// （没有上级，每几秒就有好几条）不记，记下来只会淹没有用的。
    /// </summary>
    private sealed class WorkSampler : Sampler
    {
        private static readonly string[] Paths = ["/api", "/hubs", "/mcp"];

        public override SamplingResult ShouldSample(in SamplingParameters samplingParameters) => new(samplingParameters.Kind switch
        {
            ActivityKind.Client => SamplingDecision.Drop,
            ActivityKind.Server => IsWork(samplingParameters.Tags) ? SamplingDecision.RecordAndSample : SamplingDecision.Drop,
            _ => SamplingDecision.RecordAndSample,
        });

        private static bool IsWork(IEnumerable<KeyValuePair<string, object?>>? tags)
            => tags?.FirstOrDefault(t => t.Key == "url.path").Value is string path
               && Array.Exists(Paths, p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase) && (path.Length == p.Length || path[p.Length] == '/'));
    }

    /// <summary>
    /// 追踪数据会发到平台之外，所以只放行下面这些字段，其余一律去掉，升级各个库之后新冒出来的也一样。
    /// 特别不能有的：具体网址（路径里可能有 Webhook 令牌，参数里可能有登录令牌和搜索内容）、成员的 IP 和浏览器、
    /// 数据库连接信息、提问和回答。错误说明是自由文字，也去掉，只留类别。
    /// </summary>
    private sealed class Redaction : BaseProcessor<Activity>
    {
        private static readonly FrozenSet<string> Allowed = FrozenSet.Create(
            StringComparer.Ordinal,
            "ainative.action.status", "ainative.run.id", "ainative.tenant.id", "ainative.workflow.id",
            "db.collection.name", "db.namespace", "db.operation.name", "db.query.text", "db.response.status_code", "db.system.name",
            "error.type",
            "gen_ai.agent.id", "gen_ai.operation.name", "gen_ai.provider.name", "gen_ai.request.max_tokens", "gen_ai.request.model",
            "gen_ai.request.stream", "gen_ai.response.finish_reasons", "gen_ai.response.id", "gen_ai.response.model",
            "gen_ai.response.time_to_first_chunk", "gen_ai.tool.name", "gen_ai.usage.cache_creation.input_tokens",
            "gen_ai.usage.cache_read.input_tokens", "gen_ai.usage.input_tokens", "gen_ai.usage.output_tokens",
            "gen_ai.usage.reasoning.output_tokens",
            "http.long_running", "http.request.method", "http.request.resend_count", "http.response.status_code", "http.route",
            "network.protocol.version", "server.address", "server.port", "url.scheme");

        /// <summary>
        /// 异常会作为事件记进追踪，自带说明和堆栈；数据库的堆栈里有出错的数据。事件记下之后改不了，只能在记的时候换成空的。
        /// </summary>
        public static ActivityListener HideExceptionTexts()
        {
            var listener = new ActivityListener
            {
                ShouldListenTo = source => Sources.Contains(source.Name),
                ExceptionRecorder = static (Activity _, Exception _, ref TagList tags) =>
                {
                    tags.Add("exception.message", string.Empty);
                    tags.Add("exception.stacktrace", string.Empty);
                },
            };
            ActivitySource.AddActivityListener(listener);
            return listener;
        }

        public override void OnEnd(Activity data)
        {
            foreach (var tag in data.TagObjects.Select(t => t.Key).Where(key => !Allowed.Contains(key)).ToList())
            {
                data.SetTag(tag, null);
            }

            if (data.StatusDescription is not null)
            {
                data.SetStatus(data.Status);
            }
        }
    }
}
