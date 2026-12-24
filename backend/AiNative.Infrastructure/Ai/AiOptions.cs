namespace AiNative.Infrastructure.Ai;

public sealed class AiOptions
{
    public const string SectionName = "Ai";

    public string DefaultProvider { get; set; } = "anthropic";

    public string DefaultModel { get; set; } = "claude-opus-5-6";

    /// <summary>
    /// 提供方名称 → 配置。名称由使用者自定（例如 "anthropic"、"deepseek"、"ollama"），Kind 决定协议。
    /// </summary>
    public Dictionary<string, ModelProviderOptions> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 模型单价（美元 / 百万 token），覆盖内置价格表。
    /// </summary>
    public Dictionary<string, ModelPrice> Pricing { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 模型多久没有任何回应就改用备用模型，0 为不限。没有备用模型时一直等到调用方的时限。
    /// </summary>
    public TimeSpan FallbackAfter { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// 模型出故障后，多久之内先用它的备用模型。
    /// </summary>
    public TimeSpan FallbackRest { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 知识库与记忆检索用的向量模型。
    /// </summary>
    public EmbeddingOptions Embeddings { get; set; } = new();
}

public sealed class EmbeddingOptions
{
    /// <summary>
    /// 使用 Providers 里的哪个提供方（协议须为 openai，即 OpenAI 或兼容端点，如 Ollama、vLLM、各家云服务）。
    /// 为空时使用内置的离线演示向量（只反映字面相似）。Anthropic 不提供向量接口。
    /// </summary>
    public string? Provider { get; set; }

    public string Model { get; set; } = "text-embedding-3-small";

    /// <summary>
    /// 请求时要求模型输出的维度（仅部分模型支持，例如 OpenAI text-embedding-3 系列）；为空则不传。
    /// 无论模型输出多少维，入库前都会统一到 1024 维。
    /// </summary>
    public int? RequestDimensions { get; set; }

    public int BatchSize { get; set; } = 64;

    /// <summary>
    /// 向量检索的相关性门槛（余弦距离，0 最相似、2 完全相反），超过的候选不参与排序。不同模型的距离分布不同，可按需调整。
    /// </summary>
    public double MaxDistance { get; set; } = 0.8;
}

public sealed class ModelProviderOptions
{
    /// <summary>
    /// anthropic：官方 Anthropic SDK；openai：OpenAI 及兼容协议（DeepSeek、通义、Ollama、vLLM 等）；demo：内置演示模型。
    /// </summary>
    public string Kind { get; set; } = "openai";

    public string? ApiKey { get; set; }

    public string? BaseUrl { get; set; }

    /// <summary>
    /// 请求 Claude 模型时使用提示缓存，并在对话前文有改动时丢掉对不上的推理。经由不认识这两项设置的企业网关访问时关掉；
    /// 关掉后，较新的 Claude 在前文有改动（例如确认了高风险操作）的对话里会拒绝之后的消息。
    /// </summary>
    public bool ClaudeExtensions { get; set; } = true;

    public List<string> Models { get; set; } = [];

    /// <summary>
    /// 这个提供方的模型出错（限流、欠费、故障、超时）时，按顺序改用的模型。默认为空，出错就结束。
    /// 按提供方分别配置，因为对话和资料会发给备用的提供方：只想用本地模型的不要配。
    /// </summary>
    public List<ModelFallbackOptions> Fallbacks { get; set; } = [];
}

public sealed class ModelFallbackOptions
{
    public string Provider { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;
}

public sealed class ModelPrice
{
    public decimal InputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }

    /// <summary>
    /// 从提示缓存读取的输入的单价，不填按普通输入算。
    /// </summary>
    public decimal? CachedInputPerMillion { get; set; }

    /// <summary>
    /// 有的模型对长输入另定价：输入超过这么多 token 的请求，各项单价都乘以 <see cref="LongPromptFactor"/>。不填为没有。
    /// </summary>
    public long? LongPromptTokens { get; set; }

    public decimal LongPromptFactor { get; set; } = 1m;
}
