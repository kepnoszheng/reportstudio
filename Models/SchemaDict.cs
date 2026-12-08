using System.Text;

namespace ReportBox.Models;

/// <summary>从数据字典文档里解析出来的一张表。</summary>
public class DictTable
{
    /// <summary>物理表名，例如 ICNRIS_DENGJI_RUNPARAM</summary>
    public string Name { get; set; } = "";

    /// <summary>中文逻辑名，例如「放射登记基础数据表」——比英文表名有用得多</summary>
    public string Comment { get; set; } = "";

    public string Schema { get; set; } = "";
    public List<DictColumn> Columns { get; set; } = new();

    /// <summary>是否参与识别。字典里常常几百张表，只勾真正用得上的那十几张。</summary>
    public bool Enabled { get; set; } = true;
}

public class DictColumn
{
    public string Name { get; set; } = "";

    /// <summary>拼回来的完整类型，例如 VARCHAR2(40) / NUMBER(22,0)</summary>
    public string Type { get; set; } = "";

    public bool Nullable { get; set; } = true;

    /// <summary>中文备注，例如「报告医生姓名」</summary>
    public string Comment { get; set; } = "";
}

/// <summary>一份导入的数据字典。</summary>
public class SchemaDict
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public List<DictTable> Tables { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public int ColumnCount => Tables.Sum(t => t.Columns.Count);
}
