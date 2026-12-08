using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 方言差异都收在这里：同样的业务口径，不同库写法不同。
/// 生成的表达式会写进映射配置，运行期不再判断方言。
/// </summary>
public static class Dialects
{
    /// <summary>两个时间列相差多少分钟。</summary>
    public static string MinutesBetween(string provider, string start, string end) => provider switch
    {
        DbProviders.Oracle => $"ROUND(({end} - {start}) * 24 * 60, 1)",
        DbProviders.SqlServer => $"DATEDIFF(minute, {start}, {end})",
        DbProviders.MySql => $"TIMESTAMPDIFF(MINUTE, {start}, {end})",
        DbProviders.PostgreSql => $"ROUND(EXTRACT(EPOCH FROM ({end} - {start})) / 60.0, 1)",
        _ => $"ROUND((julianday({end}) - julianday({start})) * 1440, 1)"
    };

    /// <summary>时间列截成 YYYY-MM。</summary>
    public static string MonthKey(string provider, string col) => provider switch
    {
        DbProviders.Oracle => $"TO_CHAR({col}, 'YYYY-MM')",
        DbProviders.SqlServer => $"CONVERT(varchar(7), {col}, 120)",
        DbProviders.MySql => $"DATE_FORMAT({col}, '%Y-%m')",
        DbProviders.PostgreSql => $"TO_CHAR({col}, 'YYYY-MM')",
        _ => $"strftime('%Y-%m', {col})"
    };

    /// <summary>时间列截成 YYYY-MM-DD。</summary>
    public static string DayKey(string provider, string col) => provider switch
    {
        DbProviders.Oracle => $"TO_CHAR({col}, 'YYYY-MM-DD')",
        DbProviders.SqlServer => $"CONVERT(varchar(10), {col}, 120)",
        DbProviders.MySql => $"DATE_FORMAT({col}, '%Y-%m-%d')",
        DbProviders.PostgreSql => $"TO_CHAR({col}, 'YYYY-MM-DD')",
        _ => $"date({col})"
    };

    /// <summary>
    /// 把"各库存法不同"的布尔列统一成 0/1。
    /// 值一律用字符串字面量：Oracle 的数字列能隐式转换 '1'，而字符串列绝不会因为 IN (1) 报错。
    /// </summary>
    public static string FlagFrom(string col, string kind)
    {
        var extra = kind == "emergency" ? "'急诊','急'" : "'阳性','POS','pos'";
        return $"CASE WHEN {col} IN ('1','Y','y','YES','yes','T','true','是',{extra}) THEN 1 ELSE 0 END";
    }

    /// <summary>年龄段分段，纯 CASE，跨库通用。</summary>
    public static string AgeGroup(string col) =>
        $"CASE WHEN {col} IS NULL THEN '未知' WHEN {col} < 18 THEN '18岁以下' " +
        $"WHEN {col} < 40 THEN '18-39岁' WHEN {col} < 60 THEN '40-59岁' ELSE '60岁以上' END";
}
