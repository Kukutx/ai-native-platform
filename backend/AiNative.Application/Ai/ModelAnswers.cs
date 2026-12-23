using Microsoft.Extensions.AI;

namespace AiNative.Application.Ai;

public static class ModelAnswers
{
    /// <summary>
    /// 网关在回复上记下实际回答的模型（<see cref="ModelSelection"/>）用的键。
    /// </summary>
    public const string ServedByKey = "servedBy";

    /// <summary>
    /// 实际回答的模型。主模型出错时可能是配置的备用模型，用量和花费要记在它名下。
    /// </summary>
    public static ModelSelection ServedBy(this ChatResponse response, string provider, string model)
        => response.AdditionalProperties is { } properties && properties.TryGetValue(ServedByKey, out var value) && value is ModelSelection served
            ? served
            : new ModelSelection(provider, model);
}
