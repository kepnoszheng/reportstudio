using Microsoft.AspNetCore.Mvc;
using ReportBox.Services;

namespace ReportBox.Controllers;

/// <summary>模板库：不会写 SQL 的实施从这里起步。</summary>
public class TemplateController : Controller
{
    private readonly ReportStore _store;
    private readonly MappingStore _mappings;
    private readonly SchemaReader _schema;
    public TemplateController(ReportStore store, MappingStore mappings, SchemaReader schema)
    {
        _store = store;
        _mappings = mappings;
        _schema = schema;
    }

    public IActionResult Index()
    {
        ViewBag.Existing = _store.Reports().Select(r => r.Code).ToHashSet();
        return View(TemplateLibrary.All());
    }

    /// <summary>
    /// 把模板变成一张真实报表：当场用这家医院的库结构翻译成能直接跑的 SQL。
    /// 翻译一次就够了，之后实施看到的、改的都是普通 SQL。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Import(string code)
    {
        var tpl = TemplateLibrary.All().FirstOrDefault(t => t.Code == code);
        if (tpl == null)
        {
            TempData["Error"] = "模板不存在";
            return RedirectToAction(nameof(Index));
        }

        var src = _store.DefaultSource();
        var profile = _mappings.All().FirstOrDefault(p => p.SourceId == src.Id) ?? _mappings.All().FirstOrDefault();

        // 没有映射就先自动认一遍库，别让人先去做配置
        if (profile == null)
        {
            try
            {
                profile = ProfileGuesser.Guess(src, _schema, src.Name + " 库结构", "profile-" + src.Id);
                _mappings.Save(profile);
            }
            catch (Exception ex)
            {
                TempData["Error"] = "读库结构失败：" + ex.Message;
                return RedirectToAction(nameof(Index));
            }
        }

        var missing = new List<string>();
        var sql = SemanticCompiler.Compile(tpl.SqlText, profile, missing);

        var baseCode = tpl.Code.Replace("tpl-", "");
        var code2 = baseCode;
        var i = 2;
        while (_store.Get(code2) != null) code2 = baseCode + "-" + i++;

        var def = new ReportBox.Models.ReportDef
        {
            Code = code2,
            Name = tpl.Name,
            Category = tpl.Category,
            Description = tpl.Description,
            SourceId = src.Id,
            SqlText = sql,
            ParamJson = _store.ParamsJson(tpl.Params),
            IsPublished = false
        };
        _store.Save(def);

        TempData["Success"] = missing.Count == 0
            ? $"已生成「{tpl.Name}」，SQL 已按本库翻译好，直接能跑。"
            : $"已生成「{tpl.Name}」，但还缺这些字段：{string.Join("、", missing)}，去「库结构」里补上即可。";
        return RedirectToAction("Index", "Design", new { id = _store.Get(code2)?.Id ?? 0 });
    }
}
