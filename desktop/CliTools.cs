using System.Text;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 命令行小工具。部署现场常用两个：先测连接串通不通，再把连接预写进配置。
/// 都是"跑完写日志就退出"，不需要界面。
/// </summary>
public static class CliTools
{
    /// <summary>--testconn="Oracle|User Id=..;Password=..;Data Source=host:1521/svc"</summary>
    public static int TestConn(string spec)
    {
        var log = new StringBuilder();
        int code = 0;
        try
        {
            var i = spec.IndexOf('|');
            if (i <= 0) throw new BusinessException("格式应为 --testconn=\"类型|连接串\"");

            var provider = spec[..i].Trim();
            var conn = spec[(i + 1)..].Trim();
            var store = new ReportStore(AppEnv.Config);
            var src = new DataSourceDef { Name = "临时测试", Provider = provider, ConnectionString = conn };

            log.AppendLine($"类型: {DbProviders.Label(provider)}");
            log.AppendLine($"连接: {src.MaskedConnection}");

            var r = store.TestSource(src);
            log.AppendLine((r.Ok ? "结果: 通  " : "结果: 不通  ") + r.Message);
            if (r.Ok)
            {
                var reader = new SchemaReader();
                var tables = reader.Tables(src);
                log.AppendLine($"表数量: {tables.Count}");
                foreach (var t in tables.Take(15))
                {
                    var cols = reader.Columns(src, t.Name);
                    log.AppendLine($"  {t.Name}（{cols.Count} 列：" + string.Join(", ", cols.Take(10)) + "）");
                }
            }
            code = r.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            log.AppendLine("出错: " + ex.Message);
            code = 1;
        }

        try { File.WriteAllText(Path.Combine(AppEnv.DataDir, "testconn.log"), log.ToString()); } catch { }
        return code;
    }

    /// <summary>--mappings：把数据源、映射、字典、报表各是什么抄一份日志，排"用错表"这类问题最快。</summary>
    public static int DumpMappings()
    {
        var log = new StringBuilder();
        try
        {
            var store = new ReportStore(AppEnv.Config);
            store.Init();

            log.AppendLine("=== 数据源 ===");
            foreach (var s in store.Sources())
                log.AppendLine($"#{s.Id} {s.Name}  类型={DbProviders.Label(s.Provider)}  连接={s.MaskedConnection}");

            log.AppendLine();
            log.AppendLine("=== 映射 ===");
            var maps = new MappingStore(AppEnv.Config);
            foreach (var p in maps.All())
            {
                log.AppendLine($"#{p.Id} {p.Name}  SourceId={p.SourceId}  Provider={p.Provider}  更新={p.UpdatedAt:yyyy-MM-dd HH:mm}");
                foreach (var e in p.Entities)
                {
                    var filled = e.Fields.Count(kv => !string.IsNullOrWhiteSpace(kv.Value));
                    log.AppendLine($"    {e.Entity,-8} → {e.QualifiedTable,-40} 字段 {filled}/{e.Fields.Count}");
                }
            }

            log.AppendLine();
            log.AppendLine("=== 字典 ===");
            foreach (var d in store.Dicts())
                log.AppendLine($"#{d.Id} {d.Name}  {d.Tables.Count} 表 / {d.Tables.Sum(t => t.Columns.Count)} 字段");

            log.AppendLine();
            log.AppendLine("=== 报表 ===");
            foreach (var r in store.Reports())
            {
                var first = (r.SqlText ?? "").Split('\n').FirstOrDefault(l => l.Contains("FROM", StringComparison.OrdinalIgnoreCase))?.Trim();
                log.AppendLine($"#{r.Id} {r.Name} [{r.Category}] 源={r.SourceId}  {first}");
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("出错: " + ex.Message + "\n" + ex);
        }

        try { File.WriteAllText(Path.Combine(AppEnv.DataDir, "mappings.log"), log.ToString()); } catch { }
        return 0;
    }

    /// <summary>--repair：拿字典把所有映射的缺字段补一遍（只补缺的，不覆盖手调过的），并存盘。</summary>
    public static int Repair()
    {
        var log = new StringBuilder();
        try
        {
            var store = new ReportStore(AppEnv.Config);
            store.Init();
            var maps = new MappingStore(AppEnv.Config);
            var dict = store.Dicts().FirstOrDefault(d => d.Tables.Count > 20);   // 大字典才算真字典

            if (dict == null)
            {
                log.AppendLine("没有可用的大字典（超过 20 张表），先导入字典。");
                File.WriteAllText(Path.Combine(AppEnv.DataDir, "repair.log"), log.ToString());
                return 1;
            }

            var sources = store.Sources();
            foreach (var p in maps.All())
            {
                var src = sources.FirstOrDefault(s => s.Id == p.SourceId)
                          ?? new DataSourceDef { Id = p.SourceId, Name = p.Name, Provider = p.Provider };
                var before = p.Entities.Sum(e => e.Fields.Count(kv => !string.IsNullOrWhiteSpace(kv.Value)));

                var changed = ProfileRepair.TopUp(p, dict, src);
                if (changed) maps.Save(p);

                var after = p.Entities.Sum(e => e.Fields.Count(kv => !string.IsNullOrWhiteSpace(kv.Value)));
                log.AppendLine($"#{p.Id} {p.Name}：{before} → {after} 个字段" + (changed ? "（已补，已存盘）" : "（没缺的）"));
                foreach (var e in p.Entities)
                {
                    var missing = LogicalModel.Get(e.Entity)?.Fields
                        .Where(f => string.IsNullOrWhiteSpace(e.Fields.GetValueOrDefault(f.Key)))
                        .Select(f => f.Label).ToList() ?? new List<string>();
                    if (missing.Count > 0)
                        log.AppendLine($"     {e.Entity} 仍缺：" + string.Join("、", missing));
                }
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("出错: " + ex.Message);
        }

        try { File.WriteAllText(Path.Combine(AppEnv.DataDir, "repair.log"), log.ToString()); } catch { }
        return 0;
    }

    /// <summary>--metricsql：每份映射各生成一次指标 SQL，验证"落到哪张表"。</summary>
    public static int MetricSql()
    {
        var log = new StringBuilder();
        try
        {
            var maps = new MappingStore(AppEnv.Config).All();

            var dim = MetricLibrary.Dims("report").FirstOrDefault(d => d.Key == "author");
            var mets = MetricLibrary.Metrics("report")
                .Where(m => m.Key is "vol" or "posrate" or "tat").ToList();

            foreach (var p in maps)
            {
                log.AppendLine($"=== #{p.Id} {p.Name}（SourceId={p.SourceId}，{p.Provider}）===");
                var raw = MetricLibrary.Build("report", dim, mets, "report_time");
                var miss = new List<string>();
                var sql = SemanticCompiler.Compile(raw, p, miss);
                sql = SqlPortable.ToBindStyle(sql, p.Provider);

                foreach (var line in sql.Split('\n'))
                {
                    var t = line.Trim();
                    if (t.StartsWith("FROM ", StringComparison.OrdinalIgnoreCase)
                        || t.Contains(" AS (", StringComparison.OrdinalIgnoreCase)
                        || t.StartsWith("WHERE", StringComparison.OrdinalIgnoreCase)
                        || t.Contains("f_positive_flag", StringComparison.OrdinalIgnoreCase))
                        log.AppendLine("   " + t);
                }
                log.AppendLine("   缺字段：" + (miss.Count > 0 ? string.Join("、", miss) : "无"));
                log.AppendLine();
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("出错: " + ex.Message);
        }

        try { File.WriteAllText(Path.Combine(AppEnv.DataDir, "metricsql.log"), log.ToString()); } catch { }
        return 0;
    }

    /// <summary>--addsource="名称|类型|连接串"，部署时先把连接写进去，打开就能用。</summary>
    public static int AddSource(string spec)
    {
        var log = new StringBuilder();
        int code = 0;
        try
        {
            var seg = spec.Split('|');
            if (seg.Length < 3) throw new BusinessException("格式应为 --addsource=\"名称|类型|连接串\"");
            var name = seg[0].Trim();
            var provider = seg[1].Trim();
            var conn = seg[2].Trim();

            var store = new ReportStore(AppEnv.Config);
            store.Init();

            var old = store.Sources().FirstOrDefault(s => s.Name == name);
            if (old != null)
            {
                log.AppendLine($"已有同名数据源 #{old.Id}，跳过（想改请用界面）");
            }
            else
            {
                var id = store.AddSource(new DataSourceDef
                {
                    Name = name,
                    Provider = provider,
                    ConnectionString = conn
                });
                log.AppendLine($"已添加数据源 #{id}：{name}（{DbProviders.Label(provider)}）");

                var src = store.GetSource(id)!;
                var t = store.TestSource(src);
                log.AppendLine((t.Ok ? "连接: 通  " : "连接: 不通  ") + t.Message);
                if (!t.Ok) code = 1;
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("出错: " + ex.Message);
            code = 1;
        }

        try { File.WriteAllText(Path.Combine(AppEnv.DataDir, "addsource.log"), log.ToString()); } catch { }
        return code;
    }
}
