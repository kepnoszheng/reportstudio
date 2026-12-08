using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ReportApp;

/// <summary>
/// 统一入口：不管字典是什么来路，都抽成制表符分隔的纯文本。
///
/// 为什么不能只看扩展名：医院导出的「xxx.doc」十有八九不是真的 Word 二进制，
/// 而是从 HIS 里"打印到文件"、或者从网页「另存为」出来的 HTML / RTF，只是名字叫 .doc。
/// 真实测到的比例大概一半一半，所以先看文件头再决定怎么读。
/// </summary>
public static class DictFileText
{
    public enum Kind { Docx, Xlsx, Rtf, Html, Ole, Text }

    public static bool CanRead(string path)
    {
        var e = Path.GetExtension(path).ToLowerInvariant();
        return e is ".docx" or ".xlsx" or ".xlsm" or ".doc" or ".xls" or ".rtf" or ".htm" or ".html" or ".txt" or ".csv";
    }

    /// <summary>按内容而不是扩展名判断格式。</summary>
    public static Kind Sniff(string path, out string why)
    {
        var bytes = ReadHead(path, 4096);
        int n = bytes.Length;

        bool StartsWith(string sig)
        {
            var s = Encoding.ASCII.GetBytes(sig);
            if (n < s.Length) return false;
            for (int i = 0; i < s.Length; i++) if (bytes[i] != s[i]) return false;
            return true;
        }

        if (n >= 4 && bytes[0] == 0xD0 && bytes[1] == 0xCF && bytes[2] == 0x11 && bytes[3] == 0xE0)
        {
            why = "老式 Office 二进制（OLE）";
            return Kind.Ole;
        }

        if (n >= 2 && bytes[0] == 'P' && bytes[1] == 'K')
        {
            var e = Path.GetExtension(path).ToLowerInvariant();
            if (e == ".xlsx" || e == ".xlsm") { why = "Excel 2007+"; return Kind.Xlsx; }
            if (e == ".docx") { why = "Word 2007+"; return Kind.Docx; }
            // 扩展名和内容对不上：看 zip 里有什么
            try
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                if (zip.GetEntry("word/document.xml") != null) { why = "其实是 Word 2007+"; return Kind.Docx; }
                if (zip.GetEntry("xl/workbook.xml") != null) { why = "其实是 Excel 2007+"; return Kind.Xlsx; }
            }
            catch { }
            why = "压缩包，但里面不是 Office 文档";
            return Kind.Text;
        }

        if (n > 0 && StartsWith("{\\rtf")) { why = "RTF 富文本"; return Kind.Rtf; }

        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(n, 2048)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        var lower = head.ToLowerInvariant();
        if (lower.StartsWith("<") || lower.Contains("mime-version") || lower.StartsWith("<!--") ||
            Regex.IsMatch(lower, @"<(html|table|body|meta)\b"))
        {
            why = "HTML（网页另存出来的，改了扩展名）";
            return Kind.Html;
        }

        why = "纯文本";
        return Kind.Text;
    }

    public static string Extract(string path, out string kindLabel)
    {
        var kind = Sniff(path, out kindLabel);
        return kind switch
        {
            Kind.Docx => OfficeDictText.ExtractDocx(path),
            Kind.Xlsx => OfficeDictText.ExtractXlsx(path),
            Kind.Rtf => RtfText(Encoding.Latin1.GetString(ReadAllBytesShared(path))),
            Kind.Html => HtmlText(ReadTextSmart(path)),
            Kind.Ole => OleConverted(path, out kindLabel),
            _ => ReadTextSmart(path)
        };
    }

    // ── 打开文件：一律要"读写都能共享" ────────────────────────────────────
    // 现场最常见的情况是这份字典正开在 WPS/Word 里（实施对着文档抄字段很正常）。
    // 这时文件被对方以"写"方式持有，我们若只请求 FileShare.Read 就会被拒，
    // 报 The process cannot access the file ... being used by another process。

    public static byte[] ReadAllBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    public static Stream OpenShared(string path) => new MemoryStream(ReadAllBytesShared(path), false);

    private static byte[] ReadHead(string path, int count)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[count];
        int total = 0, r;
        while (total < count && (r = fs.Read(buf, total, count - total)) > 0) total += r;
        return total == count ? buf : buf[..total];
    }

    /// <summary>
    /// 真二进制 .doc/.xls：只能求 Office 帮忙把它转成新格式，再按新格式读。
    /// 先找 Word，再找 WPS（实施机器上装 WPS 的比装 Office 的多）。
    /// 两个都没有就老实告诉用户。
    ///
    /// 注意：先把文件按"共享读"复制一份到临时目录再转 —— 原件常常正开在 WPS 里，
    /// 让 Word 去开一个被别人占着的文件，容易卡住或者弹"只读/副本"的框。
    /// </summary>
    private static string OleConverted(string path, out string kindLabel)
    {
        var isExcel = Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase);
        var progIds = isExcel
            ? new[] { "Excel.Application", "KET.Application" }
            : new[] { "Word.Application", "KWps.Application" };

        var tag = Guid.NewGuid().ToString("N");
        var copy = Path.Combine(Path.GetTempPath(), "reportbox-src-" + tag + (isExcel ? ".xls" : ".doc"));
        var tmp = Path.Combine(Path.GetTempPath(), "reportbox-conv-" + tag + (isExcel ? ".xlsx" : ".docx"));

        try
        {
            File.WriteAllBytes(copy, ReadAllBytesShared(path));
        }
        catch (Exception ex)
        {
            kindLabel = "老式 Office（读不出原件）";
            throw new InvalidOperationException("这个文件读不出内容：" + ex.Message);
        }

        try
        {
            foreach (var progId in progIds)
            {
                dynamic? app = null;
                try
                {
                    var t = Type.GetTypeFromProgID(progId);
                    if (t == null) continue;

                    app = Activator.CreateInstance(t);
                    app.Visible = false;
                    app.DisplayAlerts = false;

                    if (isExcel)
                    {
                        dynamic wb = app.Workbooks.Open(copy, ReadOnly: true);
                        wb.SaveAs(tmp, 51);           // xlOpenXMLWorkbook
                        wb.Close(false);
                    }
                    else
                    {
                        dynamic doc = app.Documents.Open(copy, ReadOnly: true, AddToRecentFiles: false);
                        doc.SaveAs2(tmp, 16);         // wdFormatDocumentDefault = docx
                        doc.Close(false);
                    }

                    kindLabel = $"老式 Office（用 {progId} 转换）";
                    return isExcel ? OfficeDictText.ExtractXlsx(tmp) : OfficeDictText.ExtractDocx(tmp);
                }
                catch (Exception ex)
                {
                    LastConvertError = $"{progId}: {ex.Message}";
                }
                finally
                {
                    try { if (app != null) app.Quit(); } catch { }
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }

            kindLabel = "老式 Office（无法转换）";
            throw new InvalidOperationException(
                "这是老格式（.doc / .xls）的二进制文件，需要装 Word 或 WPS 才能转。\n\n" +
                "三个办法，任选其一：\n" +
                "① 用 Office/WPS 打开，另存为 .docx 或 .xlsx；\n" +
                "② 在 Word 里全选表格，复制，然后到本窗口按 Ctrl+V 粘进输入框；\n" +
                "③ 另存为 .txt 或 .csv 再导。\n\n" +
                (string.IsNullOrEmpty(LastConvertError) ? "" : "（转换尝试失败：" + LastConvertError + "）"));
        }
        finally
        {
            try { if (File.Exists(copy)) File.Delete(copy); } catch { }
        }
    }

    public static string? LastConvertError { get; private set; }

    // ── RTF ───────────────────────────────────────────────────────────────
    // RTF 表格就是 \trowd ... \cell ... \cell ... \row，把 \cell 换成制表符、\row 换成换行即可。
    // 字体表/颜色表/样式表这些组要整段跳过，否则会混进一堆乱码。

    private static string RtfText(string rtf)
    {
        var cpMatch = Regex.Match(rtf, @"\\ansicpg(\d+)");
        int cp = cpMatch.Success ? int.Parse(cpMatch.Groups[1].Value) : 936;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding enc;
        try { enc = Encoding.GetEncoding(cp); } catch { enc = Encoding.GetEncoding(936); }

        var sb = new StringBuilder();
        var hex = new List<byte>();

        void FlushHex()
        {
            if (hex.Count == 0) return;
            sb.Append(enc.GetString(hex.ToArray()));
            hex.Clear();
        }

        int skipGroup = 0;                      // >0 表示正在跳过的组（记录嵌套深度）
        int depth = 0;

        for (int i = 0; i < rtf.Length; i++)
        {
            var ch = rtf[i];

            if (ch == '{') { depth++; continue; }
            if (ch == '}')
            {
                if (skipGroup > 0 && depth <= skipGroup) skipGroup = 0;
                depth--;
                continue;
            }

            if (ch == '\\')
            {
                if (i + 1 >= rtf.Length) break;
                var next = rtf[i + 1];

                if (next == '\\' || next == '{' || next == '}') { if (skipGroup == 0) sb.Append(next); i++; continue; }
                if (next == '\'')
                {
                    var h = i + 2 + 1 < rtf.Length ? rtf.Substring(i + 2, 2) : "";
                    if (byte.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var b)) hex.Add(b);
                    i += 3;
                    continue;
                }
                if (next == '*')
                {
                    // \* 开头是"不认识就忽略"的目的地，整组跳过
                    skipGroup = depth;
                    i++;
                    continue;
                }

                // 控制字
                int j = i + 1;
                var word = new StringBuilder();
                while (j < rtf.Length && char.IsLetter(rtf[j])) { word.Append(rtf[j]); j++; }
                var paramSb = new StringBuilder();
                if (j < rtf.Length && (rtf[j] == '-' || char.IsDigit(rtf[j])))
                {
                    if (rtf[j] == '-') { paramSb.Append('-'); j++; }
                    while (j < rtf.Length && char.IsDigit(rtf[j])) { paramSb.Append(rtf[j]); j++; }
                }
                if (j < rtf.Length && rtf[j] == ' ') j++;   // 控制字后的空格是分隔符

                var w = word.ToString();
                int.TryParse(paramSb.ToString(), out var param);
                i = j - 1;

                if (skipGroup > 0) continue;

                switch (w)
                {
                    case "fonttbl":
                    case "colortbl":
                    case "stylesheet":
                    case "info":
                    case "pict":
                    case "object":
                    case "themedata":
                    case "datastore":
                        skipGroup = depth;
                        continue;
                    case "cell":
                    case "tab":
                        FlushHex(); sb.Append('\t'); break;
                    case "row":
                        FlushHex(); sb.Append('\n'); break;
                    case "par":
                    case "line":
                    case "sect":
                        FlushHex(); sb.Append('\n'); break;
                    case "u":
                        FlushHex();
                        if (param < 0) param += 65536;
                        sb.Append((char)param);
                        // \uN 后面通常跟一个替代字符（\uc1 指定个数），跳过
                        if (i + 1 < rtf.Length && rtf[i + 1] == '?') i++;
                        else if (i + 1 < rtf.Length && rtf[i + 1] == '\\') { }
                        break;
                    default:
                        FlushHex();
                        break;
                }
                continue;
            }

            if (ch == '\r' || ch == '\n') continue;
            if (skipGroup == 0) { FlushHex(); sb.Append(ch); }
        }
        FlushHex();

        // RTF 里表格单元格之间常有空行，压一下
        var lines = sb.ToString().Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0);
        return string.Join("\n", lines);
    }

    // ── HTML ──────────────────────────────────────────────────────────────

    private static string HtmlText(string html)
    {
        html = Regex.Replace(html, @"<(script|style)[^>]*>.*?</\1>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<!--.*?-->", " ", RegexOptions.Singleline);

        var sb = new StringBuilder();

        // 表格按行列还原；表格外的文字（表标题）按行追加
        int pos = 0;
        foreach (Match m in Regex.Matches(html, @"<table\b.*?</table>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
        {
            AppendPlain(sb, html[pos..m.Index]);
            foreach (Match tr in Regex.Matches(m.Value, @"<tr\b.*?</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var cells = new List<string>();
                foreach (Match td in Regex.Matches(tr.Value, @"<(td|th)\b.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
                    cells.Add(Inline(td.Value));
                if (cells.Any(c => c.Length > 0))
                    sb.AppendLine(string.Join("\t", cells));
            }
            sb.AppendLine();
            pos = m.Index + m.Length;
        }
        AppendPlain(sb, html[pos..]);

        var lines = sb.ToString().Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0);
        return string.Join("\n", lines);
    }

    private static void AppendPlain(StringBuilder sb, string chunk)
    {
        if (chunk.Trim().Length == 0) return;
        foreach (var raw in Regex.Split(chunk, @"</(p|div|h[1-6]|li|br)>|<br\s*/?>", RegexOptions.IgnoreCase))
        {
            var t = Inline(raw);
            if (t.Length > 0) sb.AppendLine(t);
        }
    }

    /// <summary>一行 HTML 片段 → 纯文本：去标签、&nbsp; 之类还原成字符。</summary>
    private static string Inline(string s)
    {
        s = Regex.Replace(s, @"<br\s*/?>", " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"<[^>]+>", "");
        s = WebUtility.HtmlDecode(s);
        s = s.Replace('\u00A0', ' ');
        return Regex.Replace(s, @"[ \t]{2,}", " ").Trim();
    }

    // ── 纯文本 ────────────────────────────────────────────────────────────

    public static string ReadTextSmart(string path)
    {
        var bytes = ReadAllBytesShared(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding("GB18030").GetString(bytes);
            }
            catch { return Encoding.Latin1.GetString(bytes); }
        }
    }
}
