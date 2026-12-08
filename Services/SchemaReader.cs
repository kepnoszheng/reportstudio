using System.Data.Common;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 读取目标库的表与字段，供可视化构建器用。
/// 各库没有统一的 Schema API，这里按 provider 写了几段等价的元数据查询。
/// </summary>
public class SchemaReader
{
    public record TableInfo(string Schema, string Name);

    public virtual List<TableInfo> Tables(DataSourceDef src)
    {
        // Oracle 走 USER_TABLES：只看当前账号自己的表。
        // 用 ALL_TABLES 在医院库里会把 CTXSYS/MDSYS/OLAPSYS 的上百张系统表一起捞出来，
        // 识别会被这些 DR$/OGIS_ 垃圾表淹没。
        var sql = src.Provider switch
        {
            DbProviders.SqlServer =>
                "SELECT TABLE_SCHEMA, TABLE_NAME FROM INFORMATION_SCHEMA.TABLES " +
                "WHERE TABLE_TYPE='BASE TABLE' AND TABLE_SCHEMA NOT IN ('sys','INFORMATION_SCHEMA') ORDER BY TABLE_NAME",
            DbProviders.Oracle =>
                "SELECT USER AS OWNER, TABLE_NAME FROM USER_TABLES " +
                "WHERE TABLE_NAME NOT LIKE 'DR$%' AND TABLE_NAME NOT LIKE 'BIN$%' " +
                "AND TABLE_NAME NOT LIKE 'MVIEW$%' AND TABLE_NAME NOT LIKE 'MLOG$%' ORDER BY TABLE_NAME",
            DbProviders.MySql =>
                "SELECT TABLE_SCHEMA, TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_NAME",
            DbProviders.PostgreSql =>
                "SELECT table_schema, table_name FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') ORDER BY table_name",
            _ => "SELECT 'main', name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name"
        };

        var list = ReadTables(src, sql);

        // 只读账号直接连到别人 schema 时 USER_TABLES 是空的，这时退回 ALL_TABLES，
        // 但把系统 schema 全部排掉。
        if (list.Count == 0 && src.Provider == DbProviders.Oracle)
        {
            list = ReadTables(src,
                "SELECT OWNER, TABLE_NAME FROM ALL_TABLES WHERE OWNER NOT IN " +
                "('SYS','SYSTEM','CTXSYS','MDSYS','OLAPSYS','XDB','WMSYS','EXFSYS','ORDSYS','ORDDATA'," +
                "'SYSMAN','DBSNMP','OUTLN','APPQOSSYS','DVSYS','LBACSYS','AUDSYS','GSMADMIN_INTERNAL') " +
                "AND TABLE_NAME NOT LIKE 'DR$%' ORDER BY TABLE_NAME");
        }
        return list;
    }

    private static List<TableInfo> ReadTables(DataSourceDef src, string sql)
    {
        var list = new List<TableInfo>();
        using var conn = DbFactory.Create(src);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 15;
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new TableInfo(r.IsDBNull(0) ? "" : r.GetString(0), r.GetString(1)));
        return list;
    }

    /// <summary>
    /// 表里到底有没有数据。医院库里同一套表常有 EIS_/PIS_/RPT_ 多个前缀的副本，
    /// 真正在用的是有数据那张，空壳表全是一模一样的结构 —— 只靠表名分不开。
    /// ROWNUM/TOP 1 探测，大表上也是常数代价。
    /// </summary>
    public virtual bool HasAnyRow(DataSourceDef src, string qualifiedTable)
    {
        var sql = src.Provider switch
        {
            DbProviders.Oracle => $"SELECT COUNT(*) FROM (SELECT 1 FROM {qualifiedTable} WHERE ROWNUM <= 1)",
            DbProviders.SqlServer => $"SELECT COUNT(*) FROM (SELECT TOP 1 1 AS x FROM {qualifiedTable}) z",
            _ => $"SELECT COUNT(*) FROM (SELECT 1 FROM {qualifiedTable} LIMIT 1) z"
        };
        using var conn = DbFactory.Create(src);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 10;
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0) > 0;
    }

    /// <summary>
    /// 字段的中文备注。连库时拿不到（Oracle/SQL Server 都得额外查注释表，很多库压根没写），
    /// 数据字典导入时能拿到——这是识别准确率最高的一路信号。
    /// </summary>
    public virtual string? ColumnComment(DataSourceDef src, string table, string column) => null;

    public virtual List<string> Columns(DataSourceDef src, string table)
    {
        var sql = src.Provider switch
        {
            DbProviders.Oracle =>
                "SELECT COLUMN_NAME FROM ALL_TAB_COLUMNS WHERE TABLE_NAME = :t ORDER BY COLUMN_ID",
            DbProviders.SqlServer =>
                "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @t ORDER BY ORDINAL_POSITION",
            DbProviders.MySql =>
                "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = @t ORDER BY ORDINAL_POSITION",
            DbProviders.PostgreSql =>
                "SELECT column_name FROM information_schema.columns WHERE table_name = @t ORDER BY ordinal_position",
            _ =>
                "SELECT name FROM pragma_table_info(@t)"
        };

        var list = new List<string>();
        using var conn = DbFactory.Create(src);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 15;
        DbFactory.CreateParameter(cmd, "t", table, src.Provider);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }
}
