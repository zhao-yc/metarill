using System.Text.Json;

namespace Metarill.Core.Metadata;

/// <summary>原数据库复选的候选配置；只解析结构，不接受请求SQL或修改发布元数据。</summary>
public sealed record DatabaseCheckboxDefinition(string TableId,string Table,string PageId,string WhereSql,string OrderBy,string LegacyTargetHint)
{
    /// <summary>旧空值/四段仍用name；新JSON名称仅声明标识符，目标用途由编译器证明。</summary>
    public string NameField { get; init; }="name";
    private static readonly DatabaseCheckboxDefinition Empty = new("","","","","","");

    /// <summary>空定义、旧目标字面值、四段及 JSON 格式共用解释；四段前两项不参与原候选查询。</summary>
    public static DatabaseCheckboxDefinition Parse(string? text)=>Empty.WithPageOverride(text);

    /// <summary>页面只覆盖已声明的键，缺省值继承表级配置，显式空值按原规则清空。</summary>
    public DatabaseCheckboxDefinition WithPageOverride(string? text)
    {
        text=JavaWhitespace.Strip(text??"");
        if(text.Length==0)return this;
        if(!text.StartsWith('{'))
        {
            var parts=text.Split(';');
            if(parts.Length==4)return this with{WhereSql=parts[2].Trim(),OrderBy=parts[3].Trim()};
            if(parts.Length!=1)throw new InvalidOperationException("数据库复选旧配置必须为空、目标字面值或四段格式，不能忽略候选条件。");
            MetadataValidation.RequireIdentifier(text);return this with{LegacyTargetHint=text};
        }
        try
        {
            using var document=JsonDocument.Parse(text);var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().Select(field=>field.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=root.EnumerateObject().Count())throw new InvalidOperationException("数据库复选配置必须为无重复键对象。");
            var known=new[]{"tableId","table","pageId","nameField","whereSql","orderBy"};
            foreach(var field in root.EnumerateObject())
                if(!known.Contains(field.Name,StringComparer.Ordinal)&&field.Name is not("buttonText" or "placeholder" or "description" or "futureOption")||known.Any(name=>name.Equals(field.Name,StringComparison.OrdinalIgnoreCase)&&name!=field.Name))throw new InvalidOperationException("数据库复选配置包含未证明的查询或大小写映射，不能退化为宽候选。");
            string Read(string name,string inherited)
            {
                if(!root.TryGetProperty(name,out var value))return inherited;
                if(value.ValueKind==JsonValueKind.Null)return "";
                return value.ValueKind==JsonValueKind.String?value.GetString()!:value.ValueKind==JsonValueKind.Number&&name is "tableId" or "pageId"&&value.TryGetInt64(out var id)?id.ToString(System.Globalization.CultureInfo.InvariantCulture):throw new InvalidOperationException("数据库复选已知配置字段必须为文本。");
            }
            // 主键显示沿用原配置写法，普通显示字段仍须通过标识符及发布范围校验。
            var label = SelectionControlDetail.NormalizeNameField(Read("nameField", NameField));
            if (label.Length == 0) label = "name";
            MetadataValidation.RequireIdentifier(label);
            if(Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(label))throw new NotSupportedException("数据库复选名称不能读取凭据。");
            var table=Read("table",Table);if(table.Length>0)MetadataValidation.RequireIdentifier(table);
            return new(Read("tableId",TableId),table,Read("pageId",PageId),Read("whereSql",WhereSql),
                Read("orderBy",OrderBy),LegacyTargetHint){NameField=label};
        }
        catch(JsonException error){throw new InvalidOperationException("数据库复选配置不是有效JSON。",error);}
    }
    /// <summary>只在已核对的目标目录中选择实际列名，原始控件明细继续原样保存。</summary>
    public DatabaseCheckboxDefinition BindName(IEnumerable<string> columns)
    {
        var actual = SelectionControlDetail.BindDisplayField("MultiCheckBoxDatabase", NameField, columns);
        return actual == NameField ? this : this with { NameField = actual };
    }

    /// <summary>不同页面可以改变名称和排序，持久名称副本须沿用同一候选条件。</summary>
    public bool HasSameCondition(DatabaseCheckboxDefinition other,IEnumerable<string> fields)
    {
        if(WhereSql==other.WhereSql)return true;
        var allowed=fields.ToArray();
        var left=FixedConditionPlan.Compile(WhereSql,allowed).Terms.Select(term=>term.ToDefinition()).ToHashSet(StringComparer.Ordinal);
        return left.SetEquals(FixedConditionPlan.Compile(other.WhereSql,allowed).Terms.Select(term=>term.ToDefinition()));
    }

    /// <summary>固定全局字典的物理副本只能依赖发布页已执行的条件，避免回填扩大候选范围。</summary>
    public bool IsCoveredByStaticPage(FixedConditionPlan published,IEnumerable<string> fields)
    {
        var conditions=published.Terms.Select(ConditionIdentity).ToHashSet(StringComparer.Ordinal);
        return FixedConditionPlan.Compile(WhereSql,fields).Terms.All(term=>conditions.Contains(ConditionIdentity(term)));
    }

    /// <summary>项目与发布字典页的固定条件已经执行，此处仅保留控件追加条件供候选和回填共用。</summary>
    public string AdditionalProjectConditions(string publishedWhere,IEnumerable<string> fields)
    {
        var allowed=fields.ToArray();
        var published=FixedConditionPlan.Compile(publishedWhere,allowed).Terms.Select(ConditionIdentity).ToHashSet(StringComparer.Ordinal);
        var additional=FixedConditionPlan.Compile(WhereSql,allowed).Terms
            .Where(term=>!GlobalMultipleRelationTarget.IsProjectScope(term)&&!published.Contains(ConditionIdentity(term))).ToArray();
        if(additional.Any(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable&&
            MultiTargetParentScope.IsParameter(value.Text))))
            throw new InvalidOperationException("复选附加父范围必须来自实际字典页。");
        return string.Join(" AND ",additional.Select(term=>term.ToDefinition()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>两种原父参数拼写代表同一个已发布字段的等值条件。</summary>
    private static string ConditionIdentity(FixedConditionTerm term)=>term is {Comparison:FixedConditionComparison.Equal,
        Values:[{Kind:FixedConditionValueKind.Variable} value]}&&MultiTargetParentScope.IsParameter(value.Text)
        ?term.Field+"=@parentId":term.ToDefinition();

    /// <summary>普通项目字典仅把实际表单标量和附加常量纳入共享名称范围。</summary>
    public string? AdditionalPhysicalFormConditions(MetadataCatalog catalog,TableMetadata target,PageMetadata page)
    {
        if(!WhereSql.Contains("@formParameters.",StringComparison.Ordinal)||
            MultiTargetParentScope.ProjectCheckboxPhysicalConditions(catalog,target,page) is not {} published)
            return null;
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var physical=storage.PhysicalColumns.Where(column=>GlobalPhysicalRelationValue.IsScalar(storage,target,column))
            .Select(column=>column.ColumnName).ToArray();
        // 去重时要识别字典已执行的名称副本条件，剩余控件条件仍只接受真实表单字段。
        var additional=AdditionalProjectConditions(page.WhereSql,physical.Union(published.Fields,StringComparer.OrdinalIgnoreCase));
        var condition=FixedConditionPlan.Compile(additional,physical);
        return condition.Variables.Count>0&&condition.Variables.All(variable=>variable.StartsWith("formParameters.",StringComparison.Ordinal))
            ?additional:null;
    }

    /// <summary>在实际全局发布字典上叠加物理固定条件和同行表单条件。</summary>
    public string? AdditionalStoredGlobalConditions(MetadataCatalog catalog, TableMetadata target, PageMetadata page)
    {
        var nonRedundant = target.IsRongyu == 0;
        var exactNonRedundant = nonRedundant && GlobalCrossTableTarget.DeclaresExactPage(target, page);
        if (string.IsNullOrWhiteSpace(WhereSql) || !GlobalCrossTableTarget.Declared(target) || target.IsRongyu is not (0 or 1))
            return null;

        var storage = MetadataStoragePolicy.ForTable(catalog, target);
        var fields = storage.PhysicalColumns.Select(column => column.ColumnName).ToArray();
        // 非冗余字典已发布的联接项可用于去重，控件新增项仍须落到真实物理列。
        var declared = nonRedundant ? RelationStorageColumns.Expand(target,
            catalog.ConfigColumns.Where(column => column.ConfigTableId == target.Id)) : storage.PhysicalColumns;
        var published = FixedConditionPlan.Compile(page.WhereSql, declared.Select(column => column.ColumnName));
        // 普通字典可使用固定联接条件。级联逻辑列仍须由专用的候选证明处理。
        if (nonRedundant && !exactNonRedundant && published.Fields.Any(field =>
            CrossTableStorageColumns.IsLogicalPathField(target, declared, field) ||
            CascadeTreeStorageColumns.IsLogicalNameField(target, declared, field)))
            return null;
        var physicalParent = nonRedundant && !exactNonRedundant &&
            GlobalMultipleRelationTarget.NonRedundantPhysicalParent(catalog, target, page, published, checkbox: true) is not null;
        // 精确字典仍须具备已发布的固定、项目、账号或父键范围，角色值只在请求时解析。
        if (!physicalParent && !GlobalMultipleRelationTarget.IsProjectPage(target, page, published, checkbox: true, allowExact: true) &&
            !GlobalMultipleRelationTarget.IsStoredAccountPage(target, page, published, checkbox: true) &&
            !GlobalMultipleRelationTarget.IsStoredExactMultiAccountPage(target, page, published, checkbox: true) &&
            !GlobalMultipleRelationTarget.IsNonRedundantAccountPage(target, page, published, checkbox: true, allowExact: true) &&
            !GlobalMultipleRelationTarget.IsStoredStaticPage(target, page, published, checkbox: true, allowExact: true) &&
            !GlobalMultipleRelationTarget.IsStoredParentPage(target, page, published, checkbox: true, allowExact: true) &&
            !(exactNonRedundant && GlobalCrossTableTarget.ExactPageParent(catalog, target, page) is { Logical: false } parent &&
                parent.AdditionalTargets.All(scope => !scope.Logical)))
            return null;

        var pageTerms = published.Terms.Select(ConditionIdentity).ToHashSet(StringComparer.Ordinal);
        var additional = FixedConditionPlan.Compile(WhereSql, fields.Union(published.Fields, StringComparer.OrdinalIgnoreCase)).Terms
            .Where(term => !pageTerms.Contains(ConditionIdentity(term))).ToArray();
        var scalarFields = storage.PhysicalColumns.Where(column => GlobalPhysicalRelationValue.IsScalar(storage, target, column))
            .Select(column => column.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 叠加条件使用实际物理字段。项目、账号及父变量由发布页证明，精确角色匹配仍在请求入口绑定。
        if (additional.Length == 0 || additional.Any(term => !scalarFields.Contains(term.Field) ||
            term.Values.Any(value => value.Kind == FixedConditionValueKind.Variable &&
                !value.Text.StartsWith(RelationConditionForm.Prefix, StringComparison.Ordinal))))
            return null;
        return string.Join(" AND ", additional.Select(term => term.ToDefinition()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>保存与生成按同一组显式表、页和关联声明核对目标；旧表名只在未绑定时兜底。</summary>
    public (string[] TableIds, string[] TableNames, string[] PageIds) TargetReferences(ColumnMetadata source)
    {
        static string[] Declared(params string[] values) =>
            values.Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        var tableIds = Declared(source.LinkConfigTableId, TableId);
        var tables = Declared(source.Extra.GetValueOrDefault("joinTable").ToString(), Table);
        var pages = Declared(source.Extra.GetValueOrDefault("linkConfigPageId").ToString(), PageId);
        if (tableIds.Length == 0 && tables.Length == 0 && pages.Length == 0)
        {
            var legacyTable = LegacyTargetHint.Length > 0 ? LegacyTargetHint :
                source.ColumnName.EndsWith("_ids", StringComparison.Ordinal) ? source.ColumnName[..^4] : "";
            if (legacyTable.Length == 0) throw new InvalidOperationException("数据库复选缺少明确目标表。");
            tables = [legacyTable];
        }
        return (tableIds, tables, pages);
    }

    /// <summary>仅供固定读取编译，名称和候选范围各走自己的静态用途；旧目标提示仅在没有明确绑定时使用。</summary>
    public JsonElement ReadDefinition(ColumnMetadata source)
    {
        var table=Table;
        // 明确表或页面声明优先，旧字面值不得在数据层重新参与目标匹配。
        if(table.Length==0&&TableId.Length==0&&PageId.Length==0&&source.LinkConfigTableId.Length==0&&string.IsNullOrWhiteSpace(source.Extra.GetValueOrDefault("joinTable").ToString())&&string.IsNullOrWhiteSpace(source.Extra.GetValueOrDefault("linkConfigPageId").ToString()))table=LegacyTargetHint;
        return JsonSerializer.SerializeToElement(new{tableId=TableId,table,pageId=PageId,nameField=NameField,whereSql=WhereSql,orderBy=OrderBy});
    }
}
