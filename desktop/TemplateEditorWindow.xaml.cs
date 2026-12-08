using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 新建报表：选一张表，勾几列，标一下"分组/求和/平均"，SQL 自动拼出来。
/// 实施不用写任何一个字符的 SQL，也不用记函数名。
/// </summary>
public partial class TemplateEditorWindow : Window
{
    private readonly DataSourceDef? _src;
    private readonly MappingProfile? _profile;
    private readonly SchemaReader _schema;

    private List<ColRow> _all = new();
    private bool _loading;

    /// <summary>保存后的模板，交给主窗口存成"我的报表"。</summary>
    public ReportTemplate? Result { get; private set; }

    /// <summary>
    /// 建这张报表时的"配置"（哪张表、勾了哪些列、每列什么用法）。
    /// 存下来是为了以后能「复制这张，改几个字段」，不用重新勾一遍。
    /// </summary>
    public EditorSpec? ResultSpec { get; private set; }

    private EditorSpec? _pending;

    /// <summary>打开时就带着上次的配置，用于"复制一张改改"。</summary>
    public void Preload(EditorSpec spec) => _pending = spec;

    public class EditorSpec
    {
        public string Table { get; set; } = "";
        public string Prefix { get; set; } = "";
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public string Description { get; set; } = "";
        public bool DateRange { get; set; } = true;
        public List<SpecCol> Cols { get; set; } = new();
    }

    public class SpecCol
    {
        public string Name { get; set; } = "";
        public string Use { get; set; } = "不使用";
        public bool On { get; set; }
    }

    public TemplateEditorWindow(DataSourceDef? src, MappingProfile? profile, SchemaReader schema)
    {
        InitializeComponent();
        _src = src;
        _profile = profile;
        _schema = schema;
        Loaded += (_, _) => LoadTables();
    }

    private record TablePick(string Table, string Comment, string Display);

    /// <summary>一张表里的一列，以及它在这张报表里怎么用。</summary>
    public class ColRow
    {
        public string Name { get; set; } = "";
        public string Comment { get; set; } = "";
        public bool On { get; set; }
        public string Use { get; set; } = "不使用";

        public List<string> Uses { get; } = new()
        {
            "不使用", "明细", "分组", "时间范围", "计数", "求和", "平均", "最大", "最小"
        };
    }

    // ---------------- 加载 --------------

    private void LoadTables()
    {
        try
        {
            var dict = (_schema as FallbackSchemaReader)?.Dict;
            List<TablePick> picks;

            if (dict != null && dict.Tables.Count > 0)
            {
                picks = dict.Tables
                    .Select(t => new TablePick(t.Name, t.Comment,
                        string.IsNullOrWhiteSpace(t.Comment) ? t.Name : $"{t.Comment}（{t.Name}）"))
                    .ToList();
                HintText.Text = $"表名和备注来自字典「{dict.Name}」，{picks.Count} 张表。选一张，勾几列就行。";
            }
            else if (_src != null)
            {
                picks = _schema.Tables(_src)
                    .Select(t => new TablePick(t.Name, "", t.Name)).ToList();
                HintText.Text = $"表来自当前库，共 {picks.Count} 张。勾几列就行。";
            }
            else
            {
                HintText.Text = "还没有可用的表。先「识别库结构」或「导入数据字典」，再来建报表。";
                BtnSave.IsEnabled = false;
                return;
            }

            // 这套库已经认出了"报告表 / 检查表"，把那两张提到最前面并默认选中。
            // 注意：映射可能还停在别的库（main.Report），所以再按字典备注兜一层，
            // "超声报告添加项"这种表名字也带"报告"，光按名字排会选错。
            var hot = _profile?.Entities
                .Where(e => !string.IsNullOrWhiteSpace(e.Table))
                .Select(e => e.Table).ToList() ?? new List<string>();

            var rpt = picks.FirstOrDefault(p => p.Comment.EndsWith("报告表"));
            var exam = picks.FirstOrDefault(p => p.Comment.EndsWith("检查表"));
            if (rpt != null) hot.Add(rpt.Table);
            if (exam != null) hot.Add(exam.Table);

            var hotPicks = picks.Where(p => hot.Any(h => h.Equals(p.Table, StringComparison.OrdinalIgnoreCase))).ToList();
            if (hotPicks.Count > 0)
                picks = hotPicks.Concat(picks.Except(hotPicks)).ToList();

            TableCombo.ItemsSource = picks;

            var best = (rpt != null ? picks.First(p => p.Table == rpt.Table) : null)
                       ?? hotPicks.FirstOrDefault()
                       ?? exam
                       ?? picks.FirstOrDefault();
            if (best != null) TableCombo.SelectedItem = best;
            ApplyPendingIfSame();
        }
        catch (Exception ex)
        {
            HintText.Text = "读表失败：" + ex.Message;
        }
    }

    private void OnTableChanged(object sender, SelectionChangedEventArgs e)
    {
        var pick = TableCombo.SelectedItem as TablePick;
        if (pick == null) return;

        try
        {
            var dict = (_schema as FallbackSchemaReader)?.Dict;
            var dt = dict?.Tables.FirstOrDefault(t =>
                t.Name.Equals(pick.Table, StringComparison.OrdinalIgnoreCase));

            List<ColRow> rows;
            if (dt != null && dt.Columns.Count > 0)
            {
                rows = dt.Columns.Select(c => new ColRow { Name = c.Name, Comment = c.Comment }).ToList();
            }
            else if (_src != null)
            {
                rows = _schema.Columns(_src, pick.Table)
                    .Select(c => new ColRow { Name = c, Comment = "" }).ToList();
            }
            else
            {
                rows = new List<ColRow>();
            }

            // 免去第一件事：把最常用的那个时间列勾成"时间范围"。
            // 只勾一个 —— 把三个时间列全勾上，出来的明细里有三列时间，没意义。
            var timeRow = PickTimeColumn(rows);
            if (timeRow != null)
            {
                timeRow.On = true;
                timeRow.Use = "时间范围";
            }

            _all = rows;
            if (NameBox.Text.Trim().Length == 0)
                NameBox.Text = string.IsNullOrWhiteSpace(pick.Comment) ? pick.Table : pick.Comment;

            // 映射里带了 schema 前缀（RISF.）就自动填上，省得用户执行时报表不存在
            var q = QualifyTable(pick.Table);
            var dot = q.LastIndexOf('.');
            PrefixBox.Text = dot > 0 ? q[..(dot + 1)] : "";

            // 复制来的配置优先，别再按"默认勾一个时间列"盖掉
            if (ApplyPendingIfSame()) return;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            HintText.Text = "读列失败：" + ex.Message;
        }
    }

    private void OnColFilter(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (ColGrid == null || ColCountText == null) return;
        var kw = (ColFilter.Text ?? "").Trim();
        _loading = true;
        var shown = kw.Length == 0
            ? _all
            : _all.Where(r => r.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                              || r.Comment.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();

        // 勾选/用法的改动是直接改对象字段，DataGrid 不会自己刷新；
        // 同一个 List 实例再赋一次也等于没赋（WPF 比引用），所以先置空。
        ColGrid.ItemsSource = null;
        ColGrid.ItemsSource = shown;
        ColCountText.Text = $"已勾 {_all.Count(r => r.On)} / {_all.Count} 列";
        _loading = false;
        BuildSql();
    }

    private void OnColChangedAny(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ColGrid.CommitEdit();
        ColCountText.Text = $"已勾 {_all.Count(r => r.On)} / {_all.Count} 列";
        BuildSql();
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        // XAML 解析时 IsChecked=True 也会触发一次，那会儿 SqlPreview 还没建出来
        if (!IsLoaded) return;
        BuildSql();
    }

    // ---------------- 省事的两个按钮 --------------

    /// <summary>一个时间列都不挑，按"报告时间 → 检查时间 → 任何时间"的顺序挑一个。</summary>
    private static ColRow? PickTimeColumn(List<ColRow> rows) =>
        rows.FirstOrDefault(r => r.Comment == "报告时间")
        ?? rows.FirstOrDefault(r => r.Comment.Contains("检查时间"))
        ?? rows.FirstOrDefault(r => r.Comment.Contains("时间") || r.Comment.Contains("日期"));

    /// <summary>
    /// 「整表出明细」：不勾了，全部字段按明细出，报告时间当范围。
    /// 大部分实施要的就是这个——把表里的数据拉出来给科主任看。
    /// </summary>
    private void OnAllDetail(object sender, RoutedEventArgs e)
    {
        if (_all.Count == 0) return;

        var timeRow = PickTimeColumn(_all);
        foreach (var r in _all)
        {
            // 主键、内部 id 出在明细里没人看，还占一列
            var skip = r.Name.Equals("IID", StringComparison.OrdinalIgnoreCase)
                       || r.Comment.Contains("主键")
                       || r.Comment.Contains("内码");
            r.On = !skip;
            r.Use = skip ? "不使用" : "明细";
        }

        if (timeRow != null)
        {
            timeRow.On = true;
            timeRow.Use = "时间范围";
        }

        DateRangeCheck.IsChecked = true;

        var pick = TableCombo.SelectedItem as TablePick;
        if (pick != null)
            NameBox.Text = (string.IsNullOrWhiteSpace(pick.Comment) ? pick.Table : pick.Comment) + "明细";

        ApplyFilter();
        HintText.Text = $"整表明细：{_all.Count(r => r.On)} 列全出，按「{(timeRow?.Comment.Length > 0 ? timeRow!.Comment : timeRow?.Name ?? "")}」卡范围。要删哪列直接取消勾。";
    }

    private void OnClearAll(object sender, RoutedEventArgs e)
    {
        foreach (var r in _all)
        {
            r.On = false;
            r.Use = "不使用";
        }
        ApplyFilter();
    }

    // ---------------- 复制一张改改 --------------

    /// <summary>把上次的列配置套回来。表对不上就先切表；目标表不在这套库里就放弃。</summary>
    private bool ApplyPendingIfSame()
    {
        if (_pending == null) return false;
        var pick = TableCombo.SelectedItem as TablePick;
        if (pick == null) return false;

        var spec = _pending;
        _pending = null;

        if (!pick.Table.Equals(spec.Table, StringComparison.OrdinalIgnoreCase))
        {
            var items = TableCombo.ItemsSource as IEnumerable<TablePick>;
            var target = items?.FirstOrDefault(p =>
                p.Table.Equals(spec.Table, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                HintText.Text = $"这张报表建在「{spec.Table}」上，当前库里没有这张表（换库了？）。列得重新勾。";
                ApplyFilter();
                return true;
            }
            _pending = spec;
            TableCombo.SelectedItem = target;   // 切过去会再进一次本方法
            return true;
        }

        if (spec.Name.Length > 0) NameBox.Text = spec.Name;
        if (spec.Category.Length > 0) CategoryBox.Text = spec.Category;
        if (spec.Description.Length > 0) DescBox.Text = spec.Description;
        if (spec.Prefix.Length > 0) PrefixBox.Text = spec.Prefix;
        DateRangeCheck.IsChecked = spec.DateRange;

        var byName = spec.Cols.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var r in _all)
        {
            var c = byName.GetValueOrDefault(r.Name);
            if (c == null) { r.On = false; r.Use = "不使用"; continue; }
            r.On = c.On;
            r.Use = c.Use;
        }

        ApplyFilter();
        HintText.Text = $"这是复制来的配置：{_all.Count(x => x.On)} 列已勾好，改完存成一张新的就行。";
        return true;
    }

    /// <summary>从已经存下的 SQL 反推列配置（老报表没有配置文件时兜底）。</summary>
    public static EditorSpec? FromSql(string sql)
    {
        var fm = Regex.Match(sql, @"\bFROM\s+([\w\.]+)\s+t\b", RegexOptions.IgnoreCase);
        if (!fm.Success) return null;

        var full = fm.Groups[1].Value;
        var dot = full.LastIndexOf('.');
        var spec = new EditorSpec
        {
            Table = dot >= 0 ? full[(dot + 1)..] : full,
            Prefix = dot >= 0 ? full[..(dot + 1)] : ""
        };

        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gm = Regex.Match(sql, @"\bGROUP\s+BY\s+([^\n\r]+)", RegexOptions.IgnoreCase);
        if (gm.Success)
            foreach (Match c in Regex.Matches(gm.Groups[1].Value, @"t\.(\w+)"))
                groups.Add(c.Groups[1].Value);

        var wm = Regex.Match(sql, @"\bWHERE\s+t\.(\w+)\s*>=", RegexOptions.IgnoreCase);
        var timeCol = wm.Success ? wm.Groups[1].Value : "";

        foreach (Match c in Regex.Matches(sql, @"t\.(\w+)\s+AS\s+""([^""]+)"""))
        {
            var col = c.Groups[1].Value;
            var use = groups.Contains(col) ? "分组"
                : col.Equals(timeCol, StringComparison.OrdinalIgnoreCase) ? "时间范围"
                : "明细";
            spec.Cols.Add(new SpecCol { Name = col, Use = use, On = true });
        }

        spec.DateRange = timeCol.Length > 0;
        return spec.Cols.Count > 0 ? spec : null;
    }

    // ---------------- 拼 SQL --------------

    private static string Alias(string comment, string col)
    {
        var a = (comment ?? "").Trim();
        if (a.Length == 0) return col;
        // 备注里常带括号解释，做列头时去掉
        var i = a.IndexOfAny(new[] { '（', '(' });
        if (i > 0) a = a[..i];
        return a.Replace("\"", "").Trim();
    }

    private void BuildSql()
    {
        if (SqlPreview == null || TableCombo == null) return;
        var pick = TableCombo.SelectedItem as TablePick;
        if (pick == null) { SqlPreview.Text = ""; return; }

        var rows = _all.Where(r => r.On && r.Use != "不使用").ToList();
        if (rows.Count == 0)
        {
            SqlPreview.Text = "-- 还没勾选任何列\n-- 在左边勾上要出的列，并选“分组 / 求和 / 平均”";
            WarnText.Visibility = Visibility.Collapsed;
            return;
        }

        var sel = new List<string>();
        var group = new List<string>();
        string? timeCol = null;

        foreach (var r in rows)
        {
            var alias = Alias(r.Comment, r.Name);
            switch (r.Use)
            {
                case "分组":
                    sel.Add($"    t.{r.Name} AS \"{alias}\"");
                    group.Add($"t.{r.Name}");
                    break;
                case "时间范围":
                    timeCol = r.Name;
                    sel.Add($"    t.{r.Name} AS \"{alias}\"");
                    break;
                case "计数":
                    sel.Add($"    COUNT(*) AS \"{alias}\"");
                    break;
                case "求和":
                    sel.Add($"    SUM(t.{r.Name}) AS \"{alias}\"");
                    break;
                case "平均":
                    sel.Add($"    ROUND(AVG(t.{r.Name}), 1) AS \"{alias}\"");
                    break;
                case "最大":
                    sel.Add($"    MAX(t.{r.Name}) AS \"{alias}\"");
                    break;
                case "最小":
                    sel.Add($"    MIN(t.{r.Name}) AS \"{alias}\"");
                    break;
                default:
                    sel.Add($"    t.{r.Name} AS \"{alias}\"");
                    break;
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("SELECT");
        sb.AppendLine(string.Join(",\n", sel));

        var prefix = (PrefixBox.Text ?? "").Trim();
        if (prefix.Length > 0 && !prefix.EndsWith(".")) prefix += ".";
        sb.AppendLine($"FROM {prefix}{QualifyTable(pick.Table)} t");

        if (DateRangeCheck.IsChecked == true && timeCol != null)
            sb.AppendLine($"WHERE t.{timeCol} >= @date_from AND t.{timeCol} <= @date_to");

        if (group.Count > 0)
        {
            sb.AppendLine("GROUP BY " + string.Join(", ", group));
            sb.AppendLine("ORDER BY 1 DESC");
        }

        SqlPreview.Text = sb.ToString().TrimEnd();

        // 有聚合却没有分组 —— 出来只有一行合计，提前说清
        var hasAgg = rows.Any(r => r.Use is "计数" or "求和" or "平均" or "最大" or "最小");
        WarnText.Visibility = hasAgg && group.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WarnText.Text = "有计数/求和/平均，但没勾“分组”列：结果只会有一行总计。要按医生、按科室分组，把那列也勾上并选“分组”。";
    }

    /// <summary>映射里有 schema 前缀（RISF.）就带上，Oracle 里不带可能找不到表。</summary>
    private string QualifyTable(string table)
    {
        var em = _profile?.Entities.FirstOrDefault(x =>
            x.Table.Equals(table, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(em?.QualifiedTable) ? table : em!.QualifiedTable;
    }

    // ---------------- 保存 --------------

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0) { MessageBox.Show(this, "给报表起个名字。", "提示"); return; }

        var sql = SqlPreview.Text.Trim();
        if (sql.Length == 0 || sql.StartsWith("--"))
        {
            MessageBox.Show(this, "先在左边勾上要出的列。", "提示");
            return;
        }

        ResultSpec = new EditorSpec
        {
            Table = (TableCombo.SelectedItem as TablePick)?.Table ?? "",
            Prefix = (PrefixBox.Text ?? "").Trim(),
            Name = name,
            Category = CategoryBox.Text.Trim(),
            Description = DescBox.Text.Trim(),
            DateRange = DateRangeCheck.IsChecked == true,
            Cols = _all.Select(r => new SpecCol { Name = r.Name, Use = r.Use, On = r.On }).ToList()
        };

        Result = new ReportTemplate
        {
            Code = "user-" + DateTime.Now.ToString("yyyyMMddHHmmssfff"),
            Name = name,
            Category = string.IsNullOrWhiteSpace(CategoryBox.Text) ? "我的报表" : CategoryBox.Text.Trim(),
            Description = DescBox.Text.Trim(),
            SqlText = sql,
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
