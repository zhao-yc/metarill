using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
namespace Metarill.Core.Metadata;

/// <summary>级联声明的物理槽及其目标列。实际候选页和业务键资格由读取计划验证。</summary>
public sealed record CrossTableDictionaryLevel(string Prefix,string Table,string NameField,string IdField,string ParentField);

/// <summary>跨表级联各级ID/名称的共同定义；是否物理由统一存储计划决定，不写元数据或执行DDL。</summary>
public static class CrossTableStorageColumns
{
    public const string ReservedIdPrefix="__mt_auto_cross_";
    /// <summary>默认输入、文本框和多行输入均只编辑标量ID，不引入独立候选或写入规则。</summary>
    public static bool IsPlainAuxiliary(ColumnMetadata column)=>string.IsNullOrWhiteSpace(column.ControlKind)||
        column.ControlKind is "Text" or "TextArea";
    /// <summary>明确关联的下拉可占标量存储位，实际候选范围由生成器和回填计划校验。</summary>
    public static bool IsScalarAuxiliary(ColumnMetadata column)=>
        IsPlainAuxiliary(column)||column.ControlKind=="List"&&!string.IsNullOrWhiteSpace(column.LinkConfigTableId);

    /// <summary>生成和配置校验使用同一种级联投影资格，排除虚拟列和联接副本。</summary>
    public static bool CanProjectPageFields(ColumnMetadata column) =>
        column.ControlKind == "CascadeTree" && column.IsVirtualColumn == 0 && !Enabled(column, "isJoinColumn") &&
        column.LogicalType is ("int64" or "int32" or "string");

    /// <summary>已开放的跨表控件发布完整层位，已绑定辅助下拉只发布对应名称。</summary>
    public static IReadOnlySet<string> ProjectedPageFields(IEnumerable<ColumnMetadata> declared,
        IReadOnlyDictionary<string, ColumnMetadata> columns, IReadOnlySet<string> visible)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cascade in declared.Where(CanProjectPageFields))
        foreach (var level in DictionaryLevels(cascade))
        {
            var id = level.Prefix + "_id";
            var name = level.Prefix + "_name";
            if (visible.Contains(cascade.Id))
            {
                if (columns.ContainsKey(id)) fields.Add(id);
                if (columns.ContainsKey(name)) fields.Add(name);
            }
            else if (columns.ContainsKey(name) && columns.TryGetValue(id, out var auxiliary) &&
                visible.Contains(auxiliary.Id) && auxiliary.ControlKind == "List" && IsScalarAuxiliary(auxiliary) &&
                AuxiliaryDisplayField(auxiliary) is { } display &&
                (display == "id" || display.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                    !columns.Keys.Contains(level.Prefix + "_" + display, StringComparer.OrdinalIgnoreCase)))
                fields.Add(name);
        }
        return fields;
    }

    /// <summary>实际发布页可通过原控件开放自动层位，不需要目录中存在合成字段映射。</summary>
    public static bool PublishesPageField(MetadataCatalog catalog, TableMetadata table, PageMetadata page, string field)
    {
        if (table is not { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 } || page.ConfigTableId != table.Id ||
            page.YzProjectId.Length > 0 && page.YzProjectId != catalog.YzProjectId) return false;
        var declared = catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id).ToArray();
        var visible = catalog.ConfigPageColumns.Where(mapping => mapping.ConfigPageId == page.Id &&
                (mapping.YzProjectId.Length == 0 || mapping.YzProjectId == catalog.YzProjectId) &&
                (mapping.IsVisibleInGrid() || mapping.IsVisibleInEdit()))
            .Select(mapping => mapping.ConfigColumnId).ToHashSet(StringComparer.Ordinal);
        var columns = RelationStorageColumns.Expand(table, declared)
            .Where(column => column.IsVirtualColumn == 0 && !MetadataStoragePolicy.IsLayoutField(table,
                column.ControlKind, Enabled(column, "isJoinColumn")))
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        return ProjectedPageFields(declared, columns, visible).Contains(field);
    }

    /// <summary>仅按本项目筛选的非冗余字典可直接发布真实级联名称。</summary>
    public static bool PublishesProjectMultiCrossName(MetadataCatalog catalog, TableMetadata target, PageMetadata page, string field)
    {
        if (target is not { IsRongyu: 0, IsView: 0, IsFunctionTable: 0 } ||
            GlobalCrossTableTarget.Declared(target) ||
            target.YzProjectId.Length > 0 && target.YzProjectId != catalog.YzProjectId ||
            page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length > 0 ||
            !field.EndsWith("_name", StringComparison.Ordinal) || ExactDataManageValues.IsSensitiveField(field) ||
            !IsLogicalPathField(target, catalog.ConfigColumns, field) || !PublishesPageField(catalog, target, page, field))
            return false;
        var storage = MetadataStoragePolicy.ForTable(catalog, target);
        if (!storage.PhysicalColumns.Any(column => column is { ColumnName: "yz_project_id", LogicalType: "int64" or "string" } &&
                GlobalPhysicalRelationValue.IsScalar(storage, target, column)))
            return false;
        var fields = RelationStorageColumns.Expand(target, catalog.ConfigColumns.Where(column => column.ConfigTableId == target.Id));
        return FixedConditionPlan.Compile(page.WhereSql, fields.Select(column => column.ColumnName)).Terms
            .All(GlobalMultipleRelationTarget.IsProjectScope);
    }

    /// <summary>多选与数据库复选共用实际字典页的跨表名称发布证明。</summary>
    public static bool PublishesMultiCrossName(MetadataCatalog catalog, TableMetadata target, PageMetadata page, string field) =>
        GlobalCrossTableTarget.PublishedLogicalCrossName(catalog, target, page, field) is not null ||
        PublishesProjectMultiCrossName(catalog, target, page, field);

    /// <summary>级联辅助下拉按表级显示字段识别显式别名，旧无效明细不证明可见性。</summary>
    private static string? AuxiliaryDisplayField(ColumnMetadata column)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(column.ControlDetail) ? "{}" : column.ControlDetail);
            var root = document.RootElement;
            if (!Object(root) || root.TryGetProperty("catalog", out _) ||
                new[] { "tableId", "table", "pageId", "nameField", "orderBy" }.Any(key =>
                    root.TryGetProperty(key, out var value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String or JsonValueKind.Number)))
                return null;

            var field = root.TryGetProperty("nameField", out var name) ? name.ToString() : "";
            field = string.IsNullOrWhiteSpace(field) ? "name" : SelectionControlDetail.NormalizeNameField(field);
            var order = root.TryGetProperty("orderBy", out var sort) ? sort.ToString() : "";
            _ = ProjectScopedSingleRelationTarget.EffectiveListWhereSql(root, null, fixedQuery: true);
            return MetadataValidation.IsIdentifier(field) && MetadataValidation.IsSortExpression(order) ? field : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>只有实际字典页明确开放且能够证明上游单值来源的已存联接，才可成为本层的普通字段。</summary>
    public static bool IsPublishedStoredProjection(MetadataCatalog catalog,TableMetadata target,MetadataStoragePlan storage,
        PageMetadata page,ColumnMetadata value)
    {
        if(target is not {IsRongyu:1,IsView:0,IsFunctionTable:0}||target.YzProjectId!=catalog.YzProjectId||
            page.ConfigTableId!=target.Id||page.YzProjectId!=catalog.YzProjectId||value.ConfigTableId!=target.Id||
            !catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==value.Id&&
                (field.IsVisibleInGrid()||field.IsVisibleInEdit())))return false;

        return GlobalCrossTableTarget.Declared(target)
            ?GlobalPhysicalRelationValue.IsPublishedStoredCache(catalog,storage,target,value)
            :ProjectScopedSingleRelationTarget.IsStoredProjectLabel(catalog,target,value);
    }

    /// <summary>查找层级使用的唯一可读字典页。中间层还须开放实际父键。</summary>
    public static PageMetadata? DictionaryListPage(MetadataCatalog catalog,TableMetadata target,ColumnMetadata name,string parentField)
    {
        var pages = DictionaryListPages(catalog, target, name, parentField).Take(2).ToArray();
        return pages is [var page] ? page : null;
    }

    /// <summary>实体主键随字典页隐式返回，候选页仍须证明实际父字段及范围。</summary>
    public static bool IsImplicitDictionaryPrimaryLabel(MetadataCatalog catalog, TableMetadata target,
        ColumnMetadata name, MetadataStoragePlan? storage = null) =>
        name.ColumnName == "id" && name.LogicalType == "int64" &&
        GlobalPhysicalRelationValue.IsScalar(storage ?? MetadataStoragePolicy.ForTable(catalog, target), target, name);

    /// <summary>有表级绑定时，只核对实际字典页的投影和范围。</summary>
    private static IEnumerable<PageMetadata> DictionaryListPages(MetadataCatalog catalog, TableMetadata target,
        ColumnMetadata name, string parentField, string? pageId = null)
    {
        var columns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id)).ToArray();
        var parent=columns.SingleOrDefault(column=>string.Equals(column.ColumnName,parentField,StringComparison.OrdinalIgnoreCase));
        if(parentField.Length>0&&parent is null)return [];
        // 实体主键本来就由生成页返回，仍按本层实际父字段确定唯一候选页。
        var primaryLabel = IsImplicitDictionaryPrimaryLabel(catalog, target, name);
        var namePages = primaryLabel ? null : ReadablePages(name.Id);
        var parentPages = parent is null ? null : ReadablePages(parent.Id);
        return catalog.ConfigPages.Where(page=>page.ConfigTableId==target.Id&&(pageId is null||page.Id==pageId)&&
            namePages?.Contains(page.Id)!=false&&parentPages?.Contains(page.Id)!=false&&
            page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length==0&&
            !FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName)).Variables.Any(variable=>
                variable.Equals("parent_id",StringComparison.OrdinalIgnoreCase)||
                variable.Equals("parentId",StringComparison.OrdinalIgnoreCase)));

        HashSet<string> ReadablePages(string fieldId)=>catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId==fieldId&&
            (Visible(field,"isInGrid",field.IsShow)||Visible(field,"isInEdit",field.IsEdit)))
            .Select(field=>field.ConfigPageId).ToHashSet(StringComparer.Ordinal);

        static bool Visible(PageColumnMetadata field,string key,int fallback)=>
            field.Extra.TryGetValue(key,out var enabled)?enabled.ValueKind==JsonValueKind.True||enabled.ToString()=="1":fallback==1;
    }

    /// <summary>页面替换名称时沿用原层唯一候选页，并核对新名称的实际可读资格。</summary>
    public static PageMetadata? DictionaryNameOverridePage(MetadataCatalog catalog, TableMetadata target,
        ColumnMetadata original, ColumnMetadata replacement, string parentField)
    {
        if (target is not { IsRongyu: 0 or 1, IsView: 0, IsFunctionTable: 0 } ||
            original.ConfigTableId != target.Id || replacement.ConfigTableId != target.Id ||
            replacement.IsVirtualColumn != 0 || ExactDataManageValues.IsSensitiveField(replacement.ColumnName) ||
            (replacement.LogicalType != "string" && !MultiValueLabel.IsTyped(replacement.LogicalType)) ||
            ArrayFieldControl.UsesJsonArray(replacement.LogicalType, replacement.ControlKind))
            return null;
        var page = DictionaryListPage(catalog, target, original, parentField);
        return page is not null && DictionaryListPages(catalog, target, replacement, parentField, page.Id).Any()
            ? page : null;
    }

    /// <summary>下拉和级联共用同一发布字典页，名称和重复的固定条件均须通过实际存储证明。</summary>
    public static bool MatchesDictionaryList(MetadataCatalog catalog,TableMetadata source,ColumnMetadata column,
        TableMetadata target,PageMetadata targetPage,ColumnMetadata name,bool allowMissingSourcePages=false,
        Func<ColumnMetadata,bool>? proveProjectField=null)
    {
        var global=GlobalCrossTableTarget.Declared(target);
        if(column.ControlKind!="List"||column.LinkConfigTableId!=target.Id||column.ConfigTableId!=source.Id||
            source.YzProjectId!=catalog.YzProjectId||target.YzProjectId!=catalog.YzProjectId||
            targetPage.YzProjectId!=catalog.YzProjectId||targetPage.ConfigTableId!=target.Id||
            GlobalCrossTableTarget.Declared(source)||global&&target.IsRongyu is not(0 or 1)||
            target.IsFunctionTable!=0||target.IsView!=0||
            (name.LogicalType!="string"&&!MultiValueLabel.IsTyped(name.LogicalType))||
            name.IsVirtualColumn!=0||
            ArrayFieldControl.UsesJsonArray(name.LogicalType,name.ControlKind)||ExactDataManageValues.IsSensitiveField(name.ColumnName))return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        if(global)
        {
            if(!catalog.YzAdminTypes.Any(admin=>admin.Id==targetPage.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))return false;
            // 非冗余字典按实际发布页证明联接终点，名称仍实时读取。
            if(target.IsRongyu==0)GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,target,targetPage,name,
                projectBoundLevel:GlobalCrossTableTarget.PageJoinedConditionFields(catalog,target,targetPage).Count==0);
            else GlobalCrossTableTarget.RequireCrossTableName(catalog,target,targetPage,name,allowAccount:true,projectBoundLevel:true);
        }
        else if(!storage.IsPhysical(name))
        {
            // 项目内实时名称须由调用方按实际发布页编译，并验证同类型单值终点。
            if(target.IsRongyu!=0||name.ControlKind is not("" or "Text" or "TextArea")||
                storage.Kind(name)!=MetadataFieldStorage.Join||!Enabled(name,"isJoinColumn")||
                !catalog.YzAdminTypes.Any(admin=>admin.Id==targetPage.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId)||
                proveProjectField?.Invoke(name)!=true)return false;
        }
        else if(Enabled(name,"isJoinColumn")&&!ProjectScopedSingleRelationTarget.IsStoredProjectLabel(catalog,target,name))return false;
        // 原工作台将已验证的关联表名一并保存。相同表名是映射，不能指向另一张表。
        var joinedTable=column.Extra.GetValueOrDefault("joinTable").ToString();
        if(joinedTable.Length>0&&joinedTable!=target.TableName||
            Enabled(column,"isAutoPostBackQuery")||column.Extra.GetValueOrDefault("linkConfigPageId").ToString() is {Length:>0} declared&&declared!=targetPage.Id)return false;

        var sourcePages=catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id).ToArray();
        var uniquePage=catalog.ConfigPages.Count(page=>page.ConfigTableId==target.Id)==1;
        Dictionary<string,ColumnMetadata>? targetFields=null;
        HashSet<string>? publishedTerms=null;
        IReadOnlySet<string>? publishedJoins=null;
        if(!Matches(column.ControlDetail,requireName:true))return false;
        // 配置阶段可以先保存字段；生成和运行时仍要求实际来源页。
        if(sourcePages.Length==0)
            return allowMissingSourcePages&&UsesPage(ProjectScopedSingleRelationTarget.ListPageId(catalog,new PageMetadata(),column));
        return sourcePages.All(page=>
        {
            var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==column.Id)
                ?.Extra.GetValueOrDefault("controlDetail").ToString();
            if(!Matches(overlay,requireName:false))return false;
            return UsesPage(ProjectScopedSingleRelationTarget.ListPageId(catalog,page,column));
        });

        bool UsesPage(string linked)=>linked==targetPage.Id||string.IsNullOrWhiteSpace(linked)&&uniquePage;

        // 只合并实际目标页已执行的条件。项目和账号等值必须使用物理字段，联接条件仍须证明终点。
        bool RepeatsPublishedConditions(string where)
        {
            if(string.IsNullOrWhiteSpace(where))return true;
            targetFields??=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(field=>field.ConfigTableId==target.Id))
                .ToDictionary(field=>field.ColumnName,StringComparer.Ordinal);
            try
            {
                var plan=FixedConditionPlan.Compile(where,targetFields.Keys);
                publishedTerms??=FixedConditionPlan.Compile(targetPage.WhereSql,targetFields.Keys).Terms
                    .Select(TermKey).ToHashSet(StringComparer.Ordinal);
                foreach(var term in plan.Terms)
                {
                    if(!publishedTerms.Contains(TermKey(term)))return false;
                    if(!term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable))continue;
                    var column=targetFields[term.Field];
                    if(!storage.IsPhysical(column)||Enabled(column,"isJoinColumn"))return false;
                    if(GlobalMultipleRelationTarget.IsProjectScope(term))
                    {
                        if(column.LogicalType is not ("string" or "int64"))return false;
                        continue;
                    }
                    if(term.Field=="yz_project_id"||term.Comparison!=FixedConditionComparison.Equal||
                        term.Values is not [{Kind:FixedConditionValueKind.Variable} variable]||
                        !AccountConditionVariables.IsPageField(variable.Text,term.Field)||
                        column.LogicalType is not ("string" or "int32" or "int64"))return false;
                }
                return plan.Fields.All(field=>
                {
                    var column=targetFields[field];
                    if(ArrayFieldControl.UsesJsonArray(column.LogicalType,column.ControlKind)||ExactDataManageValues.IsSensitiveField(field))return false;
                    if(storage.IsPhysical(column)&&!Enabled(column,"isJoinColumn"))return true;
                    publishedJoins??=target.IsRongyu==1?GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,target,targetPage):
                        global?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,target,targetPage):
                            ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,target,targetPage);
                    return publishedJoins.Contains(field)&&(target.IsRongyu==1||global||proveProjectField?.Invoke(column)==true);
                });
            }
            catch(ArgumentException){return false;}
        }

        // 只规范项目和账号变量的大小写，字符串中的字面值仍须逐字匹配。
        static string TermKey(FixedConditionTerm term)=>term.Comparison==FixedConditionComparison.Equal&&
            term.Values is [{Kind:FixedConditionValueKind.Variable} variable]&&
            (AccountConditionVariables.IsSupported(variable.Text)||GlobalMultipleRelationTarget.IsProjectScope(term))
                ?term.Field+"=@"+variable.Text.ToLowerInvariant():term.ToDefinition();

        // 目标和名称按实际声明核对，排序仍可独立设置。
        bool Matches(string? detail,bool requireName)
        {
            if(string.IsNullOrWhiteSpace(detail))return !requireName||name.ColumnName=="name";
            using var json=JsonDocument.Parse(detail);
            if(json.RootElement.ValueKind!=JsonValueKind.Object)return false;
            var seen=new HashSet<string>(StringComparer.Ordinal);var explicitName=false;
            foreach(var item in json.RootElement.EnumerateObject())
            {
                if(!seen.Add(item.Name)||item.Value.ValueKind is not(JsonValueKind.String or JsonValueKind.Null))return false;
                var value=item.Value.GetString()??"";
                // 空白标识沿用普通下拉的继承规则，实际候选页仍由 UsesPage 复核。
                var declaredValue=!string.IsNullOrWhiteSpace(value);
                if(item.Name=="nameField"&&declaredValue)explicitName=true;
                if(item.Name switch
                {
                    "tableId"=>declaredValue&&value!=target.Id,
                    "table"=>declaredValue&&value!=target.TableName,
                    "pageId"=>declaredValue&&value!=targetPage.Id,
                    "nameField"=>declaredValue&&!SelectionControlDetail.NormalizeNameField(value)
                        .Equals(name.ColumnName,StringComparison.OrdinalIgnoreCase),
                    "whereSql"=>!RepeatsPublishedConditions(value),
                    "orderBy"=>false,
                    _=>true
                })return false;
            }
            return !requireName||explicitName||name.ColumnName=="name";
        }
    }

    /// <summary>页面可配置显示和候选顺序，实际节点与父字段仍使用表级固定定义。</summary>
    public static bool KeepsDefinition(string tableDetail, string? pageDetail) =>
        KeepsDefinition(tableDetail, pageDetail, allowPageRoleAliases: false);

    /// <summary>实体可单独证明页面角色改名，其他用途仍按表级角色比较。</summary>
    public static bool KeepsDefinition(string tableDetail, string? pageDetail, bool allowPageRoleAliases, bool allowPageNames = false)
    {
        if (string.IsNullOrWhiteSpace(pageDetail))
            return true;
        if (JsonNode.Parse(tableDetail) is not JsonObject baseline ||
            JsonNode.Parse(pageDetail) is not JsonObject effective)
            return false;
        return KeepsDefinition(baseline, effective) ||
            (allowPageRoleAliases && PageRoleStorageKeys(tableDetail, pageDetail, allowPageNames) is not null);
    }

    /// <summary>只有同一物理路径可把页面角色映射到表级角色，节点、父字段与缓存槽都须一致。</summary>
    public static IReadOnlyDictionary<string, string>? PageRoleStorageKeys(string tableDetail, string pageDetail, bool allowPageNames = false)
    {
        if (JsonNode.Parse(tableDetail) is not JsonObject baseline ||
            JsonNode.Parse(pageDetail) is not JsonObject effective ||
            CascadeSourceMode.Read(baseline) != "crossTable" || CascadeSourceMode.Read(effective) != "crossTable" ||
            baseline["levels"] is not JsonArray storedLevels || effective["levels"] is not JsonArray pageLevels ||
            storedLevels.Count != pageLevels.Count || storedLevels.Count < 2)
            return null;
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        var storage = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < storedLevels.Count; index++)
        {
            if (storedLevels[index] is not JsonObject stored || pageLevels[index] is not JsonObject page ||
                ReadLevelRole(stored) is not { } storedKey || ReadLevelRole(page) is not { } pageKey ||
                !storage.Add(storedKey) || !mapping.TryAdd(pageKey, storedKey))
                return null;
            stored.Remove("key");
            page.Remove("key");
            // 非冗余名称是实时投影。调用方开启此选项后仍须用原字典页验证两种名称。
            if (allowPageNames)
            {
                if (page["nameField"] is { } name && name.GetValueKind() != JsonValueKind.String)
                    return null;
                stored.Remove("nameField");
                page.Remove("nameField");
            }
        }
        return KeepsDefinition(baseline, effective) ? mapping : null;

        // 旧元数据可省略 key，原级联读取会按目标表名定位该层。
        static string? ReadLevelRole(JsonObject level)
        {
            if (level["table"] is not JsonValue table || !table.TryGetValue<string>(out var tableName) ||
                string.IsNullOrWhiteSpace(tableName))
                return null;
            if (level["key"] is null)
                return tableName;
            if (level["key"] is not JsonValue role || !role.TryGetValue<string>(out var key))
                return null;
            return JavaWhitespace.IsBlank(key) ? tableName : key;
        }
    }

    /// <summary>从解析副本清除约定的展示属性，再比较全部剩余定义。</summary>
    private static bool KeepsDefinition(JsonObject baseline, JsonObject effective)
    {
        if (effective["displayJoiner"] is { } joiner && joiner.GetValueKind() != JsonValueKind.String)
            return false;
        baseline.Remove("displayJoiner");
        effective.Remove("displayJoiner");
        NormalizePagePresentation(baseline);
        NormalizePagePresentation(effective);
        return JsonNode.DeepEquals(baseline, effective);
    }

    /// <summary>排序和标题仅用于页面。原编辑器补齐的默认业务列与省略方式等效。</summary>
    private static void NormalizePagePresentation(JsonObject definition)
    {
        definition["sourceMode"] = CascadeSourceMode.Read(definition);
        if (definition["levels"] is not JsonArray levels)
            return;

        var titles = definition["labels"];
        if (titles is null || titles is JsonObject labels && labels.All(label => label.Value?.GetValueKind() == JsonValueKind.String))
            definition.Remove("labels");

        // 根层没有上级。只合并缺省和空值，真实父字段始终保留供比较。
        if (levels.FirstOrDefault() is JsonObject root)
            RemoveDefaultProperty(root, "parentField", "");

        var crossTable = CascadeSourceMode.Read(definition) == "crossTable";
        ApplyLegacyLevelDefaults(definition);
        foreach (var level in levels.OfType<JsonObject>())
        {
            var order = level["orderBy"];
            if (order is null || order.GetValueKind() == JsonValueKind.String)
                level.Remove("orderBy");

            CascadeTreeStorageColumns.NormalizeTargetFields(level);
            RemoveDefaultProperty(level, "idField", "id");
            RemoveDefaultProperty(level, "nameField", "name");
            if (crossTable && level["table"] is JsonValue table && table.TryGetValue<string>(out var tableName) &&
                !string.IsNullOrWhiteSpace(tableName))
            {
                RemoveDefaultProperty(level, "key", tableName);
                RemoveDefaultProperty(level, "columnPrefix", tableName);
            }

            var prefix = level["columnPrefix"] ?? level["table"];
            if (prefix is not JsonValue value || !value.TryGetValue<string>(out var name) || string.IsNullOrEmpty(name))
                continue;

            RemoveDefaultProperty(level, "idPropertyName", MetadataNames.Camel(name + "_id"));
            RemoveDefaultProperty(level, "namePropertyName", MetadataNames.Camel(name + "_name"));
        }
    }

    /// <summary>原 Java 用目标表名补齐旧配置的空层标识和前缀，仅在解析副本上应用默认值。</summary>
    public static bool ApplyLegacyLevelDefaults(JsonObject definition)
    {
        if (CascadeSourceMode.Read(definition) != "crossTable" || definition["levels"] is not JsonArray levels)
            return false;

        var changed = false;
        foreach (var level in levels.OfType<JsonObject>())
        {
            if (level["table"] is not JsonValue table || !table.TryGetValue<string>(out var name) ||
                string.IsNullOrWhiteSpace(name))
                continue;

            changed |= ReplaceBlank(level, "key", name);
            changed |= ReplaceBlank(level, "columnPrefix", name);
        }
        return changed;

        static bool ReplaceBlank(JsonObject level, string property, string fallback)
        {
            if (level[property] is not JsonValue value || !value.TryGetValue<string>(out var text) ||
                !JavaWhitespace.IsBlank(text))
                return false;

            level[property] = fallback;
            return true;
        }
    }

    /// <summary>只归一原契约的默认值，保留不同映射、大小写和非字符串供差异比较。</summary>
    private static void RemoveDefaultProperty(JsonObject level, string property, string defaultName)
    {
        var node = level[property];
        if (node is null || node is JsonValue value && value.TryGetValue<string>(out var name) && name == defaultName)
            level.Remove(property);
    }

    /// <summary>沿原columnPrefix派生缺失列，显式声明包括错误类型和虚拟列均不覆盖。</summary>
    internal static IReadOnlyList<ColumnMetadata> Expand(TableMetadata table,IReadOnlyList<ColumnMetadata> columns)
    {
        if(table.IsRongyu is not(0 or 1)||table.IsFunctionTable!=0||table.IsView!=0)return columns;var result=columns.ToList();
        foreach(var source in columns.Where(column=>column.ControlKind=="CascadeTree"&&column.IsVirtualColumn==0&&!Enabled(column,"isJoinColumn")&&column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&column.LogicalType.ToLowerInvariant() is ("string" or "int64" or "int32")))
        {
            var prefixes=LevelPrefixes(source);if(prefixes.Count==0)continue;
            foreach(var prefix in prefixes)foreach(var suffix in new[]{"_id","_name"})
            {
                var name=prefix+suffix;if(result.Any(column=>column.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase)))continue;
                var id=ReservedIdPrefix+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new[]{table.Id,source.Id,source.ColumnName,name}))));if(result.Any(column=>column.Id==id))throw new InvalidOperationException("跨表派生字段标识冲突。");
                // 末级 INT 只约束本身。未声明的祖先槽保持可容纳 BIGINT 的整数类型。
                var logical=suffix=="_id"?(source.LogicalType.Equals("string",StringComparison.OrdinalIgnoreCase)?"string":"int64"):"string";var length=source.LogicalType.Equals("string",StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(source.ColumnLength)?source.ColumnLength:"50";
                result.Add(new(){Id=id,ConfigTableId=table.Id,YzProjectId=source.YzProjectId,ColumnName=name,Name=prefix+(suffix=="_id"?"ID":"名称"),LogicalType=logical,ColumnType=logical=="int64"?"bigint":"nvarchar",ColumnLength=logical=="string"?length:"",SortNo=source.SortNo,IsDbNotNull=0});
            }
        }
        return result.ToArray();
    }
    /// <summary>逐层解析目标键，校验唯一索引后才允许绑定。</summary>
    public static ColumnMetadata? AlternateLevelKey(MetadataCatalog catalog, TableMetadata target, JsonElement level)
    {
        var name = CascadeTreeStorageColumns.NormalizePrimaryField(Text(level, "idField", "id"));
        if (name == "id")
            return null;
        var (key, _) = CascadeTreeStorageColumns.ResolveNodeKey(catalog, target, name, allowInt32: true);
        return key;
    }

    /// <summary>精简运行时目录保留各层实际引用的业务键索引，由完整计划验证坏定义。</summary>
    public static IReadOnlySet<(string TableId,string IndexId)> RequiredNodeIndexes(MetadataCatalog catalog)
    {
        var result = new HashSet<(string TableId,string IndexId)>();
        foreach (var control in catalog.ConfigColumns.Where(column => column.ControlKind == "CascadeTree"))
        {
            if (LevelPrefixes(control).Count == 0)
                continue;
            using var json = JsonDocument.Parse(control.ControlDetail);
            foreach (var level in json.RootElement.GetProperty("levels").EnumerateArray())
            {
                var target = catalog.ConfigTables.SingleOrDefault(table => table.TableName == Text(level, "table", ""));
                if (target is null)
                    continue;
                try
                {
                    if (AlternateLevelKey(catalog, target, level) is { } alternate &&
                        CascadeTreeStorageColumns.ResolveNodeKey(catalog, target, alternate.ColumnName, allowInt32: true).IndexId is { } index)
                        result.Add((target.Id,index));
                }
                catch (NotSupportedException)
                {
                    // 不产生推断索引，读取与存储计划仍会报告无效业务键。
                }
            }
        }
        return result;
    }

    /// <summary>在完整固定跨表定义中识别其逻辑 ID 或名称。</summary>
    public static bool ContainsPathField(ColumnMetadata source,string field)=>
        LevelPrefixes(source).Any(prefix=>field==prefix+"_id"||field==prefix+"_name");

    /// <summary>直接联接允许使用层前缀或物理 ID 字段名，按 MySQL 列名规则匹配已声明层位。</summary>
    public static bool MatchesJoinLayer(string segment, string prefix) =>
        segment.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
        segment.Equals(prefix + "_id", StringComparison.OrdinalIgnoreCase);

    /// <summary>识别冗余表中声明使用文本业务键的父层；候选和缓存仍须验证完整发布路径。</summary>
    public static bool DeclaresStoredTextKey(MetadataCatalog catalog,TableMetadata table,ColumnMetadata slot)=>
        slot.LogicalType=="string"&&DeclaresStoredKey(catalog,table,slot,"string");

    /// <summary>识别冗余槽中声明的 INT 业务键，实际发布页和完整路径由调用方复核。</summary>
    public static bool DeclaresStoredInt32Key(MetadataCatalog catalog,TableMetadata table,ColumnMetadata slot)=>
        slot.LogicalType is ("int32" or "int64" or "string")&&DeclaresStoredKey(catalog,table,slot,"int32");

    private static bool DeclaresStoredKey(MetadataCatalog catalog,TableMetadata table,ColumnMetadata slot,string type)
    {
        if(table.IsRongyu!=1)return false;
        foreach(var control in catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id&&column.ControlKind=="CascadeTree"))
        {
            var prefixes=LevelPrefixes(control);
            var index=prefixes.TakeWhile(prefix=>prefix+"_id"!=slot.ColumnName).Count();
            if(index==prefixes.Count)continue;
            using var json=JsonDocument.Parse(control.ControlDetail);
            var level=json.RootElement.GetProperty("levels")[index];
            var tableName=Text(level,"table","");
            var key=CascadeTreeStorageColumns.NormalizePrimaryField(Text(level,"idField","id"));
            if(key!="id"&&catalog.ConfigTables.SingleOrDefault(candidate=>candidate.TableName==tableName) is {} target&&
                catalog.ConfigColumns.Any(column=>column.ConfigTableId==target.Id&&string.Equals(column.ColumnName,key,StringComparison.OrdinalIgnoreCase)&&column.LogicalType==type))
                return true;
        }
        return false;
    }

    /// <summary>只识别实际发布页用作父参数的文本级联层位，路径由数据层完整复核。</summary>
    public static bool DeclaresStoredTextParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        DeclaresStoredParent(catalog,table,page,int32Key:false);

    /// <summary>原下拉和选档可声明物理 INT 业务父槽，读取及维护编译时再检查完整路径。</summary>
    public static bool DeclaresStoredInt32Parent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        DeclaresStoredParent(catalog,table,page,int32Key:true);

    private static bool DeclaresStoredParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool int32Key)
    {
        if(table.IsRongyu!=1||page.ConfigTableId!=table.Id)return false;
        var declared=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        if(!declared.Any(column=>column.ControlKind=="CascadeTree"))return false;
        var columns=RelationStorageColumns.Expand(table,declared);
        var keys=columns.Where(column=>int32Key?DeclaresStoredInt32Key(catalog,table,column):
            DeclaresStoredTextKey(catalog,table,column)).Select(column=>column.ColumnName).ToHashSet(StringComparer.Ordinal);
        if(keys.Count==0)return false;
        var condition=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        return condition.Terms.Any(term=>keys.Contains(term.Field)&&term.Values.Any(value=>
            value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text)));
    }

    /// <summary>固定条件在非冗余表上引用跨表层位时，按逻辑路径比较，原稀疏存储位不作为值。</summary>
    public static bool IsLogicalPathField(TableMetadata table,IEnumerable<ColumnMetadata> columns,string field)=>
        table.IsRongyu==0&&columns.Any(source=>source.ConfigTableId==table.Id&&source.ControlKind=="CascadeTree"&&
            source.IsVirtualColumn==0&&!Enabled(source,"isJoinColumn")&&ContainsPathField(source,field));

    /// <summary>只使用全局固定层级的结构形状；页覆盖不能改变表结构，系统列前缀不作托管列。</summary>
    internal static IReadOnlyList<string> LevelPrefixes(ColumnMetadata source)=>
        DictionaryLevels(source).Select(level=>level.Prefix).ToArray();

    /// <summary>沿结构扩展的同一规则解析表级定义，供配置入口识别级联占用的槽位。</summary>
    public static IReadOnlyList<CrossTableDictionaryLevel> DictionaryLevels(ColumnMetadata source) =>
        DictionaryLevels(source, source.ControlDetail);

    /// <summary>解析同一来源的有效页面定义，保留实际名称、父字段及业务节点键。</summary>
    public static IReadOnlyList<CrossTableDictionaryLevel> DictionaryLevels(ColumnMetadata source, string detail)
    {
        try
        {
            using var json=JsonDocument.Parse(detail);var root=json.RootElement;if(!Object(root)||CascadeSourceMode.Read(root)!="crossTable"||!root.TryGetProperty("levels",out var levels)||levels.ValueKind!=JsonValueKind.Array||levels.GetArrayLength()<2)return [];
            var result=new List<CrossTableDictionaryLevel>();var keys=new HashSet<string>(StringComparer.Ordinal);var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var level in levels.EnumerateArray())
            {
                if(!Object(level))return [];
                var table=Text(level,"table","");var prefix=Text(level,"columnPrefix",table);
                var name=CascadeTreeStorageColumns.NormalizePrimaryField(Text(level,"nameField","name"));
                var id=CascadeTreeStorageColumns.NormalizePrimaryField(Text(level,"idField","id"));
                var parent=result.Count==0?"":Text(level,"parentField","");
                foreach(var identifier in new[]{table,prefix,name,id})MetadataValidation.RequireIdentifier(identifier);
                if(!keys.Add(Text(level,"key",table))||!names.Add(prefix)||prefix is "yz_project" or "insert_manager" or "update_manager" or "insert_user" or "update_user")return [];
                if(result.Count>0)MetadataValidation.RequireIdentifier(parent);
                result.Add(new(prefix,table,name,id,parent));
            }
            return result[^1].Prefix+"_id"==source.ColumnName?result:[];
        }
        catch(Exception error)when(error is JsonException or ArgumentException or InvalidOperationException){return [];}
    }
    /// <summary>重复键不能依赖最后值覆盖影响存储计划。</summary>
    private static bool Object(JsonElement value)=>value.ValueKind==JsonValueKind.Object&&value.EnumerateObject().Select(field=>field.Name).Distinct(StringComparer.Ordinal).Count()==value.EnumerateObject().Count();
    /// <summary>不把非文本元数据转换为标识符。</summary>
    private static string Text(JsonElement value,string key,string fallback)=>!value.TryGetProperty(key,out var item)||item.ValueKind==JsonValueKind.Null?fallback:item.ValueKind==JsonValueKind.String?JavaWhitespace.IsBlank(item.GetString())?fallback:item.GetString()!:throw new ArgumentException("级联配置应为文本。");
    /// <summary>联接/虚拟来源不能派生实体列。</summary>
    private static bool Enabled(ColumnMetadata column,string key)=>column.Extra.TryGetValue(key,out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
}
