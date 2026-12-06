using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Metarill.Core.Cascades;
using Metarill.Core.Metadata;
namespace Metarill.Generation;

internal sealed record SharedCrossTableGroup(IReadOnlyList<CrossTableWriteModel> Plans,SharedCrossTableCoordinator Coordinator)
{
    internal string Key=>Plans.Select(p=>p.Read.Source.Source.Id).Order(StringComparer.Ordinal).First();
    internal IReadOnlyList<ColumnModel> Columns=>Plans.SelectMany(p=>p.Levels).SelectMany(l=>new[]{l.Id,l.Name}).DistinctBy(c=>c.Source.Id).ToArray();
}
internal sealed record SharedCrossTablePage(IReadOnlyList<SharedCrossTableGroup> Groups,IReadOnlyDictionary<string,string> Gaps,IReadOnlySet<string> Members);
/// <summary>从全部固定控件建立共享槽位组，坏同伴不能使另一个控件单独发布。</summary>
internal static class SharedCrossTableCompilation
{
    private static readonly ConditionalWeakTable<GenerationModel,ConcurrentDictionary<(string Table,string Page),SharedCrossTablePage>> Cache=new();
    /// <summary>普通单控件直接返回空；共享编译不反向调用写入证明，避免递归放行。</summary>
    internal static SharedCrossTablePage ForPage(GenerationModel model,TableModel table,PageModel page)
    {
        if(table.Source.IsFunctionTable==1||table.Columns.Count(c=>c.Source.ControlKind=="CascadeTree")<2)return new([],new Dictionary<string,string>(),new HashSet<string>(StringComparer.Ordinal));
        return Cache.GetValue(model,_=>new()).GetOrAdd((table.Source.Id,page.Source.Id),_=>Compile(model,table,page));
    }
    /// <summary>仅存在共享结构的控件才返回组；失败原因按所有参与者保持。</summary>
    internal static SharedCrossTableGroup? ForSource(GenerationModel model,TableModel table,PageModel page,string source)=>ForPage(model,table,page).Groups.SingleOrDefault(g=>g.Plans.Any(p=>p.Read.Source.Source.Id==source));
    /// <summary>物理缓存只登记一次；相同槽的其它控件仍必须有完整同范围证明。</summary>
    internal static bool Equivalent(GenerationModel model,RelationPropagationBinding left,RelationPropagationBinding right)
    {
        if(left.Multiple||right.Multiple||left.CrossTableScalarProjection!=right.CrossTableScalarProjection||left.CrossTableColumnId is null||right.CrossTableColumnId is null||left.Source.Source.Id!=right.Source.Source.Id||left.Foreign.Source.Id!=right.Foreign.Source.Id||left.Cache.Source.Id!=right.Cache.Source.Id||left.Target.Source.Id!=right.Target.Source.Id||left.Value.Source.Id!=right.Value.Source.Id||left.TargetKey!=right.TargetKey||left.CrossTablePageId!=right.CrossTablePageId||left.CrossTableAccountPageId!=right.CrossTableAccountPageId||left.CrossTableRecursivePageId!=right.CrossTableRecursivePageId)return false;
        if(left.CrossTableColumnId==right.CrossTableColumnId)return left.CrossTableLevelKey==right.CrossTableLevelKey&&RelationPropagationCompilation.PagesIdentity(left.CrossTableGlobalPages)==RelationPropagationCompilation.PagesIdentity(right.CrossTableGlobalPages);
        return left.Source.Pages.Any(page=>ForPage(model,left.Source,page).Groups.Any(g=>g.Plans.Any(p=>p.Read.Source.Source.Id==left.CrossTableColumnId&&MatchesPages(left,p)&&p.Levels.Any(l=>l.Read.StorageRoleKey==left.CrossTableLevelKey&&l.Id.Source.Id==left.Foreign.Source.Id))&&g.Plans.Any(p=>p.Read.Source.Source.Id==right.CrossTableColumnId&&MatchesPages(right,p)&&p.Levels.Any(l=>l.Read.StorageRoleKey==right.CrossTableLevelKey&&l.Id.Source.Id==right.Foreign.Source.Id))));
    }
    /// <summary>去重只能匹配同一个页面计划的完整全局层，不能跨页面混用上级范围。</summary>
    private static bool MatchesPages(RelationPropagationBinding binding,CrossTableWriteModel plan)=>RelationPropagationCompilation.PagesIdentity(binding.CrossTableGlobalPages)==RelationPropagationCompilation.PagesIdentity(RelationPropagationCompilation.GlobalPages(plan));
    /// <summary>共享公共前缀必须属于同一目标、读取页、父键和名字，不能合并权限范围。</summary>
    private static SharedCrossTablePage Compile(GenerationModel model,TableModel table,PageModel page)
    {
        var controls=table.Columns.Where(c=>c.Source.ControlKind=="CascadeTree").ToArray();var raw=controls.ToDictionary(c=>c.Source.Id,c=>Prefixes(model,page,c),StringComparer.Ordinal);var remaining=controls.Where(c=>raw[c.Source.Id].Count>0).ToList();var groups=new List<SharedCrossTableGroup>();var gaps=new Dictionary<string,string>(StringComparer.Ordinal);var members=new HashSet<string>(StringComparer.Ordinal);
        while(remaining.Count>0)
        {
            var component=new List<ColumnModel>{remaining[0]};remaining.RemoveAt(0);bool changed;do{changed=false;foreach(var c in remaining.ToArray())if(component.Any(other=>raw[c.Source.Id].Overlaps(raw[other.Source.Id]))){component.Add(c);remaining.Remove(c);changed=true;}}while(changed);if(component.Count<2)continue;members.UnionWith(component.Select(c=>c.Source.Id));
            try
            {
                if(table.Source.IsRongyu is not(0 or 1))
                    throw new NotSupportedException("共享级联要求已发布的实体来源。");
                if(table.IsGlobal)
                {
                    // 全局冗余实体的共享槽仍是行级副本，由各发布页的真实项目条件限定。
                    if(table.Source.IsRongyu==1)
                    {
                        if(!GlobalDerivedRelationSource.HasRedundantRowProjectScope(model.Catalog,table.Source))
                            throw new NotSupportedException("全局冗余来源的共享级联需要明确的行项目范围。");
                    }
                    else GlobalDerivedRelationSource.RequireTable(model.Catalog,table.Source);
                }
                var storage=MetadataStoragePolicy.ForTable(model.Catalog,table.Source);var ids=component.Select(c=>c.Source.Id).ToHashSet(StringComparer.Ordinal);var plans=new List<CrossTableWriteModel>();var branches=new List<SharedCrossTableBranch>();
                foreach(var control in component.OrderBy(c=>c.Source.Id,StringComparer.Ordinal))
                {
                    if (table.Source.IsRongyu==0 && !CrossTableFrontendProof.KeepsStorageDefinition(model, page, control))
                        throw new NotSupportedException("共享R0页级覆盖不能改变固定存储定义。");
                    var read=CrossTableReadCompilation.Resolve(model,table,page,control);if(read.Definition is not{} definition)throw new InvalidOperationException(read.Reason??"共享同伴缺少完整读取链。");

                    if (definition.Levels.Any(level=>level.Target.IsGlobal) && !CrossTableFrontendProof.KeepsStorageDefinition(model, page, control))
                        throw new NotSupportedException("全局共享控制列的页覆盖不能改变固定存储与传播定义。");
                    var levels=new List<CrossTableWriteLevel>();var slots=new List<SharedCrossTableSlot>();
                    foreach(var level in definition.Levels)
                    {
                        var id=table.Columns.SingleOrDefault(c=>c.Source.ColumnName==level.Prefix+"_id");var name=table.Columns.SingleOrDefault(c=>c.Source.ColumnName==level.Prefix+"_name");
                        if(id is null||name is null||id.IsSystem||name.IsSystem||id.Type is not("string?" or "long?" or "int?")||name.Type!="string?"||id.IsJsonArray||name.IsJsonArray||id.Source.IsVirtualColumn!=0||name.Source.IsVirtualColumn!=0||!storage.IsPhysical(id.Source)||(table.Source.IsRongyu==1?!storage.IsPhysical(name.Source):storage.Kind(name.Source)!=MetadataFieldStorage.RelationDisplay)||GenerationModel.Enabled(id.Source.Extra,"isJoinColumn"))throw new InvalidOperationException("共享级联要求明确的物理标量ID和缓存。");
                        if(level.TextKey&&id.Type!="string?")throw new InvalidOperationException("共享文本业务键需要真实文本来源字段。");
                        if(id.Type=="int?"&&(!level.Int32Key||!ids.Contains(id.Source.Id)))throw new InvalidOperationException("共享 INT 槽须为匹配实际 INT 节点键的分支末级。");
                        if(id.Source.Id!=control.Source.Id&&!CrossTableWriteCompilation.SupportsAuxiliary(model,table,level,id)&&!(id.Source.ControlKind=="CascadeTree"&&ids.Contains(id.Source.Id)))throw new InvalidOperationException("共享辅助ID有其它独立控件规则。");
                        if(id.Source.LinkConfigTableId.Length>0&&id.Source.LinkConfigTableId!=level.Target.Source.Id)throw new InvalidOperationException("共享辅助ID关联表不一致。");
                        if(level.DerivedName&&level.Target.Source.Id!=table.Source.Id)
                        {
                            // 名称来源与候选使用同一发布页，仍检查范围查询和名称路径是否回到当前写入表。
                            var targets=CascadeTargetOrderCompilation.NameTargets(model,level.Target,level.Page,level.Name,level.DerivedName);
                            var logicalPage=FixedPageConditionCompilation.HasLogicalFields(level.Page)?level.Page.Source.Id:null;
                            if(Metarill.Data.Queries.NonRedundantReads.MatchReadsTable(model.Catalog,level.Target.Source.Id,
                                level.Name.Source.ColumnName,table.Source.TableName,targets,logicalPage))
                                throw new NotSupportedException("共享派生路径不能间接回到当前写入来源。");
                        }
                        levels.Add(new(level,id,name));
                        var scopeText=JsonSerializer.Serialize(new{target=level.Target.Source.Id,page=level.Page.Source.Id,name=level.Name.Source.Id,parent=level.Parent?.Source.Id,where=level.Page.Source.WhereSql});
                        if(level.AlternateKey is not null)scopeText+=":"+level.AlternateKey.Source.Id;
                        var scope=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scopeText)));
                        var physicalType=id.Type switch{"string?"=>"string","int?"=>"int32",_=>"int64"};
                        slots.Add(new(id.Source.ColumnName,name.Source.ColumnName,physicalType,scope){TextKey=level.TextKey});
                    }
                    var plan=new CrossTableWriteModel(definition,levels);if(CrossTableFrontendProof.Reason(model,page,plan) is{} mismatch)throw new InvalidOperationException(mismatch);plans.Add(plan);branches.Add(new(control.Source.Id,slots));
                }
                // 分支归一化只能改变组内槽位。来源兼任候选时，候选名称、真实父键和筛选条件必须独立。
                var sourceRoles=plans.Where(plan=>CrossTableWriteRenderer.Merged(table,plan.Read)).ToArray();
                if(sourceRoles.Length>0)
                {
                    var managed=plans.SelectMany(plan=>plan.Levels).SelectMany(level=>new[]{level.Id,level.Name})
                        .Select(column=>column.Source.ColumnName).ToHashSet(StringComparer.Ordinal);
                    if(model.Catalog.DatabaseProvider!="mysql"||
                        sourceRoles.Any(plan=>CrossTableWriteRenderer.Dependencies(table,plan).Any(managed.Contains)))
                        throw new NotSupportedException("共享来源角色要求固定路径，候选依赖不能重叠受管槽位。");
                }
                if(table.Source.IsRongyu==0)
                {
                    var sparse=SharedCrossTableSparseSelection.Compile(table.Source,component[0].Source.Id,model.Catalog.ConfigColumns.Where(c=>c.ConfigTableId==table.Source.Id));if(sparse.Branches.Count!=plans.Count||plans.Any(p=>!sparse.BranchSelection(p.Read.Source.Source.Id).Slots.Select(s=>s.ColumnName).SequenceEqual(p.Levels.Select(l=>l.Id.Source.ColumnName),StringComparer.Ordinal)))throw new InvalidOperationException("共享R0存储与当前页面层位不一致。");
                    // 共享组只核对字段归属，独立匹配路径由精确权限编译器在组建立后证明。
                    if(ExactDataManageCompilation.MatchColumn(table,page) is{} exact&&
                        storage.Kind(exact.Source) is not (MetadataFieldStorage.Physical or MetadataFieldStorage.Join)&&
                        Metarill.Data.Queries.NonRedundantReads.SharedExactGroup(model.Catalog,table.Source,exact.Source.ColumnName) is null&&
                        Metarill.Data.Queries.NonRedundantReads.IndependentCrossExact(model.Catalog,table.Source,exact.Source.ColumnName,page.Source) is null&&
                        NonRedundantReadCompilation.SelfTreeExactColumn(table,page) is null)
                        throw new NotSupportedException("共享R0精确权限需要已证明的物理标量、联接或级联字段。");
                }
                if(table.Source.IsRongyu==0)SharedCrossTableParentCompilation.Require(model,table,page);
                groups.Add(new(plans,new SharedCrossTableCoordinator(branches)));
            }
            catch(Exception error)when(error is InvalidOperationException or ArgumentException or NotSupportedException or JsonException){foreach(var c in component)gaps[c.Source.Id]="共享级联未通过完整证明："+error.Message;}
        }
        return new(groups,gaps,members);
    }
    /// <summary>仅识别固定结构以定位坏同伴，真正读取和存储证明仍由编译链完成。</summary>
    private static HashSet<string> Prefixes(GenerationModel model,PageModel page,ColumnModel column)
    {
        try
        {
            var overlay=CrossTableFrontendProof.PageOverride(model,page,column);
            using var json=JsonDocument.Parse(string.IsNullOrWhiteSpace(overlay)?column.Source.ControlDetail:overlay);
            var root=json.RootElement;
            if(CascadeSourceMode.Read(root)!="crossTable"||
                !root.TryGetProperty("levels",out var levels)||levels.ValueKind!=JsonValueKind.Array)
                return new(StringComparer.Ordinal);
            return levels.EnumerateArray().Select(level=>
            {
                var prefix=Property(level,"columnPrefix");
                return JavaWhitespace.IsBlank(prefix)?Property(level,"table"):prefix;
            })
                .OfType<string>().Where(prefix=>!string.IsNullOrWhiteSpace(prefix)).ToHashSet(StringComparer.Ordinal);
        }
        catch(Exception error)when(error is InvalidOperationException or JsonException){return new(StringComparer.Ordinal);}

        static string? Property(JsonElement level,string key)=>level.TryGetProperty(key,out var value)?value.GetString():null;
    }
}
