using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Metarill.Core.Metadata;

/// <summary>普通冗余多值关系的隐式物理名称缓存；不回写元数据，不猜测页级覆盖。</summary>
public static class MultiNameStorageColumns
{
    public const string ReservedIdPrefix="__mt_auto_multi_name_";
    /// <summary>显式列始终优先，包括虚拟、大小写或错误类型；完整用途证明仍由生成器负责。</summary>
    public static IReadOnlyList<ColumnMetadata> Expand(TableMetadata table,IEnumerable<ColumnMetadata> declared)
    {
        var columns=declared.ToArray();
        if(table.IsRongyu!=1||table.IsFunctionTable!=0||table.IsView!=0||table.Extra.GetValueOrDefault("scopeKind").ToString()=="global"||Protected(table))return columns;
        var result=columns.ToList();
        foreach(var source in columns.Where(IsNameSource))
        {
            var label=Label(source);if(label is null or "id")continue;
            var stem=source.ColumnName[..^4];if(stem.Length==0)continue;
            var name=NameColumn(source,label);MetadataValidation.RequireIdentifier(name);
            if(result.Any(column=>column.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase)))continue;
            var id=ReservedIdPrefix+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{table.Id,source.Id,source.ColumnName,name}))));
            if(result.Any(column=>column.Id==id))throw new InvalidOperationException("多值派生名称标识与显式配置冲突。");
            result.Add(new(){Id=id,ConfigTableId=table.Id,YzProjectId=source.YzProjectId,Name=source.Name+"名称",SortNo=source.SortNo,ColumnName=name,ColumnType="nvarchar",LogicalType="string",ColumnLength="max",IsDbNotNull=0,Extra=new(){["isJoinColumn"]=JsonSerializer.SerializeToElement(1),["columnFullName"]=JsonSerializer.SerializeToElement(stem+"."+label)}});
        }
        return result;
    }

    /// <summary>原多值名称沿用字段前缀和表级显示名，是否加复数后缀由名称结尾决定。</summary>
    public static string NameColumn(string idsColumn,string label) =>
        idsColumn[..^4]+"_"+(label.EndsWith('s')?label:label+"s");

    /// <summary>原多选先按原声明的结尾追加 s，再生成忽略字母大小写的辅助属性。</summary>
    public static string NameColumn(ColumnMetadata source,string label) =>
        source.ControlKind=="MultiSelectPage"
            ?source.ColumnName[..^4]+"_"+MultiSelectSuffix(label)
            :NameColumn(source.ColumnName,label);

    /// <summary>多值名称允许原字段前缀和完整数组字段名两种联接路径。</summary>
    public static bool MatchesJoinPath(ColumnMetadata source, string label, string path)
    {
        if (!source.ColumnName.EndsWith("_ids", StringComparison.Ordinal)) return false;
        var comparison = SelectionControlDetail.DisplayComparison(source.ControlKind);
        return path.Equals(source.ColumnName[..^4] + "." + label, comparison) ||
            path.Equals(source.ColumnName + "." + label, comparison);
    }

    /// <summary>仅识别表级声明的多值名称，避免把同前缀单值字段的联接归到数组。</summary>
    public static bool IsDeclaredNameJoin(ColumnMetadata source, ColumnMetadata joined) =>
        source.ConfigTableId == joined.ConfigTableId && IsNameSource(source) &&
        Label(source) is { } label && label != "id" &&
        joined.ColumnName.Equals(NameColumn(source, label), StringComparison.OrdinalIgnoreCase) &&
        MatchesJoinPath(source, label, RelationStorageColumns.ReadJoinPath(joined));

    /// <summary>表级值继续沿原辅助名，实际页面额外维护的简称使用目标列名。</summary>
    public static string CacheColumn(ColumnMetadata source,string actualLabel)
    {
        var declared = source.ControlKind switch
        {
            "MultiSelectPage" => SelectionControlDetail.DeclaredNameField(source.ControlDetail),
            "MultiCheckBoxDatabase" => Label(source) ?? actualLabel,
            _ => actualLabel
        };
        return NameColumn(source, declared.Equals(actualLabel, StringComparison.OrdinalIgnoreCase) ? declared : actualLabel);
    }

    /// <summary>功能表的名称随详情控件生成。按有效名称计算回显属性，主键显示直接使用 ID 数组。</summary>
    public static string? FunctionFormReadName(ColumnMetadata source, string? pageDetail)
    {
        if (source.ControlKind is not ("MultiSelectPage" or "MultiCheckBoxDatabase") ||
            !ArrayFieldControl.UsesJsonArray(source.LogicalType, source.ControlKind) ||
            source.ColumnName.Length <= 4 || !source.ColumnName.EndsWith("_ids", StringComparison.Ordinal))
            return null;
        try
        {
            var label = source.ControlKind == "MultiSelectPage"
                ? SelectionControlDetail.Resolve(source.ControlDetail, pageDetail).NameField
                : DatabaseCheckboxDefinition.Parse(source.ControlDetail).WithPageOverride(pageDetail).NameField;
            return !label.Equals("id", StringComparison.OrdinalIgnoreCase) && MetadataValidation.IsIdentifier(label)
                ? CacheColumn(source, label) : null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or JsonException)
        {
            // 不让历史无效控件锁住规则修订，实际控件保存和生成仍校验完整定义。
            return null;
        }
    }

    private static string MultiSelectSuffix(string label) =>
        (label.EndsWith('s')?label:label+"s").ToLowerInvariant();

    /// <summary>表级直接显示主键时，只接受真实物理 ID 作为页级名称覆盖的起点。</summary>
    public static bool IsPrimaryKeyLabel(MetadataStoragePlan storage,ColumnMetadata? column)=>
        column is {ColumnName:"id",LogicalType:"int64"}&&storage.IsPhysical(column);

    /// <summary>辨认由可读控件公开的隐式字段，显式同名字段继续使用自己的页面映射。</summary>
    public static string? ImplicitReadName(TableMetadata table,ColumnMetadata source,IReadOnlyList<ColumnMetadata> declared)
    {
        if(source.ConfigTableId!=table.Id||table.IsRongyu is not (0 or 1)||table.IsFunctionTable!=0||table.IsView!=0||Protected(table)||
            table.IsRongyu==1&&GlobalCrossTableTarget.Declared(table)||!IsNameSource(source))return null;
        var label=Label(source);
        if(label is null or "id")return null;
        var name=NameColumn(source,label);
        if(declared.Any(column=>column.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase)))return null;
        return declared.Any(column=>column.Id!=source.Id&&IsNameSource(column)&&Label(column) is {} other&&
            other!="id"&&NameColumn(column,other).Equals(name,StringComparison.OrdinalIgnoreCase))?null:name;
    }

    private static bool IsNameSource(ColumnMetadata column)=>
        column.IsVirtualColumn==0&&!Enabled(column,"isJoinColumn")&&column.ControlKind is "MultiSelectPage" or "MultiCheckBoxDatabase"&&
        column.LogicalType.Equals("string",StringComparison.OrdinalIgnoreCase)&&column.ColumnName.Length>4&&
        column.ColumnName.EndsWith("_ids",StringComparison.Ordinal);
    /// <summary>多值名称可使用真实标量列。全局目标须另经固定发布证明。</summary>
    public static bool IsPhysicalScalarLabel(TableMetadata source,ColumnMetadata relation,TableMetadata target,
        ColumnMetadata value,MetadataStoragePlan targetStorage,bool publishedGlobalCheckbox=false)=>
        relation.ControlKind is ("MultiSelectPage" or "MultiCheckBoxDatabase")&&value.ColumnName!="id"&&Contracts.MultiValueLabel.IsTyped(value.LogicalType)&&
        source.IsRongyu is (0 or 1)&&target.IsRongyu is (0 or 1)&&
        (!GlobalCrossTableTarget.Declared(source)||publishedGlobalCheckbox&&relation.ControlKind=="MultiCheckBoxDatabase"&&
            GlobalCrossTableTarget.Declared(target)&&GlobalPhysicalRelationValue.IsScalar(targetStorage,target,value))&&
        value.IsVirtualColumn==0&&!Enabled(value,"isJoinColumn")&&targetStorage.IsPhysical(value)&&
        value.ControlKind is not ("FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "MultiList" or "CheckBoxList")&&
        !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(value.ColumnName);

    /// <summary>非冗余标量别名必须经过明确联接；全局目标另经完整发布证明。</summary>
    public static bool IsDerivedScalarLabel(TableMetadata target,ColumnMetadata value,MetadataStoragePlan targetStorage)=>
        target.IsRongyu==0&&value.ConfigTableId==target.Id&&
        value.ColumnName!="id"&&Contracts.MultiValueLabel.IsTyped(value.LogicalType)&&value.IsVirtualColumn==0&&
        value.ControlKind is ("" or "Text" or "TextArea")&&targetStorage.Kind(value)==MetadataFieldStorage.Join&&Enabled(value,"isJoinColumn")&&
        !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(value.ColumnName);

    /// <summary>仅允许明确的非虚拟文本联接，实际单值终点由候选与维护计划分别重证。</summary>
    public static bool IsDerivedCheckboxText(TableMetadata target,MetadataStoragePlan storage,ColumnMetadata value)=>
        target.IsRongyu==0&&value.ConfigTableId==target.Id&&value.LogicalType=="string"&&value.IsVirtualColumn==0&&
        value.ControlKind is ("" or "Text" or "TextArea")&&storage.Kind(value)==MetadataFieldStorage.Join&&
        !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(value.ColumnName);

    /// <summary>安全关系由原专用协调器管理，不能自动增加角色缓存或改变权限物理结构。</summary>
    private static bool Protected(TableMetadata table)=>table.TableName is "yz_manager" or "yz_role" or "yz_admin_type"||table.Id is "6031906809708544" or "1692532858499969026" or "1696799308939239425";
    /// <summary>只读取根定义的固定标量名称；坏配置留待正式用途门禁拒绝，不退化为猜列。</summary>
    private static string? Label(ColumnMetadata source)
    {
        try
        {
            if(source.ControlKind=="MultiCheckBoxDatabase")return DatabaseCheckboxDefinition.Parse(source.ControlDetail).NameField;
            if(JavaWhitespace.IsBlank(source.ControlDetail))return "name";
            using var document=JsonDocument.Parse(source.ControlDetail);var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Select(field=>field.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=root.EnumerateObject().Count())return null;
            if(root.EnumerateObject().Any(field=>field.Name.Equals("nameField",StringComparison.OrdinalIgnoreCase)&&field.Name!="nameField"))return null;
            if(!root.TryGetProperty("nameField",out var value)||value.ValueKind==JsonValueKind.Null)return "name";
            if(value.ValueKind!=JsonValueKind.String)return null;
            var label=JavaWhitespace.IsBlank(value.GetString())?"name":SelectionControlDetail.NormalizeNameField(value.GetString()!);
            MetadataValidation.RequireIdentifier(label);return label;
        }
        catch(Exception error)when(error is JsonException or InvalidOperationException or ArgumentException or NotSupportedException){return null;}
    }
    /// <summary>联接来源不能成为新的物理ID关系。</summary>
    private static bool Enabled(ColumnMetadata column,string key)=>column.Extra.TryGetValue(key,out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
}
