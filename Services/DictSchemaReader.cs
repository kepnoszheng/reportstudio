using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 把导入的数据字典当成"假数据库"来读：表名、字段名来自文档，不连任何库。
///
/// 这样 ProfileGuesser 一行都不用改——它只调 Tables / Columns / HasAnyRow，
/// 换成字典实现后，识别逻辑照旧跑，现场没有连接权限也能出映射和 SQL。
/// </summary>
public class DictSchemaReader : SchemaReader
{
    private readonly List<DictTable> _tables;

    public DictSchemaReader(List<DictTable> tables)
    {
        // 只让勾上的表参与识别；没勾的留在字典里备查，但不喂给识别器和模型
        _tables = (tables ?? new List<DictTable>()).Where(t => t.Enabled).ToList();
    }

    /// <summary>拿字典里的中文逻辑名和字段备注，给识别当额外的语义信号。</summary>
    public DictTable? Find(string table) => _tables.FirstOrDefault(t =>
        string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(t.Schema + "." + t.Name, table, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(t.Comment, table, StringComparison.OrdinalIgnoreCase));

    public override List<TableInfo> Tables(DataSourceDef src) =>
        _tables.Select(t => new TableInfo(t.Schema, t.Name)).ToList();

    public override List<string> Columns(DataSourceDef src, string table)
    {
        var t = Find(table);
        return t?.Columns.Select(c => c.Name).ToList() ?? new List<string>();
    }

    public override string? ColumnComment(DataSourceDef src, string table, string column)
    {
        var t = Find(table);
        var c = t?.Columns.FirstOrDefault(x => string.Equals(x.Name, column, StringComparison.OrdinalIgnoreCase));
        return c?.Comment;
    }

    /// <summary>
    /// 字典里没有行数信息。返回 true 是有意的：
    /// ProfileGuesser 的规则是"探不到就当有数据"，这样空壳判断不会误伤。
    /// </summary>
    public override bool HasAnyRow(DataSourceDef src, string qualifiedTable) => true;
}
