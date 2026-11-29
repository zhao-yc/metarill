namespace Metarill.Core.Metadata;

/// <summary>候选条件的表单变量共用原路径与逻辑类型规则。</summary>
public static class RelationConditionForm
{
    public const string Prefix = "formParameters.";

    /// <summary>路径只接受当前对象的属性或以原表名为首段的属性。</summary>
    public static bool MatchesOwner(string[] path, string tableName) =>
        path.Length == 1 || path.Length == 2 && tableName.Trim('_').Length > 0 && path[0] == MetadataNames.Camel(tableName);

    /// <summary>整数宽度可不同，表单变量和候选比较列必须使用同类参数。</summary>
    public static bool TypesMatch(string source, string target) =>
        Family(source) is { } kind && kind == Family(target);

    /// <summary>沿生成计划支持的标量类型登记比较类别。</summary>
    private static string? Family(string type) => type.ToLowerInvariant() switch
    {
        "id" or "long" or "int64" or "bigint" or "integer" or "int" or "int32" => "integer",
        "string" or "text" or "varchar" => "string",
        "decimal" or "money" or "number" => "decimal",
        "double" => "double",
        "date" or "datetime" or "timestamp" => "date",
        "time" => "time",
        "bool" or "boolean" => "bool",
        _ => null
    };
}
