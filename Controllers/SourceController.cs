using Microsoft.AspNetCore.Mvc;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportBox.Controllers;

/// <summary>数据源管理：连医院库的地方。</summary>
public class SourceController : Controller
{
    private readonly ReportStore _store;
    public SourceController(ReportStore store) => _store = store;

    public IActionResult Index()
    {
        ViewBag.Providers = DbProviders.All;
        ViewBag.Sample = DbProviders.All.ToDictionary(p => p, DbProviders.Sample);
        return View(_store.Sources());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Add(string name, string provider, string connectionString, bool isDefault)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(connectionString))
        {
            TempData["Error"] = "名称与连接字符串不能为空";
            return RedirectToAction(nameof(Index));
        }

        var id = _store.AddSource(new DataSourceDef
        {
            Name = name.Trim(),
            Provider = provider,
            ConnectionString = connectionString.Trim(),
            IsDefault = isDefault
        });
        if (isDefault) _store.SetDefaultSource(id);

        TempData["Success"] = $"数据源「{name}」已添加，建议先点「测试连接」确认。";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Delete(int id)
    {
        var users = _store.Reports().Where(r => r.SourceId == id).ToList();
        if (users.Any())
        {
            TempData["Error"] = $"该数据源上还有 {users.Count} 张报表，先改报表的数据源再删。";
            return RedirectToAction(nameof(Index));
        }
        _store.DeleteSource(id);
        TempData["Success"] = "数据源已删除";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SetDefault(int id)
    {
        _store.SetDefaultSource(id);
        TempData["Success"] = "已设为默认数据源";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>测试连接，AJAX 调用，只跑 SELECT 1。</summary>
    [HttpPost]
    public IActionResult Test(int id)
    {
        var src = _store.GetSource(id);
        if (src == null) return Json(new { ok = false, message = "数据源不存在" });
        var (ok, msg, ms) = _store.TestSource(src);
        return Json(new { ok, message = msg, ms });
    }

    /// <summary>加之前先试连，避免存一堆连不上的配置。</summary>
    [HttpPost]
    public IActionResult TestRaw(string provider, string connectionString)
    {
        var (ok, msg, ms) = _store.TestSource(new DataSourceDef
        {
            Name = "临时",
            Provider = provider,
            ConnectionString = connectionString
        });
        return Json(new { ok, message = msg, ms });
    }
}
