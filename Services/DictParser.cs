using System.Text;
using System.Text.RegularExpressions;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>解析结果 + 给人看的提醒（哪张表可疑、有没有找到表头）。</summary>
public sealed class DictParseResult
{
    public List<DictTable> Tables { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool HeaderFound { get; set; }
    /// <summary>是不是"每个单元格换一行"的复制结果（Word 里没框选整块表格时常这样）。</summary>
    public bool CellPerLine { get; set; }
    public int ColumnCount => Tables.Sum(t => t.Columns.Count);
}

/// <summary>
/// 解析医院给的《数据字典》文档。不认"第几行第几列"，只认内容特征：
///
///   · 表名     —— 出现「物理名 / 表英文名」时取它后面那格；否则取形如 ICNRIS_XXX 的独立大写词
///   · 中文表名 —— 「逻辑名 / 表中文名」后面那格
///   · 表头     —— 连着出现 3 个以上「字段名 / 数据类型 / 长度 / 备注」这类词，顺序任意、缺列也行
///   · 字段行   —— 序号（可有可无）+ 英文列名 + 类型（NUMBER / VARCHAR2 / DATE …）
///
/// 所以列顺序换了、少了某列、没有序号列、甚至整块表格复制成"一格一行"，都能读。
/// </summary>
public static class DictParser
{
    private static readonly Regex Ordinal = new(@"^\d{1,4}[.、．]?$");
    private static readonly Regex Ident = new(@"^[A-Za-z][A-Za-z0-9_$#]{0,39}$");
    private static readonly Regex Cjk = new(@"[\u4e00-\u9fa5]");
    private static readonly Regex NumCell = new(@"^\d{1,6}$");
    private static readonly Regex TypeLike = new(
        @"^(NUMBER|NUMERIC|DECIMAL|DEC|DOUBLE|FLOAT|REAL|MONEY|INT|INTEGER|SMALLINT|BIGINT|TINYINT|" +
        @"CHAR|NCHAR|VARCHAR2?|NVARCHAR2?|TEXT|NTEXT|STRING|CLOB|NCLOB|BLOB|RAW|LONG|" +
        @"DATE|TIME|DATETIME2?|SMALLDATETIME|TIMESTAMP|BOOLEAN|BOOL|BIT|BYTE|JSON|XML|UUID|UNIQUEIDENTIFIER|ROWID|INTERVAL)\b",
        RegexOptions.IgnoreCase);

    /// <summary>表头各列的叫法。</summary>
    private static readonly Dictionary<string, string> HeadWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NO."] = "ord", ["NO"] = "ord", ["序号"] = "ord",
        ["字段名"] = "name", ["字段名称"] = "name", ["字段"] = "name", ["列名"] = "name",
        ["英文名"] = "name", ["字段英文名"] = "name", ["字段代码"] = "name", ["字段标识"] = "name",
        ["数据类型"] = "type", ["类型"] = "type", ["字段类型"] = "type", ["数据格式"] = "type",
        ["长度"] = "len", ["字段长度"] = "len", ["数据长度"] = "len", ["字节数"] = "len",
        ["整数位"] = "prec", ["精度"] = "prec", ["整数长度"] = "prec",
        ["小数位"] = "scale", ["小数"] = "scale", ["标度"] = "scale",
        ["允许空值"] = "nullable", ["是否为空"] = "nullable", ["可空"] = "nullable",
        ["空值"] = "nullable", ["是否允许空"] = "nullable", ["非空"] = "nullable",
        ["缺省值"] = "default", ["默认值"] = "default", ["默认"] = "default",
        ["备注"] = "comment", ["说明"] = "comment", ["描述"] = "comment", ["字段说明"] = "comment",
        ["字段描述"] = "comment", ["中文名"] = "comment", ["中文名称"] = "comment",
        ["字段中文名"] = "comment", ["注释"] = "comment", ["含义"] = "comment",
    };

    /// <summary>表级元信息标签：这些词后面的格子是"值"，不是字段。</summary>
    private static readonly Dictionary<string, string> MetaWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["逻辑名"] = "logical", ["表中文名"] = "logical", ["表逻辑名"] = "logical", ["中文表名"] = "logical",
        ["物理名"] = "physical", ["表英文名"] = "physical", ["表物理名"] = "physical", ["表名"] = "table",
        ["制作者"] = "ignore", ["创建者"] = "ignore", ["更新者"] = "ignore", ["修改者"] = "ignore",
        ["制作日期"] = "ignore", ["创建日期"] = "ignore", ["更新日期"] = "ignore", ["修改日期"] = "ignore",
        ["表目录"] = "ignore", ["所属目录"] = "ignore", ["表空间"] = "ignore", ["数据库"] = "ignore",
        ["所属模块"] = "ignore", ["模块"] = "ignore", ["版本"] = "ignore",
    };

    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    { "", "/", "\\", "-", "--", "—", "——", "<Long>", "NULL", "N/A", "NA" };

    /// <summary>「逻辑名：预约表」这种标签和值挤在同一格的写法。</summary>
    private static readonly Regex InlineLabel = new(
        @"^\s*(逻辑名|表名|物理名|表中文名|表英文名|表逻辑名|中文表名)\s*[:：]\s*(.+)$",
        RegexOptions.IgnoreCase);

    /// <summary>混在中文标题里的表名。</summary>
    private static readonly Regex InlineTable = new(@"([A-Z][A-Z0-9_]*_[A-Z0-9_]+)");

    /// <summary>文档里的编号前缀：「1.24」「3、」「（2）」。</summary>
    private static readonly Regex Numbering = new(@"^\s*[（(]?\d+(?:[.．]\d+)*[)）]?\s*[.．、,]?\s*");

    /// <summary>一个格子，以及它在原文里的行号（用来切字段行边界）。</summary>
    private readonly record struct Tok(string S, int Row);

    public static List<DictTable> Parse(string? text) => ParseDetailed(text).Tables;

    public static DictParseResult ParseDetailed(string? text)
    {
        var res = new DictParseResult();
        if (string.IsNullOrWhiteSpace(text)) return res;

        var (tokens, rowMode) = Tokenize(text, res);
        Scan(tokens, rowMode, res);

        foreach (var t in res.Tables.Where(t => t.Columns.Count == 0).ToList())
            res.Tables.Remove(t);

        foreach (var t in res.Tables.Where(t => t.Columns.Count < 2).ToList())
            res.Warnings.Add($"表 {t.Name} 只认到 {t.Columns.Count} 个字段，可能有合并单元格或跨页断行。");

        foreach (var t in res.Tables.Where(t => !IsTableName(t.Name)).ToList())
            res.Warnings.Add($"表「{t.Name}」没找到英文物理名，字段能用，但表名得手动改一下。");

        if (res.Tables.Count == 0)
            res.Warnings.Add("没解析出任何表。至少要能看到「英文列名 + 数据类型」成对出现。");
        else if (!res.HeaderFound)
            res.Warnings.Add("没找到「字段名 / 数据类型 / 备注」这类表头，是按列名和类型规律推测的，请对一下预览。");

        return res;
    }

    // ── 第一步：切成格子流 ──────────────────────────────────────────────────

    private static (List<Tok> Tokens, bool RowMode) Tokenize(string text, DictParseResult res)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(Clean)
            .Where(l => l.Length > 0)
            .ToList();

        var tokens = new List<Tok>();
        int wideRows = 0;
        for (int r = 0; r < lines.Count; r++)
        {
            var cells = lines[r].Split('\t');
            if (cells.Length >= 3) wideRows++;
            foreach (var raw in cells)
            {
                var c = Clean(raw);
                // 「逻辑名：预约表」这种写在一格里的，拆成标签 + 值
                var m = InlineLabel.Match(c);
                if (m.Success)
                {
                    tokens.Add(new Tok(m.Groups[1].Value, r));
                    tokens.Add(new Tok(m.Groups[2].Value.Trim(), r));
                }
                else tokens.Add(new Tok(c, r));
            }
        }

        // 有制表符 → 行结构可信，切字段时按行断；否则（一格一行）只按序号/标签断
        bool rowMode = wideRows >= 3 && wideRows * 2 >= lines.Count;
        res.CellPerLine = !rowMode && lines.Count > 12;
        return (tokens, rowMode);
    }

    // ── 第二步：按内容找表、找表头、找字段 ──────────────────────────────────

    private static void Scan(List<Tok> tk, bool rowMode, DictParseResult res)
    {
        Dictionary<string, int>? header = null;   // 列含义 -> 该列在整行里的下标
        DictTable? cur = null;
        DictColumn? lastCol = null;
        string pendingTitle = "";
        string pendingLogical = "";
        int i = 0;

        while (i < tk.Count)
        {
            var t = tk[i].S;

            // ① 表头行：连着好几个列名词，顺序不固定、缺列也认
            if (HeadWords.ContainsKey(t))
            {
                var map = new Dictionary<string, int>();
                int j = i;
                while (j < tk.Count && HeadWords.TryGetValue(tk[j].S, out var canon))
                {
                    if (!map.ContainsKey(canon)) map[canon] = j - i;
                    j++;
                }
                if (map.Count >= 3 && (map.ContainsKey("name") || map.ContainsKey("type")))
                {
                    header = map;
                    res.HeaderFound = true;
                    i = j;
                    continue;
                }
            }

            // ①′ 一行里写着表名的标题：「1.24 超声检查部位表 ICNRIS_UIS_EXAM_BW」
            if (TryInlineTitle(t, out var inlineTable, out var inlineCn))
            {
                cur = null;
                pendingTitle = inlineTable;
                pendingLogical = inlineCn;
                i++;
                continue;
            }

            // ② 表级元信息：「逻辑名 | 放射检查机房表 | 物理名 | ICNRIS_CHECKROOM」
            if (MetaWords.TryGetValue(t, out var kind))
            {
                var val = i + 1 < tk.Count ? tk[i + 1].S : "";
                if (kind == "physical" || (kind == "table" && IsTableName(val)))
                {
                    cur = StartTable(res, cur, val, pendingLogical, pendingTitle);
                    pendingTitle = "";
                    pendingLogical = "";
                }
                else if (kind == "logical" || kind == "table")
                {
                    if (cur != null && cur.Columns.Count == 0 && cur.Comment.Length == 0) cur.Comment = val;
                    else pendingLogical = val;
                }
                i += 2;   // 标签和它的值一起跳过，值不会被当成列名或表名
                continue;
            }

            // ③ 字段行：序号（可选）+ 英文列名 + 数据类型
            int nameAt = -1;
            if (Ordinal.IsMatch(t) && i + 1 < tk.Count && LooksLikeColumnName(tk[i + 1].S))
            {
                bool typeAfter = i + 2 < tk.Count && LooksLikeType(tk[i + 2].S);
                // 有表头时宽一点（列顺序可能被改过），但仍要求名字像列名，不能是 Y/N 这种标记
                if (typeAfter || header != null) nameAt = i + 1;
            }
            else if (LooksLikeColumnName(t) && TypeWithinRow(tk, i, rowMode))
            {
                nameAt = i;   // 没有序号列也能读：同一行里出现英文名和数据类型就算字段
            }

            if (nameAt >= 0)
            {
                var cells = Collect(tk, nameAt, rowMode);
                if (cells.Count >= 2)
                {
                    // 有的文档把下一张表的标题塞在上一张表的最后一格里：
                    // 「…机房编码1.36 超声随访表 ICNRIS_UIS_SF」。不抠出来的话，
                    // 后面那张表的字段会全部并进这张表，表名也张冠李戴。
                    (string Table, string Chinese)? cut = null;
                    for (int k = 0; k < cells.Count; k++)
                    {
                        if (CutTitle(cells[k], out var ct, out var cc, out var head))
                        {
                            cells[k] = head;
                            cut = (ct, cc);
                            break;
                        }
                    }

                    if (cur == null || cur.Columns.Count == 0)
                    {
                        cur = StartTable(res, cur, pendingTitle, pendingLogical, "");
                        pendingTitle = "";
                        pendingLogical = "";
                    }
                    var col = BuildColumn(cells, header);
                    if (col != null)
                    {
                        if (cur.Columns.Any(c => string.Equals(c.Name, col.Name, StringComparison.OrdinalIgnoreCase)))
                            res.Warnings.Add($"{cur.Name} 里字段 {col.Name} 出现两次，已合并（多半是跨页）。");
                        else
                        {
                            cur.Columns.Add(col);
                            lastCol = col;
                        }
                    }

                    if (cut != null)
                    {
                        res.Warnings.Add($"在 {cur.Name} 的最后一个单元格里发现了下一张表的标题（{cut.Value.Table}），已按新表切分。");
                        cur = null;
                        pendingTitle = cut.Value.Table;
                        pendingLogical = cut.Value.Chinese;
                        lastCol = null;
                    }

                    i = nameAt + cells.Count;
                    continue;
                }
            }

            // ⑤ 上一条字段的备注在 Word 单元格里折了行：整行没列名、没类型，只有中文
            if (rowMode && lastCol != null)
            {
                var texts = SameRow(tk, i);
                var joined = string.Join(" ", texts.Select(x => x.S)).Trim();

                if (CutTitle(joined, out var ft, out var fc, out _))
                {
                    res.Warnings.Add($"在 {cur?.Name} 的备注里发现了表标题（{ft}），已按新表切分。");
                    cur = null;
                    pendingTitle = ft;
                    pendingLogical = fc;
                    lastCol = null;
                    i += texts.Count;
                    continue;
                }

                if (texts.Count <= 3 && joined.Length is > 0 and <= 40 && Cjk.IsMatch(joined)
                    && !LooksLikeColumnName(joined) && !LooksLikeType(joined))
                {
                    lastCol.Comment = lastCol.Comment.Length > 0 ? lastCol.Comment + joined : joined;
                    i += texts.Count;
                    continue;
                }
            }

            // ④ 独立的大写词：表标题（下一段才是逻辑名/物理名）
            if (IsTableName(t) && (cur == null || cur.Columns.Count > 0))
            {
                cur = null;
                pendingTitle = t;
                pendingLogical = "";
                i++;
                continue;
            }

            i++;
        }
    }

    /// <summary>往后四格里有没有数据类型。有行结构时只看同一行，免得跨行误判。</summary>
    private static bool TypeWithinRow(List<Tok> tk, int i, bool rowMode)
    {
        for (int j = i + 1; j < tk.Count && j <= i + 4; j++)
        {
            if (rowMode && tk[j].Row != tk[i].Row) return false;
            if (LooksLikeType(tk[j].S)) return true;
        }
        return false;
    }

    /// <summary>从列名往后收集这一行；有行结构时按行断，否则遇到下一个序号/标签就断。</summary>
    private static List<string> Collect(List<Tok> tk, int start, bool rowMode)
    {
        var cells = new List<string> { tk[start].S };
        for (int j = start + 1; j < tk.Count && cells.Count < 14; j++)
        {
            var v = tk[j].S;
            if (rowMode && tk[j].Row != tk[start].Row) break;
            if (HeadWords.ContainsKey(v) || MetaWords.ContainsKey(v)) break;
            if (!rowMode && Ordinal.IsMatch(v) && j + 1 < tk.Count && LooksLikeColumnName(tk[j + 1].S)) break;
            cells.Add(v);
        }
        return cells;
    }

    private static DictColumn? BuildColumn(List<string> cells, Dictionary<string, int>? header)
    {
        // cells[0] 就是列名；其它列按表头里的相对位置取，没有表头就按常见顺序
        int nameIdx = header != null && header.TryGetValue("name", out var n) ? n : 1;
        string Cell(string key, int fallbackOffset)
        {
            int idx = header != null && header.TryGetValue(key, out var h) ? h - nameIdx : fallbackOffset;
            return idx >= 0 && idx < cells.Count ? cells[idx] : "";
        }

        var name = cells[0];
        if (!Ident.IsMatch(name)) return null;

        var type = BuildType(Cell("type", 1), Cell("len", 2), Cell("scale", 4), cells);
        if (type.Length == 0)
            type = cells.Skip(1).FirstOrDefault(LooksLikeType) ?? "";

        var comment = Cell("comment", cells.Count - 1);
        if (!HasText(comment)) comment = LastChinese(cells);

        var nullableCell = Cell("nullable", 6);
        var nullable = !(nullableCell is "N" or "n" or "否" or "NO" or "No" or "非空" or "0");

        return new DictColumn
        {
            Name = name,
            Type = type,
            Nullable = nullable,
            Comment = HasText(comment) ? comment : ""
        };
    }

    /// <summary>类型 + 长度 + 小数位拼回完整写法：NUMBER(22) / VARCHAR2(40) / NUMBER(10,2)。</summary>
    private static string BuildType(string baseType, string len, string scale, List<string> cells)
    {
        baseType = baseType.Trim();
        if (baseType.Length == 0 || !LooksLikeType(baseType)) return "";
        if (baseType.Contains('(') || baseType.Contains('（'))
            return baseType.Replace('（', '(').Replace('）', ')').ToUpperInvariant();

        if (!NumCell.IsMatch(len))
        {
            // 长度列没对上（表头换了叫法或缺列），就取类型后面第一个纯数字兜底
            int at = cells.FindIndex(1, LooksLikeType);
            if (at >= 0 && at + 1 < cells.Count && NumCell.IsMatch(cells[at + 1])) len = cells[at + 1];
            else len = "";
            if (at >= 0 && at + 2 < cells.Count && NumCell.IsMatch(cells[at + 2])) scale = cells[at + 2];
        }

        if (!NumCell.IsMatch(len) || len == "0") return baseType.ToUpperInvariant();

        var s = NumCell.IsMatch(scale) && scale != "0" ? "," + scale : "";
        return baseType.ToUpperInvariant() + "(" + len + s + ")";
    }

    private static bool LooksLikeType(string s) => s.Length > 0 && TypeLike.IsMatch(s);

    /// <summary>像列名的词：英文标识符，至少两个字符，不是 Y/N 这种空值标记。</summary>
    private static bool LooksLikeColumnName(string s) =>
        s.Length >= 2 && Ident.IsMatch(s) && s is not ("Y" or "N" or "T" or "F" or "No" or "Yes" or "null");

    /// <summary>「1.24 超声检查部位表 ICNRIS_UIS_EXAM_BW」：表名混在中文里的一行标题。</summary>
    /// <summary>「1.36」这类的章节编号（粘在上一格文字后面也算，比如「机房编码1.36」）。</summary>
    private static readonly Regex TitleNumber = new(@"\d+(\.\d+)+");

    /// <summary>
    /// 从一格文字里抠出夹带的表标题：「…机房编码1.36 超声随访表 ICNRIS_UIS_SF」。
    /// 只有前面带章节编号（1.36）才算标题——备注里顺嘴提到某个表名很常见，不能乱切。
    /// head 返回标题左边剩下的内容（正常就是上一行字段的备注）。
    /// </summary>
    private static bool CutTitle(string cell, out string table, out string chinese, out string head)
    {
        table = chinese = head = "";
        if (cell.Length < 8) return false;

        foreach (Match m in InlineTable.Matches(cell))
        {
            var name = m.Groups[1].Value;
            if (!IsTableName(name)) continue;

            var before = cell[..m.Index];
            var num = TitleNumber.Match(before);
            if (!num.Success) continue;

            // 编号右边到表名之间就是中文名；编号左边是上一格的残留
            head = before[..num.Index].Trim();
            chinese = before[(num.Index + num.Length)..].Trim().Trim(' ', '-', '_', ':', '：', '|', '、');

            table = name;
            return true;
        }
        return false;
    }

    private static bool TryInlineTitle(string cell, out string table, out string chinese)    {
        table = "";
        chinese = "";
        if (cell.Length < 8) return false;

        var m = InlineTable.Match(cell);
        if (!m.Success) return false;

        var name = m.Groups[1].Value;
        if (!IsTableName(name)) return false;

        var rest = cell.Replace(name, "").Trim();
        rest = Numbering.Replace(rest, "").Trim(' ', '-', '_', ':', '：', '|', '、');
        if (rest.Length == 0) return false;          // 整格就是表名，交给 ④

        table = name;
        chinese = rest;
        return true;
    }

    /// <summary>同一行里从 i 开始的连续格子（行结构不可信时就只给一格）。</summary>
    private static List<Tok> SameRow(List<Tok> tk, int i)
    {
        var list = new List<Tok> { tk[i] };
        for (int j = i + 1; j < tk.Count && tk[j].Row == tk[i].Row; j++) list.Add(tk[j]);
        return list;
    }

    /// <summary>表名长这样：全大写、带下划线、至少 4 个字符。字段名（IEXAM_IID 这种）也符合，所以只在"独立成行"时才当标题用。</summary>
    private static bool IsTableName(string s)
    {
        if (s.Length < 4 || !s.Contains('_') || !Ident.IsMatch(s)) return false;
        foreach (var ch in s)
            if (ch >= 'a' && ch <= 'z') return false;
        return true;
    }

    private static bool HasText(string s) => s.Length > 0 && !Placeholders.Contains(s);

    private static string LastChinese(List<string> cells)
    {
        for (int i = cells.Count - 1; i >= 1; i--)
            if (Cjk.IsMatch(cells[i]) && !Placeholders.Contains(cells[i]) && !HeadWords.ContainsKey(cells[i]))
                return cells[i];
        return "";
    }

    private static DictTable StartTable(DictParseResult res, DictTable? cur, string phys, string logical, string title)
    {
        // 上一张还空着（只有标题/逻辑名），补全它，别多造一张
        if (cur != null && cur.Columns.Count == 0)
        {
            if (phys.Length > 0) cur.Name = phys;
            if (logical.Length > 0) cur.Comment = logical;
            return cur;
        }

        var name = phys.Length > 0 ? phys : title;
        if (name.Length == 0) name = $"未命名表{res.Tables.Count + 1}";

        var schema = "";
        if (name.Contains('.'))
        {
            var parts = name.Split('.', 2);
            schema = parts[0];
            name = parts[1];
        }

        // 跨页重复出现同一张表：并到已有那张上
        var exist = res.Tables.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        if (exist != null)
        {
            if (logical.Length > 0 && exist.Comment.Length == 0) exist.Comment = logical;
            return exist;
        }

        var table = new DictTable { Name = name, Comment = logical, Schema = schema };
        res.Tables.Add(table);
        return table;
    }

    // ── CSV（从 Excel 粘过来） ───────────────────────────────────────────────

    public static List<DictTable> ParseCsv(string csv) => ParseDetailed(CsvToTsv(csv)).Tables;

    public static DictParseResult ParseCsvDetailed(string csv) => ParseDetailed(CsvToTsv(csv));

    private static string CsvToTsv(string csv)
    {
        var sb = new StringBuilder();
        var field = new StringBuilder();
        var line = new List<string>();
        bool inQuote = false;

        void EndField() { line.Add(field.ToString()); field.Clear(); }
        void EndLine() { EndField(); sb.Append(string.Join('\t', line)).Append('\n'); line.Clear(); }

        foreach (var ch in csv.Replace("\r\n", "\n"))
        {
            if (inQuote)
            {
                if (ch == '"') inQuote = false; else field.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"': inQuote = true; break;
                case ',': EndField(); break;
                case '\n': EndLine(); break;
                default: field.Append(ch); break;
            }
        }
        if (field.Length > 0 || line.Count > 0) EndLine();
        return sb.ToString();
    }

    private static string Clean(string s) => s.Trim().Trim('\u00A0').Trim();

    /// <summary>给界面看的摘要。</summary>
    public static string Summary(List<DictTable> tables, int max = 5)
    {
        if (tables.Count == 0) return "没解析出任何表";
        var sb = new StringBuilder();
        sb.Append($"解析出 {tables.Count} 张表、{tables.Sum(t => t.Columns.Count)} 个字段");
        foreach (var t in tables.Take(max))
            sb.Append($"\n· {t.Name}（{t.Comment}）{t.Columns.Count} 个字段");
        if (tables.Count > max) sb.Append($"\n… 还有 {tables.Count - max} 张");
        return sb.ToString();
    }
}
