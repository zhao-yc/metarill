using System.Text.Json;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

internal sealed record FixedRoleAdminNameModel(ColumnModel Source, TableModel Admins)
{
    internal const string Alias = "yzAdminTypeName", Property = "YzAdminTypeName";
}
internal sealed record FixedRoleAdminNameResult(bool Declared, FixedRoleAdminNameModel? Definition, string? Reason);

/// <summary>只证明原角色及配置页后台名称的固定归属图，不恢复冗余物理列或解释任意联接SQL。</summary>
internal static class FixedRoleAdminNameCompilation
{
    internal const string RoleTable = "1692532858499969026", RolePage = "1692532858529329154", AdminColumn = "1692533179766878209";
    internal const string AdminTable = "1696799308939239425", AdminPage = "1696799309006348290";

    internal const string ConfigurationTable="6191080026669056",ConfigurationTablePage="6191083005411328";
    internal const string ConfigurationPageTable="6191173858623488",ConfigurationRootPage="6191175925956608",ConfigurationChildPage="1868973685063311361",ConfigurationSelectionPage="1869016706289577986";

    /// <summary>固定原页按表／页／来源列共同定位；重命名或改ID仍需报告缺口。</summary>
    private static string? SourceColumn(TableModel table,PageModel page)=>(table.Source.Id,table.Source.TableName,page.Source.Id) switch
    {
        (RoleTable,"yz_role",RolePage)=>AdminColumn,
        (ConfigurationTable,"config_table",ConfigurationTablePage)=>"2200000000000000087",
        (ConfigurationPageTable,"config_page",ConfigurationRootPage or ConfigurationChildPage or ConfigurationSelectionPage)=>"2200000000000000105",
        (CustomPageMenuDisplayRenderer.TableId,"config_custom_page",CustomPageMenuDisplayRenderer.PageId)=>CustomPageMenuDisplayRenderer.AdminColumnId,
        _=>null
    };
    /// <summary>只恢复已知原页的后台名称，不把任意List都升级为隐式联接。</summary>
    internal static bool Declared(TableModel table,PageModel page,ColumnMetadata source)=>SourceColumn(table,page) is {} expected&&(source.Id==expected||source.ColumnName=="yz_admin_type_id");

    /// <summary>唯一配置子页保留原表父键；其它固定页不接受额外父范围。</summary>
    private static bool ProveParent(GenerationModel model,PageModel page)
    {
        var scopes=page.Scopes.Where(scope=>scope.Source=="parent").ToArray();
        if(page.Source.Id!=ConfigurationChildPage)return scopes.Length==0;
        if(scopes.Length!=1)return false;var column=scopes[0].Column;
        if(column.Source.Id!="1671100304320462849"||column.Source.ColumnName!="config_table_id"||column.Type!="long?"||column.Source.LinkConfigTableId!=ConfigurationTable||column.Source.IsVirtualColumn!=0||GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"))return false;
        var parent=model.Tables.SingleOrDefault(table=>table.Source.Id==ConfigurationTable&&table.Source.TableName=="config_table");
        return parent is not null&&!parent.IsGlobal&&parent.Source.IsRongyu==1&&parent.Columns.Any(c=>c.IsId&&c.Type=="long"&&c.Source.IsVirtualColumn==0&&!GenerationModel.Enabled(c.Source.Extra,"isJoinColumn"));
    }
    /// <summary>原配置表页已有后台名称文本筛选；仅该固定页原搜索开关和可读列允许恢复别名。</summary>
    internal static FixedRoleAdminNameModel? LegacyNameFilter(GenerationModel model,TableModel table,PageModel page)=>table.Source.Id==ConfigurationTable&&page.Source.Id==ConfigurationTablePage&&GenerationModel.Enabled(page.Source.Extra,"isSearch")&&ForPage(model,table,page) is {} definition&&page.ListColumns.Any(column=>column.Source.Id==definition.Source.Source.Id)?definition:null;

    /// <summary>原配置页面根列表使用后台ID下拉；只补既有固定槽，已声明的通用筛选不重复生成。</summary>
    internal static FixedRoleAdminNameModel? LegacyIdFilter(GenerationModel model,TableModel table,PageModel page)=>table.Source.Id==ConfigurationPageTable&&page.Source.Id==ConfigurationRootPage&&GenerationModel.Enabled(page.Source.Extra,"isSearch")&&ForPage(model,table,page) is {} definition&&page.ListColumns.Any(column=>column.Source.Id==definition.Source.Source.Id)&&!page.Searchable.Any(column=>column.Source.Id==definition.Source.Source.Id)?definition:null;

    /// <summary>来源、页覆盖、目标物理字段及名称冲突必须一起证明，客户端不参与解释。</summary>
    internal static FixedRoleAdminNameResult Resolve(GenerationModel model, TableModel table, PageModel page, ColumnModel source)
    {
        if (!Declared(table,page,source.Source)) return new(false,null,null);
        FixedRoleAdminNameResult Gap(string reason) => new(true,null,"固定角色后台名称尚未证明："+reason);
        var field=model.Catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigPageId==page.Source.Id&&item.ConfigColumnId==source.Source.Id);
        if (source.Source.Id!=SourceColumn(table,page) || source.Source.ColumnName!="yz_admin_type_id" || source.Source.ControlKind!="List" || source.Type!="long?" || source.Source.LogicalType!="int64"
            || source.Source.IsVirtualColumn!=0 || GenerationModel.Enabled(source.Source.Extra,"isJoinColumn") || table.IsGlobal || table.Source.IsRongyu!=1 || !ProveParent(model,page)) return Gap("来源不是原非联接物理后台ID。");
        if (field?.Extra.GetValueOrDefault("controlKind").ToString() is {Length:>0} kind && kind!="List") return Gap("页面控件覆盖不是原List。");
        if (!string.IsNullOrWhiteSpace(source.Source.LinkConfigTableId) && source.Source.LinkConfigTableId!=AdminTable
            || source.Source.Extra.GetValueOrDefault("linkConfigPageId").ToString() is {Length:>0} target && target!=AdminPage
            || !string.IsNullOrWhiteSpace(source.Source.Extra.GetValueOrDefault("joinTable").ToString())) return Gap("关联表页或联接声明冲突。");
        try
        {
            var overlay = field?.Extra.GetValueOrDefault("controlDetail").ToString() ?? "";
            if (!Definition(source.Source.ControlDetail,false) || !JavaWhitespace.IsBlank(overlay) && !Definition(overlay,true)) return Gap("只接受原固定table/tableId/nameField及空whereSql/orderBy，不能夹带SQL或未知键。");
        }
        catch(JsonException) { return Gap("关联明细不是有效的固定JSON对象。"); }
        if (model.Catalog.ConfigColumns.Any(column=>column.ConfigTableId==table.Source.Id&&GenerationModel.Camel(column.ColumnName).Equals(FixedRoleAdminNameModel.Alias,StringComparison.OrdinalIgnoreCase))) return Gap("计算名称与已声明字段冲突。");
        var admins=model.Tables.SingleOrDefault(item=>item.Source.Id==AdminTable&&item.Source.TableName=="yz_admin_type");
        bool Column(string id,string name,string type) => admins?.Columns.Any(column=>column.Source.Id==id&&column.Source.ColumnName==name&&column.Type==type&&column.Source.IsVirtualColumn==0&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"))==true;
        if (admins is null || admins.IsGlobal || admins.Source.IsRongyu!=1 || !Column("1696799602892840962","id","long") || !Column("1696799602439856130","name","string?")
            || !Column("1696799602636988418","yz_project_id","long?") || !Column("2200000000000000222","delete_no","DateTime?")) return Gap("后台ID、名称、真实项目或软删除物理图不完整。");
        var targetPage=admins.Pages.SingleOrDefault(item=>item.Source.Id==AdminPage);
        if (targetPage is null || !targetPage.Readable.Any(column=>column.Source.Id=="1696799602439856130")) return Gap("目标固定页没有可读名称声明。");
        return new(true,new(source,admins),null);
    }

    /// <summary>页级显示和回执只消费本页实际可读字段，隐藏字段不公开额外名称。</summary>
    internal static FixedRoleAdminNameModel? ForPage(GenerationModel model,TableModel table,PageModel page) => page.Readable
        .Where(column=>Declared(table,page,column.Source)).Select(column=>Resolve(model,table,page,column).Definition).OfType<FixedRoleAdminNameModel>().SingleOrDefault();

    /// <summary>公共VO保持兼容，实际名称查询仍按列表/详情自己的用途列决定；未使用用途只返回null。</summary>
    internal static bool Used(PageModel page,FixedRoleAdminNameModel definition,string operation) => (operation switch
    {
        "list" => page.ListColumns,
        "detail" => page.DetailColumns,
        _ => page.Readable
    }).Any(column=>column.Source.Id==definition.Source.Source.Id);

    /// <summary>非空页面覆盖只能重复原映射，不接收动态查询。</summary>
    private static bool Definition(string text,bool overlay)
    {
        using var document=JsonDocument.Parse(text);
        if(document.RootElement.ValueKind!=JsonValueKind.Object)return false;
        var properties=document.RootElement.EnumerateObject().ToArray();
        if(properties.Select(item=>item.Name).Distinct(StringComparer.Ordinal).Count()!=properties.Length || properties.Any(item=>item.Value.ValueKind!=JsonValueKind.String))return false;
        var expected=new Dictionary<string,string>(StringComparer.Ordinal){{"table","yz_admin_type"},{"tableId",AdminTable},{"nameField","name"},{"whereSql",""},{"orderBy",""}};
        if(properties.Any(item=>!expected.TryGetValue(item.Name,out var value)||item.Value.GetString()!=value))return false;
        return overlay || new[]{"table","tableId","nameField"}.All(key=>document.RootElement.TryGetProperty(key,out _));
    }
}
