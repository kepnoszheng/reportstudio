using System.Data.Common;
using System.Diagnostics;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 执行报表 SQL。所有查询都是只读语义（配合只读账号），并强制超时与行数上限。
/// </summary>
public class ReportExecutor
{
    public const int MaxRows = 5000;

    /// <summary>执行一条 SQL；params 里的键不带 @。</summary>
    public ReportResult Execute(DataSourceDef src, string sql, IDictionary<string, string?> raw,
        List<ReportParam> defs)
    {
        SqlSafety.Validate(sql);

        var names = SqlSafety.ExtractParams(sql);
        var byName = defs.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var result = new ReportResult { Sql = sql };
        var sw = Stopwatch.StartNew();

        try
        {
            using var conn = DbFactory.Create(src);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = DbFactory.AdaptSql(sql, src.Provider);
            cmd.CommandTimeout = 20;

            foreach (var name in names)
            {
                var v = raw.TryGetValue(name, out var x) ? x : null;
                if (string.IsNullOrWhiteSpace(v))
                    v = SqlSafety.ResolveDefault(byName.GetValueOrDefault(name)?.Default);

                object? val = string.IsNullOrWhiteSpace(v) ? DBNull.Value : v;
                if (byName.TryGetValue(name, out var def) && def.Type == "date"
                    && val is string ds && DateTime.TryParse(ds, out var dt))
                {
                    // 结束日期要包含当天：SQLite 里存的是文本，用 23:59:59 截断；其他库直接绑 DateTime，
                    // 避免 Oracle 把字符串按 NLS_DATE_FORMAT 隐式转换导致"少一天"。
                    var endOfDay = name.StartsWith("to", StringComparison.OrdinalIgnoreCase)
                                   || name.StartsWith("end", StringComparison.OrdinalIgnoreCase)
                                   || name.StartsWith("until", StringComparison.OrdinalIgnoreCase)
                                   || name.EndsWith("_to", StringComparison.OrdinalIgnoreCase)
                                   || name.EndsWith("_end", StringComparison.OrdinalIgnoreCase);
                    if (src.Provider == DbProviders.Sqlite)
                        val = endOfDay ? dt.ToString("yyyy-MM-dd") + " 23:59:59" : dt.ToString("yyyy-MM-dd");
                    else
                        val = endOfDay ? dt.Date.AddDays(1).AddSeconds(-1) : dt.Date;
                }

                DbFactory.CreateParameter(cmd, name, val, src.Provider);
                result.ParamsUsed[name] = string.IsNullOrWhiteSpace(v) ? "NULL" : v!;
            }

            using var reader = cmd.ExecuteReader();
            for (int i = 0; i < reader.FieldCount; i++) result.Columns.Add(reader.GetName(i));

            while (reader.Read())
            {
                if (result.Rows.Count >= MaxRows) { result.Truncated = true; break; }
                var row = new object?[reader.FieldCount];
                for (int i = 0; i < row.Length; i++)
                {
                    if (reader.IsDBNull(i)) { row[i] = null; continue; }
                    var v = reader.GetValue(i);
                    row[i] = v switch
                    {
                        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm"),
                        double d => Math.Round(d, 2),
                        decimal m => Math.Round(m, 2),
                        _ => v
                    };
                }
                result.Rows.Add(row);
            }
        }
        catch (BusinessException) { throw; }
        catch (Exception ex)
        {
            throw new BusinessException("执行失败：" + ex.Message);
        }
        finally
        {
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
        }

        return result;
    }

    public string ToCsv(ReportResult r)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append('\uFEFF');
        sb.AppendLine(string.Join(",", r.Columns.Select(Csv)));
        foreach (var row in r.Rows)
            sb.AppendLine(string.Join(",", row.Select(v => Csv(v?.ToString() ?? ""))));
        return sb.ToString();
    }

    private static string Csv(string s) =>
        s.Contains(',') || s.Contains('"') || s.Contains('\n') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}
