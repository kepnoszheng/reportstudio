using Microsoft.Data.Sqlite;

namespace ReportBox.Services;

/// <summary>
/// 内置演示库：如果没有医院库可连，至少能跑通全流程。
/// 结构刻意做成最常见的 RIS 形态（检查 + 报告 + 医生 + 科室），
/// 模板 SQL 也基于它写，实施换成自己医院的表名即可。
/// </summary>
public static class DemoDb
{
    public static string Seed()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "demo.db");
        if (File.Exists(path) && new FileInfo(path).Length > 4096) return path;

        using var c = new SqliteConnection("Data Source=" + path);
        c.Open();

        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                DROP TABLE IF EXISTS Report;
                DROP TABLE IF EXISTS Exam;
                DROP TABLE IF EXISTS Doctor;
                DROP TABLE IF EXISTS Dept;

                CREATE TABLE Dept (Id INTEGER PRIMARY KEY, Name TEXT);
                CREATE TABLE Doctor (Id INTEGER PRIMARY KEY, Name TEXT, DeptId INTEGER);
                CREATE TABLE Exam (
                    Id INTEGER PRIMARY KEY, ExamNo TEXT, PatientName TEXT, Gender TEXT, Age INTEGER,
                    Modality TEXT, DeptId INTEGER, IsEmergency INTEGER, ExamTime TEXT);
                CREATE TABLE Report (
                    Id INTEGER PRIMARY KEY, ExamId INTEGER, AuthorId INTEGER, AuditorId INTEGER,
                    Status INTEGER, IsPositive INTEGER, IsConsultation INTEGER, IsDoubleSign INTEGER,
                    ModifyCount INTEGER, WriteMinutes INTEGER, SubmitTime TEXT, AuditTime TEXT);
                """;
            cmd.ExecuteNonQuery();
        }

        var depts = new[] { "急诊科", "内科", "外科", "骨科", "门诊", "体检中心" };
        var doctors = new[]
        {
            ("赵德明", 2), ("李静", 2), ("陈磊", 3), ("周晓阳", 4),
            ("沈志明", 1), ("王强", 5), ("赵敏", 3), ("孙丽", 6)
        };
        var modalities = new[] { "DR", "CT", "MR", "US", "RF", "NM" };

        using var tx = c.BeginTransaction();

        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO Dept (Id, Name) VALUES (@i, @n)";
            var pi = cmd.CreateParameter(); pi.ParameterName = "@i"; cmd.Parameters.Add(pi);
            var pn = cmd.CreateParameter(); pn.ParameterName = "@n"; cmd.Parameters.Add(pn);
            for (int i = 0; i < depts.Length; i++)
            {
                pi.Value = i + 1; pn.Value = depts[i];
                cmd.ExecuteNonQuery();
            }
        }

        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO Doctor (Id, Name, DeptId) VALUES (@i, @n, @d)";
            var pi = cmd.CreateParameter(); pi.ParameterName = "@i"; cmd.Parameters.Add(pi);
            var pn = cmd.CreateParameter(); pn.ParameterName = "@n"; cmd.Parameters.Add(pn);
            var pd = cmd.CreateParameter(); pd.ParameterName = "@d"; cmd.Parameters.Add(pd);
            for (int i = 0; i < doctors.Length; i++)
            {
                pi.Value = i + 1; pn.Value = doctors[i].Item1; pd.Value = doctors[i].Item2;
                cmd.ExecuteNonQuery();
            }
        }

        var rand = new Random(20261204);
        var today = DateTime.Today;
        var surnames = new[] { "张", "王", "李", "赵", "陈", "刘", "杨", "黄", "周", "吴" };
        var givens = new[] { "伟", "芳", "娜", "敏", "静", "强", "磊", "洋", "勇", "艳" };

        // 报告时间必须挂在对应检查上，否则「出报告时长」这种指标算出来是乱的
        var examTimes = new Dictionary<int, DateTime>();

        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Exam (Id, ExamNo, PatientName, Gender, Age, Modality, DeptId, IsEmergency, ExamTime)
                VALUES (@id, @no, @pn, @g, @age, @m, @d, @e, @t)
                """;
            var ps = new[] { "@id", "@no", "@pn", "@g", "@age", "@m", "@d", "@e", "@t" }
                .Select(n => { var p = cmd.CreateParameter(); p.ParameterName = n; cmd.Parameters.Add(p); return p; }).ToArray();

            for (int i = 1; i <= 320; i++)
            {
                var dayOffset = rand.Next(0, 90);
                var examTime = today.AddDays(-dayOffset).AddHours(8 + rand.Next(0, 10)).AddMinutes(rand.Next(0, 60));
                ps[0].Value = i;
                ps[1].Value = $"EX{examTime:yyyyMMdd}{i:D3}";
                ps[2].Value = surnames[rand.Next(surnames.Length)] + givens[rand.Next(givens.Length)];
                ps[3].Value = rand.Next(2) == 0 ? "男" : "女";
                ps[4].Value = rand.Next(18, 82);
                ps[5].Value = modalities[rand.Next(modalities.Length)];
                ps[6].Value = rand.Next(1, depts.Length + 1);
                ps[7].Value = rand.Next(100) < 15 ? 1 : 0;
                ps[8].Value = examTime.ToString("yyyy-MM-dd HH:mm:ss");
                examTimes[i] = examTime;
                cmd.ExecuteNonQuery();
            }
        }

        using (var cmd = c.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO Report (Id, ExamId, AuthorId, AuditorId, Status, IsPositive, IsConsultation,
                                    IsDoubleSign, ModifyCount, WriteMinutes, SubmitTime, AuditTime)
                VALUES (@id, @e, @a, @u, 2, @p, @c, @ds, @mc, @wm, @st, @at)
                """;
            var ps = new[] { "@id", "@e", "@a", "@u", "@p", "@c", "@ds", "@mc", "@wm", "@st", "@at" }
                .Select(n => { var p = cmd.CreateParameter(); p.ParameterName = n; cmd.Parameters.Add(p); return p; }).ToArray();

            for (int i = 1; i <= 320; i++)
            {
                if (rand.Next(100) < 6) continue;   // 少量检查还没出报告

                var examTime = examTimes[i];
                var submit = examTime.AddMinutes(rand.Next(20, 260));
                ps[0].Value = i;
                ps[1].Value = i;
                ps[2].Value = rand.Next(1, 5);          // 报告医生 1-4
                ps[3].Value = rand.Next(5, 8);          // 审核医生 5-7
                ps[4].Value = rand.Next(100) < 38 ? 1 : 0;
                ps[5].Value = rand.Next(100) < 8 ? 1 : 0;
                ps[6].Value = rand.Next(100) < 5 ? 1 : 0;
                ps[7].Value = rand.Next(100) < 12 ? rand.Next(1, 4) : 0;
                ps[8].Value = (int)(submit - examTime).TotalMinutes;
                ps[9].Value = submit.ToString("yyyy-MM-dd HH:mm:ss");
                ps[10].Value = submit.AddMinutes(rand.Next(5, 120)).ToString("yyyy-MM-dd HH:mm:ss");
                cmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
        return path;
    }
}
