using System.Collections.Concurrent;
using AiNative.Application.Ai;
using AiNative.Application.Common;
using AiNative.Contracts.Platform;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AiNative.Infrastructure.Ai;

/// <summary>
/// 多模型网关实现：按配置的提供方创建并缓存 IChatClient，统一计价。
/// 默认提供方没有配置密钥时自动回退到演示模型，保证开箱可用。换备用模型见 <see cref="GatewayChatClient"/>。
/// </summary>
internal sealed class ModelGateway : IModelGateway
{
    public const string DemoProvider = "demo";

    private static readonly IReadOnlyDictionary<string, ModelPrice> BuiltInPrices = new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase)
    {
        ["claude-fable-5-2"] = new() { InputPerMillion = 8m, OutputPerMillion = 40m, CachedInputPerMillion = 0.20m },
        ["claude-fable-5-1"] = new() { InputPerMillion = 10m, OutputPerMillion = 50m, CachedInputPerMillion = 0.25m },
        ["claude-opus-5-6"] = new() { InputPerMillion = 4m, OutputPerMillion = 20m, CachedInputPerMillion = 0.20m },
        ["claude-opus-5-5"] = new() { InputPerMillion = 4m, OutputPerMillion = 20m, CachedInputPerMillion = 0.20m },
        ["claude-opus-5"] = new() { InputPerMillion = 5m, OutputPerMillion = 25m, CachedInputPerMillion = 0.50m },
        ["claude-sonnet-5-6"] = new() { InputPerMillion = 2m, OutputPerMillion = 10m, CachedInputPerMillion = 0.10m },
        ["claude-sonnet-5-5"] = new() { InputPerMillion = 2m, OutputPerMillion = 10m, CachedInputPerMillion = 0.10m },
        ["claude-haiku-5-5"] = new() { InputPerMillion = 0.10m, OutputPerMillion = 0.50m, CachedInputPerMillion = 0.01m, LongPromptTokens = 100_000, LongPromptFactor = 5m },
    };

    // Anthropic 对写入提示缓存的部分多收 25%，并在用量里单独列出；别的服务写缓存不另收费，也没有这一项。
    private const string CacheWriteTokens = "CacheCreationInputTokens";
    private const decimal CacheWriteFactor = 1.25m;

    private readonly AiOptions _options;
    private readonly Dictionary<string, IChatClientFactory> _factories;
    private readonly Dictionary<string, ModelProviderOptions> _providers;
    private readonly ConcurrentDictionary<(string Provider, string Model), IChatClient> _clients = new();
    private readonly ModelRests _rests;
    private readonly ILogger _logger;

    public ModelGateway(IOptions<AiOptions> options, IEnumerable<IChatClientFactory> factories, TimeProvider clock, ILogger<ModelGateway> logger)
    {
        _options = options.Value;
        _rests = new ModelRests(_options.FallbackRest, clock);
        _logger = logger;
        _factories = factories.ToDictionary(f => f.Kind, StringComparer.OrdinalIgnoreCase);
        _providers = new Dictionary<string, ModelProviderOptions>(_options.Providers, StringComparer.OrdinalIgnoreCase);
        _providers.TryAdd(DemoProvider, new ModelProviderOptions { Kind = "demo", Models = ["demo"] });

        Default = IsConfigured(_options.DefaultProvider)
            ? new ModelSelection(_options.DefaultProvider, _options.DefaultModel)
            : new ModelSelection(DemoProvider, "demo");
        if (Default.Provider == DemoProvider)
        {
            logger.LogWarning("Default model provider {Provider} is not configured; falling back to the demo model.", _options.DefaultProvider);
        }

        var fallbacks = _providers.Where(p => IsConfigured(p.Key))
            .SelectMany(p => p.Value.Fallbacks.Select(f => (For: p.Key, f.Provider, f.Model)))
            .ToLookup(f => IsConfigured(f.Provider) && !string.IsNullOrWhiteSpace(f.Model));
        foreach (var (provider, fallbackProvider, fallbackModel) in fallbacks[false])
        {
            logger.LogWarning("Fallback {Fallback}/{Model} of provider {Provider} is not configured and will be skipped.", fallbackProvider, fallbackModel, provider);
        }

        // 没有单价的模型花费恒为 0，月度预算对它不起作用。免费的本地模型可以把单价显式配成 0 来消除提醒。
        var models = _providers.Where(p => p.Key != DemoProvider && IsConfigured(p.Key))
            .SelectMany(p => p.Value.Models.Select(m => (Provider: p.Key, Model: m)))
            .Append((Provider: Default.Provider, Model: Default.Model))
            .Concat(fallbacks[true].Select(f => (f.Provider, f.Model)))
            .Where(m => m.Provider != DemoProvider)
            .Distinct();
        foreach (var (provider, model) in models)
        {
            if (!HasPrice(model))
            {
                logger.LogWarning(
                    "Model {Model} of provider {Provider} has no price; its usage is recorded as $0 and monthly budgets will not limit it. Set Ai:Pricing:{Model}:InputPerMillion and OutputPerMillion (0 for free local models).",
                    model, provider, model);
            }
        }
    }

    public ModelSelection Default { get; }

    public bool HasProvider(string provider) => _providers.ContainsKey(provider) && IsConfigured(provider);

    public IChatClient GetClient(string provider, string model)
    {
        if (!HasProvider(provider))
        {
            throw new ConflictException("model.provider_unavailable", $"模型提供方 {provider} 未配置或缺少密钥。");
        }

        return _clients.GetOrAdd((provider.ToLowerInvariant(), model), _ =>
        {
            var main = Named(provider, model);
            List<ModelCandidate> candidates = [new(main, Create(main))];
            foreach (var spare in _providers[provider].Fallbacks
                .Where(f => HasProvider(f.Provider) && !string.IsNullOrWhiteSpace(f.Model))
                .Select(f => Named(f.Provider, f.Model))
                .Where(t => t != main)
                .Distinct())
            {
                try
                {
                    candidates.Add(new ModelCandidate(spare, Create(spare)));
                }
                catch (Exception ex)
                {
                    // 备用模型配错了（例如地址不是网址）不能连累正常的主模型。
                    _logger.LogWarning(ex, "Fallback {Fallback}/{Model} of provider {Provider} cannot be used and will be skipped.", spare.Provider, spare.Model, main.Provider);
                }
            }

            return new GatewayChatClient(candidates, _rests, _options.FallbackAfter, _logger);
        });
    }

    /// <summary>
    /// 提供方名称不分大小写，统一成配置里的写法：用量按名称汇总，推理内容也按名称认主人。
    /// </summary>
    private ModelSelection Named(string provider, string model)
        => new(_providers.Keys.First(k => string.Equals(k, provider, StringComparison.OrdinalIgnoreCase)), model);

    /// <summary>
    /// 每个模型客户端都带追踪：模型、用量、耗时和错误，换到备用模型时各记一段。
    /// 不记提问和回答的内容；错误已经由网关记日志，这里不再传日志器。
    /// </summary>
    private IChatClient Create(ModelSelection target)
    {
        var options = _providers[target.Provider];
        return _factories.TryGetValue(options.Kind, out var factory)
            ? new OpenTelemetryChatClient(factory.Create(options, target.Model), logger: null, Telemetry.SourceName) { EnableSensitiveData = false }
            : throw new ConflictException("model.kind_unsupported", $"不支持的模型协议 {options.Kind}。");
    }

    public decimal EstimateCostUsd(ModelSelection served, UsageDetails? usage)
    {
        if (usage is null || !TryGetPrice(served.Model, out var price))
        {
            return 0m;
        }

        // 输入总数里已经包含读取和写入缓存的部分。
        var input = usage.InputTokenCount ?? 0;
        var read = Math.Min(usage.CachedInputTokenCount ?? 0, input);
        var written = Math.Min(usage.AdditionalCounts?.GetValueOrDefault(CacheWriteTokens) ?? 0, input - read);
        var cost = (input - read - written) * price.InputPerMillion
                   + read * (price.CachedInputPerMillion ?? price.InputPerMillion)
                   + written * price.InputPerMillion * CacheWriteFactor
                   + (usage.OutputTokenCount ?? 0) * price.OutputPerMillion;
        if (price.LongPromptTokens is { } limit && input > limit)
        {
            cost *= price.LongPromptFactor;
        }

        return Math.Round(cost / 1_000_000m, 6);
    }

    public ModelCatalogDto Describe() => new(
        Default.Provider,
        Default.Model,
        [.. _providers.Select(p => new ModelProviderDto(p.Key, p.Value.Kind, p.Value.Models, IsConfigured(p.Key)))]);

    private bool HasPrice(string model) => TryGetPrice(model, out _);

    private bool TryGetPrice(string model, out ModelPrice price)
        => _options.Pricing.TryGetValue(model, out price!) || BuiltInPrices.TryGetValue(model, out price!);

    private bool IsConfigured(string provider)
        => _providers.TryGetValue(provider, out var options)
           && _factories.TryGetValue(options.Kind, out var factory)
           && factory.IsConfigured(options);
}
