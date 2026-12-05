using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using System.Text.Json;

namespace Metarill.Generation;

internal sealed record NonRedundantSelectionModel(TableModel Target,PageModel TargetPage,ColumnModel Name,
    SelectionControlDefinition Definition,RelationConditionModel? ImportCondition,ColumnModel? DisplayOverride);

/// <summary>单值选择页的固定目标、名称和候选范围证明；不解释客户端SQL或改变原弹层。</summary>
internal static class NonRedundantSelectionCompilation
{
    /// <summary>标量标签需要随原单选分页发送精确文本。整数已有原字段回执。</summary>
    internal static bool RequiresScalarReceipt(ColumnModel name)=>
        DerivedRelationNamesCompilation.IsTypedLabel(name)&&name.Source.LogicalType is not ("int32" or "int64");

    /// <summary>只为实际详情中用到的本页显示字段生成回执，普通行仍返回原 VO。</summary>
    internal static ColumnModel[] ScalarReceiptFields(GenerationModel model,TableModel target,PageModel targetPage)
    {
        if(targetPage.Source.Extra.GetValueOrDefault("type").ToString()!="1")return [];
        var labels=targetPage.Readable.Where(RequiresScalarReceipt).ToDictionary(column=>column.Source.ColumnName,StringComparer.OrdinalIgnoreCase);
        if(labels.Count==0)return [];
        var fields=new HashSet<ColumnModel>();
        foreach(var owner in model.Tables.Where(table=>table.Source.IsRongyu is 0 or 1&&
            table.Source.IsFunctionTable==0&&(!table.IsGlobal||target.IsGlobal)))
        foreach(var page in owner.Pages.Where(page=>OriginalDetailContext.EmitsPage(page.Source)))
        foreach(var source in page.DetailColumns.Where(column=>column.Source.ControlKind=="SelectPage"))
        {
            var settings=model.Catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==source.Source.Id);
            if(settings is null||!settings.Extra.ContainsKey("controlDetail"))continue;
            var definition=SelectionControlDefinition.Resolve(source,settings);
            if(definition.PageId==targetPage.Source.Id&&labels.TryGetValue(definition.NameField,out var label)&&
                PageDisplayOverride(model,owner,page,source,settings,target,label) is not null)
                fields.Add(label);
        }
        return fields.OrderBy(column=>column.Source.ColumnName,StringComparer.Ordinal).ToArray();
    }

    /// <summary>页面覆盖沿原标量合并，已证明的页级显示列仍使用同一目标和响应属性。</summary>
    internal static NonRedundantSelectionModel Resolve(GenerationModel model,TableModel table,PageModel page,ColumnModel source)
    {
        var globalCached=table.IsGlobal&&table.Source.IsRongyu==1&&GlobalCachedSourceCompilation.ForModel(model)
            .Any(binding=>binding.ScopedSingle&&binding.Foreign.Source.Id==source.Source.Id);
        var cached=globalCached||table.Source.IsRongyu==1&&!table.IsGlobal&&table.Source.IsView==0&&table.Source.IsFunctionTable==0&&table.Source.YzProjectId==model.Catalog.YzProjectId&&table.Columns.Any(column=>column.Source.ColumnName=="yz_project_id"&&column.Source.LogicalType is "int64" or "string"&&NonRedundantReadCompilation.Physical(model,table,column)&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"));
        if(source.Source.ControlKind!="SelectPage"||source.Source.ConfigTableId!=table.Source.Id||source.Type!="long?"||!source.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal)||!MetadataStoragePolicy.ForTable(model.Catalog,table.Source).IsPhysical(source.Source))throw new InvalidOperationException("非冗余单选必须绑定本表物理int64外键。");
        var field=model.Catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==source.Source.Id);
        var definition=SelectionControlDefinition.Resolve(source,field);var baseline=SelectionControlDefinition.Resolve(source,null);

        var target=model.Tables.SingleOrDefault(table=>table.Pages.Any(page=>page.Source.Id==definition.PageId))??throw new InvalidOperationException("非冗余单选缺少明确目标页。");
        if(ForeignValidationRenderer.Target(model,source)?.Source.Id!=target.Source.Id)throw new InvalidOperationException("非冗余单选的显示、候选和写入目标不一致。");
        var targetPage=target.Pages.Single(page=>page.Source.Id==definition.PageId);
        if(table.Source.IsRongyu!=0&&!cached&&
            NonRedundantReads.PublishedProjectTreeIntermediate(model.Catalog,table.Source,page.Source,source.Source,target.Source)?.Id!=targetPage.Source.Id)
            throw new InvalidOperationException("冗余单选需要已证明的原单值名称范围。");
        if(!targetPage.Source.Extra.TryGetValue("type",out var type)||type.ToString()!="1")throw new InvalidOperationException("非冗余SelectPage目标必须是原type=1单选页。");
        var name=target.Columns.SingleOrDefault(column=>column.Source.ColumnName.Equals(definition.NameField,StringComparison.OrdinalIgnoreCase));
        if (name is null || name.IsJsonArray || !targetPage.Readable.Any(column => column.Source.Id == name.Source.Id) ||
            ManagerCredentialCompilation.IsCredential(target, name))
            throw new InvalidOperationException("非冗余单选目标名称必须是已开放的非凭据标量。");
        var idLabel=name.IsId&&name.Type=="long"&&NonRedundantReadCompilation.Physical(model,target,name)&&
            (!table.IsGlobal||target.IsGlobal&&(table.Source.IsRongyu==0||globalCached));
        // 主键展示沿来源外键协议；即使覆盖表级名称也无需新的辅助名称列。
        var displayOverride=idLabel||name.Source.ColumnName.Equals(baseline.NameField,StringComparison.OrdinalIgnoreCase)?null:
            PageDisplayOverride(model,table,page,source,field,target,name,baseline)??
            throw new InvalidOperationException("单选页级名称须是同一目标已开放且可证明的标量，沿用原辅助属性。");
        var typedName = DerivedRelationNamesCompilation.IsTypedName(model, table, target, name);
        if (name.Type != "string?" && !typedName && !idLabel)
            throw new InvalidOperationException("非冗余单选目标名称必须是已证明的单值标量。");
        if(!NonRedundantReadCompilation.Physical(model,target,name))DerivedRelationNamesCompilation.RequireSelection(model,table,target,targetPage,name);
        if(target.IsGlobal)
        {
            var proof=RelationCompilation.GlobalTargetForPage(model,table,page,source,target);
            if(proof.Page.Id!=targetPage.Source.Id||proof.Name.Id!=name.Source.Id&&!idLabel)
                throw new InvalidOperationException("全局单选页面和名称来源不一致。");
        }
        if(!target.IsGlobal&&!target.Columns.Any(column=>column.Source.ColumnName=="yz_project_id"))throw new InvalidOperationException("非冗余单选目标缺少项目归属。");
        var query=FixedPageQueryCompilation.For(target,targetPage);
        RelationConditionModel? importCondition=null;
        if(!FixedPageQueryCompilation.TryProveSelection(model.Catalog,query,definition,out var reason))
        {
            // 上文已证明物理外键和发布范围；附加条件只收紧 Excel 的名称反查。
            if(string.IsNullOrWhiteSpace(definition.WhereSql))
                throw new InvalidOperationException(reason);
            if(!FixedPageQueryCompilation.TryProveSelection(model.Catalog,query,definition with{WhereSql=""},out var orderReason))
                throw new InvalidOperationException(orderReason);
            // 原弹窗直接使用目标页，只有名称导入叠加来源控件的额外筛选。
            importCondition=RelationConditionsCompilation.SelectionImport(model,table,page,query,definition.WhereSql);
        }
        var selection=new NonRedundantSelectionModel(target,targetPage,name,definition with{ NameField=name.Source.ColumnName },importCondition,displayOverride);
        var display=SelectionDisplayFieldCompilation.AutomaticSingle(table,source,name)??SelectionDisplayFieldCompilation.Resolve(table,source);
        if (!idLabel && displayOverride is null && (typedName || display.Source.Id != source.Source.Id) &&
            !IsDisplay(source,display,name) && !UsesOrdinaryStoredName(model,table,source,display,target,name))
            throw new InvalidOperationException("非冗余单选辅助名称与真实外键、名称路径或类型不一致。");
        return selection;
    }

    /// <summary>接线及选中回执共用实际页的显示证明。物理副本保留原文本字段。</summary>
    internal static ColumnModel? PageDisplayOverride(GenerationModel model,TableModel table,PageModel page,
        ColumnModel source,PageColumnMetadata? settings,TableModel target,ColumnModel name,SelectionControlDefinition? baseline=null) =>
        table.Source.IsRongyu==1
            ?StoredPageNameOverride(model,table,page,source,settings,target,name,baseline??SelectionControlDefinition.Resolve(source,null))?.Storage
            :NonRedundantReadCompilation.PageSingleDisplayOverride(model,table,source,target,name);

    /// <summary>冗余模式保留原表级副本；页级名称只用于选择回执及基于实际目标页的 Excel。</summary>
    internal static MaterializedDerivedWriteBinding? StoredPageNameOverride(GenerationModel model,TableModel table,PageModel page,
        ColumnModel source,PageColumnMetadata? settings,TableModel target,ColumnModel name,SelectionControlDefinition baseline) =>
        StoredDisplayOverride(model,table,page,source,target,name,baseline.NameField,settings);

    /// <summary>源表已保存的名称列同时供原下拉详情、列表和筛选使用。</summary>
    internal static MaterializedDerivedWriteBinding? StoredListNameOverride(GenerationModel model,TableModel table,PageModel page,
        ColumnModel source,TableModel target,ColumnModel name) =>
        StoredDisplayOverride(model,table,page,source,target,name,SelectionDisplayFieldCompilation.NameField(table,source),null);

    /// <summary>显示列须属于同一已发布字典的标量，保存仍绑定真实外键和表级名称列。</summary>
    private static MaterializedDerivedWriteBinding? StoredDisplayOverride(GenerationModel model,TableModel table,PageModel page,
        ColumnModel source,TableModel target,ColumnModel name,string baseline,PageColumnMetadata? settings)
    {
        var list=source.Source.ControlKind=="List";
        if (table.Source.IsRongyu != 1 || table.Source.IsView != 0 || table.Source.IsFunctionTable != 0 ||
            source.IsSystem || (list?source.Type is not ("long?" or "string?"):source.Type!="long?") ||
            !NonRedundantReadCompilation.Physical(model, table, source) ||
            name.IsJsonArray || name.Source.ControlKind == "FileLibrary" ||
            Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(name.Source.ColumnName) ||
            ManagerCredentialCompilation.IsCredential(target, name) ||
            name.Type != "string?" && !DerivedRelationNamesCompilation.IsTypedName(model,table,target,name) ||
            target.Source.YzProjectId != model.Catalog.YzProjectId ||
            target.Source.IsView != 0 || target.Source.IsFunctionTable != 0)
            return null;
        var comparison = SelectionControlDetail.DisplayComparison(source.Source.ControlKind);
        var original = target.Columns.SingleOrDefault(column => column.Source.ColumnName.Equals(baseline, comparison));
        var storage = SelectionDisplayFieldCompilation.Resolve(table, source);
        if (original is null || original == name || original.IsJsonArray || original.Source.ControlKind == "FileLibrary" ||
            ManagerCredentialCompilation.IsCredential(target, original) ||
            Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(original.Source.ColumnName) ||
            page.Readable.Contains(source) && !page.Readable.Contains(storage))
            return null;
        var targetPage=list
            ?target.IsGlobal
                ?target.Pages.Single(item=>item.Source.Id==RelationCompilation.GlobalTargetForPage(model,table,page,source,target).Page.Id)
                :RelationCompilation.ListTargetPage(model,target,page,source)
            :SelectionControlDefinition.ResolveTarget(model,source,settings).Page;
        if(targetPage is null||list&&!targetPage.Readable.Any(column=>column.Source.Id==name.Source.Id))
            return null;
        var ordinary=!list&&UsesOrdinaryStoredName(model, table, source, storage, target, original) &&
            NonRedundantReadCompilation.Physical(model,target,name) && !GenerationModel.Enabled(name.Source.Extra,"isJoinColumn");
        if (!ordinary &&
            !UsesManagedStoredName(model, table, source, storage, target, original, targetPage))
            return null;
        return new(storage, source, target, original);
    }

    /// <summary>固定副本继续读取表级名称，且实际选择页必须与原维护计划相同。</summary>
    internal static bool UsesManagedStoredName(GenerationModel model,TableModel table,ColumnModel source,ColumnModel storage,
        TableModel target,ColumnModel original,PageModel targetPage) =>
        (storage.Type=="string?" || DerivedRelationNamesCompilation.IsTypedLabel(storage) &&
            storage.Type==original.Type && storage.Source.LogicalType==original.Source.LogicalType) && !storage.IsJsonArray &&
        GenerationModel.Enabled(storage.Source.Extra,"isJoinColumn") &&
        (IsDisplay(source,storage,original) || storage.Source.Extra.GetValueOrDefault("columnFullName").ToString()==
            source.Source.ColumnName+"."+original.Source.ColumnName) &&
        !ManagerCredentialCompilation.IsCredential(table,storage) &&
        !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(storage.Source.ColumnName) &&
        NonRedundantReadCompilation.Physical(model,table,storage) &&
        UsesManagedTarget(model,table,source,target,targetPage,original);

    /// <summary>同一实际目标页允许简称；副本的来源和值均取原表级关系。</summary>
    private static bool UsesManagedTarget(GenerationModel model,TableModel table,ColumnModel source,TableModel target,
        PageModel targetPage,ColumnModel original)
    {
        if(target.IsGlobal)
        {
            var proof=GlobalSingleRelationTarget.RequireCached(model.Catalog,table.Source,source.Source,target.Source);
            return proof.RequiresScopedCache&&proof.Page.Id==targetPage.Source.Id&&proof.Name.Id==original.Source.Id;
        }
        return ProjectScopedSingleRelationTarget.Resolve(model.Catalog,table.Source,source.Source,target.Source) is {} project &&
            project.Page.Id==targetPage.Source.Id&&project.Name.Id==original.Source.Id;
    }

    /// <summary>按实际来源页证明保存需要的表级名称，只按原单选范围重算已提交关联。</summary>
    internal static MaterializedDerivedWriteBinding? StoredOverrideBinding(GenerationModel model, TableModel table, PageModel page, ColumnModel source)
    {
        if (table.Source.IsRongyu != 1 || table.Source.IsFunctionTable != 0 || table.Source.IsView != 0 ||
            source.Source.ControlKind is not ("List" or "SelectPage") ||
            !page.Readable.Contains(source) && !page.Searchable.Contains(source))
            return null;
        var settings = model.Catalog.ConfigPageColumns.SingleOrDefault(field => field.ConfigColumnId == source.Source.Id &&
            field.ConfigPageId == page.Source.Id);
        var overlay=settings?.Extra.GetValueOrDefault("controlDetail").ToString();
        if (JavaWhitespace.IsBlank(overlay))
            return null;
        if(source.Source.ControlKind=="List")
        {
            using var detail=JsonDocument.Parse(overlay!);
            var listName=detail.RootElement.TryGetProperty("nameField",out var value)?value.ToString():"";
            var comparison=StringComparison.OrdinalIgnoreCase;
            return listName.Length>0&&SelectionControlDetail.NormalizeNameField(listName)!="id"&&
                !listName.Equals(SelectionDisplayFieldCompilation.NameField(table,source),comparison)&&
                ForeignValidationRenderer.Target(model,source) is {} listTarget&&
                listTarget.Columns.SingleOrDefault(column=>column.Source.ColumnName.Equals(listName,comparison)) is {} label
                ?StoredListNameOverride(model,table,page,source,listTarget,label):null;
        }
        var baseline = SelectionControlDefinition.Resolve(source, null);
        var effective = SelectionControlDefinition.Resolve(source, settings);
        if (effective.NameField.Equals(baseline.NameField, StringComparison.OrdinalIgnoreCase) ||
            ForeignValidationRenderer.Target(model, source) is not { } target ||
            target.Columns.SingleOrDefault(column => column.Source.ColumnName.Equals(effective.NameField, StringComparison.OrdinalIgnoreCase)) is not { } name)
            return null;
        return StoredPageNameOverride(model, table, page, source, settings, target, name, baseline);
    }

    /// <summary>普通同项目冗余字段的既有文本名称可供展示和筛选，无需登记为自动联接或维护副本。</summary>
    internal static bool UsesOrdinaryStoredName(GenerationModel model,TableModel table,ColumnModel source,
        ColumnModel display,TableModel target,ColumnModel name) =>
        source.Source.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
        table.Source.IsRongyu==1 && !table.IsGlobal && target.Source.IsRongyu==1 && !target.IsGlobal &&
        table.Source.YzProjectId==target.Source.YzProjectId && display.Type=="string?" && name.Type=="string?" &&
        display.Source.ColumnName==source.Source.ColumnName[..^3]+"_"+name.Source.ColumnName &&
        display.Source.IsVirtualColumn==0 && !display.IsJsonArray &&
        !GenerationModel.Enabled(display.Source.Extra,"isJoinColumn") && !GenerationModel.Enabled(name.Source.Extra,"isJoinColumn") &&
        !ManagerCredentialCompilation.IsCredential(table,display) &&
        !Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(display.Source.ColumnName) &&
        NonRedundantReadCompilation.Physical(model,table,display) && NonRedundantReadCompilation.Physical(model,target,name);

    /// <summary>列表和筛选仅采用已证明的单选主键显示。功能表和固定全局目录沿既有入口。</summary>
    internal static bool DisplaysId(GenerationModel model,PageModel page,ColumnModel source)
    {
        if(source.Source.ControlKind!="SelectPage"||source.Type!="long?")return false;
        var owner=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);
        if(owner.Source.IsFunctionTable!=0)return false;
        var field=model.Catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigPageId==page.Source.Id&&item.ConfigColumnId==source.Source.Id);
        try
        {
            return SelectionControlDefinition.Resolve(source,field).NameField=="id" &&
                Resolve(model,owner,page,source).Name.IsId;
        }
        catch(Exception error) when(error is System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            // 证明失败时沿现有名称筛选诊断，不切换到普通 ID 查询。
            return false;
        }
    }

    /// <summary>原名称筛选键只接受指向同一外键/名称的显式联接列，避免借别的派生列改变筛选含义。</summary>
    internal static bool IsDisplay(ColumnModel source, ColumnModel storage, ColumnModel name)
    {
        var path=storage.Source.Extra.GetValueOrDefault("columnFullName").ToString();
        return source.Source.ColumnName.EndsWith("_id", StringComparison.Ordinal) &&
            storage.Type == name.Type && (storage.Type != "DateTime?" || storage.Source.LogicalType == name.Source.LogicalType) &&
            !storage.IsJsonArray && storage.Source.IsVirtualColumn == 0 &&
            GenerationModel.Enabled(storage.Source.Extra, "isJoinColumn") &&
            path.Equals(source.Source.ColumnName[..^3] + "." + name.Source.ColumnName, StringComparison.OrdinalIgnoreCase);
    }
}
