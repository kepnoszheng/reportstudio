namespace ReportBox.Models;

/// <summary>支持的目标数据库类型。</summary>
public static class DbProviders
{
    public const string SqlServer = "SqlServer";
    public const string Oracle = "Oracle";
    public const string MySql = "MySql";
    public const string PostgreSql = "PostgreSql";
    public const string Sqlite = "Sqlite";

    public static readonly string[] All = { SqlServer, Oracle, MySql, PostgreSql, Sqlite };

    public static string Label(string provider) => provider switch
    {
        SqlServer => "SQL Server",
        Oracle => "Oracle",
        MySql => "MySQL",
        PostgreSql => "PostgreSQL",
        Sqlite => "SQLite",
        _ => provider
    };

    /// <summary>各库的连接串示例，页面上直接给实施抄。</summary>
    public static string Sample(string provider) => provider switch
    {
        SqlServer => "Server=10.0.0.10;Database=RIS;User Id=ris_reader;Password=***;TrustServerCertificate=True",
        Oracle => "User Id=ris_reader;Password=***;Data Source=10.0.0.10:1521/ORCL",
        MySql => "Server=10.0.0.10;Port=3306;Database=ris;User ID=ris_reader;Password=***",
        PostgreSql => "Host=10.0.0.10;Port=5432;Database=ris;Username=ris_reader;Password=***",
        Sqlite => "Data Source=demo.db",
        _ => ""
    };
}

/// <summary>一个目标数据源（医院库）。</summary>
public class DataSourceDef
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Provider { get; set; } = DbProviders.Sqlite;
    public string ConnectionString { get; set; } = "";
    public bool IsDefault { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>把密码打码，列表页展示用。</summary>
    public string MaskedConnection
    {
        get
        {
            if (string.IsNullOrEmpty(ConnectionString)) return "";
            return System.Text.RegularExpressions.Regex.Replace(
                ConnectionString, @"(?i)(password|pwd)\s*=\s*[^;]*", "$1=***");
        }
    }
}

/// <summary>SQL 模式下的查询参数。</summary>
public class ReportParam
{
    public string Name { get; set; } = "";
    public string Label { get; set; } = "";
    public string Type { get; set; } = "text";   // text / date
    public string? Default { get; set; }
}

/// <summary>一张报表。</summary>
public class ReportDef
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "未分类";
    public string Description { get; set; } = "";
    public int SourceId { get; set; }

    /// <summary>绑定的映射配置；0 表示直接用原生 SQL，不做语义编译。</summary>
    public int ProfileId { get; set; }

    public string SqlText { get; set; } = "";
    public string ParamJson { get; set; } = "";

    /// <summary>版式模板 JSON（只管样式，不管取数）；空表示用默认版式。</summary>
    public string LayoutJson { get; set; } = "";
    public bool IsPublished { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>执行结果。</summary>
public class ReportResult
{
    public List<string> Columns { get; set; } = new();
    public List<object?[]> Rows { get; set; } = new();
    public string Sql { get; set; } = "";
    public bool Truncated { get; set; }
    public long ElapsedMs { get; set; }
    public Dictionary<string, string> ParamsUsed { get; set; } = new();
}

/// <summary>内置报表模板：一段 SQL 骨架 + 说明，实施导入后改成自己医院的表名。</summary>
public class ReportTemplate
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "模板";
    public string Description { get; set; } = "";
    public string SqlText { get; set; } = "";
    public List<ReportParam> Params { get; set; } = new();
}
