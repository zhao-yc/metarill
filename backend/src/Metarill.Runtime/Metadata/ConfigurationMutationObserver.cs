using Metarill.Core.Metadata;
using Metarill.Core.Contracts;
using System.Text.Json;
using Metarill.Core.Persistence;
using Metarill.Core.Security;
using Metarill.Data.Schema;
using Metarill.Runtime.Persistence;

namespace Metarill.Runtime.Metadata;

/// <summary>元数据对象固有联动：创建表补默认字段/页面，新增字段补各页字段，沿原事务执行。</summary>
public sealed partial class ConfigurationMutationObserver(SqlRowStore store,MetadataRegistry registry,IIdGenerator ids):IRecordMutationObserver
{
    public Task BeforeCommitAsync(RecordMutationContext context,CancellationToken cancellationToken=default) =>
        BeforeCommitAsync(context, false, cancellationToken);

    /// <summary>从反查表建页时允许保留服务端生成的原项目范围草稿，配置者仍须在生成前明确调整。</summary>
    internal Task BeforePageCreatedFromTableAsync(RecordMutationContext context, CancellationToken cancellationToken) =>
        BeforeCommitAsync(context, true, cancellationToken);

    private async Task BeforeCommitAsync(RecordMutationContext context, bool fromTable, CancellationToken cancellationToken)
    {
        if(context.IsDelete){await DeleteOwnedMetadata(context,cancellationToken);return;}
        // 保留自定义页路径校验，将其与新增归属检查一起置于原事务及项目锁内。
        if(context.TableName is not ("config_table" or "config_column" or "config_page" or "config_page_column" or "config_custom_page"))return;
        if(store.Session.CurrentTransaction is null||store.Session.CurrentTransaction!=context.Transaction)throw new InvalidOperationException("配置联动必须加入同一事务。");
        if(!registry.Platform.ConfigTables.Any(t=>t.TableName==context.TableName))throw new InvalidOperationException("配置元模型缺少对应表定义。");
        var project=long.Parse(context.ProjectId);
        // 与菜单、字段和索引聚合共享项目锁，保存时不能依据过期引用作出归属判断。
        await LockProjectAsync(project,cancellationToken);
        if(context.TableName=="config_custom_page")
        {
            var custom=await OwnedRowAsync("config_custom_page",context.RecordId,project,cancellationToken);
            if(!MetadataValidation.IsCustomPagePath(SqlRowStore.Text(custom,"page_path")))throw new ArgumentException("自定义页面必须使用合法的内部路由。");
            await ValidateAdminTypeAsync(custom,project,true,cancellationToken);
            if (SqlRowStore.Id(custom, "config_first_menu_id") is > 0 and var directory)
                await ConfigurationCustomPageReferenceRules.RequireDirectoryAsync(store, project,
                    SqlRowStore.Id(custom, "yz_admin_type_id"), directory, cancellationToken);
            await ValidateMenusAsync("config_custom_page_id",custom,project,cancellationToken);
            return;
        }
        if(context.TableName=="config_page_column")
        {
            await ValidatePageColumnAsync(context,project,cancellationToken);
            return;
        }
        await ValidateAndNormalize(context,project,cancellationToken,fromTable);
        if(context.TableName=="config_table")
        {
            var table=(await store.ReadAsync("config_table",new Dictionary<string,object?>{{"id",context.RecordId}},cancellationToken)).Single();
            var view = ConfigurationPageDefaults.IsView(table);
            // 视图仅保留标准ID映射，避免假设投影含有实体表的其它系统列。
            if (context.IsCreate && !ConfigurationPageDefaults.IsFunctionTable(table))
            {
                var existing=await store.ReadAsync("config_column",new Dictionary<string,object?>{{"config_table_id",context.RecordId}},cancellationToken);
                var nextSort=existing.Count==0?0:existing.Max(row=>Convert.ToInt32(row.GetValueOrDefault("sort_no")??0));
                foreach(var (name,label,type) in new[]{("id","标识","int64"),("name","名称","string"),("yz_project_id","项目","int64"),("insert_time","创建时间","datetime"),("update_time","修改时间","datetime"),("insert_manager_id","创建账号","int64"),("update_manager_id","修改账号","int64"),("delete_no","删除时间","datetime")})
                {
                    if (view && name != "id" || existing.Any(c => SqlRowStore.Text(c, "column_name") == name)) continue;
                    // 系统字段同样使用已发布元模型的必填默认值，并在已有排序后顺序追加。
                    nextSort=checked(nextSort+10);
                    var values=new Dictionary<string,object?>{{"id",ids.NextId()},{"config_table_id",context.RecordId},{"config_table_name",SqlRowStore.Text(table,"name")},{"column_name",name},{"name",label},{"logical_type",type},{"column_type",type},{"column_length",type=="string"?"255":""},{"is_db_not_null",name=="id"?1:0},{"yz_project_id",project},{"sort_no",nextSort}};
                    ConfigurationColumnDefaults.Fill(values,registry.Platform);
                    await store.InsertAsync("config_column",values,cancellationToken);
                }
            }
            var pages=await store.ReadAsync("config_page",new Dictionary<string,object?>{{"config_table_id",context.RecordId}},cancellationToken);
            if(context.IsCreate||context.SubmittedFields.ContainsKey("table_name"))
                await SynchronizeTableNameAsync(table,pages,project,cancellationToken);
            long? initializedPage=null;
            if(context.IsCreate&&pages.Count==0)
            {
                var pageId=ids.NextId();var admin=table.GetValueOrDefault("yz_admin_type_id")??(await store.ReadAsync("yz_admin_type",new Dictionary<string,object?>{{"yz_project_id",project}},cancellationToken)).FirstOrDefault()?.GetValueOrDefault("id")??throw new InvalidOperationException("请先为当前项目配置后台类型。");
                var values = new Dictionary<string, object?>
                {
                    ["id"] = pageId, ["config_table_id"] = context.RecordId,
                    ["config_table_table_name"] = SqlRowStore.Text(table, "table_name"), ["name"] = SqlRowStore.Text(table, "name"),
                    ["yz_project_id"] = project, ["yz_admin_type_id"] = admin, ["page_size"] = 20
                };
                ConfigurationPageDefaults.ApplyForTable(values, table);
                await store.InsertAsync("config_page", values, cancellationToken);
                initializedPage=pageId;
            }
            await ValidateAndCreatePageFields(context.RecordId,project,false,cancellationToken);
            if(initializedPage is{} defaultPage)await InitializePageFieldsAsync(defaultPage,project,cancellationToken);
        }
        if(context.TableName=="config_column")
        {
            var column=(await store.ReadAsync("config_column",new Dictionary<string,object?>{{"id",context.RecordId}},cancellationToken)).Single();
            await ValidateAndCreatePageFields(SqlRowStore.Id(column,"config_table_id"),project,context.IsCreate,cancellationToken,newColumnId:context.IsCreate?context.RecordId:null);
        }
        if(context.TableName=="config_page")
        {
            var page=(await store.ReadAsync("config_page",new Dictionary<string,object?>{{"id",context.RecordId}},cancellationToken)).Single();
            // 普通新增页和复制页按已提交的映射校验，从表建页在全部字段初始化后校验。
            await ValidateAndCreatePageFields(SqlRowStore.Id(page,"config_table_id"),project,false,cancellationToken,pageId:context.RecordId);
            if(context.IsCreate&&!fromTable)
                await ConfigurationCascadeRules.RequireNewDictionaryPageAsync(store,project,context.RecordId,cancellationToken);
        }
    }
    /// <summary>对象规则在生成写入的同一事务里校验；失败回滚刚写入的记录。</summary>
    private async Task ValidateAndNormalize(RecordMutationContext context,long project,CancellationToken token,bool fromTable=false)
    {
        var row=await OwnedRowAsync(context.TableName,context.RecordId,project,token);
        if(context.TableName=="config_table")
        {
            var name=SqlRowStore.Text(row,"table_name");Metarill.Core.Metadata.MetadataValidation.RequireIdentifier(name);
            if((await store.ReadAsync("config_table",new Dictionary<string,object?>{{"yz_project_id",project},{"table_name",name}},token)).Count!=1)throw new InvalidOperationException("同项目表名不能重复。");
            await ValidateAdminTypeAsync(row,project,false,token);
            return;
        }
        var tableId=SqlRowStore.Id(row,"config_table_id");
        var tables=await store.ReadAsync("config_table",new Dictionary<string,object?>{{"id",tableId},{"yz_project_id",project}},token);
        if(tables.Count!=1)throw new UnauthorizedAccessException("所属表不属于当前项目。");
        if(context.TableName=="config_page")
        {
            if(context.IsCreate||context.SubmittedFields.ContainsKey("config_table_id"))
                ConfigurationMaterializedValues.RequirePage(row,tables[0]);
            await ValidateAdminTypeAsync(row,project,true,token);
            var table = MetadataRepository.DecodeRow<TableMetadata>(tables[0]);
            var changedTable = context.IsCreate || context.SubmittedFields.ContainsKey("config_table_id");
            // 浏览和导出沿原入口；视图页保存的标准写入开关使用生成时的同一规则。
            if (table.IsView == 1 && ReadOnlyViewPagePolicy.HasWriteActions(MetadataRepository.DecodeRow<PageMetadata>(row),
                    changedTable ? null : context.SubmittedFields.Keys.ToHashSet(StringComparer.Ordinal)))
                throw new BusinessRuleException("只读数据库视图的页面须关闭新增、修改、删除、复制和导入。");
            if (changedTable || context.SubmittedFields.ContainsKey("read_only_condition"))
                ConfigurationPageReadOnlyRules.RequireDefinition(SqlRowStore.Text(row, "read_only_condition"));
            var changedOrder = changedTable || context.SubmittedFields.ContainsKey("order_by");
            var changedCondition = changedTable || context.SubmittedFields.ContainsKey("where_sql");
            if (changedOrder || changedCondition)
                await ConfigurationPageQueryRules.RequireValidAsync(store, project, tableId,
                    table,
                    changedOrder ? SqlRowStore.Text(row, "order_by") : "",
                    changedCondition ? SqlRowStore.Text(row, "where_sql") : "",
                    fromTable && context.IsCreate, token);
            if (context.IsCreate)
            {
                if (await ConfigurationCascadeRules.CheckNewCascadeSourcePageAsync(store, project, table,
                    row, fromTable, token) is { } cascadeScope)
                    await SaveInheritedScopeAsync(cascadeScope);
                if (await ConfigurationJoinRules.CheckNewPageAsync(store, project, table, context.RecordId,
                    fromTable, token) is { } joinScope)
                    await SaveInheritedScopeAsync(joinScope);
            }
            var layout = await ValidatePageFieldsAsync(row, project, table,
                changedTable || context.SubmittedFields.ContainsKey("is_not_generate_detail_page"), token);
            // 只归一明确写入的布局；普通改名不重写历史配置，失败仍由原事务整笔回滚。
            if(context.IsCreate||context.SubmittedFields.ContainsKey("detail_layout"))
                if(await store.UpdateAsync("config_page",context.RecordId,new Dictionary<string,object?>{{"detail_layout",JsonSerializer.Serialize(layout,JsonDefaults.Options)}},token)!=1)
                    throw new InvalidOperationException("详情布局保存未命中当前页面。");
            await ValidateMenusAsync("config_page_id",row,project,token);
            return;

            // 默认范围的补齐继续在原建页事务内完成，普通建页和复制仍校验各自实际保存的条件。
            async Task SaveInheritedScopeAsync(string condition)
            {
                await ConfigurationPageQueryRules.RequireValidAsync(store, project, tableId, table, "", condition, false, token);
                var patch = new Dictionary<string, object?> { ["where_sql"] = condition };
                if (await store.UpdateAsync("config_page", context.RecordId, patch, token) != 1)
                    throw new InvalidOperationException("来源页归属保存未命中当前页面。");
                row["where_sql"] = condition;
            }
        }
        var references=await ValidateColumnReferencesAsync(row,project,token);
        var column=SqlRowStore.Text(row,"column_name");Metarill.Core.Metadata.MetadataValidation.RequireIdentifier(column);
        if (context.IsCreate || context.SubmittedFields.ContainsKey("visible_condition"))
            ConfigurationFieldVisibilityRules.RequireDefinition(column, SqlRowStore.Text(row, "visible_condition"));
        if((await store.ReadAsync("config_column",new Dictionary<string,object?>{{"config_table_id",tableId},{"column_name",column}},token)).Count!=1)throw new InvalidOperationException("同表字段名不能重复。");
        var originalType=SqlRowStore.Text(row,"logical_type");
        var cascade = SqlRowStore.Text(row, "control_kind") == "CascadeTree";
        var physicalType = SqlRowStore.Text(row, "column_type");
        var typeDeclaration = MetadataRepository.DecodeRow<ColumnMetadata>(row);
        var type = MetadataColumnTypePolicy.Resolve(column, originalType, physicalType, context.IsCreate,
            context.SubmittedFields.ContainsKey("logical_type"), context.SubmittedFields.ContainsKey("column_type"), allowTextCascadeLeaf: cascade,
            allowInt32FormParameter: ConfigurationPageDefaults.IsFunctionTable(tables[0]),
            allowInt32CascadeParent: await ConfigurationCascadeRules.CanKeepInt32ParentAsync(
                store, project, typeDeclaration, token),
            crossScalarIdentifierType: await ConfigurationJoinRules.ReadCrossScalarIdentifierTypeAsync(store, project, typeDeclaration, token));
        var normalization = new Dictionary<string, object?>();
        if (string.Equals(physicalType, "decimal", StringComparison.OrdinalIgnoreCase))
        {
            int? StoredNumber(string key) => row.GetValueOrDefault(key) is { } value ? Convert.ToInt32(value) : null;
            var length = SqlRowStore.Text(row, "column_length");
            var precision = StoredNumber("precision");
            var scale = StoredNumber("scale");
            var shape = DecimalColumnShape.FromSubmission(physicalType, length, precision, scale, context.IsCreate,
                context.SubmittedFields.ContainsKey("column_length"), context.SubmittedFields.ContainsKey("precision"),
                context.SubmittedFields.ContainsKey("scale"));
            if (shape is { } decimalShape)
            {
                type = MetadataColumnTypePolicy.Resolve(column, "decimal", physicalType, context.IsCreate, true, false);
                if (length != decimalShape.ColumnLength) normalization["column_length"] = decimalShape.ColumnLength;
                if (precision != decimalShape.Precision) normalization["precision"] = decimalShape.Precision;
                if (scale != decimalShape.Scale) normalization["scale"] = decimalShape.Scale;
            }
        }
        MetadataColumnTypePolicy.RequirePointDefault(type, SqlRowStore.Text(row, "default_value"));
        if (references.HasEnabledIndex && context.SubmittedFields.Keys.Any(key =>
                key is "logical_type" or "column_type" or "column_length"))
        {
            // 先处理已有索引，再改变字段的存储类型，避免保存出无法同步的配置。
            var indexColumn = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            indexColumn.LogicalType = type;
            if (!MySqlSchemaPlanner.SupportsFullColumnIndex(indexColumn))
                throw new BusinessRuleException($"字段 {column} 仍被启用的普通索引引用，请先调整该索引。");
        }
        NormalizeEmptyStringDefault(context, row, type, normalization);
        await ValidateCascadeColumnAsync(context, project, tables[0], row, type, cascade, token);
        var controlKind = SqlRowStore.Text(row, "control_kind");
        var bindingChanged = context.IsCreate || context.SubmittedFields.Keys.Any(key =>
            key is "control_kind" or "control_detail" or "link_config_page_id" or "link_config_table_id" or "join_table");
        if (ConfigurationSelectionRules.Applies(controlKind) && bindingChanged)
        {
            var selection = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            selection.LogicalType = type;
            await ValidateRelationOptionsAsync(references.PageFields, "选择控件",
                detail => ConfigurationSelectionRules.ValidateAsync(store, project, selection, detail, token));
        }
        if (controlKind == "List" && (bindingChanged || context.SubmittedFields.ContainsKey("column_name")))
        {
            var configuration = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            configuration.LogicalType = type;
            await ValidateRelationOptionsAsync(references.PageFields, "下拉列表",
                detail => ConfigurationListRules.ValidateAsync(store, project, configuration, detail, token));
        }
        if (controlKind == "MultiCheckBoxDatabase" && (bindingChanged || context.SubmittedFields.Keys.Any(key =>
            key is "column_name" or "logical_type" or "column_type" or "column_length" or "is_join_column" or "is_virtual_column")))
        {
            var configuration = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            configuration.LogicalType = type;
            var owner = MetadataRepository.DecodeRow<TableMetadata>(tables[0]);
            await ValidateRelationOptionsAsync(references.PageFields, "数据库复选",
                detail => ConfigurationCheckboxRules.ValidateAsync(store, project, owner, configuration, detail, token));
        }
        // 无关配置编辑不能从空物理类型重推逻辑类型，也不追加无效果的类型写入。
        if (!string.Equals(type, originalType, StringComparison.Ordinal)) normalization["logical_type"] = type;
        if (normalization.Count > 0 && await store.UpdateAsync("config_column", context.RecordId, normalization, token) != 1)
            throw new InvalidOperationException("同步字段类型与精度失败。");
        if (!context.IsCreate && context.SubmittedFields.Keys.Any(key =>
            key is "logical_type" or "column_type" or "control_kind" or "is_join_column"))
            await RequireConditionTypesAsync(project, tableId,
                MetadataRepository.DecodeRow<TableMetadata>(tables[0]), column, token);
        // 列改型或切换筛选控件后，仍启用的页面默认值须与首次列表请求一致。
        if (!context.IsCreate && !ConfigurationPageDefaults.IsFunctionTable(tables[0]) &&
            context.SubmittedFields.Keys.Any(key => key is "logical_type" or "column_type" or "control_kind" or "filter_control_kind"))
        {
            var definition = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            definition.LogicalType = type;
            foreach (var field in references.PageFields)
                MetadataFilterDefault.Validate(definition, MetadataRepository.DecodeRow<PageColumnMetadata>(field));
        }
        var changed = context.SubmittedFields.Keys.ToHashSet(StringComparer.Ordinal);
        var changesFormShape = changed.Overlaps(["logical_type", "column_type", "column_name", "control_kind", "is_join_column"]);
        if (!context.IsCreate && (changesFormShape || changed.Contains("default_value")))
        {
            var owner = MetadataRepository.DecodeRow<TableMetadata>(tables[0]);
            var definition = MetadataRepository.DecodeRow<ColumnMetadata>(row);
            definition.LogicalType = type;
            foreach (var field in references.PageFields)
            {
                var mapping = MetadataRepository.DecodeRow<PageColumnMetadata>(field);
                if (!changesFormShape && MetadataFormDefault.HasOverride(mapping)) continue;
                var page = MetadataRepository.DecodeRow<PageMetadata>(references.Pages[SqlRowStore.Id(field, "config_page_id")]);
                await ConfigurationFormDefaultRules.RequireAsync(store, owner, page, definition, mapping, token);
            }
        }
        await SynchronizeColumnValuesAsync(row, references.PageFields, changed, token);
        await SynchronizeIndexColumnValuesAsync(row, references.IndexFields, changed, token);
    }

    /// <summary>旧表单重复提交空白时保留已导入的标志，显式清空或改用其他默认值时同步撤销。</summary>
    private static void NormalizeEmptyStringDefault(RecordMutationContext context, Dictionary<string, object?> row,
        string type, Dictionary<string, object?> normalization)
    {
        const string flag = "is_empty_string_default";
        if (!row.TryGetValue(flag, out var value) || value is null || Convert.ToInt32(value) == 0) return;
        var column = MetadataRepository.DecodeRow<ColumnMetadata>(row);
        if (column.IsEmptyStringDefault == 1 && (column.DefaultValue.Length != 0 ||
            context.SubmittedFields.TryGetValue("default_value", out var submitted) && submitted is null ||
            !MetadataColumnTypePolicy.SupportsEmptyStringDefault(column, type)))
        {
            row[flag] = normalization[flag] = 0;
            return;
        }
        MetadataColumnTypePolicy.RequireEmptyStringDefault(column, type);
    }

    /// <summary>字段归一化后，所有引用入口共用当前事务中同一份实际字段。</summary>
    private async Task RequireConditionTypesAsync(long project, long tableId, TableMetadata table, string name, CancellationToken token)
    {
        var declared = await ConfigurationPageQueryRules.ReadDeclaredColumnsAsync(store, project, tableId, token);
        var columns = ConfigurationPageQueryRules.QueryableColumns(table, declared)
            .ToDictionary(column => column.ColumnName, StringComparer.Ordinal);
        if (!columns.ContainsKey(name)) return;
        if (table.IsFunctionTable == 0)
            await ConfigurationPageQueryRules.RequireValidAfterColumnShapeChangeAsync(store, project, tableId, columns, name, token);
        await new ConfigurationRelationConditionChange(store, project, table, columns, name, token,
            declaredColumns: declared).RequireCompatibleAsync();
    }

    /// <summary>验证变更后的表级配置和同事务锁定的活动覆盖，保留每页原始明细。</summary>
    private static async Task ValidateRelationOptionsAsync(IReadOnlyList<Dictionary<string, object?>> references,
        string label, Func<string?, Task> validate)
    {
        await validate(null);
        foreach (var reference in references)
        {
            var detail = SqlRowStore.Text(reference, "control_detail");
            if (string.IsNullOrWhiteSpace(detail)) continue;
            try { await validate(detail); }
            catch (BusinessRuleException error)
            {
                throw new BusinessRuleException($"页面 {SqlRowStore.Text(reference, "config_page_id")} 的{label}配置冲突。{error.Message}");
            }
        }
    }

    /// <summary>统一锁定项目，和菜单及索引工作台的聚合写入串行校验。</summary>
    private async Task LockProjectAsync(long project,CancellationToken token)
    {
        if((await store.ReadForUpdateAsync("yz_project",new Dictionary<string,object?>{{"id",project}},token)).Count!=1)
            throw new UnauthorizedAccessException("当前元数据项目不存在。");
    }
    /// <summary>关联对象必须活动且属于同一项目，不能凭合法ID跨项目迁移。</summary>
    private async Task<Dictionary<string,object?>> OwnedRowAsync(string table,long id,long project,CancellationToken token)
        => (await store.ReadForUpdateAsync(table,new Dictionary<string,object?>{{"id",id},{"yz_project_id",project}},token)).SingleOrDefault()
            ??throw new UnauthorizedAccessException("配置引用不存在或不属于当前项目。");
    /// <summary>页面必须有明确后台；表的可选后台一旦指定也必须属于当前项目。</summary>
    private async Task ValidateAdminTypeAsync(IReadOnlyDictionary<string,object?> row,long project,bool required,CancellationToken token)
    {
        if(row.GetValueOrDefault("yz_admin_type_id") is not{} admin)
        {
            if(required)throw new InvalidOperationException("页面必须选择当前项目的后台类型。");
            return;
        }
        await OwnedRowAsync("yz_admin_type",Convert.ToInt64(admin),project,token);
    }
    /// <summary>页面换表检查现有归属，启用生成详情时核对映射当前生效的默认值。</summary>
    private async Task<DetailLayoutConfiguration> ValidatePageFieldsAsync(Dictionary<string, object?> page, long project,
        TableMetadata owner, bool validateFormDefaults, CancellationToken token)
    {
        var table = SqlRowStore.Id(page, "config_table_id");
        var layout = DetailLayoutConfiguration.Parse(SqlRowStore.Text(page, "detail_layout"));
        var definition = validateFormDefaults ? MetadataRepository.DecodeRow<PageMetadata>(page) : null;
        foreach(var field in await store.ReadForUpdateAsync("config_page_column",new Dictionary<string,object?>{{"config_page_id",SqlRowStore.Id(page)}},token))
        {
            RequireProject(field,project);layout.RequireGroup(SqlRowStore.Text(field,"detail_group_key"));
            var column=await OwnedRowAsync("config_column",SqlRowStore.Id(field,"config_column_id"),project,token);
            if(SqlRowStore.Id(column,"config_table_id")!=table)throw new InvalidOperationException("页面已有字段属于其他表，不能直接修改页面所属表。");
            if (definition is not null)
                await ConfigurationFormDefaultRules.RequireAsync(store, owner, definition,
                    MetadataRepository.DecodeRow<ColumnMetadata>(column), MetadataRepository.DecodeRow<PageColumnMetadata>(field), token);
        }
        return layout;
    }
    /// <summary>页面换后台时不能留下无法导航的菜单；所有引用均必须同项目同后台。</summary>
    private async Task ValidateMenusAsync(string field,IReadOnlyDictionary<string,object?> page,long project,CancellationToken token)
    {
        foreach(var menu in await store.ReadForUpdateAsync("config_menu",new Dictionary<string,object?>{{field,SqlRowStore.Id(page)}},token))
        {
            RequireProject(menu,project);
            if(SqlRowStore.Id(menu,"yz_admin_type_id")!=SqlRowStore.Id(page,"yz_admin_type_id"))throw new InvalidOperationException("页面仍被其他后台的菜单引用，不能直接修改页面后台类型。");
        }
    }
    /// <summary>字段换表前核验页面与索引聚合，不能让原字段引用跨表或跨项目。</summary>
    private async Task<(List<Dictionary<string, object?>> PageFields, List<Dictionary<string, object?>> IndexFields,
        bool HasEnabledIndex, Dictionary<long, Dictionary<string, object?>> Pages)>
        ValidateColumnReferencesAsync(IReadOnlyDictionary<string,object?> column,long project,CancellationToken token)
    {
        var table=SqlRowStore.Id(column,"config_table_id");var id=SqlRowStore.Id(column);
        // 先只读发现全部异常归属，再锁自己的引用；不能先锁其他项目的损坏记录。
        var fields=await store.ReadAsync("config_page_column",new Dictionary<string,object?>{{"config_column_id",id}},token);
        var indexes=await store.ReadAsync("config_index_column",new Dictionary<string,object?>{{"config_column_id",id}},token);
        foreach(var field in fields)
        {
            RequireProject(field,project);
            var page=(await store.ReadAsync("config_page",new Dictionary<string,object?>{{"id",SqlRowStore.Id(field,"config_page_id")},{"yz_project_id",project}},token)).SingleOrDefault();
            if(page is null||SqlRowStore.Id(page,"config_table_id")!=table)throw new InvalidOperationException("字段仍被原表页面引用，不能直接修改字段所属表。");
        }
        foreach(var field in indexes)
        {
            RequireProject(field,project);
            var index=(await store.ReadAsync("config_index",new Dictionary<string,object?>{{"id",SqlRowStore.Id(field,"config_index_id")},{"yz_project_id",project}},token)).SingleOrDefault();
            if(index is null||SqlRowStore.Id(index,"config_table_id")!=table)throw new InvalidOperationException("字段仍被原表索引引用，不能直接修改字段所属表。");
        }
        var locked=new List<Dictionary<string,object?>>();
        var pages = new Dictionary<long, Dictionary<string, object?>>();
        foreach(var discovered in fields.OrderBy(field=>SqlRowStore.Id(field)))
        {
            var field=await OwnedRowAsync("config_page_column",SqlRowStore.Id(discovered),project,token);
            if(SqlRowStore.Id(field,"config_column_id")!=id)throw new InvalidOperationException("页面字段关联已变化，请重试。");
            var page=await OwnedRowAsync("config_page",SqlRowStore.Id(field,"config_page_id"),project,token);
            if(SqlRowStore.Id(page,"config_table_id")!=table)throw new InvalidOperationException("字段仍被原表页面引用，不能直接修改字段所属表。");
            pages.TryAdd(SqlRowStore.Id(page), page);
            locked.Add(field);
        }
        var lockedIndexFields = new List<Dictionary<string, object?>>();
        var hasEnabledIndex = false;
        foreach(var discovered in indexes.OrderBy(field=>SqlRowStore.Id(field)))
        {
            var field=await OwnedRowAsync("config_index_column",SqlRowStore.Id(discovered),project,token);
            if(SqlRowStore.Id(field,"config_column_id")!=id)throw new InvalidOperationException("索引字段关联已变化，请重试。");
            var index=await OwnedRowAsync("config_index",SqlRowStore.Id(field,"config_index_id"),project,token);
            if(SqlRowStore.Id(index,"config_table_id")!=table)throw new InvalidOperationException("字段仍被原表索引引用，不能直接修改字段所属表。");
            hasEnabledIndex |= !index.TryGetValue("is_enabled", out var enabled) || MetadataWorkbenchRules.StoredFlag(enabled) != 0;
            lockedIndexFields.Add(field);
        }
        return (locked, lockedIndexFields, hasEnabledIndex, pages);
    }
    /// <summary>从属记录按真实归属校验，过滤查询不能掩盖已存在的跨项目引用。</summary>
    private static void RequireProject(IReadOnlyDictionary<string,object?> row,long project)
    {
        if(SqlRowStore.Text(row,"yz_project_id")!=project.ToString(System.Globalization.CultureInfo.InvariantCulture))throw new UnauthorizedAccessException("配置从属记录属于其他项目。");
    }
    /// <summary>删除配置只清理所属元数据；真实数据库删表删列须另行制定结构变更计划。</summary>
    private async Task DeleteOwnedMetadata(RecordMutationContext context,CancellationToken token)
    {
        if(context.TableName is not ("config_table" or "config_column" or "config_page" or "config_custom_page"))return;
        if(store.Session.CurrentTransaction is null||store.Session.CurrentTransaction!=context.Transaction)throw new InvalidOperationException("配置删除联动必须在同一事务内。");
        var project=long.Parse(context.ProjectId);
        await LockProjectAsync(project,token);
        async Task DeleteRows(string table,string field,long id)
        {
            // 整表及页面删除沿用当前项目过滤。字段删除继续检测其直接归属异常。
            var filters = new Dictionary<string, object?> { [field] = id };
            if (context.TableName != "config_column") filters["yz_project_id"] = project;
            var rows = await store.ReadForUpdateAsync(table, filters, token);
            foreach (var row in rows) RequireProject(row, project);
            foreach (var row in rows.OrderBy(row => SqlRowStore.Id(row)))
            {
                var affected = await store.UpdateAsync(table, SqlRowStore.Id(row),
                    new Dictionary<string, object?> { ["delete_no"] = BusinessCalendar.Now }, token);
                if (affected != 1) throw new InvalidOperationException("从属配置逻辑删除失败。");
            }
        }
        if(context.TableName=="config_custom_page")await DeleteRows("config_menu","config_custom_page_id",context.RecordId);
        if(context.TableName=="config_column")
        {
            // 与原V8一致：活动索引字段本身就是引用，不因父索引禁用、软删或缺失而放行。
            await RequireColumnNotIndexedAsync(context.RecordId,token);
            await DeleteRows("config_page_column", "config_column_id", context.RecordId);
        }
        var deletedTable = context.TableName == "config_table" ? (long?)context.RecordId : null;
        // 先核对全部直接从属字段，再读取同项目的选择引用，项目筛选不能掩盖跨项目损坏数据。
        var columns = deletedTable is { } ownerId
            ? await store.ReadForUpdateAsync("config_column", new Dictionary<string, object?> { ["config_table_id"] = ownerId }, token)
            : [];
        foreach (var column in columns) RequireProject(column, project);
        var pageIds = context.TableName == "config_page" ? new[] { context.RecordId } : deletedTable is { } tableId
            ? (await store.ReadForUpdateAsync("config_page", new Dictionary<string, object?>
                { ["config_table_id"] = tableId, ["yz_project_id"] = project }, token)).Select(row => SqlRowStore.Id(row)).ToArray()
            : [];
        // 先阻止外部悬空引用，再清理附属记录；失败会与主记录软删一起回滚。
        await ConfigurationSelectionRules.RequireDeletablePagesAsync(store, project, pageIds, deletedTable, token);
        foreach(var pageId in pageIds)
        {
            await DeleteRows("config_page_column","config_page_id",pageId);await DeleteRows("config_button","config_page_id",pageId);
            await DeleteRows("config_menu","config_page_id",pageId);await DeleteRows("config_child","parent_config_page_id",pageId);await DeleteRows("config_child","child_config_page_id",pageId);
        }
        if(context.TableName=="config_table")
        {
            // 整表删除先解除本表自有索引，再逐列使用同一规则；不能借table上下文跳过残存外部引用。
            // 先读全部直接从属再核归属，项目条件不能隐藏既有的跨项目损坏引用。
            var indexes=await store.ReadForUpdateAsync("config_index",new Dictionary<string,object?>{{"config_table_id",context.RecordId}},token);
            foreach(var index in indexes)RequireProject(index,project);
            foreach(var index in indexes.OrderBy(row=>SqlRowStore.Id(row)))
            {
                var indexId=SqlRowStore.Id(index);
                var fields=await store.ReadForUpdateAsync("config_index_column",new Dictionary<string,object?>{{"config_index_id",indexId}},token);
                foreach(var field in fields)RequireProject(field,project);
                foreach(var field in fields.OrderBy(row=>SqlRowStore.Id(row)))
                    await store.UpdateAsync("config_index_column",SqlRowStore.Id(field),new Dictionary<string,object?>{{"delete_no",BusinessCalendar.Now}},token);
                await store.UpdateAsync("config_index",indexId,new Dictionary<string,object?>{{"delete_no",BusinessCalendar.Now}},token);
            }
            foreach(var column in columns.OrderBy(row=>SqlRowStore.Id(row)))await RequireColumnNotIndexedAsync(SqlRowStore.Id(column),token);
            foreach(var column in columns.OrderBy(row=>SqlRowStore.Id(row)))
                await store.UpdateAsync("config_column",SqlRowStore.Id(column),new Dictionary<string,object?>{{"delete_no",BusinessCalendar.Now}},token);
            await DeleteRows("config_page","config_table_id",context.RecordId);
        }
    }
    /// <summary>在同一事务的项目锁后当前读活动引用；不级联删索引，不用父索引状态隐藏悬空引用。</summary>
    private async Task RequireColumnNotIndexedAsync(long columnId,CancellationToken token)
    {
        // 仓储按已发布列生成参数化WHERE、活动行过滤及FOR UPDATE；原事务失败时包括源软删一起回滚。
        var references=await store.ReadForUpdateAsync("config_index_column",new Dictionary<string,object?>{{"config_column_id",columnId}},token);
        if(references.Count!=0)throw new InvalidOperationException("字段已被索引引用，请先调整或删除该索引。");
    }

    /// <summary>只供新表默认页与显式从表建页初始化；调用者必须已经在同一项目事务内创建目标页。</summary>
    internal async Task<IReadOnlyList<long>> InitializePageFieldsAsync(long pageId,long project,CancellationToken cancellationToken=default)
    {
        if(store.Session.CurrentTransaction is null)throw new InvalidOperationException("页面字段初始化必须加入创建事务。");
        await LockProjectAsync(project,cancellationToken);
        var page=await OwnedRowAsync("config_page",pageId,project,cancellationToken);
        var table=await OwnedRowAsync("config_table",SqlRowStore.Id(page,"config_table_id"),project,cancellationToken);
        var created=await ValidateAndCreatePageFields(SqlRowStore.Id(table),project,true,cancellationToken,pageId:pageId);
        await ConfigurationCascadeRules.RequireNewDictionaryPageAsync(store,project,pageId,cancellationToken);
        return created;
    }
    /// <summary>保留归属校验；新列仅创建自己的映射，普通页与Update不补历史洞；显式初始化固定show=true。</summary>
    private async Task<IReadOnlyList<long>> ValidateAndCreatePageFields(long tableId,long project,bool createMissing,CancellationToken cancellationToken,long? pageId=null,long? newColumnId=null)
    {
        // 页数必须是项目锁后的活动集合，不能沿用RR旧快照来决定第3页之后的显示默认值。
        var pages=await store.ReadForUpdateAsync("config_page",new Dictionary<string,object?>{{"config_table_id",tableId}},cancellationToken);
        var columns=await store.ReadForUpdateAsync("config_column",new Dictionary<string,object?>{{"config_table_id",tableId}},cancellationToken);
        var created=new List<long>();
        foreach(var column in columns)RequireProject(column,project);
        var columnIds=columns.Select(column=>SqlRowStore.Id(column)).ToHashSet();
        if(newColumnId is{} createdId&&(!createMissing||!columnIds.Contains(createdId)))throw new InvalidOperationException("新增页面字段缺少本次活动源列。");
        var columnsToCreate=newColumnId is{} id?columns.Where(column=>SqlRowStore.Id(column)==id):columns;
        foreach(var page in pages.Where(p=>pageId is null||SqlRowStore.Id(p)==pageId))
        {
            RequireProject(page,project);
            var existing=await store.ReadForUpdateAsync("config_page_column",new Dictionary<string,object?>{{"config_page_id",SqlRowStore.Id(page)}},cancellationToken);
            foreach(var field in existing)
            {
                RequireProject(field,project);
                if(!columnIds.Contains(SqlRowStore.Id(field,"config_column_id")))throw new InvalidOperationException("页面已有字段不属于当前表，不能自动补充配置。");
            }
            // 普通保存只校验；不能复活已软删映射，也不能把其它列自动加入现有页面。
            if(!createMissing)continue;
            var configured=existing.Select(field=>SqlRowStore.Id(field,"config_column_id")).ToHashSet();
            var missing=columnsToCreate.Where(column=>!configured.Contains(SqlRowStore.Id(column))).ToArray();
            var show=newColumnId is null||pages.Count<=2;
            foreach(var column in missing)
            {
                var fieldId=ids.NextId();var values=ConfigurationPageFieldDefaults.BuildPageField(fieldId,page,column,project,show);
                await store.InsertAsync("config_page_column",values,cancellationToken);
                created.Add(fieldId);
            }
        }
        return created;
    }
}
