using System.Globalization;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

internal sealed record ControlResult(string Markup, string? UnsupportedReason = null);
internal sealed record RelationUiContext(bool SameParent, string? TargetParentField, bool UnresolvedTarget, bool ServerDerivedTargetParent = false);

/// <summary>复用原有控件；只编译已完成的类型，未接入的能力同时标明原因。</summary>
internal static class ControlRenderer
{
    /// <summary>按声明控件生成原有编辑器，字段白名单与整页只读共同限制编辑。</summary>
    public static ControlResult Render(GenerationModel model, TableModel table, PageModel page, ColumnModel column)
    {
        var label = Escape(column.Source.Name);
        var binding = $":modelValue=\"entity.{column.JsonName}\" :disabled=\"readOnlyCondition\"";
        var change = $"@update:modelValue=\"change('{column.JsonName}', $event)\"";
        var wrapper = $"      <uni-forms-item label=\"{label}\" name=\"{column.JsonName}\">";
        ControlResult Wrap(string content, string? reason = null) => new(wrapper + content + "</uni-forms-item>", reason);
        if (PlatformTableCopy.IsForm(table.Source, page.Source) && PlatformTableCopy.IsFormOption(column.Source.Id)) return Wrap("");
        var writable = page.Writable.Contains(column);
        if(column.Source.ControlKind=="CascadeTree"&&RedundantSelfTreeSubset.Supports(model,table,page,column))return Wrap("");
        if(column.Source.ControlKind=="CascadeTree"&&NonRedundantSelfTreeSubset.Supports(model,table,page,column))return Wrap("");
        if(column.Source.ControlKind=="CascadeTree"&&NonRedundantCrossTableSubset.Supports(model,table,page,column))return Wrap("");
        if(column.Source.ControlKind=="CascadeTree"&&RedundantCrossTableSubset.Supports(model,table,page,column))return Wrap("");
        if(table.Source.IsRongyu==1&&NonRedundantCrossTableSubset.Declared(column))return Wrap("",RedundantCrossTableSubset.Reason(model,table,page));
        if(table.Source.IsRongyu==0&&NonRedundantCrossTableSubset.Declared(column))return Wrap("",NonRedundantCrossTableSubset.Reason(model,table,page));
        if(column.Source.ControlKind=="CascadeTree")return Wrap("",CrossTableReadCompilation.CapabilityReason(model,table,page,column)??CascadeTreeReadCompilation.Resolve(model,table,page,column).Reason??CascadeTreeWriteCompilation.Resolve(model,table,page,column).Reason??"CascadeTree候选、路径、最终写入、路径展示及精确/后代筛选已接线；固定子集的级联导入导出已接线；其他模式及完整应用验收仍待完成。");
        var fixedRoleAdmin=FixedRoleAdminNameCompilation.Resolve(model,table,page,column);
        if(fixedRoleAdmin.Declared && fixedRoleAdmin.Definition is null) return Wrap("",fixedRoleAdmin.Reason);
        var fixedCatalog = FixedOptionCatalogCompilation.Resolve(model, page, column);
        if (fixedCatalog.Declared) return fixedCatalog.Definition is { } known
            ? Wrap($"<text>{{{{ entity.{known.JsonName} }}}}</text>")
            : Wrap("", fixedCatalog.Reason);
        if (column.Source.ControlKind == "MultiCheckBoxDatabase")
        {
            if(DatabaseCheckboxCompilation.Generic(table,column)){var generic=DatabaseCheckboxCompilation.Resolve(model,table,page,column);return generic.Definition is not null?Wrap(""):Wrap("",generic.Reason);}
            var fixedRole = FixedRoleCheckboxCompilation.Resolve(model,table,page,column);
            return fixedRole.Definition is not null ? Wrap("<text>{{ entity.yzRoleNames }}</text>") : Wrap("",fixedRole.Reason);
        }
        if(table.Source.IsFunctionTable==1&&column.Source.ControlKind=="SelectPage")
        {
            try
            {
                _=FunctionTableSelectionCompilation.Resolve(model,table,page,column);
                return Wrap("");
            }
            catch(Exception error) when(error is InvalidOperationException or NotSupportedException or ArgumentException or JsonException)
            {
                return Wrap("",error.Message);
            }
        }
        // 只读展示也不能把未编译关系伪装成已完成的选择控件。
        string? selectionGap = null;
        var selectionTarget = column.Source.ControlKind == "SelectPage" ? SelectionTarget(model, page, column, out selectionGap) : null;
        if (column.Source.ControlKind == "List" && !RelationCompilation.ForPage(model, page).Any(relation => relation.SourceColumn == column) || column.Source.ControlKind == "SelectPage" && selectionTarget is null)
            return Wrap($"<text>{{{{ entity.{column.JsonName} }}}}</text><text>此关系控件待移植，当前只读</text>",
                "目标关系尚未完成移植：" + column.Source.ControlKind + (selectionGap is null ? "" : "。" + selectionGap));
        if (column.Source.ControlKind == "List")
        {
            var relation = RelationCompilation.ForPage(model, page).Single(candidate => candidate.SourceColumn == column);
            var context = RelationContext(page, relation, false);
            if (context.UnresolvedTarget) return Wrap($"<text>{{{{ displayValue(entity, '{column.JsonName}') }}}}</text><text>关联目标父范围尚未明确，当前只读并保留原ID</text>", relation.ParentBinding?.Reason ?? "关联目标需要独立 targetParentId，当前页没有唯一可读的声明外键。");
            return Wrap(RelationMarkup(model, page, relation, context, "entity", writable ? "readOnlyCondition" : "true", writable ? change : ""));
        }
        if (column.Source.ControlKind == "MultiSelectPage")
        {
            var multi = MultiSelectCompilation.Resolve(model, table, page, column);
            if (multi.Definition is not { } definition) return Wrap($"<text>{{{{ entity.{column.JsonName} }}}}</text><text>此多选字段待移植，当前只读</text>", multi.Reason);
            return Wrap($"<uni-easyinput disabled type=\"textarea\" :modelValue=\"multiSelectionText(entity, '{column.JsonName}')\" />" + (writable ? $"<button size=\"mini\" :disabled=\"readOnlyCondition\" @click=\"openMultiSelection('{column.JsonName}')\">({{{{ multiSelectionCount('{column.JsonName}') }}}}){Escape(definition.ButtonText)}</button>" : "") + "<text v-if=\"multiSelectionError\">{{ multiSelectionError }}</text>");
        }
        // 原媒体详情由原模板生成，字段存储仍需有已接通的字符串合同。
        if (column.IsLegacyMedia || column.Source.ControlKind == "Base64Image")
            return column.Type == "string?" ? Wrap("") : Wrap("", "原媒体控件须使用已声明的字符串存储。");
        if (column.Source.ControlKind == "FileLibrary") return Wrap(FileLibraryMarkup(table, page, column, "entity", writable));
        if (column.Source.ControlKind == "RTF" && column.Type == "string?")
            return Wrap((writable ? $"<button size=\"mini\" :disabled=\"readOnlyCondition\" @click=\"openRtf('{column.JsonName}', 'edit')\">编辑</button>" : "") + $"<button size=\"mini\" @click=\"openRtf('{column.JsonName}', 'review')\">预览</button><rich-text :nodes=\"entity.{column.JsonName} || ''\" />");
        if (!writable && column.Source.ControlKind == "IntenetImage") return Wrap($"<image v-if=\"entity.{column.JsonName}\" :src=\"entity.{column.JsonName}\" mode=\"aspectFit\" />");
        if (!writable && column.Source.ControlKind is "" or "Text" or "TextArea" or "ConstList" or "ConstDownList" or "CheckBox" or "date" or "date_time" or "List" or "SelectPage" or "IntenetImage")
            return Wrap($"<text>{{{{ displayValue(entity, '{column.JsonName}') }}}}</text>");
        switch (column.Source.ControlKind)
        {
            case "": case "Text": return Wrap($"<uni-easyinput {binding} {change} />");
            case "TextArea": return Wrap($"<uni-easyinput type=\"textarea\" {binding} {change} />");
            case "ConstList": case "ConstDownList":
                return Wrap($"<uni-data-select {binding} {change} :localdata=\"{Escape(ConstOptions(column))}\" />");
            case "CheckBox":
                return Wrap($"<uni-data-select {binding} {change} :localdata=\"{Escape(CheckOptions(column))}\" />");
            // 实际页面沿OriginalUniappDetailFields的原picker；这里只认可已接通的日内时刻类型。
            case "time" when column.Type=="TimeSpan?":
                return Wrap($"<picker mode='time' :disabled='readOnlyCondition' :value='entity.{column.JsonName}' @change='entity.{column.JsonName}=$event.detail.value'><uni-easyinput :disabled='readOnlyCondition' :model-value='entity.{column.JsonName}' /></picker>");
            case "month" or "Month" when column.Type is "DateTime?" or "string?": return Wrap("");
            case "date": case "date_time":
                return Wrap($"<uni-datetime-picker type=\"{(column.Source.ControlKind == "date" ? "date" : "datetime")}\" {binding} @change=\"change('{column.JsonName}', $event)\" />");
            case "SelectPage":
                if (selectionTarget is not null) return Wrap($"<button size=\"mini\" :disabled=\"readOnlyCondition\" @click=\"selectPage('{column.JsonName}', '{selectionTarget}')\">选择</button><text>{{{{ displayValue(entity, '{column.JsonName}') }}}}</text>");
                break;
            case "CustomControl":
                var settings = model.Catalog.ConfigPageColumns.SingleOrDefault(item => item.ConfigPageId == page.Source.Id && item.ConfigColumnId == column.Source.Id);
                var tag = OriginalDetailContext.ControlDetail(column, settings);
                if (OriginalDetailContext.IsCustomTag(tag))
                    return Wrap($"<{tag} :entity=\"entity\" :record-id=\"id\" :readonly=\"{(writable ? "readOnlyCondition" : "true")}\" {(writable ? "@receive=\"applyCustom\"" : "")} />");
                break;
            case "IntenetImage":
                return Wrap($"<image v-if=\"entity.{column.JsonName}\" :src=\"entity.{column.JsonName}\" mode=\"aspectFit\" /><uni-easyinput {binding} {change} />");
        }
        return Wrap($"<text>{{{{ entity.{column.JsonName} }}}}</text><text>此控件待移植，当前只读</text>", "控件或目标关系尚未完成移植：" + column.Source.ControlKind);
    }

    /// <summary>原筛选复选优先于详情控件和页面级覆盖，提交的是字段值数组。</summary>
    internal static bool HasCheckboxArrayFilter(ColumnModel column) =>
        column.Source.Extra.TryGetValue("filterControlKind", out var value) && value.ToString() == "CheckBox";

    /// <summary>标量按值匹配。级联和序列化数组各有自己的读取合同。</summary>
    internal static bool UsesScalarCheckboxFilter(ColumnModel column) =>
        HasCheckboxArrayFilter(column) && !column.IsJsonArray && column.Source.ControlKind != "CascadeTree" &&
        !MetadataStoragePolicy.IsMultiIdRelation(column.Source) &&
        column.Type is "string?" or "long?" or "long" or "int?" or "bool?" or "decimal?" or "double?" or "DateTime?" or "TimeSpan?";

    /// <summary>只有真实的多值关系 ID 列能够使用原显式复选筛选。</summary>
    internal static bool UsesMultiIdCheckboxFilter(ColumnModel column) =>
        HasCheckboxArrayFilter(column) && column.Type == "string?" && MetadataStoragePolicy.IsMultiIdRelation(column.Source);

    /// <summary>关联候选只从本页实际发布的标量筛选取得独立父级或表单值。</summary>
    internal static bool HasScalarSourceFilter(GenerationModel model, PageModel page, ColumnModel column)
    {
        if (!page.Searchable.Any(field => field.Source.Id == column.Source.Id) || column.IsJsonArray ||
            HasCheckboxArrayFilter(column) || column.Source.ControlKind == "CascadeTree" ||
            SelectionNameFilterCompilation.UsesNameInput(model, page, column))
            return false;

        // 原日期控件提交起止值，日期型月份也提交整月区间。显式文本和字符串月份仍提交单值。
        return SelectionNameFilterCompilation.EffectiveFilterKind(model, page, column) switch
        {
            "Date" or "date" or "DateTime" or "date_time" => false,
            "Month" or "month" => column.Type != "DateTime?",
            _ => true
        };
    }

    /// <summary>原下拉及其复选筛选共用本页草稿，核对条件所需的字段能提供实际标量。</summary>
    private static string? ListFilterDependencyGap(GenerationModel model, PageModel page, ColumnModel column)
    {
        if (SelectionNameFilterCompilation.EffectiveFilterKind(model, page, column) != "List") return null;

        var table = model.Tables.Single(item => item.Source.Id == page.Source.ConfigTableId);
        if (PlatformTableCopy.IsMenuPicker(table.Source, page.Source) && column.JsonName is "yzProjectId" or "yzAdminTypeId")
            return null;

        var relation = RelationCompilation.ForPage(model, page, scopeSourceId: column.Source.Id).SingleOrDefault();
        if (relation?.Conditions?.Forms is not { Count: > 0 } forms) return null;
        // 原自定义列表读取同项目的顶层目录，详情表单的后台条件不参与筛选。
        if (CustomPageMenuDisplayRenderer.UsesDirectoryFilter(table, page, relation)) return null;
        var missing = forms
            .Where(binding => !RelationConditionsCompilation.UsesRouteParent(page, relation, binding))
            .Select(binding => binding.Column)
            .DistinctBy(field => field.Source.Id)
            .Where(field => !HasScalarSourceFilter(model, page, field))
            .Select(field => field.Source.ColumnName)
            .ToArray();
        return missing.Length == 0 ? null :
            $"关联候选需要在当前列表开放标量筛选：{string.Join("、", missing)}。";
    }

    /// <summary>只为后端确实开放且前端已支持的筛选生成输入；复杂 JSON 控件不伪装成文本筛选。</summary>
    public static ControlResult RenderFilter(GenerationModel model, PageModel page, ColumnModel column)
    {
        var label = Escape(column.Source.Name);
        var binding = $":modelValue=\"draftFilters.{column.JsonName}\"";
        var change = $"@update:modelValue=\"setFilter('{column.JsonName}', $event)\"";
        ControlResult Wrap(string content) => new($"<uni-forms-item label=\"{label}\" name=\"{column.JsonName}\">{content}</uni-forms-item>");
        var fixedCatalog = FixedOptionCatalogCompilation.Resolve(model, page, column);
        if (fixedCatalog.Declared) return fixedCatalog.Definition is not null ? Wrap("<text>受控模板版本候选</text>") : new("", fixedCatalog.Reason);
        if (ListFilterDependencyGap(model, page, column) is { } listGap) return new("", listGap);
        if (UsesScalarCheckboxFilter(column)) return Wrap(""); // 原多选组件由列表模板渲染。
        if (SelectionNameFilterCompilation.UsesMultiIdTextInput(model,page,column)||
            SelectionNameFilterCompilation.UsesListIdTextInput(model,page,column)||
            NonRedundantSelectionCompilation.DisplaysId(model,page,column))
            return Wrap(""); // 原模板继续渲染 ID 文本筛选框。
        if (UsesMultiIdCheckboxFilter(column))
        {
            var owner = model.Tables.Single(table => table.Source.Id == page.Source.ConfigTableId);
            if (!NonRedundantReadCompilation.Physical(model, owner, column))
                return new("", "多选 ID 筛选必须使用已发布的物理存储列。");
            if (column.Source.ControlKind == "MultiSelectPage")
            {
                var multi = MultiSelectCompilation.Resolve(model, owner, page, column, forService: true);
                return multi.Definition is null ? new("", multi.Reason) : Wrap("");
            }
        }
        if(column.Source.ControlKind=="MultiCheckBoxDatabase")
        {
            var owner=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);var resolved=DatabaseCheckboxCompilation.Resolve(model,owner,page,column);
            return resolved.Definition is not null?Wrap(""):new("",resolved.Reason);
        }
        if(column.Source.ControlKind=="CascadeTree")
        {
            var table=model.Tables.Single(table=>table.Source.Id==page.Source.ConfigTableId);var plan=CascadeTreeReadCompilation.Resolve(model,table,page,column);
            var cross=plan.Definition is null&&column.IsFixedCrossTableFilter?CrossTableWriteCompilation.Resolve(model,table,page,column).Definition:null;
            var supportedType=column.Type is "string?" or "long?"||column.Type=="int?"&&
                (plan.Definition is {Int32Key:true}||cross?.Read.Levels[^1].Int32Key==true);
            if(!supportedType||plan.Definition is null&&cross is null||!column.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal))return new("",CrossTableReadCompilation.CapabilityReason(model,table,page,column)??plan.Reason??"级联筛选字段类型未支持。");
            var field=model.Catalog.ConfigPageColumns.Single(field=>field.ConfigPageId==page.Source.Id&&field.ConfigColumnId==column.Source.Id);var overlay=field.Extra.GetValueOrDefault("controlDetail").ToString();var definition=string.IsNullOrWhiteSpace(overlay)?column.Source.ControlDetail:overlay;
            var api="/admin/auto/"+table.Source.TableName+"/"+page.Source.Id;
            return Wrap($"<yzp-cascade-tree :value=\"draftFilters.{column.JsonName}\" :definition='{Escape(definition)}' request-url=\"{api}/cascadeTreeOptions{column.Source.Id}\" path-request-url=\"{api}/cascadeTreePath{column.Source.Id}\" leaf-id-property=\"{column.JsonName}\" leaf-name-property=\"{GenerationModel.Camel(column.Source.ColumnName[..^3]+"_name")}\" @input=\"setFilter('{column.JsonName}', $event)\" />");
        }
        if (column.Source.ControlKind is "ConstList" or "ConstDownList") return Wrap($"<uni-data-select {binding} {change} :localdata=\"{Escape(ConstOptions(column))}\" />");
        if (column.Source.ControlKind == "CheckBox" || column.Type == "bool?" && column.Source.ControlKind == "") return Wrap($"<uni-data-select {binding} {change} :localdata=\"{Escape(CheckOptions(column))}\" />");
        if (column.Source.ControlKind == "List" && RelationCompilation.ForPage(model, page).SingleOrDefault(relation => relation.SourceColumn == column) is { } relation)
        {
            var context = RelationContext(page, relation, true);
            if (context.UnresolvedTarget) return new("", "关联筛选缺少可证明的目标父范围，当前不提供选择。");
            return Wrap(RelationMarkup(model, page, relation, context, "draftFilters", "false", change));
        }
        // 年月模板由原列表渲染。日期使用现有范围，字符串仍走原文本筛选。
        if (column.Source.ControlKind is ("month" or "Month") && column.Type is ("DateTime?" or "string?"))
            return Wrap("");
        // 原Java时间筛选走普通文本输入；不把它改成新的picker或日期范围交互。
        if(column.Type=="TimeSpan?"&&column.Source.ControlKind=="time")
            return Wrap($"<uni-easyinput {binding} {change} confirm-type='search' />");
        if (column.Type == "DateTime?" && column.Source.ControlKind is "" or "date" or "date_time")
            return Wrap($"<uni-datetime-picker type=\"{(column.Source.ControlKind == "date" ? "daterange" : "datetimerange")}\" {binding} @change=\"setFilter('{column.JsonName}', $event)\" />");
        if (column.Source.ControlKind is "" or "Text" or "TextArea" or "RTF")
            return Wrap($"<uni-easyinput {binding} {change} placeholder=\"请输入{label}\" />");
        if (column.Source.ControlKind == "CustomControl" && !column.IsJsonArray &&
            column.Source.LogicalType is "string" or "int32" or "int64" or "decimal" or "double" or "bool" or "date" or "datetime" or "time")
        {
            // 定制组件只负责详情编辑；原列表筛选继续用物理字段的文本输入及类型绑定。
            var effective = SelectionNameFilterCompilation.EffectiveFilterKind(model, page, column);
            var owner = model.Tables.Single(table => table.Source.Id == page.Source.ConfigTableId);
            if (effective is ("CustomControl" or "Text" or "TextArea" or "RTF") &&
                NonRedundantReadCompilation.Physical(model, owner, column) && !ManagerCredentialCompilation.IsCredential(owner, column))
                return Wrap("");
        }
        // 原列表对媒体文本和文件库的物理 ID 数组文本使用普通文本框。候选控件仍需经过自己的能力审计。
        if (column.Source.LogicalType == "string" && column.Type == "string?" &&
            (column.IsLegacyMedia || column.Source.ControlKind is "Base64Image" or "IntenetImage" or "FileLibrary"))
        {
            var effective = SelectionNameFilterCompilation.EffectiveFilterKind(model, page, column);
            var owner = model.Tables.Single(table => table.Source.Id == page.Source.ConfigTableId);
            if ((effective == column.Source.ControlKind || effective is "Text" or "TextArea" or "RTF") &&
                NonRedundantReadCompilation.Physical(model, owner, column))
                return Wrap("");
        }
        return new("", "筛选控件尚未完成移植：" + column.Source.ControlKind);
    }

    /// <summary>目标父只取同父上下文或唯一可读声明外键，不猜索引到表等跨层映射。</summary>
    internal static RelationUiContext RelationContext(PageModel page, RelationModel relation, bool filter)
    {
        if (relation.ParentBinding?.Declared == true) return new(false, null, relation.ParentBinding.Binding is null, relation.ParentBinding.Binding is not null);
        if(relation.FixedSourceParent is {} fixedParent)
        {
            // 实际父键已经在发布计划中证明；同一张父表的其他字段不能替代这一列。
            var sameParent=page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==fixedParent.Source.Id);
            if(sameParent)return new(true,null,false);
            return new(false,fixedParent.JsonName,filter&&!page.Searchable.Contains(fixedParent));
        }
        var same = relation.SourceParents.Count > 0 && relation.SourceParents.Select(parent => parent.Source.Id).Order().SequenceEqual(relation.TargetParents.Select(parent => parent.Source.Id).Order());
        if (same || relation.TargetParents.Count == 0) return new(same, null, false);
        if (relation.TargetParents.Count != 1) return new(false, null, true);
        var target = relation.TargetParents[0].Source.Id;
        var fields = page.Readable.Where(column => column.Source.Id != relation.SourceColumn.Source.Id && column.Source.LinkConfigTableId == target && (!filter || page.Searchable.Contains(column))).Take(2).ToArray();
        return fields.Length == 1 ? new(false, fields[0].JsonName, false) : new(false, null, true);
    }

    /// <summary>远程外壳保持原选择器交互，只消费当前页已编译的固定端点。</summary>
    private static string RelationMarkup(GenerationModel model, PageModel page, RelationModel relation, RelationUiContext context, string row, string readOnly, string change)
    {
        var table = model.Tables.Single(table => table.Source.Id == page.Source.ConfigTableId);
        var endpoint = "/admin/auto/" + table.Source.TableName + "/" + page.Source.Id + "/" + relation.Endpoint;
        var target = context.TargetParentField is null ? "" : $" :target-parent-id=\"{row}.{context.TargetParentField}\"";
        return $"<yzp-relation-select :modelValue=\"{row}.{relation.SourceColumn.JsonName}\" endpoint=\"{Escape(endpoint)}\" :parent-id=\"parentId\"{target} :require-parent=\"{(relation.SourceParents.Count > 0).ToString().ToLowerInvariant()}\" :require-target-parent=\"{(relation.TargetParents.Count > 0 && !context.ServerDerivedTargetParent).ToString().ToLowerInvariant()}\" :same-parent=\"{context.SameParent.ToString().ToLowerInvariant()}\" :readonly=\"{readOnly}\" {change} />";
    }

    /// <summary>文件库完整传递声明配置；默认保护访问与后端一致，未知或损坏值在生成阶段拒绝。</summary>
    internal static string FileLibraryMarkup(TableModel table, PageModel page, ColumnModel column, string row, bool writable)
    {
        var access = "PROTECTED"; var accept = "image,file,video"; var maximum = 9; var size = 50; var allow = true; var crop = false; var extensions = Array.Empty<string>();
        if (!string.IsNullOrWhiteSpace(column.Source.ControlDetail))
        {
            using var document = JsonDocument.Parse(column.Source.ControlDetail); var detail = document.RootElement;
            if (detail.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("文件库配置必须为对象：" + column.Source.ColumnName);
            var known = new[] { "accessMode", "accept", "maxCount", "maxSizeMb", "extensions", "allowLibrary", "cropImages" };
            if (detail.EnumerateObject().Any(property => !known.Contains(property.Name, StringComparer.Ordinal))) throw new InvalidOperationException("文件库包含未知配置：" + column.Source.ColumnName);
            if (detail.TryGetProperty("accessMode", out var value) && value.ValueKind != JsonValueKind.Null) access = value.GetString()!;
            if (access is not ("PUBLIC" or "PROTECTED")) throw new InvalidOperationException("文件库访问模式无效。");
            if (detail.TryGetProperty("accept", out value) && value.ValueKind != JsonValueKind.Null)
            {
                var modes = (value.GetString() ?? "").Split(',').Select(item => item.Trim()).ToArray();
                // 原V8样板的单独*沿原组件文件选择行为保留，不改写元数据或扩大混合类型。
                if (modes.Length == 0 || !(modes.Length == 1 && modes[0] == "*") && modes.Any(mode => mode is not ("image" or "file" or "video"))) throw new InvalidOperationException("文件库上传类型无效。");
                accept = string.Join(',', modes.Distinct(StringComparer.Ordinal));
            }
            if (detail.TryGetProperty("maxCount", out value) && value.ValueKind != JsonValueKind.Null) maximum = value.GetInt32();
            if (detail.TryGetProperty("maxSizeMb", out value) && value.ValueKind != JsonValueKind.Null) size = value.GetInt32();
            if (maximum < 1 || size is < 1 or > 10240) throw new InvalidOperationException("文件库数量或大小上限无效。");
            if (detail.TryGetProperty("extensions", out value) && value.ValueKind != JsonValueKind.Null)
            {
                if (value.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("文件库扩展名必须是合法数组。");
                // 原文件控件忽略后缀两端的空白，生成时按去掉空白后的值验证。
                var suffixes = value.EnumerateArray()
                    .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()!.Trim() : "")
                    .ToArray();
                if (suffixes.Any(suffix => !Regex.IsMatch(suffix, @"^\.?[A-Za-z0-9]+$")))
                    throw new InvalidOperationException("文件库扩展名必须是合法数组。");
                extensions = suffixes.Select(suffix => "." + suffix.TrimStart('.').ToLowerInvariant())
                    .Distinct(StringComparer.Ordinal).ToArray();
            }
            if (detail.TryGetProperty("allowLibrary", out value) && value.ValueKind != JsonValueKind.Null) allow = value.GetBoolean();
            if (detail.TryGetProperty("cropImages", out value) && value.ValueKind != JsonValueKind.Null) crop = value.GetBoolean();
        }
        var record = row == "entity" ? "id" : row + ".id";
        var events = writable ? $" @update:modelValue=\"change('{column.JsonName}', $event)\"" : "";
        return $"<yzp-file-library :modelValue=\"{row}.{column.JsonName}\"{events} config-column-id=\"{column.Source.Id}\" page-id=\"{page.Source.Id}\" table-id=\"{table.Source.Id}\" :record-id=\"{record}\" :parent-id=\"parentId\" access-mode=\"{access}\" accept=\"{accept}\" :max-count=\"{maximum}\" :max-size-mb=\"{Math.Min(size, 100)}\" :extensions=\"{Escape(JsonSerializer.Serialize(extensions))}\" :allow-library=\"{allow.ToString().ToLowerInvariant()}\" :crop-images=\"{crop.ToString().ToLowerInvariant()}\" :readonly=\"{(writable ? "readOnlyCondition" : "true")}\" />";
    }

    /// <summary>完整包检查与原详情使用相同的页级覆盖及旧关联页，只接受本批实际生成的目标页。</summary>
    private static string? SelectionTarget(GenerationModel model, PageModel page, ColumnModel column, out string? gap)
    {
        var settings = model.Catalog.ConfigPageColumns.SingleOrDefault(field =>
            field.ConfigPageId == page.Source.Id && field.ConfigColumnId == column.Source.Id);
        try
        {
            var target = SelectionControlDefinition.ResolveTarget(model, column, settings);
            gap = null;
            return $"/pages/yzp/{target.Table.Source.TableName}-list-{target.Page.Source.Id}";
        }
        catch (Exception error) when (error is InvalidOperationException or JsonException)
        {
            gap = error.Message;
            return null;
        }
    }

    /// <summary>转义标签和属性中的元数据文本。</summary>
    private static string Escape(string value) => SecurityElement.Escape(value) ?? "";
    /// <summary>布尔值与原整型复选框保持后端声明类型。</summary>
    private static string CheckOptions(ColumnModel column) => column.Type == "bool?" ? "[{\"text\":\"是\",\"value\":true},{\"text\":\"否\",\"value\":false}]" : "[{\"text\":\"是\",\"value\":1},{\"text\":\"否\",\"value\":0}]";
    /// <summary>编译常量选项，长整数按现有字符串 ID 协议传输，避免 JavaScript 丢精度。</summary>
    private static string ConstOptions(ColumnModel column)
    {
        var result = new List<object>();
        foreach (var token in column.Source.ControlDetail.Split(','))
        {
            var pieces = token.Split('|', 2); var text = pieces[0]; var raw = pieces.Length == 2 ? pieces[1] : pieces[0]; object? value = raw;
            if (column.Type is "long" or "long?") value = string.IsNullOrEmpty(raw) ? null : long.Parse(raw, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            else if (column.Type == "int?") value = string.IsNullOrEmpty(raw) ? null : int.Parse(raw, CultureInfo.InvariantCulture);
            else if (column.Type == "decimal?") value = string.IsNullOrEmpty(raw) ? null : decimal.Parse(raw, CultureInfo.InvariantCulture);
            result.Add(new { text, value });
        }
        return JsonSerializer.Serialize(result);
    }
}
