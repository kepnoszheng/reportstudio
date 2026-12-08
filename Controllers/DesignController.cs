using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportBox.Controllers;

/// <summary>
/// 报表设计器：SQL 编辑器 + 可视化构建器 + 试运行 + 保存。
/// 可视化那部分只负责「帮你把 SQL 写出来」，写出来之后仍然可手改，两者不割裂。
/// </summary>
public class DesignController : Controller
{
    private readonly ReportStore _store;
    private readonly MappingStore _mappings;
    private readonly ReportExecutor _exec;
    private readonly SchemaReader _schema;

    /// <summary>新建时给一段能跑的示例，别让实施面对空白编辑器。</summary>
    private const string SampleSql = """
        -- 医生工作量：报告数 / 阳性数 / 平均书写时长
        -- 参数用 @名字，右侧会自动出现输入框
        SELECT d.Name                         AS 报告医生,
               COUNT(*)                       AS 报告数,
               SUM(r.IsPositive)              AS 阳性数,
               ROUND(AVG(r.WriteMinutes), 1)  AS 平均书写分钟
        FROM Report r
        JOIN Doctor d ON d.Id = r.AuthorId
        WHERE date(r.SubmitTime) BETWEEN @from AND @to
        GROUP BY d.Name
        ORDER BY 报告数 DESC
        """;

    public DesignController(ReportStore store, MappingStore mappings, ReportExecutor exec, SchemaReader schema)
    {
        _store = store;
        _mappings = mappings;
        _exec = exec;
        _schema = schema;
    }

    public IActionResult Index(int id = 0)
    {
        var def = id > 0 ? _store.GetById(id) : null;
        ViewBag.Def = def;
        ViewBag.Sources = _store.Sources();
        ViewBag.Profiles = _mappings.All();
        ViewBag.ProfileId = def?.ProfileId ?? _mappings.All().FirstOrDefault()?.Id ?? 0;
        ViewBag.DefaultSourceId = def?.SourceId ?? _store.DefaultSource().Id;
        ViewBag.Name = def?.Name ?? "";
        ViewBag.Code = def?.Code ?? "";
        ViewBag.Category = def?.Category ?? "未分类";
        ViewBag.Description = def?.Description ?? "";
        ViewBag.SqlText = def?.SqlText ?? SampleSql;
        ViewBag.ParamJson = def?.ParamJson ?? "";
        ViewBag.IsPublished = def?.IsPublished ?? true;
        return View();
    }

    // ---------------- 试运行 ----------------

    public class PreviewReq
    {
        public int SourceId { get; set; }
        public int ProfileId { get; set; }
        public string? Sql { get; set; }
        public string? ParamJson { get; set; }
        public Dictionary<string, string?>? Params { get; set; }
    }

    [HttpPost]
    public IActionResult Preview([FromBody] PreviewReq req)
    {
        if (string.IsNullOrWhiteSpace(req?.Sql))
            return Json(new { ok = false, error = "SQL 不能为空" });

        var src = _store.GetSource(req.SourceId) ?? _store.DefaultSource();
        List<ReportParam> defs;
        try { defs = JsonSerializer.Deserialize<List<ReportParam>>(req.ParamJson ?? "[]",
                new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new(); }
        catch { defs = new(); }

        try
        {
            var profile = req.ProfileId > 0 ? _mappings.Get(req.ProfileId) : null;
            var sql = SemanticCompiler.CompileOrThrow(req.Sql, profile);
            var r = _exec.Execute(src, sql, req.Params ?? new(), defs);
            return Json(new
            {
                ok = true,
                columns = r.Columns,
                rows = r.Rows,
                sql = r.Sql,
                compiled = sql != req.Sql,
                truncated = r.Truncated,
                elapsed = r.ElapsedMs,
                paramsUsed = r.ParamsUsed
            });
        }
        catch (BusinessException ex)
        {
            return Json(new { ok = false, error = ex.Message });
        }
    }

    // ---------------- 可视化构建器用的表结构接口 ----------------

    [HttpGet]
    public IActionResult Tables(int sourceId)
    {
        var src = _store.GetSource(sourceId) ?? _store.DefaultSource();
        try
        {
            var tables = _schema.Tables(src);
            return Json(new { ok = true, tables = tables.Select(t => t.Name).ToList() });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, error = "读取表结构失败：" + ex.Message });
        }
    }

    [HttpGet]
    public IActionResult Columns(int sourceId, string table)
    {
        var src = _store.GetSource(sourceId) ?? _store.DefaultSource();
        try
        {
            return Json(new { ok = true, columns = _schema.Columns(src, table) });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, error = "读取字段失败：" + ex.Message });
        }
    }

    // ---------------- 保存 / 删除 / 发布 ----------------

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Save(int id, string code, string name, string category, string description,
        int sourceId, int profileId, string sqlText, string paramJson, bool isPublished)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name))
        {
            TempData["Error"] = "报表编码与名称不能为空";
            return RedirectToAction(nameof(Index), new { id });
        }

        // 语义模板里有 {} 占位符，它本身不是合法 SQL，要编译后才能校验。
        // 编译不出来（字段没映射）时不阻止保存 —— 实施经常要先存草稿再去配映射。
        var toValidate = sqlText ?? "";
        if (SemanticCompiler.HasTokens(toValidate))
        {
            var profile = profileId > 0 ? _mappings.Get(profileId) : null;
            var missing = new List<string>();
            var compiled = SemanticCompiler.Compile(toValidate, profile, missing);
            if (missing.Count == 0)
            {
                try { SqlSafety.Validate(compiled); }
                catch (BusinessException ex)
                {
                    TempData["Error"] = "保存失败：" + ex.Message;
                    return RedirectToAction(nameof(Index), new { id });
                }
            }
        }
        else
        {
            try { SqlSafety.Validate(toValidate); }
            catch (BusinessException ex)
            {
                TempData["Error"] = "保存失败：" + ex.Message;
                return RedirectToAction(nameof(Index), new { id });
            }
        }

        try
        {
            _store.Save(new ReportDef
            {
                Id = id,
                Code = code.Trim(),
                Name = name.Trim(),
                Category = string.IsNullOrWhiteSpace(category) ? "未分类" : category.Trim(),
                Description = description ?? "",
                SourceId = sourceId,
                ProfileId = profileId,
                SqlText = sqlText ?? "",
                ParamJson = paramJson ?? "[]",
                IsPublished = isPublished
            });
            TempData["Success"] = $"报表「{name.Trim()}」已保存";
        }
        catch (BusinessException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Index), new { id });
        }

        return RedirectToAction("Index", "Home");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Delete(int id)
    {
        _store.Delete(id);
        TempData["Success"] = "报表已删除";
        return RedirectToAction("Index", "Home");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Publish(int id, bool published)
    {
        _store.SetPublished(id, published);
        TempData["Success"] = published ? "已发布" : "已下架";
        return RedirectToAction("Index", "Home");
    }
}
