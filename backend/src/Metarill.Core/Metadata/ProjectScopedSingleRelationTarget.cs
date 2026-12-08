using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;

namespace Metarill.Core.Metadata;

/// <summary>项目内冗余单值关系的固定目标页。所有来源入口必须能共享同一个名称副本。</summary>
public static class ProjectScopedSingleRelationTarget
{
    /// <summary>V8 固定候选用于含非冗余实体的项目，纯冗余项目保留原控件绑定。</summary>
    public static bool UsesFixedListCandidates(MetadataCatalog catalog) =>
        catalog.ConfigTables.Any(table => table is { IsRongyu: 0, IsView: 0, IsFunctionTable: 0 });

    /// <summary>下拉从本页覆盖、字段配置或原关联页取实际目标标识，留空时回到原关联页。</summary>
    public static string ListPageId(MetadataCatalog catalog,PageMetadata sourcePage,ColumnMetadata foreign)
    {
        if (!UsesFixedListCandidates(catalog)) return Text(foreign,"linkConfigPageId");
        using var root = Definition(foreign);
        using var overlay = PageDetail(catalog,sourcePage,foreign);
        return FixedListPageId(foreign,root.RootElement,overlay?.RootElement);
    }

    /// <summary>无实体功能表按实际开放的详情字段识别固定字典页，页级覆盖沿用原表单绑定。</summary>
    internal static bool ReferencesFunctionListPage(MetadataCatalog catalog,PageMetadata sourcePage,ColumnMetadata foreign,
        TableMetadata target,PageMetadata targetPage)
    {
        var field=catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigPageId==sourcePage.Id&&item.ConfigColumnId==foreign.Id);
        if(field is null||foreign.LogicalType is not ("int64" or "string"))return false;
        var visible=field.Extra.TryGetValue("isInEdit",out var enabled)
            ?enabled.ValueKind==JsonValueKind.True||enabled.ToString()=="1":field.IsEdit==1;
        if(!visible)return false;
        using var root=Definition(foreign);
        using var overlay=PageDetail(catalog,sourcePage,foreign);
        string Mapped(string key)
        {
            var value=overlay is null?"":Value(overlay.RootElement,key);
            return value.Length==0?Value(root.RootElement,key):value;
        }
        var linked=Text(foreign,"linkConfigPageId");
        var selected=Mapped("pageId");
        if((selected.Length==0?linked:selected)!=targetPage.Id||linked.Length>0&&linked!=targetPage.Id)return false;
        var tableId=Mapped("tableId");
        var tableName=Mapped("table");
        return (tableId.Length==0||tableId==target.Id)&&(tableName.Length==0||tableName==target.TableName);
    }

    private static string FixedListPageId(ColumnMetadata foreign,JsonElement definition,JsonElement? overlay)
    {
        var settings = overlay is {} detail && detail.TryGetProperty("pageId",out _) ? detail : definition;
        var configured = Value(settings,"pageId");
        return string.IsNullOrWhiteSpace(configured) ? Text(foreign,"linkConfigPageId") : configured;
    }

    /// <summary>固定候选按原 V8 逐键覆盖附加条件，显式留空只清除控件条件。旧实体查询仍以非空值覆盖。</summary>
    public static string ListWhereSql(MetadataCatalog catalog,PageMetadata sourcePage,ColumnMetadata foreign)
    {
        using var definition=Definition(foreign);
        using var overlay=PageDetail(catalog,sourcePage,foreign);
        return EffectiveListWhereSql(definition.RootElement,overlay?.RootElement,UsesFixedListCandidates(catalog));
    }

    /// <summary>配置保存与生成共用原下拉条件的继承和显式清空规则。</summary>
    public static string EffectiveListWhereSql(JsonElement definition,JsonElement? overlay,bool fixedQuery)
    {
        if(overlay is {} detail)
        {
            var current=Value(detail,"whereSql");
            if(fixedQuery?detail.TryGetProperty("whereSql",out _):current.Length>0)return current;
        }
        return Value(definition,"whereSql");
    }

    /// <summary>项目内单值页可用已声明的跨表层位限定父级。</summary>
    public static MultiTargetParentScope? LogicalParent(MetadataCatalog catalog,TableMetadata target,PageMetadata page)=>
        PageParent(catalog,target,page) is {Logical:true} parent?parent:null;

    /// <summary>原文本逻辑父级字典的联接条件，保持选择与缓存用途的既有发布范围。</summary>
    public static IReadOnlySet<string> JoinedTextPageFields(MetadataCatalog catalog,TableMetadata target,PageMetadata page)=>
        PublishedJoinedFields(catalog,target,page,allowProjectPage:false);

    /// <summary>普通业务和原单值／多值选择页可设置固定单值联接条件，声明父范围时复核真实父键。</summary>
    public static IReadOnlySet<string> JoinedPageFields(MetadataCatalog catalog,TableMetadata target,PageMetadata page)=>
        PublishedJoinedFields(catalog,target,page,allowProjectPage:true);

    /// <summary>控件条件的联接使用同一实际发布页。字段值的绑定由控件条件编译器负责。</summary>
    public static IReadOnlySet<string> JoinedConditionFields(MetadataCatalog catalog,TableMetadata target,PageMetadata page,
        IReadOnlyCollection<string> conditionFields)=>
        PublishedJoinedFields(catalog,target,page,allowProjectPage:true,conditionFields)
            .Where(conditionFields.Contains).ToHashSet(StringComparer.Ordinal);

    /// <summary>仅接受发布身份、实际项目列和固定条件，页面变量沿真实账号或父键验证。</summary>
    private static IReadOnlySet<string> PublishedJoinedFields(MetadataCatalog catalog,TableMetadata target,PageMetadata page,
        bool allowProjectPage,IReadOnlyCollection<string>? conditionFields=null)
    {
        var fields=new HashSet<string>(StringComparer.Ordinal);
        var pageType=page.Extra.GetValueOrDefault("type").ToString();
        if(target is not {IsRongyu:0,IsView:0,IsFunctionTable:0}||
            target.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||
            page.ConfigTableId!=target.Id||GlobalCrossTableTarget.Declared(target)||
            pageType is not ("" or "0" or "1" or "2")||pageType=="2"&&!allowProjectPage||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            return fields;
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var columns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        var syntax=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        // 旧模板的级联辅助字段可能带联接标记。仍沿实际级联路径验证，普通联接单独证明终点。
        foreach(var column in columns.Where(column=>storage.Kind(column)==MetadataFieldStorage.Join&&
            !CrossTableStorageColumns.IsLogicalPathField(target,columns,column.ColumnName)&&
            !CascadeTreeStorageColumns.IsLogicalNameField(target,columns,column.ColumnName)))
            if((syntax.Fields.Contains(column.ColumnName)||conditionFields?.Contains(column.ColumnName)==true)&&
                syntax.Terms.Where(term=>term.Field==column.ColumnName)
                    .All(term=>term.Values.All(value=>value.Kind!=FixedConditionValueKind.Variable)))
                fields.Add(column.ColumnName);
        if(fields.Count==0)return fields;
        var localPage=allowProjectPage&&columns.Any(column=>column.ColumnName=="yz_project_id"&&
            column.LogicalType is ("int64" or "string")&&GlobalPhysicalRelationValue.IsScalar(storage,target,column));
        // 树业务键由实际发布的祖先范围证明，不能回退到普通外键主键的父范围。
        if(localPage&&(!syntax.Variables.Any(MultiTargetParentScope.IsParameter)||
            MultiTargetParentScope.CompileProjectSelfTreeMultiPage(catalog,target,page) is not null||
            MultiTargetParentScope.CompileListPage(catalog,target,syntax.Terms) is
                {Logical:false,Global:false} parent&&parent.Parent.YzProjectId==catalog.YzProjectId))
            return fields;
        // 原 type=2 页沿多选的父范围证明，不走单值页的父路径识别。
        var logicalParent=pageType=="2"?MultiTargetParentScope.CompileSelectionPage(catalog,target,syntax):PageParent(catalog,target,page);
        // 字典的复合文本范围还须证明每个逻辑层位使用相同的唯一业务键。
        if(logicalParent is not {Logical:true,Global:false}||
            !(logicalParent.Target.LogicalType=="string"&&logicalParent.AdditionalTargets.Count==0||
                localPage&&(logicalParent.Target.LogicalType=="int64"&&
                    logicalParent.AdditionalTargets.All(scope=>scope.Target.LogicalType=="int64")&&
                    logicalParent.HasSameLogicalKey(catalog,target)||
                    logicalParent.HasCompoundLogicalTextKey(catalog,target))))
            fields.Clear();
        return fields;
    }

    /// <summary>单值目标读取实际逻辑父或显式全局父，普通项目内单物理父仍走原绑定。</summary>
    public static MultiTargetParentScope? PageParent(MetadataCatalog catalog,TableMetadata target,PageMetadata page)
    {
        if(target.IsRongyu is not (0 or 1)||GlobalCrossTableTarget.Declared(target)||page.ConfigTableId!=target.Id||
            page.Extra.GetValueOrDefault("type").ToString()=="2")return null;
        if(MultiTargetParentScope.CompileProjectSelfTreeSinglePage(catalog,target,page) is {} treeParent)return treeParent;
        if(target.IsRongyu==1&&!HasPhysicalSingleExact(catalog,target,page,"List"))return null;
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id).ToArray();
        var expanded=RelationStorageColumns.Expand(target,columns);
        var condition=FixedConditionPlan.Compile(page.WhereSql,expanded.Select(column=>column.ColumnName));
        var terms=condition.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
            MultiTargetParentScope.IsParameter(value.Text))).ToArray();
        if(terms.Length==0)return null;
        if(target.IsRongyu==1)
        {
            // 冗余精确字典仅用已声明的物理字段匹配同一全局父记录，实际父页另行逐列验证。
            if(terms.Any(term=>!columns.Any(column=>column.ColumnName==term.Field&&
                MultiTargetParentScope.DeclaredPhysicalParent(catalog,column) is {} parent&&GlobalCrossTableTarget.Declared(parent))))
                return null;
            var storage=MetadataStoragePolicy.ForTable(catalog,target);
            if(condition.Fields.Any(field=>!storage.PhysicalColumns.Any(column=>column.ColumnName==field&&
                GlobalPhysicalRelationValue.IsScalar(storage,target,column))))return null;
            return MultiTargetParentScope.CompileSelectionPage(catalog,target,condition,allowGlobalParent:true,
                allowStoredPhysicalParents:true);
        }
        if(terms.Length==1&&!CrossTableStorageColumns.IsLogicalPathField(target,columns,terms[0].Field)&&
            !columns.Any(column=>column.ColumnName==terms[0].Field&&
                MultiTargetParentScope.DeclaredPhysicalParent(catalog,column) is {} parent&&GlobalCrossTableTarget.Declared(parent)))return null;
        return MultiTargetParentScope.CompileSelectionPage(catalog,target,condition,allowGlobalParent:true);
    }

    /// <summary>原弹窗直达已发布的 type=1 页面，父范围只取该页实际物理外键。</summary>
    public static MultiTargetParentScope? PhysicalSelectionParent(MetadataCatalog catalog,TableMetadata target,PageMetadata page)
    {
        if(target.IsRongyu is not (0 or 1)||GlobalCrossTableTarget.Declared(target)||page.ConfigTableId!=target.Id||
            page.Extra.GetValueOrDefault("type").ToString()!="1")return null;
        var columns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        var condition=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        if(MultiTargetParentScope.CompileProjectSelfTreeSinglePage(catalog,target,page) is {} treeParent)return treeParent;
        // 级联控件及其标量层位交给完整路径证明。显式下拉仍使用自己的物理父范围。
        if(target.IsRongyu==1&&condition.Terms.Any(term=>
            term.Field.EndsWith("_id",StringComparison.Ordinal)&&
            term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&MultiTargetParentScope.IsParameter(value.Text))&&
            columns.Any(column=>column.ColumnName==term.Field&&
                (column.ControlKind=="CascadeTree"||CrossTableStorageColumns.IsPlainAuxiliary(column)))&&
            columns.Any(control=>control.ControlKind=="CascadeTree"&&
                CrossTableStorageColumns.ContainsPathField(control,term.Field))))return null;
        if(target.IsRongyu==1&&(PageParent(catalog,target,page) is {Global:true}||
            MultiTargetParentScope.CompileStoredTextGlobalPage(catalog,target,condition) is not null))return null;
        var scope=MultiTargetParentScope.CompileListPage(catalog,target,condition.Terms);
        return scope is {Logical:false,Global:false}?scope:null;
    }

    /// <summary>只有项目内冗余字典的已发布单值目标页可用普通物理列声明精确范围。</summary>
    public static bool HasPhysicalSingleExact(MetadataCatalog catalog,TableMetadata target,PageMetadata page,string controlKind)
    {
        var pageType=page.Extra.GetValueOrDefault("type").ToString();
        var validPage=controlKind switch
        {
            "List"=>pageType is "" or "0" or "1",
            "SelectPage"=>pageType=="1",
            _=>false
        };
        if(!validPage||target.IsRongyu!=1||target.IsView!=0||target.IsFunctionTable!=0||GlobalCrossTableTarget.Declared(target)||
            page.ConfigTableId!=target.Id||
            page.YzProjectId!=catalog.YzProjectId||target.YzProjectId!=catalog.YzProjectId||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            return false;
        var field=ExactDataManageValues.Field(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString());
        if(field.Length==0)return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var match=storage.PhysicalColumns.SingleOrDefault(column=>column.ColumnName==field);
        if(match is null||!GlobalPhysicalRelationValue.IsScalar(storage,target,match))return false;
        _=ExactDataManageValues.Unrestricted.ReadLogical(match.LogicalType);
        return true;
    }


    /// <summary>冗余字典允许显示真实单值副本，联接终点仍须证明属于同一项目且不是凭据。</summary>
    public static bool IsStoredProjectLabel(MetadataCatalog catalog,TableMetadata target,ColumnMetadata label)=>
        label.ControlKind is ("" or "Text" or "TextArea")&&
        (label.LogicalType=="string"||MultiValueLabel.IsTyped(label.LogicalType))&&
        IsStoredConditionCache(catalog,target,label)&&MetadataStoragePolicy.ForTable(catalog,target).IsPhysical(label);

    /// <summary>多值关系的物理名称副本须由实际字典页发布，生成、实时读取和回填使用同一证明。</summary>
    public static bool PublishesStoredLabel(MetadataCatalog catalog, TableMetadata target, PageMetadata page, ColumnMetadata label) =>
        page.ConfigTableId == target.Id && (page.YzProjectId.Length == 0 || page.YzProjectId == catalog.YzProjectId) &&
        IsStoredProjectLabel(catalog, target, label) &&
        catalog.ConfigPageColumns.Any(field => field.ConfigPageId == page.Id && field.ConfigColumnId == label.Id &&
            (field.IsVisibleInGrid() || field.IsVisibleInEdit()));

    /// <summary>原冗余字典条件读取持久副本。沿声明的单值路径证明终点，避免凭据被联接别名掩盖。</summary>
    public static bool IsStoredConditionCache(MetadataCatalog catalog,TableMetadata target,ColumnMetadata column)
    {
        if(target.IsRongyu!=1||!ProjectTable(target)||column.ConfigTableId!=target.Id||column.IsVirtualColumn!=0||
            column.LogicalType is "json" or "binary"||
            column.ControlKind is ("Title" or "Tab" or "FileLibrary" or "CascadeTree" or "MultiSelectPage" or
                "MultiCheckBoxDatabase" or "CheckBoxList" or "MultiList" or "MultipleList" or "MultiCheckBoxConst")||
            Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(column.ColumnName)||
            !column.Extra.TryGetValue("isJoinColumn",out var flag)||
            !(flag.ValueKind==JsonValueKind.True||flag.ToString()=="1"))
            return false;
        var path=RelationStorageColumns.ReadJoinPath(column).Split('.');
        if(path.Length is <2 or >17||path.Any(segment=>!MetadataValidation.IsIdentifier(segment)))return false;
        var current=target;
        foreach(var segment in path[..^1])
        {
            var members=catalog.ConfigColumns.Where(field=>field.ConfigTableId==current.Id);
            var foreign=members.SingleOrDefault(field=>field.ColumnName.Equals(segment+"_id",StringComparison.OrdinalIgnoreCase))??
                members.SingleOrDefault(field=>field.ColumnName.Equals(segment,StringComparison.OrdinalIgnoreCase));
            if(foreign is null||foreign.ControlKind is not ("List" or "SelectPage")||
                !foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal)||foreign.LogicalType is not ("int64" or "string")||
                !GlobalPhysicalRelationValue.IsScalar(MetadataStoragePolicy.ForTable(catalog,current),current,foreign))
                return false;
            current=GlobalSingleRelationTarget.ResolveTarget(catalog,foreign);
            if(!ProjectTable(current))return false;
        }
        var storage=MetadataStoragePolicy.ForTable(catalog,current);
        var terminal=storage.PhysicalColumns.SingleOrDefault(field=>field.ColumnName.Equals(path[^1],StringComparison.OrdinalIgnoreCase));
        return terminal is not null&&terminal.LogicalType==column.LogicalType&&
            terminal is not {ColumnName:"salt"}&&GlobalPhysicalRelationValue.IsScalar(storage,current,terminal);

        bool ProjectTable(TableMetadata table)=>table.YzProjectId==catalog.YzProjectId&&
            table is {IsView:0,IsFunctionTable:0}&&!GlobalCrossTableTarget.Declared(table);
    }

    /// <summary>路径任一实际目标页有额外范围时，所有写入入口必须共享同一固定名称来源。</summary>
    public static (PageMetadata Page, ColumnMetadata Name)? Resolve(
        MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,TableMetadata target)
    {
        // 旧下拉仍按原关联页选取字典。文本级联父也需要带此真实页面登记名称缓存。
        var linkedPage=Text(foreign,"linkConfigPageId");
        var fixedList=foreign.ControlKind=="List"&&UsesFixedListCandidates(catalog);
        var storedList=target.IsRongyu==1&&foreign.ControlKind=="List"&&(fixedList||
            catalog.ConfigPages.Any(page=>page.Id==linkedPage&&
                (CrossTableStorageColumns.DeclaresStoredTextParent(catalog,target,page)||
                    CrossTableStorageColumns.DeclaresStoredInt32Parent(catalog,target,page)||
                    MultiTargetParentScope.CompileProjectSelfTreeSinglePage(catalog,target,page) is not null)));
        var storedSelection=target.IsRongyu==1&&foreign.ControlKind=="SelectPage";
        if(owner.IsRongyu!=1||!IsProjectRole(owner,foreign,target,allowStoredTarget:storedList||storedSelection))return null;
        var sourcePages=catalog.ConfigPages.Where(page=>page.ConfigTableId==owner.Id).ToArray();
        if(storedList && !sourcePages.Any(page=>ListPageId(catalog,page,foreign).Length>0))return null;
        var pages=TargetPages(catalog,target);
        if(pages.Length==0)return null;
        using var document=Definition(foreign);
        var definition=document.RootElement;
        var selected=SelectedPage(foreign,definition,fixedList);
        var linked=Text(foreign,"linkConfigPageId");
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id).ToArray();
        var expanded=RelationStorageColumns.Expand(target,columns);
        var names=expanded.Select(column=>column.ColumnName).ToArray();
        var nameField=SelectionControlDetail.BindDisplayField(foreign.ControlKind,NameField(definition),names);
        var originalName=columns.SingleOrDefault(column=>column.ColumnName==nameField);
        // 通过实际单值字典页开放的自动级联名称可以作为固定来源，无需额外的字段映射。
        var publishedCrossName=(foreign.ControlKind=="SelectPage"||fixedList&&nameField.EndsWith("_name",StringComparison.Ordinal))&&
            pages.SingleOrDefault(page=>page.Id==selected) is {} selectedPage&&
            CrossTableStorageColumns.PublishesPageField(catalog,target,selectedPage,nameField);
        if(publishedCrossName)originalName??=expanded.Single(column=>column.ColumnName==nameField);
        // 主键显示使用整数外键，名称副本继续按表级定义和同一目标范围维护。
        var integerId=foreign.LogicalType=="int64"&&
            columns.Any(column=>column.ColumnName=="id"&&column.LogicalType=="int64");
        var nameCache=foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal)
            ? catalog.ConfigColumns.FirstOrDefault(column=>column.ConfigTableId==owner.Id&&column.ColumnName==foreign.ColumnName[..^3]+"_"+nameField)
            : null;
        // 无父字典的固定条件只约束生成器管理的物理副本，普通同名字段仍由业务维护。
        var managedCache=nameCache is {IsVirtualColumn:0}&&nameCache.Extra.TryGetValue("isJoinColumn",out var joined)&&
            (joined.ValueKind==JsonValueKind.True||joined.ToString()=="1");
        var managedNamePath=managedCache&&nameCache is not null&&
            MetadataStoragePolicy.ForTable(catalog,owner).IsPhysical(nameCache)&&
            RelationStorageColumns.MatchesSingleJoinPath(nameCache,foreign.ColumnName,nameField)&&
            !ExactDataManageValues.IsSensitiveField(nameCache.ColumnName);
        var typedCache=managedNamePath&&nameCache is not null&&MultiValueLabel.IsTyped(nameCache.LogicalType)&&
            nameCache.LogicalType==originalName?.LogicalType;
        var managedListCache=foreign.ControlKind=="List"&&managedNamePath&&(nameCache?.LogicalType=="string"||typedCache);
        var matches=sourcePages.Select(sourcePage=>
        {
            var match=TargetFor(catalog,sourcePage,foreign,definition,selected,nameField,pages,names,integerId,fixedList);
            if(!managedCache||match.Name==nameField||match.Page is not {} page)
                return (match.Page,match.Name,SelectionOverride:false);
            var selectionOverride=foreign.ControlKind=="SelectPage"&&page.Id==selected&&
                PublishedSelectionOverride(catalog,sourcePage,foreign,target,page,columns,nameField,match.Name,
                    allowScalar:true,allowTypedOriginal:typedCache);
            var listOverride=managedListCache&&expanded.SingleOrDefault(column=>column.ColumnName==match.Name) is {} display&&
                PublishedListOverride(catalog,sourcePage,foreign,target,page,nameField,display,forStoredCache:true);
            return (match.Page,Name:selectionOverride||listOverride?nameField:match.Name,SelectionOverride:selectionOverride);
        }).ToArray();
        // 普通项目字典只需真实项目归属。默认物理名称和已发布的同页简称均可沿用原名称副本。
        var defaultSelection=foreign.ControlKind=="SelectPage"&&foreign.LogicalType=="int64"&&
            originalName is {ColumnName:not "id"}&&(originalName.LogicalType=="string"||typedCache)&&
            (publishedCrossName||GlobalPhysicalRelationValue.IsScalar(MetadataStoragePolicy.ForTable(catalog,target),target,originalName))&&
            matches.All(match=>match.Page?.Id==selected&&match.Name==nameField);
        var projectOnlySelection=managedNamePath&&nameCache?.LogicalType==originalName?.LogicalType&&matches.Any(match=>
            (match.SelectionOverride||defaultSelection)&&match.Page is {} page&&page.Id==selected&&
            page.Extra.GetValueOrDefault("type").ToString()=="1"&&!HasPageScope(page,names)&&
            string.IsNullOrWhiteSpace(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString()));
        if(storedList&&!fixedList&&!managedCache)return null;
        // 冗余单选的物理级联父键由后续完整路径验证，文本与 INT 父键均保留实际字典页的名称范围。
        if(storedSelection&&!projectOnlySelection&&!matches.Any(match=>match.Page is {} page&&
            (PhysicalSelectionParent(catalog,target,page) is not null||
                managedCache&&(CrossTableStorageColumns.DeclaresStoredTextParent(catalog,target,page)||
                    CrossTableStorageColumns.DeclaresStoredInt32Parent(catalog,target,page)||
                    HasScopedUnparentedSelection(catalog,target,page,columns,names)))))
            return null;
        var controlScope=nameCache is not null?ControlScope(catalog,owner,foreign,target):null;
        // 仅含项目范围的级联下拉也须保存实际路径，否则回填无法重证名称的发布范围。
        var publishedListCache=fixedList&&publishedCrossName&&managedListCache&&originalName?.LogicalType==nameCache?.LogicalType&&
            matches.Length>0&&matches.All(match=>match.Page is {} page&&page.Id==selected&&match.Name==nameField&&
                string.IsNullOrWhiteSpace(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString()));
        if(!projectOnlySelection&&!publishedListCache&&controlScope?.Terms.Count is not >0&&!matches.Any(match=>match.Page is not null&&(HasPageScope(match.Page,names)||
            NamePathHasScope(catalog,target,match.Page,[match.Name],new()))))return null;
        if(matches.Any(match=>match.Page is null||match.Name!=nameField)||
            matches.Select(match=>match.Page!.Id).Distinct(StringComparer.Ordinal).Count()!=1||
            !fixedList&&(selected.Length>0&&selected!=matches[0].Page!.Id||
                linked.Length>0&&linked!=matches[0].Page!.Id)||
            owner.YzProjectId!=catalog.YzProjectId||target.YzProjectId!=catalog.YzProjectId)throw Invalid();

        RequirePhysicalRole(catalog,owner,foreign,target,definition);
        var name=originalName??throw Invalid();
        if(name.IsVirtualColumn!=0||name.LogicalType is "json" or "binary"||
            ExactDataManageValues.IsSensitiveField(name.ColumnName)||
            name.ControlKind is "FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "MultiList" or "CheckBoxList")
            throw Invalid();
        return(matches[0].Page!,name);
    }

    /// <summary>同页简称只影响选择回执。副本继续用原目标页、原名称及行归属重算。</summary>
    private static bool PublishedSelectionOverride(MetadataCatalog catalog,PageMetadata sourcePage,ColumnMetadata foreign,
        TableMetadata target,PageMetadata targetPage,IReadOnlyList<ColumnMetadata> columns,string originalName,string alternateName,
        bool samePage=true,bool allowScalar=false,bool allowTypedOriginal=false)
    {
        if(targetPage.Extra.GetValueOrDefault("type").ToString()!="1"||foreign.LogicalType!="int64")
            return false;
        var comparison=SelectionControlDetail.DisplayComparison(foreign.ControlKind);
        var original=columns.SingleOrDefault(column=>column.ColumnName.Equals(originalName,comparison));
        var alternate=columns.SingleOrDefault(column=>column.ColumnName.Equals(alternateName,comparison));
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        if(original is null||alternate is null||
                !(original.LogicalType=="string"?PublishedText(original):allowTypedOriginal&&PublishedScalar(original))||
                !PublishedDisplay(alternate)||!catalog.ConfigPageColumns.Any(field=>
                field.ConfigPageId==targetPage.Id&&field.ConfigColumnId==alternate.Id&&(field.IsVisibleInGrid()||field.IsVisibleInEdit())))
            return false;
        using var overlay=PageDetail(catalog,sourcePage,foreign);
        var baseline=SelectionControlDetail.Resolve(foreign.ControlDetail,null,Text(foreign,"linkConfigPageId"));
        var effective=SelectionControlDetail.Resolve(foreign.ControlDetail,overlay?.RootElement.GetRawText(),Text(foreign,"linkConfigPageId"));
        return effective.PageId==targetPage.Id&&(!samePage||baseline.PageId==effective.PageId)&&
            effective.NameField.Equals(alternate.ColumnName,comparison)&&baseline.MatchesTarget(foreign,effective,target);

        // 非冗余字典的联接文本由实际页和回填编译器分别验证路径。这里只保留原列和简称的用途边界。
        bool PublishedText(ColumnMetadata column)=>GlobalPhysicalRelationValue.IsScalar(storage,target,column)||
            target.IsRongyu==0&&storage.Kind(column)==MetadataFieldStorage.Join&&
            column.ControlKind is ("" or "TextArea")&&!ExactDataManageValues.IsSensitiveField(column.ColumnName);
        bool PublishedDisplay(ColumnMetadata column)=>column.LogicalType=="string"?PublishedText(column):allowScalar&&PublishedScalar(column);
        bool PublishedScalar(ColumnMetadata column)=>MultiValueLabel.IsTyped(column.LogicalType)&&column.ColumnName!="id"&&
            (GlobalPhysicalRelationValue.IsScalar(storage,target,column)||MultiNameStorageColumns.IsDerivedScalarLabel(target,column,storage));
    }

    /// <summary>实时联接简称必须是实际单选页公开的文本，并沿已登记物理外键绑定同一项目。</summary>
    public static bool HasRealtimeSelectionText(MetadataCatalog catalog,TableMetadata owner,PageMetadata sourcePage,
        ColumnMetadata foreign,TableMetadata target,PageMetadata page,ColumnMetadata display)=>
        HasRealtimeSelectionOverride(catalog,owner,sourcePage,foreign,target,page,display,allowScalar:false);

    /// <summary>页面标量名称必须由实际项目字典页发布。保留原名称属性和真实外键。</summary>
    public static bool HasRealtimeSelectionScalar(MetadataCatalog catalog,TableMetadata owner,PageMetadata sourcePage,
        ColumnMetadata foreign,TableMetadata target,PageMetadata page,ColumnMetadata display)=>
        MultiValueLabel.IsTyped(display.LogicalType)&&
        HasRealtimeSelectionLabel(catalog,owner,sourcePage,foreign,target,page,display);

    /// <summary>按原单选来源页验证实际发布的文本或标量简称。</summary>
    public static bool HasRealtimeSelectionLabel(MetadataCatalog catalog,TableMetadata owner,PageMetadata sourcePage,
        ColumnMetadata foreign,TableMetadata target,PageMetadata page,ColumnMetadata display)=>
        HasRealtimeSelectionOverride(catalog,owner,sourcePage,foreign,target,page,display,allowScalar:true);

    /// <summary>原下拉的标量简称沿同一实际发布页读取。</summary>
    public static bool HasRealtimeListScalar(MetadataCatalog catalog,TableMetadata owner,PageMetadata sourcePage,
        ColumnMetadata foreign,TableMetadata target,PageMetadata page,ColumnMetadata display)=>
        MultiValueLabel.IsTyped(display.LogicalType)&&HasRealtimeListLabel(catalog,owner,sourcePage,foreign,target,page,display);

    /// <summary>项目内简称须来自实际来源页选择的字典和已开放字段，保持原外键与项目范围。</summary>
    public static bool HasRealtimeListLabel(MetadataCatalog catalog,TableMetadata owner,PageMetadata sourcePage,
        ColumnMetadata foreign,TableMetadata target,PageMetadata page,ColumnMetadata display)
    {
        if(foreign.ControlKind!="List"||display.ColumnName=="id"||
            !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(item=>item.Id==sourcePage.Id),sourcePage)||
            NestedPage(catalog,owner,sourcePage,foreign,target,allowStoredTarget:true)?.Page.Id!=page.Id)
            return false;
        using var definition=Definition(foreign);
        return PublishedListOverride(catalog,sourcePage,foreign,target,page,NameField(definition.RootElement),display);
    }

    /// <summary>同一字典页可显示简称，持久副本继续取原名称的真实类型和值。</summary>
    private static bool PublishedListOverride(MetadataCatalog catalog,PageMetadata sourcePage,ColumnMetadata foreign,
        TableMetadata target,PageMetadata page,string original,ColumnMetadata display,bool forStoredCache=false)
    {
        using var overlay=PageDetail(catalog,sourcePage,foreign);
        if(overlay is null||!PointsToTarget(overlay.RootElement,target)||display.ColumnName=="id"||
            !Value(overlay.RootElement,"nameField").Equals(display.ColumnName,StringComparison.OrdinalIgnoreCase)||
            original.Equals(display.ColumnName,StringComparison.OrdinalIgnoreCase))
            return false;
        var nameColumns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        original=SelectionControlDetail.BindDisplayField(foreign.ControlKind,original,nameColumns.Select(column=>column.ColumnName));
        // 级联简称由真正开放该路径的字典页发布，合成列无需单独配置页面字段。
        var crossName=display.LogicalType=="string"&&display.ColumnName.EndsWith("_name",StringComparison.Ordinal)&&
            CrossTableStorageColumns.PublishesPageField(catalog,target,page,display.ColumnName);
        if(!crossName&&!catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==display.Id&&
                (field.IsVisibleInGrid()||field.IsVisibleInEdit())))
            return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        return (catalog.ConfigColumns.Any(column=>column.ConfigTableId==target.Id&&column.ColumnName==original&&PublishedBase(column))||
                PublishedBaselineCrossName())&&
            (crossName||(display.LogicalType=="string"?PublishedText(display):PublishedTyped(display)));

        // 原名称必须由表级绑定的字典页公开，业务页选用另一字典页也不能替它提供证明。
        bool PublishedBaselineCrossName()
        {
            if(!original.EndsWith("_name",StringComparison.Ordinal)||!UsesFixedListCandidates(catalog))
                return false;
            using var definition=Definition(foreign);
            var selected=FixedListPageId(foreign,definition.RootElement,null);
            if(!nameColumns.Any(column=>column.ColumnName==original&&column.LogicalType=="string"))
                return false;
            var members=nameColumns.Select(column=>column.ColumnName).ToArray();
            var baselinePage=TargetFor(catalog,sourcePage,foreign,definition.RootElement,selected,original,
                TargetPages(catalog,target),members,applyPageDetail:false).Page;
            return baselinePage is not null&&CrossTableStorageColumns.PublishesPageField(catalog,target,baselinePage,original);
        }
        bool PublishedBase(ColumnMetadata column)=>column.LogicalType=="string"
            ? GlobalPhysicalRelationValue.IsScalar(storage,target,column)||forStoredCache&&PublishedText(column)
            : PublishedTyped(column);
        bool PublishedText(ColumnMetadata column)=>GlobalPhysicalRelationValue.IsScalar(storage,target,column)||
            target.IsRongyu==0&&storage.Kind(column)==MetadataFieldStorage.Join&&
            column.ControlKind is ("" or "TextArea")&&!ExactDataManageValues.IsSensitiveField(column.ColumnName);
        bool PublishedTyped(ColumnMetadata column)=>MultiValueLabel.IsTyped(column.LogicalType)&&
            (GlobalPhysicalRelationValue.IsScalar(storage,target,column)||MultiNameStorageColumns.IsDerivedScalarLabel(target,column,storage));
    }

    private static bool HasRealtimeSelectionOverride(MetadataCatalog catalog,TableMetadata owner,PageMetadata sourcePage,
        ColumnMetadata foreign,TableMetadata target,PageMetadata page,ColumnMetadata display,bool allowScalar)
    {
        if(foreign.ControlKind!="SelectPage"||target.IsRongyu!=0&&!(allowScalar&&target.IsRongyu==1)||
            !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(item=>item.Id==sourcePage.Id),sourcePage)||
            NestedPage(catalog,owner,sourcePage,foreign,target,allowStoredTarget:allowScalar)?.Page.Id!=page.Id)
            return false;
        using var definition=Definition(foreign);
        var original=NameField(definition.RootElement);
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id).ToArray();
        return !original.Equals(display.ColumnName,StringComparison.OrdinalIgnoreCase)&&PublishedSelectionOverride(catalog,sourcePage,foreign,target,page,
            columns,original,display.ColumnName,samePage:false,allowScalar:allowScalar,allowTypedOriginal:true);
    }

    /// <summary>沿中间记录的实际页面解析下一个目标，即使当前段没有额外范围也继续保留页归属。</summary>
    public static (PageMetadata Page,bool Scoped)? NestedPage(MetadataCatalog catalog,TableMetadata owner,
        PageMetadata sourcePage,ColumnMetadata foreign,TableMetadata target,bool allowStoredTarget=false)
    {
        return owner.IsRongyu==0?ResolveNestedPage(catalog,owner,sourcePage,foreign,target,allowStoredTarget):null;
    }

    /// <summary>带行项目归属的全局业务页可显示实际项目字典页公开的物理名称。</summary>
    public static PageMetadata? GlobalBusinessListDisplayPage(MetadataCatalog catalog, TableMetadata source,
        PageMetadata sourcePage, ColumnMetadata foreign, TableMetadata target, string display)
    {
        if (!GlobalCrossTableTarget.Declared(source) || source.IsRongyu != 0 || foreign.ControlKind != "List" ||
            sourcePage.Extra.GetValueOrDefault("type").ToString() is not ("" or "0") ||
            GlobalCrossTableTarget.Declared(target) || target.IsRongyu != 1 ||
            ResolveNestedPage(catalog, source, sourcePage, foreign, target, allowStoredTarget: true,
                allowGlobalSource: true) is not { } selection ||
            !string.IsNullOrWhiteSpace(selection.Page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString()))
            return null;

        var storage = MetadataStoragePolicy.ForTable(catalog, target);
        var name = storage.PhysicalColumns.SingleOrDefault(column => column.ColumnName == display);
        if (name is not { LogicalType: "string" } || !GlobalPhysicalRelationValue.IsScalar(storage, target, name))
            return null;
        return catalog.ConfigPageColumns.Any(field => field.ConfigPageId == selection.Page.Id &&
            field.ConfigColumnId == name.Id && (field.IsVisibleInGrid() || field.IsVisibleInEdit()))
            ? selection.Page : null;
    }

    /// <summary>树联接沿实际单值控件验证项目内中间页。全局来源页须显式限定真实行项目。</summary>
    public static PageMetadata? TreeIntermediatePage(MetadataCatalog catalog,TableMetadata owner,
        PageMetadata sourcePage,ColumnMetadata foreign,TableMetadata target,bool allowGlobalSource=false)=>
        owner.IsRongyu is 0 or 1
            ?ResolveNestedPage(catalog,owner,sourcePage,foreign,target,allowStoredTarget:true,allowGlobalSource)?.Page:null;

    private static (PageMetadata Page,bool Scoped)? ResolveNestedPage(MetadataCatalog catalog,TableMetadata owner,
        PageMetadata sourcePage,ColumnMetadata foreign,TableMetadata target,bool allowStoredTarget,bool allowGlobalSource=false)
    {
        if(sourcePage.ConfigTableId!=owner.Id||!IsProjectRole(owner,foreign,target,allowStoredTarget,allowGlobalSource))return null;
        if(GlobalCrossTableTarget.Declared(owner)&&
            (owner.YzProjectId!=catalog.YzProjectId||sourcePage.YzProjectId!=catalog.YzProjectId||
                !catalog.YzAdminTypes.Any(admin=>admin.Id==sourcePage.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId)||
                !GlobalCrossTableTarget.HasExplicitPageProjectScope(catalog,owner,sourcePage)))
            throw new NotSupportedException("全局业务来源页需要按真实行项目归属发布树联接。");
        var pages=TargetPages(catalog,target);
        if(pages.Length==0)return null;
        using var document=Definition(foreign);
        var definition=document.RootElement;
        var members=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id))
            .Select(column=>column.ColumnName).ToArray();
        var fixedList = foreign.ControlKind=="List" && UsesFixedListCandidates(catalog);
        var (page,_)=TargetFor(catalog,sourcePage,foreign,definition,SelectedPage(foreign,definition,fixedList),
            NameField(definition),pages,members,fixedList:fixedList);
        if(page is null)return null;
        RequirePhysicalRole(catalog,owner,foreign,target,definition);
        // 页面覆盖可以选择同一实体的另一个页，表归属仍由物理外键确定。
        using var overlay=PageDetail(catalog,sourcePage,foreign);
        if(overlay is not null&&!PointsToTarget(overlay.RootElement,target))throw Invalid();
        return(page,HasPageScope(page,members)||ControlScope(catalog,owner,foreign,target,sourcePage).Terms.Count>0);
    }

    /// <summary>下拉的附加条件取当前实际来源页。共享物理副本要求所有入口采用等价的结构化条件。</summary>
    public static FixedConditionPlan ControlScope(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,
        TableMetadata target,PageMetadata? sourcePage=null)
    {
        var columns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id));
        var members=columns.Select(column=>column.ColumnName).ToArray();
        if(foreign.ControlKind!="List")return FixedConditionPlan.Compile(null,members);
        using var definition=Definition(foreign);
        var fixedQuery=UsesFixedListCandidates(catalog);
        var pages=sourcePage is null?CachedListSourcePages(catalog,owner,foreign):[sourcePage];
        var definitions=pages.Select(page=>
        {
            using var overlay=PageDetail(catalog,page,foreign);
            return Normalize(EffectiveListWhereSql(definition.RootElement,overlay?.RootElement,fixedQuery));
        }).Distinct(StringComparer.Ordinal).ToArray();
        var scope=FixedConditionPlan.Compile(definitions.FirstOrDefault(),members);
        if(definitions.Length>1)
        {
            // 相同文本直接复用。不同写法只有绑定后的每个实际条件一致才能共用物理副本。
            var types=columns.ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.Ordinal);
            if(definitions.Skip(1).Any(text=>!scope.HasEquivalentTerms(FixedConditionPlan.Compile(text,members),types)))
                throw new InvalidOperationException("同一物理名称副本的来源页附加条件必须一致。");
        }
        return scope;

        string Normalize(string text)=>string.Join(" AND ",FixedConditionPlan.Compile(text,members).Terms
            .Where(term=>GlobalCrossTableTarget.Declared(target)||!ProjectTerm(term))
            .Select(term=>term.ToDefinition()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>全局冗余下拉的名称副本由实际关系入口决定。只读总览仅消费存储结果。</summary>
    public static IReadOnlyList<PageMetadata> CachedListSourcePages(MetadataCatalog catalog, TableMetadata owner,
        ColumnMetadata foreign)
    {
        var pages = catalog.ConfigPages.Where(page => page.ConfigTableId == owner.Id).ToArray();
        if (owner.IsRongyu != 1 || !GlobalCrossTableTarget.Declared(owner)) return pages;

        var mapped = catalog.ConfigPageColumns.Where(field => field.ConfigColumnId == foreign.Id)
            .Select(field => field.ConfigPageId).ToHashSet(StringComparer.Ordinal);
        var sources = pages.Where(page => mapped.Contains(page.Id) || ReadOnlyViewPagePolicy.HasWriteActions(page)).ToArray();
        // 没有实际关系入口时保留原表级定义，避免丢失已声明的条件。
        return sources.Length > 0 ? sources : pages;
    }

    /// <summary>无父字典认领物理常量和原账号等值；维护编译再证明所有来源页使用同一持久归属列。</summary>
    private static bool HasScopedUnparentedSelection(MetadataCatalog catalog,TableMetadata target,PageMetadata page,
        IReadOnlyList<ColumnMetadata> columns,string[] members)
    {
        if(page.Extra.GetValueOrDefault("type").ToString()!="1"||
            !string.IsNullOrWhiteSpace(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString())&&
                !HasPhysicalSingleExact(catalog,target,page,"SelectPage"))
            return false;
        var terms=FixedConditionPlan.Compile(page.WhereSql,members).Terms.Where(term=>!ProjectTerm(term)).ToArray();
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        return terms.Length>0 && terms.All(term=>columns.Any(column=>
            column.ColumnName==term.Field&&GlobalPhysicalRelationValue.IsScalar(storage,target,column)&&
            (term.Values.All(value=>value.Kind!=FixedConditionValueKind.Variable)||
                term.Field!="yz_project_id"&&column.LogicalType is "int32" or "int64" or "string"&&
                term is {Comparison:FixedConditionComparison.Equal,Values:[{Kind:FixedConditionValueKind.Variable} account]}&&
                AccountConditionVariables.IsPageField(account.Text,term.Field))));
    }

    /// <summary>顺着已声明的单值路径找到需要持久化的范围，循环留给与读取相同的拒绝门禁。</summary>
    private static bool NamePathHasScope(MetadataCatalog catalog,TableMetadata table,PageMetadata page,string[] path,
        HashSet<(string Table,string Field)> active)
    {
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        if(table.IsRongyu!=0)return false;
        var head=path[0];
        ColumnMetadata? Find(string name)=>columns.FirstOrDefault(column=>column.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase));
        if(path.Length>1)return Step(Find(head+"_id")??Find(head),path[1..]);
        if(Find(head) is {} column)
        {
            var raw=column.Extra.GetValueOrDefault("isJoinColumn").ToString();
            if(raw!="1"&&!raw.Equals("true",StringComparison.OrdinalIgnoreCase))return false;
            if(!active.Add((table.Id,column.Id)))throw new InvalidOperationException("非冗余字段存在循环依赖。");
            try
            {
                var route=RelationStorageColumns.ReadJoinPath(column).Split('.');
                return route.Length>=2&&route.All(segment=>segment.Length>0)&&NamePathHasScope(catalog,table,page,route,active);
            }
            finally{active.Remove((table.Id,column.Id));}
        }

        foreach(var foreign in columns.Where(column=>column.ControlKind is "List" or "SelectPage"&&
            column.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
            head.StartsWith(column.ColumnName[..^3]+"_",StringComparison.OrdinalIgnoreCase)))
        {
            using var definition=Definition(foreign);
            var label=NameField(definition.RootElement);
            if(label!="id"&&head.Equals(foreign.ColumnName[..^3]+"_"+label,StringComparison.OrdinalIgnoreCase))
                return Step(foreign,[label]);
        }
        return false;

        bool Step(ColumnMetadata? foreign,string[] tail)
        {
            if(foreign is null||foreign.ControlKind is not("List" or "SelectPage"))return false;
            var target=PathTarget(catalog,foreign);
            if(target is null)return false;
            if(GlobalCrossTableTarget.Declared(target))
            {
                var global=GlobalSingleRelationTarget.Require(catalog,table,foreign,target,page);
                return global.RequiresScopedPage||global.CacheControl is {Terms.Count:>0}||
                    (tail.Length==1&&tail[0]==global.Name.ColumnName?global.NestedCacheScope:
                        NamePathHasScope(catalog,target,global.Page,tail,active));
            }
            return NestedPage(catalog,table,page,foreign,target) is {} next&&
                (next.Scoped||NamePathHasScope(catalog,target,next.Page,tail,active));
        }
    }

    /// <summary>名称路径只识别原单值外键的明确表、页和实体名。</summary>
    private static TableMetadata? PathTarget(MetadataCatalog catalog,ColumnMetadata foreign)
    {
        using var document=Definition(foreign);
        var definition=document.RootElement;
        var targetId=Value(definition,"tableId");
        if(targetId.Length==0)
        {
            var pageId=Value(definition,"pageId");
            targetId=catalog.ConfigPages.SingleOrDefault(page=>page.Id==pageId)?.ConfigTableId??foreign.LinkConfigTableId;
        }
        if(targetId.Length==0)
            targetId=catalog.ConfigPages.SingleOrDefault(page=>page.Id==Text(foreign,"linkConfigPageId"))?.ConfigTableId??"";
        if(targetId.Length>0)return catalog.ConfigTables.SingleOrDefault(table=>table.Id==targetId);
        var name=Value(definition,"table");
        if (name.Length == 0) name = MetadataNames.LegacySingleTargetName(foreign);
        return catalog.ConfigTables.SingleOrDefault(table=>table.TableName==name);
    }

    /// <summary>下拉回退与原页面一致，同后台优先且不选择带父参数的候选页。</summary>
    private static (PageMetadata? Page,string Name) TargetFor(MetadataCatalog catalog,PageMetadata sourcePage,
        ColumnMetadata foreign,JsonElement definition,string selected,string name,PageMetadata[] pages,string[] members,
        bool integerId=false,bool fixedList=false,bool applyPageDetail=true)
    {
        using var overlay=applyPageDetail?PageDetail(catalog,sourcePage,foreign):null;
        if(overlay is not null)
        {
            var pageId=foreign.ControlKind=="SelectPage"?Value(overlay.RootElement,"pageId"):"";
            var label=Value(overlay.RootElement,"nameField");
            if(fixedList) selected=FixedListPageId(foreign,definition,overlay.RootElement);
            else if(pageId.Length>0)selected=pageId;
            // 只接受下拉或真实 type=1 页的主键显示，切换目标页仍按下方既有一致性规则核验。
            var displaysId=integerId&&label=="id"&&(foreign.ControlKind=="List"||
                pages.Any(page=>page.Id==selected&&page.Extra.GetValueOrDefault("type").ToString()=="1"));
            if(label.Length>0&&!displaysId)name=label;
        }
        name=SelectionControlDetail.BindDisplayField(foreign.ControlKind,name,members);
        if(selected.Length>0||foreign.ControlKind=="SelectPage")return(pages.SingleOrDefault(page=>page.Id==selected),name);
        var unparented=pages.Where(page=>!FixedConditionPlan.Compile(page.WhereSql,members)
            .Variables.Any(MultiTargetParentScope.IsParameter)).ToArray();
        return(unparented.FirstOrDefault(page=>page.YzAdminTypeId==sourcePage.YzAdminTypeId)??unparented.FirstOrDefault(),name);
    }

    /// <summary>项目归属已由物理联接处理；额外固定条件和父范围需要参与名称计算。</summary>
    private static bool HasPageScope(PageMetadata page,string[] members)=>
        FixedConditionPlan.Compile(page.WhereSql,members).Terms.Any(term=>!ProjectTerm(term));

    private static bool ProjectTerm(FixedConditionTerm term)=>term.Field=="yz_project_id"&&
        term.Comparison==FixedConditionComparison.Equal&&term.Values.Count==1&&term.Values[0].Kind==FixedConditionValueKind.Variable&&
        term.Values[0].Text.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase);

    private static PageMetadata[] TargetPages(MetadataCatalog catalog,TableMetadata table)=>
        catalog.ConfigPages.Where(page=>page.ConfigTableId==table.Id).OrderBy(page=>page.Id,StringComparer.Ordinal).ToArray();

    private static bool IsProjectRole(TableMetadata owner,ColumnMetadata foreign,TableMetadata target,bool allowStoredTarget=false,
        bool allowGlobalSource=false)=>
        (target.IsRongyu==0||allowStoredTarget&&target.IsRongyu==1)&&
        (allowGlobalSource||!GlobalCrossTableTarget.Declared(owner))&&!GlobalCrossTableTarget.Declared(target)&&
        foreign.ControlKind is "List" or "SelectPage";

    /// <summary>所有显式表声明须吻合，并且物理外键和项目键都能参与持久化反查。</summary>
    private static void RequirePhysicalRole(MetadataCatalog catalog,TableMetadata owner,ColumnMetadata foreign,
        TableMetadata target,JsonElement definition)
    {
        var ownerStorage=MetadataStoragePolicy.ForTable(catalog,owner);
        var targetStorage=MetadataStoragePolicy.ForTable(catalog,target);
        bool Project(TableMetadata table,MetadataStoragePlan storage)=>
            storage.PhysicalColumns.Any(column=>column.ColumnName=="yz_project_id"&&
                column.LogicalType is "int64" or "string"&&GlobalPhysicalRelationValue.IsScalar(storage,table,column));
        if(owner.IsView!=0||owner.IsFunctionTable!=0||target.IsView!=0||target.IsFunctionTable!=0||
            owner.YzProjectId.Length>0&&owner.YzProjectId!=catalog.YzProjectId||
            target.YzProjectId.Length>0&&target.YzProjectId!=catalog.YzProjectId||
            foreign.ConfigTableId!=owner.Id||!foreign.ColumnName.EndsWith("_id",StringComparison.Ordinal)||
            foreign.LogicalType is not("int64" or "string")||!GlobalPhysicalRelationValue.IsScalar(ownerStorage,owner,foreign)||
            foreign.LinkConfigTableId.Length>0&&foreign.LinkConfigTableId!=target.Id||!PointsToTarget(definition,target)||
            !Project(owner,ownerStorage)||!Project(target,targetStorage))throw Invalid();
    }

    private static bool PointsToTarget(JsonElement definition,TableMetadata target)
    {
        var id=Value(definition,"tableId");
        var name=Value(definition,"table");
        return(id.Length==0||id==target.Id)&&(name.Length==0||name==target.TableName);
    }

    private static string SelectedPage(ColumnMetadata foreign,JsonElement definition,bool fixedList)
    {
        if (fixedList) return FixedListPageId(foreign,definition,null);
        var selected=foreign.ControlKind=="SelectPage"?Value(definition,"pageId"):"";
        return selected.Length==0?Text(foreign,"linkConfigPageId"):selected;
    }

    private static string NameField(JsonElement definition)=>Value(definition,"nameField") is {Length:>0} field?field:"name";
    private static string Text(ColumnMetadata column,string key)
    {
        var value=column.Extra.GetValueOrDefault(key).ToString();
        return string.IsNullOrWhiteSpace(value)?"":value;
    }
    private static JsonDocument Definition(ColumnMetadata foreign)=>
        JsonDocument.Parse(JavaWhitespace.IsBlank(foreign.ControlDetail)?"{}":foreign.ControlDetail);

    /// <summary>候选与名称投影使用原 Java 的空白继承规则，避免在编译附加条件时误解析空白。</summary>
    private static JsonDocument? PageDetail(MetadataCatalog catalog,PageMetadata page,ColumnMetadata foreign)
    {
        var detail=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Id&&field.ConfigColumnId==foreign.Id)
            ?.Extra.GetValueOrDefault("controlDetail").ToString();
        return JavaWhitespace.IsBlank(detail)?null:JsonDocument.Parse(detail!);
    }

    /// <summary>固定标量沿用原空白判断和主键显示语义，名称副本证明使用相同的表级和页面字段。</summary>
    private static string Value(JsonElement definition,string key)
    {
        if(definition.ValueKind!=JsonValueKind.Object||definition.EnumerateObject().Select(field=>field.Name).Distinct(StringComparer.Ordinal).Count()!=definition.EnumerateObject().Count())
            throw Invalid();
        var value=definition.TryGetProperty(key,out var property)?property:default;
        return value.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null=>"",
            JsonValueKind.String when !JavaWhitespace.IsBlank(value.GetString())=>key=="nameField"
                ?SelectionControlDetail.NormalizeNameField(value.GetString()!):value.GetString()!,
            JsonValueKind.String=>"",
            JsonValueKind.Number when key is "tableId" or "pageId"=>value.ToString(),
            _=>throw Invalid()
        };
    }

    private static InvalidOperationException Invalid()=>new("项目内固定单值名称副本要求同一目标页、实际物理外键及一致的名称声明。");
}
