using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace ReportApp;

/// <summary>
/// 从 Word(.docx) / Excel(.xlsx) 里把表格抽成制表符分隔的纯文本，喂给字典解析器。
///
/// 这两个格式其实都是 zip 包着一堆 XML，自己解析就行：一是不用装 Office，
/// 二是实施机器上往往只有 WPS 或者根本没装，走 Office 自动化很容易在客户现场翻车。
/// （老格式 .doc / .xls 是二进制，得另存为新格式。）
/// </summary>
public static class OfficeDictText
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static bool CanRead(string path)
        => path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase);

    public static string Extract(string path)
    {
        if (path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) return ExtractDocx(path);
        if (path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".xlsm", StringComparison.OrdinalIgnoreCase)) return ExtractXlsx(path);
        throw new NotSupportedException("只认 .docx / .xlsx。其它格式请走 DictFileText。");
    }

    // ── Word ──────────────────────────────────────────────────────────────

    public static string ExtractDocx(string path)
    {
        using var zip = new ZipArchive(DictFileText.OpenShared(path), ZipArchiveMode.Read);
        var entry = zip.GetEntry("word/document.xml")
            ?? throw new InvalidOperationException("这个文件里没有 Word 正文，可能不是 .docx。");
        using var st = entry.Open();
        var doc = XDocument.Load(st);
        var body = doc.Root?.Element(W + "body")
            ?? throw new InvalidOperationException("Word 文档结构异常，找不到正文。");

        var sb = new StringBuilder();
        foreach (var node in body.Elements())
        {
            if (node.Name == W + "p") AppendPara(sb, node);
            else if (node.Name == W + "tbl") AppendTable(sb, node);
            else if (node.Name == W + "sdt")
            {
                // 内容控件里套的段落和表格，照样要
                foreach (var inner in node.Descendants())
                {
                    if (inner.Name == W + "p" && inner.Parent?.Name == W + "sdtContent") AppendPara(sb, inner);
                    else if (inner.Name == W + "tbl" && inner.Parent?.Name == W + "sdtContent") AppendTable(sb, inner);
                }
            }
        }
        return sb.ToString();
    }

    private static void AppendPara(StringBuilder sb, XElement p)
    {
        var text = ParaText(p);
        if (text.Length == 0) { sb.AppendLine(); return; }

        // Word 里「逻辑名：放射检查机房表   物理名：ICNRIS_CHECKROOM」这种一行写两组，
        // 按竖线和连续空格拆开，解析器才认得
        text = text.Replace('｜', '\t').Replace('|', '\t');
        text = System.Text.RegularExpressions.Regex.Replace(
            text, @"(?<=[\s\u3000])(逻辑名|物理名|表名|中文表名|表英文名|表中文名)\s*[:：]", "\t$1：");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"[\u3000\s]{2,}", "\t");

        sb.AppendLine(text.Trim());
    }

    private static string ParaText(XElement p)
    {
        var sb = new StringBuilder();
        foreach (var n in p.Descendants())
        {
            if (n.Name == W + "t") sb.Append(n.Value);
            else if (n.Name == W + "tab") sb.Append(' ');
            else if (n.Name == W + "br") sb.Append(' ');
        }
        return sb.ToString().Replace('\u00A0', ' ').Trim();
    }

    private static void AppendTable(StringBuilder sb, XElement tbl)
    {
        foreach (var tr in tbl.Elements(W + "tr"))
        {
            var cells = new List<string>();
            foreach (var tc in tr.Elements(W + "tc"))
            {
                var parts = tc.Elements(W + "p").Select(ParaText).Where(x => x.Length > 0);
                cells.Add(string.Join(" ", parts));
            }
            if (cells.Count == 0) continue;
            sb.AppendLine(string.Join("\t", cells));
        }
        sb.AppendLine();
    }

    // ── Excel ─────────────────────────────────────────────────────────────

    public static string ExtractXlsx(string path)
    {
        using var zip = new ZipArchive(DictFileText.OpenShared(path), ZipArchiveMode.Read);
        var shared = new List<string>();

        var sst = zip.GetEntry("xl/sharedStrings.xml");
        if (sst != null)
        {
            using var st = sst.Open();
            var doc = XDocument.Load(st);
            foreach (var si in doc.Root?.Elements(S + "si") ?? Enumerable.Empty<XElement>())
                shared.Add(string.Concat(si.Descendants(S + "t").Select(t => t.Value)));
        }

        var sheets = zip.Entries
            .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)
                        && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName.Length).ThenBy(e => e.FullName)
            .ToList();

        // 工作表名常常就是表名（「放射报告表」或「ICNRIS_REPORT」），当标题行补进去
        var sheetNames = SheetNames(zip);

        var sb = new StringBuilder();
        for (int si = 0; si < sheets.Count; si++)
        {
            var sheet = sheets[si];
            using var st = sheet.Open();
            var doc = XDocument.Load(st);
            var lines = new List<string>();
            foreach (var row in doc.Descendants(S + "row"))
            {
                var cells = new Dictionary<int, string>();
                int max = -1;
                foreach (var c in row.Elements(S + "c"))
                {
                    var idx = ColIndex((string?)c.Attribute("r") ?? "");
                    if (idx < 0) idx = max + 1;
                    var type = (string?)c.Attribute("t");
                    string v;
                    if (type == "s")
                    {
                        var raw = c.Element(S + "v")?.Value ?? "";
                        v = int.TryParse(raw, out var ssi) && ssi < shared.Count ? shared[ssi] : "";
                    }
                    else if (type == "inlineStr")
                        v = string.Concat(c.Descendants(S + "t").Select(t => t.Value));
                    else
                        v = c.Element(S + "v")?.Value ?? "";

                    cells[idx] = v.Replace('\n', ' ').Trim();
                    if (idx > max) max = idx;
                }
                if (max < 0) continue;

                var line = new string[max + 1];
                for (int i = 0; i <= max; i++) line[i] = cells.GetValueOrDefault(i, "");
                var joined = string.Join("\t", line).TrimEnd('\t');
                if (joined.Trim().Length > 0) lines.Add(joined);
            }

            if (lines.Count == 0) { sb.AppendLine(); continue; }

            var name = si < sheetNames.Count ? sheetNames[si] : "";
            if (name.Length > 0 && name != "Sheet1") sb.AppendLine(name);
            foreach (var l in lines) sb.AppendLine(l);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>按工作簿里的顺序取工作表名。</summary>
    private static List<string> SheetNames(ZipArchive zip)
    {
        var list = new List<string>();
        try
        {
            var e = zip.GetEntry("xl/workbook.xml");
            if (e == null) return list;
            using var st = e.Open();
            var doc = XDocument.Load(st);
            foreach (var s in doc.Descendants(S + "sheet"))
            {
                var n = (string?)s.Attribute("name");
                if (!string.IsNullOrWhiteSpace(n)) list.Add(n);
            }
        }
        catch { }
        return list;
    }

    /// <summary>把 "B7" 这种单元格坐标换算成列下标。</summary>
    private static int ColIndex(string reference)
    {
        int n = 0, seen = 0;
        foreach (var ch in reference)
        {
            if (ch >= 'A' && ch <= 'Z') { n = n * 26 + (ch - 'A' + 1); seen++; }
            else break;
        }
        return seen == 0 ? -1 : n - 1;
    }
}
