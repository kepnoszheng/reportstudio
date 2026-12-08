using System.IO;
using System.Text.Json;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 存"这张报表是怎么建出来的"——表、勾了哪些列、每列什么用法。
/// 有了它，「复制这张，改几个字段」才能把列原样勾回来，而不是让人重新勾 33 行。
/// 放在 %AppData%\ReportBox\specs\r{报表Id}.json，一张报表一个文件，跟报表同生共死。
/// </summary>
public static class TemplateSpecStore
{
    private static string Dir => Path.Combine(AppEnv.DataDir, "specs");
    private static string PathFor(int reportId) => Path.Combine(Dir, $"r{reportId}.json");

    public static void Save(int reportId, TemplateEditorWindow.EditorSpec spec)
    {
        if (reportId <= 0) return;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(PathFor(reportId),
                JsonSerializer.Serialize(spec, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    // 中文不要变成 \u5f55 这种，实施自己打开看也认得出
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                }));
        }
        catch
        {
            // 存不下就算了：只影响"复制改"要不要重勾，不该连累报表存不成功
        }
    }

    public static TemplateEditorWindow.EditorSpec? Load(int reportId)
    {
        if (reportId <= 0) return null;
        try
        {
            var p = PathFor(reportId);
            if (!File.Exists(p)) return null;
            return JsonSerializer.Deserialize<TemplateEditorWindow.EditorSpec>(File.ReadAllText(p));
        }
        catch
        {
            return null;
        }
    }

    public static void Delete(int reportId)
    {
        try
        {
            var p = PathFor(reportId);
            if (File.Exists(p)) File.Delete(p);
        }
        catch { }
    }
}
