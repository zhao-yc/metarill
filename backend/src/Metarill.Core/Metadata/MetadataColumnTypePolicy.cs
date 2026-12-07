namespace Metarill.Core.Metadata;

/// <summary>配置字段的逻辑类型存储规则；合法元数据不等于当前生成器已经支持该类型。</summary>
public static class MetadataColumnTypePolicy
{
    /// <summary>保持既有元数据类型，并允许生成器原已接受的double；不在此决定代码生成能力。</summary>
    public static bool IsSupportedLogicalType(string? value) => value is "int64" or "int32" or "string" or "decimal" or "double" or "date" or "time" or "datetime" or "bool" or "json" or "binary" or "point";

    /// <summary>只为未编辑类型的旧空物理值提供局部更新兼容；null、空白或钩子改值均不符合。</summary>
    public static bool CanPreserveLegacyEmptyPhysical(string? originalPhysical,string? originalLogical,bool physicalSubmitted,bool logicalSubmitted,string? currentPhysical,string? currentLogical)
        => originalPhysical==string.Empty && IsSupportedLogicalType(originalLogical) && !physicalSubmitted && !logicalSubmitted
            && string.Equals(currentPhysical,originalPhysical,StringComparison.Ordinal) && string.Equals(currentLogical,originalLogical,StringComparison.Ordinal);

    /// <summary>无关编辑保持有效逻辑类型；显式逻辑值严格校验，旧物理类型推导保留原命名规则。</summary>
    public static string Resolve(string columnName,string? logicalType,string? physicalType,bool creating,bool logicalSubmitted,bool physicalSubmitted,
        bool allowTextCascadeLeaf=false,bool allowInt32FormParameter=false,bool allowInt32CascadeParent=false,
        string? crossScalarIdentifierType=null)
    {
        // 即使同时提交逻辑类型，明确提交的未知物理值也不能借逻辑值绕过检查。
        var mapped=physicalSubmitted ? FromPhysical(physicalType) : null;
        var inferred=!logicalSubmitted && (physicalSubmitted || creating && string.IsNullOrWhiteSpace(logicalType));
        string result;
        if(logicalSubmitted) result=RequireLogical(logicalType);
        else if(physicalSubmitted) result=mapped!;
        else if(inferred) result=FromPhysical(physicalType);
        else result=RequireLogical(logicalType);
        // 仅通过实际字典字段证明的级联投影可以保留非 BIGINT 的编号类型。
        if (columnName.EndsWith("_id", StringComparison.Ordinal) && crossScalarIdentifierType is ("int32" or "string"))
        {
            if (result != crossScalarIdentifierType ||
                !string.IsNullOrEmpty(physicalType) && (mapped ?? FromPhysical(physicalType)) != result)
                throw new Metarill.Core.Contracts.BusinessRuleException("级联联接字段的类型必须与实际字典字段一致。");
            return result;
        }
        // 原表单只用int表示整数；仅已知物理类型推导时保持原ID/排序归一，不覆盖显式逻辑值或已有错误值。
        // 功能表参数和已核对实际节点键的物理父列保留自身 INT 位宽。
        var int32Identifier = (allowInt32FormParameter || allowInt32CascadeParent) && result == "int32" &&
            columnName.EndsWith("_id",StringComparison.Ordinal) &&
            (string.IsNullOrEmpty(physicalType) || (mapped ?? FromPhysical(physicalType)) == "int32");
        // 原字段页回传 INT 时，已有 INT 控件失去节点证明应报错，不能隐式把物理父列改为 BIGINT。
        if (inferred && allowTextCascadeLeaf && logicalType == "int32" && result == "int32" && !int32Identifier)
            throw new ArgumentException("级联 INT 字段必须与实际节点键匹配。");
        if(inferred)
        {
            if(IsIdentifierField(columnName) && !int32Identifier &&
                !(allowTextCascadeLeaf && result == "string" && columnName != "id")) result="int64";
            if(columnName=="sort_no") result="int32";
        }
        // 原级联可选择文本节点键。仅该叶子保留已选文本类型，主键和普通外键继续使用 int64。
        var textCascade = allowTextCascadeLeaf && result == "string" && columnName.EndsWith("_id",StringComparison.Ordinal) &&
            (string.IsNullOrEmpty(physicalType) || (mapped ?? FromPhysical(physicalType)) == "string");
        if(IsIdentifierField(columnName) && result!="int64" && !textCascade && !int32Identifier)
            throw new ArgumentException("标识字段的逻辑类型必须为int64。");
        if(columnName=="sort_no" && result!="int32") throw new ArgumentException("排序字段的逻辑类型必须为int32。");
        RequirePointPhysicalType(result, physicalType);
        return result;
    }

    /// <summary>POINT 的物理声明和逻辑存储须一致，空物理声明仍可沿用逻辑类型。</summary>
    public static void RequirePointPhysicalType(string logical, string? physical)
    {
        if (!string.IsNullOrEmpty(physical) && (logical == "point") != physical.Equals("point", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("POINT 的逻辑类型与物理类型必须一致。");
    }

    /// <summary>沿原 POINT DDL 使用无默认值的声明，避免将坐标文本或表达式静默写成数据库默认值。</summary>
    public static void RequirePointDefault(string logical, string? value)
    {
        if (logical == "point" && !string.IsNullOrEmpty(value))
            throw new Metarill.Core.Contracts.BusinessRuleException("POINT 字段暂不支持数据库默认值。");
    }

    /// <summary>只有物理文本标量支持显式空串，数组继续使用原类型的默认值合同。</summary>
    public static bool SupportsEmptyStringDefault(ColumnMetadata column, string logical) =>
        string.Equals(logical,"string",StringComparison.OrdinalIgnoreCase) && column.IsVirtualColumn == 0 &&
        !ArrayFieldControl.UsesJsonArray("string", column.ControlKind) && column.ControlKind is not ("Title" or "Tab");

    /// <summary>功能表运行时与生成器使用同一标量类型和原关联表规则确定父值来源。</summary>
    public static bool SuppliesFunctionParent(ColumnMetadata field, string consumerId, TableMetadata parent, bool allowInt32)
    {
        if (field.Id == consumerId || MetadataNames.IsSystemColumn(field.ColumnName)) return false;
        var type = field.LogicalType.ToLowerInvariant();
        var scalar = type is "id" or "long" or "bigint" or "int64" or "point" ||
            allowInt32 && type is ("integer" or "int" or "int32") ||
            type is ("string" or "text" or "json" or "varchar") && !ArrayFieldControl.UsesJsonArray(field.LogicalType, field.ControlKind);
        return scalar && (field.LinkConfigTableId.Length > 0
            ? field.LinkConfigTableId == parent.Id
            : MetadataNames.LegacySingleTargetName(field) == parent.TableName);
    }

    /// <summary>防止空串标志与实际文本或其他列类型同时声明。</summary>
    public static void RequireEmptyStringDefault(ColumnMetadata column, string logical)
    {
        if (column.IsEmptyStringDefault == 0) return;
        if (column.IsEmptyStringDefault != 1 || column.DefaultValue.Length != 0 || !SupportsEmptyStringDefault(column, logical))
            throw new InvalidOperationException("显式空串默认值只能用于默认文本为空的物理字符串列。");
    }

    private static bool IsIdentifierField(string columnName) => columnName == "id" || columnName.EndsWith("_id",StringComparison.Ordinal);

    /// <summary>显式逻辑类型使用固定元数据词表，不归一化未知、空值或大小写错误。</summary>
    private static string RequireLogical(string? value) => IsSupportedLogicalType(value) ? value! : throw new ArgumentException("字段逻辑类型无效。");

    /// <summary>显式时间小数精度写在物理类型中；旧空值/裸类型继续六位，不借用遗留长度字段。</summary>
    public static int TemporalPrecision(ColumnMetadata column)
    {
        var physical=column.ColumnType??"";
        if(TryTemporalPhysicalType(physical,out var logical,out var precision))
        {
            if(!string.Equals(column.LogicalType,logical,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("显式时间类型与逻辑类型不一致。");
            return precision;
        }
        if(physical.Contains('(')&&(physical.StartsWith("datetime",StringComparison.OrdinalIgnoreCase)||physical.StartsWith("time",StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("时间小数精度只允许0至6的单个数字。");
        return 6;
    }
    /// <summary>固定时间类型语法，不接收长度表达式、空白、SQL尾句或超范围精度。</summary>
    public static bool TryTemporalPhysicalType(string? value,out string logical,out int precision)
    {
        var match=System.Text.RegularExpressions.Regex.Match(value??"",@"\A(datetime|time)\(([0-6])\)\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        logical=match.Success?match.Groups[1].Value.ToLowerInvariant():"";precision=match.Success?match.Groups[2].Value[0]-'0':0;return match.Success;
    }
    /// <summary>已有类型及明确时间精度可推导逻辑类型；未知物理声明不退化成string。</summary>
    private static string FromPhysical(string? value) => value?.ToLowerInvariant() switch
    {
        "bigint" or "int64" => "int64",
        "int" or "integer" or "tinyint" or "smallint" or "int32" => "int32",
        "decimal" or "numeric" or "double" or "float" => "decimal",
        "nvarchar" or "varchar" or "char" or "nchar" or "text" or "tinytext" or "mediumtext" or "longtext" or "string" => "string",
        "date" => "date", "time" => "time", "datetime" or "timestamp" => "datetime",
        "bool" or "boolean" => "bool", "json" => "json", "blob" or "binary" => "binary", "point" => "point",
        _ when TryTemporalPhysicalType(value,out var logical,out _) => logical,
        _ => throw new ArgumentException("字段物理类型无已知逻辑映射。")
    };
}
