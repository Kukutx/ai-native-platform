using System.ClientModel;
using System.Text.RegularExpressions;
using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;

namespace AiNative.Infrastructure.Ai;

/// <summary>
/// 按协议创建 IChatClient。新增协议只需注册一个新的工厂。
/// </summary>
public interface IChatClientFactory
{
    string Kind { get; }

    bool IsConfigured(ModelProviderOptions options);

    IChatClient Create(ModelProviderOptions options, string model);
}

/// <summary>
/// Claude：官方 Anthropic SDK，自带 Microsoft.Extensions.AI 适配（自适应思考、推理块签名回传）。
/// </summary>
internal sealed class AnthropicChatClientFactory : IChatClientFactory
{
    public string Kind => "anthropic";

    public bool IsConfigured(ModelProviderOptions options)
        => !string.IsNullOrWhiteSpace(options.ApiKey) || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"));

    public IChatClient Create(ModelProviderOptions options, string model)
    {
        IAnthropicClient client = new AnthropicClient
        {
            ApiKey = string.IsNullOrWhiteSpace(options.ApiKey) ? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") : options.ApiKey,
        };
        if (!string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            var baseUrl = options.BaseUrl;
            client = client.WithOptions(o => o with { BaseUrl = baseUrl });
        }

        return new SafeCallIdsChatClient(options.ClaudeExtensions && ClaudeChatClient.IsClaude(model)
            ? new ClaudeChatClient(client.Beta.AsIChatClient(model), model)
            : client.AsIChatClient(model));
    }
}

/// <summary>
/// Anthropic 只接受由字母、数字、下划线和连字符组成的调用编号。对话历史里可能有别的模型给的编号
/// （例如 functions.search:0），原样发过去整个请求都会被拒绝，所以把其余字符换成下划线。
/// </summary>
internal sealed partial class SafeCallIdsChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => base.GetResponseAsync(messages.Select(Safe), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(messages.Select(Safe), options, cancellationToken);

    private static ChatMessage Safe(ChatMessage message)
    {
        if (!message.Contents.Any(c => c is FunctionCallContent call && Unsafe().IsMatch(call.CallId) || c is FunctionResultContent result && Unsafe().IsMatch(result.CallId)))
        {
            return message;
        }

        var safe = message.Clone();
        safe.Contents =
        [
            .. message.Contents.Select(c => c switch
            {
                FunctionCallContent call => new FunctionCallContent(Unsafe().Replace(call.CallId, "_"), call.Name, call.Arguments),
                FunctionResultContent result => new FunctionResultContent(Unsafe().Replace(result.CallId, "_"), result.Result),
                _ => c,
            }),
        ];
        return safe;
    }

    [GeneratedRegex("[^a-zA-Z0-9_-]")]
    private static partial Regex Unsafe();
}

/// <summary>
/// OpenAI 及兼容协议。BaseUrl 指向兼容端点即可接入国内外各家模型或本地 Ollama。
/// </summary>
internal sealed class OpenAiChatClientFactory : IChatClientFactory
{
    public string Kind => "openai";

    public bool IsConfigured(ModelProviderOptions options)
        => !string.IsNullOrWhiteSpace(options.ApiKey) || !string.IsNullOrWhiteSpace(options.BaseUrl);

    public IChatClient Create(ModelProviderOptions options, string model)
    {
        var clientOptions = new OpenAIClientOptions();
        if (!string.IsNullOrWhiteSpace(options.BaseUrl))
        {
            clientOptions.Endpoint = new Uri(options.BaseUrl);
        }

        // 本地端点（如 Ollama）不校验密钥，但客户端要求非空。
        var key = string.IsNullOrWhiteSpace(options.ApiKey) ? "not-required" : options.ApiKey;
        return new OpenAIClient(new ApiKeyCredential(key), clientOptions).GetChatClient(model).AsIChatClient();
    }
}

internal sealed class DemoChatClientFactory : IChatClientFactory
{
    public string Kind => "demo";

    public bool IsConfigured(ModelProviderOptions options) => true;

    public IChatClient Create(ModelProviderOptions options, string model) => new DemoChatClient();
}
