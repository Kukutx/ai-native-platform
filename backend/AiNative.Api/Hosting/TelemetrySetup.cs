using System.Diagnostics;
using AiNative.Application.Common;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AiNative.Api.Hosting;

/// <summary>
/// 追踪和指标用 OpenTelemetry 标准格式（OTLP）发给任何兼容的后端。配置了 OTEL_EXPORTER_OTLP_ENDPOINT 才打开，
/// 其余设置也用标准的 OTEL_ 变量。
/// </summary>
internal static class TelemetrySetup
{
    public static IServiceCollection AddTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                configuration["OTEL_SERVICE_NAME"] ?? "ainative",
                serviceVersion: typeof(TelemetrySetup).Assembly.GetName().Version?.ToString()))
            .WithTracing(tracing => tracing
                .AddSource("Microsoft.AspNetCore", "System.Net.Http", "Npgsql", Telemetry.SourceName)
                .SetSampler(new ParentBasedSampler(new WorkSampler()))
                .AddProcessor(new Redaction()))
            .WithMetrics(metrics => metrics.AddMeter(
                "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "System.Net.Http", "System.Runtime", "Npgsql", Telemetry.SourceName))
            .UseOtlpExporter();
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
    /// 追踪数据会发到平台之外，所以不导出具体网址：路径里可能有 Webhook 令牌，参数里可能有登录令牌（实时通道）和搜索内容，
    /// 工作流访问的外部网址也可能带密钥。看得到的是路由模板和主机名。错误说明是自由文字，也去掉，只留错误类别。
    /// </summary>
    private sealed class Redaction : BaseProcessor<Activity>
    {
        private static readonly string[] Tags = ["url.path", "url.query", "url.full"];

        public override void OnEnd(Activity data)
        {
            foreach (var tag in Tags)
            {
                if (data.GetTagItem(tag) is not null)
                {
                    data.SetTag(tag, null);
                }
            }

            if (data.StatusDescription is not null)
            {
                data.SetStatus(data.Status);
            }
        }
    }
}
