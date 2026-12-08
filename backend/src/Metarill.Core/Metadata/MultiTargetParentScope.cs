using System.Text.Json;
using Metarill.Core.Security;

namespace Metarill.Core.Metadata;

/// <summary>原多值目标页的父参数绑定同一业务父表，可由实际物理列或稀疏级联还原。</summary>
public sealed record MultiSourceParent(ColumnMetadata Column,IReadOnlyList<PageMetadata> LogicalPages)
{
    /// <summary>同一个页面父参数约束的其它层位或物理列，名称读取也必须证明这些键一致。</summary>
    public IReadOnlyList<ColumnMetadata> AdditionalColumns { get; init; } = [];
    /// <summary>保留本次父键证明使用的实际来源页，冗余字段也能复核已发布的级联层位。</summary>
    public IReadOnlyList<PageMetadata> SourcePages { get; init; } = [];
}

/// <summary>多值页的父键来自固定关系，不由候选请求决定外键路径。</summary>
public sealed record MultiTargetParentScope(TableMetadata Parent,ColumnMetadata Target,bool Logical)
{
    public bool Global=>GlobalCrossTableTarget.Declared(Parent);
    /// <summary>实际父键为独立自树业务键。即使树全局发布，也按节点及祖先范围校验。</summary>
    public bool SelfTreeBusinessParent { get; init; }
    /// <summary>数据适配器从实际冗余字典页确认的跨表 INT 键，供来源页选择物理槽。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ColumnMetadata? StoredCrossInt32Key { get; init; }
    public IReadOnlyList<MultiTargetParentScope> AdditionalTargets { get; init; } = [];

    /// <summary>按稳定字段 ID 检查目标范围，稀疏逻辑位须使用其真实路径。</summary>
    public bool HasTarget(string columnId,bool logicalOnly=false)=>
        Target.Id==columnId&&(!logicalOnly||Logical)||
        AdditionalTargets.Any(scope=>scope.Target.Id==columnId&&(!logicalOnly||scope.Logical));

    /// <summary>实际级联层位使用已证唯一的业务列。普通物理父或级联主键沿用 id。</summary>
    public ColumnMetadata? LogicalAlternateKey(MetadataCatalog catalog,TableMetadata table)
    {
        if(!Logical)return null;
        ColumnMetadata? result=null;
        var found=false;
        foreach(var control in catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id&&
            column.ControlKind=="CascadeTree"&&column.IsVirtualColumn==0))
        {
            var prefixes=CrossTableStorageColumns.LevelPrefixes(control);
            var index=Array.FindIndex(prefixes.ToArray(),prefix=>prefix+"_id"==Target.ColumnName);
            if(index<0)continue;
            using var detail=System.Text.Json.JsonDocument.Parse(control.ControlDetail);
            var key=CrossTableStorageColumns.AlternateLevelKey(catalog,Parent,detail.RootElement.GetProperty("levels")[index]);
            if(found&&result?.Id!=key?.Id)throw Invalid();
            result=key;
            found=true;
        }
        if(!found)throw Invalid();
        return result;
    }

    /// <summary>合并同父参数之前核对实际业务列；同表的代理主键和业务键代表不同值域。</summary>
    public bool HasSameLogicalKey(MetadataCatalog catalog,TableMetadata table)
    {
        if(!Logical)return false;
        var key=LogicalAlternateKey(catalog,table);
        return AdditionalTargets.All(scope=>scope.Logical&&scope.Parent.Id==Parent.Id&&
            scope.LogicalAlternateKey(catalog,table)?.Id==key?.Id);
    }

    /// <summary>多个稀疏层位只在实际使用同一个唯一文本业务键时共用父参数；全局父须由用途显式开放。</summary>
    public bool HasCompoundLogicalTextKey(MetadataCatalog catalog,TableMetadata table,bool allowGlobalParent=false)=>
        Logical&&(!Global||allowGlobalParent)&&AdditionalTargets.Count>0&&table.IsRongyu==0&&
        table.YzProjectId==catalog.YzProjectId&&Parent.YzProjectId==catalog.YzProjectId&&
        Target.LogicalType=="string"&&AdditionalTargets.All(scope=>scope.Target.LogicalType=="string")&&
        LogicalAlternateKey(catalog,table) is {LogicalType:"string"}&&HasSameLogicalKey(catalog,table);

    /// <summary>原多选目标页可以用多个已证明的字段匹配同一业务父记录。</summary>
    public static MultiTargetParentScope? CompileSelectionPage(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition,
        bool allowGlobalParent=false)=>
        CompilePublishedPage(catalog,table,condition,checkbox:false,allowGlobalParent:allowGlobalParent);

    /// <summary>实际多选页可显式开放项目内冗余目标的多个物理父键。</summary>
    public static MultiTargetParentScope? CompileSelectionPage(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition,
        bool allowGlobalParent,bool allowStoredPhysicalParents)=>
        CompilePublishedPage(catalog,table,condition,checkbox:false,allowGlobalParent:allowGlobalParent,
            allowStoredPhysicalParents:allowStoredPhysicalParents);

    /// <summary>数据库复选发布页可用显式物理父字段，项目内冗余目标的同父组合须由调用方证明。</summary>
    public static MultiTargetParentScope? CompileCheckboxPage(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition,
        bool allowGlobalParent=false,bool allowStoredPhysicalParents=false)=>
        CompilePublishedPage(catalog,table,condition,checkbox:true,allowGlobalParent:allowGlobalParent,
            allowStoredPhysicalParents:allowStoredPhysicalParents);

    /// <summary>全局发布页可使用同一真实父表的物理父字段和已声明级联层位，父页由调用方逐项核对。</summary>
    public static MultiTargetParentScope? CompileGlobalPage(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition,bool checkbox=false)=>
        CompilePublishedPage(catalog,table,condition,checkbox,globalTarget:true,allowGlobalParent:true);

    /// <summary>经发布证明的冗余全局多值字典也可用多个物理字段限定同一实际父记录。</summary>
    internal static MultiTargetParentScope? CompileStoredGlobalPage(MetadataCatalog catalog,TableMetadata table,
        FixedConditionPlan condition,bool checkbox)=>
        CompilePublishedPage(catalog,table,condition,checkbox,globalTarget:true,allowGlobalParent:true,allowStoredPhysicalParents:true);

    /// <summary>下拉字典把实际页面和控件的父参数合成同一组发布范围。</summary>
    public static MultiTargetParentScope? CompileListPage(MetadataCatalog catalog,TableMetadata table,
        IEnumerable<FixedConditionTerm> terms)=>CompileListPage(catalog,table,terms,allowGlobalParent:table.IsRongyu==0);

    /// <summary>混合存储的字典页开放全局物理父字段后，由调用方继续核对真实级联。</summary>
    public static MultiTargetParentScope? CompileListPage(MetadataCatalog catalog,TableMetadata table,
        IEnumerable<FixedConditionTerm> terms,bool allowGlobalParent)
    {
        // 同一物理列可重复声明，原前端的两种父参数拼法语义一致。
        var declarations=terms.Where(ParentTerm).Select(term=>
            term is {Comparison:FixedConditionComparison.Equal,Values:[{Kind:FixedConditionValueKind.Variable} value]}&&
            IsParameter(value.Text)?term.Field+"=@parentId":term.ToDefinition()).Distinct(StringComparer.Ordinal);
        var fields=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id))
            .Select(column=>column.ColumnName);
        var condition=FixedConditionPlan.Compile(string.Join(" AND ",declarations),fields);
        return CompileProjectSelfTreeParent(catalog,table,condition) ??
            CompileSelectionPage(catalog,table,condition,allowGlobalParent,allowStoredPhysicalParents:true);
    }

    /// <summary>识别可能由冗余级联证明的全局文本父范围，实际发布层位仍由调用方复核。</summary>
    public static MultiTargetParentScope? CompileStoredTextGlobalPage(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition)
    {
        if(table.IsRongyu!=1||GlobalCrossTableTarget.Declared(table))return null;
        var terms=condition.Terms.Where(ParentTerm).ToArray();
        if(terms.Length==0)return null;
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id)
            .ToDictionary(column=>column.ColumnName,StringComparer.Ordinal);
        if(terms.Any(term=>!columns.TryGetValue(term.Field,out var column)||
            !catalog.ConfigTables.Any(parent=>parent.Id==column.LinkConfigTableId&&GlobalCrossTableTarget.Declared(parent))||
            !CrossTableStorageColumns.DeclaresStoredTextKey(catalog,table,column)))return null;
        return CompileSelectionPage(catalog,table,condition,allowGlobalParent:true,allowStoredPhysicalParents:true)
            is {Global:true,Logical:false} parent?parent:null;
    }

    private static MultiTargetParentScope? CompilePublishedPage(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition,
        bool checkbox,bool globalTarget=false,bool allowGlobalParent=false,bool allowStoredPhysicalParents=false)
    {
        var terms=condition.Terms.Where(ParentTerm).ToArray();
        if(terms.Length<=1)return Compile(catalog,table,condition,checkbox);
        // 冗余字典仅接受实际物理父列，全局父由明确开放该用途的发布入口校验。
        var storedPhysical=allowStoredPhysicalParents&&table.IsRongyu==1;
        if(table.IsRongyu!=0&&!storedPhysical||GlobalCrossTableTarget.Declared(table)!=globalTarget)throw Invalid();
        var fields=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id))
            .Select(column=>column.ColumnName).ToArray();
        var scopes=terms.Select(term=>Compile(catalog,table,FixedConditionPlan.Compile(term.ToDefinition(),fields),checkbox)!)
            .DistinctBy(scope=>scope.Target.Id).OrderByDescending(scope=>scope.Logical)
            .ThenBy(scope=>scope.Target.Id,StringComparer.Ordinal).ToArray();
        var parent=scopes[0];
        if(parent.Global&&!allowGlobalParent||storedPhysical&&scopes.Any(scope=>scope.Logical)||
            scopes.Any(scope=>scope.Parent.Id!=parent.Parent.Id))throw Invalid();
        return parent with{AdditionalTargets=scopes[1..]};
    }

    /// <summary>只从已编译的元数据识别父参数，值由实际入口绑定。</summary>
    private static bool ParentTerm(FixedConditionTerm term)=>term.Values.Any(value=>
        value.Kind==FixedConditionValueKind.Variable&&IsParameter(value.Text));

    public static bool IsParameter(string variable)=>variable.Equals("parent_id",StringComparison.OrdinalIgnoreCase)||
        variable.Equals("parentId",StringComparison.OrdinalIgnoreCase);

    /// <summary>父参数只允许一处等值条件；目标的其它条件仍交给页面读取计划。</summary>
    public static MultiTargetParentScope? Compile(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition)=>
        Compile(catalog,table,condition,checkbox:false);

    /// <summary>物理父列优先使用明确的表关系；原下拉和单选也可通过已发布页证明实体，不能回退到同名表。</summary>
    public static TableMetadata? DeclaredPhysicalParent(MetadataCatalog catalog,ColumnMetadata column)
    {
        if(column.LinkConfigTableId.Length>0)
            return catalog.ConfigTables.SingleOrDefault(table=>table.Id==column.LinkConfigTableId);
        if(column.ControlKind is not("List" or "SelectPage"))return null;
        var linkedPage=column.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        using var definition=string.IsNullOrWhiteSpace(column.ControlDetail)?null:
            System.Text.Json.JsonDocument.Parse(column.ControlDetail);
        var detail=definition?.RootElement;
        var pageId=detail is {ValueKind:System.Text.Json.JsonValueKind.Object} json&&json.TryGetProperty("pageId",out var item)
            &&item.ValueKind!=System.Text.Json.JsonValueKind.Null?item.ToString():"";
        if(pageId.Length==0&&linkedPage.Length==0)return null;
        var published=catalog.ConfigPages.SingleOrDefault(page=>page.Id==(pageId.Length>0?pageId:linkedPage))??throw Invalid();
        var table=catalog.ConfigTables.SingleOrDefault(candidate=>candidate.Id==published.ConfigTableId)??throw Invalid();
        if(published.YzProjectId.Length>0&&published.YzProjectId!=catalog.YzProjectId||
            GlobalCrossTableTarget.Declared(table)&&
                (published.YzProjectId!=catalog.YzProjectId||!catalog.YzAdminTypes.Any(admin=>admin.Id==published.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))||
            GlobalSingleRelationTarget.ResolveTarget(catalog,column).Id!=table.Id||
            linkedPage.Length>0&&!catalog.ConfigPages.Any(page=>page.Id==linkedPage&&page.ConfigTableId==table.Id))
            throw Invalid();
        return table;
    }

    /// <summary>原复选控件可以显式绑定自定义物理父键，并允许目标使用 int32。</summary>
    public static MultiTargetParentScope? CompileCheckboxParent(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition)=>
        Compile(catalog,table,condition,checkbox:true);

    /// <summary>普通复选字典的发布物理父字段可以有多个，但必须指向同一真实项目父表。</summary>
    public static MultiTargetParentScope? CompileProjectCheckboxPhysicalPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        var condition=ProjectCheckboxPhysicalConditions(catalog,table,page);
        if(condition is null||!condition.Terms.Any(ParentTerm))return null;
        var parent=CompileCheckboxPage(catalog,table,condition,allowStoredPhysicalParents:true);
        return parent is { Global:false, Logical:false } && parent.AdditionalTargets.All(scope=>!scope.Logical)
            ? parent : null;
    }

    /// <summary>多值字典的父字段来自同一棵发布树，账号及精确范围另由有效的物理字段约束。</summary>
    public static MultiTargetParentScope? CompileProjectSelfTreeMultiPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        ProjectCheckboxPhysicalConditions(catalog,table,page,
            allowAccount:page.Extra.GetValueOrDefault("type").ToString() is "" or "0" or "1" or "2",
            allowExactPhysical:true,allowJoinedTree:true) is {} syntax
            ?CompileProjectSelfTreeParent(catalog,table,syntax,page,allowGlobalTree:true):null;

    /// <summary>原下拉和选档共用发布的自树父键。物理精确范围另由实际目标页绑定角色值。</summary>
    public static MultiTargetParentScope? CompileProjectSelfTreeSinglePage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        var singlePage=page.Extra.GetValueOrDefault("type").ToString() is "" or "0" or "1";
        return ProjectCheckboxPhysicalConditions(catalog,table,page,
            allowAccount:singlePage,allowExactPhysical:singlePage,allowJoinedTree:singlePage) is {} syntax
            ?CompileProjectSelfTreeParent(catalog,table,syntax,page,allowGlobalTree:true):null;
    }

    /// <summary>按项目发布的全局字典与业务来源均验证实际树父。业务页的物理精确列由调用入口单独授权。</summary>
    public static MultiTargetParentScope? CompileProjectBoundGlobalSelfTreePage(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool businessSource=false) =>
        CompileProjectBoundGlobalSelfTreePage(catalog,table,page,businessSource,selectPage:false,
            allowStoredDictionary:!businessSource&&table.IsRongyu==1&&GlobalCrossTableTarget.Declared(table)&&
                (page.Extra.GetValueOrDefault("type").ToString()=="1"||
                    GlobalSingleRelationTarget.HasExplicitListReference(catalog,table,page)));

    /// <summary>原多选使用 type=2 字典页，复选也可继续绑定原普通字典页。</summary>
    public static MultiTargetParentScope? CompileProjectBoundGlobalSelfTreeMultiPage(
        MetadataCatalog catalog, TableMetadata table, PageMetadata page, bool checkbox = false) =>
        CompileProjectBoundGlobalSelfTreeMultiPage(catalog,table,page,checkbox,allowExact:false);

    /// <summary>调用方另行绑定实际角色值。这里仅证明精确页的真实匹配列、项目和父键。</summary>
    public static MultiTargetParentScope? CompileProjectBoundGlobalSelfTreeMultiPage(
        MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool checkbox,bool allowExact)
    {
        var selectPage=page.Extra.GetValueOrDefault("type").ToString()=="2";
        return selectPage||checkbox
            ? CompileProjectBoundGlobalSelfTreePage(catalog,table,page,businessSource:false,selectPage:selectPage,
                allowStoredDictionary:true,allowExactPhysical:allowExact&&GlobalCrossTableTarget.DeclaresExactPage(table,page))
            : null;
    }

    private static MultiTargetParentScope? CompileProjectBoundGlobalSelfTreePage(
        MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool businessSource,bool selectPage,
        bool allowStoredDictionary=false,bool allowExactPhysical=false)
    {
        var pageType = page.Extra.GetValueOrDefault("type").ToString();
        if(!GlobalCrossTableTarget.Declared(table)||(table.IsRongyu!=0&&!((businessSource||allowStoredDictionary)&&table.IsRongyu==1))||
            (selectPage ? pageType!="2" : pageType is not ("" or "0" or "1"))||
            table.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||
            !ReferenceEquals(catalog.ConfigTables.SingleOrDefault(item=>item.Id==table.Id),table)||
            !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(item=>item.Id==page.Id),page)||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            return null;
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        if(!storage.PhysicalColumns.Any(column=>column is {ColumnName:"yz_project_id",LogicalType:"int64" or "string"}&&
            GlobalPhysicalRelationValue.IsScalar(storage,table,column)))return null;
        var condition=ProjectCheckboxPhysicalConditions(catalog,table,page,allowAccount:true,
            allowExactPhysical:businessSource||allowExactPhysical,allowGlobalDictionary:true);
        return condition is not null&&condition.Terms.Any(GlobalMultipleRelationTarget.IsProjectScope)
            ?CompileProjectSelfTreeParent(catalog,table,condition,page,allowGlobalTree:true,allowGlobalDictionary:true):null;
    }

    /// <summary>每个父条件均须使用同一自树业务键，不能和普通外键主键混用。</summary>
    private static MultiTargetParentScope? CompileProjectSelfTreeParent(MetadataCatalog catalog,TableMetadata table,
        FixedConditionPlan condition,PageMetadata? page=null,bool allowGlobalTree=false,bool allowGlobalDictionary=false)
    {
        if(GlobalCrossTableTarget.Declared(table)&&!allowGlobalDictionary)return null;
        var parents=condition.Terms.Where(ParentTerm).ToArray();
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        if(parents.Length==0||parents.Any(term=>!columns.Any(column=>column.ColumnName==term.Field&&
            IsStoredSelfTreeSelection(storage,column)&&CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail)?.Table!=table.TableName)))
            return null;
        var parent=allowGlobalDictionary?CompileStoredGlobalPage(catalog,table,condition,checkbox:true):
            CompileCheckboxPage(catalog,table,condition,allowGlobalParent:allowGlobalTree,allowStoredPhysicalParents:true);
        if(parent is not {Logical:false}||parent.Global&&!allowGlobalTree||
            PhysicalSelfTreeKey(catalog,table,parent.Target,parent.Parent,page) is not {} key||
            parent.AdditionalTargets.Any(scope=>scope.Logical||PhysicalSelfTreeKey(catalog,table,scope.Target,parent.Parent,page)?.Id!=key.Id))
            return null;
        return parent with{SelfTreeBusinessParent=true,
            AdditionalTargets=parent.AdditionalTargets.Select(scope=>scope with{SelfTreeBusinessParent=true}).ToArray()};
    }

    /// <summary>固定字典页证明物理范围。仅明确支持账号条件的控件可启用已发布的账号等值。</summary>
    internal static FixedConditionPlan? ProjectCheckboxPhysicalConditions(MetadataCatalog catalog,TableMetadata table,
        PageMetadata page,bool allowAccount=false,bool allowExactPhysical=false,bool allowJoinedTree=false,
        bool allowGlobalDictionary=false)
    {
        var configuredExact=page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString();
        if (table.IsRongyu is not (0 or 1) || table.IsView!=0 || table.IsFunctionTable!=0 ||
            GlobalCrossTableTarget.Declared(table)&&!allowGlobalDictionary || page.ConfigTableId!=table.Id ||
            table.YzProjectId.Length>0 && table.YzProjectId!=catalog.YzProjectId ||
            page.YzProjectId.Length>0 && page.YzProjectId!=catalog.YzProjectId ||
            configuredExact.Length>0&&!allowExactPhysical)
            return null;

        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var exact=ExactDataManageValues.Field(configuredExact);
        if(exact.Length>0)
        {
            // 这里只证明精确匹配列和页面归属，实际角色允许值仍由候选、写入和导入分别绑定。
            if(table.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||
                !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId)||
                storage.PhysicalColumns.SingleOrDefault(column=>column.ColumnName==exact&&
                    GlobalPhysicalRelationValue.IsScalar(storage,table,column)) is not {} match)
                return null;
            _=ExactDataManageValues.Unrestricted.ReadLogical(match.LogicalType);
        }
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        var fields=RelationStorageColumns.Expand(table,columns);
        var condition=FixedConditionPlan.Compile(page.WhereSql,fields.Select(column=>column.ColumnName));
        var parents=condition.Terms.Where(ParentTerm).Select(term=>term.Field).ToHashSet(StringComparer.Ordinal);
        var physical=storage.PhysicalColumns.Where(column=>GlobalPhysicalRelationValue.IsScalar(storage,table,column)||
                parents.Contains(column.ColumnName)&&IsStoredSelfTreeSelection(storage,column))
            .Select(column=>column.ColumnName).ToHashSet(StringComparer.Ordinal);
        var storedFilters=GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page);
        // 确认可独立使用真实树父键。字典联接随后由发布页的条件计划证明并执行，不能绑定变量。
        var joinedFilters=allowJoinedTree&&table.IsRongyu==0
            ?columns.Where(column=>storage.Kind(column)==MetadataFieldStorage.Join&&column.IsVirtualColumn==0&&
                !ExactDataManageValues.IsSensitiveField(column.ColumnName)&&
                GlobalPhysicalRelationValue.SupportsScalarControl(column.ControlKind)&&
                column.LogicalType is not ("json" or "binary")&&
                !CascadeTreeStorageColumns.IsLogicalNameField(table,columns,column.ColumnName))
                .Select(column=>column.ColumnName).ToHashSet(StringComparer.Ordinal)
            :null;
        // 已发布的名称副本只能参加固定筛选，不能作为表单变量、项目或父记录的权威字段。
        if (condition.Terms.Any(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
                !IsParameter(value.Text)&&!value.Text.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase))&&
                !IsPhysicalAccountCondition(term)) ||
            condition.Terms.Any(term=>CrossTableStorageColumns.IsLogicalPathField(table,columns,term.Field) ||
                !physical.Contains(term.Field) &&
                    ((!storedFilters.Contains(term.Field)&&joinedFilters?.Contains(term.Field)!=true) ||
                        term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable))))
            return null;

        return condition;

        bool IsPhysicalAccountCondition(FixedConditionTerm term)=>
            allowAccount&&term.Comparison==FixedConditionComparison.Equal&&
            term.Values is [{Kind:FixedConditionValueKind.Variable,Text:var variable}]&&
            term.Field!="yz_project_id"&&AccountConditionVariables.IsPageField(variable,term.Field)&&
            storage.PhysicalColumns.Any(column=>column.ColumnName==term.Field&&column.LogicalType is "int32" or "int64" or "string"&&
                GlobalPhysicalRelationValue.IsScalar(storage,table,column));
    }

    private static MultiTargetParentScope? Compile(MetadataCatalog catalog,TableMetadata table,FixedConditionPlan condition,bool checkbox)
    {
        var terms=condition.Terms.Where(ParentTerm).ToArray();
        if(terms.Length==0)return null;
        if(terms.Length!=1||terms[0].Comparison!=FixedConditionComparison.Equal||terms[0].Values.Count!=1)
            throw Invalid();
        var columns=catalog.ConfigColumns.Where(item=>item.ConfigTableId==table.Id).ToArray();
        var column=RelationStorageColumns.Expand(table,columns).SingleOrDefault(item=>item.ColumnName==terms[0].Field);
        if(column is null||column.IsVirtualColumn!=0)throw Invalid();
        var originalKey=!IsCheckboxOnlyParentField(column);
        var checkboxKey=checkbox&&CheckboxKey(catalog,table,column,target:true);
        var logical=CrossTableStorageColumns.IsLogicalPathField(table,columns,column.ColumnName);
        var logicalInt32=logical&&column.LogicalType=="int32";
        if(!originalKey&&!checkboxKey&&!logicalInt32)throw Invalid();
        var declared=logical?null:DeclaredPhysicalParent(catalog,column);
        if(checkboxKey&&declared is null&&column.ControlKind=="CascadeTree"&&
            CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail) is {} tree)
            declared=catalog.ConfigTables.SingleOrDefault(candidate=>candidate.TableName==tree.Table&&
                PhysicalSelfTreeKey(catalog,table,column,candidate) is not null);
        var parent=logical?CrossParent(catalog,columns,column):(PhysicalKey(catalog,table,column)||checkboxKey)
            ?declared??catalog.ConfigTables.SingleOrDefault(item=>References(column,item)):null;
        if(parent is null||parent.IsView!=0||parent.IsFunctionTable!=0||
            parent.YzProjectId.Length>0&&parent.YzProjectId!=catalog.YzProjectId)throw Invalid();
        var storage=MetadataStoragePolicy.ForTable(catalog,parent);
        var id=storage.PhysicalColumns.SingleOrDefault(item=>item.ColumnName=="id");
        var project=storage.PhysicalColumns.SingleOrDefault(item=>item.ColumnName=="yz_project_id");
        if(id is not {LogicalType:"int64",IsDbNotNull:1}||!GlobalPhysicalRelationValue.IsScalar(storage,parent,id))throw Invalid();
        // 全局父必须由实际级联层位或显式物理表关系证明，缺项目列不能推定全局。
        if(GlobalCrossTableTarget.Declared(parent))
        {
            if(!logical&&declared?.Id!=parent.Id||parent.YzProjectId!=catalog.YzProjectId||parent.IsRongyu is not(0 or 1))throw Invalid();
        }
        else if(project is not {LogicalType:"int64" or "string"}||!GlobalPhysicalRelationValue.IsScalar(storage,parent,project))
            throw Invalid();
        var scope=new MultiTargetParentScope(parent,column,logical);
        // 只有实际发布的同位宽节点键可作为逻辑 INT 父，普通物理父身份沿用原规则。
        if(logicalInt32&&scope.LogicalAlternateKey(catalog,table)?.LogicalType!="int32")throw Invalid();
        return scope;
    }

    /// <summary>读回原页面的表格或详情开放设置，显式覆盖优先。</summary>
    private static bool Published(PageColumnMetadata field,string key,int fallback)=>
        field.Extra.TryGetValue(key,out var value)
            ?value.ValueKind==System.Text.Json.JsonValueKind.True||value.ToString()=="1"
            :fallback==1;

    /// <summary>稀疏列前缀可以与真实表不同；共享分支必须一致指向同一个层位目标。</summary>
    private static TableMetadata? CrossParent(MetadataCatalog catalog,IReadOnlyList<ColumnMetadata> columns,ColumnMetadata column)
    {
        var targets=new HashSet<string>(StringComparer.Ordinal);
        foreach(var control in columns.Where(item=>item.ControlKind=="CascadeTree"&&item.IsVirtualColumn==0))
        {
            var prefixes=CrossTableStorageColumns.LevelPrefixes(control);
            var index=Array.FindIndex(prefixes.ToArray(),prefix=>prefix+"_id"==column.ColumnName);
            if(index<0)continue;
            using var detail=System.Text.Json.JsonDocument.Parse(control.ControlDetail);
            targets.Add(detail.RootElement.GetProperty("levels")[index].GetProperty("table").GetString()!);
        }
        if(targets.Count!=1)throw Invalid();
        var target=catalog.ConfigTables.SingleOrDefault(item=>item.TableName==targets.Single());
        if(column.LinkConfigTableId.Length>0&&column.LinkConfigTableId!=target?.Id)throw Invalid();
        return target;
    }

    /// <summary>独立回读与回填从真实来源行取父键，不能从请求、当前账号或名称缓存猜测。</summary>
    public MultiSourceParent Source(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation)=>
        Source(catalog,source,relation,physicalSingle:false);

    /// <summary>按实际业务页证明多值读取的来源父键。</summary>
    public MultiSourceParent Source(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,PageMetadata sourcePage)=>
        ResolveSource(catalog,source,relation,single:false,allowLogical:true,sourcePageId:sourcePage.Id);

    /// <summary>共享的复选名称使用各来源页一致的父键。非冗余页可由已发布级联还原，独立表单仍要求实际开放的物理外键。</summary>
    public MultiSourceParent CheckboxSource(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,
        bool allowProjectPhysicalColumns=false)=>
        ResolveSource(catalog,source,relation,single:false,allowLogical:source.IsRongyu==0,checkbox:true,allowFormParent:true,
            allowProjectPhysicalCheckbox:allowProjectPhysicalColumns);

    /// <summary>复选仍从当前页已声明的父范围取值，支持通过关联表已明确的自定义字段名。</summary>
    public MultiSourceParent CheckboxSource(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,PageMetadata sourcePage,
        bool allowFormParent=false,bool allowProjectPhysicalColumns=false)=>
        ResolveSource(catalog,source,relation,single:false,allowLogical:true,sourcePageId:sourcePage.Id,checkbox:true,allowFormParent:allowFormParent,
            allowProjectPhysicalCheckbox:allowProjectPhysicalColumns);


    /// <summary>单值固定页和多值页共用持久父键证明；单值只允许实际物理父字段。</summary>
    public MultiSourceParent Source(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,bool physicalSingle)=>
        ResolveSource(catalog,source,relation,single:physicalSingle,allowLogical:!physicalSingle);

    /// <summary>非冗余来源使用所有发布页一致的级联父位；冗余来源保留物理外键。</summary>
    public MultiSourceParent SingleSource(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation)=>
        ResolveSource(catalog,source,relation,single:true,allowLogical:source.IsRongyu==0);

    /// <summary>嵌套名称已经固定实际中间页，父键只由该页证明。</summary>
    public MultiSourceParent SingleSource(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,PageMetadata sourcePage,
        bool allowLogicalListForm=false)=>
        ResolveSource(catalog,source,relation,single:true,allowLogical:source.IsRongyu==0,sourcePageId:sourcePage.Id,
            allowLogicalListForm:allowLogicalListForm);

    /// <summary>已证明同父的冗余下拉，独立上级只取本页开放且不使用页面父参数的实际物理外键。</summary>
    public MultiSourceParent IndependentStoredListUpper(MetadataCatalog catalog,TableMetadata source,
        ColumnMetadata relation,PageMetadata sourcePage)
    {
        if(!Global||Logical||source.IsRongyu!=1||relation.ControlKind!="List"||
            relation.ConfigTableId!=source.Id||sourcePage.ConfigTableId!=source.Id)throw Invalid();
        var columns=RelationStorageColumns.Expand(source,catalog.ConfigColumns.Where(column=>column.ConfigTableId==source.Id));
        var pageKeys=FixedConditionPlan.Compile(sourcePage.WhereSql,columns.Select(column=>column.ColumnName))
            .Terms.Where(ParentTerm).Select(term=>term.Field).ToHashSet(StringComparer.Ordinal);
        var displayed=catalog.ConfigPageColumns.Where(field=>field.ConfigPageId==sourcePage.Id&&
            (Published(field,"isInGrid",field.IsShow)||Published(field,"isInEdit",field.IsEdit)))
            .Select(field=>field.ConfigColumnId).ToHashSet(StringComparer.Ordinal);
        var candidates=columns.Where(column=>column.Id!=relation.Id&&column.LinkConfigTableId==Parent.Id&&
            !pageKeys.Contains(column.ColumnName)&&displayed.Contains(column.Id)&&PhysicalKey(catalog,source,column)).Take(2).ToArray();
        if(candidates is not [var upper])throw Invalid();
        return new(upper,[]){SourcePages=[sourcePage]};
    }

    private MultiSourceParent ResolveSource(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,
        bool single,bool allowLogical,string? sourcePageId=null,bool checkbox=false,bool allowFormParent=false,
        bool allowProjectPhysicalCheckbox=false,bool allowLogicalListForm=false)
    {
        var columns=catalog.ConfigColumns.Where(item=>item.ConfigTableId==source.Id).ToArray();
        var targetTable=catalog.ConfigTables.SingleOrDefault(table=>table.Id==Target.ConfigTableId);
        var treeKey=targetTable is null||Logical||relation.ControlKind is not("MultiSelectPage" or "MultiCheckBoxDatabase" or "List" or "SelectPage")
            ?null:PhysicalSelfTreeKey(catalog,targetTable,Target,Parent);
        var keys=columns.Where(column=>((PhysicalKey(catalog,source,column)||checkbox&&CheckboxKey(catalog,source,column,target:false))&&
            References(column,Parent))||(checkbox||treeKey is not null)&&PhysicalSelfTreeKey(catalog,source,column,Parent) is not null).ToArray();
        var explicitKeys=keys.Where(column=>column.LinkConfigTableId==Parent.Id).ToArray();
        var allFields=RelationStorageColumns.Expand(source,columns);
        // 项目内物理组合只扩展普通字典，显式全局字典继续要求原发布证明。
        var globalDictionary=targetTable is not null&&GlobalCrossTableTarget.Declared(targetTable);
        var projectSource=!Global&&source.IsRongyu is (0 or 1)&&!GlobalCrossTableTarget.Declared(source)&&targetTable is not null&&!globalDictionary;
        var projectPhysicalSource=projectSource&&(relation.ControlKind=="MultiSelectPage"||checkbox&&allowProjectPhysicalCheckbox);
        var projectSingleSource=projectSource&&single&&relation.ControlKind is ("List" or "SelectPage");
        var projectMultiSource=projectSource&&relation.ControlKind is "MultiSelectPage" or "MultiCheckBoxDatabase";
        // 全局冗余单值来源只有逐页限定实际项目，才能与精确字典共享已存的 INT 祖先。
        var projectBoundGlobalSingle=single&&relation.ControlKind is ("List" or "SelectPage")&&
            targetTable is {IsRongyu:0}&&GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog,source);
        var globalProjectChoiceSource=!Global&&globalDictionary&&source.YzProjectId==catalog.YzProjectId&&
            (projectBoundGlobalSingle||!GlobalCrossTableTarget.Declared(source)&&
                (single&&relation.ControlKind is ("List" or "SelectPage")||
                    relation.ControlKind is ("MultiSelectPage" or "MultiCheckBoxDatabase")));
        var sparseCrossKey=source.IsRongyu==1&&(projectSingleSource||projectMultiSource||globalProjectChoiceSource)&&
            Logical&&targetTable is {IsRongyu:0}&&LogicalAlternateKey(catalog,targetTable) is {LogicalType:"int32"} alternate
            ?alternate:null;
        // 全局字典的 INT 祖先已从发布页取得；普通冗余来源还须逐页核对存储槽。
        var globalStoredChoiceSource=globalProjectChoiceSource&&!Logical&&targetTable is {IsRongyu:1}&&StoredCrossInt32Key is not null;
        var storedCrossParent=sparseCrossKey??(source.IsRongyu==1&&(projectSingleSource||projectMultiSource||globalStoredChoiceSource)
            ?StoredCrossInt32Key:null);
        var sourcePages=catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id&&
            (sourcePageId is null||page.Id==sourcePageId)).ToArray();
        var selected=sourcePages.Select(page=>
        {
            var fields=allFields.Select(column=>column.ColumnName);
            var condition=FixedConditionPlan.Compile(page.WhereSql,fields);
            var scoped=condition.Terms.Where(term=>term.Comparison==FixedConditionComparison.Equal&&term.Values.Count==1&&
                term.Values[0].Kind==FixedConditionValueKind.Variable&&IsParameter(term.Values[0].Text)).ToArray();
            if(storedCrossParent is not null)
            {
                // INT 字典按实际持久的级联上级取值。完整候选和名称计划继续复核发布路径。
                var stored=allFields.Where(column=>scoped.Any(term=>term.Field==column.ColumnName))
                    .OrderBy(column=>column.Id,StringComparer.Ordinal).ToArray();
                if(stored.Length==0||stored.Length!=condition.Terms.Count(ParentTerm)||stored.Any(column=>column.Id==relation.Id||
                    !UsesStoredCrossInt32Key(catalog,source,page,columns,column,storedCrossParent)))
                    throw Invalid();
                return (Column:(ColumnMetadata?)stored[0],Page:(PageMetadata?)null,AdditionalColumns:stored[1..]);
            }
            // 独立表单父级只能从实际详情开放的唯一物理字段取得。
            if(allowFormParent&&scoped.Length==0)
            {
                var displayed=catalog.ConfigPageColumns.Where(setting=>setting.ConfigPageId==page.Id&&
                    (setting.Extra.TryGetValue("isInEdit",out var flag)?flag.ValueKind==System.Text.Json.JsonValueKind.True||flag.ToString()=="1":setting.IsEdit==1))
                    .Select(setting=>setting.ConfigColumnId).ToHashSet(StringComparer.Ordinal);
                var formKeys=keys.Where(key=>key.Id!=relation.Id&&displayed.Contains(key.Id)).Take(2).ToArray();
                if(formKeys.Length!=1)throw Invalid();
                return (Column:(ColumnMetadata?)formKeys[0],Page:(PageMetadata?)null,AdditionalColumns:Array.Empty<ColumnMetadata>());
            }
            // 普通冗余字典可以使用本页实际开放的逻辑祖先作为独立表单父，公开名称和导入读取同一个键。
            if(allowLogicalListForm&&allowLogical&&scoped.Length==0&&relation.ControlKind=="List"&&!Global)
            {
                var displayed=catalog.ConfigPageColumns.Where(setting=>setting.ConfigPageId==page.Id&&
                    (Published(setting,"isInGrid",setting.IsShow)||Published(setting,"isInEdit",setting.IsEdit)))
                    .Select(setting=>setting.ConfigColumnId).ToHashSet(StringComparer.Ordinal);
                var formFields=columns.Where(column=>column.Id!=relation.Id&&column.LinkConfigTableId==Parent.Id&&
                    displayed.Contains(column.Id)).Take(2).ToArray();
                if(formFields is [var form]&&form.IsVirtualColumn==0&&form.LogicalType is ("int64" or "string")&&
                    CrossTableStorageColumns.IsLogicalPathField(source,columns,form.ColumnName)&&CrossParent(catalog,columns,form)?.Id==Parent.Id)
                    return (Column:(ColumnMetadata?)form,Page:(PageMetadata?)page,AdditionalColumns:Array.Empty<ColumnMetadata>());
            }
            if(scoped.Length==1)
            {
                var field=scoped[0].Field;
                if(keys.SingleOrDefault(key=>key.ColumnName==field) is {} inherited)
                    return (Column:(ColumnMetadata?)inherited,Page:(PageMetadata?)null,AdditionalColumns:Array.Empty<ColumnMetadata>());
                if(allowLogical&&CrossTableStorageColumns.IsLogicalPathField(source,columns,field))
                {
                    var binding=Compile(catalog,source,FixedConditionPlan.Compile(page.WhereSql,fields));
                    if(binding?.Parent.Id==Parent.Id)return (Column:(ColumnMetadata?)binding.Target,Page:(PageMetadata?)page,AdditionalColumns:Array.Empty<ColumnMetadata>());
                }
            }
            var checkboxRelation=relation.ControlKind=="MultiCheckBoxDatabase";
            var multiRelation=relation.ControlKind=="MultiSelectPage";
            var multiSelection=multiRelation&&allowLogical&&source.IsRongyu==0&&
                scoped.Any(term=>CrossTableStorageColumns.IsLogicalPathField(source,columns,term.Field));
            var singleSelection=single&&relation.ControlKind is ("List" or "SelectPage");
            // 全局字典的逻辑父也可属于项目内实体。来源同父条件经真实外键证明后全部保留。
            var compoundGlobal=Global&&(singleSelection||multiRelation||checkboxRelation)||
                globalDictionary&&Logical&&(multiRelation||checkboxRelation);
            // 单值来源页已经约束目标所属父表时，所有物理范围都必须纳入证明，不能遇到不同父表就退回单列。
            bool TargetKey(FixedConditionTerm term)=>keys.Any(column=>column.ColumnName==term.Field);
            var compoundPhysical=projectPhysicalSource&&scoped.All(TargetKey)||
                projectSingleSource&&scoped.Any(TargetKey)&&scoped.All(term=>
                    columns.Any(column=>column.ColumnName==term.Field&&PhysicalKey(catalog,source,column)));
            if(treeKey is not null&&scoped.Length>1&&scoped.All(TargetKey))
            {
                var ordered=keys.Where(key=>scoped.Any(term=>term.Field==key.ColumnName))
                    .OrderBy(key=>key.Id,StringComparer.Ordinal).ToArray();
                return (Column:(ColumnMetadata?)ordered[0],Page:(PageMetadata?)null,AdditionalColumns:ordered[1..]);
            }
            if(scoped.Length>1&&(checkboxRelation||multiSelection||compoundGlobal||compoundPhysical||singleSelection&&allowLogical))
            {
                // 只有所有范围指向同一父表时才能绑定原 parentId，独立表单父字段仍按原定义解析。
                var parents=scoped.Select(term=>Compile(catalog,source,
                    FixedConditionPlan.Compile(term.ToDefinition(),fields),checkbox:checkboxRelation))
                    .OfType<MultiTargetParentScope>().ToArray();
                if(parents.Length==scoped.Length&&parents.All(parent=>parent.Parent.Id==Parent.Id&&(!parent.Logical||allowLogical)))
                {
                    var logicalParents=parents.Where(parent=>parent.Logical);
                    // 跨页读取固定代表列，已证明的同父关系保留来源的全部实际字段。
                    var keepAll=multiSelection||compoundGlobal||compoundPhysical;
                    var representative=keepAll
                        ?logicalParents.MinBy(parent=>parent.Target.Id,StringComparer.Ordinal)??parents.MinBy(parent=>parent.Target.Id,StringComparer.Ordinal)!
                        :logicalParents.FirstOrDefault()??parents[0];
                    var additional=keepAll?parents.Select(parent=>parent.Target)
                        .Where(column=>column.Id!=representative.Target.Id).DistinctBy(column=>column.Id)
                        .OrderBy(column=>column.Id,StringComparer.Ordinal).ToArray():[];
                    return (Column:(ColumnMetadata?)representative.Target,Page:representative.Logical?page:null,AdditionalColumns:additional);
                }
                if(checkboxRelation||parents.Any(parent=>parent.Parent.Id==Parent.Id)&&
                    (explicitKeys.Length!=1||scoped.Any(term=>term.Field==explicitKeys[0].ColumnName)))
                    throw Invalid();
            }
            return (Column:(relation.ControlKind=="MultiSelectPage"||single&&relation.ControlKind is ("List" or "SelectPage"))&&
                explicitKeys.Length==1?explicitKeys[0]:null,Page:(PageMetadata?)null,AdditionalColumns:Array.Empty<ColumnMetadata>());
        }).ToArray();
        if(selected.Length==0||selected.Any(item=>item.Column is null)||
            selected.Select(item=>item.Column!.Id).Distinct(StringComparer.Ordinal).Count()!=1||
            selected.Any(item=>item.Page is not null)&&selected.Any(item=>item.Page is null)||
            selected.Any(item=>!item.AdditionalColumns.Select(column=>column.Id)
                .SequenceEqual(selected[0].AdditionalColumns.Select(column=>column.Id),StringComparer.Ordinal)))throw Invalid();
        if((checkbox||treeKey is not null)&&!Logical&&selected.All(item=>item.Page is null))
        {
            var target=targetTable??throw Invalid();
            var key=PhysicalSelfTreeKey(catalog,target,Target,Parent)?.Id;
            if(AdditionalTargets.Any(scope=>scope.Logical||PhysicalSelfTreeKey(catalog,target,scope.Target,Parent)?.Id!=key)||
                selected.Select((item,index)=>(item,Page:sourcePages[index])).Any(entry=>
                    entry.item.AdditionalColumns.Prepend(entry.item.Column!).Any(column=>
                        PhysicalSelfTreeKey(catalog,source,column,Parent,entry.Page)?.Id!=key)))
                throw Invalid();
        }
        return new(selected[0].Column!,selected.Select(item=>item.Page).OfType<PageMetadata>().ToArray())
            {AdditionalColumns=selected[0].AdditionalColumns,SourcePages=sourcePages};
    }

    /// <summary>R1 来源的当前页父参数须绑定同一实体、同一唯一 INT 业务键和实际物理槽。</summary>
    private bool UsesStoredCrossInt32Key(MetadataCatalog catalog,TableMetadata source,PageMetadata page,
        IReadOnlyList<ColumnMetadata> columns,ColumnMetadata slot,ColumnMetadata key)
    {
        if(slot.LogicalType is not ("int32" or "int64" or "string")||
            !GlobalPhysicalRelationValue.IsScalar(MetadataStoragePolicy.ForTable(catalog,source),source,slot)||
            slot.LinkConfigTableId.Length>0&&slot.LinkConfigTableId!=Parent.Id)return false;
        var found=false;
        foreach(var control in columns.Where(column=>column.ControlKind=="CascadeTree"&&
            CrossTableStorageColumns.ContainsPathField(column,slot.ColumnName)))
        {
            var prefixes=CrossTableStorageColumns.LevelPrefixes(control);
            var index=Array.FindIndex(prefixes.ToArray(),prefix=>prefix+"_id"==slot.ColumnName);
            if(index<0)continue;
            var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==control.Id)
                ?.Extra.GetValueOrDefault("controlDetail").ToString();
            if(!CrossTableStorageColumns.KeepsDefinition(control.ControlDetail,overlay,allowPageRoleAliases:true,
                allowPageNames:source.IsRongyu==0))
                return false;
            using var definition=JsonDocument.Parse(control.ControlDetail);
            var level=definition.RootElement.GetProperty("levels")[index];
            if(level.GetProperty("table").GetString()!=Parent.TableName||
                CrossTableStorageColumns.AlternateLevelKey(catalog,Parent,level)?.Id!=key.Id)
                return false;
            found=true;
        }
        return found;
    }

    /// <summary>区分实际物理自树节点业务键与普通实体主键，页覆盖不能重定向拓扑。</summary>
    public static ColumnMetadata? PhysicalSelfTreeKey(MetadataCatalog catalog,TableMetadata table,ColumnMetadata column,
        TableMetadata parent,PageMetadata? page=null)
    {
        if(table.IsView!=0||table.IsFunctionTable!=0||table.Id==parent.Id||
            !IsStoredSelfTreeSelection(MetadataStoragePolicy.ForTable(catalog,table),column)||
            CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail) is not {} binding||
            binding.Table!=parent.TableName||column.LinkConfigTableId.Length>0&&column.LinkConfigTableId!=parent.Id)
            return null;
        if(page is not null)
        {
            var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==column.Id)
                ?.Extra.GetValueOrDefault("controlDetail").ToString();
            if(page.ConfigTableId!=table.Id||!CascadeTreeStorageColumns.KeepsDefinition(column.ControlDetail,overlay))
                throw Invalid();
        }
        var key=CascadeTreeStorageColumns.ResolveNodeKey(catalog,parent,binding.Key).Key;
        if(key.LogicalType=="string"?column.LogicalType!="string":column.LogicalType=="int32"&&key.LogicalType!="int32")
            throw Invalid();
        return key;
    }

    private static bool References(ColumnMetadata column,TableMetadata table)=>column.LinkConfigTableId.Length>0
        ?column.LinkConfigTableId==table.Id
        :column.ColumnName==table.TableName+"_id";

    private static bool PhysicalKey(MetadataCatalog catalog,TableMetadata table,ColumnMetadata column)=>
        column.LogicalType is "int64" or "string"&&column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
        column.ColumnName!="yz_project_id"&&GlobalPhysicalRelationValue.IsScalar(MetadataStoragePolicy.ForTable(catalog,table),table,column)&&
        !CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,column.ColumnName);

    /// <summary>非常规父字段的资格只由实际发布的复选入口进一步证明。</summary>
    public static bool IsCheckboxOnlyParentField(ColumnMetadata column)=>
        column.LogicalType is not ("int64" or "string")||!column.ColumnName.EndsWith("_id",StringComparison.Ordinal);

    /// <summary>约定名仍可推导父表，自定义字段必须显式引用同一实体。</summary>
    private static bool CheckboxKey(MetadataCatalog catalog,TableMetadata table,ColumnMetadata column,bool target)
    {
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        return (column.LogicalType is "int64" or "string"||target&&column.LogicalType=="int32")&&
            (column.ColumnName.EndsWith("_id",StringComparison.Ordinal)||column.LinkConfigTableId.Length>0)&&
            column.ColumnName!="yz_project_id"&&(GlobalPhysicalRelationValue.IsScalar(storage,table,column)||
                target&&IsStoredSelfTreeSelection(storage,column))&&
            !CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,column.ColumnName);
    }

    /// <summary>自树选值只在发布父参数中作为物理标量，其他通用关系仍采用原标量规则。</summary>
    private static bool IsStoredSelfTreeSelection(MetadataStoragePlan storage,ColumnMetadata column)=>
        column.ControlKind=="CascadeTree"&&column.LogicalType is ("int32" or "int64" or "string")&&
        column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&column.ColumnName!="yz_project_id"&&
        column.IsVirtualColumn==0&&storage.IsPhysical(column)&&
        !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(column.ColumnName)&&
        !(column.Extra.TryGetValue("isJoinColumn",out var joined)&&(joined.ValueKind==System.Text.Json.JsonValueKind.True||joined.ToString()=="1"))&&
        CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail) is not null;


    private static InvalidOperationException Invalid()=>new("多值目标页父参数要求同一真实父表，以及所有来源入口一致的父键。");
}
