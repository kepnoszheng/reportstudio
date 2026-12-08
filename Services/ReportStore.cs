using System.Text.Json;
using Microsoft.Data.Sqlite;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 报表工具自己的元数据库（SQLite）：数据源配置 + 报表定义。
/// 和医院库完全分离，工具换地方部署只要带走 reportbox.db 就行。
/// </summary>
public class ReportStore
{
    private readonly string _conn;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ReportStore(IConfiguration cfg)
    {
        _conn = cfg.GetConnectionString("Meta") ?? "Data Source=reportbox.db";
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_conn);
        c.Open();
        return c;
    }

    /// <summary>老库平滑升级：缺列就补上，不动已有数据。</summary>
    private static void EnsureColumn(SqliteConnection c, string table, string column, string ddl)
    {
        using var check = c.CreateCommand();
        check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'";
        if (Convert.ToInt32(check.ExecuteScalar()) > 0) return;

        using var alter = c.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {ddl}";
        alter.ExecuteNonQuery();
    }

    // ---------------- 初始化 ----------------

    public void Init()
    {
        using var c = Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS DataSources (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Provider TEXT NOT NULL,
                    ConnectionString TEXT NOT NULL,
                    IsDefault INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS Reports (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Code TEXT NOT NULL UNIQUE,
                    Name TEXT NOT NULL,
                    Category TEXT NOT NULL DEFAULT '未分类',
                    Description TEXT NOT NULL DEFAULT '',
                    SourceId INTEGER NOT NULL,
                    ProfileId INTEGER NOT NULL DEFAULT 0,
                    SqlText TEXT NOT NULL DEFAULT '',
                    ParamJson TEXT NOT NULL DEFAULT '',
                    LayoutJson TEXT NOT NULL DEFAULT '',
                    IsPublished INTEGER NOT NULL DEFAULT 1,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS SchemaDicts (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Source TEXT NOT NULL DEFAULT '',
                    TableCount INTEGER NOT NULL DEFAULT 0,
                    ColumnCount INTEGER NOT NULL DEFAULT 0,
                    Json TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        // 老库升级：早期版本没有 ProfileId（映射配置）这一列
        EnsureColumn(c, "Reports", "ProfileId", "INTEGER NOT NULL DEFAULT 0");
        // 版式模板：老库没有这一列，升级时补上，已有报表自动按默认版式渲染
        EnsureColumn(c, "Reports", "LayoutJson", "TEXT NOT NULL DEFAULT ''");

        // 首次启动：内置一个演示数据源（demo.db），保证开箱就有东西可查
        if (!Sources().Any())
        {
            var demo = DemoDb.Seed();
            AddSource(new DataSourceDef
            {
                Name = "演示库（内置 RIS 结构）",
                Provider = DbProviders.Sqlite,
                ConnectionString = "Data Source=" + demo,
                IsDefault = true
            });
        }
    }

    // ---------------- 数据源 ----------------

    public List<DataSourceDef> Sources()
    {
        var list = new List<DataSourceDef>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Provider, ConnectionString, IsDefault, CreatedAt FROM DataSources ORDER BY Id";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new DataSourceDef
            {
                Id = r.GetInt32(0),
                Name = r.GetString(1),
                Provider = r.GetString(2),
                ConnectionString = r.GetString(3),
                IsDefault = r.GetInt32(4) != 0,
                CreatedAt = DateTime.TryParse(r.GetString(5), out var d) ? d : DateTime.Now
            });
        }
        return list;
    }

    public DataSourceDef? GetSource(int id) => Sources().FirstOrDefault(s => s.Id == id);

    public DataSourceDef DefaultSource() => Sources().FirstOrDefault(s => s.IsDefault) ?? Sources().First();

    public int AddSource(DataSourceDef s)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO DataSources (Name, Provider, ConnectionString, IsDefault, CreatedAt)
            VALUES (@n, @p, @cs, @d, @t);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("@n", s.Name);
        cmd.Parameters.AddWithValue("@p", s.Provider);
        cmd.Parameters.AddWithValue("@cs", s.ConnectionString);
        cmd.Parameters.AddWithValue("@d", s.IsDefault ? 1 : 0);
        cmd.Parameters.AddWithValue("@t", DateTime.Now.ToString("s"));
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void DeleteSource(int id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM DataSources WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetDefaultSource(int id)
    {
        using var c = Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "UPDATE DataSources SET IsDefault = 0";
            cmd.ExecuteNonQuery();
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "UPDATE DataSources SET IsDefault = 1 WHERE Id = @id";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>测试连接：只做一次 SELECT 1，不做任何改动。</summary>
    public (bool Ok, string Message, long Ms) TestSource(DataSourceDef s)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var conn = DbFactory.Create(s);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = s.Provider == DbProviders.Oracle ? "SELECT 1 FROM DUAL" : "SELECT 1";
            cmd.CommandTimeout = 8;
            cmd.ExecuteScalar();
            sw.Stop();
            return (true, $"连接成功（{DbProviders.Label(s.Provider)}，{sw.ElapsedMilliseconds} ms）", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return (false, "连接失败：" + ex.Message, sw.ElapsedMilliseconds);
        }
    }

    // ---------------- 报表 ----------------

    public List<ReportDef> Reports()
    {
        var list = new List<ReportDef>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Code, Name, Category, Description, SourceId, ProfileId, SqlText, ParamJson,
                   IsPublished, CreatedAt, UpdatedAt, LayoutJson
            FROM Reports ORDER BY Category, Name
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(Map(r));
        return list;
    }

    public ReportDef? Get(string code) => Reports().FirstOrDefault(x => x.Code == code);
    public ReportDef? GetById(int id) => Reports().FirstOrDefault(x => x.Id == id);

    private static ReportDef Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(0),
        Code = r.GetString(1),
        Name = r.GetString(2),
        Category = r.GetString(3),
        Description = r.GetString(4),
        SourceId = r.GetInt32(5),
        ProfileId = r.GetInt32(6),
        SqlText = r.GetString(7),
        ParamJson = r.GetString(8),
        IsPublished = r.GetInt32(9) != 0,
        CreatedAt = DateTime.TryParse(r.GetString(10), out var c1) ? c1 : DateTime.Now,
        UpdatedAt = DateTime.TryParse(r.GetString(11), out var c2) ? c2 : DateTime.Now,
        LayoutJson = r.GetString(12)
    };

    public void Save(ReportDef d)
    {
        var exist = Reports().FirstOrDefault(x => x.Code == d.Code && x.Id != d.Id);
        if (exist != null) throw new BusinessException($"报表编码已存在：{d.Code}");

        using var c = Open();
        using var cmd = c.CreateCommand();
        if (d.Id == 0)
        {
            cmd.CommandText = """
                INSERT INTO Reports (Code, Name, Category, Description, SourceId, ProfileId, SqlText, ParamJson,
                                     LayoutJson, IsPublished, CreatedAt, UpdatedAt)
                VALUES (@code, @name, @cat, @desc, @src, @pid, @sql, @pj, @lj, @pub, @c, @u)
                """;
            cmd.Parameters.AddWithValue("@c", DateTime.Now.ToString("s"));
        }
        else
        {
            cmd.CommandText = """
                UPDATE Reports SET Code=@code, Name=@name, Category=@cat, Description=@desc,
                    SourceId=@src, ProfileId=@pid, SqlText=@sql, ParamJson=@pj, LayoutJson=@lj,
                    IsPublished=@pub, UpdatedAt=@u
                WHERE Id=@id
                """;
            cmd.Parameters.AddWithValue("@id", d.Id);
        }
        cmd.Parameters.AddWithValue("@code", d.Code);
        cmd.Parameters.AddWithValue("@name", d.Name);
        cmd.Parameters.AddWithValue("@cat", d.Category);
        cmd.Parameters.AddWithValue("@desc", d.Description);
        cmd.Parameters.AddWithValue("@src", d.SourceId);
        cmd.Parameters.AddWithValue("@pid", d.ProfileId);
        cmd.Parameters.AddWithValue("@sql", d.SqlText);
        cmd.Parameters.AddWithValue("@pj", d.ParamJson);
        cmd.Parameters.AddWithValue("@lj", d.LayoutJson ?? "");
        cmd.Parameters.AddWithValue("@pub", d.IsPublished ? 1 : 0);
        cmd.Parameters.AddWithValue("@u", DateTime.Now.ToString("s"));
        cmd.ExecuteNonQuery();

        if (d.Id == 0)
        {
            using var q = c.CreateCommand();
            q.CommandText = "SELECT Id FROM Reports WHERE Code=@code";
            q.Parameters.AddWithValue("@code", d.Code);
            d.Id = Convert.ToInt32(q.ExecuteScalar());
        }
    }

    /// <summary>只更新版式，不动 SQL 和参数 —— 设计器保存走这条。</summary>
    public void SaveLayout(int id, string layoutJson)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE Reports SET LayoutJson=@lj, UpdatedAt=@u WHERE Id=@id";
        cmd.Parameters.AddWithValue("@lj", layoutJson ?? "");
        cmd.Parameters.AddWithValue("@u", DateTime.Now.ToString("s"));
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void Delete(int id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM Reports WHERE Id=@id";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public void SetPublished(int id, bool published)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE Reports SET IsPublished=@p, UpdatedAt=@u WHERE Id=@id";
        cmd.Parameters.AddWithValue("@p", published ? 1 : 0);
        cmd.Parameters.AddWithValue("@u", DateTime.Now.ToString("s"));
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    public List<ReportParam> Params(ReportDef d)
    {
        if (string.IsNullOrWhiteSpace(d.ParamJson)) return new();
        try { return JsonSerializer.Deserialize<List<ReportParam>>(d.ParamJson, Json) ?? new(); }
        catch { return new(); }
    }

    public string ParamsJson(List<ReportParam> ps) => JsonSerializer.Serialize(ps, Json);

    // ---------------- 数据字典（离线结构清单） ----------------

    public SchemaDict SaveDict(SchemaDict dict)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        var json = JsonSerializer.Serialize(dict.Tables, Json);
        if (dict.Id == 0)
        {
            cmd.CommandText = """
                INSERT INTO SchemaDicts (Name, Source, TableCount, ColumnCount, Json, CreatedAt)
                VALUES (@n, @s, @tc, @cc, @j, @t);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("@t", DateTime.Now.ToString("s"));
        }
        else
        {
            cmd.CommandText = "UPDATE SchemaDicts SET Name=@n, Json=@j, TableCount=@tc, ColumnCount=@cc WHERE Id=@id; SELECT @id;";
            cmd.Parameters.AddWithValue("@id", dict.Id);
        }
        cmd.Parameters.AddWithValue("@n", dict.Name);
        cmd.Parameters.AddWithValue("@s", dict.Source);
        cmd.Parameters.AddWithValue("@tc", dict.Tables.Count);
        cmd.Parameters.AddWithValue("@cc", dict.ColumnCount);
        cmd.Parameters.AddWithValue("@j", json);
        dict.Id = Convert.ToInt32(cmd.ExecuteScalar());
        return dict;
    }

    public List<SchemaDict> Dicts()
    {
        var list = new List<SchemaDict>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, Source, Json, CreatedAt FROM SchemaDicts ORDER BY Id DESC";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var d = new SchemaDict
            {
                Id = r.GetInt32(0),
                Name = r.GetString(1),
                Source = r.GetString(2),
                CreatedAt = DateTime.TryParse(r.GetString(4), out var t) ? t : DateTime.Now
            };
            try { d.Tables = JsonSerializer.Deserialize<List<DictTable>>(r.GetString(3), Json) ?? new(); }
            catch { d.Tables = new(); }
            list.Add(d);
        }
        return list;
    }

    public SchemaDict? GetDict(int id) => Dicts().FirstOrDefault(d => d.Id == id);

    public void DeleteDict(int id)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM SchemaDicts WHERE Id=@id";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }
}
