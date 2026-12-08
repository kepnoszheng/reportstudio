using System.Text.Json;

namespace ReportBox.Models;

/// <summary>
/// 报表版式模板：只管"长什么样"，不管"取什么数"。
/// 和 SQL 模板分开存 —— 一套版式可以套到很多张报表上，改样式不用动 SQL。
/// </summary>
public class LayoutColumn
{
    /// <summary>绑定结果集里的列名（SQL 别名），不能改，改了就对不上。</summary>
    public string Field { get; set; } = "";

    /// <summary>表头显示的文字，随便改。</summary>
    public string Title { get; set; } = "";

    public bool Visible { get; set; } = true;

    /// <summary>列宽（px），0 表示按内容自适应。</summary>
    public int Width { get; set; }

    /// <summary>left / center / right</summary>
    public string Align { get; set; } = "left";

    /// <summary>空=自动 / n0 / n1 / n2 / n3 / date</summary>
    public string Format { get; set; } = "";

    /// <summary>数字后缀，例如 %、分钟。</summary>
    public string Suffix { get; set; } = "";

    /// <summary>合计方式：空=不合计 / sum=求和 / avg=平均。</summary>
    public string Summary { get; set; } = "";
}

public class LayoutGroup
{
    /// <summary>按哪一列分组（填列名）。空表示不分组。</summary>
    public string Field { get; set; } = "";

    public bool ShowSubtotal { get; set; } = true;
}

public class ReportLayout
{
    public string Paper { get; set; } = "A4";
    public bool Landscape { get; set; }

    public string Title { get; set; } = "";
    /// <summary>副标题，可用 {{from}} {{to}} {{now}} {{rows}}</summary>
    public string SubTitle { get; set; } = "";
    /// <summary>右上角小字，可用同样的占位符</summary>
    public string RightText { get; set; } = "";
    public string TitleAlign { get; set; } = "center";

    public bool ShowIndex { get; set; }
    public bool Bordered { get; set; } = true;
    public bool Zebra { get; set; } = true;

    public List<LayoutColumn> Columns { get; set; } = new();

    public LayoutGroup? Group { get; set; }

    public bool ShowSummary { get; set; } = true;
    public string SummaryLabel { get; set; } = "合计";

    public string SignText { get; set; } = "";
    public string FooterNote { get; set; } = "";
    public bool ShowPageNumber { get; set; } = true;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ReportLayout? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<ReportLayout>(json, Json); }
        catch { return null; }
    }

    /// <summary>没配版式时按结果集列自动生成一份，保证"什么都不设也能看"。</summary>
    public static ReportLayout FromResult(ReportResult r, string? title = null)
    {
        var l = new ReportLayout { Title = title ?? "" };
        for (int i = 0; i < r.Columns.Count; i++)
        {
            var name = r.Columns[i];
            var numeric = IsNumericColumn(r, i);
            var isRate = name.Contains('率') || name.Contains("占比");
            var isAvg = name.Contains("平均") || name.Contains("分钟");
            var isCount = numeric && !isRate && !isAvg;
            l.Columns.Add(new LayoutColumn
            {
                Field = name,
                Title = name,
                Align = numeric ? "right" : "left",
                // 比率类本来就算成百分数（×100），默认带上 % 和一位小数；平均值保留一位
                Format = isRate || isAvg ? "n1" : "",
                Suffix = isRate ? "%" : "",
                Summary = isCount ? "sum" : ""
            });
        }
        return l;
    }

    public static bool IsNumericColumn(ReportResult r, int index)
    {
        int seen = 0, num = 0;
        foreach (var row in r.Rows)
        {
            if (index < 0 || index >= row.Length) break;
            var v = row[index];
            if (v == null || v is DBNull) continue;
            seen++;
            if (v is byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal) num++;
            if (seen >= 30) break;
        }
        return seen > 0 && num >= seen * 0.8;
    }
}
