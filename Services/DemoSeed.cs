using System.Text.Json;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 首次启动的开箱准备：给演示库自动生成一份映射配置，再放几张示例报表。
/// 这样新人第一次跑起来，看到的不是一个空工具，而是「已经配好的一家医院」。
/// </summary>
public static class DemoSeed
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void Ensure(ReportStore store, MappingStore mappings, SchemaReader schema)
    {
        var reports = store.Reports();
        var profile = mappings.All().FirstOrDefault();
        var src = store.DefaultSource();

        if (profile == null)
        {
            profile = ProfileGuesser.Guess(src, schema, "演示库（自动识别）", "profile-demo");
            mappings.Save(profile);
        }

        if (reports.Count > 0) return;

        foreach (var t in TemplateLibrary.All().Take(4))
        {
            store.Save(new ReportDef
            {
                Code = t.Code,
                Name = t.Name,
                Category = t.Category,
                Description = t.Description,
                SourceId = src.Id,
                ProfileId = profile.Id,
                SqlText = t.SqlText,
                ParamJson = JsonSerializer.Serialize(t.Params, Json),
                IsPublished = true
            });
        }
    }
}
