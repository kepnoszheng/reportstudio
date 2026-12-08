using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace ReportApp;

/// <summary>程序自己的目录与配置，全部放到用户目录，exe 放在哪都能跑。</summary>
public static class AppEnv
{
    public static string DataDir
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReportBox");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static string MetaDb => Path.Combine(DataDir, "reportbox.db");
    private static string SettingsFile => Path.Combine(DataDir, "settings.json");

    public static IConfiguration Config { get; } = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Meta"] = "Data Source=" + MetaDb
        })
        .Build();

    private static AiSettings? _ai;

    public static AiSettings Ai
    {
        get
        {
            if (_ai != null) return _ai;
            try
            {
                if (File.Exists(SettingsFile))
                    _ai = JsonSerializer.Deserialize<AiSettings>(File.ReadAllText(SettingsFile)) ?? new AiSettings();
                else
                    _ai = new AiSettings();
            }
            catch { _ai = new AiSettings(); }
            return _ai;
        }
    }

    public static void SaveAi(AiSettings s)
    {
        _ai = s;
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>AI 接入配置：任何 OpenAI 兼容接口都能用（DeepSeek / 豆包 / Kimi / 通义 / 本地 ollama）。</summary>
public class AiSettings
{
    public string BaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "deepseek-chat";

    /// <summary>本地 ollama 不需要 key，地址是本机就算就绪。</summary>
    public bool IsLocal => IsLocalUrl(BaseUrl);

    public static bool IsLocalUrl(string url)
        => url.Contains("127.0.0.1") || url.Contains("localhost");

    public bool Ready => !string.IsNullOrWhiteSpace(BaseUrl) && (IsLocal || !string.IsNullOrWhiteSpace(ApiKey));
}
