using Metarill.Core.Metadata;

namespace Metarill.Data.Queries;

/// <summary>已发布物理条件及其触发字段，供候选、联接及缓存传播共用。</summary>
internal sealed record MySqlPublishedRelationCondition(string Definition,IReadOnlyList<string> Fields,
    [property:System.Text.Json.Serialization.JsonIgnore] FixedConditionSqlPlan Plan)
{
    /// <summary>只接受普通数据库复选在表级实际声明的固定目标页。</summary>
    internal static PageMetadata RequireProjectCheckboxPage(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,
        TableMetadata target,string pageId)
    {
        var definition=DatabaseCheckboxDefinition.Parse(relation.ControlDetail);
        var linkedPage=relation.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        var declared=definition.PageId.Length>0?definition.PageId:linkedPage;
        var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==pageId&&item.ConfigTableId==target.Id);
        if(relation.ControlKind!="MultiCheckBoxDatabase"||relation.ConfigTableId!=source.Id||
            source.IsRongyu!=1||GlobalCrossTableTarget.Declared(source)||GlobalCrossTableTarget.Declared(target)||
            declared!=pageId||linkedPage.Length>0&&linkedPage!=pageId||
            definition.TableId.Length>0&&definition.TableId!=target.Id||definition.Table.Length>0&&definition.Table!=target.TableName||
            relation.LinkConfigTableId.Length>0&&relation.LinkConfigTableId!=target.Id||page is null||
            page.YzProjectId!=catalog.YzProjectId||target.YzProjectId!=catalog.YzProjectId||source.YzProjectId!=catalog.YzProjectId)
            throw new InvalidOperationException("复选物理缓存的目标页与发布关系不一致。");
        return page;
    }

    /// <summary>固定目标页核对各显示字段及真实来源条件，页级名称须有发布声明。</summary>
    internal static PageMetadata RequireSharedCheckboxCachePage(MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,
        TableMetadata target,ColumnMetadata value,string pageId,string? sourceParentId=null)
    {
        var baseline=DatabaseCheckboxDefinition.Parse(relation.ControlDetail);
        var global=GlobalCrossTableTarget.Declared(target)
            ?GlobalMultipleRelationTarget.RequireCached(catalog,source,relation,target):null;
        var page=sourceParentId is null?global?.Page??RequireProjectCheckboxPage(catalog,source,relation,target,pageId):
            RequireProjectCheckboxParent(catalog,source,relation,target,pageId,sourceParentId).Page;
        var original=global?.Name??RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id))
            .Single(column=>column.ColumnName.Equals(baseline.NameField,StringComparison.OrdinalIgnoreCase));
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var exactNonRedundant=global is {UsesNonRedundantExactCheckboxPage:true};
        var globalScalarNames=global is {AllowsCheckboxScalarNameOverrides:true};
        var globalConditions=global is null?null:baseline.AdditionalStoredGlobalConditions(catalog,target,page);
        var nonRedundantPublishedScope=target.IsRongyu==0&&(globalScalarNames||globalConditions is not null);
        // 固定页的联接条件已由实际字典页证明，可参与控件条件覆盖核对。
        var projectJoins=global is null?ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,target,page):null;
        var fields=storage.PhysicalColumns.Select(column=>column.ColumnName)
            .Concat(exactNonRedundant||nonRedundantPublishedScope?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,target,page):[])
            .Concat(projectJoins is null?[]:projectJoins)
            .ToArray();
        var storedAccount=global is {UsesStoredAccountPage:true,UsesStoredExactCheckboxPage:false}&&sourceParentId is null;
        var storedStatic=exactNonRedundant||nonRedundantPublishedScope||global is {UsesProjectPage:true} or {UsesStoredPhysicalParentPage:true}||
            global is {UsesStoredExactCheckboxPage:true}&&(global.UsesStoredAccountPage||global.UsesStoredStaticPage)||
            GlobalCrossTableTarget.Declared(source)&&global is {UsesStoredStaticPage:true} or {UsesNonRedundantAccountPage:true};
        var staticCondition=storedStatic?FixedConditionPlan.Compile(page.WhereSql,fields):null;
        // 维护沿同一发布字典核对范围，比较类型使用该目标列的元数据。
        IReadOnlyDictionary<string,string>? conditionTypes=null;
        IReadOnlyDictionary<string,string> ConditionTypes()=>conditionTypes??=
            RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id))
                .Where(column=>fields.Contains(column.ColumnName,StringComparer.OrdinalIgnoreCase))
                .ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.OrdinalIgnoreCase);
        bool SameConditions(string? first,string? second)=>
            first==second||FixedConditionSqlPlan.HaveEquivalentConditions(first,second,ConditionTypes(),page.WhereSql);
        bool CoveredByPublished(DatabaseCheckboxDefinition definition)=>
            staticCondition is not null&&(definition.IsCoveredByStaticPage(staticCondition,fields)||
                SameConditions(definition.WhereSql,null));
        var projectFixedScope=global is null&&MySqlNonRedundantReadCompiler.IsProjectFixedMultiPage(catalog,target,page,checkboxAccount:true);
        // 固定项目内字典允许相同范围的两份显示副本。候选和回填继续核对每列的真实类型。
        var projectJoinedScope=projectFixedScope&&projectJoins?.Count>0;
        bool ProjectScalarLabel(ColumnMetadata label)=>global is null&&Metarill.Core.Contracts.MultiValueLabel.IsTyped(label.LogicalType)&&
            ProjectScopedSingleRelationTarget.PublishesStoredLabel(catalog,target,page,label)||
            (projectJoinedScope||projectFixedScope&&target.IsRongyu==1)&&
            (MultiNameStorageColumns.IsPhysicalScalarLabel(source,relation,target,label,storage)||
                MultiNameStorageColumns.IsDerivedScalarLabel(target,label,storage));
        // 普通项目的字典页可以通过可见级联控件发布没有独立映射的名称。
        bool PublishedCrossName(ColumnMetadata label)=>global is null
            ?label.LogicalType=="string"&&label.ColumnName.EndsWith("_name",StringComparison.Ordinal)&&
                CrossTableStorageColumns.PublishesPageField(catalog,target,page,label.ColumnName)
            :GlobalCrossTableTarget.PublishedLogicalCrossName(catalog,target,page,label.ColumnName)?.Id==label.Id;
        bool PublishedLabel(ColumnMetadata label)=>exactNonRedundant||nonRedundantPublishedScope
            ?GlobalMultipleRelationTarget.IsPublishedCheckboxLabel(catalog,target,label,page,allowTyped:globalScalarNames)
            :ProjectScalarLabel(label)||globalScalarNames&&GlobalMultipleRelationTarget.IsPublishedStoredCheckboxScalar(catalog,target,label,page)||
                label.LogicalType=="string"&&(GlobalPhysicalRelationValue.IsScalar(storage,target,label)||
                MultiNameStorageColumns.IsDerivedCheckboxText(target,storage,label)||PublishedCrossName(label));
        var baselineExtra=projectFixedScope?baseline.AdditionalProjectConditions(page.WhereSql,fields):"";
        var ordinaryForm=global is null?baseline.AdditionalPhysicalFormConditions(catalog,target,page):null;
        // 自树固定字典的显示名由下方发布字段证明；角色值只参与请求，不参与名称维护。
        var exactTree=sourceParentId is not null&&
            MultiTargetParentScope.CompileProjectSelfTreeMultiPage(catalog,target,page) is not null;
        var exactPhysical=global is {UsesStoredPhysicalParentPage:true} or {UsesStoredExactCheckboxPage:true}&&
            storage.IsPhysical(original)&&storage.IsPhysical(value);
        if(relation.ControlKind!="MultiCheckBoxDatabase"||page.Id!=pageId||
            !storedAccount&&!projectFixedScope&&ordinaryForm is null&&globalConditions is null&&
                (staticCondition is null?!string.IsNullOrWhiteSpace(baseline.WhereSql):!CoveredByPublished(baseline))||
            page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString().Length>0&&!exactPhysical&&!exactNonRedundant&&!exactTree||
            !MultiNameStorageColumns.IsPrimaryKeyLabel(storage,original)&&!PublishedLabel(original)||!PublishedLabel(value))
            throw new InvalidOperationException("复选名称副本必须使用固定目标页已证明的显示字段。");
        if(sourceParentId is null&&(!storage.IsPhysical(original)||!storage.IsPhysical(value)))
        {
            // 没有逻辑或账号范围时，必须证明页条件只由物理常量与普通项目归属组成。
            var scoped=MySqlNonRedundantReadCompiler.MultiTargetLogicalPage(catalog,target,relation);
            if(scoped is null)_=Compile(catalog,target,page,projectParent:global is null);
            else if(scoped.Id!=page.Id)throw new InvalidOperationException("复选名称与实际目标页范围不一致。");
        }
        if(value.Id==original.Id&&ordinaryForm is null&&globalConditions is null&&!ProjectScalarLabel(value)&&!globalScalarNames)return page;
        var sourcePages=catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id&&page.YzProjectId==catalog.YzProjectId)
            .ToDictionary(page=>page.Id,StringComparer.Ordinal);
        var overrides=catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId==relation.Id&&sourcePages.ContainsKey(field.ConfigPageId)&&
                field.Extra.GetValueOrDefault("controlKind").ToString() is "" or "MultiCheckBoxDatabase")
            .Select(field=>(SourcePage:sourcePages[field.ConfigPageId],
                Definition:baseline.WithPageOverride(field.Extra.GetValueOrDefault("controlDetail").ToString()))).ToArray();

        // 全局精确自树的备用页只承担请求权限，维护用表级页重证同父范围和同一物理名称。
        bool SharesGlobalTreePage(PageMetadata sourcePage)
        {
            if(!GlobalCrossTableTarget.HasExactPageProjectScope(catalog,target,page)||
                GlobalCrossTableTarget.Declared(source)||value.Id!=original.Id||!storage.IsPhysical(value)||
                MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,target,page,checkbox:true,allowExact:true) is null)
                return false;
            var alternate=GlobalMultipleRelationTarget.RequireCachedSelectionPage(catalog,source,relation,target,sourcePage);
            return alternate.Name.Id==original.Id&&alternate.Page.YzAdminTypeId==page.YzAdminTypeId&&
                alternate.Page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString()==
                    page.Extra.GetValueOrDefault("exactDataManageMatchField").ToString()&&
                FixedConditionSqlPlan.HaveEquivalentConditions(page.WhereSql,alternate.Page.WhereSql,ConditionTypes(),null)&&
                MultiTargetParentScope.CompileProjectBoundGlobalSelfTreeMultiPage(catalog,target,alternate.Page,checkbox:true,allowExact:true) is not null;
        }

        bool SameRange(PageMetadata sourcePage,DatabaseCheckboxDefinition definition)=>
            (globalConditions is not null?SameConditions(globalConditions,definition.AdditionalStoredGlobalConditions(catalog,target,page)):
                storedAccount?SameConditions(baseline.WhereSql,definition.WhereSql):
                staticCondition is not null?CoveredByPublished(definition):
                projectFixedScope?SameConditions(baselineExtra,definition.AdditionalProjectConditions(page.WhereSql,fields)):
                ordinaryForm is not null?SameConditions(ordinaryForm,definition.AdditionalPhysicalFormConditions(catalog,target,page)):
                string.IsNullOrWhiteSpace(definition.WhereSql))&&
            (definition.TableId.Length==0||definition.TableId==target.Id)&&
            (definition.Table.Length==0||definition.Table==target.TableName)&&
            (definition.PageId.Length==0||definition.PageId==pageId||SharesGlobalTreePage(sourcePage));
        if((ordinaryForm is not null||globalConditions is not null||projectJoinedScope||globalScalarNames||
                ProjectScalarLabel(original)||ProjectScalarLabel(value))&&
            overrides.Any(item=>!SameRange(item.SourcePage,item.Definition)))
            throw new InvalidOperationException("复选名称副本各来源页须使用同一附加条件。");
        if(value.Id==original.Id)return page;
        if((!CheckboxLabelPublished(catalog,pageId,value.Id)&&!PublishedCrossName(value))||
            !overrides.Any(item=>item.Definition.NameField.Equals(value.ColumnName,StringComparison.OrdinalIgnoreCase)&&
                SameRange(item.SourcePage,item.Definition)))
            throw new InvalidOperationException("复选名称副本缺少已发布的来源覆盖或目标显示字段。");
        return page;
    }

    /// <summary>页级名称只能读取目标页已发布的表格或详情字段。</summary>
    internal static bool CheckboxLabelPublished(MetadataCatalog catalog,string pageId,string columnId)=>
        catalog.ConfigPageColumns.Any(field=>field.ConfigPageId==pageId&&field.ConfigColumnId==columnId&&
            (PublishedFlag(field,"isInGrid",field.IsShow)||PublishedFlag(field,"isInEdit",field.IsEdit)));

    /// <summary>读取与生成模板一致的原表格和详情发布标记。</summary>
    private static bool PublishedFlag(PageColumnMetadata field,string key,int fallback)=>
        field.Extra.TryGetValue(key,out var value)
            ? value.ValueKind==System.Text.Json.JsonValueKind.True||value.ToString()=="1"
            : fallback==1;

    /// <summary>按发布页重证来源行使用的物理父键，避免维护和改名只按目标 ID 读取。</summary>
    internal static (PageMetadata Page,MultiTargetParentScope TargetParent,MultiSourceParent SourceParent) RequireProjectCheckboxParent(
        MetadataCatalog catalog,TableMetadata source,ColumnMetadata relation,TableMetadata target,string pageId,string sourceParentId)
    {
        var page=RequireProjectCheckboxPage(catalog,source,relation,target,pageId);
        var fields=MetadataStoragePolicy.ForTable(catalog,target).PhysicalColumns;
        var syntax=FixedConditionPlan.Compile(page.WhereSql,fields.Select(column=>column.ColumnName)
            .Concat(ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,target,page)));
        var projectStoredScope=MySqlNonRedundantReadCompiler.IsProjectFixedMultiPage(catalog,target,page,checkboxAccount:true);
        var parent=MySqlNonRedundantReadCompiler.ProjectStoredInt32Parent(catalog,target,page,syntax)??
            MultiTargetParentScope.CompileProjectSelfTreeMultiPage(catalog,target,page)??
            (projectStoredScope
                ?MultiTargetParentScope.CompileCheckboxPage(catalog,target,syntax,allowGlobalParent:true,allowStoredPhysicalParents:true)
                :MultiTargetParentScope.CompileProjectCheckboxPhysicalPage(catalog,target,page));
        var projectGlobalParent=projectStoredScope&&parent is {Global:true,Logical:false};
        if(parent is null||parent.Global&&!projectGlobalParent||parent.Logical||syntax.Variables.Any(variable=>
            !MultiTargetParentScope.IsParameter(variable)&&!variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase))&&
            !projectStoredScope)
            throw new InvalidOperationException("复选多名称要求实际普通物理目标父键。");
        // 重证所有来源页的完整物理父键集合，维护不能把复合范围降成第一个外键。
        var sourceKey=parent.CheckboxSource(catalog,source,relation,allowProjectPhysicalColumns:true);
        if(sourceKey.Column.Id!=sourceParentId||sourceKey.LogicalPages.Count>0)
            throw new InvalidOperationException("复选多名称要求所有来源页使用同一物理父键。");
        if(projectGlobalParent&&parent is {SelfTreeBusinessParent:false})
        {
            // 运行维护宿主重证目标与所有参与的来源范围仍指向同一个实际父页。
            _=MySqlNonRedundantReadCompiler.PublishedMultiGlobalParent(catalog,target.Id,page.Id);
            MySqlNonRedundantReadCompiler.RequireCompoundGlobalSourceParent(catalog,target.Id,page.Id,sourceKey);
        }
        return (page,parent,sourceKey);
    }

    /// <summary>只从真实目标表解析类型；调用方已证明页面和目标同属发布目录。</summary>
    internal static MySqlPublishedRelationCondition? Compile(MetadataCatalog catalog,TableMetadata table,PageMetadata page,
        bool allowAccount=false,bool projectParent=false,bool storedProject=false,bool allowStoredConditionCaches=false)
    {
        if(string.IsNullOrWhiteSpace(page.WhereSql))return null;
        var storage=MetadataStoragePolicy.ForTable(catalog,table);
        var physical=catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id&&GlobalPhysicalRelationValue.IsScalar(storage,table,column))
            .ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.OrdinalIgnoreCase);
        if(allowStoredConditionCaches)
            foreach(var field in GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page))
                physical.Add(field,storage.PhysicalColumns.Single(column=>column.ColumnName==field).LogicalType);
        // 普通父的项目已绑定在联接范围中，固定条件只登记需独立重算的真实业务字段。
        var definition=projectParent?GlobalSingleRelationTarget.ProjectParentConstants(page,physical.Keys):page.WhereSql;
        if(definition.Length==0)return null;
        var syntax=FixedConditionPlan.Compile(definition,physical.Keys);
        if(storedProject)
        {
            // 项目等值已在 MySQL 范围内绑定，剩余门店和常量保持原类型及绑定时机。
            definition=string.Join(" AND ",syntax.Terms.Where(term=>!GlobalMultipleRelationTarget.IsProjectScope(term))
                .Select(term=>term.ToDefinition()));
            syntax=FixedConditionPlan.Compile(definition,physical.Keys);
            if(syntax.Terms.Count==0)return null;
        }
        if(!allowAccount&&syntax.Variables.Count!=0)throw new NotSupportedException("全局候选只支持已发布的物理常量条件。");
        return new(definition,Array.AsReadOnly(syntax.Fields.ToArray()),FixedConditionSqlPlan.Compile(syntax,physical));
    }
}
