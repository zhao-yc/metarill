using System.Globalization;
using System.Text;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>原页面新建初始值由服务端在提交值后填写，再进入默认审计、父归属、钩子和关系校验。</summary>
    private static string PageInitialization(GenerationModel model,TableModel table,PageModel page,ColumnModel? initializedImportColumn)
    {
        var result=new StringBuilder();
        foreach(var column in table.Columns)
            if(PageInitialValue(model,table,page,column) is {} value)
            {
                // 覆盖导入的首列已用于锁定匹配，新增复用同一值，普通新增仍按原规则求值。
                if (column.Source.Id == initializedImportColumn?.Source.Id)
                    value = $"importInitialKey.IsSpecified ? importInitialKey.Value : {value}";
                result.AppendLine($"        entity.{column.Property} = {value}; submitted.Add({Literal(column.Source.ColumnName)});");
            }
        return result.ToString();
    }

    /// <summary>按原页面声明解析新建初始值，普通字段默认值仍按原有省略语义处理。</summary>
    internal static string? PageInitialValue(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        var field=model.Catalog.ConfigPageColumns.SingleOrDefault(item=>item.ConfigPageId==page.Source.Id&&item.ConfigColumnId==column.Source.Id);
        if(field is null||!field.Extra.TryGetValue("initValue",out var definition)||definition.ValueKind==JsonValueKind.Null)return null;
        var raw=definition.ValueKind switch
        {
            JsonValueKind.String=>definition.GetString()!,
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False=>definition.GetRawText(),
            _=>throw new InvalidOperationException("页面初始值必须为标量。")
        };
        // 原生成器只跳过 Java 空白，文本初始值的其它字符按原文保存。
        if(JavaWhitespace.IsBlank(raw))return null;
        // 项目和父键由Audit/真实父范围负责，页面初始化不能覆盖这两个来源。
        if(column.Source.ColumnName=="yz_project_id"&&raw=="current_yz_project_id")return null;
        if(page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==column.Source.Id))
            throw new InvalidOperationException("页面父键不能另配新建初始值："+column.Source.ColumnName);
        if(column.IsSystem||column.IsJsonArray||column.IsManagedCascadeName||column.Source.IsVirtualColumn!=0||
            GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")||!NonRedundantReadCompilation.Physical(model,table,column)||
            ManagerCredentialCompilation.IsCredential(table,column)||ExactDataManageValues.IsSensitiveField(column.Source.ColumnName)||
            NonRedundantCrossParentCompilation.IsSlot(model,table,column))
            throw new InvalidOperationException("页面初始值需要独立的非凭据物理字段："+column.Source.ColumnName);

        // 管理端和发布使用同一标量规则，生成器只负责把已解析的值写入 C#。
        return MetadataPageInitialValue.Parse(column.Source,raw) switch
        {
            MetadataPageInitialValue.ContextValue { Name: "current_yz_project_id" } => PageInitialIdentity(column,"actor.ProjectId"),
            MetadataPageInitialValue.ContextValue { Name: "today" } => "BusinessCalendar.Now.Date",
            MetadataPageInitialValue.ContextValue context =>
                PageInitialIdentity(column,"global::Metarill.Core.Security.AccountConditionVariables.Require(actor, "+Literal(context.Name)+")"),
            bool flag => flag ? "true" : "false",
            int integer => integer.ToString(CultureInfo.InvariantCulture),
            long id => id.ToString(CultureInfo.InvariantCulture)+"L",
            decimal money => money.ToString(CultureInfo.InvariantCulture)+"m",
            double number => $"JsonSerializer.Deserialize<double?>({Literal(number == 0 ? "0" : ExactNumericValue.FormatDouble(number))}, JsonOptions)",
            DateTime date => $"new DateTime({date.Ticks}L, DateTimeKind.Unspecified)",
            MetadataPageInitialValue.TimeValue time => $"{TimeFieldCompilation.Value(column)}.ParseText({Literal(time.Text)})",
            string text => Literal(text),
            _=>throw new InvalidOperationException("页面初始值与物理字段类型不一致："+column.Source.ColumnName)
        };
    }

    /// <summary>运行时只对页面初始值补充列容量检查，查询范围继续沿用身份绑定规则。</summary>
    private static string PageInitialIdentity(ColumnModel column, string identity)
    {
        const string rules = "global::Metarill.Core.Metadata.MetadataPageInitialValue";
        var field = Literal(column.Source.ColumnName);
        return column.Type switch
        {
            "string?" when !column.Source.LogicalType.Equals("json", StringComparison.OrdinalIgnoreCase) =>
                $"{rules}.BindTextIdentity({identity}, {field}, {Literal(column.Source.ColumnLength)})",
            "int?" => $"{rules}.BindInt32Identity({identity}, {field})",
            _ => ScopeValue(column, identity)
        };
    }
}
