using System.Text.RegularExpressions;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 把界面里的 SQL 变成"粘到数据库客户端就能跑"的 SQL。
///
/// 程序内部用 @from / @to 这种命名占位，Oracle 执行前会自己改成 :from 再绑定变量，
/// 但实施把 SQL 复制到 PL/SQL Developer 里，@from 是不认的，中文别名也常被嫌。
/// 这里把占位直接换成字面量日期，粘过去就能出结果。
/// </summary>
public static class SqlPortable
{
    /// <summary>
    /// 参数叫 from / to 会踩 Oracle 的保留字：`:from` 直接 ORA-01745 无效的主机/绑定变量名。
    /// 统一改成 date_from / date_to，模型偶尔还是吐 @from，这里顺手纠回来。
    /// </summary>
    public static string NormalizeParamNames(string sql)
        => Regex.Replace(sql, @"([@:])(from|to)\b", m => m.Groups[1].Value + "date_" + m.Groups[2].Value.ToLowerInvariant(),
            RegexOptions.IgnoreCase);

    /// <summary>
    /// Oracle 里中文别名必须带双引号：`AS 报告医生` 会报 ORA-00923/00936。
    /// 模板和向导里写的都是不带引号的，生成时统一补上；ORDER BY 引用别名也得跟着加。
    /// </summary>
    public static string QuoteAliases(string sql)
    {
        sql = Regex.Replace(sql, @"\bAS\s+(?!"")([\u4e00-\u9fa5][^\s,)]*)", "AS \"$1\"");
        sql = Regex.Replace(sql, @"\bORDER\s+BY\s+(?!"")([\u4e00-\u9fa5][^\s,)]*)", "ORDER BY \"$1\"");
        return sql;
    }

    /// <summary>
    /// 按目标库统一参数占位：Oracle 用 :date_from，其余用 @date_from。
    /// 这样界面里那段 SQL 复制出去就是能跑的（PL/SQL Developer 会弹框让填绑定变量）。
    /// </summary>
    public static string ToBindStyle(string sql, string provider)
    {
        sql = QuoteAliases(sql);
        return provider == DbProviders.Oracle
            ? Regex.Replace(sql, @"@([A-Za-z_][A-Za-z0-9_]*)", ":$1")
            : Regex.Replace(sql, @":([A-Za-z_][A-Za-z0-9_]*)", "@$1");
    }

    public static string ToRunnable(string sql, string provider, IDictionary<string, string?> values)
    {
        return Regex.Replace(sql, @"[@:]([A-Za-z_][A-Za-z0-9_]*)", m =>
        {
            var name = m.Groups[1].Value;
            var v = values.TryGetValue(name, out var x) ? x : null;
            if (string.IsNullOrWhiteSpace(v)) return "NULL";

            if (DateTime.TryParse(v, out var dt))
            {
                // Oracle 不认 '2026-11-01' 这种字符串比较（会按 NLS_DATE_FORMAT 隐式转换），显式 TO_DATE 最稳
                return provider == DbProviders.Oracle
                    ? $"TO_DATE('{dt:yyyy-MM-dd}','YYYY-MM-DD')"
                    : $"'{dt:yyyy-MM-dd}'";
            }
            return "'" + v.Replace("'", "''") + "'";
        });
    }

    /// <summary>
    /// 体检：这条 SQL 里有没有"别的库才有的写法"。
    /// 映射是照着某个库认出来的，表达式在认的那天就固化了；
    /// 如果认的时候按 SQLite、现在要拿去 Oracle 跑，julianday/strftime 必炸（ORA-00936）。
    /// 这里只报警不改写——改表达式容易改出错数，还不如让人重新导一次字典。
    /// </summary>
    public static List<string> ForeignWords(string sql, string provider)
    {
        var bad = new List<string>();
        void Hit(string word, string pattern, params string[] belongTo)
        {
            if (belongTo.Contains(provider)) return;
            if (Regex.IsMatch(sql, pattern, RegexOptions.IgnoreCase)) bad.Add(word);
        }

        Hit("julianday()", @"julianday\s*\(", DbProviders.Sqlite);
        Hit("strftime()", @"strftime\s*\(", DbProviders.Sqlite);
        Hit("date()", @"\bdate\s*\(", DbProviders.Sqlite);
        Hit("DATEDIFF()", @"\bdatediff\s*\(", DbProviders.SqlServer);
        Hit("CONVERT()", @"\bconvert\s*\(", DbProviders.SqlServer);
        Hit("TIMESTAMPDIFF()", @"\btimestampdiff\s*\(", DbProviders.MySql);
        Hit("DATE_FORMAT()", @"\bdate_format\s*\(", DbProviders.MySql);
        Hit("EXTRACT(EPOCH...)", @"extract\s*\(\s*epoch", DbProviders.PostgreSql);
        Hit("TO_CHAR()", @"\bto_char\s*\(", DbProviders.Oracle, DbProviders.PostgreSql);
        return bad;
    }
}
