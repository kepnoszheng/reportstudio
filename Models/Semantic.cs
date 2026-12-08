namespace ReportBox.Models;

/// <summary>
/// 逻辑模型：一套与厂商无关的标准字段。
/// 模板只引用这里的字段，不引用任何物理表名 —— 这是"写一遍模板，所有医院通用"的前提。
/// </summary>
public class LogicalField
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Hint { get; set; } = "";

    /// <summary>派生字段（阳性标记、时长、月份这类），不能直接选列，要写表达式。</summary>
    public bool Derived { get; set; }

    /// <summary>自动猜测用的常见物理列名。</summary>
    public string[] Synonyms { get; set; } = Array.Empty<string>();
}

public class LogicalEntityDef
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Hint { get; set; } = "";

    /// <summary>猜主表用的表名关键词。</summary>
    public string[] TableHints { get; set; } = Array.Empty<string>();

    public List<LogicalField> Fields { get; set; } = new();
}

/// <summary>标准模型定义。字段只增不改，改 key 会让已有映射失效。</summary>
public static class LogicalModel
{
    private static LogicalField F(string key, string label, string hint, params string[] syns)
        => new() { Key = key, Label = label, Hint = hint, Synonyms = syns };

    private static LogicalField D(string key, string label, string hint)
        => new() { Key = key, Label = label, Hint = hint, Derived = true };

    public static readonly List<LogicalEntityDef> Entities = new()
    {
        new LogicalEntityDef
        {
            Key = "exam",
            Label = "检查记录",
            Hint = "以检查/申请单为主表，适合按开单科室、设备、检查量统计",
            TableHints = new[] { "EXAM_INFO", "EXAM", "STUDY", "RIS_EXAM", "CHECK_INFO", "APPLY", "RIS_APPLY", "EXAM_MASTER" },
            Fields = new()
            {
                F("exam_no", "检查号", "唯一标识一次检查，用于关联报告", "EXAM_NO", "ACCESSION_NUMBER", "ACCESSION_NO", "STUDY_ID", "CHECK_NO", "EXAMNO", "ACCESSIONNO", "CACCNO", "ACCESS_NO", "CHIS_ACCESS_NO"),
                F("patient_id", "患者ID", "院内患者主索引", "PATIENT_ID", "PATID", "PID", "BRID", "PATIENTID"),
                F("patient_name", "患者姓名", "", "PATIENT_NAME", "PATIENTNAME", "PNAME", "NAME", "BRXM", "CNAME"),
                F("gender", "性别", "", "GENDER", "SEX", "SEX_CODE", "SEXCODE", "XB", "CSEX", "PATIENT_SEX"),
                F("age", "年龄", "", "AGE", "PATIENT_AGE", "PATIENTAGE", "NL", "CAGE"),
                F("modality", "设备类型", "CT/MR/DR 这类检查类别或设备名称", "MODALITY", "MODALITY_NAME", "MODALITYNAME", "DEVICE_TYPE", "DEVICETYPE", "EXAM_TYPE", "EXAMTYPE", "EXAM_ITEM", "SBMC", "CMODALITY", "MODALITIES"),
                F("body_part", "检查部位", "", "BODY_PART", "BODYPART", "EXAM_PART", "EXAMPART", "CHECK_PART", "JCBW"),
                F("apply_dept", "申请科室", "开单科室名称（多数库要关联科室表）", "APPLY_DEPT_NAME", "APPLYDEPTNAME", "DEPT_NAME", "DEPTNAME", "APPLY_DEPT", "KSMC", "CSQKS", "REQUEST_DEPARTMENT", "DEPARTMENT"),
                F("apply_doctor", "申请医生", "", "APPLY_DOCTOR", "APPLYDOCTOR", "APPLY_DOCTOR_NAME", "REQ_DOCTOR", "SQYS", "CSQYSXM", "REQUEST_DOCTOR", "REFER_DOCTOR"),
                F("exam_time", "检查时间", "跨库比较请直接拿时间列，不要套日期函数", "EXAM_TIME", "EXAMTIME", "STUDY_TIME", "STUDYTIME", "CHECK_TIME", "CHECK_START_TIME", "STUDY_DTTM", "EXAM_DATE", "JCSJ", "DCHECKDATE"),
                D("emergency_flag", "急诊标记(0/1)", "统一成 1=急诊、0=普通。各库存法不同（1/'1'/'Y'/急诊），用 CASE 抹平"),
                D("month_key", "月份(YYYY-MM)", "分组用，各库截取月份的函数不一样"),
                D("day_key", "日期(YYYY-MM-DD)", "按天分组用"),
                D("age_group", "年龄段", "18岁以下 / 18-39 / 40-59 / 60岁以上"),
                D("positive_flag", "阳性标记(0/1)", "报告结论是否阳性，常要从报告表取，表达式可写子查询")
            }
        },
        new LogicalEntityDef
        {
            Key = "report",
            Label = "报告记录",
            Hint = "以报告为主表，适合按报告医生、审核医生、报告时效统计",
            TableHints = new[] { "REPORT_INFO", "REPORT", "RIS_REPORT", "REPORT_MASTER", "DIAG_REPORT", "REPORT_MAIN", "EXAM_BG", "BG_MAIN" },
            Fields = new()
            {
                F("exam_no", "检查号", "与检查记录关联的键；报告表里多是检查主键 EXAM_ID", "EXAM_NO", "ACCESSION_NUMBER", "ACCESSION_NO", "STUDY_ID", "CHECK_NO", "EXAMNO", "ACCESSIONNO", "EXAM_ID", "EXAMID"),
                F("author_name", "报告医生", "写报告的医生姓名（多为子查询取）", "AUTHOR_NAME", "AUTHORNAME", "REPORT_DOCTOR", "REPORT_DOCTOR_NAME", "WRITE_DOCTOR", "DOCTOR_NAME", "BGYS", "CBGYSXM", "BGYSXM", "CREATOR_NAME"),
                F("author_id", "报告医生工号", "可先映射工号，姓名用子查询", "AUTHOR_ID", "AUTHORID", "REPORT_DOCTOR_ID", "WRITE_DOCTOR_ID", "DOCTOR_ID", "USER_ID", "CBGYS", "CREATOR_KEY"),
                F("auditor_name", "审核医生", "", "AUDITOR_NAME", "AUDITORNAME", "AUDIT_DOCTOR", "AUDIT_DOCTOR_NAME", "CHECK_DOCTOR", "SHYS", "CSHYSXM", "SHYSXM", "APPROVER_NAME"),
                F("auditor_id", "审核医生工号", "", "AUDITOR_ID", "AUDITORID", "AUDIT_DOCTOR_ID", "CHECK_DOCTOR_ID", "CSHYS", "APPROVER_KEY"),
                F("report_time", "报告时间", "报告提交/首次出报告时间", "REPORT_TIME", "REPORTTIME", "SUBMIT_TIME", "SUBMITTIME", "WRITE_TIME", "FIRST_REPORT_TIME", "BGSJ", "DBGSJ", "CREATE_DTTM", "REPORT_DTTM"),
                F("audit_time", "审核时间", "", "AUDIT_TIME", "AUDITTIME", "CHECK_TIME", "SH_TIME", "SHSJ", "DSHSJ", "APPROVAL_DTTM"),
                F("exam_time", "检查时间", "若报告表没有，可做成指向检查表的子查询", "EXAM_TIME", "EXAMTIME", "STUDY_TIME", "STUDYTIME", "CHECK_TIME", "JCSJ", "DCHECKDATE", "STUDY_DTTM"),
                F("modality", "设备类型", "若报告表没有，用子查询从检查表取", "MODALITY", "MODALITY_NAME", "DEVICE_TYPE", "EXAM_TYPE", "EXAM_ITEM", "CMODALITY", "MODALITIES"),
                F("report_dept", "报告科室", "写报告的科室", "REPORT_DEPT_NAME", "REPORTDEPTNAME", "REPORT_DEPT", "DEPT_NAME", "DEPTNAME"),
                F("modify_count", "修改次数", "退改/修改次数，考核用", "MODIFY_COUNT", "MODIFYCOUNT", "MODIFY_TIMES", "EDIT_COUNT", "BACK_COUNT"),
                F("report_status", "报告状态", "1=已审核 2=已提交 这类状态码保持原样即可", "REPORT_STATUS", "STATUS", "REPORTSTATE", "STATE", "CBGZT"),
                F("patient_name", "患者姓名", "若报告表没有，用子查询从检查表取", "PATIENT_NAME", "PATIENTNAME", "PNAME", "BRXM"),
                D("positive_flag", "阳性标记(0/1)", "统一成 1=阳性、0=阴性，用 CASE 抹平各库存法"),
                D("emergency_flag", "急诊标记(0/1)", "报告表没有就只能走检查记录实体"),
                D("tat_minutes", "出报告时长(分钟)", "报告时间与检查时间之差，各库函数不同"),
                D("month_key", "月份(YYYY-MM)", "分组用"),
                D("day_key", "日期(YYYY-MM-DD)", "按天分组用"),
                D("age_group", "年龄段", "报告表有年龄才能用")
            }
        }
    };

    public static LogicalEntityDef? Get(string key) => Entities.FirstOrDefault(e => e.Key == key);

    public static LogicalField? Field(string entity, string field)
        => Get(entity)?.Fields.FirstOrDefault(f => f.Key == field);
}

/// <summary>一个实体映射到物理表 + 每个逻辑字段对应的 SQL 表达式。</summary>
public class EntityMapping
{
    public string Entity { get; set; } = "";
    public string Schema { get; set; } = "";
    public string Table { get; set; } = "";

    /// <summary>逻辑字段 key → SQL 表达式，表达式里用 {{t}} 代表本表。</summary>
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string QualifiedTable => string.IsNullOrWhiteSpace(Schema) ? Table : Schema + "." + Table;

    public string? Expr(string field)
    {
        if (!Fields.TryGetValue(field, out var e) || string.IsNullOrWhiteSpace(e)) return null;
        return e.Replace("{{t}}", QualifiedTable);
    }
}

/// <summary>
/// 映射配置（Mapping Profile）：一份对应一个厂商/一家医院。
/// 同厂商第二家医院直接导入这份配置，10 分钟配完。
/// </summary>
public class MappingProfile
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int SourceId { get; set; }
    public string Provider { get; set; } = DbProviders.Sqlite;
    public List<EntityMapping> Entities { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public EntityMapping? Entity(string key) => Entities.FirstOrDefault(e => e.Entity == key);

    /// <summary>已映射的逻辑字段数 / 总数，列表页展示完成度。</summary>
    public (int Mapped, int Total) Progress()
    {
        int mapped = 0, total = 0;
        foreach (var def in LogicalModel.Entities)
        {
            var em = Entity(def.Key);
            if (em == null || string.IsNullOrWhiteSpace(em.Table)) { total += def.Fields.Count; continue; }
            foreach (var f in def.Fields)
            {
                total++;
                if (!string.IsNullOrWhiteSpace(em.Fields.GetValueOrDefault(f.Key))) mapped++;
            }
        }
        return (mapped, total);
    }
}
