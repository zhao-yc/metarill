using Metarill.Core.Metadata;
using Metarill.Core.Persistence;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

public sealed partial class ConfigurationMutationObserver
{
    /// <summary>页面字段只能引用同项目同表的活动页面和字段；省略外键不触碰历史缓存。</summary>
    private async Task ValidatePageColumnAsync(RecordMutationContext context,long project,CancellationToken token)
    {
        var row=await OwnedRowAsync("config_page_column",context.RecordId,project,token);
        var page=await OwnedRowAsync("config_page",SqlRowStore.Id(row,"config_page_id"),project,token);
        var layout=Metarill.Core.Metadata.DetailLayoutConfiguration.Parse(SqlRowStore.Text(page,"detail_layout"));
        layout.RequireGroup(SqlRowStore.Text(row,"detail_group_key"));
        // 沿原明确清空语义：只归一此次提交的null，不触碰其它字段或页面布局。
        if(context.SubmittedFields.ContainsKey("detail_group_key")&&row.GetValueOrDefault("detail_group_key") is null)
            if(await store.UpdateAsync("config_page_column",context.RecordId,new Dictionary<string,object?>{{"detail_group_key",""}},token)!=1)
                throw new InvalidOperationException("详情布局字段已失效。");
        var column=await OwnedRowAsync("config_column",SqlRowStore.Id(row,"config_column_id"),project,token);
        if(SqlRowStore.Id(page,"config_table_id")!=SqlRowStore.Id(column,"config_table_id"))throw new InvalidOperationException("页面字段必须引用所属表的字段。");
        var owner = await OwnedRowAsync("config_table",SqlRowStore.Id(page,"config_table_id"),project,token);
        if(context.IsCreate||context.SubmittedFields.ContainsKey("config_column_id"))
            ConfigurationMaterializedValues.RequirePageColumn(row,column);
        if (context.IsCreate || context.SubmittedFields.ContainsKey("init_value") || context.SubmittedFields.ContainsKey("config_column_id"))
            ConfigurationPageInitialValueRules.RequireValue(MetadataRepository.DecodeRow<ColumnMetadata>(column),
                SqlRowStore.Text(row, "init_value"));
        if (!ConfigurationPageDefaults.IsFunctionTable(owner) &&
            (context.IsCreate || context.SubmittedFields.Keys.Any(key =>
                key is "query_default_value" or "is_in_filter" or "is_search" or "config_column_id" or "config_page_id" or "control_kind")))
            MetadataFilterDefault.Validate(MetadataRepository.DecodeRow<ColumnMetadata>(column),
                MetadataRepository.DecodeRow<PageColumnMetadata>(row));
        if (context.IsCreate || context.SubmittedFields.Keys.Any(key =>
            key is "default_value" or "is_in_edit" or "is_edit" or "config_column_id" or "config_page_id"))
            await ConfigurationFormDefaultRules.RequireAsync(store, MetadataRepository.DecodeRow<TableMetadata>(owner),
                MetadataRepository.DecodeRow<PageMetadata>(page), MetadataRepository.DecodeRow<ColumnMetadata>(column),
                MetadataRepository.DecodeRow<PageColumnMetadata>(row), token);
        // 只验证实际编辑的覆盖，未触及明细继续沿用原保存值。
        if (!context.IsCreate && !context.SubmittedFields.ContainsKey("config_column_id") &&
            !context.SubmittedFields.ContainsKey("control_detail")) return;

        var kind = SqlRowStore.Text(column, "control_kind");
        var detail = SqlRowStore.Text(row, "control_detail");
        if (kind == "CascadeTree")
            await ConfigurationCascadeRules.ValidatePageOverrideAsync(detail, MetadataRepository.DecodeRow<ColumnMetadata>(column),
                MetadataRepository.DecodeRow<TableMetadata>(owner), store, token);
        else if (ConfigurationSelectionRules.Applies(kind) && !JavaWhitespace.IsBlank(detail))
            await ConfigurationSelectionRules.ValidateAsync(store, project, MetadataRepository.DecodeRow<ColumnMetadata>(column), detail, token);
        else if (kind == "List")
        {
            var list = MetadataRepository.DecodeRow<ColumnMetadata>(column);
            if (!JavaWhitespace.IsBlank(detail))
                await ConfigurationListRules.ValidateAsync(store, project, list, detail, token);
            var source = MetadataRepository.DecodeRow<TableMetadata>(owner);
            if (source.IsView == 0 && source.IsFunctionTable == 0 && ConfigurationCascadeRules.CanBeManagedColumn(list.ColumnName))
            {
                var declared = await ReadCascadeFieldsAsync(SqlRowStore.Id(owner), project, token);
                await ConfigurationCascadeRules.ValidateManagedColumnAsync(list, ConfigurationCascadeRules.ExistingManagedColumns(declared),
                    store, source, persistLink: false, token);
            }
        }
        else if (kind == "MultiCheckBoxDatabase" && !JavaWhitespace.IsBlank(detail))
            await ConfigurationCheckboxRules.ValidateAsync(store, project, MetadataRepository.DecodeRow<TableMetadata>(owner),
                MetadataRepository.DecodeRow<ColumnMetadata>(column), detail, token);
    }

    /// <summary>索引继续按字段 ID 绑定。字段改名时，同一事务刷新其配置快照供工作台回读。</summary>
    private async Task SynchronizeIndexColumnValuesAsync(IReadOnlyDictionary<string, object?> column,
        IReadOnlyList<Dictionary<string, object?>> fields, IReadOnlySet<string> changed, CancellationToken token)
    {
        var patch = new Dictionary<string, object?>();
        if (changed.Contains("name")) patch["config_column_name"] = column.GetValueOrDefault("name");
        if (changed.Contains("column_name")) patch["column_name"] = column.GetValueOrDefault("column_name");
        if (patch.Count == 0) return;
        foreach (var field in fields)
            if (!ConfigurationMaterializedValues.Same(field, patch) &&
                await store.UpdateAsync("config_index_column", SqlRowStore.Id(field), patch, token) != 1)
                throw new InvalidOperationException("同步索引字段派生值失败。");
    }

    /// <summary>明细保存检查本字段的级联定义，类型或存储属性变化也须复核已有级联对本字段的占用。</summary>
    private async Task ValidateCascadeColumnAsync(RecordMutationContext context, long project,
        Dictionary<string, object?> table, Dictionary<string, object?> row, string type, bool cascade,
        CancellationToken token)
    {
        var changed = context.SubmittedFields;
        var definitionChanged = context.IsCreate || changed.Keys.Any(key =>
            key is "control_kind" or "control_detail" or "column_name" or "logical_type" or "column_type" or "config_table_id");
        var name = SqlRowStore.Text(row, "column_name");
        var entity = SqlRowStore.Id(table, "is_view") == 0 && SqlRowStore.Id(table, "is_function_table") == 0;
        var validateDefinition = cascade && definitionChanged;
        var validateManagedField = entity && ConfigurationCascadeRules.CanBeManagedColumn(name) &&
            (definitionChanged || changed.Keys.Any(key => key is "is_virtual_column" or "is_join_column" or
                "link_config_table_id" or "link_config_page_id" or "join_table" or "is_auto_post_back_query" or
                "default_value" or "is_db_not_null"));
        if (!validateDefinition && !validateManagedField) return;

        ColumnMetadata[] declared = [];
        if (entity)
        {
            var tableId = SqlRowStore.Id(table);
            declared = validateDefinition
                ? (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
                    { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token))
                    .Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray()
                : await ReadCascadeFieldsAsync(tableId, project, token);
            declared = declared.Where(candidate => candidate.Id != SqlRowStore.Text(row, "id")).ToArray();
        }

        var owner = MetadataRepository.DecodeRow<TableMetadata>(table);
        if (validateDefinition)
            await ConfigurationCascadeRules.ValidateTableFieldAsync(SqlRowStore.Text(row, "control_detail"), name, type, declared,
                store, owner, persistLink: true, token);

        if (validateManagedField)
        {
            var field = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            field.LogicalType = type;
            await ConfigurationCascadeRules.ValidateManagedColumnAsync(field, ConfigurationCascadeRules.ExistingManagedColumns(declared),
                store, owner, persistLink: true, token);
            if (SqlRowStore.Text(row, "link_config_table_id").Length == 0 && field.LinkConfigTableId.Length > 0)
                row["link_config_table_id"] = long.Parse(field.LinkConfigTableId);
        }
        if (validateDefinition && entity)
        {
            var control = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            control.LogicalType = type;
            await ConfigurationCascadeRules.RequireCascadeCacheBindingAsync(store, owner, control, token);
        }
    }

    /// <summary>在项目配置锁下读取当前实体的活动级联，普通字段和页级覆盖共用受管列判断。</summary>
    private async Task<ColumnMetadata[]> ReadCascadeFieldsAsync(long tableId, long project, CancellationToken token) =>
        (await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?>
        {
            ["config_table_id"] = tableId, ["yz_project_id"] = project, ["control_kind"] = "CascadeTree"
        }, token)).Select(MetadataRepository.DecodeRow<ColumnMetadata>).ToArray();

    /// <summary>改表名只同步当前目标的活动引用；先发现跨项目损坏，再按ID锁定自身引用并重验。</summary>
    private async Task SynchronizeTableNameAsync(IReadOnlyDictionary<string,object?> table,IReadOnlyList<Dictionary<string,object?>> pages,long project,CancellationToken token)
    {
        foreach(var page in pages)RequireProject(page,project);
        foreach(var discovered in pages.OrderBy(page=>SqlRowStore.Id(page)))
        {
            var page=await OwnedRowAsync("config_page",SqlRowStore.Id(discovered),project,token);
            if(SqlRowStore.Id(page,"config_table_id")!=SqlRowStore.Id(table))throw new InvalidOperationException("页面所属表已变化，请重试。");
            var patch=new Dictionary<string,object?>();ConfigurationMaterializedValues.Page(patch,table);
            if(!ConfigurationMaterializedValues.Same(page,patch)&&await store.UpdateAsync("config_page",SqlRowStore.Id(page),patch,token)!=1)throw new InvalidOperationException("同步页面表名失败。");
        }
    }

    /// <summary>只传播实际提交的名称/排序，不顺带修复未触及字段或整个历史库。</summary>
    private async Task SynchronizeColumnValuesAsync(IReadOnlyDictionary<string,object?> column,IReadOnlyList<Dictionary<string,object?>> fields,IReadOnlySet<string> changed,CancellationToken token)
    {
        if(!changed.Contains("column_name")&&!changed.Contains("sort_no"))return;
        foreach(var field in fields.OrderBy(field=>SqlRowStore.Id(field)))
        {
            var patch=new Dictionary<string,object?>();
            if(changed.Contains("column_name"))patch["config_column_column_name"]=column.GetValueOrDefault("column_name");
            if(changed.Contains("sort_no"))patch["config_column_sort_no"]=column.GetValueOrDefault("sort_no");
            if(!ConfigurationMaterializedValues.Same(field,patch)&&await store.UpdateAsync("config_page_column",SqlRowStore.Id(field),patch,token)!=1)throw new InvalidOperationException("同步页面字段派生值失败。");
        }
    }

    /// <summary>排序工作台的直接更新也复用同事务项目锁及引用校验，不借此调用完整字段修改联动。</summary>
    internal async Task SynchronizeColumnOrderDerivedAsync(long columnId,long project,CancellationToken token)
    {
        if(store.Session.CurrentTransaction is null)throw new InvalidOperationException("字段排序派生同步必须加入当前事务。");
        await LockProjectAsync(project,token);
        var column=await OwnedRowAsync("config_column",columnId,project,token);
        var fields=await ValidateColumnReferencesAsync(column,project,token);
        await SynchronizeColumnValuesAsync(column,fields.PageFields,new HashSet<string>(StringComparer.Ordinal){"sort_no"},token);
    }
}

/// <summary>固定三个物理缓存的赋值；调用方必须已经证明并锁定真实同项目关联，不能使用客户端名称。</summary>
internal static class ConfigurationMaterializedValues
{
    /// <summary>新页面使用已核实目标表名，覆盖复制的历史缓存。</summary>
    internal static void Page(IDictionary<string,object?> values,IReadOnlyDictionary<string,object?> table)=>values["config_table_table_name"]=table.GetValueOrDefault("table_name");
    /// <summary>两个页面字段缓存共用已核实源字段，排序null必须保持null。</summary>
    internal static void PageColumn(IDictionary<string,object?> values,IReadOnlyDictionary<string,object?> column)
    {
        values["config_column_column_name"]=column.GetValueOrDefault("column_name");
        values["config_column_sort_no"]=column.GetValueOrDefault("sort_no");
    }
    /// <summary>创建或换外键后验证实际持久化缓存，不在这里修改写入回执。</summary>
    internal static void RequirePage(IReadOnlyDictionary<string,object?> row,IReadOnlyDictionary<string,object?> table)
    {var expected=new Dictionary<string,object?>();Page(expected,table);if(!Same(row,expected))throw new InvalidOperationException("页面表名缓存必须来自当前真实关联，不能写入客户端派生值。");}
    /// <summary>两个派生值都应与真实活动源字段一致。</summary>
    internal static void RequirePageColumn(IReadOnlyDictionary<string,object?> row,IReadOnlyDictionary<string,object?> column)
    {var expected=new Dictionary<string,object?>();PageColumn(expected,column);if(!Same(row,expected))throw new InvalidOperationException("页面字段缓存必须来自当前真实关联，不能写入客户端派生值。");}
    /// <summary>保留真正null并兼容数据库整数包装类型；空字符串不与null等价。</summary>
    internal static bool Same(IReadOnlyDictionary<string,object?> row,IReadOnlyDictionary<string,object?> expected)=>expected.All(pair=>
        row.TryGetValue(pair.Key,out var value)&&(value is null||pair.Value is null?value is null&&pair.Value is null:
        string.Equals(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture),Convert.ToString(pair.Value,System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal)));
}
