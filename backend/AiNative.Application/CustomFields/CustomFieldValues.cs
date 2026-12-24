using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiNative.Application.Common;
using AiNative.Domain.Common;

namespace AiNative.Application.CustomFields;

public static partial class CustomFieldLimits
{
    public const int MaxOptions = 100;
    public const int MaxOptionLength = 100;
    public const int MaxTextLength = 2_000;
    public const int MaxLongTextLength = 20_000;

    public static bool HasOptions(CustomFieldType type) => type is CustomFieldType.Select or CustomFieldType.MultiSelect;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    public static partial Regex KeyPattern();
}

/// <summary>
/// 自定义字段的取值规范：界面、接口、智能体和导入提交的值都先经过这里，存进数据库的是统一的形式。
/// 文本为字符串，数字为 JSON 数字，日期为 yyyy-MM-dd 字符串，单选为选项原文，多选为选项数组，是否只存 true，关联为对方的 ID。
/// 空值（null、空字符串、空数组、否）不存。
/// </summary>
public static class CustomFieldValues
{
    private static readonly string[] DateFormats = ["yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "yyyyMMdd", "yyyy年M月d日"];

    private static readonly HashSet<string> TrueWords = new(StringComparer.OrdinalIgnoreCase) { "true", "1", "yes", "y", "是", "√", "✓", "✔", "对" };

    private static readonly HashSet<string> FalseWords = new(StringComparer.OrdinalIgnoreCase) { "false", "0", "no", "n", "否", "×", "✗", "不是" };

    /// <summary>
    /// 比较修改前后的选项：去掉了哪些，哪些只改了大小写（旧写法 → 新写法，算同一个选项）。
    /// </summary>
    public static (IReadOnlyList<string> Removed, IReadOnlyDictionary<string, string> Renamed) CompareOptions(IReadOnlyList<string> previous, IReadOnlyList<string> current)
    {
        var removed = new List<string>();
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var option in previous)
        {
            var kept = current.FirstOrDefault(o => string.Equals(o, option, StringComparison.OrdinalIgnoreCase));
            if (kept is null)
            {
                removed.Add(option);
            }
            else if (kept != option)
            {
                renamed[option] = kept;
            }
        }

        return (removed, renamed);
    }

    /// <param name="normalized">规范后的值；为 null 表示空值，不存这个字段。</param>
    public static bool TryNormalize(ICustomField field, JsonElement value, out JsonElement? normalized, [NotNullWhen(false)] out string? error)
    {
        normalized = null;
        error = null;
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return true;
        }

        switch (field.Type)
        {
            case CustomFieldType.Text or CustomFieldType.LongText:
                if (Scalar(value) is not { } text)
                {
                    error = $"{field.Label}需要填写文字。";
                    return false;
                }

                var max = field.Type == CustomFieldType.LongText ? CustomFieldLimits.MaxLongTextLength : CustomFieldLimits.MaxTextLength;
                if (text.Length > max)
                {
                    error = $"{field.Label}最多 {max} 个字。";
                    return false;
                }

                normalized = text.Length == 0 ? null : JsonSerializer.SerializeToElement(text, PlatformJson.Options);
                return true;

            case CustomFieldType.Number:
                if (value.ValueKind == JsonValueKind.Number)
                {
                    if (!value.TryGetDecimal(out var exact))
                    {
                        error = $"{field.Label}超出了数字的范围。";
                        return false;
                    }

                    normalized = JsonSerializer.SerializeToElement(exact, PlatformJson.Options);
                    return true;
                }

                var raw = value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : null;
                if (raw?.Length == 0)
                {
                    return true;
                }

                var cleaned = raw?.Replace(",", string.Empty, StringComparison.Ordinal).Replace("，", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
                if (cleaned is null || !decimal.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    error = $"{field.Label}需要填写数字。";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(number, PlatformJson.Options);
                return true;

            case CustomFieldType.Date:
                var dateText = value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : null;
                if (dateText?.Length == 0)
                {
                    return true;
                }

                if (dateText is null || ParseDate(dateText) is not { } date)
                {
                    error = $"{field.Label}需要填写日期，例如 2026-10-12。";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), PlatformJson.Options);
                return true;

            case CustomFieldType.Select:
                if (Scalar(value) is not { } choice)
                {
                    error = $"{field.Label}只能选一个选项。";
                    return false;
                }

                if (choice.Length == 0)
                {
                    return true;
                }

                if (Option(field, choice) is not { } option)
                {
                    error = $"{field.Label}没有「{choice}」这个选项。";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(option, PlatformJson.Options);
                return true;

            case CustomFieldType.MultiSelect:
                List<string> items;
                if (value.ValueKind == JsonValueKind.Array)
                {
                    items = [];
                    foreach (var item in value.EnumerateArray())
                    {
                        if (Scalar(item) is not { } itemText)
                        {
                            error = $"{field.Label}的选项需要是文字。";
                            return false;
                        }

                        if (itemText.Length > 0)
                        {
                            items.Add(itemText);
                        }
                    }
                }
                else if (Scalar(value) is { } joined)
                {
                    items = [.. SplitList(joined)];
                }
                else
                {
                    error = $"{field.Label}需要选择选项。";
                    return false;
                }

                var options = new List<string>();
                foreach (var item in items)
                {
                    if (Option(field, item) is not { } matched)
                    {
                        error = $"{field.Label}没有「{item}」这个选项。";
                        return false;
                    }

                    if (!options.Contains(matched, StringComparer.Ordinal))
                    {
                        options.Add(matched);
                    }
                }

                normalized = options.Count == 0 ? null : JsonSerializer.SerializeToElement(options, PlatformJson.Options);
                return true;

            case CustomFieldType.Checkbox:
                bool? flag = value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number when value.TryGetDecimal(out var n) && n is 0 or 1 => n == 1,
                    JsonValueKind.String when value.GetString()!.Trim() is var word && (word.Length == 0 || FalseWords.Contains(word)) => false,
                    JsonValueKind.String when TrueWords.Contains(value.GetString()!.Trim()) => true,
                    _ => null,
                };
                if (flag is null)
                {
                    error = $"{field.Label}需要填写“是”或“否”。";
                    return false;
                }

                normalized = flag.Value ? JsonSerializer.SerializeToElement(true, PlatformJson.Options) : null;
                return true;

            case CustomFieldType.Link:
                if (Scalar(value) is { Length: 0 })
                {
                    return true;
                }

                if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var linked))
                {
                    error = $"{field.Label}需要填写关联记录的 ID。";
                    return false;
                }

                normalized = JsonSerializer.SerializeToElement(linked, PlatformJson.Options);
                return true;

            default:
                error = $"{field.Label}的类型不受支持。";
                return false;
        }
    }

    /// <summary>
    /// 在已有值的基础上应用修改（<paramref name="current"/> 为空即整体替换），再检查必填。
    /// 修改里出现未定义的字段、值不合法、缺了必填字段时，把错误按字段标识写进 <paramref name="errors"/>。
    /// 已删除字段的残留值不会带出来。
    /// </summary>
    public static Dictionary<string, JsonElement> Merge(
        IReadOnlyList<ICustomField> fields,
        IReadOnlyDictionary<string, JsonElement>? current,
        IReadOnlyDictionary<string, JsonElement> changes,
        IDictionary<string, string> errors)
    {
        var byKey = fields.ToDictionary(f => f.Key, StringComparer.Ordinal);
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (key, value) in current ?? new Dictionary<string, JsonElement>())
        {
            if (byKey.ContainsKey(key))
            {
                result[key] = value;
            }
        }

        foreach (var (key, value) in changes)
        {
            if (!byKey.TryGetValue(key, out var field))
            {
                errors[key] = $"没有标识为「{key}」的自定义字段。";
                continue;
            }

            if (!TryNormalize(field, value, out var normalized, out var error))
            {
                errors[key] = error;
                continue;
            }

            if (normalized is { } stored)
            {
                result[key] = stored;
            }
            else
            {
                result.Remove(key);
            }
        }

        foreach (var field in fields.Where(f => f.Required && !result.ContainsKey(f.Key) && !errors.ContainsKey(f.Key)))
        {
            errors[field.Key] = $"请填写{field.Label}。";
        }

        return result;
    }

    /// <summary>
    /// 把值转成给人看的文字（导入预览、提示里用）。
    /// </summary>
    public static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => string.Join("、", value.EnumerateArray().Select(Display)),
        JsonValueKind.True => "是",
        JsonValueKind.False => "否",
        JsonValueKind.String => value.GetString()!,
        _ => value.GetRawText(),
    };

    /// <summary>
    /// 把一段文字拆成多个值（标签、多选项）：逗号、顿号、分号、竖线和换行都算分隔符，中英文标点都可以。
    /// </summary>
    public static IEnumerable<string> SplitList(string text)
        => text.Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static readonly char[] ListSeparators = [',', '，', '、', ';', '；', '|', '\n', '\r'];

    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!.Trim(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    private static string? Option(ICustomField field, string text)
        => field.Options.FirstOrDefault(o => string.Equals(o, text, StringComparison.OrdinalIgnoreCase));

    private static DateOnly? ParseDate(string text)
    {
        if (DateOnly.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        // 带时间的写法（2026-10-12T08:00:00Z、2026-10-12 08:00）取日期部分，不做时区换算。
        return text.Length > 10 && text[10] is 'T' or ' '
               && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var prefix)
            ? prefix
            : null;
    }
}
