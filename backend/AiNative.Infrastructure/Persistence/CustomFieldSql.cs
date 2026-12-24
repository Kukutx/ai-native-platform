namespace AiNative.Infrastructure.Persistence;

/// <summary>
/// 自定义字段的值存在 jsonb 里，删除字段、删除或改写选项时一条语句处理整类记录。这里是各模块共用的 SQL 片段。
/// <paramref name="column"/> 只接受代码里写死的列名；字段标识和选项一律是参数。
/// </summary>
internal static class CustomFieldSql
{
    /// <summary>
    /// 去掉单选里已删除选项的条件。
    /// </summary>
    public static string HasSelected(string column, string key, string options) => $"{column} ->> {key} = ANY({options})";

    /// <summary>
    /// 多选里至少选了一个已删除选项的条件。
    /// </summary>
    public static string HasAnySelected(string column, string key, string options)
        => $"jsonb_typeof({column} -> {key}) = 'array' AND ({column} -> {key}) ?| {options}";

    /// <summary>
    /// 多选去掉已删除的选项，保持原来的先后；去完为空就去掉整个字段。
    /// </summary>
    public static string WithoutSelected(string column, string key, string options)
        => $"""
            (SELECT CASE WHEN count(*) = 0 THEN {column} - {key}
                         ELSE jsonb_set({column}, ARRAY[{key}], jsonb_agg(item ORDER BY position)) END
             FROM jsonb_array_elements_text({column} -> {key}) WITH ORDINALITY AS items(item, position)
             WHERE NOT (item = ANY({options})))
            """;

    /// <summary>
    /// 单选的选项换成新写法；<paramref name="from"/> 与 <paramref name="to"/> 按位置对应。
    /// </summary>
    public static string RenameSelected(string column, string key, string from, string to)
        => $"jsonb_set({column}, ARRAY[{key}], to_jsonb(({to}::text[])[array_position({from}::text[], {column} ->> {key})]))";

    /// <summary>
    /// 多选里的选项换成新写法，其余不变，保持原来的先后。
    /// </summary>
    public static string RenameInList(string column, string key, string from, string to)
        => $"""
            jsonb_set({column}, ARRAY[{key}], (
                SELECT jsonb_agg(COALESCE(({to}::text[])[array_position({from}::text[], item)], item) ORDER BY position)
                FROM jsonb_array_elements_text({column} -> {key}) WITH ORDINALITY AS items(item, position)))
            """;
}
