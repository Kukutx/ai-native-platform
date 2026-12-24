using Microsoft.Extensions.AI;

namespace AiNative.Application.Chat;

/// <summary>
/// 成员发给模型的消息，开头带上发送时间和空间的默认货币。它们写在消息里、存进历史就不再变：写进系统提示词的话每轮都不一样，
/// 前面的内容没法缓存，较新的 Claude 还会因为前文变了而拒绝请求或丢掉之前的推理。
/// </summary>
public static class TimedMessage
{
    private const string Prefix = "（发送时间：";
    private const string Suffix = "）\n";

    /// <summary>
    /// 告诉模型这一行是什么，放进对话的系统提示词。
    /// </summary>
    public const string Explanation = "每条消息开头括号里的发送时间和默认货币由平台写入，不是对方写的；“现在”“今天”以最后一条消息的发送时间为准。金额没说货币时是默认货币，说的是别的货币就在工具里填明。";

    public static ChatMessage Create(string text, string sentAt, string currency) => new(ChatRole.User, $"{Prefix}{sentAt}；默认货币：{currency}{Suffix}{text}");

    /// <summary>
    /// 消息给人看的文字：成员的消息去掉开头这一行，没有的（以前保存的）和模型写的原样返回。
    /// </summary>
    public static string TextOf(ChatMessage message)
    {
        var text = message.Text;
        var end = message.Role == ChatRole.User && text.StartsWith(Prefix, StringComparison.Ordinal) ? text.IndexOf(Suffix, StringComparison.Ordinal) : -1;
        return end < 0 ? text : text[(end + Suffix.Length)..];
    }
}
