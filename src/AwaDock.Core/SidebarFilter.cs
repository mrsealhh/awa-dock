using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>
/// 侧栏会话筛选的纯文本匹配规则：查询按空白拆 token，全部 token 命中（AND，不区分大小写）。
/// 只用于标题 / 项目 / 后端 / 状态 / 归档等索引字段，不扫描消息正文。
/// </summary>
public static class SidebarFilter
{
    public static IReadOnlyList<string> Tokenize(string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<string>();
        return query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public static bool Matches(IReadOnlyList<string> tokens, string? haystack)
    {
        if (tokens is null || tokens.Count == 0) return true;
        if (string.IsNullOrEmpty(haystack)) return false;
        for (int i = 0; i < tokens.Count; i++)
        {
            string token = tokens[i];
            if (token.Length == 0) continue;
            if (haystack.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) return false;
        }
        return true;
    }

    public static bool Matches(string? query, string? haystack) =>
        Matches(Tokenize(query), haystack);
}
