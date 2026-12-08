using System.Windows;
using System.Windows.Controls;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 新增/编辑数据源。医院现场大部分是远程库，所以连接串这里给到能直接改的样例，
/// 并且必须先"测试连接"通过才允许保存——避免存一堆连不上的数据源。
/// </summary>
public partial class SourceWindow : Window
{
    public record ProviderItem(string Value, string Label);

    private static readonly List<ProviderItem> Providers = new()
    {
        new(DbProviders.SqlServer, "SQL Server"),
        new(DbProviders.Oracle, "Oracle"),
        new(DbProviders.MySql, "MySQL / 达梦(MySQL 兼容)"),
        new(DbProviders.PostgreSql, "PostgreSQL / 人大金仓"),
        new(DbProviders.Sqlite, "SQLite（本地文件）")
    };

    private static readonly Dictionary<string, string> Hints = new()
    {
        [DbProviders.SqlServer] = "示例：Server=192.168.1.10,1433;Database=RIS;User Id=ris_reader;Password=***;TrustServerCertificate=True;Connection Timeout=10",
        [DbProviders.Oracle] = "示例：User Id=ris;Password=***;Data Source=192.168.1.10:1521/orcl\n也支持完整写法 (DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=10.0.0.5)(PORT=1521))(CONNECT_DATA=(SERVICE_NAME=ORCL)))",
        [DbProviders.MySql] = "示例：Server=192.168.1.10;Port=3306;Database=ris;User Id=reader;Password=***;Connection Timeout=10",
        [DbProviders.PostgreSql] = "示例：Host=192.168.1.10;Port=5432;Database=ris;Username=reader;Password=***;Timeout=10",
        [DbProviders.Sqlite] = "示例：Data Source=D:\\data\\ris.db\n这是本地文件，不涉及网络。"
    };

    private readonly ReportStore _store;
    private bool _tested;

    public DataSourceDef? Created { get; private set; }

    public SourceWindow(ReportStore store)
    {
        InitializeComponent();
        _store = store;

        TypeCombo.ItemsSource = Providers;
        TypeCombo.SelectedIndex = 1;   // 医院现场 Oracle 最多
        UpdateHint();
    }

    private string Provider() => (TypeCombo.SelectedItem as ProviderItem)?.Value ?? DbProviders.SqlServer;

    private void OnTypeChanged(object sender, SelectionChangedEventArgs e)
    {
        _tested = false;
        ResultText.Text = "";
        UpdateHint();
    }

    private void UpdateHint()
    {
        HintText.Text = Hints.TryGetValue(Provider(), out var h) ? h.Replace("\n", "   ") : "";
        if (ConnBox.Text.Trim().Length == 0)
            ConnBox.Text = DefaultConn(Provider());
    }

    private static string DefaultConn(string provider) => provider switch
    {
        DbProviders.SqlServer => "Server=127.0.0.1,1433;Database=RIS;User Id=sa;Password=;TrustServerCertificate=True;Connection Timeout=8",
        DbProviders.Oracle => "User Id=ris;Password=;Data Source=127.0.0.1:1521/ORCL",
        DbProviders.MySql => "Server=127.0.0.1;Port=3306;Database=ris;User Id=root;Password=;Connection Timeout=8",
        DbProviders.PostgreSql => "Host=127.0.0.1;Port=5432;Database=ris;Username=postgres;Password=;Timeout=8",
        _ => "Data Source=demo.db"
    };

    private DataSourceDef Build() => new()
    {
        Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "未命名数据源" : NameBox.Text.Trim(),
        Provider = Provider(),
        ConnectionString = ConnBox.Text.Trim()
    };

    private async void OnTest(object sender, RoutedEventArgs e)
    {
        var s = Build();
        if (s.ConnectionString.Length == 0) { ResultText.Text = "先填连接串"; return; }

        BtnTest.IsEnabled = false;
        BtnTest.Content = "连接中…";
        ResultText.Foreground = System.Windows.Media.Brushes.Gray;
        ResultText.Text = "正在连接 " + DbProviders.Label(s.Provider) + " …";

        try
        {
            var r = await Task.Run(() => _store.TestSource(s));
            _tested = r.Ok;
            ResultText.Foreground = r.Ok
                ? System.Windows.Media.Brushes.SeaGreen
                : System.Windows.Media.Brushes.IndianRed;
            ResultText.Text = (r.Ok ? "✓ " : "✗ ") + r.Message;
        }
        catch (Exception ex)
        {
            _tested = false;
            ResultText.Foreground = System.Windows.Media.Brushes.IndianRed;
            ResultText.Text = "✗ " + ex.Message;
        }
        finally
        {
            BtnTest.IsEnabled = true;
            BtnTest.Content = "测试连接";
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var s = Build();
        if (s.ConnectionString.Length == 0) { ResultText.Text = "连接串不能为空"; return; }

        if (!_tested)
        {
            var go = MessageBox.Show(this,
                "还没测试通过。连不上的数据源存下来也用不了，建议先点「测试连接」。\n\n仍然保存吗？",
                "提示", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (go != MessageBoxResult.Yes) return;
        }

        try
        {
            s.Id = _store.AddSource(s);
            Created = s;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ResultText.Foreground = System.Windows.Media.Brushes.IndianRed;
            ResultText.Text = "保存失败：" + ex.Message;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
