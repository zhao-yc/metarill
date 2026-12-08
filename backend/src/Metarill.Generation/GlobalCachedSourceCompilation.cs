using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;
using Metarill.Data.Relations;
namespace Metarill.Generation;

internal sealed record GlobalCachedSourceBinding(TableModel Source,ColumnModel Foreign,TableModel Target,PageModel Page,ColumnModel Name,
    ColumnModel? Cache,bool ScopedSingle=false,bool FixedPhysicalConstantPage=false)
{
    /// <summary>共用物理名称副本的备用页已与默认字典核对项目、业务父路径、条件及名称。</summary>
    internal IReadOnlyList<string> AlternateCachePageIds { get; init; }=[];
}

/// <summary>验证全局R1下拉及原单选的固定目标页。仅显示业务名称的关系需要物理副本。</summary>
internal static class GlobalCachedSourceCompilation
{
    private static readonly ConditionalWeakTable<GenerationModel,IReadOnlyList<GlobalCachedSourceBinding>> Bindings=new();
    /// <summary>统一检查真实来源、已发布目标及仓储字段。表级主键单选直接复用外键。</summary>
    internal static IReadOnlyList<GlobalCachedSourceBinding> ForModel(GenerationModel model)=>Bindings.GetValue(model,Compile);
    /// <summary>单值控件的隐式名称加入响应字段，页面控件及可写列继续取原配置。</summary>
    internal static GenerationModel AddReadAliases(GenerationModel model)
    {
        var bindings=ForModel(model);if(bindings.Count==0)return model;
        var byTable=bindings.ToLookup(binding=>binding.Source.Source.Id,StringComparer.Ordinal);
        return model with{Tables=model.Tables.Select(table=>table with
        {
            HasScopedGlobalCache=table.HasScopedGlobalCache||byTable[table.Source.Id].Any(binding=>binding.ScopedSingle),
            Pages=table.Pages.Select(page=>page with
            {
                Readable=page.Readable.Concat(byTable[table.Source.Id]
                    .Where(binding=>page.Readable.Any(column=>column.Source.Id==binding.Foreign.Source.Id))
                    .Select(binding=>binding.Cache).OfType<ColumnModel>()).DistinctBy(column=>column.Source.Id).ToArray()
            }).ToArray()
        }).ToArray()};
    }
    /// <summary>维护和混合传播必须实际登记所有名称副本，不能只让元数据入口放行后发布半条链路。</summary>
    internal static void RequireComplete(GenerationModel model,RelationMaintenanceCatalog catalog)
    {
        foreach(var binding in ForModel(model))
            if(binding.Cache is {} cache&&
                !catalog.MixedSourceColumns.GetValueOrDefault(binding.Source.Source.TableName,[]).Contains(cache.Source.ColumnName,StringComparer.Ordinal))
                throw new NotSupportedException("全局单值来源尚未形成完整保存/传播/维护计划："+binding.Source.Source.TableName+"."+cache.Source.ColumnName);
    }
    /// <summary>完整目录的全局来源存在时，所有生成服务均固定Actor项目，目标事件也不能切换消费者目录。</summary>
    internal static bool BindsActor(GenerationModel model)=>ForModel(model).Count>0||model.Tables.Any(HasProjectBoundReads);

    /// <summary>旧商务及版本物理表只绑定自己的服务。配置工具仍按实际选中的业务项目写入元数据。</summary>
    internal static bool BindsActor(GenerationModel model,TableModel table)=>LegacyPlatformCommerce.IsTable(table.Source)||
        TemplateVersionCatalog.IsLegacyHistoryTable(table.Source)||
        LegacyProjectMonitoring.IsTable(table.Source)||
        ForModel(model).Any(binding=>!IsLegacyPlatformTable(binding.Source.Source))||
        model.Tables.Any(candidate=>!IsLegacyPlatformTable(candidate.Source)&&HasProjectBoundReads(candidate));

    private static bool IsLegacyPlatformTable(TableMetadata table)=>LegacyPlatformCommerce.IsTable(table)||LegacyProjectMonitoring.IsTable(table);

    private static bool HasProjectBoundReads(TableModel table)=>table.IsGlobal&&(table.Source.IsRongyu==0||table.HasScopedGlobalCache||
        table.Columns.Any(column=>column.Source.ControlKind=="CascadeTree"&&!NonRedundantCrossTableSubset.Declared(column)));
    /// <summary>快照获取连接前先核验原发布身份；普通目录保持原表达式和事务语义。</summary>
    internal static string ReadSession(GenerationModel model)=>BindsActor(model)?"PublishedReadSession(actor)":"session";
    /// <summary>只为固定发布身份的生成服务添加轻量守卫，不重写正文或元数据字面量。</summary>
    internal static string ReadSessionDeclaration(GenerationModel model)=>BindsActor(model)?"    /// <summary>先核验发布身份再获取读快照，不向错误项目打开数据库连接。</summary>\n    private DatabaseSession PublishedReadSession(RuntimeActor actor) { ValidateActor(actor); return session; }\n":"";
    /// <summary>各页共用同一物理关系。表级单选显示主键时无需副本，页级显示主键时保留表级副本。</summary>
    private static IReadOnlyList<GlobalCachedSourceBinding> Compile(GenerationModel model)
    {
        var result=new List<GlobalCachedSourceBinding>();
        foreach(var table in model.Tables.Where(table=>table.IsGlobal&&table.Source.IsRongyu==1))
        foreach(var foreign in table.Columns.Where(column=>!column.IsSystem&&column.Source.ControlKind is "List" or "SelectPage"))
        {
            var rowProject=table.Columns.Any(column=>column.Source.ColumnName=="yz_project_id");
            var target=ForeignValidationRenderer.Target(model,foreign);
            if(target is null||!target.IsGlobal&&(!rowProject||
                GlobalCachedRelationSource.RowProjectSelfTreeParentPages(model.Catalog,table.Source,foreign.Source).Count==0))continue;
            var single=target.IsGlobal?GlobalSingleRelationTarget.RequireCached(model.Catalog,table.Source,foreign.Source,target.Source)
                :GlobalSingleRelationTarget.RequireProjectParent(model.Catalog,table.Source,foreign.Source,target.Source);
            ColumnModel? cache=null;
            if(foreign.Source.ControlKind!="SelectPage"||single.Name.ColumnName!="id")
            {
                cache=table.Columns.SingleOrDefault(column=>column.Source.ColumnName==foreign.Source.ColumnName[..^3]+"_"+single.Name.ColumnName)
                    ??throw new NotSupportedException("全局单值来源必须声明原物理名称副本。");
                GlobalCachedRelationSource.RequireCache(model.Catalog,table.Source,cache.Source);
            }
            var binding=new GlobalCachedSourceBinding(table,foreign,target,
                target.Pages.Single(page=>page.Source.Id==single.Page.Id),
                target.Columns.Single(column=>column.Source.Id==single.Name.Id),cache,single.RequiresScopedCache,single.FixedPhysicalConstantPage)
                {AlternateCachePageIds=single.AlternateCachePageIds};
            foreach(var field in model.Catalog.ConfigPageColumns.Where(field=>field.ConfigColumnId==foreign.Source.Id))
                RequireSameTarget(model,binding,field);
            result.Add(binding);
        }
        return result;
    }

    /// <summary>主键或已发布简称只改变回执，实际候选范围及物理名称副本仍由原证明确定。</summary>
    private static void RequireSameTarget(GenerationModel model,GlobalCachedSourceBinding binding,PageColumnMetadata field)
    {
        var foreign=binding.Foreign;
        var overlay=field.Extra.GetValueOrDefault("controlDetail").ToString();
        if(string.IsNullOrWhiteSpace(overlay))return;
        var configured=JsonNode.Parse(overlay);
        var original=JsonNode.Parse(string.IsNullOrWhiteSpace(foreign.Source.ControlDetail)?"{}":foreign.Source.ControlDetail);
        if(JsonNode.DeepEquals(configured,original))return;

        // 排序和辅助展示只作用于候选。辅助字段先按原字典验证，关系定义仍由剩余配置核对。
        if(foreign.Source.ControlKind=="List"&&configured is JsonObject listOverlay)
        {
            var hasOrder=listOverlay.Remove("orderBy");
            var hasOptionDetail=listOverlay.Remove(ListOptionDetailDefinition.Key);
            if(hasOptionDetail&&ListOptionDetailDefinition.Read(overlay) is {} auxiliary)
                _=ListOptionDetailDefinition.Require(binding.Target.Source,
                    binding.Target.Columns.Select(column=>column.Source).ToArray(),auxiliary);
            if(hasOrder||hasOptionDetail)
            {
                if(listOverlay.Count==0)return;
                if(original is JsonObject originalList)
                {
                    originalList.Remove("orderBy");
                    originalList.Remove(ListOptionDetailDefinition.Key);
                }
                if(JsonNode.DeepEquals(listOverlay,original))return;
            }
        }

        // 各下拉页可选择已开放的名称，持久副本所用目标、存储列及附加条件仍受固定证明约束。
        if(foreign.Source.ControlKind=="List"&&binding.ScopedSingle&&configured is JsonObject detail)
        {
            if (detail.All(pair => pair.Key == "whereSql"))
            {
                if (binding.Target.Source.IsRongyu == 0) return;
                var page = binding.Source.Pages.Single(candidate => candidate.Source.Id == field.ConfigPageId);
                // 全表已证明缓存条件一致。本页还须使用业务与附件共同发布的同父范围。
                if (SharedRedundantParentCompilation.HasPublishedListScope(model, binding.Source, page, foreign, binding.Page))
                    return;
            }
            if(binding.Target.IsGlobal&&(detail.ContainsKey("nameField")||detail.ContainsKey("pageId"))&&
                detail.All(pair=>pair.Key is "pageId" or "tableId" or "table" or "nameField"||
                    pair.Key=="whereSql"&&binding.Target.Source.IsRongyu==0))
            {
                var sourcePage=binding.Source.Pages.Single(page=>page.Source.Id==field.ConfigPageId);
                var proof=GlobalSingleRelationTarget.RequireCachedForPage(model.Catalog,binding.Source.Source,
                    foreign.Source,binding.Target.Source,sourcePage.Source);
                if(proof.Page.Id==binding.Page.Source.Id||
                    binding.AlternateCachePageIds.Contains(proof.Page.Id,StringComparer.Ordinal))return;
            }
        }

        if(foreign.Source.ControlKind=="SelectPage")
        {
            var baseline=SelectionControlDefinition.Resolve(foreign,null) with{PageId=binding.Page.Source.Id};
            var effective=SelectionControlDefinition.Resolve(foreign,field);
            // 实际选档页仍由生成入口授权。范围等价的备用页共用原名称副本。
            if(binding.AlternateCachePageIds.Contains(effective.PageId,StringComparer.Ordinal))
                effective=effective with{PageId=baseline.PageId};
            using var document=JsonDocument.Parse(overlay);
            var definition=document.RootElement;
            bool Matches(string key,string expected)=>!definition.TryGetProperty(key,out var value)||
                value.ValueKind==JsonValueKind.Null||
                value.ValueKind is JsonValueKind.String or JsonValueKind.Number&&
                (string.IsNullOrWhiteSpace(value.ToString())||value.ToString()==expected);

            // 单选的附加条件只用于来源页 Excel，编译时仍逐页证明字段、值及父范围。
            var displaysId=binding.Target.IsGlobal&&binding.ScopedSingle&&foreign.Type=="long?"&&effective.NameField=="id";
            var sameName=effective.NameField.Equals(baseline.NameField,StringComparison.OrdinalIgnoreCase);
            var displaysAlternate=binding.Target.IsGlobal&&binding.ScopedSingle&&!sameName&&
                effective.NameField!="id"&&GlobalSingleRelationTarget.RequireCachedForPage(model.Catalog,binding.Source.Source,
                    foreign.Source,binding.Target.Source,binding.Source.Pages.Single(page=>page.Source.Id==field.ConfigPageId).Source)
                .Name.ColumnName.Equals(effective.NameField,StringComparison.OrdinalIgnoreCase);
            var display=sameName||displaysId||displaysAlternate?baseline.NameField:effective.NameField;
            if(baseline==(effective with{ButtonText=baseline.ButtonText,WhereSql=baseline.WhereSql,NameField=display})&&
                Matches("tableId",binding.Target.Source.Id)&&Matches("table",binding.Target.Source.TableName))return;
        }

        throw new NotSupportedException("全局单值来源页覆盖不能改变固定关系定义。");
    }
}
