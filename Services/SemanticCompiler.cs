using System.Text.RegularExpressions;
using ReportBox.Models;

namespace ReportBox.Services;

/// <summary>
/// 语义层编译器：把模板里的 {exam.patient_name} 换成医院库真实的 SQL 表达式。
///
/// 规则：
///   {exam}                → 物理表（含 schema）
///   {exam.patient_name}   → 该字段配置的表达式，{{t}} 代表本表
/// 展开后的 SQL 是标准 SQL，能直接在目标库跑，也还能手改。
/// </summary>
public static class SemanticCompiler
{
    private static readonly Regex FieldRef = new(@"\{\s*([a-z_]+)\s*\.\s*([a-z_0-9]+)\s*\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex EntityRef = new(@"\{\s*([a-z_]+)\s*\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool HasTokens(string sql) => !string.IsNullOrEmpty(sql) && sql.Contains('{');

    /// <summary>
    /// 编译。missing 收集缺失的字段中文名，用于给实施一句人话提示。
    ///
    /// 不是简单做文本替换，而是先把用到的字段展开成一层 CTE（相当于一个"标准视图"），
    /// 再让统计部分去查它。这样生成的 SQL 干净可读，实施看得懂也改得动。
    /// </summary>
    public static string Compile(string sql, MappingProfile? profile, List<string> missing)
    {
        if (!HasTokens(sql)) return sql;

        if (profile == null)
        {
            missing.Add("还没有识别这个库的结构（设置 · 库结构）");
            return sql;
        }

        // 按实体归集用到的字段，去重后再展开，避免同一个子查询在 SQL 里出现七八遍
        var used = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in FieldRef.Matches(sql))
        {
            var entity = m.Groups[1].Value.ToLowerInvariant();
            var field = m.Groups[2].Value.ToLowerInvariant();
            if (!used.TryGetValue(entity, out var list)) { list = new List<string>(); used[entity] = list; }
            if (!list.Contains(field)) list.Add(field);
        }

        var ctes = new List<string>();
        foreach (var (entity, fields) in used)
        {
            var em = profile.Entity(entity);
            if (em == null || string.IsNullOrWhiteSpace(em.Table))
            {
                var label = "实体 " + (LogicalModel.Get(entity)?.Label ?? entity);
                if (!missing.Contains(label)) missing.Add(label);
                continue;
            }

            var cols = new List<string>();
            foreach (var f in fields)
            {
                var expr = em.Expr(f);
                if (string.IsNullOrWhiteSpace(expr))
                {
                    var label = LogicalModel.Field(entity, f)?.Label ?? (entity + "." + f);
                    if (!missing.Contains(label)) missing.Add(label);

                    // 缺这一列不能让整张报表挂掉：占个空列，报表照出，这列留空。
                    // 比如医院库没有"修改次数"，医生要的报告工作量照样能看。
                    cols.Add($"CAST(NULL AS DECIMAL(18,2)) AS f_{f}");
                    continue;
                }
                cols.Add($"{expr} AS f_{f}");
            }
            if (cols.Count == 0) continue;

            ctes.Add($"v_{entity} AS (\n    SELECT {string.Join(",\n           ", cols)}\n    FROM {em.QualifiedTable}\n)");
        }

        sql = FieldRef.Replace(sql, m =>
            $"v_{m.Groups[1].Value.ToLowerInvariant()}.f_{m.Groups[2].Value.ToLowerInvariant()}");

        sql = EntityRef.Replace(sql, m =>
        {
            var entity = m.Groups[1].Value.ToLowerInvariant();
            if (profile.Entity(entity) == null || string.IsNullOrWhiteSpace(profile.Entity(entity)!.Table))
                return "/* 未映射 */ NULL";
            return "v_" + entity;
        });

        if (ctes.Count == 0) return sql;

        // 手写的 SQL 可能自己带 WITH，那就把标准视图追加在它后面
        var trimmed = sql.TrimStart();
        if (trimmed.StartsWith("WITH ", StringComparison.OrdinalIgnoreCase))
        {
            var idx = sql.IndexOf("WITH", StringComparison.OrdinalIgnoreCase) + 4;
            return sql[..idx] + " " + string.Join(",\n", ctes) + ",\n" + sql[idx..].TrimStart();
        }

        return "WITH " + string.Join(",\n", ctes) + "\n" + sql;
    }

    /// <summary>编译，缺字段直接抛业务异常，给实施一句人话。</summary>
    public static string CompileOrThrow(string sql, MappingProfile? profile)
    {
        var missing = new List<string>();
        var compiled = Compile(sql, profile, missing);
        if (missing.Count > 0)
            throw new BusinessException("以下字段还没有映射：" + string.Join("、", missing) +
                                        "。请到「映射配置」里补上，或改用原生 SQL。");
        return compiled;
    }

    /// <summary>检查某段逻辑 SQL 用到了哪些逻辑字段（模板详情页展示"需要哪些字段"）。</summary>
    public static List<string> Required(string sql)
    {
        var list = new List<string>();
        foreach (Match m in FieldRef.Matches(sql))
        {
            var label = LogicalModel.Field(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.ToLowerInvariant())?.Label
                        ?? m.Value;
            if (!list.Contains(label)) list.Add(label);
        }
        return list;
    }
}
