using System.IO;
using System.Text.Json;

namespace ReportApp;

/// <summary>
/// 界面记忆：就记一件事——上次指标报表用的是哪份映射。
/// 为什么非记不可：演示库（SQLite）叫 main.Report，院内库（Oracle）叫 RISF.ICNRIS_UIS_EXAM_BG，
/// 表名根本不是一个东西。每次打开都默认演示库，人一点「复制可执行 SQL」，
/// 粘到院内库就是 ORA-00942，还以为是程序算错了 SQL。
/// </summary>
public static class UiStateStore
{
    private class State
    {
        public int LastMetricProfileId { get; set; }
    }

    private static string FilePath => Path.Combine(AppEnv.DataDir, "ui.json");

    private static State Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath)) ?? new State();
        }
        catch { }
        return new State();
    }

    public static int LastMetricProfileId
    {
        get => Load().LastMetricProfileId;
        set
        {
            try
            {
                var s = Load();
                s.LastMetricProfileId = value;
                File.WriteAllText(FilePath, JsonSerializer.Serialize(s,
                    new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
