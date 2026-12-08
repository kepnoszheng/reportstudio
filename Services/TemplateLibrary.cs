using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 内置报表模板。
///
/// 关键变化：模板里不写任何厂商的表名、字段名，只写标准字段 {report.author_name} 这种。
/// 到现场不用改 SQL，只要配好一份映射（Mapping Profile），模板直接跑 —— 这才叫"适配所有厂商"。
/// </summary>
public static class TemplateLibrary
{
    private static List<ReportParam> DateRange() => new()
    {
        new() { Name = "date_from", Label = "开始日期", Type = "date", Default = "-30" },
        new() { Name = "date_to", Label = "结束日期", Type = "date", Default = "today" }
    };

    public static List<ReportTemplate> All() => new()
    {
        new ReportTemplate
        {
            Code = "tpl-doctor-workload",
            Name = "报告医生工作量",
            Category = "工作量",
            Description = "按报告医生统计报告数、阳性率、平均出报告分钟、退改次数。考核最常用的一张。",
            Params = DateRange(),
            SqlText = """
                -- 报告医生工作量：报告数 / 阳性率 / 平均出报告分钟 / 退改
                SELECT {report.author_name}                            AS 报告医生,
                       COUNT(*)                                        AS 报告数,
                       SUM({report.positive_flag})                     AS 阳性数,
                       ROUND(100.0 * SUM({report.positive_flag}) / COUNT(*), 1) AS 阳性率,
                       ROUND(AVG({report.tat_minutes}), 1)             AS 平均出报告分钟,
                       SUM({report.modify_count})                      AS 退改次数
                FROM {report}
                WHERE {report.report_time} >= @date_from AND {report.report_time} <= @date_to
                GROUP BY {report.author_name}
                ORDER BY 报告数 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-auditor-workload",
            Name = "审核医生工作量",
            Category = "工作量",
            Description = "按审核医生统计审核例数与退改次数。审核量单独统计，不与书写量相加。",
            Params = DateRange(),
            SqlText = """
                SELECT {report.auditor_name}          AS 审核医生,
                       COUNT(*)                       AS 审核数,
                       SUM({report.modify_count})     AS 退改次数
                FROM {report}
                WHERE {report.audit_time} >= @date_from AND {report.audit_time} <= @date_to
                GROUP BY {report.auditor_name}
                ORDER BY 审核数 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-dept-report",
            Name = "科室报告量与阳性率",
            Category = "工作量",
            Description = "按报告科室统计报告量、阳性数与平均出报告时长，看各科室工作负荷。",
            Params = DateRange(),
            SqlText = """
                SELECT {report.report_dept}              AS 报告科室,
                       COUNT(*)                          AS 报告数,
                       SUM({report.positive_flag})       AS 阳性数,
                       ROUND(AVG({report.tat_minutes}), 1) AS 平均出报告分钟
                FROM {report}
                WHERE {report.report_time} >= @date_from AND {report.report_time} <= @date_to
                GROUP BY {report.report_dept}
                ORDER BY 报告数 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-dept-volume",
            Name = "申请科室开单量",
            Category = "运营",
            Description = "按申请（开单）科室统计检查量与急诊占比，用于评估科室检查需求。",
            Params = DateRange(),
            SqlText = """
                SELECT {exam.apply_dept}                                        AS 申请科室,
                       COUNT(*)                                                 AS 开单量,
                       SUM({exam.emergency_flag})                               AS 急诊数,
                       ROUND(100.0 * SUM({exam.emergency_flag}) / COUNT(*), 1)  AS 急诊占比
                FROM {exam}
                WHERE {exam.exam_time} >= @date_from AND {exam.exam_time} <= @date_to
                GROUP BY {exam.apply_dept}
                ORDER BY 开单量 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-modality-volume",
            Name = "设备检查量与阳性率",
            Category = "运营",
            Description = "按设备/检查类型统计检查量与阳性率，判断设备负荷与实际阳性产出。",
            Params = DateRange(),
            SqlText = """
                SELECT {exam.modality}                                           AS 设备类型,
                       COUNT(*)                                                  AS 检查量,
                       SUM({exam.positive_flag})                                 AS 阳性数,
                       ROUND(100.0 * SUM({exam.positive_flag}) / COUNT(*), 1)    AS 阳性率
                FROM {exam}
                WHERE {exam.exam_time} >= @date_from AND {exam.exam_time} <= @date_to
                GROUP BY {exam.modality}
                ORDER BY 检查量 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-monthly-trend",
            Name = "月度检查量趋势",
            Category = "趋势",
            Description = "按月看检查量涨跌。月份截取由映射里的表达式负责，跨库不用改 SQL。",
            Params = DateRange(),
            SqlText = """
                SELECT {exam.month_key}  AS 月份,
                       COUNT(*)          AS 检查量
                FROM {exam}
                WHERE {exam.exam_time} >= @date_from AND {exam.exam_time} <= @date_to
                GROUP BY {exam.month_key}
                ORDER BY 月份
                """
        },
        new ReportTemplate
        {
            Code = "tpl-daily-volume",
            Name = "每日检查量",
            Category = "趋势",
            Description = "按天看检查量，用于排班与设备调度参考。",
            Params = DateRange(),
            SqlText = """
                SELECT {exam.day_key}  AS 日期,
                       COUNT(*)        AS 检查量
                FROM {exam}
                WHERE {exam.exam_time} >= @date_from AND {exam.exam_time} <= @date_to
                GROUP BY {exam.day_key}
                ORDER BY 日期
                """
        },
        new ReportTemplate
        {
            Code = "tpl-emergency-tat",
            Name = "急诊报告时效",
            Category = "质控",
            Description = "按设备统计急诊量、急诊平均出报告分钟、超过 60 分钟的数量。质控考核核心指标。",
            Params = DateRange(),
            SqlText = """
                SELECT {report.modality}  AS 设备类型,
                       SUM({report.emergency_flag})  AS 急诊量,
                       ROUND(AVG(CASE WHEN {report.emergency_flag} = 1 THEN {report.tat_minutes} END), 1) AS 急诊平均分钟,
                       SUM(CASE WHEN {report.emergency_flag} = 1 AND {report.tat_minutes} > 60 THEN 1 ELSE 0 END) AS 超60分钟数
                FROM {report}
                WHERE {report.report_time} >= @date_from AND {report.report_time} <= @date_to
                GROUP BY {report.modality}
                ORDER BY 急诊量 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-overtime-detail",
            Name = "超时报告明细",
            Category = "质控",
            Description = "出报告超过 60 分钟的逐条明细，可直接导给科主任追原因。",
            Params = DateRange(),
            SqlText = """
                SELECT {report.report_time}    AS 报告时间,
                       {report.author_name}    AS 报告医生,
                       {report.modality}       AS 设备,
                       {report.patient_name}   AS 患者,
                       {report.exam_no}        AS 检查号,
                       {report.tat_minutes}    AS 出报告分钟
                FROM {report}
                WHERE {report.report_time} >= @date_from AND {report.report_time} <= @date_to
                  AND {report.tat_minutes} > 60
                ORDER BY 出报告分钟 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-modify-rank",
            Name = "退改次数排行",
            Category = "质控",
            Description = "按医生统计退改次数与人均退改，用于报告质量考核。",
            Params = DateRange(),
            SqlText = """
                SELECT {report.author_name}   AS 报告医生,
                       COUNT(*)               AS 报告数,
                       SUM({report.modify_count}) AS 退改次数,
                       ROUND(1.0 * SUM({report.modify_count}) / COUNT(*), 2) AS 人均退改
                FROM {report}
                WHERE {report.report_time} >= @date_from AND {report.report_time} <= @date_to
                GROUP BY {report.author_name}
                ORDER BY 退改次数 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-age-dist",
            Name = "患者年龄段分布",
            Category = "分析",
            Description = "按年龄段统计检查量，用于体检、筛查类业务的客群结构分析。",
            Params = DateRange(),
            SqlText = """
                SELECT {exam.age_group}  AS 年龄段,
                       COUNT(*)          AS 检查量
                FROM {exam}
                WHERE {exam.exam_time} >= @date_from AND {exam.exam_time} <= @date_to
                GROUP BY {exam.age_group}
                ORDER BY 检查量 DESC
                """
        },
        new ReportTemplate
        {
            Code = "tpl-report-detail",
            Name = "报告明细清单",
            Category = "明细",
            Description = "逐条报告明细，抽查、核对、导给科主任都用这张。",
            Params = DateRange(),
            SqlText = """
                SELECT {report.exam_no}        AS 检查号,
                       {report.patient_name}   AS 患者,
                       {report.modality}       AS 设备,
                       {report.author_name}    AS 报告医生,
                       {report.auditor_name}   AS 审核医生,
                       CASE WHEN {report.positive_flag} = 1 THEN '阳性' ELSE '阴性' END AS 结果,
                       {report.report_time}    AS 报告时间,
                       {report.audit_time}     AS 审核时间
                FROM {report}
                WHERE {report.report_time} >= @date_from AND {report.report_time} <= @date_to
                ORDER BY 报告时间 DESC
                """
        }
    };
}
