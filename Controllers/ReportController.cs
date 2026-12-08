using System.Text;
using Microsoft.AspNetCore.Mvc;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportBox.Controllers;

/// <summary>运行报表：填参数 → 表格 → 导出。</summary>
public class ReportController : Controller
{
    private readonly ReportStore _store;
    private readonly MappingStore _mappings;
    private readonly ReportExecutor _exec;

    public ReportController(ReportStore store, MappingStore mappings, ReportExecutor exec)
    {
        _store = store;
        _mappings = mappings;
        _exec = exec;
    }

    [HttpGet]
    public IActionResult Run(string code)
    {
        var def = _store.Get(code);
        if (def == null) return NotFound();

        var raw = new Dictionary<string, string?>();
        foreach (var p in _store.Params(def))
        {
            var v = SqlSafety.ResolveDefault(p.Default);
            if (!string.IsNullOrWhiteSpace(v)) raw[p.Name] = v;
        }
        return RenderRun(def, raw);
    }

    [HttpPost]
    public IActionResult Run(string code, IFormCollection form)
    {
        var def = _store.Get(code);
        if (def == null) return NotFound();

        var raw = form.Where(kv => !kv.Key.StartsWith("__"))
                      .ToDictionary(kv => kv.Key, kv => (string?)kv.Value);
        return RenderRun(def, raw);
    }

    private IActionResult RenderRun(ReportDef def, Dictionary<string, string?> raw)
    {
        var src = _store.GetSource(def.SourceId) ?? _store.DefaultSource();
        ViewBag.Def = def;
        ViewBag.Source = src;
        ViewBag.Params = _store.Params(def);
        ViewBag.Raw = raw;

        if (raw.Count > 0)
        {
            try
            {
                var profile = def.ProfileId > 0 ? _mappings.Get(def.ProfileId) : null;
                var sql = SemanticCompiler.CompileOrThrow(def.SqlText, profile);
                ViewBag.CompiledSql = sql;
                ViewBag.Result = _exec.Execute(src, sql, raw, _store.Params(def));
            }
            catch (BusinessException ex) { ViewBag.Error = ex.Message; }
        }
        return View();
    }

    [HttpGet]
    public IActionResult Export(string code)
    {
        var def = _store.Get(code);
        if (def == null) return NotFound();
        var src = _store.GetSource(def.SourceId) ?? _store.DefaultSource();
        var raw = Request.Query.Where(kv => !kv.Key.StartsWith("__"))
                               .ToDictionary(kv => kv.Key, kv => (string?)kv.Value);

        try
        {
            var profile = def.ProfileId > 0 ? _mappings.Get(def.ProfileId) : null;
            var sql = SemanticCompiler.CompileOrThrow(def.SqlText, profile);
            var r = _exec.Execute(src, sql, raw, _store.Params(def));
            var bytes = Encoding.UTF8.GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(_exec.ToCsv(r))).ToArray();
            return File(bytes, "text/csv", $"{def.Name}_{DateTime.Now:yyyyMMddHHmm}.csv");
        }
        catch (BusinessException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Run), new { code });
        }
    }
}
