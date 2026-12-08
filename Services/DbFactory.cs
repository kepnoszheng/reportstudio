using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 按数据源类型创建连接，并把统一的 @参数 语法转成目标库能吃的写法。
/// 驱动都在 csproj 里引着，缺哪个库只会影响那个库，不影响其他库。
/// </summary>
public static class DbFactory
{
    public static DbConnection Create(DataSourceDef src)
    {
        DbConnection conn = src.Provider switch
        {
            DbProviders.SqlServer => new SqlConnection(src.ConnectionString),
            DbProviders.Oracle => new OracleConnection(src.ConnectionString),
            DbProviders.MySql => new MySqlConnection(src.ConnectionString),
            DbProviders.PostgreSql => new NpgsqlConnection(src.ConnectionString),
            DbProviders.Sqlite => new SqliteConnection(src.ConnectionString),
            _ => throw new BusinessException($"不支持的数据库类型：{src.Provider}")
        };
        return conn;
    }

    /// <summary>
    /// Oracle 的绑定变量名不能是保留字——SQL 里写 :from / :to / :level 会直接 ORA-01745。
    /// 统一加 p_ 前缀是唯一不会踩坑的写法，其他库保持原样。
    /// </summary>
    public static string ParamName(string name, string provider)
        => provider == DbProviders.Oracle ? "p_" + name : name;

    /// <summary>Oracle 只认 :name，其余库用 @name。</summary>
    public static string AdaptSql(string sql, string provider)
        => provider == DbProviders.Oracle
            ? Regex.Replace(sql, @"@([A-Za-z_][A-Za-z0-9_]*)",
                m => ":" + ParamName(m.Groups[1].Value, provider))
            : sql;

    public static DbParameter CreateParameter(DbCommand cmd, string name, object? value, string provider)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = provider == DbProviders.Oracle
            ? ":" + ParamName(name, provider)
            : "@" + name;
        p.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(p);
        return p;
    }

    /// <summary>Oracle 返回的列名是大写，展示时统一成写的样子即可，不做特殊处理。</summary>
    public static string ProviderDisplay(string provider) => DbProviders.Label(provider);
}

/// <summary>业务异常，统一转成页面提示。</summary>
public class BusinessException : Exception
{
    public BusinessException(string message) : base(message) { }
}
