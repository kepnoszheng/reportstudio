using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportBox.Controllers;

/// <summary>
/// 映射配置（Mapping Profile）：把一套标准字段接到某家医院的真实表上。
/// 这是"适配所有厂商"的落点 —— 一家新厂商配一次，同一厂商的第二家医院导入配置即可。
/// </summary>
public class MappingController : Controller
{
    private readonly ReportStore _store;
    private readonly MappingStore _mappings;
    private readonly SchemaReader _schema;
    private readonly ReportExecutor _exec;

    public MappingController(ReportStore store, MappingStore mappings, SchemaReader schema, ReportExecutor exec)
    {
        _store = store;
        _mappings = mappings;
        _schema = schema;
        _exec = exec;
    }

    public IActionResult Index()
    {
        ViewBag.Sources = _store.Sources();
        return View(_mappings.All());
    }

    /// <summary>新建：连上库，自动猜一份出来，猜错的再改。</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Create(int sourceId, string name)
    {
        var src = _store.GetSource(sourceId) ?? _store.DefaultSource();
        if (string.IsNullOrWhiteSpace(name)) name = src.Name + " 映射";

        var code = "profile-" + DateTime.Now.ToString("yyMMddHHmmss");
        try
        {
            var p = ProfileGuesser.Guess(src, _schema, name.Trim(), code);
            if (p.Entities.Count == 0)
            {
                TempData["Error"] = "没能在库里认出检查或报告表，请手动配置。";
                p.Entities = LogicalModel.Entities.Select(e => new EntityMapping { Entity = e.Key }).ToList();
            }
            _mappings.Save(p);
            TempData["Success"] = $"已自动识别 {p.Entities.Count(e => !string.IsNullOrWhiteSpace(e.Table))} 张主表，请核对下面的字段。";
            return RedirectToAction(nameof(Edit), new { id = p.Id });
        }
        catch (BusinessException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Index));
        }
        catch (Exception ex)
        {
            TempData["Error"] = "读取库结构失败：" + ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }

    public IActionResult Edit(int id)
    {
        var p = _mappings.Get(id);
        if (p == null) return NotFound();

        var src = _store.GetSource(p.SourceId) ?? _store.DefaultSource();
        var tables = new List<string>();
        var cols = new Dictionary<string, List<string>>();
        try
        {
            var list = _schema.Tables(src);
            tables = list.Select(t => string.IsNullOrWhiteSpace(t.Schema) ? t.Name : t.Schema + "|" + t.Name).ToList();
            foreach (var def in LogicalModel.Entities)
            {
                var em = p.Entity(def.Key);
                if (em == null || string.IsNullOrWhiteSpace(em.Table)) continue;
                cols[def.Key] = _schema.Columns(src, em.Table);
            }
        }
        catch (Exception ex)
        {
            TempData["Error"] = "读取库结构失败：" + ex.Message;
        }

        ViewBag.Profile = p;
        ViewBag.Source = src;
        ViewBag.Tables = tables;
        ViewBag.Columns = cols;
        ViewBag.Entities = LogicalModel.Entities;
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Save(int id, IFormCollection form)
    {
        var p = _mappings.Get(id);
        if (p == null) return NotFound();

        p.Name = (form["name"].ToString() ?? "").Trim();
        if (string.IsNullOrWhiteSpace(p.Name)) p.Name = "未命名映射";

        foreach (var def in LogicalModel.Entities)
        {
            var raw = form["t_" + def.Key].ToString();
            var em = p.Entity(def.Key);
            if (em == null)
            {
                em = new EntityMapping { Entity = def.Key };
                p.Entities.Add(em);
            }

            var parts = (raw ?? "").Split('|');
            if (parts.Length == 2) { em.Schema = parts[0]; em.Table = parts[1]; }
            else { em.Schema = ""; em.Table = parts.Length == 1 ? parts[0] : ""; }
            if (em.Table == "main") em.Table = em.Table; // SQLite 的 schema 名，留着无害

            foreach (var f in def.Fields)
            {
                var v = (form[$"f_{def.Key}_{f.Key}"].ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(v)) em.Fields.Remove(f.Key);
                else em.Fields[f.Key] = v;
            }
        }

        _mappings.Save(p);
        TempData["Success"] = "映射已保存";
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Delete(int id)
    {
        _mappings.Delete(id);
        TempData["Success"] = "映射已删除";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>导出成 JSON，给同厂商的下一家医院导入。</summary>
    public IActionResult Export(int id)
    {
        var p = _mappings.Get(id);
        if (p == null) return NotFound();
        var json = JsonSerializer.Serialize(p, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        });
        return File(Encoding.UTF8.GetBytes(json), "application/json", $"profile-{p.Code}.json");
    }

    /// <summary>导入同厂商医院的配置：换了库地址，字段表达式照用，实施只改数据源。</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Import(IFormFile file, int sourceId, string name)
    {
        if (file == null || file.Length == 0)
        {
            TempData["Error"] = "请选择导出的 JSON 文件";
            return RedirectToAction(nameof(Index));
        }

        try
        {
            using var reader = new StreamReader(file.OpenReadStream());
            var json = reader.ReadToEnd();
            var p = JsonSerializer.Deserialize<MappingProfile>(json,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (p == null || p.Entities.Count == 0)
            {
                TempData["Error"] = "文件里没有识别到字段映射";
                return RedirectToAction(nameof(Index));
            }

            var src = _store.GetSource(sourceId) ?? _store.DefaultSource();
            p.Id = 0;
            p.Code = "profile-" + DateTime.Now.ToString("yyMMddHHmmss");
            p.SourceId = src.Id;
            p.Provider = src.Provider;
            if (!string.IsNullOrWhiteSpace(name)) p.Name = name.Trim();
            else p.Name = p.Name + "（导入）";

            _mappings.Save(p);
            TempData["Success"] = "已导入映射，请先点「模板自检」确认在这个库上也能跑。";
            return RedirectToAction(nameof(Check), new { id = p.Id });
        }
        catch (Exception ex)
        {
            TempData["Error"] = "导入失败：" + ex.Message;
            return RedirectToAction(nameof(Index));
        }
    }

    /// <summary>用 12 张模板把这份映射过一遍，缺哪块一目了然。</summary>
    public IActionResult Check(int id)
    {
        var p = _mappings.Get(id);
        if (p == null) return NotFound();
        var src = _store.GetSource(p.SourceId) ?? _store.DefaultSource();

        var rows = new List<CheckRow>();
        foreach (var t in TemplateLibrary.All())
        {
            var missing = new List<string>();
            var sql = SemanticCompiler.Compile(t.SqlText, p, missing);
            if (missing.Count > 0)
            {
                rows.Add(new CheckRow(t.Name, "缺字段", string.Join("、", missing), 0, 0));
                continue;
            }
            try
            {
                var r = _exec.Execute(src, sql, new Dictionary<string, string?>(), t.Params);
                rows.Add(new CheckRow(t.Name, r.Rows.Count > 0 ? "可运行" : "无数据", $"{r.Rows.Count} 行 / {r.Columns.Count} 列", r.Rows.Count, r.ElapsedMs));
            }
            catch (BusinessException ex)
            {
                rows.Add(new CheckRow(t.Name, "报错", ex.Message, 0, 0));
            }
        }

        ViewBag.Profile = p;
        ViewBag.Source = src;
        return View(rows);
    }

    public class CheckRow
    {
        public CheckRow(string name, string status, string detail, int rows, long ms)
        {
            Name = name; Status = status; Detail = detail; Rows = rows; Ms = ms;
        }
        public string Name { get; }
        public string Status { get; }
        public string Detail { get; }
        public int Rows { get; }
        public long Ms { get; }
    }
}
