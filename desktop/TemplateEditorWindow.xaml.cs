using System.Text;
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
            var timeRow = rows.FirstOrDefault(r => r.Comment == "报告时间")
                          ?? rows.FirstOrDefault(r => r.Comment.Contains("检查时间"))
                          ?? rows.FirstOrDefault(r => r.Comment.Contains("时间") || r.Comment.Contains("日期"));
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

        Result = new ReportTemplate
        {
            Code = "user-" + DateTime.Now.ToString("yyyyMMddHHmmss"),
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
