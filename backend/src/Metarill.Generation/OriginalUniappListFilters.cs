using System.Globalization;
using System.Text;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

/// <summary>逐项沿用原筛选控件、默认值和选项请求，保留原字段命名。</summary>
internal static partial class OriginalUniappListRenderer
{
    private sealed record CheckboxOptionScope(string Field, bool ParentScoped, IReadOnlyList<string> FormFields);
    private sealed record ListFilters(string Markup, string Data, string Defaults, string Methods, string Requests, string Reset, int Count, IReadOnlyList<string> OptionFields, IReadOnlyList<string> RemoteOptions, IReadOnlyList<CheckboxOptionScope> CheckboxOptions);

    /// <summary>原筛选只在提交时生效；不新增排序器、查询按钮或清除按钮。</summary>
    private static ListFilters Filters(GenerationModel model, TableModel table, PageModel page, bool textPageParent)
    {
        var markup = new StringBuilder(); var data = new StringBuilder(); var defaults = new StringBuilder();
        var methods = new StringBuilder(); var requests = new StringBuilder(); var reset = new StringBuilder();
        // 只下发本页实际生成的远程候选数组，退出清理不猜测实体属性。
        var optionFields = new List<string>();var remoteOptions = new List<string>();
        var checkboxOptions = new List<CheckboxOptionScope>();
        // 原名称输入框与查询使用同一个已编译的键，包括未进入列表投影的自动名称。
        var nameFilters = SelectionNameFilterCompilation.ForPage(model, table, page).Bindings
            .ToDictionary(binding => binding.Source.Source.Id, binding => binding.FilterKey, StringComparer.Ordinal);
        // 两个留用配置页沿用后端已发布的兼容筛选。表按后台名称搜索，页面按实际后台 ID 选取。
        var legacyName = FixedRoleAdminNameCompilation.LegacyNameFilter(model, table, page);
        var legacyId = FixedRoleAdminNameCompilation.LegacyIdFilter(model, table, page);
        var filterCount = page.Searchable.Count;
        if (legacyName is not null)
        {
            markup.AppendLine("<uni-forms-item label='后台类型'>")
                .AppendLine($"<uni-easyinput primaryColor=\"{Html(model.Catalog.PrimaryColor)}\" v-model='filters.{FixedRoleAdminNameModel.Alias}' confirm-type='search' @confirm='filterList' />")
                .AppendLine("</uni-forms-item>");
            filterCount++;
        }
        var filterColumns = CustomPageMenuDisplayRenderer.FilterOrder(table, page);
        if (legacyId is not null)
        {
            // 下拉跟在原编号之后，保留其它筛选的相对顺序。
            filterColumns = filterColumns.Append(legacyId.Source)
                .OrderBy(column => column.IsId ? 0 : column == legacyId.Source ? 1 : 2);
            filterCount++;
        }
        foreach (var column in filterColumns)
        {
            var field = Field(model, page, column); var key = column.JsonName;
            var kind = SelectionNameFilterCompilation.EffectiveFilterKind(column, field);
            var detail = OriginalDetailContext.ControlDetail(column, field, kind);
            var focus = Flag(field.Extra, "isAutoFocus") ? "focus" : "";
            var value = Text(field.Extra, "queryDefaultValue");
            // 原筛选跳过纯空白默认值，保留有内容的配置原文供候选匹配。
            if (JavaWhitespace.IsBlank(value)) value = "";
            var label = column == legacyId?.Source ? ListColumnLabel(table, page, column) : column.Source.Name;
            markup.Append("<uni-forms-item label='").Append(Html(label)).AppendLine("'>");
            if (PlatformTableCopy.IsMenuPicker(table.Source, page.Source) && key is ("yzProjectId" or "yzAdminTypeId"))
            {
                var name = key + "Options";
                var route = key == "yzProjectId" ? "/admin/custom/copy_table/menu_project_options" : "/admin/custom/copy_table/menu_admin_options";
                markup.Append($"<zxz-uni-data-select v-model='filters.{key}' :localdata='{name}' filterable dataKey='name' dataValue='id' /></uni-forms-item>");
                data.Append(name).Append(":[],");
                optionFields.Add(name);
                requests.Append($"that.originalOptionRequest({{url:{J(route)},data:{{parentId:that.parent_id}},method:'POST',sendSessionId:true,success(res){{if(res.code===200)that.{name}=res.data||[];}}}});");
                continue;
            }
            var typedDefault = MetadataFilterDefault.Read(column.Source, field);
            if (ControlRenderer.HasCheckboxArrayFilter(column))
            {
                markup.AppendLine($"<uni-data-checkbox multiple v-model='filters.{key}' :localdata='{key}Range' /></uni-forms-item>");
                var standardBoolean = kind == "CheckBox" && column.Type == "bool?" && string.IsNullOrWhiteSpace(detail);
                var hasLocalOptions = kind is not ("List" or "SelectPage" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CascadeTree");
                var range = (hasLocalOptions, standardBoolean) switch
                {
                    (false, _) => "[]",
                    (_, true) => "this.$checkboxRange",
                    _ => ConstantRange(column, detail)
                };
                data.Append(key).Append("Range:").Append(range).Append(',');
                var scope = kind switch
                {
                    "List" when ControlRenderer.UsesScalarCheckboxFilter(column) =>
                        AppendListCheckboxFilterOptions(model, table, page, column, requests, textPageParent),
                    "MultiCheckBoxDatabase" when DatabaseCheckboxCompilation.Resolve(model, table, page, column).Definition is { } checkbox &&
                        (table.Source.IsRongyu==0||checkbox.SupportsRedundantArrayFilter) =>
                        AppendArrayCheckboxFilterOptions(model, table, page, column, checkbox.Endpoint,
                            checkbox.SourceParent is not null && checkbox.FormParentField is null, checkbox.Conditions, requests,
                            formParentField:checkbox.FormParentField,textParent:textPageParent || checkbox.SharedTextParent is not null),
                    "MultiSelectPage" when MultiSelectCompilation.CheckboxFilterOptions(model, table, page, column) is { } selection =>
                        AppendSelectionCheckboxFilterOptions(selection, requests),
                    _ => null
                };
                if (scope is not null)
                {
                    optionFields.Add(key + "Range");
                    checkboxOptions.Add(scope);
                }
                var checkboxDefault = column.Type == "bool?" && typedDefault is string[] booleanDefaults
                    ? BooleanCheckboxDefaults(column, detail, standardBoolean, booleanDefaults) : typedDefault;
                // 日历、时刻和文本沿已配置候选的字面值回显，查询仍由各字段的原解析合同处理。
                if (checkboxDefault is null && hasLocalOptions && ControlRenderer.UsesScalarCheckboxFilter(column) &&
                    (column.Type is "DateTime?" or "TimeSpan?" ||
                     column.Type == "string?" && kind is ("ConstList" or "ConstDownList" or "Month" or "month")))
                    checkboxDefault = LiteralCheckboxDefaults(column, detail, value);
                // 已发布的多选页与数据库复选都按候选 ID 数组筛选，默认值须使用同一形状。
                defaults.Append(checkboxDefault is null
                    ? CheckboxDefault(table, column, kind, value, standardBoolean, scope is not null)
                    : $"this.filters.{key}={J(checkboxDefault)};");
                continue;
            }
            var inputKey = key;
            if (kind is "SelectPage" or "MultiSelectPage" &&
                !SelectionNameFilterCompilation.UsesMultiIdTextInput(model, page, column))
                inputKey = nameFilters.GetValueOrDefault(column.Source.Id) ?? RelationName(model, page, table, column);
            var color = Html(model.Catalog.PrimaryColor);
            switch (kind)
            {
                case "DateTime": case "date_time": markup.Append($"<uni-datetime-picker type='datetimerange' v-model='filters.{key}' />"); break;
                case "Date": case "date": markup.Append($"<uni-datetime-picker type='daterange' v-model='filters.{key}' />"); break;
                case "Month": case "month":
                    var date = column.Type == "DateTime?";
                    var display = date ? $"filters.{key} && filters.{key}.length > 0 ? filters.{key}[0].toString().substring(0, 7) : \"\"" : $"filters.{key} || \"\"";
                    markup.Append($"<picker mode='date' fields='month' :value='{display}' @change='{key}MonthFilterChange'><uni-easyinput primaryColor=\"{color}\" disabled class='can-read' :value='{display}' suffixIcon='bottom' /></picker>");
                    methods.Append(key).Append("MonthFilterChange(e){var value=e&&e.detail?e.detail.value:'';value=value?String(value).substring(0,7):'';");
                    if (date) methods.Append($"if(!value){{this.filters.{key}=[];return;}}var parts=value.split('-');var lastDay=new Date(Number(parts[0]),Number(parts[1]),0).getDate();this.filters.{key}=[value+'-01',value+'-'+String(lastDay).padStart(2,'0')];");
                    else methods.Append($"this.filters.{key}=value;");
                    methods.Append("},"); break;
                case "ConstList": markup.Append($"<uni-data-checkbox v-model='filters.{key}' :localdata='{key}Range' />"); break;
                case "ConstDownList": markup.Append($"<zxz-uni-data-select v-model='filters.{key}' :localdata='{key}Range' filterable />"); break;
                case "List": case "MultiCheckBoxDatabase":
                    var name = column.Source.ColumnName.Length >= 3 ? column.Source.ColumnName[..^3] : column.Source.ColumnName;
                    var optionDetail = false;
                    var remote = kind == "List" ? OriginalRemoteOptionsCompilation.Definition(model, page, column, name + "_list", true, out optionDetail) : null;
                    markup.Append($"<zxz-uni-data-select v-model='filters.{key}' :localdata='{name}_list' filterable dataKey='name' dataValue='id'{(remote is null ? "" : OriginalRemoteOptionsCompilation.Attributes(column))}{(optionDetail ? " show-option-detail" : "")} />");
                    data.Append(name).Append("_list:[],");
                    // 原下拉仍提交单个 ID。表单、门店或父范围变化后，旧候选与已选值同时失效。
                    if(kind=="MultiCheckBoxDatabase"&&DatabaseCheckboxCompilation.Resolve(model,table,page,column).Definition is {} checkbox&&
                        (checkbox.Conditions is { Forms.Count: > 0 }||checkbox.FormParentField is not null||
                            checkbox.HasStoredIdentityScope||checkbox.HasStoredStaticScope||
                            checkbox.HasProjectStoredScope||checkbox.HasStoredGlobalParentScope||checkbox.HasNonRedundantGlobalPhysicalParentScope||
                            checkbox.ProjectFormScope||checkbox.SharedTextParent is not null||checkbox.UsesIndependentInt32SourceParent||
                            checkbox.IndependentSourceParent&&textPageParent))
                    {
                        optionFields.Add(name+"_list");
                        var scope=AppendArrayCheckboxFilterOptions(model,table,page,column,checkbox.Endpoint,
                            checkbox.SourceParent is not null&&checkbox.FormParentField is null,checkbox.Conditions,requests,
                            formParentField:checkbox.FormParentField,optionField:name+"_list",
                            textParent:textPageParent || checkbox.SharedTextParent is not null);
                        if(scope is not null)checkboxOptions.Add(scope);
                    }
                    else if(remote is null){optionFields.Add(name+"_list");requests.Append(OriginalOptionsRequest(model,table,page,column,name));}
                    else {remoteOptions.Add(remote);requests.Append("that.loadOriginalRemoteOptions(").Append(J(column.Source.Id)).Append(");");} break;
                case "CheckBox": markup.Append($"<uni-data-checkbox v-model='filters.{key}' :localdata='$checkboxRange' />"); break;
                case "CascadeTree":
                    // 后端级联能力仍由导出门禁检查；模板保持原组件，不能降级成普通输入框。
                    var definition = CascadeDefinition(detail);
                    var prefix = "/admin/auto/" + table.Source.TableName + "/" + page.Source.Id;
                    var leaf = key.EndsWith("Id", StringComparison.Ordinal) ? key[..^2] : key;
                    markup.Append($"<yzp-cascade-tree :value='filters.{key}' :definition='{Html(definition)}' request-url='{prefix}/cascadeTreeOptions{column.Source.Id}' path-request-url='{prefix}/cascadeTreePath{column.Source.Id}' leaf-id-property='{key}' leaf-name-property='{leaf}Name' placeholder=\"请选择{Html(column.Source.Name)}\" primary-color=\"{color}\" @input='receiveCascadeTreeFilter{column.Source.Id}' />");
                    requests.Append($"if(!this.filters.{key})this.filters.{key}={{}};");
                    reset.Append($"this.filters.{key}={{}};");
                    methods.Append($"receiveCascadeTreeFilter{column.Source.Id}(value){{this.filters.{key}=Object.assign({{}},value||{{}});}},"); break;
                default: markup.Append($"<uni-easyinput primaryColor=\"{color}\" v-model='filters.{inputKey}' confirm-type='search' @confirm='filterList' {focus} />"); break;
            }
            markup.AppendLine("</uni-forms-item>");
            if (kind is "ConstList" or "ConstDownList")
                data.Append(key).Append("Range:").Append(ConstantRange(column, detail, scalar: true)).Append(',');
            if (value.Length == 0 || kind == "CascadeTree") continue;
            if (kind is "Month" or "month") defaults.Append($"this.{key}MonthFilterChange({{detail:{{value:{(value == "today" ? "(function(){var now=new Date();return now.getFullYear()+'-'+String(now.getMonth()+1).padStart(2,'0');})()" : J(value))}}}}});");
            else if (kind is "DateTime" or "Date" or "date_time" or "date") { if (value == "today") defaults.Append($"this.filters.{key}=utils.getTodayDateAry();"); }
            else
            {
                // 默认值与实际候选使用同一编码。单值控件的 v-model 接受字符串或数字。
                var literal = (column.Type, typedDefault, kind) switch
                {
                    ("bool?", string configured, "CheckBox") =>
                        J(StandardCheckboxValue(ConstantValue(column, configured))),
                    ("bool?", string configured, "ConstList" or "ConstDownList") =>
                        J(MatchBooleanChoice(ConstantValue(column, configured, scalar: true),
                            ConstantOptions(column, detail, scalar: true).Select(option => option.Value).ToArray())),
                    (_, not null, _) => J(typedDefault),
                    (_, _, "ConstList" or "ConstDownList") => J(ConstantValue(column, value, scalar: true)),
                    ("bool?", _, "CheckBox") => J(StandardCheckboxValue(ConstantValue(column, value))),
                    // 其它标量控件沿用既有编码。普通小数保持文本精度。
                    _ => column.Type == "int?" && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? J(number) : J(value)
                };
                defaults.Append("this.filters.").Append(inputKey).Append('=').Append(literal).Append(';');
            }
        }
        return new(markup.ToString(), data.ToString(), defaults.ToString(), methods.ToString(), requests.ToString(), reset.ToString(), filterCount, optionFields.Distinct(StringComparer.Ordinal).ToArray(), remoteOptions, checkboxOptions);
    }

    /// <summary>候选走目标多选页的授权分页；精确名称沿用原已选回读的文本合同。</summary>
    private static CheckboxOptionScope AppendSelectionCheckboxFilterOptions(MultiSelectModel selection, StringBuilder requests)
    {
        var field = selection.Source.JsonName;
        var targetParent = selection.TargetParentField;
        var parent = selection.SameParent ? "that.parent_id" : targetParent is null ? "null" : $"that.filters?.[{J(targetParent)}]";
        var options = new Dictionary<string,object?>
        {
            ["field"]=field,
            ["url"]=$"/admin/auto/{selection.Target.Source.TableName}/{selection.TargetPage.Source.Id}",
            ["nameField"]=selection.Name.JsonName,
            ["int32Name"]=selection.IntegerLabel&&selection.Name.Type=="int?",
            ["textNames"]=selection.TypedLabel&&!selection.IntegerLabel,
            ["requiresParent"]=selection.TargetParents.Count>0,
            ["limit"]=DatabaseCheckboxValue.MaximumItems
        };
        if(selection.SharedTextParent is not null||selection.SharedSelfTreeParent is {TextKey:true})options["textParent"]=true;
        requests.AppendLine($"that.loadOriginalSelectionCheckboxOptions({J(options)},{parent});");
        return new(field, selection.SameParent, targetParent is null ? [] : [targetParent]);
    }

    /// <summary>普通关联复用原数组端点。固定目录仍使用自己的已发布端点。</summary>
    private static CheckboxOptionScope? AppendListCheckboxFilterOptions(GenerationModel model, TableModel table, PageModel page,
        ColumnModel column, StringBuilder requests, bool textPageParent)
    {
        var catalog = FixedOptionCatalogCompilation.ForPage(model, page).SingleOrDefault(item => item.Source.Source.Id == column.Source.Id);
        if (catalog is not null)
            return AppendArrayCheckboxFilterOptions(model, table, page, column, catalog.Endpoint, false, null, requests);
        var relation = RelationCompilation.ForPage(model, page).SingleOrDefault(item => item.SourceColumn.Source.Id == column.Source.Id);
        if (relation is null) return null;
        var context = ControlRenderer.RelationContext(page, relation, true);
        if (context.UnresolvedTarget) return null;
        return AppendArrayCheckboxFilterOptions(model, table, page, column, relation.LegacyEndpoint,
            relation.SourceParents.Count > 0, relation.Conditions, requests, context,
            textParent:textPageParent || relation.SharedTextParent is not null);
    }

    /// <summary>数组候选只接收固定来源父级、目标父级和当前页已开放的表单标量。</summary>
    private static CheckboxOptionScope? AppendArrayCheckboxFilterOptions(GenerationModel model, TableModel table, PageModel page,
        ColumnModel column, string endpoint, bool requiresParent, RelationConditionModel? condition, StringBuilder requests,
        RelationUiContext? context = null, ColumnModel? formParentField=null, string? optionField=null,bool textParent=false)
    {
        var parentFields = requiresParent
            ? page.Scopes.Where(scope => scope.Source == "parent").Select(scope => scope.Column.Source.Id).ToHashSet(StringComparer.Ordinal)
            : [];
        var forms = condition?.Forms.Select(binding => binding.Column).DistinctBy(field => field.Source.Id).ToArray() ?? [];
        var sourceFilters = forms.Where(field => !parentFields.Contains(field.Source.Id)).ToArray();
        if (sourceFilters.Any(field => !ControlRenderer.HasScalarSourceFilter(model, page, field)))
            return null;

        var target = context?.TargetParentField;
        if (target is not null && !page.Searchable.Any(field => field.JsonName == target &&
            ControlRenderer.HasScalarSourceFilter(model, page, field)))
            return null;

        var bindings = new Dictionary<string,object?>
        {
            ["field"] = column.JsonName,
            ["url"] = $"/admin/auto/{table.Source.TableName}/{page.Source.Id}/{endpoint}",
            ["requiresParent"] = requiresParent,
            ["sameParent"] = context?.SameParent == true,
            ["targetParentField"] = target,
            ["table"] = GenerationModel.Camel(table.Source.TableName),
            ["formFields"] = forms.Select(field => new
            {
                name = field.JsonName,
                fromParent = parentFields.Contains(field.Source.Id),
                int64 = field.Type is "long" or "long?"
            }),
            ["limit"] = DatabaseCheckboxValue.MaximumItems
        };
        var dependencies = sourceFilters.Select(field => field.JsonName);
        if (target is not null) dependencies = dependencies.Append(target);
        if(formParentField is not null)
        {
            bindings["formParentField"]=formParentField.JsonName;
            dependencies=dependencies.Append(formParentField.JsonName);
        }
        if(optionField is not null)bindings["optionField"]=optionField;
        if(textParent)bindings["textParent"]=true;
        requests.AppendLine($"that.loadOriginalArrayCheckboxOptions({J(bindings)});");
        return new(column.JsonName, requiresParent, dependencies.Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <summary>显式复选与原组件使用同一源键和数组形状。日期预设从可选值中挑选，不生成区间。</summary>
    private static string CheckboxDefault(TableModel table,ColumnModel column,string kind,string value,bool standardBoolean,bool usesArrayCandidates)
    {
        if (value.Length == 0) return "";
        var key = column.JsonName;
        var month = kind is "month" or "Month";
        if (value == "today" && (month || column.Type == "DateTime?"))
        {
            var length = month ? 7 : 10;
            return $$$"""
                {
                  const dateKey = value => typeof value === 'string'
                    ? value.split(/[ T]/, 1)[0].split('-').map((part, index) => index ? part.padStart(2, '0') : part).join('-').slice(0, {{{length}}})
                    : '';
                  const today = dateKey(utils.getTodayDateAry()[0]);
                  this.filters.{{{key}}} = this.{{{key}}}Range.map(option => option.value).filter(value => today && dateKey(value) === today);
                }
                """;
        }

        if ((table.Source.IsRongyu==0||usesArrayCandidates)&&ControlRenderer.UsesMultiIdCheckboxFilter(column)&&value.TrimStart().StartsWith('['))
        {
            var ids = DatabaseCheckboxValue.Parse(value).Select(id => id.ToString(CultureInfo.InvariantCulture));
            return $"this.filters.{key}={J(ids)};";
        }

        var selected = ConstantValue(column, value);
        if (standardBoolean) selected = StandardCheckboxValue(selected);
        return $"this.filters.{key}={J(new[] { selected })};";
    }

    /// <summary>原全局“否／是”候选使用数字 0 和 1，恢复默认值时沿用该编码。</summary>
    private static object StandardCheckboxValue(object value) => value switch
    {
        bool boolean => boolean ? 1 : 0,
        "0" => 0,
        "1" => 1,
        _ => value
    };

    /// <summary>原组件按类型严格匹配，先选相同的候选，再按布尔含义找到已有的候选编码。</summary>
    private static object[] BooleanCheckboxDefaults(ColumnModel column, string detail, bool standardBoolean, string[] values)
    {
        var candidates = ConstantOptions(column, detail).Select(option => option.Value).ToArray();
        return values.Select(value =>
        {
            var choice = ConstantValue(column, value);
            if (standardBoolean) return StandardCheckboxValue(choice);
            return MatchBooleanChoice(choice, candidates);
        }).ToArray();
    }

    /// <summary>保留原候选数字、布尔或字符串编码，等价写法以实际候选值回显。</summary>
    private static object MatchBooleanChoice(object choice, IReadOnlyList<object> candidates)
    {
        if (candidates.Contains(choice)) return choice;
        var canonical = StandardCheckboxValue(choice);
        return candidates.FirstOrDefault(candidate => Equals(StandardCheckboxValue(candidate), canonical)) ?? choice;
    }

    /// <summary>保留原样匹配的文本选项，只展开可逐项匹配已配置候选的 JSON 字符串数组。</summary>
    private static string[]? LiteralCheckboxDefaults(ColumnModel column, string detail, string value)
    {
        if (!value.TrimStart().StartsWith('[')) return null;
        var choices = ConstantOptions(column, detail).Select(option => option.Value).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (choices.Contains(value)) return null;

        try
        {
            using var document = JsonDocument.Parse(value);
            var selected = new List<string>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } text || !choices.Contains(text))
                    return null;
                selected.Add(text);
            }
            return selected.ToArray();
        }
        catch (JsonException)
        {
            // 方括号也可能是旧默认文本的一部分，仍按单值筛选。
            return null;
        }
    }

    /// <summary>旧选项路径按来源列生成；空POST不改成候选分页协议。</summary>
    private static string OriginalOptionsRequest(GenerationModel model, TableModel table, PageModel page, ColumnModel column, string name)
    {
        var property = column.Property.EndsWith("Ids", StringComparison.Ordinal) ? column.Property[..^3] : column.Property.EndsWith("Id", StringComparison.Ordinal) ? column.Property[..^2] : column.Property;
        var relation=RelationCompilation.ForPage(model,page).SingleOrDefault(item=>item.SourceColumn.Source.Id==column.Source.Id);
        var context=relation is null?null:ControlRenderer.RelationContext(page,relation,true);
        if(context?.UnresolvedTarget==true)return "that."+name+"_list=[];";
        var sourceParent=page.Scopes.Any(scope=>scope.Source=="parent");
        var target=context?.TargetParentField is {} field?"that.filters."+field:context?.SameParent==true?"that.parent_id":null;
        var body=sourceParent?"parentId:that.parent_id,":"";
        var request="that.originalOptionRequest({url:"+J("/admin/auto/"+table.Source.TableName+"/"+page.Source.Id+"/findNameId"+property+column.Source.Id)
            +(sourceParent||target is not null?",data:{"+body+(target is null?"":"targetParentId:optionParent,")+"}":"")
            +(target is null?"":",isCurrent:()=>optionParent===String("+target+"??'')")
            +",sendSessionId:true,method:'POST',success:function(res){if(res.code==200){that."+name+"_list=res.data||[];}else{uni.showModal({showCancel:false,content:res.msg});}}});";
        if(target is not null)request="const optionParent=String("+target+"??'');if(!/^[1-9][0-9]{0,18}$/.test(optionParent)||optionParent.length===19&&optionParent>'9223372036854775807')return;"+request;
        if(sourceParent)request="if(!that.parent_id)return;"+request;
        return "that."+name+"_list=[];(()=>{"+request+"})();";
    }
    /// <summary>常量保留原标签，精确小数和长整数的值以文本传递。</summary>
    private static string ConstantRange(ColumnModel column, string detail, bool scalar = false) =>
        J(ConstantOptions(column, detail, scalar).Select(option => new { text = option.Text, value = option.Value }));

    /// <summary>范围与布尔默认值复用同一组选项的文本及实际值。</summary>
    private static IEnumerable<(string Text, object Value)> ConstantOptions(ColumnModel column, string detail, bool scalar = false) =>
        detail.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(option =>
    {
        var parts = option.Split('|', 2); var value = parts.Length > 1 ? parts[1] : "";
        return (parts[0], ConstantValue(column, value, scalar));
    });

    /// <summary>候选和默认值采用相同原始类型，避免复选框因数字与字符串不同而漏回显。</summary>
    private static object ConstantValue(ColumnModel column, string value, bool scalar = false) => column.Type switch
    {
        "bool?" when column.IsBooleanConstant && value.Length != 0 => BackendRenderer.ReadBooleanConstant(column, value) ? 1 : 0,
        "double?" when value.Length != 0 => BackendRenderer.ReadDoubleConstant(column, value),
        "bool?" when bool.TryParse(value, out var boolean) => scalar ? (object)(boolean ? 1 : 0) : boolean,
        "int?" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number,
        // 让等值的不同写法匹配同一候选，同时区分相邻的高精度选项。
        "decimal?" when ExactNumericValue.TryDecimal(value, out var number) => number.ToString("G29", CultureInfo.InvariantCulture),
        "long?" or "long" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) => number.ToString(CultureInfo.InvariantCulture),
        _ => value
    };
    /// <summary>筛选沿用原组件，层级字段与详情的保留默认值一致。</summary>
    private static string CascadeDefinition(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            return CrossTableFrontendProof.ComponentDefinition(document.RootElement).GetRawText();
        }
        catch (JsonException) { return "{}"; }
    }
}
