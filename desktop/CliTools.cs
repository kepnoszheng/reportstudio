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
