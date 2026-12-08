using System.Windows;
using System.Windows.Controls;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 指标报表：勾指标 + 选维度，SQL 由 MetricLibrary 里定死的口径拼出来。
/// 这里没有任何模型调用，公式改不了，实施也不用懂 CASE WHEN。
/// </summary>
public partial class MetricWindow : Window
{
    private readonly DataSourceDef? _src;
    private readonly List<MappingProfile> _profiles;
    private MappingProfile? _profile;

    private List<MetricRow> _rows = new();
    private bool _loading;
    private string _builtSql = "";
    private string _autoName = "";

    public ReportTemplate? Result { get; private set; }

    /// <summary>这张报表该跑在哪个数据源上——跟着选中的映射走，不是跟着主界面的下拉走。</summary>
    public int ResultSourceId { get; private set; }

    public MetricWindow(DataSourceDef? src, MappingProfile? profile, List<MappingProfile> profiles)
    {
        InitializeComponent();
        _src = src;
        _profile = profile;
        _profiles = profiles;
        Loaded += (_, _) => LoadAll();
    }

    public class MetricRow : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _on;

        public MetricDef Def { get; set; } = new();

        public bool On
        {
            get => _on;
            set
            {
                if (_on == value) return;
                _on = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(On)));
            }
        }

        public string Label => Def.Label;
        public string Note => Def.Note;
        public string Warn { get; set; } = "";
        public bool HasWarn => Warn.Length > 0;

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    private class DimPick
    {
        public DimDef? Def { get; init; }
        public string Display { get; init; } = "";
    }

    private class MapPick
    {
        public MappingProfile Profile { get; init; } = new();
        public string Display { get; init; } = "";
    }

    // ---------------- 加载 --------------

    private bool HasTable(string entity)
    {
        var em = _profile?.Entity(entity);
        return em != null && !string.IsNullOrWhiteSpace(em.Table);
    }

    private void LoadAll()
    {
        // 映射下拉：这台机器上可能同时有演示库和院内库两套映射，
        // 选哪套就决定 SQL 落到哪张表，不能靠"自动挑一个"蒙。
        var picks = _profiles.Select(p =>
        {
            var rep = p.Entity("report")?.QualifiedTable;
            var ex = p.Entity("exam")?.QualifiedTable;
            var tables = string.Join(" / ", new[] { rep, ex }.Where(t => !string.IsNullOrWhiteSpace(t)));
            return new MapPick
            {
                Profile = p,
                Display = $"#{p.Id} {p.Name}" + (tables.Length > 0 ? $" · {tables}" : "")
            };
        }).ToList();

        _loading = true;
        MapCombo.ItemsSource = picks;

        var sel = picks.FirstOrDefault(x => _profile != null && x.Profile.Id == _profile.Id)
                  ?? picks.FirstOrDefault(x => x.Profile.SourceId == (_src?.Id ?? -1))
                  ?? picks.OrderByDescending(x => x.Profile.UpdatedAt).FirstOrDefault();

        if (sel != null)
        {
            MapCombo.SelectedItem = sel;
            _profile = sel.Profile;
            ResultSourceId = sel.Profile.SourceId;
        }
        _loading = false;

        var entities = MetricLibrary.Entities();
        _loading = true;
        EntityCombo.ItemsSource = entities;
        var best = entities.FirstOrDefault(e => e.Key == "report" && HasTable("report"))
                   ?? entities.FirstOrDefault(e => HasTable(e.Key))
                   ?? entities.FirstOrDefault();
        if (best != null) EntityCombo.SelectedItem = best;
        _loading = false;

        Rebuild();
    }

    private void OnMapChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var pick = MapCombo.SelectedItem as MapPick;
        if (pick == null) return;
        _profile = pick.Profile;
        ResultSourceId = pick.Profile.SourceId;
        Rebuild();
    }

    private void OnEntityChanged(object sender, SelectionChangedEventArgs e) => Rebuild();

    private string WarnFor(MetricDef m)
    {
        if (_profile == null) return "";
        var em = _profile.Entity(m.Entity);
        if (em == null || string.IsNullOrWhiteSpace(em.Table))
            return "这个指标要用「" + (LogicalModel.Get(m.Entity)?.Label ?? m.Entity) + "」那张表，映射里还没绑表。";

        var miss = m.Needs.Where(f => string.IsNullOrWhiteSpace(em.Fields.GetValueOrDefault(f))).ToList();
        if (miss.Count == 0) return "";

        var names = string.Join("、", miss.Select(f => LogicalModel.Field(m.Entity, f)?.Label ?? f));
        return $"缺字段：{names}。先在「映射配置」里补上，否则这一列会是空的。";
    }

    private void Rebuild()
    {
        if (_loading) return;
        var ent = (EntityCombo.SelectedItem as LogicalEntityDef)?.Key ?? "report";

        _loading = true;

        var times = MetricLibrary.TimeBases(ent);
        TimeCombo.ItemsSource = times;
        TimeCombo.SelectedIndex = 0;

        var dims = MetricLibrary.Dims(ent);
        var picks = new List<DimPick> { new() { Def = null, Display = "不分组（只出一行总计）" } };
        picks.AddRange(dims.Select(d => new DimPick { Def = d, Display = d.Label }));
        DimCombo.ItemsSource = picks;
        // 默认"按报告医生"：报表基本都按人看；第一项是"不分组"，需要一句总数时往下选
        DimCombo.SelectedIndex = 1;

        _rows = MetricLibrary.Metrics(ent)
            .Select(m => new MetricRow
            {
                Def = m,
                // 默认勾第一个（报告量/检查量），其余让人自己加
                On = m.Key == "vol" || m.Key == "vol2",
                Warn = WarnFor(m)
            })
            .ToList();

        // 勾选状态一变就重算 SQL，不依赖鼠标点击事件
        foreach (var r in _rows)
            r.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MetricRow.On)) Build(); };

        MetricList.ItemsSource = _rows;

        var em = _profile?.Entity(ent);
        var tableNow = string.IsNullOrWhiteSpace(em?.Table) ? "（这份映射里还没绑表）" : em!.QualifiedTable;
        TableText.Text = "落到 " + tableNow;
        TableText.Foreground = string.IsNullOrWhiteSpace(em?.Table)
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xDC, 0x26, 0x26))
            : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8A, 0x96, 0xA8));

        _loading = false;

        HintText.Text = _profile == null
            ? "还没有这个库的映射，SQL 里还是 { } 占位。先去「识别库结构」或「导入数据字典」。"
            : "勾几个指标、选一个分组维度，SQL 就出来了。阳性率、平均分钟这些公式是定死的，改不了，也就不会算错。";

        Build();
    }

    // ---------------- 拼 SQL --------------

    private void OnOptionChanged(object sender, SelectionChangedEventArgs e) => Build();

    private void OnMetricToggle(object sender, RoutedEventArgs e) => Build();

    private void Build()
    {
        if (_loading || SqlPreview == null) return;

        var ent = (EntityCombo.SelectedItem as LogicalEntityDef)?.Key ?? "report";
        var time = TimeCombo.SelectedItem as TimeBaseDef;
        var dim = (DimCombo.SelectedItem as DimPick)?.Def;
        var chosen = _rows.Where(r => r.On).Select(r => r.Def).ToList();

        DimNote.Text = dim?.Note ?? "不分组时只出一行合计：适合贴在月报里当一句话结论。";

        if (chosen.Count == 0 || time == null)
        {
            _builtSql = "";
            SqlPreview.Text = "-- 先勾一个指标";
            return;
        }

        var raw = MetricLibrary.Build(ent, dim, chosen, time.Field);
        var miss = new List<string>();
        var sql = _profile == null ? raw : SemanticCompiler.Compile(raw, _profile, miss);

        sql = SqlPortable.ToBindStyle(sql, _profile?.Provider ?? _src?.Provider ?? DbProviders.Sqlite);
        _builtSql = sql;

        var warn = miss.Count > 0
            ? "\n\n-- 下面这些字段还没映射，对应列会是空的：" + string.Join("、", miss)
            : "";

        SqlPreview.Text = sql + warn
            + "\n\n-- 这一段带 :date_from / :date_to 是给程序跑的；直接粘到 PL/SQL Developer 会报"
            + "\n-- ORA-01008（并非所有变量都已绑定）。要拿能直接跑的，点右下「复制可执行 SQL」。";

        // 名字自动给一个，人改过就不用管；没改就跟着勾选走。
        // 卡片位置窄，指标超过两个就只列前两个，免得标题被截成"报告量·阳性率(%…"
        var labels = chosen.Select(m => m.Label).ToList();
        var head = labels.Count <= 2
            ? string.Join("·", labels)
            : string.Join("·", labels.Take(2)) + $" 等{labels.Count}项";
        var suggest = head + (dim != null ? " · " + dim.Label : " · 总计");
        if (NameBox.Text.Trim().Length == 0 || NameBox.Text == _autoName)
        {
            NameBox.Text = suggest;
            _autoName = suggest;
        }

        var ratio = chosen.Any(m => m.Label.Contains("率"));
        HintText.Text = ratio
            ? "注意：阳性率的分母是时间范围内的全部报告，不是只算已审核的。要改口径得改代码里的公式。"
            : "勾几个指标、选一个分组维度，SQL 就出来了。阳性率、平均分钟这些公式是定死的，改不了，也就不会算错。";
    }

    // ---------------- 保存 --------------

    /// <summary>
    /// 预览里是 :date_from / :date_to 绑定变量——粘进 PL/SQL Developer 直接执行会报
    /// ORA-01008（并非所有变量都已绑定）。这里把日期换成字面量，拿出去就能跑。
    /// </summary>
    private void OnCopyRunnable(object sender, RoutedEventArgs e)
    {
        if (_builtSql.Trim().Length == 0)
        {
            MessageBox.Show(this, "先勾一个指标。", "提示");
            return;
        }

        var provider = _profile?.Provider ?? _src?.Provider ?? DbProviders.Oracle;
        var today = DateTime.Today;
        var from = today.AddDays(-30);

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["date_from"] = from.ToString("yyyy-MM-dd"),
            ["date_to"] = today.ToString("yyyy-MM-dd")
        };

        try
        {
            var runnable = SqlPortable.ToRunnable(_builtSql, provider, values);
            Clipboard.SetText(runnable);
            HintText.Text = $"已复制可执行 SQL（{DbProviders.Label(provider)}）：日期 {from:yyyy-MM-dd} ~ {today:yyyy-MM-dd} " +
                            "已写成字面量，粘进 PL/SQL Developer 按执行就能跑。改区间就改这两处日期。";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "复制到剪贴板失败：" + ex.Message, "提示");
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { MessageBox.Show(this, "给这张报表起个名字。", "提示"); return; }
        if (_builtSql.Trim().Length == 0)
        {
            MessageBox.Show(this, "先勾一个指标。", "提示");
            return;
        }

        var chosen = _rows.Where(r => r.On).Select(r => r.Def).ToList();
        var dim = (DimCombo.SelectedItem as DimPick)?.Def;

        Result = new ReportTemplate
        {
            Code = "met-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"),
            Name = name,
            Category = "指标报表",
            Description = "指标：" + string.Join("、", chosen.Select(m => m.Label))
                          + (dim != null ? "；" + dim.Label : "；总计"),
            SqlText = _builtSql,
            Params = new List<ReportParam>
            {
                new() { Name = "date_from", Label = "开始日期", Type = "date", Default = "-30" },
                new() { Name = "date_to", Label = "结束日期", Type = "date", Default = "today" }
            }
        };
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
