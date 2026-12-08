using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 离线报表包：把"取数 SQL + 版式 + 依赖的表列"打成一个文件，
/// 从能连外网的笔记本带到内网服务器上执行。
///
/// 这样"出 SQL"和"出报表"就可以发生在两台机器上：
///   · 笔记本：问模型、改 SQL、定版式，导出 .rbpack
///   · 内网：导入 .rbpack，校验表在不在，执行、打印
/// </summary>
public class ReportPack
{
    public string Kind { get; set; } = "reportbox.pack";
    public int Version { get; set; } = 1;

    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public string Category { get; set; } = "离线包";

    public string SqlText { get; set; } = "";
    public string LayoutJson { get; set; } = "";
    public string ParamJson { get; set; } = "";

    /// <summary>生成时用的库类型和数据源名，仅供参考，导入端以自己选的库为准。</summary>
    public string Provider { get; set; } = "";
    public string SourceName { get; set; } = "";

    /// <summary>这张报表用到了哪些表、哪些列。导入端拿它跟本地库对照。</summary>
    public List<PackTable> Tables { get; set; } = new();

    public string CreatedAt { get; set; } = "";
    public string Hash { get; set; } = "";
}

public class PackTable
{
    public string Table { get; set; } = "";
    public string Comment { get; set; } = "";
    public List<string> Columns { get; set; } = new();
}

/// <summary>
/// 报表集：一个包里装多张报表，还能带上字段对照（映射）。
/// 上线一个模块常常是十几张报表一起交，不用一个一个导。
/// </summary>
public class ReportBundle
{
    public string Kind { get; set; } = "reportbox.bundle";
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string Hash { get; set; } = "";

    public List<ReportPack> Reports { get; set; } = new();

    /// <summary>字段对照（逻辑字段 → 物理表列）。同厂商的医院可以直接复用，省掉识别。</summary>
    public string ProfileJson { get; set; } = "";
    public string ProfileName { get; set; } = "";

    public int TableCount => Reports.SelectMany(r => r.Tables).Select(t => t.Table)
        .Distinct(StringComparer.OrdinalIgnoreCase).Count();
}

public static class PackService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Regex TableRef = new(
        @"(?<![@\w.])\b(?:FROM|JOIN)\s+([A-Za-z_][\w$#]*(?:\.[A-Za-z_][\w$#]*)?)",
        RegexOptions.IgnoreCase);

    /// <summary>WITH 子句里起的临时名字（v_report 这类），不是真表。</summary>
    private static readonly Regex CteName = new(
        @"(?:WITH|,)\s+([A-Za-z_]\w*)\s+AS\s*\(",
        RegexOptions.IgnoreCase);

    private static readonly Regex LineComment = new(@"--[^\n]*");
    private static readonly Regex BlockComment = new(@"/\*[\s\S]*?\*/");

    /// <summary>从 SQL 里认出真正被查的表：排除注释、CTE 名、子查询和 @from 这类参数。</summary>
    public static List<string> TablesIn(string sql)
    {
        var text = BlockComment.Replace(LineComment.Replace(sql ?? "", ""), "");

        var ctes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in CteName.Matches(text)) ctes.Add(m.Groups[1].Value);

        var list = new List<string>();
        foreach (Match m in TableRef.Matches(text))
        {
            var name = m.Groups[1].Value;
            var bare = name.Contains('.') ? name.Split('.', 2)[1] : name;
            if (ctes.Contains(bare)) continue;
            if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
        }
        return list;
    }

    public static ReportPack Build(string name, string sql, string layoutJson, string paramJson,
        DataSourceDef? src, SchemaReader? reader, string note = "")
    {
        var pack = new ReportPack
        {
            Name = name ?? "",
            Note = note ?? "",
            SqlText = sql ?? "",
            LayoutJson = layoutJson ?? "",
            ParamJson = paramJson ?? "",
            Provider = src?.Provider ?? "",
            SourceName = src?.Name ?? "",
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
        };

        foreach (var table in TablesIn(sql))
        {
            var bare = table.Contains('.') ? table.Split('.', 2)[1] : table;
            var item = new PackTable { Table = bare };

            // 能连库（或手上有字典）就把列名带上，导入端好核对
            if (reader != null && src != null)
            {
                try
                {
                    item.Columns = reader.Columns(src, table);
                }
                catch { item.Columns = new List<string>(); }
            }
            if (reader is DictSchemaReader drr) item.Comment = drr.Find(table)?.Comment ?? "";

            pack.Tables.Add(item);
        }

        pack.Hash = HashOf(pack);
        return pack;
    }

    /// <summary>把内容压成一个短指纹，用来发现包被改过。</summary>
    public static string HashOf(ReportPack p)
    {
        var raw = p.Name + "\n" + p.SqlText + "\n" + p.LayoutJson;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    public static void Save(ReportPack pack, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(pack, Json), new UTF8Encoding(false));

    // ── 报表集 ────────────────────────────────────────────────────────────

    public static ReportBundle BuildBundle(string name, IEnumerable<ReportPack> reports,
        MappingProfile? profile = null, string note = "")
    {
        var bundle = new ReportBundle
        {
            Name = name ?? "",
            Note = note ?? "",
            CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Reports = reports.ToList()
        };

        if (profile != null)
        {
            bundle.ProfileJson = JsonSerializer.Serialize(profile, Json);
            bundle.ProfileName = profile.Name;
        }

        bundle.Hash = HashOf(bundle);
        return bundle;
    }

    public static string HashOf(ReportBundle b)
    {
        var raw = b.Name + "\n" + string.Join("\n", b.Reports.Select(r => r.Hash)) + "\n" + b.ProfileJson;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    public static void SaveBundle(ReportBundle bundle, string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(bundle, Json), new UTF8Encoding(false));

    /// <summary>单张报表包和报表集用同一个入口读：单张会被包成只有一张的集合。</summary>
    public static ReportBundle LoadAny(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);

        try
        {
            using var doc = JsonDocument.Parse(text);
            var kind = doc.RootElement.TryGetProperty("Kind", out var k) ? k.GetString() : null;

            if (kind == "reportbox.pack")
            {
                var one = JsonSerializer.Deserialize<ReportPack>(text)
                          ?? throw new BusinessException("报表包是空的。");
                return new ReportBundle
                {
                    Name = one.Name,
                    Note = one.Note,
                    CreatedAt = one.CreatedAt,
                    Hash = HashOf(new ReportBundle { Name = one.Name, Reports = { one } }),
                    Reports = { one }
                };
            }

            var bundle = JsonSerializer.Deserialize<ReportBundle>(text);
            if (bundle == null || bundle.Kind != "reportbox.bundle")
                throw new BusinessException("这个文件不是 ReportBox 的报表包或报表集。");
            if (bundle.Version > 1)
                throw new BusinessException($"报表集版本 {bundle.Version} 比当前程序新，升级 ReportBox 再导入。");
            return bundle;
        }
        catch (JsonException)
        {
            throw new BusinessException("这个文件读不出 JSON，可能不是报表包。");
        }
    }

    /// <summary>整个报表集一次性核对：所有报表的表列并起来查，重复的只报一次。</summary>
    public static List<string> Verify(ReportBundle bundle, SchemaReader? reader, DataSourceDef? src)
    {
        var merged = new ReportPack
        {
            Name = bundle.Name,
            Tables = bundle.Reports.SelectMany(r => r.Tables)
                .GroupBy(t => t.Table, StringComparer.OrdinalIgnoreCase)
                .Select(g => new PackTable
                {
                    Table = g.Key,
                    Comment = g.First().Comment,
                    Columns = g.SelectMany(x => x.Columns).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                })
                .ToList()
        };
        return Verify(merged, reader, src);
    }

    public static ReportPack Load(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        ReportPack? pack;
        try
        {
            pack = JsonSerializer.Deserialize<ReportPack>(text);
        }
        catch (JsonException)
        {
            throw new BusinessException("这个文件不是报表包（读不出 JSON）。");
        }

        if (pack == null || pack.Kind != "reportbox.pack")
            throw new BusinessException("这个文件不是 ReportBox 报表包。");
        if (pack.Version > 1)
            throw new BusinessException($"报表包版本 {pack.Version} 比当前程序新，升级 ReportBox 再导入。");

        return pack;
    }

    /// <summary>
    /// 导入端自检：包里用到的表、列在本地库里在不在。
    /// 返回问题列表，空表示能直接跑。
    /// </summary>
    public static List<string> Verify(ReportPack pack, SchemaReader? reader, DataSourceDef? src)
    {
        var problems = new List<string>();
        if (reader == null || src == null)
        {
            problems.Add("还没连库，跳过表结构核对。执行前请先确认能连上。");
            return problems;
        }

        List<SchemaReader.TableInfo> tables;
        try
        {
            tables = reader.Tables(src);
        }
        catch (Exception ex)
        {
            problems.Add("读不到本地表结构：" + ex.Message);
            return problems;
        }

        var names = tables.Select(t => t.Name).ToList();

        foreach (var t in pack.Tables)
        {
            var hit = tables.FirstOrDefault(x =>
                string.Equals(x.Name, t.Table, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.Schema + "." + x.Name, t.Table, StringComparison.OrdinalIgnoreCase));

            if (hit == null)
            {
                problems.Add($"缺表 {t.Table}" + (t.Comment.Length > 0 ? $"（{t.Comment}）" : "") + "——本地库里没有这张表");
                continue;
            }

            if (t.Columns.Count == 0) continue;
            try
            {
                var cols = reader.Columns(src, hit.Name);
                var missing = t.Columns
                    .Where(c => !cols.Contains(c, StringComparer.OrdinalIgnoreCase))
                    .ToList();
                if (missing.Count > 0)
                    problems.Add($"表 {hit.Name} 缺列：{string.Join("、", missing.Take(6))}" +
                                 (missing.Count > 6 ? $" 等 {missing.Count} 个" : ""));
            }
            catch { /* 拿不到列就算了，表在就行 */ }
        }

        return problems;
    }
}
