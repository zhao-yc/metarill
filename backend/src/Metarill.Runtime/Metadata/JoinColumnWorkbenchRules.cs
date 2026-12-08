using System.Globalization;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

public sealed record JoinColumnField(string TargetColumnId,string Name,string ColumnName,string ColumnType,string ColumnLength,string JoinColumnName,string ColumnFullName,string JoinTable);
public sealed record JoinColumnGroup(string SourceColumnId,string SourceColumnName,string SourceName,string SourcePrefix,string TargetTableId,string TargetTableName,string TargetName,string ResolveMessage,IReadOnlyList<JoinColumnField> Fields);
public sealed record JoinColumnCandidates(string ConfigTableId,string ConfigTableName,string TableName,IReadOnlyList<JoinColumnGroup> Groups);
internal sealed record JoinColumnPlan(string SourceColumnId,Dictionary<string,object?> Target,JoinColumnField Field,
    long? LinkedTableId,long? LinkedPageId,bool CascadeScalar);
internal sealed record JoinColumnSnapshot(JoinColumnCandidates Detail,IReadOnlyList<JoinColumnPlan> Plans);

/// <summary>只解释原关系声明并计算联接字段候选，不执行配置SQL或读取业务表。</summary>
internal static class JoinColumnWorkbenchRules
{
    private static readonly HashSet<string> SystemColumns=new(StringComparer.OrdinalIgnoreCase){"id","insert_time","update_time","insert_manager_id","update_manager_id","insert_manager_real_name","update_manager_real_name","insert_user_id","update_user_id","delete_no","import_no"};
    /// <summary>候选来源仅为同项目活动配置；名字、完整路径和原辅助名称三重去重。</summary>
    internal static JoinColumnSnapshot Build(Dictionary<string,object?> source,IReadOnlyList<Dictionary<string,object?>> tables,
        IReadOnlyList<Dictionary<string,object?>> columns,IReadOnlyList<Dictionary<string,object?>> pages,MetadataCatalog? catalog=null)
    {
        var project=T(source,"yz_project_id");
        if(tables.Concat(columns).Concat(pages).Any(row=>T(row,"yz_project_id")!=project||row.GetValueOrDefault("delete_no") is not null))throw new InvalidOperationException("联接配置来源不属于当前项目或已删除。");
        var own=columns.Where(row=>L(row,"config_table_id")==L(source,"id")).ToArray();var names=own.Select(row=>T(row,"column_name")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups=new List<JoinColumnGroup>();var plans=new List<JoinColumnPlan>();
        var cascadeSlots=CrossTableSlots(source,own);
        var fieldsByName = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        fieldsByName.UnionWith(cascadeSlots.Keys);
        var arrays = own.Where(row => T(row, "control_kind") is "MultiSelectPage" or "MultiCheckBoxDatabase")
            .Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToLookup(column => column.ColumnName, StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in own.Where(row => Flag(row, "is_join_column")))
        {
            if (JavaWhitespace.TrimToEmpty(T(existing, "column_full_name")).Split('.') is not [var segment, var member])
                continue;
            var possibleArrays = arrays[segment + "_ids"].Concat(arrays[segment]).ToArray();
            // 多值名称保留自身的字段名，但不会占用同前缀单值关系的联接路径。
            if (possibleArrays.Length > 0)
            {
                var joined = MetadataRepository.DecodeRow<ColumnMetadata>(existing);
                if (possibleArrays.Any(array => MultiNameStorageColumns.IsDeclaredNameJoin(array, joined))) continue;
            }
            // 单值联接先解析前缀外键，再解析原始字段名。
            var relationName = fieldsByName.Contains(segment + "_id") ? segment + "_id" : segment;
            if (fieldsByName.Contains(relationName)) paths.Add(relationName + "." + member);
        }
        var relations=Sort(own.Where(row=>T(row,"column_name").EndsWith("_id",StringComparison.Ordinal)&&!Flag(row,"is_join_column")))
            .Select(row=>(Id:T(row,"id"),Column:T(row,"column_name"),Name:T(row,"name"),Row:(Dictionary<string,object?>?)row)).ToList();
        relations.AddRange(cascadeSlots.Values.Where(slot=>!names.Contains(slot.Column.ColumnName))
            .Select(slot=>(slot.Column.Id,slot.Column.ColumnName,slot.Column.Name,(Dictionary<string,object?>?)null)));
        foreach(var relation in relations)
        {
            var prefix=relation.Column[..^3];MetadataValidation.RequireIdentifier(prefix);
            var cascade=cascadeSlots.GetValueOrDefault(relation.Column);
            var target=cascade is null?Resolve(relation.Row!,tables,pages):ResolveCascade(cascade.Levels,tables);
            var nameField=cascade is null?Value(Definition(relation.Row!),"nameField"):cascade.Levels[0].NameField;
            if(nameField.Length==0)nameField="name";
            MetadataValidation.RequireIdentifier(nameField);
            var auxiliary=nameField=="id"?"":prefix+"_"+nameField;
            var fields=new List<JoinColumnField>();
            if(target.Table is not null)
            {
                var targetColumns=Sort(columns.Where(row=>L(row,"config_table_id")==L(target.Table,"id"))).ToArray();
                var scalars=cascade is null?null:CascadeScalarIds(target.Table,targetColumns,cascade.Levels[0],catalog);
                foreach(var column in targetColumns)
                {
                    var columnName=T(column,"column_name");if(columnName.Length==0||SystemColumns.Contains(columnName)||T(column,"control_kind") is "Title" or "Tab")continue;MetadataValidation.RequireIdentifier(columnName);
                    var full=prefix+"."+columnName;var joined=prefix+"_"+columnName;
                    if(joined.Equals(relation.Column,StringComparison.OrdinalIgnoreCase)||joined.Equals(auxiliary,StringComparison.OrdinalIgnoreCase)||
                        names.Contains(joined)||paths.Contains(relation.Column+"."+columnName))continue;
                    if(scalars is not null&&(!scalars.Contains(T(column,"id"))||joined.Equals(prefix+"_name",StringComparison.OrdinalIgnoreCase)))continue;
                    MetadataValidation.RequireIdentifier(joined);
                    var next = cascade is null&&columnName.EndsWith("_id", StringComparison.Ordinal) ? Resolve(column, tables, pages) : default;
                    var field = new JoinColumnField(T(column, "id"), T(column, "name"), columnName, T(column, "column_type"),
                        T(column, "column_length"), joined, full, next.Name ?? "");
                    fields.Add(field);
                    plans.Add(new(relation.Id, column, field, next.Table is null ? null : L(next.Table, "id"), next.LinkedPageId,cascade is not null));
                }
            }
            groups.Add(new(relation.Id,relation.Column,relation.Name,prefix,target.Table is null?"":T(target.Table,"id"),target.Name,target.Table is null?"":T(target.Table,"name"),target.Table is null?"未找到关联目标表："+target.Name:"",fields));
        }
        return new(new(T(source,"id"),T(source,"name"),T(source,"table_name"),groups),plans);
    }

    private sealed record CascadeSlot(ColumnMetadata Column,IReadOnlyList<CrossTableDictionaryLevel> Levels);

    /// <summary>显式层位沿用字段 ID。隐式层位沿用生成器扩展的确定性 ID，共享层按同一槽去重。</summary>
    private static Dictionary<string,CascadeSlot> CrossTableSlots(Dictionary<string,object?> source,
        IReadOnlyList<Dictionary<string,object?>> own)
    {
        if(L(source,"is_rongyu") is not(0 or 1)||L(source,"is_function_table")!=0||L(source,"is_view")!=0||
            !own.Any(row=>T(row,"control_kind")=="CascadeTree"))return new(StringComparer.Ordinal);
        var table=MetadataRepository.DecodeRow<TableMetadata>(source);
        var declared=Sort(own).Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        // INT 末级沿实际业务键保存，同样按表级定义解析全部字典层位。
        var levels=declared.Where(column=>column.ControlKind=="CascadeTree"&&column.IsVirtualColumn==0&&
                !ConfigurationReferenceRules.IsJoinColumn(column)&&column.LogicalType is ("string" or "int64" or "int32"))
            .SelectMany(CrossTableStorageColumns.DictionaryLevels).ToLookup(level=>level.Prefix+"_id",StringComparer.Ordinal);
        return RelationStorageColumns.Expand(table,declared).Where(column=>levels.Contains(column.ColumnName)&&
                column.IsVirtualColumn==0&&!ConfigurationReferenceRules.IsJoinColumn(column))
            .ToDictionary(column=>column.ColumnName,column=>new CascadeSlot(column,levels[column.ColumnName].Distinct().ToArray()),StringComparer.Ordinal);
    }

    /// <summary>级联的层位声明优先于普通别名查表；同槽出现不同目标时不给出可保存候选。</summary>
    private static (Dictionary<string,object?>? Table,string Name,long? LinkedPageId) ResolveCascade(
        IReadOnlyList<CrossTableDictionaryLevel> levels,IReadOnlyList<Dictionary<string,object?>> tables)
    {
        var name=levels[0].Table;
        return (levels.Count==1?tables.SingleOrDefault(table=>T(table,"table_name")==name):null,name,null);
    }

    /// <summary>实时联接和物理副本共用实际字典中的同类型非凭据单值终点。</summary>
    private static HashSet<string> CascadeScalarIds(Dictionary<string,object?> target,
        IReadOnlyList<Dictionary<string,object?>> columns,CrossTableDictionaryLevel level,MetadataCatalog? catalog)
    {
        var table=MetadataRepository.DecodeRow<TableMetadata>(target);
        var declared=columns.Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();
        var storage=MetadataStoragePolicy.Compile(table,declared);
        var page=ProjectionPage();
        return declared.Where(column=>(column.LogicalType=="string"||MultiValueLabel.IsTyped(column.LogicalType))&&
                !(table.TableName=="yz_manager"&&column.ColumnName=="salt")&&
                CanProject(column))
            .Select(column=>column.Id).ToHashSet(StringComparer.Ordinal);

        bool CanProject(ColumnMetadata column)
        {
            var scalar = GlobalPhysicalRelationValue.IsScalar(storage, table, column);
            // INT 或文本编号只从实际标量列投影，其类型在保存时按同一字典重证。
            if (column.ColumnName.EndsWith("_id", StringComparison.Ordinal) && column.LogicalType != "int64")
                return scalar && column.LogicalType is ("int32" or "string");
            return scalar || IsPublishedProjection(column);
        }

        // 草稿的其它字典页或上游尚未齐备时，仍保留普通物理字段候选。
        PageMetadata? ProjectionPage()
        {
            if(catalog is null||!declared.Any(ConfigurationReferenceRules.IsJoinColumn)||
                declared.SingleOrDefault(column=>string.Equals(column.ColumnName,level.NameField,StringComparison.OrdinalIgnoreCase)) is not{} name)return null;
            try{return CrossTableStorageColumns.DictionaryListPage(catalog,table,name,level.ParentField);}
            catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException){return null;}
        }

        bool IsPublishedProjection(ColumnMetadata column)
        {
            if(page is null)return false;
            try{return CrossTableStorageColumns.IsPublishedStoredProjection(catalog!,table,storage,page,column)||
                NonRedundantReads.PublishedCrossDerivedProjection(catalog!,table,page,column) is not null;}
            catch(Exception error)when(error is ArgumentException or InvalidOperationException or NotSupportedException or JsonException){return false;}
        }
    }
    /// <summary>整批键必须唯一且全部仍为当前可添加候选，不能默默保存合法子集。</summary>
    /// <summary>候选已全部失效时恢复原提示。批次含有效项和失效项时保持整批拒绝。</summary>
    internal static IReadOnlyList<JoinColumnPlan> Select(JsonElement selections,JoinColumnSnapshot snapshot)
    {
        const string changed = "联接字段候选已变化、重复或无效，请刷新后重试。";
        var available = snapshot.Plans.ToDictionary(plan=>plan.SourceColumnId+":"+T(plan.Target,"id"),StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<JoinColumnPlan>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var value in selections.EnumerateArray())
        {
            MetadataWorkbenchRules.Object(value,"sourceColumnId","targetColumnId");
            var source=value.TryGetProperty("sourceColumnId",out var selected)&&selected.ValueKind==JsonValueKind.String&&
                selected.GetString() is { } text&&text.StartsWith(CrossTableStorageColumns.ReservedIdPrefix,StringComparison.Ordinal)
                ?text:MetadataWorkbenchRules.Id(value,"sourceColumnId").ToString(CultureInfo.InvariantCulture);
            var key=source+":"+MetadataWorkbenchRules.Id(value,"targetColumnId").ToString(CultureInfo.InvariantCulture);
            if (!seen.Add(key)) throw new BusinessRuleException(changed);
            if (!available.TryGetValue(key, out var plan)) continue;
            if (!names.Add(plan.Field.JoinColumnName) || !paths.Add(plan.Field.ColumnFullName))
                throw new BusinessRuleException(changed);
            result.Add(plan);
        }
        if (result.Count == 0) throw new BusinessRuleException("没有可添加的联接字段，可能已被创建或候选字段无效");
        if (result.Count != seen.Count) throw new BusinessRuleException(changed);
        // 顺序仍沿原关系/目标字段排序，客户端选择数组顺序不改变原排序规则。
        return snapshot.Plans.Where(result.Contains).ToArray();
    }
    /// <summary>已登记的库内表和页是实际关系，原表名和控件声明须指向同一目标。只有未绑定关系按前缀查找。</summary>
    private static (Dictionary<string, object?>? Table, string Name, long? LinkedPageId) Resolve(
        Dictionary<string, object?> column, IReadOnlyList<Dictionary<string, object?>> tables,
        IReadOnlyList<Dictionary<string, object?>> pages)
    {
        var detail = Definition(column);
        var prefix = T(column, "column_name");
        if (prefix.EndsWith("_id", StringComparison.Ordinal)) prefix = prefix[..^3];
        var joinedName = T(column, "join_table");
        var declaredName = Value(detail, "table");
        var tableId = L(column, "link_config_table_id");
        var pageId = L(column, "link_config_page_id");
        var declaredPage = Value(detail, "pageId");
        var linkedTable = tableId > 0 ? ById(T(column, "link_config_table_id")) : null;
        var linkedPageTable = pageId > 0 ? PageTable(T(column, "link_config_page_id")) : null;
        var declaredPageTable = PageTable(declaredPage);
        var declaredTable = ById(Value(detail, "tableId"));
        var namedTable = ByName(declaredName);
        var targets = new[] { linkedTable, linkedPageTable, declaredPageTable, declaredTable,
                ByName(joinedName), namedTable }
            .OfType<Dictionary<string, object?>>().DistinctBy(table => L(table, "id")).ToArray();
        if (targets.Length > 1 || declaredTable is not null && declaredName.Length > 0 && T(declaredTable, "table_name") != declaredName)
            throw new InvalidOperationException("关系声明中的目标表或页面不一致。");
        if (tableId > 0 && linkedTable is null || pageId > 0 && linkedPageTable is null ||
            declaredPage.Length > 0 && declaredPageTable is null ||
            T(column, "control_kind") == "CascadeTree" && declaredName.Length > 0 && namedTable is null)
            return (null, prefix, null);
        var target = targets.SingleOrDefault() ?? ByName(prefix);
        return (target, target is null ? prefix : T(target, "table_name"), pageId > 0 ? pageId : null);

        Dictionary<string, object?>? ByName(string name) =>
            name.Length == 0 ? null : tables.SingleOrDefault(table => T(table, "table_name") == name);

        Dictionary<string, object?>? ById(string id) =>
            id.Length == 0 ? null : tables.SingleOrDefault(table => T(table, "id") == id);

        Dictionary<string, object?>? PageTable(string id) =>
            id.Length > 0 && pages.SingleOrDefault(page => T(page, "id") == id) is { } page
                ? ById(T(page, "config_table_id")) : null;
    }
    /// <summary>控件JSON只读取目标与显示字段，SQL条件保持文本，绝不执行；重复键拒绝歧义。</summary>
    private static JsonElement Definition(Dictionary<string,object?> column)
    {
        if (T(column, "control_kind") == "CascadeTree")
            return ConfigurationReferenceRules.ReadExplicitSelfTree(T(column, "control_detail")) ?? JsonSerializer.SerializeToElement(new { });
        var kind=T(column,"control_kind");var raw=T(column,"control_detail");if(kind is not("List" or "SelectPage" or "MultiSelectPage")||string.IsNullOrWhiteSpace(raw))return JsonSerializer.SerializeToElement(new{});
        try{using var document=JsonDocument.Parse(raw);if(document.RootElement.ValueKind!=JsonValueKind.Object)throw new JsonException();var keys=new HashSet<string>();if(document.RootElement.EnumerateObject().Any(property=>!keys.Add(property.Name)))throw new JsonException();return document.RootElement.Clone();}catch(JsonException){throw new InvalidOperationException("关联控件明细必须是无重复键的JSON对象。");}
    }
    /// <summary>只将明确字符串或数字ID当作声明值，不解释数组或对象。</summary>
    private static string Value(JsonElement value,string key)=>value.TryGetProperty(key,out var field)&&field.ValueKind is JsonValueKind.String or JsonValueKind.Number?field.ToString():"";
    /// <summary>沿原排序号稳定排列，空排序号按零处理。</summary>
    private static IEnumerable<Dictionary<string,object?>> Sort(IEnumerable<Dictionary<string,object?>> rows)=>rows.OrderBy(row=>Convert.ToInt32(row.GetValueOrDefault("sort_no")??0,CultureInfo.InvariantCulture)).ThenBy(row=>L(row,"id"));
    /// <summary>配置空文本沿原空字符串语义读取。</summary>
    private static string T(IReadOnlyDictionary<string,object?> row,string key)=>SqlRowStore.Text(row,key);
    /// <summary>读取配置整数标识，不经浮点转换。</summary>
    private static long L(IReadOnlyDictionary<string,object?> row,string key)=>SqlRowStore.Id(row,key);
    /// <summary>沿统一数据库标志规则判断联接列。</summary>
    private static bool Flag(IReadOnlyDictionary<string,object?> row,string key)=>MetadataWorkbenchRules.StoredFlag(row.GetValueOrDefault(key))==1;
}
