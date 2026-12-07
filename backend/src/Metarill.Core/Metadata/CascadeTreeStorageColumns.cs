using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace Metarill.Core.Metadata;

/// <summary>原selfTree的隐式受管名称；冗余物理存储、非冗余只读派生，共用确定性定义且不回写配置。</summary>
public static class CascadeTreeStorageColumns
{
    public const string ReservedIdPrefix="__mt_auto_cascade_name_";
    /// <summary>原 MySQL 级联的主键列名不区分大小写，普通业务字段继续使用声明原值。</summary>
    public static string NormalizePrimaryField(string field) =>
        string.Equals(field, "id", StringComparison.OrdinalIgnoreCase) ? "id" : field;

    /// <summary>存储等价比较只归一解析副本中的目标列。表名、层标识和来源前缀保持原文。</summary>
    internal static void NormalizeTargetFields(JsonObject node)
    {
        foreach (var key in new[] { "idField", "nameField", "parentField" })
            if (node[key] is JsonValue value && value.TryGetValue<string>(out var field))
                node[key] = field.ToLowerInvariant();
    }

    /// <summary>页面展示、排序和筛选可以覆盖，父范围、缓存和维护仍沿同一棵实树。</summary>
    public static bool KeepsDefinition(string definition,string? overlay)=>KeepsDefinition(definition,overlay,allowPageName:false);

    /// <summary>保留节点及父级定义，只在显式允许时比较名称以外的配置。</summary>
    public static bool KeepsDefinition(string definition,string? overlay,bool allowPageName)
    {
        if(string.IsNullOrWhiteSpace(overlay))return true;
        var baseline=StoredDefinition(definition,allowPageName);
        var effective=StoredDefinition(overlay,allowPageName);
        return baseline is not null&&effective is not null&&JsonNode.DeepEquals(baseline,effective);
    }

    /// <summary>只忽略原页面的显示和查找设置，并归一原编辑器明确写出的默认字段。</summary>
    private static JsonObject? StoredDefinition(string detail,bool allowPageName)
    {
        if(JsonNode.Parse(detail) is not JsonObject root||root["selfTree"] is not JsonObject tree)
            return null;

        if(root["displayJoiner"] is null||root["displayJoiner"]!.GetValueKind()==JsonValueKind.String)
            root.Remove("displayJoiner");
        foreach(var name in new[]{"label","orderBy"})
            if(tree[name] is null||tree[name]!.GetValueKind()==JsonValueKind.String)
                tree.Remove(name);

        var match=tree["filterMatchMode"];
        if(IsDefaultText(match,"selfAndDescendants")||IsDefaultText(match,"exact"))
            tree.Remove("filterMatchMode");
        NormalizeTargetFields(tree);
        if(IsDefaultText(tree["idField"],"id"))tree.Remove("idField");
        if(IsDefaultText(tree["nameField"],"name")||
            allowPageName&&tree["nameField"]?.GetValueKind()==JsonValueKind.String)tree.Remove("nameField");
        if(IsDefaultText(tree["rootMode"],"blank"))tree.Remove("rootMode");
        return root;
    }

    /// <summary>沿用生成读取的缺省文本语义，数值或其它结构仍保留给边界校验。</summary>
    private static bool IsDefaultText(JsonNode? node,string defaultText)=>
        node is null||node is JsonValue value&&value.TryGetValue<string>(out var text)&&
            (string.IsNullOrWhiteSpace(text)||text==defaultText);

    /// <summary>显式配置优先，实体表的物理selfTree叶子可派生名称，是否落库由统一存储计划决定，绝不增加页面字段。</summary>
    public static IReadOnlyList<ColumnMetadata> Expand(TableMetadata table,IEnumerable<ColumnMetadata> declared)
    {
        var columns=declared.ToArray();
        if(!CanExpandNames(table))return columns;
        var result=columns.ToList();
        foreach(var source in columns.Where(column=>IsPhysicalSelfTreeKey(column,allowAlternate:true)))
        {
            var name=source.ColumnName[..^3]+"_name";MetadataValidation.RequireIdentifier(name);
            // 包括虚拟、错误类型和大小写冲突的显式列都不覆盖，正式生成继续暴露其缺口。
            if(result.Any(column=>column.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase)))continue;
            var id=ReservedIdPrefix+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{table.Id,source.Id,source.ColumnName}))));
            if(result.Any(column=>column.Id==id))throw new InvalidOperationException("级联派生列标识与显式字段冲突。");
            result.Add(new(){Id=id,ConfigTableId=table.Id,YzProjectId=source.YzProjectId,Name=source.Name+"名称",SortNo=source.SortNo,ColumnName=name,ColumnType="nvarchar",LogicalType="string",ColumnLength=string.Equals(source.LogicalType,"string",StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(source.ColumnLength)?source.ColumnLength:"50",IsDbNotNull=0});
        }
        return CrossTableStorageColumns.Expand(table,result.ToArray());
    }

    /// <summary>原自树叶名随来源字段自动发布，显式同名字段由其独立的页面映射管理。</summary>
    public static string? ImplicitReadName(TableMetadata table, ColumnMetadata source, IReadOnlyList<ColumnMetadata> declared)
    {
        if (!CanExpandNames(table) || source.ConfigTableId != table.Id || !IsPhysicalSelfTreeKey(source, allowAlternate: true))
            return null;
        var name = source.ColumnName[..^3] + "_name";
        return declared.Any(column => column.ColumnName.Equals(name, StringComparison.OrdinalIgnoreCase)) ? null : name;
    }

    /// <summary>只有实体表可以扩展自树名称。</summary>
    private static bool CanExpandNames(TableMetadata table) =>
        table.IsRongyu is 0 or 1 && table.IsFunctionTable == 0 && table.IsView == 0;

    /// <summary>非冗余实体的自树叶名来自表级外键定义，不能把普通字符串或虚拟列当成逻辑范围。</summary>
    public static bool IsLogicalNameField(TableMetadata table, IEnumerable<ColumnMetadata> declared, string field) =>
        table.IsRongyu == 0 && IsSelfTreeNameField(table, declared, field);

    /// <summary>仅识别同表原自树外键的受管叶名。冗余模式也可在页面未单独配置名称时发布此列。</summary>
    public static bool IsSelfTreeNameField(TableMetadata table, IEnumerable<ColumnMetadata> declared, string field)
    {
        if (table.IsRongyu is not (0 or 1) || table.IsFunctionTable != 0 || table.IsView != 0 ||
            !field.EndsWith("_name", StringComparison.OrdinalIgnoreCase))
            return false;
        var columns = declared.Where(column => column.ConfigTableId == table.Id).ToArray();
        return columns.Any(column => column.ColumnName.Equals(field, StringComparison.OrdinalIgnoreCase) &&
                column.LogicalType == "string" && column.IsVirtualColumn == 0) &&
            columns.Any(column => column.ColumnName.Equals(field[..^5] + "_id", StringComparison.OrdinalIgnoreCase) &&
                IsPhysicalSelfTreeKey(column, allowAlternate:true));
    }

    /// <summary>结构扩展和原父范围只识别表级声明的实际自树外键。</summary>
    internal static bool IsPhysicalSelfTreeKey(ColumnMetadata column)=>IsPhysicalSelfTreeKey(column,allowAlternate:false);

    private static bool IsPhysicalSelfTreeKey(ColumnMetadata column,bool allowAlternate,bool formParameter=false)=>
        column.ControlKind=="CascadeTree"&&(column.IsVirtualColumn==0||formParameter&&column.IsVirtualColumn==1)&&!Enabled(column,"isJoinColumn")&&
        (string.Equals(column.LogicalType,"string",StringComparison.OrdinalIgnoreCase)||
            string.Equals(column.LogicalType,"int64",StringComparison.OrdinalIgnoreCase)||
            string.Equals(column.LogicalType,"int32",StringComparison.OrdinalIgnoreCase)&&
                (formParameter||allowAlternate&&BusinessNodeReference(column.ControlDetail) is not null))&&
        column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
        column.ColumnName is not("yz_project_id" or "insert_manager_id" or "update_manager_id" or "insert_user_id" or "update_user_id")&&
        SelfTree(column.ControlDetail,allowAlternate);

    /// <summary>识别自树的目标业务键声明，保存和生成仍须证明目标的实际类型及唯一索引。</summary>
    public static (string Table, string Parent, string Key)? BusinessNodeReference(string detail)
    {
        try
        {
            using var doc = JsonDocument.Parse(detail);
            var root = doc.RootElement;
            if (!Object(root) || CascadeSourceMode.Read(root) != "selfTree" ||
                !root.TryGetProperty("selfTree", out var tree) || !Object(tree)) return null;
            var target = Text(tree, "table", "");
            var parent = Text(tree, "parentField", "");
            var key = NormalizePrimaryField(Text(tree, "idField", "id"));
            return target.Length == 0 || parent.Length == 0 || key == "id" ||
                string.Equals(key, parent, StringComparison.OrdinalIgnoreCase) ? null : (target, parent, key);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>只有把物理父列本身用作自树控件时，才能复用目标表的父列证明。</summary>
    public static string? DirectParentBusinessKey(string detail, string columnName, string? owningTable) =>
        BusinessNodeReference(detail) is { } node && (owningTable is null || node.Table == owningTable) &&
        string.Equals(node.Parent, columnName, StringComparison.OrdinalIgnoreCase) ? node.Key : null;

    /// <summary>只识别无重复键的全局selfTree形状，未知/损坏定义不猜列；页级覆盖不能改变表结构。</summary>
    private static bool SelfTree(string json,bool allowAlternate)
    {
        try
        {
            using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
            if(!Object(root)||CascadeSourceMode.Read(root)!="selfTree"||!root.TryGetProperty("selfTree",out var tree)||!Object(tree))return false;
            MetadataValidation.RequireIdentifier(Text(tree,"table",""));MetadataValidation.RequireIdentifier(Text(tree,"parentField",""));MetadataValidation.RequireIdentifier(Text(tree,"nameField","name"));
            var key=NormalizePrimaryField(Text(tree,"idField","id"));
            MetadataValidation.RequireIdentifier(key);
            return (allowAlternate||key=="id")&&Text(tree,"rootMode","blank")=="blank";
        }
        catch(Exception error)when(error is JsonException or InvalidOperationException or ArgumentException){return false;}
    }
    /// <summary>父列必须容纳上一级的完整键域，省略业务键时按默认 64 位主键校验。</summary>
    public static bool CanStoreParentKey(ColumnMetadata parent, ColumnMetadata? key) =>
        CanStoreParentKey(parent.LogicalType, key?.LogicalType);

    /// <summary>字段改型预检与实际生成共用同一键域规则。</summary>
    public static bool CanStoreParentKey(string parentType, string? keyType) =>
        parentType.ToLowerInvariant() switch
        {
            "string" => true,
            "int64" => keyType != "string",
            "int32" => keyType == "int32",
            _ => false
        };

    /// <summary>树节点键必须来自目标实体；业务键要求非空整型或文本及与项目范围相符的唯一索引。</summary>
    public static (ColumnMetadata Key,string? IndexId) ResolveNodeKey(MetadataCatalog catalog,TableMetadata table,string name) =>
        ResolveNodeKey(catalog,table,name,allowInt32:true);

    /// <summary>按调用范围校验普通整数业务列，来源 ID 槽仍沿各自的存储规则。</summary>
    public static (ColumnMetadata Key,string? IndexId) ResolveNodeKey(MetadataCatalog catalog,TableMetadata table,string name,bool allowInt32)
    {
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var field=NormalizePrimaryField(name);
        var key=storage.PhysicalColumns.SingleOrDefault(column=>string.Equals(column.ColumnName,field,StringComparison.OrdinalIgnoreCase));
        if(key is not {IsDbNotNull:1}||
            (key.LogicalType is not ("int64" or "string") && !(allowInt32 && key.LogicalType=="int32"))||
            key.ColumnName=="id"&&key.LogicalType!="int64"||
            !GlobalPhysicalRelationValue.IsScalar(storage,table,key))
            throw new NotSupportedException("自树节点键必须为真实非空的整数列或业务文本列。");
        if(key.ColumnName=="id")return(key,null);

        var global=GlobalCrossTableTarget.Declared(table);
        var project=storage.PhysicalColumns.SingleOrDefault(column=>column.ColumnName=="yz_project_id");
        foreach(var index in catalog.ConfigIndexes.OrderBy(index=>Value(index,"id"),StringComparer.Ordinal))
        {
            if(Value(index,"configTableId")!=table.Id||Value(index,"id") is not {Length:>0} id||
                index.TryGetProperty("isEnabled",out _)&&Value(index,"isEnabled") is not ("1" or "true" or "True")||
                Value(index,"isUnique") is not ("1" or "true" or "True"))
                continue;
            var fields=catalog.ConfigIndexColumns.Where(item=>Value(item,"configIndexId")==id)
                .Select(item=>Value(item,"configColumnId")).ToArray();
            if(fields.Length==1&&fields[0]==key.Id||!global&&fields.Length==2&&project is not null&&
                fields.Contains(project.Id,StringComparer.Ordinal)&&fields.Contains(key.Id,StringComparer.Ordinal))
                return(key,id);
        }
        throw new NotSupportedException(global?"全局自树业务键需要单列唯一索引。":
            "自树业务键需要单列唯一索引或项目与业务键的联合唯一索引。");
    }

    /// <summary>识别已声明的业务键；旧主键配置及无效表级定义维持原判断。</summary>
    public static bool DeclaresAlternateNodeKey(ColumnMetadata column)=>
        DeclaresAlternateNodeKey(column,formParameter:false);

    /// <summary>功能表的虚拟参数也可声明目标业务键，但不会因此生成来源物理列。</summary>
    public static bool DeclaresAlternateNodeKey(ColumnMetadata column,bool formParameter)=>
        IsPhysicalSelfTreeKey(column,allowAlternate:true,formParameter)&&
        !IsPhysicalSelfTreeKey(column,allowAlternate:false,formParameter);

    /// <summary>只在运行时目录保留原自树定义实际使用的唯一索引。</summary>
    public static IReadOnlySet<string> RequiredNodeIndexes(MetadataCatalog catalog)
    {
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var forms=catalog.ConfigTables.Where(table=>table.IsFunctionTable==1).Select(table=>table.Id).ToHashSet(StringComparer.Ordinal);
        foreach(var column in catalog.ConfigColumns.Where(column=>DeclaresAlternateNodeKey(column,forms.Contains(column.ConfigTableId))))
        {
            using var definition=JsonDocument.Parse(column.ControlDetail);
            var tree=definition.RootElement.GetProperty("selfTree");
            var key=NormalizePrimaryField(Text(tree,"idField","id"));
            var table=catalog.ConfigTables.SingleOrDefault(candidate=>candidate.TableName==Text(tree,"table",""));
            if(table is null)continue;
            try
            {
                if(ResolveNodeKey(catalog,table,key).IndexId is {} indexId)ids.Add(indexId);
            }
            catch(NotSupportedException)
            {
                // 不完整定义保留给固定读取计划报告，发布目录不补推断索引。
            }
        }
        return ids;
    }

    private static string Value(JsonElement element,string field)=>element.TryGetProperty(field,out var value)?value.ToString():"";

    /// <summary>不接受JSON最后值覆盖，避免结构与读取计划解释不同的级联定义。</summary>
    private static bool Object(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&value.EnumerateObject().Select(field=>field.Name).Distinct(StringComparer.Ordinal).Count()==value.EnumerateObject().Count();
    /// <summary>只读取文本配置，错误类型不能被转成SQL标识符。</summary>
    private static string Text(JsonElement value,string key,string fallback)=>!value.TryGetProperty(key,out var item)||item.ValueKind==JsonValueKind.Null?fallback:item.ValueKind==JsonValueKind.String?string.IsNullOrWhiteSpace(item.GetString())?fallback:item.GetString()!:throw new InvalidOperationException("级联配置应为文本。");
    /// <summary>联接声明不是本表物理叶子，不能借辅助列扩展改变存储归属。</summary>
    private static bool Enabled(ColumnMetadata column,string key)=>column.Extra.TryGetValue(key,out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
}
