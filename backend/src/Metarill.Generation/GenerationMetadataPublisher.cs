using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

public sealed record PublishedGenerationMetadata(MetadataCatalog Metadata, IReadOnlyList<string> RedactedPaths);

/// <summary>独立包和离线请求共享同一发布脱敏规则；不读取环境文件，也不按普通说明文本猜测凭据。</summary>
public static class GenerationMetadataPublisher
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NewLine = "\n" };

    /// <summary>复制完整元数据后清除敏感配置与密码默认值，字段定义和原始输入保持不变。</summary>
    public static PublishedGenerationMetadata Publish(MetadataCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var json = JsonNode.Parse(JsonSerializer.Serialize(catalog, Json))!;
        var redactions = new List<string>();
        Scrub(json, "$", redactions);
        var sensitiveColumns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in json["configColumns"]?.AsArray() ?? [])
        {
            if (column is not JsonObject item || !IsSensitiveKey(item["columnName"]?.ToString() ?? "")) continue;
            sensitiveColumns.Add(item["id"]?.ToString() ?? "");
            foreach (var key in new[] { "defaultValue", "initValue" }) if (item[key] is not null) { item[key] = ""; redactions.Add("$.configColumns[" + item["id"] + "]." + key); }
        }
        foreach (var field in json["configPageColumns"]?.AsArray() ?? [])
            if (field is JsonObject item && sensitiveColumns.Contains(item["configColumnId"]?.ToString() ?? ""))
                foreach (var key in new[] { "defaultValue", "initValue" }) if (item[key] is not null) { item[key] = ""; redactions.Add("$.configPageColumns[" + item["id"] + "]." + key); }
        return new(json.Deserialize<MetadataCatalog>(Json)!, redactions.Distinct().Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>关系执行目录先脱敏，再去掉品牌、菜单及布局；纯配置更新不因此强制更新后端生成代码。</summary>
    internal static MetadataCatalog ForRelations(MetadataCatalog catalog,IReadOnlySet<string>? cascadePages=null,
        IEnumerable<string>? selfTreeNamePages=null,IReadOnlySet<string>? nestedTables=null,
        IReadOnlySet<(string Page,string Column)>? cacheProofFields=null,IReadOnlySet<string>? staticMultiPages=null,
        IReadOnlySet<string>? rootListPages=null,IReadOnlyDictionary<string,string>? exactListParents=null,
        IReadOnlySet<string>? businessFilterPages=null)
    {
        // 关系编译维持生成器的定义错误合同；直接发布保留原ArgumentException及原门禁边界。
        MetadataCatalog published;
        try { published=Publish(catalog).Metadata; }
        catch (ArgumentException error) { throw new InvalidOperationException("关系元数据含重复或无效的JSON属性。", error); }
        published.YzProjectName="Metarill";published.PrimaryColor="#0ab3ad";
        // 只有持久记录的 R1 多选需要发布名称传播证明，功能表选项由实际目标页直接读取。
        var multiProof=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
        foreach(var field in published.ConfigColumns.Where(c=>c.ControlKind=="MultiSelectPage"&&
            published.ConfigTables.Any(t=>t.Id==c.ConfigTableId&&t.IsRongyu==1&&t.IsFunctionTable==0)))
        {
            var linkedPage=field.Extra.GetValueOrDefault("linkConfigPageId").ToString();
            var definition=SelectionControlDetail.Resolve(field.ControlDetail,null,linkedPage);
            var pageId=definition.PageId;
            var targetPage=published.ConfigPages.SingleOrDefault(page=>page.Id==pageId);
            if(targetPage is null)continue;
            var target=published.ConfigTables.Single(table=>table.Id==targetPage.ConfigTableId);
            var scoped=Metarill.Data.Queries.NonRedundantReads.HasScopedMultiPage(published,target,field);
            if(target.IsRongyu!=0&&(GlobalCrossTableTarget.Declared(target)||!scoped))continue;
            var value=published.ConfigColumns.SingleOrDefault(column=>column.ConfigTableId==target.Id&&
                column.ColumnName.Equals(definition.NameField,StringComparison.OrdinalIgnoreCase));
            if(value is null||MetadataStoragePolicy.ForTable(published,target).IsPhysical(value)&&!scoped)continue;
            if(!multiProof.TryGetValue(pageId,out var names))multiProof[pageId]=names=new(StringComparer.Ordinal);
            names.Add(value.Id);
        }
        var labelPages=Metarill.Data.Queries.MySqlNonRedundantReadCompiler.PublishedCascadeLabelPages(catalog,out var labelOwnershipPages)
            .Concat(selfTreeNamePages??[]).ToHashSet(StringComparer.Ordinal);
        var nestedPages=published.ConfigPages.Where(page=>nestedTables?.Contains(page.ConfigTableId)==true)
            .Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        var businessKeys=CrossTableStorageColumns.RequiredNodeIndexes(published);
        var businessTables=businessKeys.Select(entry=>entry.TableId).ToHashSet(StringComparer.Ordinal);
        var businessPages=published.ConfigPages.Where(page=>businessTables.Contains(page.ConfigTableId)).Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        var exactListPages=exactListParents is null?new HashSet<string>(StringComparer.Ordinal):
            exactListParents.Keys.Concat(exactListParents.Values).ToHashSet(StringComparer.Ordinal);
        var exactListAdmins=published.ConfigPages.Where(page=>exactListParents?.Values.Contains(page.Id)==true)
            .Select(page=>page.YzAdminTypeId).ToHashSet(StringComparer.Ordinal);
        var globalStored = published.ConfigTables.Where(table => table.IsRongyu == 1 && GlobalCrossTableTarget.Declared(table))
            .Select(table => table.Id).ToHashSet(StringComparer.Ordinal);
        var globalLists = published.ConfigColumns.Where(column => column.ControlKind == "List" && globalStored.Contains(column.ConfigTableId)).ToArray();
        var globalListTables = globalLists.Select(column => column.ConfigTableId).ToHashSet(StringComparer.Ordinal);
        var globalListFields = globalLists.Select(column => column.Id).ToHashSet(StringComparer.Ordinal);
        // 维护宿主重新编译名称副本时，需要保留总览的只读事实和实际声明的下拉覆盖。
        var readOnlyListPages = published.ConfigPages.Where(page => globalListTables.Contains(page.ConfigTableId) &&
            !ReadOnlyViewPagePolicy.HasWriteActions(page)).Select(page => page.Id).ToHashSet(StringComparer.Ordinal);
        // 业务键传播需要在宿主重启后重新证明实际名称页与固定范围。
        // 名称缓存保留证明所需的来源覆盖及目标字段。
        bool KeepsCacheProof(PageColumnMetadata field) => cacheProofFields?.Contains((field.ConfigPageId, field.ConfigColumnId)) == true ||
            readOnlyListPages.Contains(field.ConfigPageId) && globalListFields.Contains(field.ConfigColumnId);
        // 精确业务的宿主查询重新证明筛选字段，保留该页原开关及独立的列表、详情可见性。
        bool KeepsFilterProof(PageColumnMetadata field)=>businessFilterPages?.Contains(field.ConfigPageId)==true&&field.IsListFilterEnabled();
        bool KeepsVisibility(PageColumnMetadata field)=>labelPages.Contains(field.ConfigPageId)||nestedPages.Contains(field.ConfigPageId)||businessPages.Contains(field.ConfigPageId)||exactListPages.Contains(field.ConfigPageId)||KeepsCacheProof(field)||KeepsFilterProof(field);
        published.ConfigMenus=[];published.ConfigCustomPages=[];
        published.ConfigPageColumns=published.ConfigPageColumns.Where(f=>KeepsVisibility(f)||
            multiProof.TryGetValue(f.ConfigPageId,out var names)&&names.Contains(f.ConfigColumnId)).Select(f=>new PageColumnMetadata
            {
                Id=f.Id,ConfigPageId=f.ConfigPageId,ConfigColumnId=f.ConfigColumnId,YzProjectId=f.YzProjectId,
                IsShow=KeepsVisibility(f)?f.IsShow:1,
                IsEdit=KeepsVisibility(f)?f.IsEdit:1,
                Extra=KeepsVisibility(f)?f.Extra.Where(pair=>pair.Key is "isInGrid" or "isInEdit"||
                    (pair.Key is "isInFilter" or "isSearch")&&KeepsFilterProof(f)||
                    (pair.Key is "controlDetail" or "controlKind")&&(nestedPages.Contains(f.ConfigPageId)||labelPages.Contains(f.ConfigPageId)||exactListPages.Contains(f.ConfigPageId)||KeepsCacheProof(f))).ToDictionary():new()
            }).OrderBy(f=>f.Id,StringComparer.Ordinal).ToList();
        var treeIndexes=CascadeTreeStorageColumns.RequiredNodeIndexes(published).Union(businessKeys.Select(entry=>entry.IndexId)).ToHashSet(StringComparer.Ordinal);
        published.ConfigChildren=[];
        published.ConfigIndexes=treeIndexes.Count==0?[]:published.ConfigIndexes.Where(
            row=>row.TryGetProperty("id",out var id)&&treeIndexes.Contains(id.ToString())).ToList();
        published.ConfigIndexColumns=treeIndexes.Count==0?[]:published.ConfigIndexColumns.Where(
            row=>row.TryGetProperty("configIndexId",out var id)&&treeIndexes.Contains(id.ToString())).ToList();
        // 全局R0页面类型参与多值关系证明，即使名称为物理缓存且来源为R0也不能按界面配置裁掉。
        var globalR0Pages=published.ConfigPages.Where(page=>published.ConfigTables.Any(table=>table.Id==page.ConfigTableId&&table.IsRongyu==0&&GlobalCrossTableTarget.Declared(table))).Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        // 只有实际参与传播或维护的级联目标页才下发其常量条件。
        var globalRowProjects=published.ConfigColumns.Where(column=>column.ColumnName=="yz_project_id").Select(column=>column.ConfigTableId).ToHashSet(StringComparer.Ordinal);
        published.ConfigPages = published.ConfigPages.Select(page =>
        {
            var readOnlyList = readOnlyListPages.Contains(page.Id);
            var keepsCondition = globalR0Pages.Contains(page.Id) && globalRowProjects.Contains(page.ConfigTableId) ||
                cascadePages?.Contains(page.Id) == true || labelPages.Contains(page.Id) || labelOwnershipPages.Contains(page.Id) ||
                nestedPages.Contains(page.Id) || businessPages.Contains(page.Id) || exactListPages.Contains(page.Id) ||
                rootListPages?.Contains(page.Id) == true;
            return new PageMetadata
            {
                Id = page.Id, ConfigTableId = page.ConfigTableId, YzProjectId = page.YzProjectId, YzAdminTypeId = page.YzAdminTypeId,
                WhereSql = keepsCondition ? page.WhereSql : "", Extra = ExecutionPageFlags(page),
                IsNew = readOnlyList ? 0 : 1, IsSave = readOnlyList ? 0 : 1, IsDelete = readOnlyList ? 0 : 1
            };
        }).ToList();
        // 精简目录保留会影响候选资格的原页面属性，避免多个页面在发布后意外变成同一候选。
        Dictionary<string,JsonElement> ExecutionPageFlags(PageMetadata page)
        {
            var flags=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
            // 固定全局多选发布后仍按真实 type=2 重新验证字典资格。
            if((multiProof.ContainsKey(page.Id)||staticMultiPages?.Contains(page.Id)==true||globalR0Pages.Contains(page.Id)||labelPages.Contains(page.Id)||
                nestedPages.Contains(page.Id)||exactListPages.Contains(page.Id)||rootListPages?.Contains(page.Id)==true)&&
                page.Extra.TryGetValue("type",out var kind))
                flags["type"]=kind.Clone();
            if((nestedPages.Contains(page.Id)||labelPages.Contains(page.Id)||exactListPages.Contains(page.Id)||rootListPages?.Contains(page.Id)==true)&&
                page.Extra.TryGetValue("exactDataManageMatchField",out var exact))
                flags["exactDataManageMatchField"]=exact.Clone();
            return flags;
        }
        // 精确父计划只需要后台的匹配字段名；账号值由宿主授权按请求读取。
        published.YzAdminTypes=published.YzAdminTypes.Select(admin=>new AdminTypeMetadata{Id=admin.Id,YzProjectId=admin.YzProjectId,
            Extra=exactListAdmins.Contains(admin.Id)?admin.Extra.Where(pair=>pair.Key=="exactDataManageMatchField").ToDictionary():new()}).ToList();
        published.ConfigButtons=published.ConfigButtons.Where(button=>button.TryGetProperty("sql",out var path)&&path.ValueKind==JsonValueKind.String&&path.GetString() is "/admin/sys/system_maintenance/tables" or "/admin/sys/system_maintenance/backfill_join_columns").Select(button=>JsonSerializer.SerializeToElement(new{id=button.GetProperty("id").ToString(),sql=button.GetProperty("sql").GetString()})).ToList();
        // 固定记录集合的发布次序；不重排业务扩展数组，也不改变SortNo和原始输入。
        published.ConfigTables=published.ConfigTables.OrderBy(item=>item.Id,StringComparer.Ordinal).ToList();
        published.ConfigColumns=published.ConfigColumns.OrderBy(item=>item.Id,StringComparer.Ordinal).ToList();
        published.ConfigPages=published.ConfigPages.OrderBy(item=>item.Id,StringComparer.Ordinal).ToList();
        published.YzAdminTypes=published.YzAdminTypes.OrderBy(item=>item.Id,StringComparer.Ordinal).ToList();
        published.ConfigButtons=published.ConfigButtons.OrderBy(item=>item.GetProperty("id").ToString(),StringComparer.Ordinal).ToList();
        return published;
    }

    /// <summary>递归清理敏感键及嵌套JSON字符串；配置中的普通SQL定义只作为数据保留，不执行。</summary>
    internal static void Scrub(JsonNode node, string path, List<string> redactions)
    {
        if (node is JsonObject obj)
            foreach (var property in obj.ToArray())
            {
                var childPath = path + "." + property.Key;
                if (IsSensitiveKey(property.Key)) { obj.Remove(property.Key); redactions.Add(childPath); }
                else if (property.Value is JsonObject or JsonArray) Scrub(property.Value, childPath, redactions);
                else if (property.Value is JsonValue value && value.TryGetValue<string>(out var content) && content.TrimStart() is [ '{' or '[', .. ])
                {
                    try
                    {
                        var nested = JsonNode.Parse(content);
                        if (nested is JsonObject or JsonArray)
                        {
                            // 仅实际脱敏时重写编码JSON；格式变化也会改变字符串默认值及用户原始声明。
                            var original=nested.DeepClone();Scrub(nested,childPath,redactions);
                            if(!JsonNode.DeepEquals(original,nested))obj[property.Key]=nested.ToJsonString(Json);
                        }
                    }
                    catch (JsonException) { /* 非JSON说明保持原文，不执行或猜测其内容。 */ }
                }
            }
        else if (node is JsonArray array) for (var i = 0; i < array.Count; i++) if (array[i] is { } item) Scrub(item, path + "[" + i + "]", redactions);
    }
    /// <summary>生成发布和窄范围守卫共用敏感字段名判定，不以可写或查询声明豁免凭据。</summary>
    internal static bool IsSensitiveKey(string value) => Metarill.Core.Security.ExactDataManageValues.IsSensitiveField(value);

}
