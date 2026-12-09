using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 内置的本地网页服务：exe 自带的，不用另装 IIS，也不占固定端口。
/// 医生要看报表时点一下"在浏览器打开"，就到这里渲染成网页。
/// 版式设计器也挂在这个服务上 —— 改样式时右边实时出成品样子。
/// </summary>
public class ReportWebHost
{
    private WebApplication? _app;
    private readonly ReportStore _store;
    private readonly ReportExecutor _exec;
    private readonly ConcurrentDictionary<string, Published> _published = new();

    /// <summary>预览用的结果缓存，避免每改一个字就查一次库。</summary>
    private readonly ConcurrentDictionary<string, (ReportResult R, DateTime At)> _cache = new();

    public int Port { get; private set; }

    private class Published
    {
        public string Id = "";
        public string Name = "";
        public string Sql = "";
        public int SourceId;
        public List<ReportParam> Params = new();
        public string LayoutJson = "";
    }

    private record Hit(string Sql, int SourceId, string Name, List<ReportParam> Params, string LayoutJson);

    public ReportWebHost(ReportStore store, ReportExecutor exec)
    {
        _store = store;
        _exec = exec;
    }

    public bool Running => _app != null;

    public void EnsureStarted()
    {
        if (_app != null) return;

        for (int attempt = 0; attempt < 3 && _app == null; attempt++)
        {
            var port = FreePort();
            try
            {
                var builder = WebApplication.CreateSlimBuilder();
                // 绑 0.0.0.0 而不是 127.0.0.1：只有绑回环地址时，同一局域网里的
                // 护士站、主任电脑都连不上，链接发给别人一律打不开。
                builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
                builder.Logging.ClearProviders();

                var app = builder.Build();
                app.MapGet("/", () => Results.Content(IndexHtml(), "text/html; charset=utf-8"));
                app.MapGet("/r/{id}", (string id, HttpRequest req) => Results.Content(ReportHtml(id, req), "text/html; charset=utf-8"));
                app.MapGet("/r/{id}/print", (string id, HttpRequest req) => Results.Content(PrintHtml(id, req), "text/html; charset=utf-8"));
                app.MapGet("/r/{id}/csv", (string id, HttpRequest req) => CsvResult(id, req));

                // 版式设计器
                app.MapGet("/designs", () => Results.Content(DesignListHtml(), "text/html; charset=utf-8"));
                // 版式设计器用了新浏览器才有的能力，IE 里直接白屏；给它一句人话，别让人对着白屏猜
                app.MapGet("/design/{id}", (string id, HttpRequest req) =>
                    IsIe(req)
                        ? Results.Content(Shell("版式设计要换浏览器打开",
                            "<p class='muted'>改标题、列宽、合计这些用的是新版浏览器的能力，IE 打不开这一页。"
                            + "看报表、改日期查询、导出 Excel、打印出 PDF 在 IE 里都能正常用；"
                            + "要改版式，请用 Chrome 或 Edge 打开同一个链接。</p>"),
                            "text/html; charset=utf-8")
                        : Results.Content(DesignPageHtml(id), "text/html; charset=utf-8"));
                app.MapPost("/design/{id}/preview", async (string id, HttpRequest req) =>
                {
                    using var reader = new StreamReader(req.Body, Encoding.UTF8);
                    var json = await reader.ReadToEndAsync();
                    return Results.Content(PreviewHtml(id, json), "text/html; charset=utf-8");
                });
                app.MapPost("/design/{id}/save", async (string id, HttpRequest req) =>
                {
                    using var reader = new StreamReader(req.Body, Encoding.UTF8);
                    var json = await reader.ReadToEndAsync();
                    var (ok, msg) = SaveLayout(id, json);
                    return Results.Json(new { ok, msg });
                });
                app.Start();

                Port = port;
                _app = app;
            }
            catch
            {
                try { _app?.StopAsync().Wait(1000); } catch { }
                _app = null;
            }
        }

        if (_app == null) throw new BusinessException("本地网页服务启动失败，可能被安全软件拦了。");
    }

    /// <summary>这台机器上是不是 IE（含 IE 内核的壳浏览器）。</summary>
    private static bool IsIe(HttpRequest req)
    {
        var ua = req.Headers.UserAgent.ToString().ToLowerInvariant();
        return ua.Contains("msie") || ua.Contains("trident");
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>
    /// 本机的局域网地址。链接里用它拼，别用 127.0.0.1——那个地址出了这台机器就不通。
    /// 优先挑有默认网关的那张网卡（有线上网/无线都算），拿不到再退回回环地址。
    /// </summary>
    public static string LanIp()
    {
        try
        {
            var fallback = "";
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var props = ni.GetIPProperties();
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("127.") || ip.StartsWith("169.254.")) continue;
                    if (props.GatewayAddresses.Count > 0) return ip;
                    if (fallback.Length == 0) fallback = ip;
                }
            }
            return fallback.Length > 0 ? fallback : "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }

    /// <summary>这台机器的服务根地址，局域网内可用。</summary>
    private string Base => $"http://{LanIp()}:{Port}";

    /// <summary>
    /// 把当前 SQL 发布成一个网页，返回可直接打开的地址。
    /// values 是程序里此刻填好的参数（日期区间等）——必须带上，
    /// 否则网页会退回参数默认值（比如"最近 30 天"），
    /// 人明明在程序里看到 10 行、一进浏览器变成 0 行，还以为网页坏了。
    /// </summary>
    public string Publish(string name, string sql, int sourceId, List<ReportParam> ps,
                          string layoutJson = "", IDictionary<string, string?>? values = null)
    {
        EnsureStarted();
        var id = Guid.NewGuid().ToString("N")[..10];
        _published[id] = new Published
        {
            Id = id, Name = name, Sql = sql, SourceId = sourceId, Params = ps, LayoutJson = layoutJson
        };

        var q = values == null
            ? ""
            : string.Join("&", values
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                .Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value!)));

        return $"{Base}/r/{id}" + (q.Length > 0 ? "?" + q : "");
    }

    /// <summary>版式设计入口（列出已保存报表）。</summary>
    public string DesignIndexUrl()
    {
        EnsureStarted();
        return $"{Base}/designs";
    }

    /// <summary>直接打开某张报表的版式设计页。</summary>
    public string DesignUrl(int reportId)
    {
        EnsureStarted();
        return $"{Base}/design/{reportId}";
    }

    public string Url => Base;

    // ---------------- 渲染 ----------------

    private Hit? Find(string id)
    {
        if (_published.TryGetValue(id, out var p))
            return new Hit(p.Sql, p.SourceId, p.Name, p.Params, p.LayoutJson);

        // 也可能是已保存的报表，用 code 或 id 访问
        var def = _store.Get(id) ?? _store.Reports().FirstOrDefault(r => r.Id.ToString() == id);
        if (def == null) return null;
        return new Hit(def.SqlText, def.SourceId, def.Name, _store.Params(def), def.LayoutJson);
    }

    private ReportResult ExecuteFor(Hit hit, Dictionary<string, string?>? ps = null)
    {
        var src = _store.GetSource(hit.SourceId) ?? _store.DefaultSource();
        return _exec.Execute(src, hit.Sql, ps ?? new Dictionary<string, string?>(), hit.Params);
    }

    private object CsvResult(string id, HttpRequest req)
    {
        var hit = Find(id);
        if (hit == null) return Results.NotFound();

        try
        {
            var r = ExecuteFor(hit, Query(req));
            var bytes = Encoding.UTF8.GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(_exec.ToCsv(r))).ToArray();
            return Results.File(bytes, "text/csv", $"{hit.Name}_{DateTime.Now:yyyyMMddHHmm}.csv");
        }
        catch (Exception ex)
        {
            return Results.Content("<pre>导出失败：" + WebUtility.HtmlEncode(ex.Message) + "</pre>", "text/html; charset=utf-8");
        }
    }

    private static Dictionary<string, string?> Query(HttpRequest req)
    {
        var d = new Dictionary<string, string?>();
        foreach (var kv in req.Query)
            if (!kv.Key.StartsWith("__")) d[kv.Key] = kv.Value.ToString();
        return d;
    }

    /// <summary>把查询串里的参数摘出来（只保留报表声明的那些），给副标题 {{from}} 用。</summary>
    private static Dictionary<string, string?> ParamsUsed(HttpRequest req, List<ReportParam> ps)
    {
        var d = new Dictionary<string, string?>();
        foreach (var p in ps)
            d[p.Name] = req.Query.ContainsKey(p.Name)
                ? req.Query[p.Name].ToString()
                : SqlSafety.ResolveDefault(p.Default);
        return d;
    }

    private string ReportHtml(string id, HttpRequest req)
    {
        var hit = Find(id);
        if (hit == null) return Shell("报表不存在", "<p class='muted'>这个链接已失效，回程序里重新点一次「在浏览器打开」。</p>");

        var sb = new StringBuilder();
        sb.Append("<div class='bar'><form method='get'>");
        foreach (var p in hit.Params)
        {
            var cur = req.Query.ContainsKey(p.Name) ? req.Query[p.Name].ToString() : (SqlSafety.ResolveDefault(p.Default) ?? "");
            sb.Append("<label>").Append(WebUtility.HtmlEncode(p.Label.Length > 0 ? p.Label : p.Name)).Append("</label>");
            sb.Append("<input type='").Append(p.Type == "date" ? "date" : "text")
              .Append("' name='").Append(WebUtility.HtmlEncode(p.Name))
              .Append("' value='").Append(WebUtility.HtmlEncode(cur))
              // IE 不弹日历，把格式写在 placeholder 上，手输 2026-11-08 就行
              .Append(p.Type == "date" ? "' placeholder='2026-11-08'" : "'")
              .Append(" />");
        }
        sb.Append("<button type='submit' class='btn'>查询</button>");
        sb.Append("<a class='btn ghost' href='/r/").Append(id).Append("/csv?").Append(req.QueryString.Value?.TrimStart('?')).Append("'>导出 Excel(CSV)</a>");
        sb.Append("<a class='btn ghost' target='_blank' href='/r/").Append(id).Append("/print?auto=1&")
          .Append(req.QueryString.Value?.TrimStart('?')).Append("'>打印 / 出 PDF</a>");
        if (int.TryParse(id, out var rid) && _store.GetById(rid) != null)
            sb.Append("<a class='btn ghost' target='_blank' href='/design/").Append(rid).Append("'>版式设计</a>");
        sb.Append("</form></div>");

        try
        {
            var r = ExecuteFor(hit, Query(req));
            var used = ParamsUsed(req, hit.Params);
            var layout = ReportLayout.Parse(hit.LayoutJson);

            sb.Append("<div class='meta'>共 ").Append(r.Rows.Count).Append(" 行 · ")
              .Append(r.ElapsedMs).Append(" ms")
              .Append(r.Truncated ? "（已截断至 5000 行）" : "").Append("</div>");

            // 报表块是 inline-block，要靠外层 text-align:center 才居中（IE 不认 fit-content / margin:auto 那套）
            sb.Append("<div class='paperwrap'><div class='paper rb-sheet flat'>")
              .Append(LayoutRenderer.Fragment(r, layout, hit.Name, used))
              .Append("</div></div>");
        }
        catch (Exception ex)
        {
            sb.Append("<div class='err'>查询失败：").Append(WebUtility.HtmlEncode(ex.Message)).Append("</div>");
        }

        sb.Append("<div class='sql'><a href='javascript:void(0)' onclick='rbToggleSql(this)'>看这条报表的 SQL</a><pre>")
          .Append(WebUtility.HtmlEncode(hit.Sql)).Append("</pre></div>");

        return Shell(hit.Name, sb.ToString());
    }

    private string PrintHtml(string id, HttpRequest req)
    {
        var hit = Find(id);
        if (hit == null) return Shell("报表不存在", "<p class='muted'>链接已失效。</p>");

        try
        {
            var r = ExecuteFor(hit, Query(req));
            var layout = ReportLayout.Parse(hit.LayoutJson);
            var auto = req.Query.ContainsKey("auto");
            return LayoutRenderer.Sheet(r, layout, hit.Name, ParamsUsed(req, hit.Params), auto);
        }
        catch (Exception ex)
        {
            return Shell("查询失败", "<div class='err'>" + WebUtility.HtmlEncode(ex.Message) + "</div>");
        }
    }

    // ---------------- 版式设计器 ----------------

    private string DesignListHtml()
    {
        var sb = new StringBuilder("<h2>选择要设计版式的报表</h2><div class='list'>");
        var list = _store.Reports();
        if (list.Count == 0)
            sb.Append("<p class='muted'>还没有保存过报表。回程序里先「保存为报表」，再来设计版式。</p>");
        foreach (var r in list)
        {
            var hasLayout = string.IsNullOrWhiteSpace(r.LayoutJson) ? "默认版式" : "已自定义";
            sb.Append("<a class='item' href='/design/").Append(r.Id).Append("'><b>")
              .Append(WebUtility.HtmlEncode(r.Name)).Append("</b><span>")
              .Append(WebUtility.HtmlEncode(r.Category)).Append(" · ").Append(hasLayout).Append("</span></a>");
        }
        sb.Append("</div>");
        return Shell("版式设计", sb.ToString());
    }

    private string DesignPageHtml(string id)
    {
        var hit = Find(id);
        if (hit == null) return Shell("报表不存在", "<p class='muted'>这张报表找不到了。</p>");

        ReportResult r;
        try
        {
            r = ExecuteFor(hit);
        }
        catch (Exception ex)
        {
            return Shell("查询失败", "<div class='err'>先让 SQL 能跑通再设计版式："
                + WebUtility.HtmlEncode(ex.Message) + "</div>");
        }

        _cache[id] = (r, DateTime.Now);

        var layout = ReportLayout.Parse(hit.LayoutJson) ?? ReportLayout.FromResult(r, hit.Name);
        if (string.IsNullOrWhiteSpace(layout.Title)) layout.Title = hit.Name;

        var boot = JsonSerializer.Serialize(new
        {
            id,
            name = hit.Name,
            columns = r.Columns,
            layout
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        return DesignShell(WebUtility.HtmlEncode(hit.Name), boot);
    }

    /// <summary>预览：不重新查库（走缓存），只换版式。</summary>
    private string PreviewHtml(string id, string layoutJson)
    {
        var hit = Find(id);
        if (hit == null) return "<p>报表不存在</p>";

        var layout = ReportLayout.Parse(layoutJson);
        if (!_cache.TryGetValue(id, out var cached) || (DateTime.Now - cached.At).TotalMinutes > 10)
        {
            try
            {
                var r = ExecuteFor(hit);
                _cache[id] = (r, DateTime.Now);
                cached = (r, DateTime.Now);
            }
            catch (Exception ex)
            {
                return "<p style='font-family:sans-serif;color:#B91C1C'>查询失败：" + WebUtility.HtmlEncode(ex.Message) + "</p>";
            }
        }

        var used = new Dictionary<string, string?>();
        foreach (var p in hit.Params) used[p.Name] = SqlSafety.ResolveDefault(p.Default);

        return LayoutRenderer.Sheet(cached.R, layout, hit.Name, used);
    }

    private (bool Ok, string Msg) SaveLayout(string id, string json)
    {
        if (ReportLayout.Parse(json) == null) return (false, "版式数据格式不对");

        if (_published.TryGetValue(id, out var p))
        {
            p.LayoutJson = json;
            return (true, "已保存（本页临时报表，关掉程序会丢，建议先「保存为报表」）");
        }

        var def = int.TryParse(id, out var rid) ? _store.GetById(rid) : _store.Get(id);
        if (def == null) return (false, "报表不存在");

        _store.SaveLayout(def.Id, json);
        return (true, "版式已保存，下次打开就是新样式");
    }

    // ---------------- 页面骨架 ----------------

    private string IndexHtml()
    {
        var sb = new StringBuilder("<h2>报表</h2><div class='list'>");
        foreach (var r in _store.Reports())
            sb.Append("<a class='item' href='/r/").Append(r.Id).Append("'><b>")
              .Append(WebUtility.HtmlEncode(r.Name)).Append("</b><span>")
              .Append(WebUtility.HtmlEncode(r.Category)).Append("</span></a>");
        sb.Append("</div>");
        sb.Append("<p style='margin-top:18px'><a class='btn ghost' href='/designs'>版式设计</a></p>");
        return Shell("报表目录", sb.ToString());
    }

    /// <summary>
    /// 网页外壳。样式刻意用老写法（inline-block、margin 代替 flex/gap、不用 grid），
    /// 院里还有只能开 IE11 的机器，flex 和 grid 在那边是散的，所以从一开始就不依赖它们。
    /// </summary>
    private static readonly string ShellTemplate = """
        <!DOCTYPE html>
        <html lang="zh-CN"><head><meta charset="utf-8" />
        <meta http-equiv="X-UA-Compatible" content="IE=edge" />
        <meta name="viewport" content="width=device-width,initial-scale=1" />
        <title>__TITLE__ · ReportBox</title>
        <style>
          * { box-sizing: border-box; }
          body { margin:0; font-family:"Microsoft YaHei","Segoe UI",sans-serif;
                 background:#F6F8FB; color:#1E293B; font-size:13.5px; }
          header { background:#0F172A; color:#fff; padding:14px 22px; }
          header b { font-size:15px; }
          header span { color:#94A3B8; font-size:11.5px; margin-left:8px; }
          /* 外层居中，只为了让报表块（inline-block）居中；里面文字再各自左对齐 */
          main { padding:18px 22px 40px; text-align:center; }
          h1 { font-size:17px; margin:0 0 14px; text-align:left; }
          h2 { font-size:16px; margin:0 0 14px; text-align:left; }
          .bar { background:#fff; border:1px solid #E5E9F0; border-radius:10px; padding:12px 14px;
                 margin-bottom:12px; text-align:left; }
          .bar label { font-size:12px; color:#64748B; margin-right:6px; }
          .bar input { padding:6px 9px; border:1px solid #E5E9F0; border-radius:6px; font-size:13px;
                       margin-right:10px; vertical-align:middle; }
          .btn { background:#2563EB; color:#fff; border:none; border-radius:6px; padding:7px 14px;
                 font-size:13px; cursor:pointer; text-decoration:none; display:inline-block; vertical-align:middle; }
          .btn.ghost { background:#fff; color:#475569; border:1px solid #E5E9F0; }
          .bar .btn { margin-right:6px; }
          .meta { color:#64748B; font-size:12px; margin-bottom:8px; text-align:left; }
          .block { text-align:left; }
          .paperwrap { text-align:center; }
          .paper { background:#fff; border:1px solid #E5E9F0; border-radius:10px; padding:26px 30px;
                   overflow:auto; text-align:center; }
          .err { background:#FEF2F2; border:1px solid #FECACA; color:#B91C1C;
                 padding:10px 14px; border-radius:8px; margin-bottom:12px; text-align:left; }
          .muted { color:#64748B; text-align:left; }
          .sql { margin-top:14px; text-align:left; }
          .sql a { color:#64748B; font-size:12px; text-decoration:none; display:inline-block; padding:4px 0; }
          .sql a:hover { color:#2563EB; }
          .sql pre { background:#0F172A; color:#E2E8F0; padding:14px; border-radius:8px;
                     font-size:12px; overflow:auto; white-space:pre-wrap; display:none; }
          /* 卡片列表：IE 没有 grid，用 inline-block 排 */
          .list { text-align:left; }
          .item { background:#fff; border:1px solid #E5E9F0; border-radius:10px; padding:14px;
                  text-decoration:none; color:inherit; display:inline-block; width:260px;
                  vertical-align:top; margin:0 10px 10px 0; }
          .item:hover { border-color:#2563EB; }
          .item b { display:block; font-size:13.5px; margin-bottom:6px; }
          .item span { color:#94A3B8; font-size:11.5px; display:block; }
          __RB_CSS__
        </style></head>
        <body>
        <header><b>ReportBox</b><span>本地报表查看</span></header>
        <main><h1>__TITLE__</h1><div class="block">__BODY__</div></main>
        <script>
          /* 老写法：不用 details 折叠标签（IE 不认会一直摊开），也不用箭头函数 */
          function rbToggleSql(a) {
            var pre = a.parentNode.getElementsByTagName('pre')[0];
            if (!pre) return;
            pre.style.display = (pre.style.display == 'block') ? 'none' : 'block';
          }
        </script>
        </body></html>
        """;

    private static string Shell(string title, string body) => ShellTemplate
        .Replace("__RB_CSS__", LayoutRenderer.Css)
        .Replace("__TITLE__", WebUtility.HtmlEncode(title))
        .Replace("__BODY__", body);

    // ---------------- 设计器页面 ----------------

    private static string DesignShell(string title, string bootJson) => """
        <!DOCTYPE html>
        <html lang="zh-CN"><head><meta charset="utf-8" />
        <title>版式设计 · ReportBox</title>
        <style>
          * { box-sizing:border-box; }
          html,body { height:100%; margin:0; }
          body { font-family:-apple-system,"Segoe UI","Microsoft YaHei",sans-serif; font-size:13px;
                 color:#1E293B; background:#F6F8FB; display:flex; }
          aside { width:392px; flex:0 0 392px; background:#fff; border-right:1px solid #E5E9F0;
                  overflow:auto; padding:14px 14px 40px; }
          main { flex:1; display:flex; flex-direction:column; min-width:0; }
          .topbar { padding:10px 16px; background:#0F172A; color:#fff; display:flex; align-items:center; gap:10px; }
          .topbar b { font-size:14px; }
          .topbar small { color:#94A3B8; }
          .topbar .sp { flex:1; }
          .btn { border:none; border-radius:6px; padding:7px 13px; font-size:13px; cursor:pointer;
                 background:#2563EB; color:#fff; text-decoration:none; display:inline-block; }
          .btn.ghost { background:transparent; color:#CBD5E1; border:1px solid #334155; }
          .btn.dark { background:#1E293B; color:#E2E8F0; border:1px solid #334155; }
          .sec { border:1px solid #E5E9F0; border-radius:9px; padding:11px 12px; margin-bottom:10px; }
          .sec h3 { margin:0 0 9px; font-size:12.5px; color:#334155; font-weight:600; }
          .row { display:flex; gap:8px; align-items:center; margin-bottom:8px; }
          .row:last-child { margin-bottom:0; }
          .row label { font-size:12px; color:#64748B; flex:0 0 62px; }
          input[type=text], select, input[type=number] {
            width:100%; padding:5px 7px; border:1px solid #E5E9F0; border-radius:5px; font-size:12.5px;
            font-family:inherit; color:#1E293B; background:#fff; }
          input[type=checkbox] { width:14px; height:14px; }
          .hint { color:#94A3B8; font-size:11px; margin-top:6px; line-height:1.5; }
          .cols { border:1px solid #E5E9F0; border-radius:7px; overflow:hidden; }
          .colrow { padding:6px 7px; border-bottom:1px solid #F1F5F9; }
          .colrow:last-child { border-bottom:none; }
          .colrow .l1 { display:flex; gap:5px; align-items:center; }
          .colrow .l1 .txt { flex:1; min-width:0; }
          .colrow .l2 { display:flex; gap:5px; align-items:center; margin-top:4px; }
          .colrow .l2 .fld { flex:1; min-width:0; font-size:10.5px; color:#94A3B8;
                             overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
          .colrow .l2 select { width:54px; padding:2px 3px; font-size:11px; }
          .colrow .l2 input { width:48px; padding:2px 4px; font-size:11px; }
          .colrow .act { display:flex; gap:3px; }
          .colrow .act button { border:1px solid #E5E9F0; background:#fff; border-radius:4px;
                                padding:3px 5px; font-size:11px; cursor:pointer; color:#475569; }
          .colrow .act button:hover { border-color:#2563EB; color:#2563EB; }
          iframe { flex:1; border:none; background:#E9EDF3; width:100%; }
          .toast { position:fixed; left:50%; bottom:22px; transform:translateX(-50%);
                   background:#0F172A; color:#fff; padding:9px 18px; border-radius:8px; font-size:12.5px;
                   opacity:0; transition:opacity .2s; pointer-events:none; z-index:9; }
          .toast.show { opacity:1; }
          .warn { background:#FFFBEB; border:1px solid #FDE68A; color:#92400E; border-radius:6px;
                  padding:7px 9px; font-size:11.5px; margin-bottom:9px; line-height:1.5; }
        </style></head>
        <body>
        <aside>
          <div class="sec">
            <h3>标题区</h3>
            <div class="row"><label>标题</label><input type="text" id="t-title" /></div>
            <div class="row"><label>副标题</label><input type="text" id="t-sub" placeholder="统计区间：{{from}} ~ {{to}}" /></div>
            <div class="row"><label>右上角</label><input type="text" id="t-right" placeholder="制表时间：{{now}}" /></div>
            <div class="row"><label>对齐</label>
              <select id="t-align">
                <option value="center">居中</option><option value="left">左对齐</option><option value="right">右对齐</option>
              </select>
            </div>
            <div class="hint">可用占位符：{{from}} {{to}} {{now}} {{rows}}</div>
          </div>

          <div class="sec">
            <h3>纸张与表格</h3>
            <div class="row"><label>纸张</label>
              <select id="p-paper">
                <option value="A4">A4</option><option value="A5">A5</option>
                <option value="B5">B5</option><option value="Letter">Letter</option>
              </select>
            </div>
            <div class="row"><label>横向</label><input type="checkbox" id="p-landscape" /></div>
            <div class="hint">纸张和横向只对打印 / 出 PDF 起作用，网页和预览里看不出变化。</div>
            <div class="row"><label>序号列</label><input type="checkbox" id="p-index" /></div>
            <div class="row"><label>边框</label><input type="checkbox" id="p-border" /></div>
            <div class="row"><label>隔行色</label><input type="checkbox" id="p-zebra" /></div>
          </div>

          <div class="sec">
            <h3>列（勾选显示，改表头不影响 SQL）</h3>
            <div class="cols">
              <div id="col-list"></div>
            </div>
            <div class="hint">宽度填 0 表示按内容自适应；填了宽度只影响打印 / 出 PDF，网页里按内容排。单元格一律居中。合计只对数字列生效，比率类不参与。</div>
          </div>

          <div class="sec">
            <h3>分组小计</h3>
            <div class="row"><label>分组列</label><select id="g-field"><option value="">不分组</option></select></div>
            <div class="row"><label>显示小计</label><input type="checkbox" id="g-subtotal" /></div>
          </div>

          <div class="sec">
            <h3>合计行</h3>
            <div class="row"><label>显示</label><input type="checkbox" id="s-show" /></div>
            <div class="row"><label>文字</label><input type="text" id="s-label" /></div>
            <div class="hint">哪几列参与合计由数据本身定：数字列自动加，比率列不加。</div>
          </div>

          <div class="sec">
            <h3>页脚</h3>
            <div class="row"><label>签字栏</label><input type="text" id="f-sign" placeholder="制表人：______ 审核人：______" /></div>
            <div class="row"><label>右下</label><input type="text" id="f-note" placeholder="放射科" /></div>
          </div>

          <div class="hint" style="padding:0 2px">改完点右上「保存版式」。报表数据和 SQL 都不动，只改样子。</div>
        </aside>

        <main>
          <div class="topbar">
            <b>版式设计</b><small>__TITLE__</small>
            <span class="sp"></span>
            <button class="btn ghost" id="btn-reload">重载</button>
            <a class="btn dark" id="btn-print" target="_blank">打印预览</a>
            <button class="btn" id="btn-save">保存版式</button>
          </div>
          <iframe id="pv"></iframe>
        </main>
        <div class="toast" id="toast"></div>

        <script>
        var BOOT = __BOOT__;
        var L = BOOT.layout;
        var COLUMNS = BOOT.columns || [];
        var id = BOOT.id;

        function $(s){ return document.getElementById(s); }
        function esc(s){ return String(s==null?"":s).replace(/[&<>"']/g, function(c){
          return ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'})[c]; }); }

        function toast(msg){
          var t = $('toast'); t.textContent = msg; t.className = 'toast show';
          clearTimeout(window.__tt); window.__tt = setTimeout(function(){ t.className='toast'; }, 2200);
        }

        // ---- 列配置 ----
        function renderCols(){
          var wrap = $('col-list');
          var html = '';
          L.columns.forEach(function(c, i){
            html += '<div class="colrow" data-i="'+i+'">' +
              '<div class="l1">' +
                '<input type="checkbox" data-k="visible" '+(c.visible?'checked':'')+' />' +
                '<input class="txt" type="text" data-k="title" value="'+esc(c.title||'')+'" placeholder="表头文字" />' +
                '<span class="act"><button data-act="up">↑</button><button data-act="down">↓</button></span>' +
              '</div>' +
              '<div class="l2">' +
                '<span class="fld">'+(esc(c.field)||'（空列）')+'</span>' +
                '<select data-k="format">' +
                  [['','自动'],['n0','整数'],['n1','1位'],['n2','2位'],['n3','3位'],['date','日期']]
                    .map(function(o){ return '<option value="'+o[0]+'" '+(c.format===o[0]?'selected':'')+'>'+o[1]+'</option>'; }).join('') +
                '</select>' +
                '<input type="number" min="0" data-k="width" value="'+(c.width||0)+'" title="列宽，0=自适应" />' +
                '<input type="text" data-k="suffix" value="'+esc(c.suffix||'')+'" placeholder="后缀" />' +
              '</div>' +
            '</div>';
          });
          wrap.innerHTML = html;
        }

        function bindCols(){
          $('col-list').addEventListener('input', function(e){
            var el = e.target; var row = el.closest('.colrow'); if(!row) return;
            var i = +row.dataset.i; var k = el.dataset.k; if(!k) return;
            if (k === 'visible') L.columns[i].visible = el.checked;
            else if (k === 'width') L.columns[i].width = parseInt(el.value||'0',10) || 0;
            else L.columns[i][k] = el.value;
            preview();
          });
          $('col-list').addEventListener('change', function(e){
            var el = e.target; var row = el.closest('.colrow'); if(!row) return;
            var i = +row.dataset.i; var k = el.dataset.k; if(!k) return;
            if (k === 'align' || k === 'format') { L.columns[i][k] = el.value; preview(); }
          });
          $('col-list').addEventListener('click', function(e){
            var b = e.target.closest('button[data-act]'); if(!b) return;
            var i = +b.closest('.colrow').dataset.i;
            var act = b.dataset.act;
            var j = act === 'up' ? i-1 : i+1;
            if (j < 0 || j >= L.columns.length) return;
            var t = L.columns[i]; L.columns[i] = L.columns[j]; L.columns[j] = t;
            renderCols(); preview();
          });
        }

        // ---- 预览 ----
        var timer = null;
        function preview(){
          clearTimeout(timer);
          timer = setTimeout(function(){
            fetch('/design/'+id+'/preview', { method:'POST', body: JSON.stringify(L) })
              .then(function(r){ return r.text(); })
              .then(function(html){ $('pv').srcdoc = html; });
          }, 220);
        }

        function syncTitle(){
          L.title = $('t-title').value;
          L.subTitle = $('t-sub').value;
          L.rightText = $('t-right').value;
          L.titleAlign = $('t-align').value;
          L.paper = $('p-paper').value;
          L.landscape = $('p-landscape').checked;
          L.showIndex = $('p-index').checked;
          L.bordered = $('p-border').checked;
          L.zebra = $('p-zebra').checked;
          L.group = { field: $('g-field').value, showSubtotal: $('g-subtotal').checked };
          L.showSummary = $('s-show').checked;
          L.summaryLabel = $('s-label').value;
          L.signText = $('f-sign').value;
          L.footerNote = $('f-note').value;
        }

        function fillForm(){
          $('t-title').value = L.title||'';
          $('t-sub').value = L.subTitle||'';
          $('t-right').value = L.rightText||'';
          $('t-align').value = L.titleAlign||'center';
          $('p-paper').value = L.paper||'A4';
          $('p-landscape').checked = !!L.landscape;
          $('p-index').checked = !!L.showIndex;
          $('p-border').checked = L.bordered !== false;
          $('p-zebra').checked = L.zebra !== false;
          $('s-show').checked = L.showSummary !== false;
          $('s-label').value = L.summaryLabel||'合计';
          $('f-sign').value = L.signText||'';
          $('f-note').value = L.footerNote||'';

          var g = $('g-field');
          g.innerHTML = '<option value="">不分组</option>' +
            COLUMNS.map(function(c){ return '<option value="'+esc(c)+'" '+
              (L.group&&L.group.field===c?'selected':'')+'>'+esc(c)+'</option>'; }).join('');
          $('g-subtotal').checked = !L.group || L.group.showSubtotal !== false;
        }

        ['t-title','t-sub','t-right','t-align','p-paper','p-landscape','p-index','p-border','p-zebra',
         'g-field','g-subtotal','s-show','s-label','f-sign','f-note'].forEach(function(key){
          $(key).addEventListener('input', function(){ syncTitle(); preview(); });
          $(key).addEventListener('change', function(){ syncTitle(); preview(); });
        });

        $('btn-save').addEventListener('click', function(){
          syncTitle();
          fetch('/design/'+id+'/save', { method:'POST', body: JSON.stringify(L) })
            .then(function(r){ return r.json(); })
            .then(function(o){ toast(o.msg || (o.ok?'已保存':'保存失败')); });
        });

        $('btn-reload').addEventListener('click', function(){ location.reload(); });
        $('btn-print').href = '/r/'+id+'/print?auto=1';

        // 初始化
        renderCols(); bindCols(); fillForm(); syncTitle(); preview();
        </script>
        </body></html>
        """.Replace("__TITLE__", title).Replace("__BOOT__", bootJson);
}
