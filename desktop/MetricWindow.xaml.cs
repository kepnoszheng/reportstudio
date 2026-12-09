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

        // 挑默认映射的顺序，每一步都是为了少踩 ORA-00942：
        // 1 上次手动选的那套（人自己定过就别再猜）
        // 2 主界面当前数据源对应的那套，前提是它不是演示库
        // 3 不是 SQLite 的里面最近更新的一套（院内 Oracle 优先）
        // 4 实在没有，才落到演示库
        var lastId = UiStateStore.LastMetricProfileId;
        var sel = picks.FirstOrDefault(x => x.Profile.Id == lastId)
                  ?? picks.FirstOrDefault(x => _profile != null && x.Profile.Id == _profile.Id
                                               && x.Profile.Provider != DbProviders.Sqlite)
                  ?? picks.FirstOrDefault(x => x.Profile.SourceId == (_src?.Id ?? -1)
                                               && x.Profile.Provider != DbProviders.Sqlite)
                  ?? picks.Where(x => x.Profile.Provider != DbProviders.Sqlite)
                          .OrderByDescending(x => x.Profile.UpdatedAt).FirstOrDefault()
                  ?? picks.FirstOrDefault(x => _profile != null && x.Profile.Id == _profile.Id)
                  ?? picks.OrderByDescending(x => x.Profile.UpdatedAt).FirstOrDefault();

        if (sel != null)
        {
            MapCombo.SelectedItem = sel;
            _profile = sel.Profile;
            ResultSourceId = sel.Profile.SourceId;
            UiStateStore.LastMetricProfileId = sel.Profile.Id;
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
        UiStateStore.LastMetricProfileId = pick.Profile.Id;
        Rebuild();
    }

    /// <summary>这份映射是不是演示库（SQLite）——它的表名院内根本没有。</summary>
    private bool IsDemoMap()
    {
        var p = _profile?.Provider ?? _src?.Provider ?? DbProviders.Sqlite;
        return p == DbProviders.Sqlite;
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
        var bad = string.IsNullOrWhiteSpace(em?.Table) || IsDemoMap();
        TableText.Text = "落到 " + tableNow + (IsDemoMap() ? "（演示库，院内没这张表）" : "");
        TableText.Foreground = bad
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

    /// <summary>科室输入框改动就重拼 SQL（手打科室名，不会触发 SelectionChanged）。</summary>
    private void OnDeptChanged(object sender, TextChangedEventArgs e) => Build();

    /// <summary>报告实体看报告科室，检查实体看申请科室。</summary>
    private static string DeptSlotFor(string ent) => ent == "report" ? "report_dept" : "apply_dept";

    /// <summary>这份映射里到底有没有科室字段。没有就不加条件，否则出来的报表恒为 0 行。</summary>
    private bool HasDeptField(string ent)
    {
        try
        {
            var em = _profile?.Entity(ent);
            return em != null && !string.IsNullOrWhiteSpace(em.Expr(DeptSlotFor(ent)));
        }
        catch { return false; }
    }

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

        var dept = (DeptBox?.Text ?? "").Trim();
        var hasDept = HasDeptField(ent);
        var useDept = dept.Length > 0 && hasDept;

        // 缺科室字段时不要闷声不加条件——人填了科室、数字却没变，还以为是筛选坏了
        if (dept.Length > 0 && !hasDept)
        {
            DeptNote.Text = ent == "report"
                ? "这套映射的报告表里没有「报告科室」字段（院内 ICNRIS_UIS_EXAM_BG 确实没有，科室在检查表上），"
                  + "所以这个条件不会生效。要按科室统计，请把「统计对象」换成「检查记录」。"
                : "这套映射里没有「申请科室」字段，这个条件不会生效。要按科室统计，检查映射里补上科室字段。";
            DeptNote.Visibility = Visibility.Visible;
        }
        else
        {
            DeptNote.Visibility = Visibility.Collapsed;
        }

        var raw = MetricLibrary.Build(ent, dim, chosen, time.Field, useDept ? DeptSlotFor(ent) : null);
        var miss = new List<string>();
        var sql = _profile == null ? raw : SemanticCompiler.Compile(raw, _profile, miss);

        sql = SqlPortable.ToBindStyle(sql, _profile?.Provider ?? _src?.Provider ?? DbProviders.Sqlite);
        _builtSql = sql;

        var warn = miss.Count > 0
            ? "\n\n-- 下面这些字段还没映射，对应列会是空的：" + string.Join("、", miss)
            : "";

        // 演示库的表名（main.Report）和院内库（RISF.ICNRIS_UIS_EXAM_BG）完全是两回事，
        // 这段粘到院内 Oracle 上必然是 ORA-00942，所以先在预览顶上把话说死。
        var demo = IsDemoMap();
        var demoHead = demo
            ? "-- 【演示库】当前映射是演示库（SQLite），表名 main.Report / main.Doctor 院内 Oracle 上不存在，\n"
              + "-- 直接执行会报 ORA-00942（表或视图不存在）。要拿去库里跑，先在上面「用哪份映射」里选院内库那套。\n\n"
            : "";
        var tail = demo
            ? "\n\n-- 要把这段粘到院内库跑，得先换成院内库的映射，表名才会变成 RISF.ICNRIS_UIS_EXAM_BG。"
            : "\n\n-- 这一段带 :date_from / :date_to 是给程序跑的；直接粘到 PL/SQL Developer 会报"
              + "\n-- ORA-01008（并非所有变量都已绑定）。要拿能直接跑的，点右下「复制可执行 SQL」。";

        SqlPreview.Text = demoHead + sql + warn + tail;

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

        // 演示库的表名粘到院内库上一定是 ORA-00942，这一步先拦住，别让人再白跑一趟
        if (IsDemoMap())
        {
            var ok = MessageBox.Show(this,
                "现在选的是演示库（SQLite）的映射，SQL 里的表名是 main.Report、main.Doctor，"
                + "院内 Oracle 上没有这两张表，粘到 PL/SQL 执行会报 ORA-00942（表或视图不存在）。\n\n"
                + "正确做法：先在「用哪份映射」里选院内库那套（比如 #5 医院生产库 · RISF.ICNRIS_UIS_EXAM_BG），"
                + "表名会自己变成 RISF.xxx，再点复制。\n\n"
                + "仍要复制这份演示库的 SQL 吗？",
                "这份 SQL 拿去院内库会报错",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (ok != MessageBoxResult.Yes)
            {
                HintText.Text = "已取消。请在「用哪份映射」里选院内库那套，表名变成 RISF.xxx 后再复制。";
                return;
            }
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["date_from"] = from.ToString("yyyy-MM-dd"),
            ["date_to"] = today.ToString("yyyy-MM-dd")
        };
        var dept = (DeptBox?.Text ?? "").Trim();
        if (dept.Length > 0) values["dept"] = dept;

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

        var dept = (DeptBox?.Text ?? "").Trim();

        var ps = new List<ReportParam>
        {
            new() { Name = "date_from", Label = "开始日期", Type = "date", Default = "-30" },
            new() { Name = "date_to", Label = "结束日期", Type = "date", Default = "today" }
        };
        // 定了科室就把科室写成参数默认值：重新打开这张报表时，
        // 参数条上的科室框会自己填回来，不会悄悄变回"全院"。
        if (dept.Length > 0 && SqlSafety.ExtractParams(_builtSql).Any(n => n.Equals("dept", StringComparison.OrdinalIgnoreCase)))
            ps.Add(new() { Name = "dept", Label = "只看科室", Type = "text", Default = dept });

        Result = new ReportTemplate
        {
            Code = "met-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"),
            Name = name,
            Category = "指标报表",
            Description = "指标：" + string.Join("、", chosen.Select(m => m.Label))
                          + (dim != null ? "；" + dim.Label : "；总计"),
            SqlText = _builtSql,
            Params = ps
        };
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
