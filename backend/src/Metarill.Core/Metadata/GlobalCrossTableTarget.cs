using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Security;
namespace Metarill.Core.Metadata;

/// <summary>显式全局跨表目标的共享发布证明；全局只改变目标行范围，不改变来源项目或页面授权。</summary>
public static class GlobalCrossTableTarget
{
    /// <summary>只识别原scopeKind精确声明，缺项目字段不能自动推断为全局。</summary>
    public static bool Declared(TableMetadata table)=>table.Extra.TryGetValue("scopeKind",out var value)&&value.ValueKind==JsonValueKind.String&&value.GetString()=="global";
    /// <summary>全局物理实体必须明确发布；请求项目／父变量不能在全局范围中被静默省略。</summary>
    public static void Require(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>RequireTarget(catalog,table,page,false);
    /// <summary>单值及其候选根可另证R0实体；级联和文件父范围继续使用原R1入口。</summary>
    public static void RequireSingle(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>RequireTarget(catalog,table,page,true);
    /// <summary>全局单值范围来自实际发布的业务页或单选页；记录权限由调用入口校验。</summary>
    public static bool DeclaresExactSingle(TableMetadata table,PageMetadata page)=>
        Declared(table)&&page.Extra.GetValueOrDefault("type").ToString() is "" or "0" or "1"&&
        HasExactMatch(page);

    /// <summary>只有非冗余全局字典的实际级联层名需要独立的发布证明。</summary>
    public static bool IsLogicalCrossName(TableMetadata target,IEnumerable<ColumnMetadata> columns,string field) =>
        target is {IsRongyu:0,IsView:0,IsFunctionTable:0}&&Declared(target)&&
        field.EndsWith("_name",StringComparison.Ordinal)&&!ExactDataManageValues.IsSensitiveField(field)&&
        CrossTableStorageColumns.IsLogicalPathField(target,columns,field);

    /// <summary>级联层名由实际发布页的控件投影证明，自动名称也使用同一存储定义。</summary>
    public static ColumnMetadata? PublishedLogicalCrossName(MetadataCatalog catalog,TableMetadata target,PageMetadata page,string field)
    {
        if(page.YzProjectId!=catalog.YzProjectId||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            return null;
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id).ToArray();
        if(!IsLogicalCrossName(target,columns,field)||
            !CrossTableStorageColumns.PublishesPageField(catalog,target,page,field))
            return null;
        return RelationStorageColumns.Expand(target,columns)
            .SingleOrDefault(column=>column.ColumnName==field&&column.LogicalType=="string"&&column.IsVirtualColumn==0);
    }

    /// <summary>精确字典须显式按认证项目过滤真实归属列，精确字段和其余条件仍由目标发布证明核对。</summary>
    public static bool HasExactSingleProjectScope(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        DeclaresExactSingle(table,page)&&HasExactPageProjectScope(catalog,table,page);

    /// <summary>业务页和选择页均从自己的发布条件证明物理项目归属。</summary>
    public static bool HasExactPageProjectScope(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        DeclaresExactPage(table,page)&&HasExplicitPageProjectScope(catalog,table,page);

    /// <summary>精确发布的冗余字典可接收已证明的逻辑文本父键，完整祖先路径仍由调用方核对。</summary>
    public static bool HasExactStoredTextParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        HasExactPageProjectScope(catalog,table,page)&&CrossTableStorageColumns.DeclaresStoredTextParent(catalog,table,page);

    /// <summary>仅实际物理项目列与认证项目的等值可作为共享的行项目证明。</summary>
    public static bool HasExplicitPageProjectScope(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        if(page.ConfigTableId!=table.Id)return false;
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var project=storage.PhysicalColumns.SingleOrDefault(column=>column.ColumnName=="yz_project_id");
        if(project is not {LogicalType:"int64" or "string"}||!GlobalPhysicalRelationValue.IsScalar(storage,table,project))
            return false;
        // 页面条件可同时使用已生成的级联父列，项目等值仍必须绑定真实的归属列。
        var fields=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
        return FixedConditionPlan.Compile(page.WhereSql,fields.Select(column=>column.ColumnName))
            .Terms.Any(GlobalMultipleRelationTarget.IsProjectScope);
    }

    /// <summary>多选页的发布资格单独识别，单值关系不能借用多选目标页。</summary>
    public static bool DeclaresExactMulti(TableMetadata table,PageMetadata page)=>
        Declared(table)&&page.Extra.GetValueOrDefault("type").ToString()=="2"&&HasExactMatch(page);

    /// <summary>页面自身的读取和写前匹配共用两类精确范围的发布证明。</summary>
    public static bool DeclaresExactPage(TableMetadata table,PageMetadata page)=>
        DeclaresExactSingle(table,page)||DeclaresExactMulti(table,page);

    private static bool HasExactMatch(PageMetadata page)=>
        !string.IsNullOrWhiteSpace(page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString());

    /// <summary>证明全局单值匹配字段及发布身份，下发和实际读计划均使用此校验。</summary>
    public static void RequireExactSingleCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        _=ExactSingleParent(catalog,table,page);

    /// <summary>同一发布证明返回实际父层位，候选不能用任意父字段替代。</summary>
    public static MultiTargetParentScope? ExactSingleParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        ExactSingleParent(catalog,table,page,null);

    /// <summary>联接匹配沿调用方证明栈校验终点，防止经另一个精确单选页重置循环检测。</summary>
    internal static MultiTargetParentScope? ExactSingleParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        ISet<string>? resolving)
    {
        if(!DeclaresExactSingle(table,page))
            throw new NotSupportedException("全局单值范围必须使用发布的业务页或单选页。");
        return ExactPageParent(catalog,table,page,resolving);
    }

    /// <summary>直接读写、选档和缓存使用同一页的标量路径及真实父级证明。</summary>
    public static MultiTargetParentScope? ExactPageParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        ExactPageParent(catalog,table,page,null);

    private static MultiTargetParentScope? ExactPageParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ISet<string>? resolving)
    {
        if(!DeclaresExactPage(table,page)||
            !ReferenceEquals(catalog.ConfigTables.SingleOrDefault(item=>item.Id==table.Id),table)||
            !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(item=>item.Id==page.Id),page)||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            throw new NotSupportedException("全局精确范围必须属于当前项目实际发布的业务页或选择页及后台。");
        // 页面固定联接与精确字段分别验证，二者共用发布目录和循环检测。
        var joinedFields=PageJoinedConditionFields(catalog,table,page,resolving);
        // 页面校验兼容复选的显式物理父键，各关系入口仍按自己的控件角色核对来源。
        var parent=StoredMultiParent(catalog,table,page,checkbox:true,allowExact:true);
        if(parent is null)
        {
            var columns=ConditionColumns(catalog,table,allowLogical:true);
            var condition=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
            var fields=condition.Fields;
            var tree=fields.Any(field=>CascadeTreeStorageColumns.IsLogicalNameField(table,columns,field));
            var logical=tree||fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(table,columns,field));
            // 普通字典页也可被原复选实际绑定，项目与账号条件仍须来自发布页的物理列。
            var checkboxPage=!DeclaresExactMulti(table,page);
            var projectMulti=GlobalMultipleRelationTarget.IsProjectPage(table,page,condition,checkboxPage,allowExact:true);
            var storedMultiAccount=GlobalMultipleRelationTarget.IsStoredExactMultiAccountPage(table,page,condition,checkboxPage);
            // 先证明物理父键，再走逻辑单选父范围，避免账号条件把精确复选页误归为普通单选。
            var physicalParent=table.IsRongyu==0&&!logical&&
                (MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,table,page,checkbox:true,allowExact:true)??
                    MultiTargetParentScope.CompileGlobalPage(catalog,table,condition,checkbox:true))
                is {Logical:false} binding&&binding.AdditionalTargets.All(scope=>!scope.Logical)?binding:null;
            parent=physicalParent??SingleParent(catalog,table,page,allowLogical:true,allowExactSingle:true,joinedFields:joinedFields);
            if(parent is null||physicalParent is not null)
                RequireTarget(catalog,table,page,true,allowAccount:table.IsRongyu==0||storedMultiAccount,allowLogical:logical,
                    allowSelfTree:tree,allowExactSingle:true,allowStoredProject:projectMulti,
                    allowPhysicalMultiParent:physicalParent is not null,checkboxParent:true,publishedPhysicalParent:physicalParent,joinedFields:joinedFields);
        }
        var value=page.Extra["exactDataManageMatchField"];
        var field=value.ValueKind==JsonValueKind.String?ExactDataManageValues.Field(value.GetString()):"";
        var declared=parent?.StoredCrossInt32Key is not null ? RelationStorageColumns.ForTable(catalog,table) :
            ConditionColumns(catalog,table,allowLogical:true);
        var match=declared.SingleOrDefault(column=>column.ColumnName==field);
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var path=CrossTableStorageColumns.IsLogicalPathField(table,declared,field)||
            CascadeTreeStorageColumns.IsLogicalNameField(table,declared,field);
        if(match is null||match.IsVirtualColumn!=0||ExactDataManageValues.IsSensitiveField(field)||
            !path&&!GlobalPhysicalRelationValue.IsScalar(storage,table,match)&&
            !(table.IsRongyu==0&&storage.Kind(match)==MetadataFieldStorage.Join&&
                GlobalPhysicalRelationValue.IsPublishedScalar(catalog,storage,table,match,
                    resolving??new HashSet<string>(StringComparer.Ordinal),page,out _)))
            throw new NotSupportedException("全局精确范围要求非凭据标量、已发布的单值联接或级联路径字段。");
        _=ExactDataManageValues.Unrestricted.ReadLogical(match.LogicalType);
        return parent;
    }

    /// <summary>多值仅复用目标实体资格，源数组、名称和原页面规则仍由多值专用证明核对。</summary>
    public static void RequireMultiple(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>RequireTarget(catalog,table,page,true);
    /// <summary>验证全局多值字典实际发布的项目、常量及非冗余账号条件。</summary>
    public static void RequireProjectMultiCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool checkbox=false)
    {
        var condition=FixedConditionPlan.Compile(page.WhereSql,ConditionColumns(catalog,table,allowLogical:false)
            .Select(column=>column.ColumnName));
        if(!GlobalMultipleRelationTarget.IsProjectPage(table,page,condition,checkbox))
            throw new NotSupportedException("全局多值项目候选必须来自实际发布页的物理项目条件。");
        RequireTarget(catalog,table,page,true,allowAccount:table.IsRongyu==0,allowStoredProject:true,
            joinedFields:PageJoinedConditionFields(catalog,table,page));
    }

    /// <summary>跨表与全局候选可绑定受限账号等值；既有其它全局关系仍要求常量。</summary>
    public static void RequireAccountCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata? name=null)
    {
        if(name is null)RequireTarget(catalog,table,page,true,allowAccount:true);
        else RequirePublishedName(catalog,table,page,name,true,allowAccount:true);
    }

    /// <summary>物理冗余多值字典可按当前项目或实际账号限定，其他全局关系沿用各自证明。</summary>
    public static void RequireStoredMultiAccountCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        if(table.IsRongyu!=1)throw new NotSupportedException("全局账号多值候选要求物理冗余字典。");
        RequireTarget(catalog,table,page,true,allowAccount:true,allowStoredProject:true);
    }

    /// <summary>仅跨表固定用途接受由完整路径读取的逻辑条件，名称和发布身份仍按原规则校验。</summary>
    public static void RequireCrossTableCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata? name=null,
        bool projectBoundLevel=false)
    {
        var scopedFields=table.IsRongyu==1?GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page):
            PageJoinedConditionFields(catalog,table,page);
        // 调用方须先确定当前层实际发布的页，并在当前层 SQL 绑定认证项目。
        var project=projectBoundLevel&&IsProjectSinglePage(catalog,table,page,allowListPage:true);
        if(project)
        {
            if(name is null)RequirePublishedSinglePage(catalog,table,page);
            else RequirePublishedCrossLevel(catalog,table,page,name);
        }
        if(name is null)RequireTarget(catalog,table,page,true,allowAccount:true,allowLogical:true,
            joinedFields:scopedFields,allowStoredProject:project);
        else RequirePublishedName(catalog,table,page,name,true,allowAccount:true,allowLogical:true,allowTyped:true,
            joinedFields:scopedFields,allowStoredProject:project,allowPrimaryLabel:true);
    }

    /// <summary>全局下拉条件只解析实际发布页上的联接标量，逐段核对非凭据终点与来源页。</summary>
    public static IReadOnlySet<string> ListJoinedConditionFields(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlyCollection<string> conditionFields)=>PublishedJoinedFields(catalog,table,page,conditionFields,null);

    /// <summary>多选导入的联接成员沿实际字典页证明，只扩充导入计划的字段。</summary>
    public static IReadOnlySet<string> MultiJoinedConditionFields(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlyCollection<string> conditionFields)=>page.Extra.GetValueOrDefault("type").ToString()=="2"
        ?PublishedJoinedFields(catalog,table,page,conditionFields,null,allowMultiPage:true)
        :new HashSet<string>(StringComparer.Ordinal);

    /// <summary>字典页的联接条件只能使用已发布的常量。保留单值路径的同一递归证明栈。</summary>
    public static IReadOnlySet<string> PageJoinedConditionFields(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
        =>PageJoinedConditionFields(catalog,table,page,null);

    internal static IReadOnlySet<string> PageJoinedConditionFields(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        ISet<string>? resolving)
    {
        if(!Declared(table)||table.IsRongyu!=0||string.IsNullOrWhiteSpace(page.WhereSql))
            return new HashSet<string>(StringComparer.Ordinal);
        var columns=ConditionColumns(catalog,table,allowLogical:true);
        var syntax=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        var variableFields=syntax.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable))
            .Select(term=>term.Field).ToHashSet(StringComparer.Ordinal);
        return PublishedJoinedFields(catalog,table,page,syntax.Fields.Where(field=>!variableFields.Contains(field)).ToArray(),
            resolving,allowMultiPage:true);
    }

    private static IReadOnlySet<string> PublishedJoinedFields(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlyCollection<string> conditionFields,ISet<string>? resolving,bool allowMultiPage=false)
    {
        var type=page.Extra.GetValueOrDefault("type").ToString();
        if(conditionFields.Count==0||!Declared(table)||table is not {IsRongyu:0,IsView:0,IsFunctionTable:0}||
            page.ConfigTableId!=table.Id||table.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||
            type is not ("" or "0" or "1")&&!(allowMultiPage&&type=="2"))
            return new HashSet<string>(StringComparer.Ordinal);
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var declared=ConditionColumns(catalog,table,allowLogical:true);
        // 旧元数据的级联辅助名也会标记为联接。页面和控件都把这些字段交给实际级联路径验证。
        var joined=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id&&
            conditionFields.Contains(column.ColumnName)&&storage.Kind(column)==MetadataFieldStorage.Join&&
            !LogicalConditionField(table,declared,column,allowLogical:true,allowSelfTree:true)).ToArray();
        if(joined.Length==0)return new HashSet<string>(StringComparer.Ordinal);
        RequirePublishedSinglePage(catalog,table,page);
        resolving??=new HashSet<string>(StringComparer.Ordinal);
        foreach(var field in joined)
            if(!GlobalPhysicalRelationValue.IsPublishedScalar(catalog,storage,table,field,resolving,page,out _))
                throw new NotSupportedException("全局下拉条件需要实际发布的非凭据单值联接。");
        return joined.Select(column=>column.ColumnName).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>多值目标和独立页面候选可使用由实际父记录限定的同一范围。</summary>
    public static void RequireMultiCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool checkbox=false)
    {
        if(StoredMultiParent(catalog,table,page,checkbox)is not null)return;
        var joinedFields=PageJoinedConditionFields(catalog,table,page);
        if(joinedFields.Count>0&&GlobalMultipleRelationTarget.IsProjectPage(table,page,
            FixedConditionPlan.Compile(page.WhereSql,ConditionColumns(catalog,table,allowLogical:true)
                .Select(column=>column.ColumnName)),checkbox))
        {
            RequireProjectMultiCandidate(catalog,table,page,checkbox);
            return;
        }
        var treeParent = MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,table,page,checkbox);
        RequireTarget(catalog,table,page,true,allowAccount:true,allowLogical:true,allowMultiParent:true,
            allowPhysicalMultiParent:true,checkboxParent:checkbox,joinedFields:joinedFields,
            publishedPhysicalParent:treeParent,allowStoredProject:treeParent is not null);
    }

    /// <summary>冗余全局多值候选必须证明发布后台及实际物理父键；字典只执行页面显式声明的项目范围。</summary>
    public static MultiTargetParentScope? StoredMultiParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool checkbox=false,bool allowExact=false)=>
        CompileStoredMultiParent(catalog,table,page,checkbox,requireProject:false,allowExact:allowExact);

    /// <summary>项目条件须由字典页显式声明，父记录的项目归属不能替代字典项目列。</summary>
    public static MultiTargetParentScope? StoredProjectMultiParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool checkbox=false,bool allowExact=false)=>
        CompileStoredMultiParent(catalog,table,page,checkbox,requireProject:true,allowExact:allowExact);

    private static MultiTargetParentScope? CompileStoredMultiParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool checkbox,bool requireProject,bool allowExact)
    {
        if(!Declared(table)||table.IsRongyu!=1||page.ConfigTableId!=table.Id)return null;
        if (StoredCascadeInt32Parent(catalog, table, page, allowExact) is { } storedInt32)
            return storedInt32;
        var columns=ConditionColumns(catalog,table,allowLogical:false);
        var condition=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        if(!GlobalMultipleRelationTarget.IsStoredParentPage(table,page,condition,checkbox,allowExact)||
            requireProject&&!condition.Terms.Any(GlobalMultipleRelationTarget.IsProjectScope))return null;
        RequirePublishedSinglePage(catalog,table,page);
        // 同一发布自树的物理业务键沿字典项目约束校验，普通关联仍按父记录主键处理。
        var parent=MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,table,page,checkbox,allowExact)??
            MultiTargetParentScope.CompileStoredGlobalPage(catalog,table,condition,checkbox);
        if(parent is not {Logical:false}||parent.AdditionalTargets.Any(item=>item.Logical))
            throw new NotSupportedException("冗余全局多值候选必须绑定实际物理父记录。");
        RequireTarget(catalog,table,page,false,allowAccount:true,allowMultiParent:true,
            allowStoredSingleParent:true,allowPhysicalMultiParent:true,checkboxParent:checkbox,publishedPhysicalParent:parent,
            allowExactSingle:allowExact&&DeclaresExactPage(table,page));
        return parent;
    }

    /// <summary>已发布的全局冗余候选可使用实际项目范围内已保存的级联 INT 父键。</summary>
    public static MultiTargetParentScope? StoredCascadeInt32Parent(MetadataCatalog catalog, TableMetadata table,
        PageMetadata page, bool allowExact = false)
    {
        if (!Declared(table) || !CrossTableStorageColumns.DeclaresStoredInt32Parent(catalog, table, page)) return null;
        if (!allowExact && HasExactMatch(page)) return null;
        if (!GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog, table))
            throw new NotSupportedException("全局冗余级联字典要求各发布页面具有真实项目范围。");

        RequirePublishedSinglePage(catalog,table,page);
        var storage = MetadataStoragePolicy.ForTable(catalog, table);
        var columns = RelationStorageColumns.ForTable(catalog, table);
        var condition = FixedConditionPlan.Compile(page.WhereSql, columns.Select(column => column.ColumnName));
        var levels = catalog.ConfigColumns.Where(column => column.ConfigTableId == table.Id && column.ControlKind == "CascadeTree")
            .SelectMany(CrossTableStorageColumns.DictionaryLevels).ToArray();
        var scopes = condition.Terms.Where(term => term.Values.Any(value =>
            value.Kind == FixedConditionValueKind.Variable && MultiTargetParentScope.IsParameter(value.Text)))
            .OrderBy(term => term.Field, StringComparer.Ordinal).Select(term =>
        {
            var slot = columns.Single(column => column.ColumnName == term.Field);
            var roles = levels.Where(level => level.Prefix + "_id" == slot.ColumnName)
                .Select(level => (level.Table, level.IdField)).Distinct().ToArray();
            if (term.Comparison != FixedConditionComparison.Equal || term.Values.Count != 1 ||
                roles.Length != 1 || !CrossTableStorageColumns.DeclaresStoredInt32Key(catalog, table, slot) ||
                !storage.IsPhysical(slot))
                throw new NotSupportedException("全局冗余级联字典的父字段必须绑定唯一实际 INT 层位。");
            var target = catalog.ConfigTables.Single(item => item.TableName == roles[0].Table);
            var (key, _) = CascadeTreeStorageColumns.ResolveNodeKey(catalog, target, roles[0].IdField);
            if (key.LogicalType != "int32" || target.YzProjectId != catalog.YzProjectId ||
                target.IsView != 0 || target.IsFunctionTable != 0)
                throw new NotSupportedException("全局冗余级联字典声明了无效的 INT 祖先。");
            return new MultiTargetParentScope(target, slot, false) { StoredCrossInt32Key = key };
        }).ToArray();
        var parent = scopes[0];
        if (scopes.Any(scope => scope.Parent.Id != parent.Parent.Id ||
            scope.StoredCrossInt32Key!.Id != parent.StoredCrossInt32Key!.Id))
            throw new NotSupportedException("同页的全局冗余级联父字段须使用同一个 INT 祖先业务键。");
        parent = parent with { AdditionalTargets = scopes[1..] };
        RequireTarget(catalog, table, page, false, allowAccount: true, allowExactSingle: allowExact,
            allowStoredProject: true, publishedPhysicalParent: parent);
        return parent;
    }

    /// <summary>完整展开自树叶名或跨表层位的读取入口可使用该类全局候选条件。</summary>
    public static void RequireSelfTreeConditionCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool allowMultiParent=false,bool checkbox=false)
    {
        var treeParent = allowMultiParent
            ? MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,table,page,checkbox)
            : null;
        RequireTarget(catalog,table,page,true,allowAccount:true,allowLogical:true,allowMultiParent:allowMultiParent,
            allowSelfTree:true,allowPhysicalMultiParent:allowMultiParent,checkboxParent:checkbox,
            joinedFields:PageJoinedConditionFields(catalog,table,page),publishedPhysicalParent:treeParent,
            allowStoredProject:treeParent is not null||IsProjectSinglePage(catalog,table,page,allowListPage:true));
    }

    /// <summary>全局非冗余页可按账号和真实物理父键限定单值候选。</summary>
    public static MultiTargetParentScope? PhysicalAccountParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        SingleParent(catalog,table,page,allowLogical:false);

    /// <summary>单值目标页可以同时执行真实物理父范围和已声明的级联条件。</summary>
    public static MultiTargetParentScope? PhysicalSingleParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        SingleParent(catalog,table,page) is {Logical:false} parent?parent:null;

    /// <summary>原下拉可引用业务字典页或单选页，按实际发布页证明物理上级及其附加条件。</summary>
    public static MultiTargetParentScope? PublishedListPhysicalParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        (IsBusinessPage(page)||page.Extra.GetValueOrDefault("type").ToString()=="1")&&!DeclaresExactPage(table,page)&&
        PhysicalSingleParent(catalog,table,page) is {Global:true} parent?parent:null;

    /// <summary>逻辑父仅接受已发布跨表层位，其完整路径由数据适配器展开。</summary>
    public static MultiTargetParentScope? SingleParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        SingleParent(catalog,table,page,allowLogical:true,allowSelectionParentOnly:true);

    /// <summary>原单值候选按实际页面角色识别项目和账号等值；下拉还可绑定已有业务页。</summary>
    public static bool IsProjectSinglePage(TableMetadata table,PageMetadata page,FixedConditionPlan condition,bool allowListPage=false)=>
        CanPublishProjectSinglePage(table,page,allowListPage)&&GlobalMultipleRelationTarget.UsesSingleProjectVariables(condition);

    /// <summary>数据库编译沿已发布单值页识别固定项目范围，解析逻辑字段用于排除不适用的页面。</summary>
    public static bool IsProjectSinglePage(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool allowListPage=false)=>
        CanPublishProjectSinglePage(table,page,allowListPage)&&GlobalMultipleRelationTarget.UsesSingleProjectVariables(
            FixedConditionPlan.Compile(page.WhereSql,ConditionColumns(catalog,table,allowLogical:true).Select(column=>column.ColumnName)));

    /// <summary>物理父字典的项目范围可与真实上级同时发布，仍须通过原单值父级证明。</summary>
    public static bool IsProjectPhysicalSinglePage(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool allowListPage=false)
    {
        if(!CanPublishProjectSinglePage(table,page,allowListPage))return false;
        var condition=FixedConditionPlan.Compile(page.WhereSql,ConditionColumns(catalog,table,allowLogical:true)
            .Select(column=>column.ColumnName));
        return GlobalMultipleRelationTarget.UsesSingleProjectVariables(condition)||
            GlobalMultipleRelationTarget.UsesProjectAndParent(condition)&&PublishedListPhysicalParent(catalog,table,page) is not null;
    }

    private static bool CanPublishProjectSinglePage(TableMetadata table,PageMetadata page,bool allowListPage)=>
        Declared(table)&&page.ConfigTableId==table.Id&&!HasExactMatch(page)&&
        (page.Extra.GetValueOrDefault("type").ToString()=="1"||
            allowListPage&&page.Extra.GetValueOrDefault("type").ToString() is "" or "0");

    /// <summary>验证原单选实际发布页及真实项目 ID，供生成、查询和维护复用。</summary>
    public static void RequireProjectSingleCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool allowListPage=false)
        =>RequireProjectSingleCandidate(catalog,table,page,allowListPage,PageJoinedConditionFields(catalog,table,page));

    internal static void RequireProjectSingleCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool allowListPage,IReadOnlySet<string> joinedFields)
    {
        var condition=FixedConditionPlan.Compile(page.WhereSql,ConditionColumns(catalog,table,allowLogical:false)
            .Select(column=>column.ColumnName));
        if(!IsProjectSinglePage(table,page,condition,allowListPage))
            throw new NotSupportedException("全局单值候选必须使用实际发布的项目条件。");
        RequirePublishedSinglePage(catalog,table,page);
        RequireTarget(catalog,table,page,true,allowAccount:true,allowStoredProject:true,joinedFields:joinedFields);
    }

    /// <summary>单值固定页的常量联接、原账号范围及真实项目列使用已发布的同一计划。</summary>
    public static void RequireJoinedSingleCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
        =>RequireJoinedSingleCandidate(catalog,table,page,PageJoinedConditionFields(catalog,table,page));

    internal static void RequireJoinedSingleCandidate(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlySet<string> joinedFields)
    {
        if(joinedFields.Count==0)throw new NotSupportedException("固定单值字典缺少已发布的联接条件。");
        RequireTarget(catalog,table,page,true,allowAccount:true,allowLogical:true,allowSelfTree:true,joinedFields:joinedFields);
    }

    /// <summary>项目范围必须来自本目录的实际表、页面和发布后台。</summary>
    private static void RequirePublishedSinglePage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        if(!ReferenceEquals(catalog.ConfigTables.SingleOrDefault(item=>item.Id==table.Id),table)||
            !ReferenceEquals(catalog.ConfigPages.SingleOrDefault(item=>item.Id==page.Id),page)||
            !catalog.YzAdminTypes.Any(admin=>admin.Id==page.YzAdminTypeId&&admin.YzProjectId==catalog.YzProjectId))
            throw new NotSupportedException("全局单值候选必须使用当前目录实际发布的页面和后台。");
    }

    /// <summary>原单选的项目与父级等值只在 type=1 发布页识别，字段有效性由单值父级证明核对。</summary>
    public static bool IsSingleProjectParentPage(PageMetadata page,FixedConditionPlan condition)=>
        page.Extra.GetValueOrDefault("type").ToString()=="1"&&!HasExactMatch(page)&&
        GlobalMultipleRelationTarget.UsesProjectAndParent(condition);

    /// <summary>原下拉业务页显式限定当前项目和物理父级时，复用单值候选的范围证明。</summary>
    public static bool IsProjectListParentPage(TableMetadata table,PageMetadata page,FixedConditionPlan condition)=>
        CanPublishProjectSinglePage(table,page,allowListPage:true)&&IsBusinessPage(page)&&
        GlobalMultipleRelationTarget.UsesProjectAndParent(condition);

    /// <summary>仅对业务字典页解析项目和父级组合，既有单选和精确页保持原分派。</summary>
    public static bool IsProjectListParentPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>
        Declared(table)&&IsBusinessPage(page)&&IsProjectListParentPage(table,page,
            FixedConditionPlan.Compile(page.WhereSql,ConditionColumns(catalog,table,allowLogical:true).Select(column=>column.ColumnName)));

    /// <summary>全局业务字典可只按实际父级及固定值限定；项目限制仅在发布页显式声明时执行。</summary>
    public static bool IsListParentPage(TableMetadata table,PageMetadata page,FixedConditionPlan condition,
        IReadOnlyList<ColumnMetadata> columns)=>
        (IsProjectListParentPage(table,page,condition)||
            CanPublishProjectSinglePage(table,page,allowListPage:true)&&IsBusinessPage(page)&&
                (UsesOnlyParentVariables(condition)||GlobalMultipleRelationTarget.UsesAccountAndParent(condition)))&&
        !condition.Fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(table,columns,field)||
            CascadeTreeStorageColumns.IsLogicalNameField(table,columns,field))&&
        !HasCheckboxOnlyParentField(condition,columns);

    /// <summary>识别原下拉可执行的物理父范围，实际键与发布后台继续由 SingleParent 验证。</summary>
    public static bool IsListParentPage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        if(!Declared(table)||!IsBusinessPage(page))return false;
        var columns=ConditionColumns(catalog,table,allowLogical:true);
        var condition=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        return MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,table,page) is not null||
            IsListParentPage(table,page,condition,columns);
    }

    /// <summary>复选专用物理字段仍有独立门禁；精确发布页可进一步证明逻辑 INT 层位。</summary>
    private static bool HasCheckboxOnlyParentField(FixedConditionPlan condition,IReadOnlyList<ColumnMetadata> columns,
        TableMetadata? exactProjectTable=null)=>
        condition.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
            MultiTargetParentScope.IsParameter(value.Text)))
            .Select(term=>columns.Single(column=>column.ColumnName==term.Field))
            .Any(column=>MultiTargetParentScope.IsCheckboxOnlyParentField(column)&&
                !(exactProjectTable is not null&&column.LogicalType=="int32"&&
                    CrossTableStorageColumns.IsLogicalPathField(exactProjectTable,columns,column.ColumnName)));

    private static bool IsBusinessPage(PageMetadata page)=>page.Extra.GetValueOrDefault("type").ToString() is "" or "0";

    internal static MultiTargetParentScope? SingleParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        IReadOnlySet<string> joinedFields)
        =>SingleParent(catalog,table,page,allowLogical:true,allowSelectionParentOnly:true,joinedFields:joinedFields);

    private static MultiTargetParentScope? SingleParent(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool allowLogical,bool allowExactSingle=false,bool allowSelectionParentOnly=false,IReadOnlySet<string>? joinedFields=null)
    {
        // 冗余目标只接受原单选或明确配置物理父键的业务字典页。
        var selectionPage=allowSelectionParentOnly&&page.Extra.GetValueOrDefault("type").ToString()=="1";
        if(!Declared(table)||table.IsRongyu!=0&&!(table.IsRongyu==1&&allowSelectionParentOnly&&
            (selectionPage||IsBusinessPage(page))))return null;
        // 普通冗余业务页仅在实际 List 引用时进入单值候选证明，其他父范围由业务入口处理。
        if(table.IsRongyu==1&&!selectionPage&&!GlobalSingleRelationTarget.HasExplicitListReference(catalog,table,page))
            return null;
        var columns=ConditionColumns(catalog,table,allowLogical:true);
        var condition=FixedConditionPlan.Compile(page.WhereSql,columns.Select(column=>column.ColumnName));
        var listParent=allowSelectionParentOnly&&IsListParentPage(table,page,condition,columns);
        var storedSelection=table.IsRongyu==1&&(selectionPage||listParent);
        if(!condition.Variables.Any(MultiTargetParentScope.IsParameter))return null;
        // 当前项目约束字典自身，节点及祖先仍按实际发布的树范围校验。
        if(allowSelectionParentOnly&&MultiTargetParentScope.CompileProjectBoundGlobalSelfTreePage(catalog,table,page) is {} treeParent)
        {
            RequirePublishedSinglePage(catalog,table,page);
            RequireTarget(catalog,table,page,true,allowAccount:true,allowMultiParent:true,allowStoredProject:true,
                publishedPhysicalParent:treeParent);
            return treeParent;
        }
        if(table.IsRongyu!=0&&!storedSelection)return null;
        // 仅显式绑定项目的精确发布页可在此接收已声明的逻辑 INT 层位。
        var exactProject=allowExactSingle&&table.IsRongyu==0&&HasExactPageProjectScope(catalog,table,page);
        if(HasCheckboxOnlyParentField(condition,columns,exactProject?table:null))return null;
        var cross=condition.Fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(table,columns,field));
        var tree=condition.Fields.Any(field=>CascadeTreeStorageColumns.IsLogicalNameField(table,columns,field));
        // 原单选使用自己的发布证明。普通多值页仍由多值入口限定项目和物理父键。
        var fixedParentPage=allowSelectionParentOnly&&!cross&&!tree&&
            (IsSingleProjectParentPage(page,condition)||listParent);
        var exactMulti=allowExactSingle&&DeclaresExactMulti(table,page);
        var projectMultiParent=GlobalMultipleRelationTarget.IsProjectParentPage(table,page,condition,
            checkbox:page.Extra.GetValueOrDefault("type").ToString()!="2",allowExact:exactMulti);
        if(!fixedParentPage&&projectMultiParent&&!exactMulti)return null;
        // 单值控件可只按实际父级限定；其余角色保留原账号或逻辑证明。
        var selectionParentOnly=allowSelectionParentOnly&&!cross&&!tree&&(SelectionParentOnly(page,condition)||fixedParentPage);
        if(cross||tree)
        {
            if(!allowLogical||storedSelection)return null;
        }
        else if(!selectionParentOnly&&!(allowExactSingle&&DeclaresExactMulti(table,page))&&
            !condition.Variables.Any(AccountConditionVariables.IsSupported))return null;
        // 实际发布的冗余单值候选可以用多个物理父键约束同一父记录。
        var parent=storedSelection
            ?MultiTargetParentScope.CompileStoredGlobalPage(catalog,table,condition,checkbox:false)
            :MultiTargetParentScope.CompileGlobalPage(catalog,table,condition);
        if(parent is null||parent.Logical&&(!allowLogical||page.Extra.GetValueOrDefault("type").ToString()=="2"&&!allowExactSingle))return null;
        if(listParent||storedSelection&&parent.AdditionalTargets.Count>0)RequirePublishedSinglePage(catalog,table,page);
        // 字典行的认证项目与父级独立验证。逻辑父仍须由实际发布的级联层位证明。
        RequireTarget(catalog,table,page,true,allowAccount:true,allowLogical:cross||tree,allowMultiParent:true,
            allowSelfTree:tree,allowExactSingle:allowExactSingle,allowStoredProject:exactProject,allowStoredSingleParent:storedSelection,
            allowPhysicalMultiParent:fixedParentPage||exactMulti&&projectMultiParent,publishedPhysicalParent:storedSelection?parent:null,
            joinedFields:joinedFields??(allowLogical?PageJoinedConditionFields(catalog,table,page):null));
        return parent;
    }

    /// <summary>原单选允许物理父参数是唯一变量，其他账号或逻辑范围继续按各自合同证明。</summary>
    private static bool SelectionParentOnly(PageMetadata page,FixedConditionPlan condition)=>
        page.Extra.GetValueOrDefault("type").ToString()=="1"&&UsesOnlyParentVariables(condition);

    /// <summary>静态父页的动态条件只能是发布时已证明的父参数。</summary>
    public static bool UsesOnlyParentVariables(FixedConditionPlan condition)=>
        condition.Variables.Count>0&&condition.Variables.All(MultiTargetParentScope.IsParameter);

    /// <summary>只按明确用途开放R0，逻辑成员须在实际级联计划中进一步证明。</summary>
    private static void RequireTarget(MetadataCatalog catalog,TableMetadata table,PageMetadata page,bool allowR0,bool allowAccount=false,bool allowLogical=false,bool allowMultiParent=false,bool allowSelfTree=false,bool allowExactSingle=false,bool allowStoredProject=false,bool allowStoredSingleParent=false,bool allowPhysicalMultiParent=false,bool checkboxParent=false,MultiTargetParentScope? publishedPhysicalParent=null,IReadOnlySet<string>? joinedFields=null)
    {
        if(!Declared(table)||(table.IsRongyu!=1&&!(allowR0&&table.IsRongyu==0))||table.IsView!=0||table.IsFunctionTable!=0)throw new NotSupportedException("全局跨表目标要求显式声明的普通R0或R1实体。");
        if(table.IsRongyu==0)GlobalDerivedRelationSource.RequireTable(catalog,table);
        if(table.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||page.ConfigTableId!=table.Id)throw new InvalidOperationException("全局跨表表及页面必须明确发布在当前模型中。");
        var columns=publishedPhysicalParent?.StoredCrossInt32Key is not null ? RelationStorageColumns.ForTable(catalog,table) :
            ConditionColumns(catalog,table,allowLogical);
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var allowed=columns.Where(column=>storage.IsPhysical(column)&&column.IsVirtualColumn==0||
            LogicalConditionField(table,columns,column,allowLogical,allowSelfTree)||joinedFields?.Contains(column.ColumnName)==true).Select(column=>column.ColumnName);
        var condition=FixedConditionPlan.Compile(page.WhereSql,allowed);
        // 只有显式通过父范围证明的用途才解析父参数，同时保留原账号和逻辑字段校验。
        var projectParentScope=allowPhysicalMultiParent&&(GlobalMultipleRelationTarget.IsProjectParentPage(table,page,condition,
            checkbox:page.Extra.GetValueOrDefault("type").ToString()!="2",allowExact:allowExactSingle)||
            (!checkboxParent||allowStoredSingleParent)&&(IsSingleProjectParentPage(page,condition)||
                IsProjectListParentPage(table,page,condition))||
            allowStoredSingleParent&&GlobalMultipleRelationTarget.IsStoredProjectParentPage(table,page,condition,checkboxParent,allowExactSingle));
        var multiParent=publishedPhysicalParent??(allowMultiParent&&((table.IsRongyu==0||allowStoredSingleParent)&&
            (condition.Variables.Any(AccountConditionVariables.IsSupported)||allowExactSingle&&DeclaresExactMulti(table,page)||
                SelectionParentOnly(page,condition)||projectParentScope||allowPhysicalMultiParent&&UsesOnlyParentVariables(condition))||
            condition.Fields.Any(field=>CrossTableStorageColumns.IsLogicalPathField(table,columns,field)||
                allowSelfTree&&CascadeTreeStorageColumns.IsLogicalNameField(table,columns,field)))
            ?MultiTargetParentScope.CompileGlobalPage(catalog,table,condition,checkbox:checkboxParent):null);
        foreach(var term in condition.Terms.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)))
        {
            if((multiParent?.Target.ColumnName==term.Field||multiParent?.AdditionalTargets.Any(scope=>scope.Target.ColumnName==term.Field)==true)&&
                term.Values.Count==1&&
                MultiTargetParentScope.IsParameter(term.Values[0].Text))continue;
            if((allowStoredProject||projectParentScope&&multiParent is {Logical:false}&&
                multiParent.AdditionalTargets.All(parent=>!parent.Logical))&&GlobalMultipleRelationTarget.IsProjectScope(term))
            {
                var project=columns.Single(item=>item.ColumnName==term.Field);
                if(project.LogicalType is not ("int64" or "string")||!GlobalPhysicalRelationValue.IsScalar(storage,table,project))
                    throw new NotSupportedException("全局字典的项目条件必须使用真实物理项目ID。");
                continue;
            }
            if(!allowAccount||term.Field=="yz_project_id"||term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||
                !AccountConditionVariables.IsPageField(term.Values[0].Text,term.Field))
                throw new NotSupportedException("全局跨表目标只允许已发布的固定条件或明确账号等值。");
            var column=columns.Single(item=>item.ColumnName==term.Field);
            if(column.LogicalType is not ("int32" or "int64" or "string")||
                LogicalConditionField(table,columns,column,allowLogical,allowSelfTree)||!GlobalPhysicalRelationValue.IsScalar(storage,table,column))
                throw new NotSupportedException("全局跨表账号条件要求真实非凭据的业务归属列。");
        }
        if(!allowExactSingle&&page.Extra.TryGetValue("exactDataManageMatchField",out var exact)&&!string.IsNullOrWhiteSpace(exact.ToString()))throw new NotSupportedException("全局跨表目标的精确管理范围尚未接线。");
    }
    /// <summary>原跨表名称保持物理字符串或已证明R1缓存；R0实时名称由独立单值或多值用途入口分别证明。</summary>
    public static void RequireName(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata name)=>RequirePublishedName(catalog,table,page,name,false);
    /// <summary>仅供单值候选证明R0逻辑名称，跨表原入口不会因此放开。</summary>
    public static void RequireSingleName(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata name)=>RequirePublishedName(catalog,table,page,name,true);
    /// <summary>跨表层名称可来自已发布的业务标量，路径和级联缓存使用统一文本。</summary>
    public static void RequireCrossTableName(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata name,
        bool allowAccount=false,bool projectBoundLevel=false)
    {
        var project=projectBoundLevel&&IsProjectSinglePage(catalog,table,page,allowListPage:true);
        if(project)RequirePublishedCrossLevel(catalog,table,page,name);
        RequirePublishedName(catalog,table,page,name,true,allowAccount,allowTyped:true,
            joinedFields:GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page),
            allowStoredProject:project,allowPrimaryLabel:true);
    }

    /// <summary>显式项目层必须是本目录实际发布且开放本层名称的字典。</summary>
    private static void RequirePublishedCrossLevel(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata name)
    {
        RequirePublishedSinglePage(catalog,table,page);
        if(!ExposesCascadeLabel(catalog,page,name))
            throw new NotSupportedException("全局跨表项目层必须开放本层字典名称。");
    }

    /// <summary>自树选项和缓存使用同一已发布的名称，按统一文本格式展示业务标量。</summary>
    public static void RequireSelfTreeName(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata name)
    {
        var stored=GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page);
        var usesStoredLabel=GlobalPhysicalRelationValue.IsPublishedStoredCache(catalog,MetadataStoragePolicy.ForTable(catalog,table),table,name);
        // 普通名称也可按账号限定，前提是实际字典页开放了该名称。
        var exposesName=ExposesCascadeLabel(catalog,page,name);
        RequirePublishedName(catalog,table,page,name,true,allowAccount:stored.Count>0||usesStoredLabel||exposesName,
            allowTyped:true,joinedFields:stored,allowStoredProject:exposesName&&IsProjectSinglePage(catalog,table,page,allowListPage:true),
            allowPrimaryLabel:true);
    }

    /// <summary>实时自树候选的名称与固定级联范围均来自实际发布页。</summary>
    public static void RequireScopedSelfTreeName(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata name)
        =>RequirePublishedName(catalog,table,page,name,true,allowAccount:true,allowLogical:true,allowTyped:true,allowSelfTree:true,
            joinedFields:PageJoinedConditionFields(catalog,table,page),
            allowStoredProject:IsProjectSinglePage(catalog,table,page,allowListPage:true)&&ExposesCascadeLabel(catalog,page,name),
            allowPrimaryLabel:true);

    /// <summary>级联字典的真实主键由业务页提供，普通名称仍按页面显式字段证明。</summary>
    private static bool ExposesCascadeLabel(MetadataCatalog catalog, PageMetadata page, ColumnMetadata name) =>
        name.ConfigTableId == page.ConfigTableId && name.ColumnName == "id" && name.LogicalType == "int64" ||
        catalog.ConfigPageColumns.Any(field => field.ConfigPageId == page.Id && field.ConfigColumnId == name.Id &&
            (field.IsVisibleInGrid() || field.IsVisibleInEdit()));

    /// <summary>名称资格与页条件共用原完整证明，存储模式资格由调用用途限定。</summary>
    private static void RequirePublishedName(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata name,bool allowR0,
        bool allowAccount=false,bool allowLogical=false,bool allowTyped=false,bool allowSelfTree=false,IReadOnlySet<string>? joinedFields=null,
        bool allowStoredProject=false,bool allowPrimaryLabel=false)
    {
        RequireTarget(catalog,table,page,allowR0,allowAccount,allowLogical,allowSelfTree:allowSelfTree,joinedFields:joinedFields,
            allowStoredProject:allowStoredProject);
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var typedLabel=allowTyped&&MultiValueLabel.IsTyped(name.LogicalType)&&
            (name.ColumnName!="id"||allowPrimaryLabel&&name.LogicalType=="int64");
        if(name.LogicalType!="string"&&!typedLabel)
            throw new NotSupportedException("全局目标名称的类型超出当前用途。");
        if(GlobalPhysicalRelationValue.IsScalar(storage,table,name))return;
        if(!GlobalPhysicalRelationValue.IsPublishedScalar(catalog,storage,table,name,page))throw new NotSupportedException("全局跨表名称缺少完整物理或受管缓存证明。");
        var declared=ConditionColumns(catalog,table,allowLogical);
        var columns=declared.ToDictionary(column=>column.ColumnName,StringComparer.Ordinal);
        if(FixedConditionPlan.Compile(page.WhereSql,columns.Keys).Fields.Any(field=>
            !GlobalPhysicalRelationValue.IsScalar(storage,table,columns[field])&&
            !LogicalConditionField(table,declared,columns[field],allowLogical,allowSelfTree)&&joinedFields?.Contains(field)!=true))
            throw new NotSupportedException("全局名称候选条件需要物理标量或已证明的级联和单值联接。");
    }

    private static IReadOnlyList<ColumnMetadata> ConditionColumns(MetadataCatalog catalog,TableMetadata table,bool allowLogical)
    {
        var columns=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id).ToArray();
        return allowLogical&&table.IsRongyu==0?RelationStorageColumns.Expand(table,columns):columns;
    }

    /// <summary>逻辑条件只来自非冗余固定控件，凭据、虚拟字段和物理账号上下文仍分别处理。</summary>
    private static bool LogicalConditionField(TableMetadata table,IReadOnlyList<ColumnMetadata> columns,ColumnMetadata field,bool allowLogical,bool allowSelfTree)=>
        allowLogical&&field.IsVirtualColumn==0&&!ExactDataManageValues.IsSensitiveField(field.ColumnName)&&
        (CrossTableStorageColumns.IsLogicalPathField(table,columns,field.ColumnName)||
            allowSelfTree&&CascadeTreeStorageColumns.IsLogicalNameField(table,columns,field.ColumnName));

}
