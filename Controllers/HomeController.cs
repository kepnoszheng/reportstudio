using Microsoft.AspNetCore.Mvc;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportBox.Controllers;

/// <summary>报表目录：所有已发布报表，按分类分组。</summary>
public class HomeController : Controller
{
    private readonly ReportStore _store;
    public HomeController(ReportStore store) => _store = store;

    public IActionResult Index()
    {
        ViewBag.Sources = _store.Sources();
        // 工具是实施自己用的，草稿也要能看到（否则导入模板后找不到它）；
        // 对外发布时可以在 Run 里按 IsPublished 拦。
        return View(_store.Reports());
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() => View();
}
