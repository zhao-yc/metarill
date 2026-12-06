using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
namespace Metarill.Data.Relations;

/// <summary>派生多选／数据库复选分别遵循原目标声明，名称缓存不开放任意数组或请求SQL。</summary>
internal static class DerivedMultipleCacheProof
{
    /// <summary>全局业务数组回填只接受同表原多值控件及其实际发布的冗余字典页。</summary>
    internal static bool IsStoredGlobalSource(MetadataCatalog catalog,TableMetadata source,RelationCacheDefinition binding)
    {
        if(!binding.Multiple||!GlobalCrossTableTarget.Declared(source)||binding.SourceTableId!=source.Id)return false;
        var foreign=catalog.ConfigColumns.SingleOrDefault(column=>column.Id==binding.ForeignColumnId&&column.ConfigTableId==source.Id);
        var target=catalog.ConfigTables.SingleOrDefault(table=>table.Id==binding.TargetTableId);
        if(foreign is not {ControlKind:"MultiSelectPage" or "MultiCheckBoxDatabase"}||target is null||
            !GlobalCrossTableTarget.Declared(target))
            return false;
        var page=MySqlNonRedundantReadCompiler.MultiTargetLogicalPage(catalog,target,foreign);
        var published=GlobalMultipleRelationTarget.RequireCached(catalog,source,foreign,target);
        if(target.IsRongyu!=1&&!published.UsesProjectPage&&!published.UsesNonRedundantAccountPage&&!published.UsesStoredStaticPage&&
            !published.UsesNonRedundantPhysicalParentPage&&!published.UsesExactLogicalProjectParentPage||
            page is null&&!published.UsesStoredStaticPage)return false;
        page??=published.Page;
        if(published.Name.Id==binding.ValueColumnId)return true;
        if(foreign.ControlKind=="MultiSelectPage")
        {
            var label=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&column.Id==binding.ValueColumnId);
            return GlobalMultipleRelationTarget.RequireCachedName(catalog,source,foreign,target,label).Page.Id==page.Id;
        }
        if(foreign.ControlKind!="MultiCheckBoxDatabase"||binding.CheckboxTargetPageId!=page.Id||binding.CheckboxSourceParentId is not null)
            return false;

        // 页级简称仍须是来源实际声明且在同一目标页开放的文本，不能从其他页面借用。
        var value=catalog.ConfigColumns.SingleOrDefault(column=>column.ConfigTableId==target.Id&&column.Id==binding.ValueColumnId);
        return value is not null&&MySqlPublishedRelationCondition.RequireSharedCheckboxCachePage(catalog,source,foreign,target,value,page.Id).Id==page.Id;
    }

    /// <summary>数据层独立核对生成器声明；派生值仍须由单值匹配编译器取得终点证明。</summary>
    internal static void Require(MetadataCatalog catalog,TableMetadata source,ColumnMetadata foreign,TableMetadata target,ColumnMetadata value,ColumnMetadata cache,
        string? checkboxTargetPageId,string? checkboxSourceParentId=null)
    {
        if(foreign.LogicalType!="string"||!foreign.ColumnName.EndsWith("_ids",StringComparison.Ordinal))throw Invalid();
        var global=GlobalCrossTableTarget.Declared(target);
        var sharedPage=checkboxTargetPageId is null?null:
            MySqlPublishedRelationCondition.RequireSharedCheckboxCachePage(catalog,source,foreign,target,value,checkboxTargetPageId,checkboxSourceParentId);
        var globalPage=sharedPage is null&&global
            ?GlobalMultipleRelationTarget.RequireCachedName(catalog,source,foreign,target,value).Page:null;
        if(foreign.ControlKind=="MultiCheckBoxDatabase")
        {
            RequireCheckbox(catalog,foreign,target,value,cache,sharedPage is not null);
            // 带物理表单条件的名称由统一维护入口直接编译完整来源行投影。
            if(sharedPage is null||DatabaseCheckboxDefinition.Parse(foreign.ControlDetail)
                .AdditionalPhysicalFormConditions(catalog,target,sharedPage) is null)
                RequireValue(catalog,source,foreign,target,value,sharedPage);
            return;
        }
        if(foreign.ControlKind!="MultiSelectPage")throw Invalid();
        // 旧关联页和默认名称可组成完整定义，仍须校验实际目标和所有非空声明。
        using var doc=JsonDocument.Parse(JavaWhitespace.IsBlank(foreign.ControlDetail)?"{}":foreign.ControlDetail);
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()!=root.EnumerateObject().Count())throw Invalid();
        string Text(string key,string fallback="")=>!root.TryGetProperty(key,out var v)||v.ValueKind==JsonValueKind.Null?fallback:v.ValueKind==JsonValueKind.String?JavaWhitespace.IsBlank(v.GetString())?fallback:v.GetString()!:
            v.ValueKind==JsonValueKind.Number&&key is "pageId" or "tableId"&&v.TryGetInt64(out var id)
                ?id.ToString(System.Globalization.CultureInfo.InvariantCulture):throw Invalid();
        var pageId=Text("pageId",foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString());
        var page=catalog.ConfigPages.SingleOrDefault(p=>p.Id==pageId&&p.ConfigTableId==target.Id);
        if(page is null||page.Extra.GetValueOrDefault("type").ToString()!="2"||
            (globalPage is null?!Text("nameField","name").Equals(value.ColumnName,StringComparison.OrdinalIgnoreCase)&&
                !ProjectPageNameOverride(catalog,source,foreign,target,page,value):globalPage.Id!=page.Id)||
            new[]{"sql","where"}.Any(k=>root.TryGetProperty(k,out _))||
            Text("tableId") is {Length:>0} tableId&&tableId!=target.Id||
            Text("table") is {Length:>0} tableName&&tableName!=target.TableName)throw Invalid();
        var published=catalog.ConfigPageColumns.Any(f=>f.ConfigPageId==page.Id&&f.ConfigColumnId==value.Id)||
            CrossTableStorageColumns.PublishesPageField(catalog,target,page,value.ColumnName);
        if(!published||page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId||foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString() is{Length:>0} link&&link!=page.Id)throw Invalid();
        if(!cache.ColumnName.Equals(MultiNameStorageColumns.CacheColumn(foreign,value.ColumnName),StringComparison.OrdinalIgnoreCase))
            throw Invalid();
        // 控件条件属于 Excel 名称反查。重算按已存 ID 和实际发布页读取，不绑定导入本行或操作人。
        var importFilter=Text("whereSql");
        if(importFilter.Length>0)
        {
            var fields=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(column=>column.ConfigTableId==target.Id))
                .Select(column=>column.ColumnName);
            _=FixedConditionPlan.Compile(importFilter,fields);
        }
        RequireValue(catalog,source,foreign,target,value);
    }

    /// <summary>项目内页级简称来自实际业务页，维护仍按表级字典的同一发布范围重算。</summary>
    private static bool ProjectPageNameOverride(MetadataCatalog catalog,TableMetadata source,ColumnMetadata foreign,
        TableMetadata target,PageMetadata dictionary,ColumnMetadata value)
    {
        if(GlobalCrossTableTarget.Declared(source)||target.IsRongyu is not (0 or 1)||
            !MySqlPublishedRelationCondition.CheckboxLabelPublished(catalog,dictionary.Id,value.Id)&&
            (GlobalCrossTableTarget.Declared(target)||!CrossTableStorageColumns.PublishesPageField(catalog,target,dictionary,value.ColumnName)))return false;
        var linked=foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        var baseline=SelectionControlDetail.Resolve(foreign.ControlDetail,null,linked);
        var pages=catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id&&
            (page.YzProjectId.Length==0||page.YzProjectId==catalog.YzProjectId)).Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        foreach(var field in catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId==foreign.Id&&
            pages.Contains(field.ConfigPageId)&&(field.YzProjectId.Length==0||field.YzProjectId==catalog.YzProjectId)&&
            field.Extra.ContainsKey("controlDetail")))
        {
            var effective=SelectionControlDetail.Resolve(foreign.ControlDetail,field.Extra["controlDetail"].ToString(),linked);
            if(effective.PageId==dictionary.Id&&effective.NameField.Equals(value.ColumnName,StringComparison.OrdinalIgnoreCase)&&
                baseline.MatchesTarget(foreign,effective,target))return true;
        }
        return false;
    }

    /// <summary>原复选按来源动作授权，目标页只用于关系归属，不借用type=2或目标列表权限。</summary>
    private static void RequireCheckbox(MetadataCatalog catalog,ColumnMetadata foreign,TableMetadata target,ColumnMetadata value,ColumnMetadata cache,
        bool sharedName)
    {
        var definition=DatabaseCheckboxDefinition.Parse(foreign.ControlDetail);
        if(!sharedName&&!definition.NameField.Equals(value.ColumnName,StringComparison.OrdinalIgnoreCase)||
            !cache.ColumnName.Equals(MultiNameStorageColumns.CacheColumn(foreign,value.ColumnName),StringComparison.OrdinalIgnoreCase))
            throw Invalid();
        if(foreign.LinkConfigTableId.Length>0&&foreign.LinkConfigTableId!=target.Id||definition.TableId.Length>0&&definition.TableId!=target.Id||definition.Table.Length>0&&definition.Table!=target.TableName)throw Invalid();
        var joined=foreign.Extra.GetValueOrDefault("joinTable").ToString();var linked=foreign.Extra.GetValueOrDefault("linkConfigPageId").ToString();
        if(joined.Length>0&&joined!=target.TableName||linked.Length>0&&definition.PageId.Length>0&&linked!=definition.PageId)throw Invalid();
        foreach(var pageId in new[]{linked,definition.PageId}.Where(id=>id.Length>0).Distinct(StringComparer.Ordinal))
        {
            var page=catalog.ConfigPages.SingleOrDefault(p=>p.Id==pageId&&p.ConfigTableId==target.Id);
            if(page is null||page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId)throw Invalid();
        }
        // 原四段前两项不决定目标；无有效声明才采用旧目标字面值或字段前缀，与原候选解析保持一致。
        if(foreign.LinkConfigTableId.Length==0&&definition.TableId.Length==0&&definition.Table.Length==0&&joined.Length==0&&linked.Length==0&&definition.PageId.Length==0)
        {
            var hint=definition.LegacyTargetHint.Length>0?definition.LegacyTargetHint:foreign.ColumnName[..^4];if(hint!=target.TableName)throw Invalid();
        }
    }

    /// <summary>缓存重算只沿已存 ID 读取名称；整数别名必须与物理终点类型相同。</summary>
    private static void RequireValue(MetadataCatalog catalog,TableMetadata source,ColumnMetadata foreign,TableMetadata target,
        ColumnMetadata value,PageMetadata? sharedPage=null)
    {
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var scoped=sharedPage??MySqlNonRedundantReadCompiler.MultiTargetLogicalPage(catalog,target,foreign);
        // 普通全局字典的发布页用于验证显示列。逻辑父级及账号条件由已证明的范围页编译。
        var displayPage=scoped;
        if(displayPage is null&&foreign.ControlKind=="MultiSelectPage"&&GlobalCrossTableTarget.Declared(target)&&
            Metarill.Core.Contracts.MultiValueLabel.IsTyped(value.LogicalType))
        {
            displayPage=GlobalMultipleRelationTarget.RequireCachedName(catalog,source,foreign,target,value).Page;
            if(target.IsRongyu==1)scoped=displayPage;
        }
        var typed=displayPage is not null&&storage.IsPhysical(value)
            ?MultiNameStorageColumns.IsPhysicalScalarLabel(source,foreign,target,value,storage,publishedGlobalCheckbox:true)||
                foreign.ControlKind=="MultiCheckBoxDatabase"&&Metarill.Core.Contracts.MultiValueLabel.IsTyped(value.LogicalType)&&
                ProjectScopedSingleRelationTarget.PublishesStoredLabel(catalog,target,displayPage,value)||
                foreign.ControlKind=="MultiSelectPage"&&
                GlobalMultipleRelationTarget.IsPublishedPhysicalMultiScalar(catalog,target,value,displayPage)
            :MultiNameStorageColumns.IsDerivedScalarLabel(target,value,storage);
        if(value.LogicalType!="string"&&!typed)throw Invalid();
        // 验证也读取与实际名称副本相同的固定页及联接条件。
        var checkbox=foreign.ControlKind=="MultiCheckBoxDatabase";
        // 父级字典由整条回填计划验证，不能把父参数当作账号变量。
        if(target.IsRongyu==1&&scoped is not null&&GlobalCrossTableTarget.Declared(target)&&
            GlobalCrossTableTarget.StoredMultiParent(catalog,target,scoped,checkbox,allowExact:true) is null&&
            (sharedPage is null||MySqlNonRedundantReadCompiler.MultiTargetLogicalPage(catalog,target,foreign)?.Id==scoped.Id))
        {
            var exactMulti=checkbox?GlobalCrossTableTarget.DeclaresExactPage(target,scoped):
                GlobalCrossTableTarget.DeclaresExactMulti(target,scoped);
            // 固定精确字典的回填使用发布页常量。精确角色是请求条件，不能被当成来源账号等值。
            var literalScope=checkbox&&MySqlNonRedundantReadCompiler.IsStoredStaticMultiPage(catalog,target,scoped,checkbox:true);
            if(!literalScope)
                _=AccountScopedCrossCache.CompileGlobalMulti(catalog,source,target,scoped,separateExactScope:exactMulti);
            var scopedRead=MySqlNonRedundantReadCompiler.CompileScopedMultiLabel(catalog,target.Id,scoped.Id,
                value.ColumnName,[value.ColumnName],[],exactMultiSelection:exactMulti,storedExactCheckbox:checkbox,
                allowLiteralMultiScope:literalScope);
            if(scopedRead.Types[value.ColumnName]!=value.LogicalType)throw Invalid();
            return;
        }
        var read=MySqlNonRedundantReadCompiler.CompileMultiLabelForCache(catalog,source,target,value.ColumnName,scoped,foreign,sharedPage is not null);
        if(read.Types[value.ColumnName]!=value.LogicalType)throw Invalid();
    }
    /// <summary>异常不包含目录原文或任何连接配置。</summary>
    private static NotSupportedException Invalid()=>new("派生多值缓存缺少固定目标、单值名称或辅助列证明。");
}
