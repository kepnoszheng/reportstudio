using System.Text.RegularExpressions;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 语句白名单校验。
/// 报表工具必然要放开 SQL，这一层是必需的守门员：
/// 剥注释、剥字符串字面量之后，只允许单条 SELECT/WITH，并拦掉改数据的动词。
/// </summary>
public static class SqlSafety
{
    private static readonly string[] BlackList =
    {
        "insert", "update", "delete", "drop", "alter", "create", "truncate",
        "grant", "revoke", "exec", "execute", "attach", "detach", "pragma",
        "vacuum", "reindex", "begin", "commit", "rollback", "into", "merge",
        "call", "backup", "restore", "shutdown", "kill", "sp_"
    };

    public static void Validate(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) throw new BusinessException("SQL 不能为空");

        var s = Regex.Replace(sql, @"/\*[\s\S]*?\*/", " ");
        s = Regex.Replace(s, @"--[^\n]*", " ");
        s = Regex.Replace(s, @"'([^']|'')*'", "''");

        var body = s.Trim();
        if (body.EndsWith(';')) body = body[..^1].TrimEnd();
        if (body.Contains(';'))
            throw new BusinessException("只允许单条 SQL，不能用分号串联多条语句");

        if (!Regex.IsMatch(body, @"^\s*(select|with)\b", RegexOptions.IgnoreCase))
            throw new BusinessException("只允许 SELECT / WITH 查询语句");

        foreach (var kw in BlackList)
        {
            var pattern = kw.EndsWith('_') ? $@"\b{kw}" : $@"\b{kw}\b";
            if (Regex.IsMatch(body, pattern, RegexOptions.IgnoreCase))
                throw new BusinessException($"SQL 中出现不允许的关键字：{kw.ToUpperInvariant()}");
        }
    }

    /// <summary>
    /// 抽出参数名，保持出现顺序去重。@from 和 :from 都认 ——
    /// 生成的 SQL 按目标库写成 :from（Oracle），粘到 PL/SQL Developer 里能直接用。
    /// </summary>
    public static List<string> ExtractParams(string? sql)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(sql)) return list;
        foreach (Match m in Regex.Matches(sql, @"[@:]([A-Za-z_][A-Za-z0-9_]*)"))
        {
            var name = m.Groups[1].Value;
            if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
        }
        return list;
    }

    /// <summary>默认值支持 today / -30 / 2026-01-01。</summary>
    public static string? ResolveDefault(string? def)
    {
        if (string.IsNullOrWhiteSpace(def)) return null;
        var d = def.Trim();
        if (d.Equals("today", StringComparison.OrdinalIgnoreCase)) return DateTime.Today.ToString("yyyy-MM-dd");
        if (Regex.IsMatch(d, @"^-\d+$")) return DateTime.Today.AddDays(int.Parse(d)).ToString("yyyy-MM-dd");
        return d;
    }
}
