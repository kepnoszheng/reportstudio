using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

public partial class MainWindow : Window
{
    private readonly ReportStore _store;
    private readonly MappingStore _mappings;
    private SchemaReader _schema = new();
    private readonly ReportExecutor _exec = new();
    private readonly ReportWebHost _web;

    /// <summary>当前选中的模板/报表，用来保存和套版式。</summary>
    private ReportDef? _current;
    private bool _busy;
    private bool _sqlCollapsed;

    /// <summary>正在为"点开一张报表"而切数据源，那一刻不要清屏。</summary>
    private bool _switchForReport;

    public MainWindow()
    {
        InitializeComponent();

        _store = new ReportStore(AppEnv.Config);
        _mappings = new MappingStore(AppEnv.Config);
        _web = new ReportWebHost(_store, _exec);

        Loaded += async (_, _) => await InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            _store.Init();
            _mappings.Init();

            SourceCombo.ItemsSource = _store.Sources();
            SourceCombo.SelectedIndex = 0;

            // 上次导入的字典一直在本地库里，启动就捡回来。
            // 库连不上、或者只有 SELECT 权限查不到系统视图时，表结构就靠它。
            var dict = _store.Dicts().FirstOrDefault();
            if (dict != null)
            {
                _schema = new FallbackSchemaReader(new SchemaReader(), dict);
                MetaText.Text = $"已带上次导入的字典：{dict.Name}（{dict.Tables.Count} 张表）";
                Status($"字典「{dict.Name}」已在，{dict.Tables.Count} 张表、{dict.Tables.Sum(t => t.Columns.Count)} 个字段，不用再导");
            }
            else
            {
                Status("提示：如果连不上院内库，先「导入数据字典」，用那张 Word 就能填列");
            }

            BuildTemplateCards();

            var src = CurrentSource();
            if (src != null && !_mappings.All().Any(p => p.SourceId == src.Id))
            {
                Status("第一次用这个库，先认一下表结构（只读元数据，不改任何东西）…");
                await EnsureProfileAsync(src, silent: true);
                BuildTemplateCards();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "启动时出错：\n" + ex.Message, "提示");
        }
    }

    private void Status(string text) => StatusText.Text = text.Replace("\n", "  ");

    /// <summary>
    /// 原来的对话气泡去掉了，提示统一走状态栏 + 标题下的说明行。
    /// 保留同名方法，省得几十处调用点全改一遍。
    /// </summary>
    private void AddChat(string who, string text, bool user)
    {
        Status(text);
        if (!user) MetaText.Text = text.Split('\n')[0];
    }

    // ---------------- 模板库 ----------------

    private void BuildTemplateCards()
    {
        TemplateList.Children.Clear();
        var kw = (TplSearch.Text ?? "").Trim();

        // 自己做的排前面：这才是他天天要用的；内置的当参考
        foreach (var d in _store.Reports())
        {
            // 名字、说明、分类都参与搜索——"阳性率""超声"这种词常写在说明里
            if (kw.Length > 0
                && !d.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                && !(d.Description ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase)
                && !(d.Category ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
            TemplateList.Children.Add(Card(d.Name, d.Category,
                string.IsNullOrWhiteSpace(d.Description) ? "自己做的报表" : d.Description,
                "我的", () => ApplySaved(d),
                new (string Text, Action Act)[]
                {
                    ("复制这张，改几个字段", () => OnCloneReport(d)),
                    ("复制成新的一张（原样）", () => OnDuplicate(d)),
                    ("删除这张", () => OnDeleteReport(d))
                }));
        }

        foreach (var t in TemplateLibrary.All())
        {
            if (kw.Length > 0 && !t.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                && !t.Category.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
            TemplateList.Children.Add(Card(t.Name, t.Category, t.Description, "内置",
                () => ApplyTemplate(t),
                new (string Text, Action Act)[] { ("存成我的（冻结成一张固定报表）", () => OnFreeze(t)) }));
        }

        if (TemplateList.Children.Count == 0)
            TemplateList.Children.Add(new TextBlock
            {
                Text = "没有匹配的模板。点「＋ 新建」自己做一张。",
                Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                FontSize = 12,
                Margin = new Thickness(6, 20, 6, 0),
                TextWrapping = TextWrapping.Wrap
            });
    }

    /// <summary>一张模板卡片。整张可点，点一下直接出 SQL 并试运行；右键还有"复制改"。</summary>
    private Button Card(string name, string category, string desc, string kind, Action onClick,
                        IEnumerable<(string Text, Action Act)>? menu = null)
    {
        var head = new Grid();
        head.Children.Add(new TextBlock
        {
            Text = name,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 52, 0)
        });
        head.Children.Add(new Border
        {
            Background = new SolidColorBrush(kind == "内置"
                ? Color.FromRgb(0xEF, 0xF5, 0xFF)
                : Color.FromRgb(0xF0, 0xFD, 0xF4)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = kind == "内置" ? category : "我的",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(kind == "内置"
                    ? Color.FromRgb(0x25, 0x63, 0xEB)
                    : Color.FromRgb(0x16, 0xA3, 0x4A))
            }
        });

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x7A, 0x87, 0x99)),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 34
        });

        var card = new Button
        {
            Style = (Style)FindResource("CardButton"),
            Content = body
        };
        System.Windows.Automation.AutomationProperties.SetName(card, name);
        card.Click += (_, _) => onClick();

        if (menu != null)
        {
            var cm = new ContextMenu();
            foreach (var (text, act) in menu)
            {
                var mi = new MenuItem { Header = text, FontSize = 12 };
                mi.Click += (_, _) => act();
                cm.Items.Add(mi);
            }
            card.ContextMenu = cm;
        }

        return card;
    }

    private void OnTemplateSearch(object sender, TextChangedEventArgs e)
    {
        SearchTip.Visibility = string.IsNullOrEmpty(TplSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        BuildTemplateCards();
    }

    /// <summary>点内置模板：按当前库的映射把 {report.xxx} 编译成真 SQL，立刻试跑。</summary>
    private void ApplyTemplate(ReportTemplate tpl)
    {
        var src = CurrentSource();
        if (src == null) { Status("先加一个数据源"); return; }

        var profile = TopUpFromDict(CurrentProfile(), src);
        var missing = new List<string>();
        var sql = profile == null
            ? "-- 这个库还没有表结构。\n-- 点右上角「识别库结构」，或者「导入数据字典」后再来。"
            : SqlPortable.ToBindStyle(SemanticCompiler.Compile(tpl.SqlText, profile, missing),
                profile.Provider);

        _current = null;
        TitleText.Text = tpl.Name;
        SqlBox.Text = sql;
        if (missing.Count > 0)
            Status($"缺字段：{string.Join("、", missing)}（那几列会是空的，导入字典会自动补）");
        else
            Status($"{tpl.Name} · 表名和列名来自库结构，不是猜的");

        RunCurrent();
    }

    /// <summary>
    /// SQL 里真正用到的表名（去掉 schema 前缀、去掉 CTE 名）。
    /// "表名在这份映射里到底有没有"比看 schema 更准：明细报表那种
    /// FROM ICNRIS_UIS_EXAM_BG 是没前缀的，只能靠表名本身判断。
    /// </summary>
    private static List<string> TablesInSql(string sql)
    {
        var rx = System.Text.RegularExpressions.RegexOptions.IgnoreCase;

        // WITH a AS (...), b AS (...) 里定义的名字，不是真表
        var cte = System.Text.RegularExpressions.Regex
            .Matches(sql, @"(?:\bWITH|,)\s+([A-Za-z_][A-Za-z0-9_$#]*)\s+AS\s*\(", rx)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return System.Text.RegularExpressions.Regex
            .Matches(sql, @"\b(?:FROM|JOIN)\s+([A-Za-z_][A-Za-z0-9_$#.]*)", rx)
            .Select(m => m.Groups[1].Value)
            .Select(t => t.Contains('.') ? t[(t.LastIndexOf('.') + 1)..] : t)
            .Where(t => !cte.Contains(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>这份映射里有没有 SQL 用到的这些表。</summary>
    private static bool TableFits(MappingProfile p, List<string> tables)
    {
        if (tables.Count == 0) return true;
        return tables.All(t =>
        {
            var bare = t.Trim();
            return p.Entities.Any(e =>
            {
                var n = (e.Table ?? "").Trim();
                var q = (e.QualifiedTable ?? "").Trim();
                return n.EndsWith("." + bare, StringComparison.OrdinalIgnoreCase)
                       || n.Equals(bare, StringComparison.OrdinalIgnoreCase)
                       || q.EndsWith("." + bare, StringComparison.OrdinalIgnoreCase)
                       || q.Equals(bare, StringComparison.OrdinalIgnoreCase);
            });
        });
    }

    /// <summary>点"我的报表"：直接用存下来的 SQL。</summary>
    private void ApplySaved(ReportDef d)
    {
        // 报表是建在某一家库上的。现在下拉停在演示库、报表却是院内表，
        // 就会出现"明明做好了、点开说表不存在"。所以先切回它自己的库。
        //
        // 但老版本存报表时源写错过（演示库上做的报表，SQL 却是院内表），
        // 按 SourceId 切过去还是错的。所以再看一眼 SQL 里的表：
        // 这份映射里没有这张表，就找一份有它的映射，跟着那份的源走。
        var tables = TablesInSql(d.SqlText);
        var mine = d.SourceId > 0 ? _mappings.All().FirstOrDefault(p => p.SourceId == d.SourceId) : null;
        var wantId = d.SourceId;
        var repaired = false;

        if (mine != null && !TableFits(mine, tables))
        {
            var alt = _mappings.All().FirstOrDefault(p => p.SourceId != d.SourceId && TableFits(p, tables));
            if (alt != null) { wantId = alt.SourceId; repaired = true; }
        }

        var switchedTo = "";
        if (wantId > 0 && CurrentSource()?.Id != wantId)
        {
            var target = _store.Sources().FirstOrDefault(s => s.Id == wantId);
            if (target != null)
            {
                _switchForReport = true;
                SourceCombo.SelectedItem = target;
                _switchForReport = false;
                switchedTo = target.Name;
            }
        }

        // 报表里定死的文本参数（比如"只看超声科"）要把默认值带回参数条，
        // 否则打开这张报表时科室框是空的，等于悄悄从"超声科"变成"全院"，数字对不上
        _textDefaults.Clear();
        foreach (var p in _store.Params(d))
            if (!string.Equals(p.Type, "date", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(p.Default))
                _textDefaults[p.Name] = p.Default!;

        _current = d;
        TitleText.Text = d.Name;
        SqlBox.Text = d.SqlText;
        Status(repaired && switchedTo.Length > 0
            ? $"{d.Name} · 这张用的是 {string.Join("、", tables)}，原来存的库没有这些表，已切到「{switchedTo}」"
            : switchedTo.Length > 0
                ? $"{d.Name} · 这张建在「{switchedTo}」上，已切过去，SQL 可以直接跑"
                : $"{d.Name} · 这是你做好的报表，SQL 在下面可以改");
        RunCurrent();
    }

    /// <summary>指标报表：不选表、不勾列，只勾"要什么数"和"按什么分"。</summary>
    private void OnNewMetric(object sender, RoutedEventArgs e)
    {
        var src = CurrentSource();
        if (src == null) { Status("先加一个数据源"); return; }

        var win = new MetricWindow(src, TopUpFromDict(CurrentProfile(), src), _mappings.All()) { Owner = this };
        if (win.ShowDialog() != true || win.Result == null) return;
        SaveNew(win.Result, null, win.ResultSourceId);
    }

    private void OnNewTemplate(object sender, RoutedEventArgs e)
    {
        var win = new TemplateEditorWindow(CurrentSource(), CurrentProfile(), _schema);
        if (win.ShowDialog() != true || win.Result == null) return;
        SaveNew(win.Result, win.ResultSpec);
    }

    /// <summary>
    /// 要存进库的参数清单：以 SQL 里真正用到的参数为准，
    /// 但报表里定下的文本默认值（比如「只看超声科」）要留下来——
    /// 否则下回打开这张报表，科室框是空的，等于悄悄从超声科变回全院。
    /// </summary>
    private string BakedParams(ReportTemplate r)
    {
        var ps = BuildParams(r.SqlText);
        foreach (var p in r.Params)
        {
            if (string.Equals(p.Type, "date", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.IsNullOrWhiteSpace(p.Default)) continue;
            var hit = ps.FirstOrDefault(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
            if (hit != null) { hit.Label = p.Label; hit.Default = p.Default; }
        }
        return _store.ParamsJson(ps);
    }

    /// <summary>存成"我的报表"，顺手把它怎么建下来的（列配置）也存一份。</summary>
    private void SaveNew(ReportTemplate r, TemplateEditorWindow.EditorSpec? spec, int sourceId = 0)
    {        var def = new ReportDef
        {
            Code = r.Code,
            Name = r.Name,
            Category = r.Category,
            Description = r.Description,
            SqlText = r.SqlText,
            // 报表记牢自己建在哪个库上：切了库再点它，自动切回去
            SourceId = sourceId > 0 ? sourceId : (CurrentSource()?.Id ?? 0),
            ParamJson = BakedParams(r)
        };
        try
        {
            _store.Save(def);
            var saved = _store.Reports().First(x => x.Name == def.Name);
            if (spec != null) TemplateSpecStore.Save(saved.Id, spec);
            BuildTemplateCards();
            ApplySaved(saved);
            Status("已存进「我的」，下次点左边就能用");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存失败：\n" + ex.Message, "提示");
        }
    }

    /// <summary>
    /// 复制一张改几个字段：把原来的列配置套进向导，只需要改动的那一两列。
    /// 配置文件没了就从 SQL 里反推。
    /// </summary>
    private void OnCloneReport(ReportDef d)
    {
        var spec = TemplateSpecStore.Load(d.Id) ?? TemplateEditorWindow.FromSql(d.SqlText);
        if (spec == null)
        {
            Status($"「{d.Name}」不是用向导建的，反推不出列配置。用「＋ 新建」重做一张更快。");
            return;
        }

        spec.Name = d.Name + " 副本";
        if (string.IsNullOrWhiteSpace(spec.Category)) spec.Category = "我的报表";

        var win = new TemplateEditorWindow(CurrentSource(), CurrentProfile(), _schema);
        win.Preload(spec);
        if (win.ShowDialog() != true || win.Result == null) return;
        SaveNew(win.Result, win.ResultSpec);
    }

    /// <summary>原样复制一张（SQL、参数都不动），只改名。</summary>
    private void OnDuplicate(ReportDef d)
    {
        var spec = TemplateSpecStore.Load(d.Id);
        var copy = new ReportTemplate
        {
            Code = "copy-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"),
            Name = d.Name + " 副本",
            Category = string.IsNullOrWhiteSpace(d.Category) ? "我的报表" : d.Category,
            Description = d.Description,
            SqlText = d.SqlText,
            Params = new List<ReportParam>
            {
                new() { Name = "date_from", Label = "开始日期", Type = "date", Default = "-30" },
                new() { Name = "date_to", Label = "结束日期", Type = "date", Default = "today" }
            }
        };
        if (spec != null) { spec.Name = copy.Name; }
        SaveNew(copy, spec);
    }

    /// <summary>删除自己做的报表：SQL、版式、列配置一起删。内置模板不给删。</summary>
    private void OnDeleteReport(ReportDef d)
    {
        var r = MessageBox.Show(this,
            $"删掉「{d.Name}」？\n\nSQL、版式、列配置一起删，删完找不回来。",
            "删除报表", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (r != MessageBoxResult.OK) return;

        _store.Delete(d.Id);
        TemplateSpecStore.Delete(d.Id);

        // 正在看的就是这张：把结果区一起清掉，别留着一张已经不在的报表的数字
        if (_current != null && _current.Id == d.Id)
        {
            _current = null;
            SqlBox.Clear();
            ResultGrid.ItemsSource = null;
            ResultGrid.Columns.Clear();
            EmptyHint.Visibility = Visibility.Visible;
            ParamBar.Visibility = Visibility.Collapsed;
            _paramGetters.Clear();
            TitleText.Text = "从左边选一个报表模板";
            MetaText.Text = "还没有执行";
        }

        BuildTemplateCards();
        Status($"已删除「{d.Name}」");
    }

    /// <summary>把内置模板编译成这个库的真 SQL，冻结成一张自己的报表。</summary>
    private void OnFreeze(ReportTemplate t)
    {
        var src = CurrentSource();
        if (src == null) { Status("先加一个数据源"); return; }

        var profile = TopUpFromDict(CurrentProfile(), src);
        if (profile == null)
        {
            Status("这个库还没有表结构。先「识别库结构」或「导入数据字典」。");
            return;
        }

        var miss = new List<string>();
        var sql = SqlPortable.ToBindStyle(SemanticCompiler.Compile(t.SqlText, profile, miss), profile.Provider);

        SaveNew(new ReportTemplate
        {
            Code = "frz-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"),
            Name = t.Name + "（我的）",
            Category = "我的报表",
            Description = t.Description,
            SqlText = sql,
            Params = new List<ReportParam>
            {
                new() { Name = "date_from", Label = "开始日期", Type = "date", Default = "-30" },
                new() { Name = "date_to", Label = "结束日期", Type = "date", Default = "today" }
            }
        }, null);
    }

    private void OnToggleSql(object sender, RoutedEventArgs e)
    {
        _sqlCollapsed = !_sqlCollapsed;
        SqlPanel.Visibility = _sqlCollapsed ? Visibility.Collapsed : Visibility.Visible;
        BtnToggleSql.Content = _sqlCollapsed ? "展开" : "收起";
    }

    private DataSourceDef? CurrentSource() => SourceCombo.SelectedItem as DataSourceDef;

    private MappingProfile? CurrentProfile()
    {
        var src = CurrentSource();
        if (src == null) return null;

        // 只认这个库自己的映射。以前这里会给个"随便挑一个"的兜底，
        // 结果在演示库上点报表，SQL 里写的却是院内表（或反过来），报错还查不出原因。
        return _mappings.All().FirstOrDefault(p => p.SourceId == src.Id);
    }

    /// <summary>存着的映射可能是几天前认的，字典改过就落后了。提问前顺手补齐缺的字段。</summary>
    private MappingProfile? TopUpFromDict(MappingProfile? p, DataSourceDef src)
    {
        if (p == null) return null;
        var dict = _schema is FallbackSchemaReader f ? f.Dict : null;
        if (!ProfileRepair.TopUp(p, dict, src)) return p;
        try { _mappings.Save(p); } catch { /* 存不下也不影响本次使用 */ }
        return p;
    }

    // ---------------- 执行 ----------------
    // ---------------- 执行 ----------------

    private void OnRun(object sender, RoutedEventArgs e) => RunCurrent();

    /// <summary>
    /// 复制一份"拿去就能跑"的 SQL：日期换成字面量，参数占位按目标库的写法。
    /// 实施常把 SQL 发给 DBA 或贴进 PL/SQL Developer，原样的 @from 那边不认。
    /// </summary>
    private void OnCopyRunSql(object sender, RoutedEventArgs e)
    {
        var sql = SqlBox.Text ?? "";
        if (sql.Trim().Length == 0) return;

        var src = CurrentSource();
        // 按这份映射的库类型来渲染，不是当前连着的那个：SQL 本来就是照目标库写的
        var provider = _mappings.All().FirstOrDefault(p => p.SourceId == src?.Id)?.Provider
                       ?? src?.Provider ?? DbProviders.Oracle;
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, get) in _paramGetters) values[name] = get();

        var runnable = SqlPortable.ToRunnable(sql, provider, values);
        try
        {
            Clipboard.SetText(runnable);
            AddChat("ReportBox",
                $"已复制一份可执行 SQL（{DbProviders.Label(provider)}）：日期参数换成了字面量，" +
                "粘到 PL/SQL Developer / SSMS 里直接跑就行。\n" +
                "注意：这份日期是写死的，改了区间要重新复制；程序里试运行仍然走参数。", false);
        }
        catch (Exception ex)
        {
            AddChat("ReportBox", "复制到剪贴板失败：" + ex.Message, false);
        }
    }

    private Dictionary<string, string?> _lastRaw = new();

    // ---------------- 参数条：SQL 里有 @from / @to 就自己长出来 ----------------

    private readonly List<(string Name, Func<string?> Get)> _paramGetters = new();
    private string _paramSignature = "";

    /// <summary>报表里存下来的文本参数默认值（科室等），打开报表时喂给参数条。</summary>
    private readonly Dictionary<string, string> _textDefaults = new();
    private DatePicker? _fromPicker;
    private DatePicker? _toPicker;

    private void OnSqlChanged(object sender, TextChangedEventArgs e) => RebuildParams();

    /// <summary>SQL 变了就把参数条重排；参数没变就保留已经选好的日期。</summary>
    private void RebuildParams()
    {
        var defs = BuildParams(SqlBox.Text ?? "");
        var sig = string.Join("|", defs.Select(d => d.Name + ":" + d.Type));
        if (sig == _paramSignature) return;
        _paramSignature = sig;

        _paramGetters.Clear();
        _fromPicker = null;
        _toPicker = null;
        ParamPanel.Children.Clear();

        if (defs.Count == 0)
        {
            ParamBar.Visibility = Visibility.Collapsed;
            return;
        }
        ParamBar.Visibility = Visibility.Visible;

        foreach (var d in defs)
        {
            var box = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 14, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            box.Children.Add(new TextBlock
            {
                Text = d.Label,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            if (d.Type == "date")
            {
                var lower = d.Name.ToLowerInvariant();
                var isEnd = lower.StartsWith("to") || lower.StartsWith("end") || lower.StartsWith("until")
                            || lower.EndsWith("_to") || lower.EndsWith("to") || lower.EndsWith("_end");
                var dp = new DatePicker
                {
                    Width = 132,
                    FontSize = 12,
                    SelectedDate = isEnd ? DateTime.Today : DateTime.Today.AddDays(-30)
                };
                if (isEnd) _toPicker = dp;
                else _fromPicker ??= dp;

                box.Children.Add(dp);
                _paramGetters.Add((d.Name, () => dp.SelectedDate?.ToString("yyyy-MM-dd")));
            }
            else
            {
                var tb = new TextBox
                {
                    Width = 110,
                    FontSize = 12,
                    Padding = new Thickness(6, 4, 6, 4),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE9, 0xF0)),
                    Text = _textDefaults.TryGetValue(d.Name, out var dv)
                        ? dv
                        : (d.Default ?? "")
                };
                box.Children.Add(tb);
                _paramGetters.Add((d.Name, () => tb.Text.Trim().Length == 0 ? null : tb.Text.Trim()));
            }

            ParamPanel.Children.Add(box);
        }

        if (_fromPicker != null && _toPicker != null) ParamPanel.Children.Add(QuickRanges());
    }

    /// <summary>医生最爱点的四个区间，一键填好两个日期框。</summary>
    private FrameworkElement QuickRanges()
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };

        void Add(string text, Func<(DateTime From, DateTime To)> range)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 11,
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE9, 0xF0))
            };
            b.Click += (_, _) =>
            {
                var (from, to) = range();
                if (_fromPicker != null) _fromPicker.SelectedDate = from;
                if (_toPicker != null) _toPicker.SelectedDate = to;
            };
            strip.Children.Add(b);
        }

        var today = DateTime.Today;
        Add("本月", () => (new DateTime(today.Year, today.Month, 1), today));
        Add("上月", () =>
        {
            var f = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
            return (f, f.AddMonths(1).AddDays(-1));
        });
        Add("近7天", () => (today.AddDays(-6), today));
        Add("近30天", () => (today.AddDays(-29), today));
        return strip;
    }

    /// <summary>把参数条上填的值收起来，交给执行器。</summary>
    private void CollectParams()
    {
        _lastRaw = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, get) in _paramGetters)
        {
            var v = get();
            if (!string.IsNullOrWhiteSpace(v)) _lastRaw[name] = v;
        }
    }

    private void RunCurrent()
    {
        var src = CurrentSource();
        var sql = SqlBox.Text.Trim();
        if (src == null) { MetaText.Text = "没有数据源"; return; }
        if (sql.Length == 0) return;

        CollectParams();

        try
        {
            var ps = BuildParams(sql);
            var result = _exec.Execute(src, sql, _lastRaw, ps);

            ResultGrid.Columns.Clear();
            for (int i = 0; i < result.Columns.Count; i++)
            {
                ResultGrid.Columns.Add(new DataGridTextColumn
                {
                    Header = result.Columns[i],
                    Binding = new Binding($"[{i}]"),
                    Width = DataGridLength.Auto
                });
            }
            ResultGrid.ItemsSource = result.Rows;

            EmptyHint.Visibility = result.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (result.Rows.Count == 0) SetEmpty("这段条件下没有数据，试试放宽日期或看参数条");

            MetaText.Text = $"共 {result.Rows.Count} 行 · {result.Columns.Count} 列 · {result.ElapsedMs} ms" +
                            (result.Truncated ? "（已截断）" : "");
            RowInfo.Text = result.Rows.Count > 0 ? "可直接看，也可点右上「在浏览器打开」" : "";
        }
        catch (Exception ex)
        {
            MetaText.Text = "执行失败";
            EmptyHint.Visibility = Visibility.Visible;
            SetEmpty(TranslateError(ex.Message));
            ResultGrid.ItemsSource = null;
            ResultGrid.Columns.Clear();
        }
    }

    /// <summary>空状态区的两行字：第一行说结论，第二行留空。</summary>
    private void SetEmpty(string title)
    {
        EmptyTitle.Text = title;
        EmptySub.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 把 Oracle 的报错翻译成人话。实施看到 "ORA-00904" 只会去问人，
    /// 看到"字典里有这列、库里没有"才知道该点哪个按钮。
    /// </summary>
    private static string TranslateError(string raw)
    {
        var m = System.Text.RegularExpressions.Regex.Match(raw, @"ORA-\d{5}");
        var code = m.Success ? m.Value : "";

        // 最容易搞混的一类：报表是按 Oracle 的表建的，数据源还停在演示库
        if (raw.Contains("no such table", StringComparison.OrdinalIgnoreCase))
            return "当前数据源里没有这张表。\n报表用的是字典里的表名——把右上「数据库」换成院内 Oracle 库再试；" +
                   "如果只是看界面，换成演示库的表新建一张。";
        if (raw.Contains("no such column", StringComparison.OrdinalIgnoreCase))
            return "当前数据源里没有这一列。\n同样是库和报表不对应：换库，或按这个库重新做一张。";

        var hint = code switch
        {
            "ORA-00904" => "某个列名在库里不存在。多半是字典版本比库旧 —— 点右上「识别库结构」重新认一次。",
            "ORA-00942" => "表或视图不存在。检查表名前有没有带 schema 前缀（如 RISF.），或账号有没有这张表的权限。",
            "ORA-01722" => "数字列收到了文字。某个看起来像数字的列其实是字符型，或者传的值不对。",
            "ORA-00936" => "语句里少东西，常见是日期函数写法不对（比如把 SQLite 的 julianday 用到了 Oracle）。",
            "ORA-01745" => "绑定变量名不合法，FROM/TO 这类保留字不能当参数名。用 :date_from / :date_to。",
            "ORA-00923" => "中文别名要加双引号：AS \"报告医生\"。",
            "ORA-00911" => "语句里有非法字符，常见是复制时带进了中文引号或全角逗号。",
            _ => ""
        };
        var head = raw.Split('\n')[0].Trim();
        return string.IsNullOrWhiteSpace(hint) ? head : $"{head}\n{hint}";
    }

    private static List<ReportParam> BuildParams(string sql)
    {
        var list = new List<ReportParam>();
        foreach (var name in SqlSafety.ExtractParams(sql))
        {
            var lower = name.ToLowerInvariant();
            var isDate = lower.Contains("date") || lower.StartsWith("from") || lower.StartsWith("to")
                         || lower.StartsWith("end") || lower.StartsWith("start");
            var isEnd = lower.StartsWith("to") || lower.StartsWith("end")
                        || lower.EndsWith("_to") || lower.EndsWith("_end");
            list.Add(new ReportParam
            {
                Name = name,
                Label = isDate ? (isEnd ? "结束日期" : "开始日期") : name,
                Type = isDate ? "date" : "text",
                Default = isDate ? (isEnd ? "today" : "-30") : null
            });
        }
        return list;
    }

    // ---------------- 保存 / 打开网页 ----------------

    private void OnSaveReport(object sender, RoutedEventArgs e)
    {
        var src = CurrentSource();
        var sql = SqlBox.Text.Trim();
        if (src == null || sql.Length == 0) { MetaText.Text = "先有 SQL"; return; }

        var name = InputDialog.Show(this, "保存为报表", "给这张报表起个名字（医生看的名字）", "我的报表");
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            var code = "rpt-" + DateTime.Now.ToString("yyMMddHHmmss");
            _store.Save(new ReportDef
            {
                Code = code,
                Name = name.Trim(),
                Category = "常用",
                Description = "",
                SourceId = src.Id,
                SqlText = sql,
                ParamJson = _store.ParamsJson(BuildParams(sql)),
                IsPublished = true
            });
            MetaText.Text = $"已保存「{name.Trim()}」，以后「在浏览器打开」的目录里都能看到";
            AddChat("ReportBox", $"已保存报表「{name.Trim()}」。要给别人看，点右上「在浏览器打开」。", false);

            var saved = _store.Get(code);
            if (saved != null && MessageBox.Show(this, "已保存。现在去设计这张表的版式（标题、列、列宽、合计、页眉页脚）？",
                    "版式设计", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                OpenDesign(saved.Id);
            }
        }
        catch (Exception ex)
        {
            MetaText.Text = "保存失败：" + ex.Message;
        }
    }

    private void OnDesign(object sender, RoutedEventArgs e) => OpenDesign(null);

    private void OpenDesign(int? reportId)
    {
        try
        {
            var url = reportId.HasValue ? _web.DesignUrl(reportId.Value) : _web.DesignIndexUrl();
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            MetaText.Text = "版式设计已打开：" + url;
        }
        catch (Exception ex)
        {
            MetaText.Text = "打开失败：" + ex.Message;
            MessageBox.Show(this, "打开版式设计失败：\n" + ex.Message, "提示");
        }
    }

    /// <summary>
    /// 把眼前这个结果发布成网页，返回可直接打开的地址。
    /// 标题优先用这张报表存的名字（医生一看就知道统计啥），SQL 被改过才按内容重新猜。
    /// 参数值也要带上，否则网页会退回默认区间（比如"最近 30 天"），
    /// 程序里看到 10 行、一进浏览器变成 0 行。
    /// </summary>
    private string? BuildShareUrl()
    {
        var src = CurrentSource();
        var sql = SqlBox.Text.Trim();
        if (src == null || sql.Length == 0) return null;

        var title = _current != null && _current.SqlText.Trim() == sql ? _current.Name : GuessTitle(sql);
        var values = _paramGetters.ToDictionary(g => g.Name, g => g.Get());
        return _web.Publish(title, sql, src.Id, BuildParams(sql), "", values);
    }

    private void OnOpenBrowser(object sender, RoutedEventArgs e)
    {
        if (SqlBox.Text.Trim().Length == 0 || CurrentSource() == null) { MetaText.Text = "先有 SQL"; return; }

        try
        {
            var url = BuildShareUrl();
            if (url == null) { MetaText.Text = "先有 SQL"; return; }
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            MetaText.Text = "已在浏览器打开：" + url;
        }
        catch (Exception ex)
        {
            MetaText.Text = "打开失败：" + ex.Message;
            MessageBox.Show(this, "本地网页服务启动失败：\n" + ex.Message +
                                  "\n\n如果是安全软件拦截，允许本程序监听本机端口即可。", "提示");
        }
    }

    /// <summary>复制链接——发给同办公室的人或护士站，他们在自己电脑上打开。</summary>
    private void OnCopyLink(object sender, RoutedEventArgs e)
    {
        if (SqlBox.Text.Trim().Length == 0 || CurrentSource() == null) { MetaText.Text = "先有 SQL"; return; }

        try
        {
            var url = BuildShareUrl();
            if (url == null) { MetaText.Text = "先有 SQL"; return; }

            Clipboard.SetText(url);
            MetaText.Text = "链接已复制：" + url +
                            "\n同一局域网的人都能直接打开；程序关掉服务就停，链接随之失效。";
        }
        catch (Exception ex)
        {
            MetaText.Text = "复制失败：" + ex.Message;
            MessageBox.Show(this, "复制链接失败：\n" + ex.Message, "提示");
        }
    }

    // ---------------- 离线包：这台机器出 SQL，那台机器出报表 ----------------

    /// <summary>把当前 SQL（如果已有版式就一起带上）打包成一个文件，带到内网去执行。</summary>
    private void OnExportPack(object sender, RoutedEventArgs e)
    {
        var sql = SqlBox.Text.Trim();
        if (sql.Length == 0) { MetaText.Text = "先有 SQL 才能打包"; return; }

        var src = CurrentSource();
        var saved = _store.Reports();

        // 一张还是全部：上线一个模块常常十几张一起交
        var scope = MessageBoxResult.No;
        if (saved.Count > 0 && sql.Length > 0)
        {
            scope = MessageBox.Show(this,
                $"导出的范围？\n\n「是」＝ 只导当前这一张\n「否」＝ 已保存的 {saved.Count} 张一起打包成报表集",
                "导出范围", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (scope == MessageBoxResult.Cancel) return;
        }

        var all = scope == MessageBoxResult.No && saved.Count > 0;

        var name = InputDialog.Show(this, all ? "导出报表集" : "导出离线包",
            all ? "报表集名字（内网导入时显示）" : "报表名字（内网导入后就用这个名字）",
            all ? "报表集 " + DateTime.Now.ToString("yyyy-MM-dd") : GuessTitle(sql));
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            var profile = src == null ? null : _mappings.All().FirstOrDefault(p => p.SourceId == src.Id);

            if (all)
            {
                var packs = saved.Select(r => PackService.Build(
                    r.Name, r.SqlText, r.LayoutJson, r.ParamJson, src, _schema, r.Description)).ToList();
                var bundle = PackService.BuildBundle(name.Trim(), packs, profile);

                var dlg0 = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存报表集",
                    FileName = SafeFileName(name.Trim()) + ".rbpack",
                    Filter = "ReportBox 报表包/集 (*.rbpack)|*.rbpack|所有文件 (*.*)|*.*"
                };
                if (dlg0.ShowDialog() != true) return;
                PackService.SaveBundle(bundle, dlg0.FileName);

                var withLayout = packs.Count(p => !string.IsNullOrWhiteSpace(p.LayoutJson));
                AddChat("ReportBox",
                    $"已导出报表集「{name.Trim()}」：{packs.Count} 张报表，涉及 {bundle.TableCount} 张表，" +
                    $"{withLayout} 张带版式。\n" +
                    (profile != null ? $"字段对照「{profile.Name}」也一起打包了。\n" : "") +
                    "拷到内网机器，「导入包」一次全部就位。", false);
                MetaText.Text = "已导出报表集：" + dlg0.FileName;
                return;
            }

            // 单张：同一条 SQL 若已经设计过版式，自动带进去
            var same = saved.FirstOrDefault(r => r.SqlText.Trim() == sql && !string.IsNullOrWhiteSpace(r.LayoutJson));
            var layout = same?.LayoutJson ?? "";
            var paramJson = _store.ParamsJson(BuildParams(sql));

            var pack = PackService.Build(name.Trim(), sql, layout, paramJson, src, _schema,
                same != null ? $"版式取自「{same.Name}」" : "默认版式");
            var bundle1 = PackService.BuildBundle(name.Trim(), new[] { pack }, profile);

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存报表包",
                FileName = SafeFileName(name.Trim()) + ".rbpack",
                Filter = "ReportBox 报表包/集 (*.rbpack)|*.rbpack|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;
            PackService.SaveBundle(bundle1, dlg.FileName);

            var tables = pack.Tables.Count == 0 ? "没认出表名" : string.Join("、", pack.Tables.Select(t => t.Table));
            AddChat("ReportBox",
                $"已导出「{name.Trim()}」。\n依赖的表：{tables}\n" +
                (layout.Length > 0 ? "版式已一起打包。\n" : "没找到对应版式，导入端会用默认版式。\n") +
                "把这个 .rbpack 拷到内网机器，用「导入包」打开，校验过表结构就能跑。", false);
            MetaText.Text = "已导出报表包：" + dlg.FileName;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导出失败：\n" + ex.Message, "提示");
        }
    }

    /// <summary>在内网机器上导入报表包/集：先核对表结构，再落成可执行的报表。</summary>
    private void OnImportPack(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入报表包",
            Filter = "ReportBox 报表包/集 (*.rbpack)|*.rbpack|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var bundle = PackService.LoadAny(dlg.FileName);
            if (bundle.Reports.Count == 0) { MetaText.Text = "包里没有报表"; return; }

            if (PackService.HashOf(bundle) != bundle.Hash)
                AddChat("ReportBox", "提示：这个包导出后被改过（指纹不符），按现在的内容执行。", false);

            var src = CurrentSource();
            var problems = PackService.Verify(bundle, src == null ? null : _schema, src);

            var what = bundle.Reports.Count == 1 ? $"报表「{bundle.Name}」" : $"报表集「{bundle.Name}」（{bundle.Reports.Count} 张）";

            if (problems.Count > 0)
            {
                var msg = $"导入前核对了一下 {what}：\n\n· " + string.Join("\n· ", problems) +
                          "\n\n仍要导入吗？（导入后可以改 SQL 适配）";
                if (MessageBox.Show(this, msg, "表结构对不上", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                    != MessageBoxResult.Yes) return;
            }

            // 包里带了字段对照，而当前库还没识别过，就顺手装上
            var importedProfile = false;
            if (bundle.ProfileJson.Length > 0 && src != null &&
                _mappings.All().All(p => p.SourceId != src.Id))
            {
                if (MessageBox.Show(this,
                        $"包里带了字段对照「{bundle.ProfileName}」，当前数据源还没有。\n装上吗？（省掉重新识别）",
                        "字段对照", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                {
                    var p = System.Text.Json.JsonSerializer.Deserialize<MappingProfile>(bundle.ProfileJson);
                    if (p != null)
                    {
                        p.Id = 0;
                        p.SourceId = src.Id;
                        p.Code = "profile-" + src.Id + "-pack";
                        _mappings.Save(p);
                        importedProfile = true;
                    }
                }
            }

            var stamp = DateTime.Now.ToString("yyMMddHHmmss");
            var i = 0;
            foreach (var rep in bundle.Reports)
            {
                i++;
                _store.Save(new ReportDef
                {
                    Code = "rpt-" + stamp + (i > 1 ? "-" + i : ""),
                    Name = rep.Name,
                    Category = rep.Category,
                    Description = rep.Note,
                    SourceId = src?.Id ?? 0,
                    SqlText = rep.SqlText,
                    ParamJson = rep.ParamJson,
                    LayoutJson = rep.LayoutJson,
                    IsPublished = true
                });
            }

            var first = bundle.Reports[0];
            SqlBox.Text = first.SqlText;

            var sb = new StringBuilder();
            sb.Append($"已导入 {what}。");
            if (importedProfile) sb.Append("字段对照也装上了。");
            sb.Append('\n').Append(problems.Count == 0
                ? "表结构对得上，可以直接跑。"
                : $"有 {problems.Count} 处要留意：{problems[0]}");
            AddChat("ReportBox", sb.ToString(), false);
            MetaText.Text = $"已导入 {bundle.Reports.Count} 张报表";

            if (MessageBox.Show(this, "现在试运行第一张，看看能不能出数？", "试运行",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                RunCurrent();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导入失败：\n" + ex.Message, "提示");
        }
    }

    private static string SafeFileName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Length == 0 ? "report" : s;
    }

    private static string GuessTitle(string sql)
    {
        // 模板第一行注释常写成「标题：指标 / 指标 / 指标」，网页大标题只留前半句，
        // 否则会被 20 字截断成「...：报告数 / 阳性率 /」这种断尾。
        var m = System.Text.RegularExpressions.Regex.Match(sql, @"--\s*(.{2,24})");
        if (!m.Success) return TitleFromAliases(sql);

        var t = m.Groups[1].Value.Trim();
        var colon = t.IndexOf('：');
        if (colon >= 4) t = t[..colon];
        else
        {
            var slash = t.IndexOf(" / ", StringComparison.Ordinal);
            if (slash > 3) t = t[..slash];
        }
        var head = t.Trim().TrimEnd('：', ':', '/', ' ');
        return head.Length >= 2 ? head : TitleFromAliases(sql);
    }

    /// <summary>
    /// 没有注释时，用 SELECT 里的中文列别名反推报表叫什么。
    /// 指标报表的列就是「报告量」「按报告医生」，拼起来正好是「报告量 · 按报告医生」。
    /// 「报表结果」这种写法医生看了不知道统计啥，尽量别落到它。
    /// </summary>
    private static string TitleFromAliases(string sql)
    {
        var rx = System.Text.RegularExpressions.Regex.Matches(sql, "AS\\s*\"([^\"]{2,14})\"");
        var names = rx.Select(x => x.Groups[1].Value.Trim())
                      .Where(n => !n.Contains('(') && !n.Contains(')'))
                      .Distinct()
                      .ToList();
        if (names.Count == 0) return "报表结果";

        // 维度类（按XX、各XX）放后面，指标在前，读起来是「报告量 · 按报告医生」
        var dim = names.FirstOrDefault(n => n.StartsWith("按") || n.StartsWith("各") || n.StartsWith("分"));
        var metrics = names.Where(n => n != dim).Take(3).ToList();
        if (dim == null) return string.Join(" · ", names.Take(3));
        return (metrics.Count > 0 ? string.Join(" · ", metrics) + " · " : "") + dim;
    }

    // ---------------- 库结构 / AI 设置 ----------------

    /// <summary>
    /// 导入医院给的数据字典。不连库也能拿到表结构和中文备注，
    /// 内网拿不到连接权限、或者客户只给文档的时候走这条。
    /// </summary>
    private void OnImportDict(object sender, RoutedEventArgs e)
    {
        var win = new DictWindow(_store) { Owner = this };
        if (win.ShowDialog() != true || win.Created == null) return;

        var d = win.Created;

        // 刚导入的这份立刻接管：后面问需求时，库连不上也能拿到表结构
        _schema = new FallbackSchemaReader(new SchemaReader(), d);

        AddChat("ReportBox",
            $"已导入数据字典「{d.Name}」：{d.Tables.Count} 张表、{d.ColumnCount} 个字段。\n" +
            "里面的中文表名和字段备注会用来认主表和对应字段，不连库也能出 SQL。", false);
        MetaText.Text = $"字典已导入：{d.Tables.Count} 张表";

        var src = CurrentSource();
        if (src == null) return;

        var answer = MessageBox.Show(this,
            "用这份字典把表的对应关系填好吗？\n按中文备注和拼音缩写匹配，几秒钟，不调任何模型。",
            "识别", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;

        _ = RecognizeFromDictAsync(src, d, win.Provider);
    }

    /// <summary>
    /// 不连库，只拿字典填映射。纯规则：拼音缩写 + 中文备注打分，不用模型，结果可预期。
    /// provider 是"这份字典属于哪种库"，生成 SQL 的写法（日期函数、参数占位）全按它来——
    /// 不能按当前选中的数据源，那个经常还是演示库 SQLite。
    /// </summary>
    private async Task RecognizeFromDictAsync(DataSourceDef src, SchemaDict dict, string? provider = null)
    {
        try
        {
            MetaText.Text = "正在按字典填字段…";
            Status("按中文备注和拼音缩写匹配…");

            // 只用来定方言：不连库，Connection 留空
            var dialectSrc = new DataSourceDef
            {
                Id = src.Id,
                Name = src.Name,
                Provider = provider ?? src.Provider,
                ConnectionString = src.ConnectionString
            };

            var reader = new DictSchemaReader(dict.Tables);
            var profile = ProfileGuesser.Guess(dialectSrc, reader, src.Name + " 库结构（字典）", "profile-" + src.Id);

            var old = _mappings.All().FirstOrDefault(p => p.SourceId == src.Id);
            if (old != null)
            {
                profile.Id = old.Id;
                profile.Code = old.Code;
            }
            profile.Provider = dialectSrc.Provider;
            _mappings.Save(profile);

            var mapped = profile.Entities.Where(x => !string.IsNullOrWhiteSpace(x.Table))
                .Select(x => LogicalModel.Get(x.Entity)?.Label + " → " + x.QualifiedTable);
            var count = profile.Progress();

            var sb = new StringBuilder();
            sb.Append("按字典填好了：");
            sb.Append(mapped.Any() ? string.Join("，", mapped) : "（没认出主表）");
            sb.Append($"\n字段对照 {count.Mapped}/{count.Total}。");
            sb.Append($"\nSQL 按 {DbProviders.Label(dialectSrc.Provider)} 写法生成。");

            AddChat("ReportBox", sb.ToString(), false);
            MetaText.Text = $"已按字典填好：{count.Mapped}/{count.Total} 个字段对上";
            BuildTemplateCards();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "用字典识别失败：\n" + ex.Message, "提示");
        }
    }

    private async void OnStructure(object sender, RoutedEventArgs e)
    {
        var src = CurrentSource();
        if (src == null) return;

        if (_mappings.All().Any(p => p.SourceId == src.Id))
        {
            if (MessageBox.Show(this, "这个库已经识别过了，重新识别会覆盖现有字段对照。继续？", "确认",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        }
        await EnsureProfileAsync(src, silent: false);
    }

    private async Task EnsureProfileAsync(DataSourceDef src, bool silent)
    {
        try
        {
            BtnStruct.IsEnabled = false;
            var profile = await Task.Run(() => ProfileGuesser.Guess(src, _schema, src.Name + " 库结构",
                "profile-" + src.Id));

            var old = _mappings.All().FirstOrDefault(p => p.SourceId == src.Id);
            if (old != null)
            {
                profile.Id = old.Id;
                profile.Code = old.Code;
            }
            _mappings.Save(profile);

            var tables = profile.Entities.Where(x => !string.IsNullOrWhiteSpace(x.Table))
                .Select(x => LogicalModel.Get(x.Entity)?.Label + " → " + x.QualifiedTable);
            AddChat("ReportBox", "认出来了：" + string.Join("，", tables) + "。字段已经对上，可以直接提需求了。", false);
        }
        catch (Exception ex)
        {
            if (!silent)
                MessageBox.Show(this, "读库结构失败：\n" + ex.Message +
                                      "\n\n先确认数据源能连上（点「测试连接」）。", "提示");
        }
        finally
        {
            BtnStruct.IsEnabled = true;
        }
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switchForReport) return;   // 为打开某张报表而切的源，交给 ApplySaved 继续

        // 换库时清掉结果，避免看着上一家的数字误判
        ResultGrid.ItemsSource = null;
        ResultGrid.Columns.Clear();
        EmptyHint.Visibility = Visibility.Visible;
        MetaText.Text = "还没有执行";
        TitleText.Text = "从左边选一个报表模板";
        SqlBox.Clear();
        BuildTemplateCards();
    }

    private async void OnAddSource(object sender, RoutedEventArgs e)
    {
        var win = new SourceWindow(_store) { Owner = this };
        if (win.ShowDialog() != true || win.Created == null) return;

        var list = _store.Sources();
        SourceCombo.ItemsSource = list;
        var added = list.FirstOrDefault(s => s.Id == win.Created.Id) ?? list.LastOrDefault();
        if (added != null) SourceCombo.SelectedItem = added;

        AddChat("ReportBox", $"已添加「{added?.Name}」。先认一下它的表结构（只读元数据，不改任何东西）…", false);
        if (added != null) await EnsureProfileAsync(added, silent: false);
    }
}

/// <summary>一个够用的输入框，不值得为它建一个窗口类文件。</summary>
public static class InputDialog
{
    public static string? Show(Window owner, string title, string label, string defaultValue)
    {
        var win = new Window
        {
            Title = title, Width = 420, Height = 190, Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xF8, 0xFB))
        };

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = label, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8),
            Foreground = new SolidColorBrush(Color.FromRgb(0x47, 0x55, 0x69))
        });

        var box = new TextBox { Text = defaultValue, Padding = new Thickness(8, 6, 8, 6) };
        panel.Children.Add(box);

        string? result = null;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = "取消", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button
        {
            Content = "确定", Padding = new Thickness(16, 6, 16, 6),
            Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)),
            Foreground = Brushes.White, BorderThickness = new Thickness(0)
        };
        cancel.Click += (_, _) => win.Close();
        ok.Click += (_, _) => { result = box.Text; win.Close(); };
        bar.Children.Add(cancel);
        bar.Children.Add(ok);
        panel.Children.Add(bar);

        win.Content = panel;
        win.Loaded += (_, _) => box.Focus();
        win.ShowDialog();
        return result;
    }
}