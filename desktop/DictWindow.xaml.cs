using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 导入《数据字典》的窗口：粘文本或选 CSV/TXT，解析后先预览，确认再入库。
/// 字典里带中文逻辑名和字段备注，比连库扫元数据还准。
/// </summary>
public partial class DictWindow : Window
{
    private readonly ReportStore _store;
    private List<DictTable> _tables = new();
    private System.Windows.Data.ListCollectionView? _view;

    /// <summary>导入成功后的字典，给调用方拿去做后续（猜映射、喂模型）。</summary>
    public SchemaDict? Created { get; private set; }

    /// <summary>这份字典对应的数据库类型。生成 SQL 的写法（日期函数、参数占位）按它来。</summary>
    public string Provider { get; private set; } = DbProviders.Oracle;

    public DictWindow(ReportStore store)
    {
        InitializeComponent();
        _store = store;
        NameBox.Text = "数据字典 " + DateTime.Now.ToString("yyyy-MM-dd");

        // 医院 RIS/超声/PACS 基本都是 Oracle，默认它就少点一次
        var items = new (string Code, string Label)[]
        {
            (DbProviders.Oracle, "Oracle"),
            (DbProviders.SqlServer, "SQL Server"),
            (DbProviders.MySql, "MySQL"),
            (DbProviders.PostgreSql, "PostgreSQL"),
            (DbProviders.Sqlite, "SQLite")
        };
        foreach (var (code, label) in items) ProviderBox.Items.Add(label);
        ProviderBox.SelectedIndex = 0;
        ProviderBox.SelectionChanged += (_, _) =>
        {
            var i = ProviderBox.SelectedIndex;
            if (i >= 0) Provider = items[i].Code;
        };
    }

    /// <summary>参与识别的表数 / 总表数。</summary>
    private (int On, int All) Selected()
    {
        var all = _tables.Count;
        var on = _tables.Count(t => t.Enabled);
        return (on, all);
    }

    private void OnTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_tables.Count > 0) return;
        PreviewHint.Text = SourceBox.Text.Trim().Length == 0
            ? "解析结果会显示在这里"
            : "文本已就绪，点右上「解析」";
    }

    private void OnOpenFile(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择数据字典文件",
            Filter = "数据字典 (*.docx;*.doc;*.xlsx;*.xls;*.txt;*.csv;*.rtf;*.htm;*.html)|" +
                     "*.docx;*.doc;*.xlsx;*.xls;*.txt;*.csv;*.rtf;*.htm;*.html|" +
                     "Word 文档 (*.docx;*.doc)|*.docx;*.doc|Excel 工作簿 (*.xlsx;*.xls)|*.xlsx;*.xls|" +
                     "文本 / CSV (*.txt;*.csv)|*.txt;*.csv|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
            var isPlainText = ext is ".txt" or ".csv";

            if (!isPlainText)
            {
                // 扩展名不可信：医院给的 .doc 常常其实是 HTML 或 RTF，按文件头判断
                var text = DictFileText.Extract(dlg.FileName, out var kindLabel);
                if (string.IsNullOrWhiteSpace(text))
                    throw new InvalidOperationException($"这个文件里没找到表格（识别为：{kindLabel}）。如果字典是图片或扫描件，得先转成文字。");

                SourceBox.Text = text;
                ShowResult(DictParser.ParseDetailed(text));
                NameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
                return;
            }

            var raw = DictFileText.ReadTextSmart(dlg.FileName);
            var isCsv = ext == ".csv";
            SourceBox.Text = isCsv ? "(CSV 文件，直接点解析)" : raw;
            if (isCsv) ShowResult(DictParser.ParseCsvDetailed(raw));
            if (string.IsNullOrWhiteSpace(NameBox.Text) || NameBox.Text.StartsWith("数据字典 "))
                NameBox.Text = Path.GetFileNameWithoutExtension(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "读文件失败：\n" + ex.Message, "提示");
        }
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        SourceBox.Clear();
        _tables = new List<DictTable>();
        _lastWarnings = new List<string>();
        _view = null;
        TableGrid.ItemsSource = null;
        PreviewHint.Text = "解析结果会显示在这里";
        BtnImport.IsEnabled = false;
    }

    private void OnParse(object sender, RoutedEventArgs e)
    {
        try
        {
            var text = SourceBox.Text;
            // 从 Excel 粘过来常常是逗号分隔，两种都试一遍，取认出字段多的那种
            var byTab = DictParser.ParseDetailed(text);
            var byCsv = text.Contains(',') && !text.Contains('\t')
                ? DictParser.ParseCsvDetailed(text)
                : null;
            var best = byCsv != null && byCsv.ColumnCount > byTab.ColumnCount ? byCsv : byTab;
            ShowResult(best);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "解析失败：\n" + ex.Message, "提示");
        }
    }

    private void ShowResult(DictParseResult res)
    {
        _tables = res.Tables;
        _lastWarnings = res.Warnings;
        _cellPerLine = res.CellPerLine;

        _view = (System.Windows.Data.ListCollectionView)
            System.Windows.Data.CollectionViewSource.GetDefaultView(_tables);
        _view.Filter = FilterTable;
        TableGrid.ItemsSource = _view;

        // 表多的时候先只勾前 40 张？不——默认全勾，但把"太多就勾掉"的提示摆在明面上
        RefreshSummary(res.Tables.Count == 0);
    }

    private List<string> _lastWarnings = new();
    private bool _cellPerLine;

    private bool FilterTable(object o)
    {
        var q = FilterBox?.Text?.Trim() ?? "";
        if (q.Length == 0 || o is not DictTable t) return true;
        return t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
               || t.Comment.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshSummary(bool empty = false)
    {
        if (empty)
        {
            PreviewHint.Text = _lastWarnings.Count > 0 ? string.Join("\n", _lastWarnings) : "没解析出表。";
            BtnImport.IsEnabled = false;
            return;
        }

        var (on, all) = Selected();
        var sb = new StringBuilder();
        sb.Append($"{all} 张表、{_tables.Sum(t => t.Columns.Count)} 个字段；");
        sb.Append(on == all ? "全部参与识别" : $"参与识别 {on} 张");
        if (_cellPerLine) sb.Append("\n（读到的是「每格一行」的粘贴结果，已按内容拼回）");

        var noComment = _tables.Count(t => t.Columns.All(c => c.Comment.Length == 0));
        if (noComment > 0) sb.Append($"\n注意：{noComment} 张表没有字段备注，识别会差一些。");
        foreach (var w in _lastWarnings.Take(4)) sb.Append("\n⚠ ").Append(w);

        PreviewHint.Text = sb.ToString();
        BtnImport.IsEnabled = on > 0;
    }

    private void OnToggleTable(object sender, RoutedEventArgs e) => RefreshSummary();

    private void OnCheckAll(object sender, RoutedEventArgs e)
    {
        foreach (var t in _visible()) t.Enabled = true;
        _view?.Refresh();
        RefreshSummary();
    }

    private void OnCheckNone(object sender, RoutedEventArgs e)
    {
        foreach (var t in _visible()) t.Enabled = false;
        _view?.Refresh();
        RefreshSummary();
    }

    /// <summary>搜索框里筛出来的那些（没搜就是全部）。</summary>
    private List<DictTable> _visible() => _tables.Where(t => FilterTable(t)).ToList();

    private void OnFilterChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        _view?.Refresh();
        if (_tables.Count > 0) RefreshSummary();
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (_tables.Count == 0) return;

        var (on, all) = Selected();
        if (on == 0)
        {
            MessageBox.Show(this, "一张表都没勾，识别时没有可用的表结构。至少勾上检查表和报告表。", "提示");
            return;
        }
        if (on < all && MessageBox.Show(this,
                $"只把 {on} 张表拿去识别，其余 {all - on} 张只留着备查。继续？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            var name = NameBox.Text.Trim();
            if (name.Length == 0) name = "数据字典";

            var dict = _store.SaveDict(new SchemaDict
            {
                Name = name,
                Source = SourceBox.Text.Length > 200 ? "粘贴导入" : "手工粘贴",
                Tables = _tables
            });

            Created = dict;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "导入失败：\n" + ex.Message, "提示");
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    /// <summary>中文 Windows 上 Word 存出来的 txt 常是 GBK，UTF-8 解析失败就换一种。</summary>
    private static string ReadTextSmart(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding("GB18030").GetString(bytes);
            }
            catch
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }
    }
}
