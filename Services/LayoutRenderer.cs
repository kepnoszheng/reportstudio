using System.Globalization;
using System.Net;
using System.Text;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 版式渲染：把"结果集 + 版式模板"画成可打印的 HTML。
/// 取数那套完全不动，这里只认 ReportResult 的列名和行数据。
/// 输出被三处复用：网页查看、打印/PDF、以后接 Excel。
/// </summary>
public static class LayoutRenderer
{
    public const string Css = """
        .rb-sheet { background:#fff; color:#111827; font-family:"Microsoft YaHei","Segoe UI",sans-serif;
                    font-size:12.5px; box-sizing:border-box; }
        .rb-sheet.p { width:794px; padding:38px 42px; margin:0 auto; box-shadow:0 1px 3px rgba(15,23,42,.08); }
        .rb-sheet.l { width:1123px; padding:34px 40px; margin:0 auto; box-shadow:0 1px 3px rgba(15,23,42,.08); }
        /* 报表块跟着内容走，不铺满整屏（两列铺满会变成各占 50%，数字被甩到角上）。
           用 inline-block 收缩宽度、父级居中——这套写法 IE11 也认，fit-content 它不认。 */
        .rb-sheet.flat { display:inline-block; vertical-align:top; width:auto; max-width:100%; padding:0;
                         margin:0; box-shadow:none; text-align:center; }
        .rb-head { position:relative; margin-bottom:14px; text-align:center; }
        .rb-title { font-size:19px; font-weight:700; letter-spacing:.5px; }
        .rb-sub { font-size:11.5px; color:#6B7280; margin-top:6px; }
        .rb-right { font-size:11px; color:#6B7280; }
        .rb-sheet:not(.flat) .rb-right { position:absolute; right:0; top:2px; }
        .rb-sheet.flat .rb-right { margin-bottom:6px; }
        table.rb { width:100%; border-collapse:collapse; font-size:12px; table-layout:fixed; }
        /* 网页里不硬拉满整屏：两列（维度 + 数字）拉满会变成各占 50%，
           数字又靠右对齐，看上去像被甩到最右边。改成按内容走，最少 560px。 */
        .rb-sheet.flat table.rb { width:auto; min-width:560px; max-width:100%; table-layout:auto; }
        table.rb th, table.rb td { padding:7px 9px; vertical-align:middle; word-break:break-all; }
        table.rb.bordered th, table.rb.bordered td { border:1px solid #C7CDD6; }
        table.rb:not(.bordered) th { border-bottom:1.5px solid #94A3B8; }
        table.rb:not(.bordered) td { border-bottom:1px solid #E5E9F0; }
        table.rb th { background:#F1F5F9; font-weight:600; color:#1F2937; }
        table.rb tbody tr:nth-child(even).z { background:#FAFBFC; }
        table.rb tr.rb-sub td { background:#F8FAFC; font-weight:600; }
        table.rb tfoot td { background:#F1F5F9; font-weight:700; }
        .rb-idx { color:#9CA3AF; }
        .rb-empty { color:#9CA3AF; font-size:12px; }
        /* 页脚两栏用 float，不用 flex —— IE11 里 flex 会把签名和备注叠一起 */
        .rb-foot { margin-top:16px; font-size:11px; color:#4B5563; overflow:hidden; }
        .rb-foot .sign { float:left; white-space:pre-wrap; max-width:68%; }
        .rb-foot .note { float:right; text-align:right; }
        .rb-note { margin-top:6px; font-size:10.5px; color:#9CA3AF; }
        """;

    /// <summary>报表内容（不含纸张外框），用于嵌在网页里。</summary>
    public static string Fragment(ReportResult r, ReportLayout? layout, string? titleFallback = null,
        IReadOnlyDictionary<string, string?>? ps = null)
    {
        var l = layout ?? ReportLayout.FromResult(r, titleFallback);
        var sb = new StringBuilder();

        var title = string.IsNullOrWhiteSpace(l.Title) ? (titleFallback ?? "") : l.Title;
        var sub = Expand(l.SubTitle, ps, r);

        // 版式里没写副标题，就按 date_from / date_to 自动补一行统计区间。
        // 报表拿给医生看，光有标题不够——他得知道这是哪段时间的数。
        if (string.IsNullOrWhiteSpace(sub) && ps != null)
        {
            var f = ps.FirstOrDefault(kv => kv.Key.Contains("from", StringComparison.OrdinalIgnoreCase)
                                            || kv.Key.Contains("start", StringComparison.OrdinalIgnoreCase)).Value;
            var t = ps.FirstOrDefault(kv => kv.Key.Contains("to", StringComparison.OrdinalIgnoreCase)
                                            || kv.Key.Contains("end", StringComparison.OrdinalIgnoreCase)).Value;
            if (f != null || t != null)
                sub = "统计区间 " + (string.IsNullOrWhiteSpace(f) ? "最早" : f) + " ~ "
                      + (string.IsNullOrWhiteSpace(t) ? "今天" : t);
        }
        var right = Expand(l.RightText, ps, r);
        var align = l.TitleAlign is "left" or "right" or "center" ? l.TitleAlign : "center";

        if (!string.IsNullOrWhiteSpace(right))
            sb.Append("<div class='rb-right'>").Append(Enc(right)).Append("</div>");

        if (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(sub))
        {
            sb.Append("<div class='rb-head'");
            if (align != "center") sb.Append(" style='text-align:").Append(align).Append("'");
            sb.Append('>');
            if (!string.IsNullOrWhiteSpace(title))
                sb.Append("<div class='rb-title'>").Append(Enc(title)).Append("</div>");
            if (!string.IsNullOrWhiteSpace(sub))
                sb.Append("<div class='rb-sub'").Append(align != "center" ? " style='text-align:" + align + "'" : "")
                  .Append('>').Append(Enc(sub)).Append("</div>");
            sb.Append("</div>");
        }

        sb.Append(Table(r, l));

        if (!string.IsNullOrWhiteSpace(l.SignText) || !string.IsNullOrWhiteSpace(l.FooterNote))
        {
            sb.Append("<div class='rb-foot'><div class='sign'>").Append(Enc(l.SignText)).Append("</div>");
            sb.Append("<div class='note'>").Append(Enc(l.FooterNote)).Append("</div></div>");
        }

        return sb.ToString();
    }

    /// <summary>整张纸（打印/PDF 用），自带 A4 页面设置。</summary>
    public static string Sheet(ReportResult r, ReportLayout? layout, string? titleFallback = null,
        IReadOnlyDictionary<string, string?>? ps = null, bool autoPrint = false)
    {
        var l = layout ?? ReportLayout.FromResult(r, titleFallback);
        var orientation = l.Landscape ? "landscape" : "portrait";
        var title = string.IsNullOrWhiteSpace(l.Title) ? (titleFallback ?? "报表") : l.Title;

        // 纸张名会拼进 CSS，只放行已知几种，别让改过的 JSON 带进别的东西
        var paper = l.Paper is "A4" or "A5" or "B5" or "Letter" ? l.Paper : "A4";

        var body = Fragment(r, l, titleFallback, ps);

        return $$"""
            <!DOCTYPE html>
            <html lang="zh-CN"><head><meta charset="utf-8" />
            <title>{{Enc(title)}}</title>
            <style>
              html,body { margin:0; padding:0; background:#fff; }
              {{Css}}
              @page { size: {{paper}} {{orientation}}; margin: 12mm 10mm; }
              @media print {
                .rb-sheet.p, .rb-sheet.l { width:auto; padding:0; margin:0; box-shadow:none; }
                thead { display:table-header-group; }
                tr { page-break-inside:avoid; }
              }
            </style></head>
            <body>
            <div class="rb-sheet {{(l.Landscape ? "l" : "p")}}">{{body}}</div>
            {{(autoPrint ? "<script>window.addEventListener('load',function(){setTimeout(function(){window.print();},250);});</script>" : "")}}
            </body></html>
            """;
    }

    // ---------------- 表格 ----------------

    private static string Table(ReportResult r, ReportLayout l)
    {
        var cols = l.Columns.Where(c => c.Visible).ToList();
        if (cols.Count == 0)
        {
            // 版式里一列都没配（例如从空版式打开），退回显示全部列
            cols = r.Columns.Select(c => new LayoutColumn { Field = c, Title = c }).ToList();
        }

        var idx = cols.Select(c => r.Columns.IndexOf(c.Field)).ToList();
        if (l.ShowIndex) idx.Insert(0, -2);
        if (l.ShowIndex) cols.Insert(0, new LayoutColumn { Field = "", Title = "序号", Align = "center", Width = 50 });

        var sb = new StringBuilder();
        sb.Append("<table class='rb").Append(l.Bordered ? " bordered" : "").Append("'>");

        // 列宽：版式里写了宽度就用；没写的数值列给个窄宽度，
        // 免得一列数字孤零零贴在表格最右边。
        sb.Append("<colgroup>");
        foreach (var c in cols)
        {
            var w = c.Width > 0 ? $"width:{c.Width}px"
                    : (NormalizeAlign(c.Align) == "right" && cols.Count <= 8 ? "width:112px" : "");
            sb.Append("<col").Append(w.Length > 0 ? $" style='{w}'" : "").Append(" />");
        }
        sb.Append("</colgroup>");

        sb.Append("<thead><tr>");
        foreach (var c in cols)
        {
            var a = NormalizeAlign(c.Align);
            sb.Append("<th style='text-align:").Append(a).Append("'>")
              .Append(Enc(string.IsNullOrWhiteSpace(c.Title) ? c.Field : c.Title)).Append("</th>");
        }
        sb.Append("</tr></thead>");

        // 分组小计准备
        int groupVisible = -1;
        if (l.Group != null && !string.IsNullOrWhiteSpace(l.Group.Field))
            groupVisible = cols.FindIndex(c => c.Field == l.Group.Field);

        var sums = new double[cols.Count];
        var counts = new int[cols.Count];
        var gSums = new double[cols.Count];
        var gCounts = new int[cols.Count];
        string? curGroup = null;
        bool started = false;
        int rowNo = 0;

        sb.Append("<tbody>");
        foreach (var row in r.Rows)
        {
            var groupVal = groupVisible >= 0
                ? Cell(row, idx[groupVisible], null)
                : null;

            if (groupVisible >= 0 && started && l.Group!.ShowSubtotal && !Same(curGroup, groupVal))
            {
                sb.Append(SubtotalRow(cols, gSums, gCounts, curGroup));
                Array.Clear(gSums);
                Array.Clear(gCounts);
            }

            sb.Append("<tr").Append(l.Zebra ? " class='z'" : "").Append('>');
            rowNo++;
            for (int i = 0; i < cols.Count; i++)
            {
                var c = cols[i];
                var a = NormalizeAlign(c.Align);
                if (idx[i] == -2)
                {
                    sb.Append("<td class='rb-idx' style='text-align:center'>").Append(rowNo).Append("</td>");
                    continue;
                }
                var text = Cell(row, idx[i], c);
                sb.Append("<td style='text-align:").Append(a).Append("'>")
                  .Append(Enc(text)).Append("</td>");

                if (c.Summary is "sum" or "avg" && TryNum(row, idx[i], out var d))
                {
                    sums[i] += d; counts[i]++;
                    gSums[i] += d; gCounts[i]++;
                }
            }
            sb.Append("</tr>");

            curGroup = groupVal;
            started = true;
        }

        if (groupVisible >= 0 && l.Group!.ShowSubtotal && started)
            sb.Append(SubtotalRow(cols, gSums, gCounts, curGroup));

        sb.Append("</tbody>");

        if (l.ShowSummary && cols.Any(c => c.Summary is "sum" or "avg"))
            sb.Append(TotalRow(cols, sums, counts, string.IsNullOrWhiteSpace(l.SummaryLabel) ? "合计" : l.SummaryLabel));

        sb.Append("</table>");
        return sb.ToString();
    }

    private static string SubtotalRow(List<LayoutColumn> cols, double[] sums, int[] counts, string? label)
    {
        var sb = new StringBuilder("<tr class='rb-sub'>");
        bool first = true;
        for (int i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            var a = NormalizeAlign(c.Align);
            string text = "";
            if (first && c.Field != "")
            {
                text = "小计" + (string.IsNullOrWhiteSpace(label) ? "" : "：" + label);
            }
            else if (c.Summary == "sum") text = Num(sums[i], c);
            else if (c.Summary == "avg" && counts[i] > 0) text = Num(sums[i] / counts[i], c);

            sb.Append("<td style='text-align:").Append(a).Append("'>").Append(Enc(text)).Append("</td>");
            first = false;
        }
        sb.Append("</tr>");
        return sb.ToString();
    }

    private static string TotalRow(List<LayoutColumn> cols, double[] sums, int[] counts, string label)
    {
        var sb = new StringBuilder("<tfoot><tr>");
        bool first = true;
        for (int i = 0; i < cols.Count; i++)
        {
            var c = cols[i];
            var a = NormalizeAlign(c.Align);
            string text = "";
            if (first) text = label;
            else if (c.Summary == "sum") text = Num(sums[i], c);
            else if (c.Summary == "avg" && counts[i] > 0) text = Num(sums[i] / counts[i], c);

            sb.Append("<td style='text-align:").Append(first ? "center" : a).Append("'>").Append(Enc(text)).Append("</td>");
            first = false;
        }
        sb.Append("</tr></tfoot>");
        return sb.ToString();
    }

    // ---------------- 单元格 ----------------

    private static string Cell(object?[] row, int index, LayoutColumn? c)
    {
        if (index < 0 || index >= row.Length) return "";
        var v = row[index];
        if (v == null || v is DBNull) return "";

        if (c == null) return v.ToString() ?? "";

        if (v is DateTime dt)
            return dt.ToString(c.Format == "date" || c.Format == "" ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm");

        if (v is IConvertible && IsNumeric(v))
        {
            var d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            return Num(d, c);
        }

        return (v.ToString() ?? "") + c.Suffix;
    }

    private static string Num(double d, LayoutColumn c) => c.Format switch
    {
        "n0" => d.ToString("N0") + c.Suffix,
        "n1" => d.ToString("N1") + c.Suffix,
        "n2" => d.ToString("N2") + c.Suffix,
        "n3" => d.ToString("N3") + c.Suffix,
        _ => d.ToString("0.###") + c.Suffix
    };

    private static bool TryNum(object?[] row, int index, out double d)
    {
        d = 0;
        if (index < 0 || index >= row.Length) return false;
        var v = row[index];
        if (v == null || v is DBNull || v is DateTime || v is string) return false;
        if (!IsNumeric(v)) return false;
        d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
        return true;
    }

    private static bool IsNumeric(object v) =>
        v is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.Ordinal);

    /// <summary>
    /// 一律居中。表头、数据、合计都居中——这是拿来现场看的报表，
    /// 数字右对齐那种排版在这台机器上看着"甩到角上"，不如统一居中干净。
    /// Align 字段还留着（版式 JSON 里存着），渲染时不再按它分左右。
    /// </summary>
    private static string NormalizeAlign(string? a) => "center";

    /// <summary>副标题/右上角里的占位符：{{from}} {{to}} {{now}} {{rows}}</summary>
    private static string Expand(string? text, IReadOnlyDictionary<string, string?>? ps, ReportResult r)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text;
        if (ps != null)
        {
            foreach (var kv in ps)
                s = s.Replace("{{" + kv.Key + "}}", kv.Value ?? "", StringComparison.OrdinalIgnoreCase);
        }
        s = s.Replace("{{now}}", DateTime.Now.ToString("yyyy-MM-dd HH:mm"), StringComparison.OrdinalIgnoreCase);
        s = s.Replace("{{rows}}", r.Rows.Count.ToString(), StringComparison.OrdinalIgnoreCase);
        return s;
    }

    private static string Enc(string? s) => WebUtility.HtmlEncode(s ?? "");
}
