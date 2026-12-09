using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 一个"指标"：业务口径写死在代码里，实施只勾名字。
/// 比如阳性率的分母是全部报告、分子是阳性标记——这些算法不让人选，也就不会算错。
/// Expr 里用 {实体.逻辑字段} 占位，交给 SemanticCompiler 换成医院库真实的列。
/// </summary>
public class MetricDef
{
    public string Key { get; set; } = "";
    public string Entity { get; set; } = "report";
    public string Label { get; set; } = "";

    /// <summary>口径说明，界面上显示给实施看，避免"这个数是啥意思"。</summary>
    public string Note { get; set; } = "";

    public string Expr { get; set; } = "";

    /// <summary>依赖的逻辑字段。缺了就在界面上标红，不闷头生成一个空列。</summary>
    public string[] Needs { get; set; } = Array.Empty<string>();
}

/// <summary>一个"维度"：按什么分组。也是逻辑字段，换库只换映射。</summary>
public class DimDef
{
    public string Key { get; set; } = "";
    public string Entity { get; set; } = "report";
    public string Label { get; set; } = "";
    public string Expr { get; set; } = "";
    public string Note { get; set; } = "";
}

/// <summary>时间基准：同一个"报告量"，按报告时间算还是按审核时间算，结果不一样。</summary>
public class TimeBaseDef
{
    public string Key { get; set; } = "";
    public string Entity { get; set; } = "report";
    public string Label { get; set; } = "";
    public string Field { get; set; } = "";
}

public static class MetricLibrary
{
    private static readonly List<MetricDef> AllMetrics = new()
    {
        new MetricDef
        {
            Key = "vol", Entity = "report", Label = "报告量",
            Note = "按时间范围内出报告的数量计数。",
            Expr = "COUNT(*)"
        },
        new MetricDef
        {
            Key = "pos", Entity = "report", Label = "阳性数",
            Note = "结论为阳性的报告数。阳性标记各库存法不同，已统一成 1=阳性。",
            Expr = "SUM(CASE WHEN {report.positive_flag} = 1 THEN 1 ELSE 0 END)",
            Needs = new[] { "positive_flag" }
        },
        new MetricDef
        {
            Key = "posrate", Entity = "report", Label = "阳性率(%)",
            Note = "阳性数 ÷ 报告量。分母是全部报告，不是只算已审核的。",
            Expr = "ROUND(100.0 * SUM(CASE WHEN {report.positive_flag} = 1 THEN 1 ELSE 0 END) / COUNT(*), 1)",
            Needs = new[] { "positive_flag" }
        },
        new MetricDef
        {
            Key = "tat", Entity = "report", Label = "平均报告分钟",
            Note = "从检查到出报告的平均分钟数。取的是有报告时间的那些报告。",
            Expr = "ROUND(AVG({report.tat_minutes}), 1)",
            Needs = new[] { "tat_minutes" }
        },
        new MetricDef
        {
            Key = "modify", Entity = "report", Label = "退改次数",
            Note = "被退回修改的累计次数，考核用。",
            Expr = "SUM({report.modify_count})",
            Needs = new[] { "modify_count" }
        },
        new MetricDef
        {
            Key = "emerg", Entity = "report", Label = "急诊量",
            Note = "急诊标记为 1 的报告数。",
            Expr = "SUM(CASE WHEN {report.emergency_flag} = 1 THEN 1 ELSE 0 END)",
            Needs = new[] { "emergency_flag" }
        },
        new MetricDef
        {
            Key = "vol2", Entity = "exam", Label = "检查量",
            Note = "按检查记录计数。",
            Expr = "COUNT(*)"
        },
        new MetricDef
        {
            Key = "emerg2", Entity = "exam", Label = "急诊量",
            Note = "急诊标记为 1 的检查数。",
            Expr = "SUM(CASE WHEN {exam.emergency_flag} = 1 THEN 1 ELSE 0 END)",
            Needs = new[] { "emergency_flag" }
        },
        new MetricDef
        {
            Key = "parts", Entity = "exam", Label = "检查部位数",
            Note = "去重后的检查部位个数。",
            Expr = "COUNT(DISTINCT {exam.body_part})",
            Needs = new[] { "body_part" }
        }
    };

    private static readonly List<DimDef> AllDims = new()
    {
        new DimDef { Key = "author", Entity = "report", Label = "按报告医生", Expr = "{report.author_name}", Note = "谁写的报告" },
        new DimDef { Key = "auditor", Entity = "report", Label = "按审核医生", Expr = "{report.auditor_name}", Note = "谁审的" },
        new DimDef { Key = "dept", Entity = "report", Label = "按报告科室", Expr = "{report.report_dept}" },
        new DimDef { Key = "modality", Entity = "report", Label = "按设备类型", Expr = "{report.modality}" },
        new DimDef { Key = "month", Entity = "report", Label = "按月份", Expr = "{report.month_key}", Note = "跨库月份函数不同，这里已经抹平" },
        new DimDef { Key = "day", Entity = "report", Label = "按天", Expr = "{report.day_key}" },

        new DimDef { Key = "applydept", Entity = "exam", Label = "按申请科室", Expr = "{exam.apply_dept}" },
        new DimDef { Key = "applydoc", Entity = "exam", Label = "按申请医生", Expr = "{exam.apply_doctor}" },
        new DimDef { Key = "modality2", Entity = "exam", Label = "按设备类型", Expr = "{exam.modality}" },
        new DimDef { Key = "body", Entity = "exam", Label = "按检查部位", Expr = "{exam.body_part}" },
        new DimDef { Key = "month2", Entity = "exam", Label = "按月份", Expr = "{exam.month_key}" },
        new DimDef { Key = "day2", Entity = "exam", Label = "按天", Expr = "{exam.day_key}" }
    };

    private static readonly List<TimeBaseDef> AllTimes = new()
    {
        new TimeBaseDef { Key = "report_time", Entity = "report", Label = "报告时间", Field = "report_time" },
        new TimeBaseDef { Key = "audit_time", Entity = "report", Label = "审核时间", Field = "audit_time" },
        new TimeBaseDef { Key = "exam_time", Entity = "report", Label = "检查时间", Field = "exam_time" },
        new TimeBaseDef { Key = "exam_time2", Entity = "exam", Label = "检查时间", Field = "exam_time" }
    };

    public static List<MetricDef> Metrics(string entity) =>
        AllMetrics.Where(m => m.Entity.Equals(entity, StringComparison.OrdinalIgnoreCase)).ToList();

    public static List<DimDef> Dims(string entity) =>
        AllDims.Where(d => d.Entity.Equals(entity, StringComparison.OrdinalIgnoreCase)).ToList();

    public static List<TimeBaseDef> TimeBases(string entity) =>
        AllTimes.Where(t => t.Entity.Equals(entity, StringComparison.OrdinalIgnoreCase)).ToList();

    public static List<LogicalEntityDef> Entities() =>
        LogicalModel.Entities.Where(e => AllMetrics.Any(m => m.Entity == e.Key)).ToList();

    /// <summary>拼 SQL。带 {实体.字段} 占位，编译交给 SemanticCompiler。</summary>
    public static string Build(string entity, DimDef? dim, IEnumerable<MetricDef> metrics, string timeField,
                               string? deptSlot = null)
    {
        var list = metrics.ToList();
        if (list.Count == 0) return "";

        var sel = new List<string>();
        if (dim != null) sel.Add($"       {dim.Expr} AS \"{dim.Label}\"");
        foreach (var m in list) sel.Add($"       {m.Expr} AS \"{m.Label}\"");

        var sb = new System.Text.StringBuilder();
        sb.AppendLine("SELECT");
        sb.AppendLine(string.Join(",\n", sel));
        sb.AppendLine($"FROM {{{entity}}}");
        sb.AppendLine($"WHERE {{{entity}.{timeField}}} >= @date_from");
        sb.AppendLine($"  AND {{{entity}.{timeField}}} <= @date_to");

        // 只看某个科室：deptSlot 由调用方给（报告实体用 report_dept，检查实体用 apply_dept），
        // 没给就不加这个条件——映射里没有科室列时硬加会让整张报表恒为空。
        if (!string.IsNullOrWhiteSpace(deptSlot))
            sb.AppendLine($"  AND {{{entity}.{deptSlot}}} = @dept");

        if (dim != null)
        {
            sb.AppendLine($"GROUP BY {dim.Expr}");
            // 先按第一个指标降序：谁的量最多排最前，这是看报表时唯一关心的顺序
            sb.AppendLine("ORDER BY 2 DESC");
        }

        return sb.ToString().TrimEnd();
    }
}
