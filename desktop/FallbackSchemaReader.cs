using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 先问数据库，问不到就用上次导入的字典。
///
/// 现场最常见的情况是：SQL 要在家/办公室里写，医院库连不上；
/// 或者库能连但账号只有 SELECT 权限、查不到系统视图。
/// 这两种时候都不该让"表结构"变空 —— 导入过的字典一直在本地，直接拿来用。
/// </summary>
public class FallbackSchemaReader : SchemaReader
{
    private readonly SchemaReader _live;
    private readonly DictSchemaReader? _dict;

    // 连不上过一次就别每次都去撞（Oracle 那条连接要等好几秒才报错）
    private DateTime _liveDeadUntil = DateTime.MinValue;

    public FallbackSchemaReader(SchemaReader live, SchemaDict? dict)
    {
        _live = live;
        _dict = dict == null ? null : new DictSchemaReader(dict.Tables);
        Dict = dict;
    }

    public SchemaDict? Dict { get; }

    private bool TryLive<T>(Func<T> call, out T result)
    {
        result = default!;
        if (DateTime.Now < _liveDeadUntil) return false;
        try
        {
            result = call();
            return true;
        }
        catch
        {
            _liveDeadUntil = DateTime.Now.AddMinutes(2);
            return false;
        }
    }

    public override List<TableInfo> Tables(DataSourceDef src)
    {
        if (TryLive(() => _live.Tables(src), out var live) && live.Count > 0) return live;
        return _dict?.Tables(src) ?? new List<TableInfo>();
    }

    public override List<string> Columns(DataSourceDef src, string table)
    {
        if (TryLive(() => _live.Columns(src, table), out var live) && live.Count > 0) return live;
        return _dict?.Columns(src, table) ?? new List<string>();
    }

    public override string? ColumnComment(DataSourceDef src, string table, string column)
    {
        if (TryLive(() => _live.ColumnComment(src, table, column), out var c) && !string.IsNullOrWhiteSpace(c))
            return c;
        return _dict?.ColumnComment(src, table, column);
    }

    public override bool HasAnyRow(DataSourceDef src, string qualifiedTable)
    {
        if (TryLive(() => _live.HasAnyRow(src, qualifiedTable), out var has)) return has;
        return true;
    }
}
