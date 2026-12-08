using ReportBox.Models;
using ReportBox.Services;

namespace ReportApp;

/// <summary>
/// 修旧映射：字典后来又改过（比如认出了"阴阳性"那列），但存着的映射还是几天前的，
/// 于是报表模板要的字段永远"还没对上"——提示完了用户也没法操作。
///
/// 这里按字典重认一遍，只补缺的，不动已有的：用户手动调过的地方一律保留。
/// </summary>
public static class ProfileRepair
{
    /// <summary>补完了返回 true（调用方负责存盘）。</summary>
    public static bool TopUp(MappingProfile profile, SchemaDict? dict, DataSourceDef src)
    {
        if (dict == null || dict.Tables.Count == 0) return false;

        // 只有这套映射确实是用这份字典认的才补，免得把超声字典的表塞进演示库
        var mine = profile.Entities
            .Where(e => !string.IsNullOrWhiteSpace(e.Table))
            .Select(e => e.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (mine.Count == 0) return false;
        if (!dict.Tables.Any(t => mine.Contains(t.Name))) return false;

        // 补进去的表达式要跟这套映射原来的库同一种写法，
        // 否则 Oracle 的映射里会混进 julianday()，拿去执行必报 ORA-00936
        var dialectSrc = new DataSourceDef
        {
            Id = src.Id,
            Name = src.Name,
            Provider = string.IsNullOrWhiteSpace(profile.Provider) ? src.Provider : profile.Provider,
            ConnectionString = src.ConnectionString
        };
        var guess = ProfileGuesser.Guess(dialectSrc, new DictSchemaReader(dict.Tables), profile.Name, profile.Code);
        bool changed = false;

        foreach (var em in guess.Entities)
        {
            var cur = profile.Entities.FirstOrDefault(x => x.Entity == em.Entity);
            if (cur == null)
            {
                profile.Entities.Add(em);
                changed = true;
                continue;
            }

            if (string.IsNullOrWhiteSpace(cur.Table) && !string.IsNullOrWhiteSpace(em.Table))
            {
                cur.Table = em.Table;
                cur.Schema = em.Schema;
                changed = true;
            }

            foreach (var kv in em.Fields)
            {
                if (!string.IsNullOrWhiteSpace(cur.Fields.GetValueOrDefault(kv.Key))) continue;
                cur.Fields[kv.Key] = kv.Value;
                changed = true;
            }
        }

        return changed;
    }
}
