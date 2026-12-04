using System.Text;

namespace Metarill.Core.Metadata;

/// <summary>元数据、生成契约及持久表单绑定共用的命名规则。</summary>
public static class MetadataNames
{
    /// <summary>识别元数据中使用约定名称的主键、删除标记、审计和项目字段。</summary>
    public static bool IsSystemColumn(string name) => name is
        "id" or "delete_no" or "insert_time" or "update_time" or
        "insert_manager_id" or "update_manager_id" or "insert_manager_name" or "update_manager_name" or
        "insert_manager_real_name" or "update_manager_real_name" or "insert_user_name" or "update_user_name" or
        "yz_project_id" or "yz_project_name";

    /// <summary>原单值外键缺显式目标时先使用 joinTable，再使用列名的 _id 前缀。</summary>
    public static string LegacySingleTargetName(ColumnMetadata column)
    {
        var joinTable = column.Extra.GetValueOrDefault("joinTable").ToString();
        if (!string.IsNullOrWhiteSpace(joinTable)) return joinTable;
        return column.ColumnName.EndsWith("_id", StringComparison.Ordinal) ? column.ColumnName[..^3] : "";
    }

    /// <summary>使用原生成规则转换类型成员名。</summary>
    public static string Pascal(string value)=>string.Concat(value.Split('_',StringSplitOptions.RemoveEmptyEntries)
        .Select(part=>char.ToUpperInvariant(part[0])+part[1..]));

    /// <summary>复现原 Java 规则字段名，先转小写，再将下划线后的字符大写。</summary>
    public static string OriginalRuleFieldName(string value)
    {
        var lower=value.ToLowerInvariant();
        var result=new StringBuilder(lower.Length);
        for(var index=0;index<lower.Length;index++)
        {
            if(lower[index]!='_')result.Append(lower[index]);
            else if(++index<lower.Length)result.Append(char.ToUpperInvariant(lower[index]));
        }
        return result.ToString();
    }

    /// <summary>返回生成表单实际使用的 JSON 驼峰名。</summary>
    public static string Camel(string value)
    {
        var name=Pascal(value);
        return char.ToLowerInvariant(name[0])+name[1..];
    }
}
