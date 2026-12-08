using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 映射配置（Mapping Profile）的存取。跟数据源、报表存在同一个元数据库里。
/// 一个 profile 对应一个厂商/一家医院，导出 JSON 就能给同厂商的下一家医院复用。
/// </summary>
public class MappingStore
{
    private readonly string _conn;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public MappingStore(IConfiguration cfg)
    {
        _conn = cfg.GetConnectionString("Meta") ?? "Data Source=reportbox.db";
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_conn);
        c.Open();
        return c;
    }

    public void Init()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Profiles (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Code TEXT NOT NULL UNIQUE,
                Name TEXT NOT NULL,
                SourceId INTEGER NOT NULL,
                Provider TEXT NOT NULL,
                EntityJson TEXT NOT NULL DEFAULT '[]',
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public List<MappingProfile> All()
    {
        var list = new List<MappingProfile>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, Code, Name, SourceId, Provider, EntityJson, CreatedAt, UpdatedAt FROM Profiles ORDER BY Id";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    public MappingProfile? Get(int id) => All().FirstOrDefault(p => p.Id == id);
    public MappingProfile? GetByCode(string code) => All().FirstOrDefault(p => p.Code == code);

    private static MappingProfile Map(SqliteDataReader r)
    {
        var p = new MappingProfile
        {
            Id = r.GetInt32(0),
            Code = r.GetString(1),
            Name = r.GetString(2),
            SourceId = r.GetInt32(3),
            Provider = r.GetString(4),
            CreatedAt = DateTime.TryParse(r.GetString(6), out var c1) ? c1 : DateTime.Now,
            UpdatedAt = DateTime.TryParse(r.GetString(7), out var c2) ? c2 : DateTime.Now
        };
        try { p.Entities = JsonSerializer.Deserialize<List<EntityMapping>>(r.GetString(5), Json) ?? new(); }
        catch { p.Entities = new(); }
        return p;
    }

    public void Save(MappingProfile p)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        var json = JsonSerializer.Serialize(p.Entities, Json);
        if (p.Id == 0)
        {
            cmd.CommandText = """
                INSERT INTO Profiles (Code, Name, SourceId, Provider, EntityJson, CreatedAt, UpdatedAt)
                VALUES (@code, @name, @src, @prov, @json, @c, @u)
                """;
            cmd.Parameters.AddWithValue("@c", DateTime.Now.ToString("s"));
        }
        else
        {
            cmd.CommandText = """
                UPDATE Profiles SET Code=@code, Name=@name, SourceId=@src, Provider=@prov,
                       EntityJson=@json, UpdatedAt=@u WHERE Id=@id
                """;
            cmd.Parameters.AddWithValue("@id", p.Id);
        }
        cmd.Parameters.AddWithValue("@code", p.Code);
        cmd.Parameters.AddWithValue("@name", p.Name);
        cmd.Parameters.AddWithValue("@src", p.SourceId);
        cmd.Parameters.AddWithValue("@prov", p.Provider);
        cmd.Parameters.AddWithValue("@json", json);
        cmd.Parameters.AddWithValue("@u", DateTime.Now.ToString("s"));
        cmd.ExecuteNonQuery();

        if (p.Id == 0)
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id FROM Profiles WHERE Code=@code";
            q.Parameters.AddWithValue("@code", p.Code);
            p.Id = Convert.ToInt32(q.ExecuteScalar());
        }
    }

    public void Delete(int id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM Profiles WHERE Id=@id";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>
/// 自动猜测映射：连上医院库后，按表名猜主表、按列名猜字段，能猜对六七成就够实施少干半天。
/// 猜错的实施在界面上改一下即可，重要的是别让人从零开始。
/// </summary>
public static class ProfileGuesser
{
    private static string U(string s) => s.ToUpperInvariant();

    public static MappingProfile Guess(DataSourceDef src, SchemaReader reader, string name, string code)
    {
        var tables = reader.Tables(src);
        var cache = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        List<string> Cols(SchemaReader.TableInfo t)
        {
            var key = t.Schema + "." + t.Name;
            if (!cache.TryGetValue(key, out var v))
            {
                try { v = reader.Columns(src, t.Name); } catch { v = new List<string>(); }
                cache[key] = v;
            }
            return v;
        }

        var rowCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool HasRows(SchemaReader.TableInfo t)
        {
            var key = t.Schema + "." + t.Name;
            if (!rowCache.TryGetValue(key, out var v))
            {
                // 探不到就当有数据，宁可不动分数，也不要因为权限问题把真表判成空壳
                try { v = reader.HasAnyRow(src, string.IsNullOrWhiteSpace(t.Schema) ? t.Name : t.Schema + "." + t.Name); }
                catch { v = true; }
                rowCache[key] = v;
            }
            return v;
        }

        var profile = new MappingProfile
        {
            Code = code,
            Name = name,
            SourceId = src.Id,
            Provider = src.Provider
        };

        int aliasSeq = 0;
        string? ColComment(SchemaReader.TableInfo t, string col) => reader.ColumnComment(src, t.Name, col);

        foreach (var def in LogicalModel.Entities)
        {
            var table = PickTable(tables, def, Cols, HasRows, ColComment);
            if (table == null) continue;

            var cols = Cols(table);
            var em = new EntityMapping { Entity = def.Key, Schema = table.Schema, Table = table.Name };

            foreach (var f in def.Fields.Where(x => !x.Derived))
            {
                var col = BestCol(cols, f, c => ColComment(table, c));
                if (col != null) em.Fields[f.Key] = "{{t}}." + col;
            }

            // 几个字段常常要靠关联表取名字，单独猜
            GuessLookup(reader, tables, src, Cols, cols, em, "apply_dept",
                new[] { "APPLY_DEPT_ID", "APPLYDEPTID", "APPLY_DEPT", "DEPT_ID", "DEPTID", "KS_ID" },
                new[] { "DEPT", "DEPARTMENT", "KS" },
                new[] { "DEPT_NAME", "DEPTNAME", "NAME", "KSMC" }, ref aliasSeq);

            GuessLookup(reader, tables, src, Cols, cols, em, "apply_doctor",
                new[] { "APPLY_DOCTOR_ID", "APPLYDOCTORID", "REQ_DOCTOR_ID", "APPLY_DOCTOR", "SQYS_ID" },
                new[] { "DOCTOR", "USER", "STAFF", "EMPLOYEE", "YS" },
                new[] { "NAME", "USER_NAME", "DOCTOR_NAME", "STAFF_NAME" }, ref aliasSeq);

            GuessLookup(reader, tables, src, Cols, cols, em, "author_name",
                new[] { "AUTHOR_ID", "AUTHORID", "REPORT_DOCTOR_ID", "WRITE_DOCTOR_ID", "DOCTOR_ID", "USER_ID", "BGYS_ID" },
                new[] { "DOCTOR", "USER", "STAFF", "EMPLOYEE", "YS" },
                new[] { "NAME", "USER_NAME", "DOCTOR_NAME", "STAFF_NAME" }, ref aliasSeq);

            GuessLookup(reader, tables, src, Cols, cols, em, "auditor_name",
                new[] { "AUDITOR_ID", "AUDITORID", "AUDIT_DOCTOR_ID", "CHECK_DOCTOR_ID", "SHYS_ID" },
                new[] { "DOCTOR", "USER", "STAFF", "EMPLOYEE", "YS" },
                new[] { "NAME", "USER_NAME", "DOCTOR_NAME", "STAFF_NAME" }, ref aliasSeq);

            // 派生字段：把各家不同的存法抹平成统一口径
            // 物理列名常常没有意义（CYXBZ 这种），所以名字找不到时按中文备注再找一遍
            var posCol = FindCol(cols, "POSITIVE_FLAG", "IS_POSITIVE", "POSITIVE", "ISPOS", "RESULT_FLAG", "POS_FLAG")
                         // 医院字典里这一列常写"阴阳性"，三个字里没有"阳性"这个词，得单独认
                         ?? FindColByComment(cols, c => ColComment(table, c), "阳性", "阴阳");
            if (posCol != null) em.Fields["positive_flag"] = Dialects.FlagFrom("{{t}}." + posCol, "positive");

            var emgCol = FindCol(cols, "IS_EMERGENCY", "EMERGENCY_FLAG", "EMERGENCY", "IS_EMERG", "EMERG_FLAG", "ISJZ")
                         ?? FindColByComment(cols, c => ColComment(table, c), "急诊");
            if (emgCol != null) em.Fields["emergency_flag"] = Dialects.FlagFrom("{{t}}." + emgCol, "emergency");

            var ageCol = em.Fields.GetValueOrDefault("age");
            if (ageCol != null) em.Fields["age_group"] = Dialects.AgeGroup(ageCol);

            // 时长、月份、日期都基于已猜出的时间列
            var startCol = em.Fields.GetValueOrDefault("exam_time");
            var endCol = em.Fields.GetValueOrDefault("report_time") ?? em.Fields.GetValueOrDefault("audit_time");
            if (startCol != null && endCol != null)
                em.Fields["tat_minutes"] = Dialects.MinutesBetween(src.Provider, startCol, endCol);

            var timeForMonth = endCol ?? startCol;
            if (timeForMonth != null)
            {
                em.Fields["month_key"] = Dialects.MonthKey(src.Provider, timeForMonth);
                em.Fields["day_key"] = Dialects.DayKey(src.Provider, timeForMonth);
            }

            profile.Entities.Add(em);
        }

        CrossFill(profile, Cols, tables, ColComment);
        return profile;
    }

    /// <summary>
    /// 检查表和报告表常常分两张：阳性在报告表、设备在检查表。
    /// 一张报表只能 FROM 一张主表，所以缺的那边用子查询补上 —— 实施不用自己写 join。
    /// </summary>
    private static void CrossFill(MappingProfile p, Func<SchemaReader.TableInfo, List<string>> Cols,
        List<SchemaReader.TableInfo> tables, Func<SchemaReader.TableInfo, string, string?>? Comment = null)
    {
        var exam = p.Entity("exam");
        var rep = p.Entity("report");
        if (exam == null || rep == null || string.IsNullOrWhiteSpace(exam.Table) || string.IsNullOrWhiteSpace(rep.Table)) return;

        var examCols = Cols(new SchemaReader.TableInfo(exam.Schema, exam.Table));
        var repCols = Cols(new SchemaReader.TableInfo(rep.Schema, rep.Table));

        var examId = FindCol(examCols, "ID", "EXAM_ID", "EXAMID", "STUDY_ID");
        var repFk = FindCol(repCols, "EXAM_ID", "EXAMID", "STUDY_ID", "EXAM_NO", "ACCESSION_NUMBER", "ACCESSION_NO",
            "IEXAM_IID", "EXAM_IID", "IEXAMID", "IEXAMIID");
        if (examId == null || repFk == null) return;

        var qExam = exam.QualifiedTable;
        var qRep = rep.QualifiedTable;

        // 检查侧缺阳性：从报告表取（一次检查可能多份报告，取 MAX 保证有一条阳性就算阳性）
        if (!exam.Fields.ContainsKey("positive_flag"))
        {
            var posCol = FindCol(repCols, "POSITIVE_FLAG", "IS_POSITIVE", "POSITIVE", "ISPOS", "RESULT_FLAG", "POS_FLAG");
            if (posCol == null && Comment != null)
                posCol = FindColByComment(repCols, c => Comment(new SchemaReader.TableInfo(rep.Schema, rep.Table), c), "阳性");
            if (posCol != null)
                exam.Fields["positive_flag"] =
                    $"(SELECT MAX({Dialects.FlagFrom("lk." + posCol, "positive")}) FROM {qRep} lk WHERE lk.{repFk} = {{{{t}}}}.{examId})";
        }

        void Fill(string field, string expr)
        {
            if (!rep.Fields.ContainsKey(field)) rep.Fields[field] = expr;
        }

        // 反过来也一样：超声这套库把"阴阳性"放在检查表，报告表里没有。
        // 报告工作量报表要按报告算阳性率，那就从检查表那边取回来。
        if (!rep.Fields.ContainsKey("positive_flag") && exam.Fields.TryGetValue("positive_flag", out var examPos))
        {
            var posCol = FindCol(examCols, "POSITIVE_FLAG", "IS_POSITIVE", "POSITIVE", "ISPOS", "RESULT_FLAG", "POS_FLAG");
            if (posCol == null && Comment != null)
                posCol = FindColByComment(examCols, c => Comment(new SchemaReader.TableInfo(exam.Schema, exam.Table), c), "阳性", "阴阳");
            if (posCol != null && !string.IsNullOrWhiteSpace(examPos))
                Fill("positive_flag",
                    $"(SELECT MAX({Dialects.FlagFrom("lk." + posCol, "positive")}) FROM {qExam} lk WHERE lk.{examId} = {{{{t}}}}.{repFk})");
        }

        var modCol = BestCol(examCols, LogicalModel.Field("exam", "modality")!);
        if (modCol != null)
            Fill("modality", $"(SELECT MAX(lk.{modCol}) FROM {qExam} lk WHERE lk.{examId} = {{{{t}}}}.{repFk})");

        var emgCol = FindCol(examCols, "IS_EMERGENCY", "EMERGENCY_FLAG", "EMERGENCY", "IS_EMERG");
        if (emgCol != null)
            Fill("emergency_flag", $"(SELECT MAX({Dialects.FlagFrom("lk." + emgCol, "emergency")}) FROM {qExam} lk WHERE lk.{examId} = {{{{t}}}}.{repFk})");

        var etCol = BestCol(examCols, LogicalModel.Field("exam", "exam_time")!);
        if (etCol != null)
            Fill("exam_time", $"(SELECT MAX(lk.{etCol}) FROM {qExam} lk WHERE lk.{examId} = {{{{t}}}}.{repFk})");

        var pnCol = BestCol(examCols, LogicalModel.Field("exam", "patient_name")!);
        if (pnCol != null)
            Fill("patient_name", $"(SELECT MAX(lk.{pnCol}) FROM {qExam} lk WHERE lk.{examId} = {{{{t}}}}.{repFk})");

        // 报告侧存的往往只是检查主键（EXAM_ID），报表要的是检查号（EXAM_NO），这里换成子查询取真号
        var examNoCol = BestCol(examCols, LogicalModel.Field("exam", "exam_no")!);
        if (examNoCol != null)
            rep.Fields["exam_no"] =
                $"(SELECT MAX(lk.{examNoCol}) FROM {qExam} lk WHERE lk.{examId} = {{{{t}}}}.{repFk})";

        // 报告科室：报告表通常只有检查主键，科室要去检查表再关联科室表
        var examDeptCol = FindCol(examCols, "APPLY_DEPT_ID", "DEPARTMENT_ID", "DEPT_ID", "DEPTID", "KS_ID");
        if (examDeptCol != null && !rep.Fields.ContainsKey("report_dept"))
        {
            var deptTbl = tables.FirstOrDefault(t => Norm(t.Name).Contains("DEPT"));
            if (deptTbl != null)
            {
                var deptCols = Cols(deptTbl);
                var deptName = FindCol(deptCols, "DEPT_NAME", "NAME", "KSMC");
                var deptId = FindCol(deptCols, "ID", "DEPT_ID", "CODE");
                if (deptName != null && deptId != null)
                {
                    var qt = string.IsNullOrWhiteSpace(deptTbl.Schema) ? deptTbl.Name : deptTbl.Schema + "." + deptTbl.Name;
                    rep.Fields["report_dept"] =
                        $"(SELECT MAX(lk2.{deptName}) FROM {qt} lk2 WHERE lk2.{deptId} = " +
                        $"(SELECT MAX(lk1.{examDeptCol}) FROM {qExam} lk1 WHERE lk1.{examId} = {{{{t}}}}.{repFk}))";
                }
            }
        }

        if (!rep.Fields.ContainsKey("tat_minutes"))
        {
            var rt = rep.Fields.GetValueOrDefault("report_time");
            var et = rep.Fields.GetValueOrDefault("exam_time");
            if (rt != null && et != null)
                rep.Fields["tat_minutes"] = Dialects.MinutesBetween(p.Provider, et, rt);
        }
    }

    private static SchemaReader.TableInfo? PickTable(List<SchemaReader.TableInfo> tables, LogicalEntityDef def,
        Func<SchemaReader.TableInfo, List<string>> Cols, Func<SchemaReader.TableInfo, bool> HasRows,
        Func<SchemaReader.TableInfo, string, string?>? Comment = null)
    {
        var cands = new List<(SchemaReader.TableInfo T, int Score)>();
        foreach (var t in tables)
        {
            var n = U(t.Name);
            int score = 0;
            for (int i = 0; i < def.TableHints.Length; i++)
            {
                var h = def.TableHints[i];
                if (n == h) score = Math.Max(score, 200 - i);
                else if (n.Contains(h)) score = Math.Max(score, 150 - i * 5);
            }
            if (def.Key == "exam" && (n.Contains("REPORT") || n.Contains("DIAG"))) score -= 60;
            if (def.Key == "report" && n.Contains("EXAM") && !n.Contains("REPORT")) score -= 30;
            if (score >= 60) cands.Add((t, score));
        }
        if (cands.Count == 0) return null;

        // 只看表名会被撞名表带偏：医院库里 ICNRIS_EXAM / ICNRIS_EIS_EXAM / ICNRIS_EXAM_BG
        // 结构几乎一样，真正的主表是"能对上最多标准字段、而且里面有数据"的那张。
        var scored = new List<(SchemaReader.TableInfo T, int Score)>();
        foreach (var (t, nameScore) in cands)
        {
            var cols = Cols(t);
            if (cols.Count == 0) continue;
            int hits = 0;
            Func<string, string?>? cm = Comment == null ? null : c => Comment(t, c);
            foreach (var f in def.Fields)
            {
                if (f.Derived) continue;
                if (BestCol(cols, f, cm) != null) hits++;
            }
            scored.Add((t, nameScore + hits * 15));
        }
        if (scored.Count == 0) return cands[0].T;

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));

        // 只怀疑前三名：空表多半是接口留的空壳（EIS_/REPORTWL 这类常年 0 行）
        for (int i = 0; i < scored.Count && i < 3; i++)
            scored[i] = (scored[i].T, scored[i].Score + (HasRows(scored[i].T) ? 30 : -60));
        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        return scored[0].T;
    }

    private static string? BestCol(List<string> cols, LogicalField f, Func<string, string?>? comment = null)
    {
        int best = 0;
        string? hit = null;
        foreach (var syn in f.Synonyms)
        {
            var s = Norm(syn);
            foreach (var c in cols)
            {
                var cu = Norm(c);
                int score = cu == s ? 100
                    : cu.EndsWith(s) ? 60 + Math.Min(s.Length, 12)
                    : cu.StartsWith(s) ? 55 + Math.Min(s.Length, 12)
                    : cu.Contains(s) ? 40 + Math.Min(s.Length, 12)
                    : 0;
                if (score > best) { best = score; hit = c; }
            }
        }

        // 中文备注是最硬的信号：字典里写「报告医生姓名」的列，比任何拼音缩写都可靠。
        // 只做包含匹配，避免「申请医生」和「报告医生」互相抢。
        if (comment != null && f.Label.Length > 0)
        {
            var label = Norm(f.Label);
            foreach (var c in cols)
            {
                var cm = comment(c);
                if (string.IsNullOrWhiteSpace(cm)) continue;
                var cn = Norm(cm);
                int score = cn == label ? 150
                    : cn.Contains(label) ? 120 + Math.Min(label.Length, 12)
                    : 0;
                if (score > best) { best = score; hit = c; }
            }
        }

        return best >= 50 ? hit : null;
    }

    private static string? FindCol(List<string> cols, params string[] keys)
    {
        foreach (var k in keys)
        {
            var exact = cols.FirstOrDefault(c => Norm(c) == Norm(k));
            if (exact != null) return exact;
        }
        // 第二遍按"整段相同或结尾相同"找：CHIS_JZH 这种名字里恰好含着 ISJZ，
        // 按包含关系会误判成急诊标志；但 CHIS_ID / IID 确实是以 ID 结尾的，要认。
        foreach (var k in keys)
        {
            var kn = Norm(k);
            var part = cols.FirstOrDefault(c =>
                Norm(c).EndsWith(kn, StringComparison.Ordinal) ||
                c.Split(new[] { '_', '.' }, StringSplitOptions.RemoveEmptyEntries)
                 .Any(t => Norm(t) == kn));
            if (part != null) return part;
        }
        return null;
    }

    /// <summary>列名归一化：医院库里 PATIENT_NAME / PatientName / PATIENTNAME 都当同一个。</summary>
    private static string Norm(string s) => s.Replace("_", "").ToUpperInvariant();

    /// <summary>
    /// 按中文备注找列。字典里物理列名常常是 CYXBZ 这种看不出意思的，只能靠备注认。
    /// 优先整格就是关键词的，其次包含关键词的（并要求备注里有"标记/标志"之类，避免把"阳性率"当成标记列）。
    /// </summary>
    public static string? FindColByComment(List<string> cols, Func<string, string?> comment, params string[] words)
    {
        foreach (var w in words)
        {
            var exact = cols.FirstOrDefault(c => (comment(c) ?? "").Trim().StartsWith(w, StringComparison.Ordinal));
            if (exact != null) return exact;
        }
        foreach (var w in words)
        {
            var part = cols.FirstOrDefault(c =>
            {
                var t = comment(c) ?? "";
                return t.Contains(w) && (t.Contains("标记") || t.Contains("标志") || t.Contains("是否") || t.Contains("标识"));
            });
            if (part != null) return part;
        }

        // 第三遍放宽松一点：备注就是"阴阳性""急诊类别"这种短词的也算。
        // 但要排掉"阳性率""阳性数"这类统计列，否则上报的是比率不是标记。
        foreach (var w in words)
        {
            var part = cols.FirstOrDefault(c =>
            {
                var t = (comment(c) ?? "").Trim();
                if (!t.Contains(w)) return false;
                return !Regex.IsMatch(t, "率|比例|占比|次数|总数|数量|时间");
            });
            if (part != null) return part;
        }
        return null;
    }

    /// <summary>猜"某字段要关联另一张表取名字"，例如申请科室、报告医生。</summary>
    private static void GuessLookup(SchemaReader reader, List<SchemaReader.TableInfo> tables, DataSourceDef src,
        Func<SchemaReader.TableInfo, List<string>> Cols, List<string> mainCols, EntityMapping em, string fieldKey,
        string[] idKeys, string[] dimTableKeys, string[] nameKeys, ref int aliasSeq)
    {
        // 已经按列名猜到了就不再覆盖（列名猜中的是直接列，优先保留）
        if (em.Fields.ContainsKey(fieldKey)) return;

        var idCol = FindCol(mainCols, idKeys);
        if (idCol == null) return;

        var dim = tables.FirstOrDefault(t =>
            dimTableKeys.Any(k => U(t.Name).Contains(k)) && U(t.Name) != U(em.Table));
        if (dim == null) return;

        var dimCols = Cols(dim);
        if (dimCols.Count == 0) return;

        var nameCol = FindCol(dimCols, nameKeys);
        if (nameCol == null) return;

        var dimId = FindCol(dimCols, "ID", U(dim.Name) + "_ID", "CODE");
        if (dimId == null) return;

        var alias = "lk" + aliasSeq++;
        var dimTable = string.IsNullOrWhiteSpace(dim.Schema) ? dim.Name : dim.Schema + "." + dim.Name;
        em.Fields[fieldKey] =
            $"(SELECT {alias}.{nameCol} FROM {dimTable} {alias} WHERE {alias}.{dimId} = {{{{t}}}}.{idCol})";
    }
}
