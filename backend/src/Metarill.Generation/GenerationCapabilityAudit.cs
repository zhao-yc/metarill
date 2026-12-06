using System.Text.Json.Serialization;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

internal sealed record GenerationCapabilityGap(
    [property:JsonPropertyName("pageId")]string PageId,
    [property:JsonPropertyName("column")]string Column,
    [property:JsonPropertyName("usage")]string Usage,
    [property:JsonPropertyName("reason")]string Reason)
{
    internal GenerationCheckboxFilterIssue? CheckboxFilterIssue { get; init; }
}

/// <summary>原UI分支恢复后，控件存在不等于后端完成；生成提示和完整包门禁共用同一缺口事实。</summary>
internal static class GenerationCapabilityAudit
{
    /// <summary>审计实际读取用途与固定安全服务依赖，结果不受客户端请求影响。</summary>
    internal static IReadOnlyList<GenerationCapabilityGap> Collect(GenerationModel model)
    {
        var gaps=new List<GenerationCapabilityGap>();
        var pageOnly = new List<GenerationCapabilityGap>();
        foreach(var table in model.Tables)
        foreach(var page in table.Pages)
        {
            var fields = model.Catalog.ConfigPageColumns.Where(field => field.ConfigPageId == page.Source.Id)
                .Select(field => (Mapping: field, Column: model.Catalog.ConfigColumns.Single(column =>
                    column.Id == field.ConfigColumnId && column.ConfigTableId == table.Source.Id))).ToArray();
            // 覆盖可以曾经保存于隐藏字段，完整包仍要定位到具体页面与字段。
            foreach (var (field, source) in fields)
                if (FixedParentRelationCompilation.IsPageOnly(source, field))
                    pageOnly.Add(new(page.Source.Id, source.ColumnName, "detail", FixedParentRelationCompilation.PageOnlyReason));
            if (table.Source.IsFunctionTable == 1)
            {
                foreach (var column in page.DetailColumns)
                {
                    var reason = column.Source.ControlKind switch
                    {
                        "FileLibrary" when column.Type != "string?" => "功能表附件字段须为原字符串数组。",
                        "CascadeTree" => FunctionTableCascadeCompilation.Reason(model,table,page,column),
                        _ => ControlRenderer.Render(model,table,page,column).UnsupportedReason
                    };
                    if (reason is not null) gaps.Add(new(page.Source.Id,column.Source.ColumnName,"detail",reason));
                }
                continue;
            }
            // 完整包逐页证明固定读取、写入及已配置用途；未接线的用途仍明确报告。
            if (NonRedundantReadCompilation.Requires(model, table))
            {
                try
                {
                    _ = NonRedundantReadCompilation.ForPage(model, table, page);
                    RequirePublishedRealm(model, table, page);
                    foreach (var relation in RelationCompilation.ForPage(model, page)) RequirePublishedRealm(model, relation.Target, relation.TargetPage);
                    foreach(var cross in CrossTableWriteCompilation.ForService(model,table,page).Where(plan=>NonRedundantCrossTableSubset.Supports(model,table,page,plan.Read.Source)))foreach(var level in cross.Levels)RequirePublishedRealm(model,level.Read.Target,level.Read.Page);
                    foreach(var tree in CascadeTreeReadCompilation.ForService(model,table,page).Where(plan=>NonRedundantSelfTreeSubset.Supports(model,table,page,plan.Source)))RequirePublishedRealm(model,tree.Target,tree.TargetPage);
                    if(table.Columns.Any(column=>column.Source.ControlKind=="CascadeTree"))foreach(var parent in NonRedundantSelfTreeSubset.ParentTables(model,table,page))if(parent.Source.YzProjectId!=model.Catalog.YzProjectId)throw new InvalidOperationException("非冗余自树父表必须明确发布于包内项目。");
                }
                catch (Exception error) when (error is InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
                { gaps.Add(new(page.Source.Id, "", "runtime", "非冗余固定读取未完成：" + error.Message)); }
            }
            // 隐藏跨表仍参与复制／默认值／钩子；完整证明后才放行，坏链不能借省略页面字段绕过。
            foreach(var source in table.Columns.Where(column=>table.Source.IsRongyu==0&&column.Source.ControlKind=="CascadeTree"&&!page.Readable.Any(read=>read.Source.Id==column.Source.Id)))
                if(NonRedundantCrossTableSubset.Declared(source)&&!NonRedundantCrossTableSubset.Supports(model,table,page,source))
                    gaps.Add(new(page.Source.Id,source.Source.ColumnName,"runtime","非冗余crossTable的实际用途未通过完整包证明，隐藏控件不能绕过门禁。"));
            // R1自树隐藏后仍参与默认值、复制及钩子；逐字段完整审计，不能被有效跨表同伴掩盖。
            foreach(var source in table.Columns.Where(c=>table.Source.IsRongyu==1&&c.Source.ControlKind=="CascadeTree"&&!NonRedundantCrossTableSubset.Declared(c)))
                if(RedundantSelfTreeSubset.Reason(model,table,page) is{} selfGap)gaps.Add(new(page.Source.Id,source.Source.ColumnName,"runtime",selfGap));
            // R1隐藏跨表也会参与默认值、复制和钩子；没有可见跨表承接审计时仍须单独证明。
            if(table.Source.IsRongyu==1&&!page.Readable.Any(NonRedundantCrossTableSubset.Declared)&&table.Columns.Any(NonRedundantCrossTableSubset.Declared)&&RedundantCrossTableSubset.Reason(model,table,page) is{} crossGap)
                gaps.Add(new(page.Source.Id,table.Columns.First(NonRedundantCrossTableSubset.Declared).Source.ColumnName,"runtime",crossGap));
            // 带联接标记的多选缓存即使隐藏来源字段，也必须有明确完整的内部写入证明。
            foreach(var source in table.Columns.Where(column=>table.Source.IsRongyu==1&&column.Source.ControlKind=="MultiSelectPage"))
            {var proof=MultiSelectCompilation.Resolve(model,table,page,source,forService:true);if(proof.Definition is null)gaps.Add(new(page.Source.Id,source.Source.ColumnName,"runtime",proof.Reason!));}
            // 隐藏复选仍参与复制／默认值／依赖变化，不能通过隐藏控件绕过整表写入证明。
            foreach(var source in table.Columns.Where(column=>DatabaseCheckboxCompilation.Generic(table,column)))
            {
                var checkbox=DatabaseCheckboxCompilation.Resolve(model,table,page,source);
                if (checkbox.Definition is not { } definition)
                {
                    gaps.Add(new(page.Source.Id, source.Source.ColumnName, "runtime", checkbox.Reason!)
                    {
                        CheckboxFilterIssue = checkbox.MissingSourceFilterIds is { } missing
                            ? new(page.Source.Id, source.Source.Id, missing)
                            : null
                    });
                    continue;
                }
                try{RequirePublishedRealm(model,table,page);if(definition.Target.Source.YzProjectId!=model.Catalog.YzProjectId||definition.Name.Source.YzProjectId!=model.Catalog.YzProjectId)throw new InvalidOperationException("复选目标表及名称必须明确属于包内项目。");}
                catch(InvalidOperationException error){gaps.Add(new(page.Source.Id,source.Source.ColumnName,"runtime",error.Message));}
            }
            // 原统计声明的类型和可读边界必须在完整包stage创建之前验证。
            _=OriginalListStatisticsCompilation.ForPage(model,table,page);
            if (ManagerCredentialCompilation.Gap(table,page) is {} credentialGap) gaps.Add(new(page.Source.Id,"password","detail",credentialGap));
            // 按表级原始声明审计虚拟级联，不能因模型过滤或本页隐藏而静默跳过运行时缺口。
            foreach(var source in model.Catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Source.Id&&column.IsVirtualColumn!=0&&column.ControlKind=="CascadeTree"))
                gaps.Add(new(page.Source.Id,source.ColumnName,"runtime","级联完整用途必须使用已声明的真实ID列，虚拟控件不能被静默丢弃。"));
            // 虚拟列在模型物理列过滤前存在；固定目录声明不能因该过滤而从Full门禁静默消失。
            foreach(var (field, source) in fields)
            {
                if(source.IsVirtualColumn!=0 && FixedOptionCatalogCompilation.HasDeclaration(source,field))
                    gaps.Add(new(page.Source.Id,source.ColumnName,"detail","固定版本目录必须使用已声明的非联接物理版本字段。"));
                if(source.IsVirtualColumn!=0 && FixedRoleCheckboxCompilation.Declared(source,field))
                    gaps.Add(new(page.Source.Id,source.ColumnName,"detail","MultiCheckBoxDatabase固定角色声明必须使用非联接物理数组字段。"));
                if(source.IsVirtualColumn!=0 && FixedRoleAdminNameCompilation.Declared(table,page,source))
                    gaps.Add(new(page.Source.Id,source.ColumnName,"detail","固定角色后台名称必须使用非联接物理后台ID。"));
            }
            foreach(var column in page.Readable)
                if(ControlRenderer.Render(model,table,page,column).UnsupportedReason is {} reason)
                    gaps.Add(new(page.Source.Id,column.Source.ColumnName,"detail",reason));
            // 普通模型的账号写协调门禁保留；只有工厂冻结快照实际选择了受守卫Service模板才视为已接线。
            if(FixedRoleCheckboxCompilation.RequiresRuntimeCoordination(table,page)&&!TrustedSecurityServiceCompilation.Applies(model,table))
                gaps.Add(new(page.Source.Id,"yz_role_ids","runtime","MultiCheckBoxDatabase 账号角色写入需要受控管理包的后台归属校验和撤权协调。请使用完整管理包。"));
            // 原冗余角色导出本来就是ID数组JSON文本；选择回执与后台名单选导出已有固定投影，不能再以旧假设阻断。
            // 原选择页按辅助名称键搜索；只有同一固定编译计划确认可执行时才解除筛选缺口。
            var names=SelectionNameFilterCompilation.ForPage(model,table,page);
            foreach(var gap in names.Gaps)gaps.Add(new(page.Source.Id,gap.Source.Source.ColumnName,"filter",gap.Reason));
            foreach(var column in page.Searchable.Where(column=>!SelectionNameFilterCompilation.UsesNameInput(model,page,column)&&!SelectionNameFilterCompilation.UsesSourceTextOverride(model,page,column)))
                if(ControlRenderer.RenderFilter(model,page,column).UnsupportedReason is {} reason)
                    gaps.Add(new(page.Source.Id,column.Source.ColumnName,"filter",reason));
        }
        // 可见控件可能已报同一诊断，隐藏字段的定位应补齐而不重复。
        foreach (var gap in pageOnly)
            if (!gaps.Contains(gap)) gaps.Add(gap);
        return gaps;
    }
    /// <summary>完整包的正式权限目录按显式项目发布，不能把生成夹具的空项目当成已授权页面。</summary>
    private static void RequirePublishedRealm(GenerationModel model, TableModel table, PageModel page)
    {
        var project = model.Catalog.YzProjectId;
        if (table.Source.YzProjectId != project || page.Source.YzProjectId != project ||
            !model.Catalog.YzAdminTypes.Any(admin => admin.Id == page.Source.YzAdminTypeId && admin.YzProjectId == project))
            throw new InvalidOperationException("非冗余完整应用的本表、来源页及候选页必须明确属于包内项目和后台。");
    }
}
