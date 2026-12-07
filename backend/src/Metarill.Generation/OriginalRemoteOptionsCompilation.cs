using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>只给已编译且父范围明确的原List追加远程接线，常量及复选保持原协议。</summary>
internal static class OriginalRemoteOptionsCompilation
{
    /// <summary>固定字段、路由、表单依赖和可证明父来源；请求不能自行选择目标、表或SQL。</summary>
    internal static string? Definition(GenerationModel model, PageModel page, ColumnModel column, string list, bool filter,
        out bool showOptionDetail)
    {
        var relation = RelationCompilation.ForPage(model, page).SingleOrDefault(item => item.SourceColumn.Source.Id == column.Source.Id);
        showOptionDetail = relation?.OptionDetail is { } detail && (!filter || detail.InFilter);
        var context = relation is null ? null : ControlRenderer.RelationContext(page, relation, filter);
        if (relation is null || context is null || context.UnresolvedTarget)
        {
            if (column.Source.ControlKind == "List")
            {
                var pageDetail = model.Catalog.ConfigPageColumns.SingleOrDefault(field =>
                    field.ConfigPageId == page.Source.Id && field.ConfigColumnId == column.Source.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();
                var configured = ListOptionDetailDefinition.Resolve(column.Source.ControlDetail, pageDetail);
                if (configured.Field is not null && (!filter || configured.InFilter))
                    throw new InvalidOperationException("下拉辅助字段需要可读取的已发布候选范围。");
            }
            return null;
        }
        var source=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);
        var directoryFilter = filter && CustomPageMenuDisplayRenderer.UsesDirectoryFilter(source, page, relation);
        // 无表单条件时维持原九项描述与输出字节；只有发布依赖才下发窄槽。
        var definition=new Dictionary<string,object?>
        {
            ["id"]=column.Source.Id,["field"]=column.JsonName,["list"]=list,
            ["endpoint"]="/admin/auto/"+source.Source.TableName+"/"+page.Source.Id+"/"+(directoryFilter ? CustomPageMenuDisplayRenderer.DirectoryFilterEndpoint(relation) : relation.LegacyEndpoint),
            ["requireParent"]=relation.SourceParents.Count>0,["requireTargetParent"]=relation.TargetParents.Count>0&&!context.ServerDerivedTargetParent,
            ["sameParent"]=context.SameParent,["targetParentField"]=context.TargetParentField,["readonlyField"]=filter?null:column.JsonName+"ReadOnly"
        };
        if (showOptionDetail) definition["includeOptionDetail"] = true;
        // 来源与目标分别取已发布键；独立字典无需接收来源的文本业务键作为自己的父参数。
        if (relation.SourceParents.Count > 0 && CrossTableReadCompilation.TextSourceParent(model,source,page) is not null)
            definition["textParent"] = true;
        if (relation.UsesFunctionTextParent || context.SameParent && (relation.SharedTextParent is not null||relation.SharedSelfTreeParent is {TextKey:true}))
            definition["textTargetParent"] = true;
        if (relation.UsesFunctionInt32Parent)
            definition["int32TargetParent"] = true;
        // 来源父字段已由候选端点从实际路由绑定，不参与当前表单的自动回传判断。
        var forms = directoryFilter ? null : relation.Conditions?.Forms
            .Where(binding => !RelationConditionsCompilation.UsesRouteParent(page, relation, binding)).ToArray();
        if (forms is { Length: > 0 })
        {
            definition["formFields"] = forms.Select(binding => new {field=binding.Column.JsonName,table=GenerationModel.Camel(source.Source.TableName)}).Distinct().ToArray();
            // 控件回填值使用当前实体的快照，避免同页多开时读到其他表单缓存。
            var outputs = forms.Where(binding => binding.FromFormOutput).Select(binding => binding.Column.JsonName).Distinct().ToArray();
            if (!filter && outputs.Length > 0)
            {
                definition["formFromEntity"] = true;
                definition["requiredFormOutputs"] = outputs;
            }
            // 已声明自动回传且确实显示于详情的固定槽取当前表单，避免同页多开串用缓存。
            else if (!filter && GenerationModel.Enabled(column.Source.Extra, "isAutoPostBackQuery") &&
                forms.All(binding => GenerationModel.Enabled(binding.Column.Source.Extra, "isAutoPostBack") &&
                    (relation.FunctionForm || page.DetailColumns.Any(field => field.Source.Id == binding.Column.Source.Id))))
                definition["formFromEntity"] = true;
        }
        return JsonSerializer.Serialize(definition);
    }

    /// <summary>保留原zxz标签、localdata和change，只追加其既有remote属性与三个事件。</summary>
    internal static string Attributes(ColumnModel column)
    {
        var key="'"+column.Source.Id+"'";var state="originalRemoteOptions["+key+"]";
        return $" remote :key=\"'original-options-{column.Source.Id}-'+{state}.revision\" :remote-selected=\"{state}.selected\" :remote-loading=\"{state}.loading\" :remote-has-more=\"{state}.hasMore\" @open=\"openOriginalRemoteOptions({key})\" @inputChange=\"searchOriginalRemoteOptions({key},$event)\" @loadMore=\"moreOriginalRemoteOptions({key})\"";
    }
}
