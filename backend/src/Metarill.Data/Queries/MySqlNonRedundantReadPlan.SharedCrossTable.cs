using System.Collections.ObjectModel;
using Metarill.Core.Metadata;
namespace Metarill.Data.Queries;

/// <summary>共享稀疏位先编译全部独立路径，再合并共同祖先；不把其它分支的空位当作未选择。</summary>
public static partial class MySqlNonRedundantReadCompiler
{
    private sealed partial class Builder
    {
        private readonly Dictionary<string,IReadOnlyDictionary<string,SharedCrossTableSparseSelection>> sharedSelections=new(StringComparer.Ordinal);
        private readonly Dictionary<string,IReadOnlyDictionary<string,(string Sql,string Type)>> sharedCrossValues=new(StringComparer.Ordinal);
        /// <summary>每个发布表只编译一次存储组，单控件和独立组继续使用旧计划。</summary>
        private SharedCrossTableSparseSelection? SharedCrossGroup(TableMetadata table,string source)
        {
            if(!sharedSelections.TryGetValue(table.Id,out var groups)){groups=new ReadOnlyDictionary<string,SharedCrossTableSparseSelection>(SharedCrossTableSparseSelection.CompileAll(table,columns[table.Id].Values).SelectMany(g=>g.Branches.Select(b=>(b.SourceColumnId,Group:g))).ToDictionary(x=>x.SourceColumnId,x=>x.Group,StringComparer.Ordinal));sharedSelections.Add(table.Id,groups);}return groups.GetValueOrDefault(source);
        }
        /// <summary>显式绑定所有同伴范围，冲突值使计数和每行读取均失败，不静默选COALESCE的第一个来源。</summary>
        private (string Sql,string Type) SharedCrossValue(TableMetadata table,string owner,SharedCrossTableSparseSelection group,string name,bool labelPath=false,
            IReadOnlyDictionary<string,NonRedundantCrossTableScope>? scopedBindings=null,CascadeCacheOwner? cacheOwner=null,bool joinedLabel=false,bool followPublishedKey=false)
        {
            var projections=scopedBindings is null?crossProjections:scopedCrossProjections;
            var bindings=scopedBindings??crossTables;
            string BranchKey(SharedCrossTableSelectionBranch branch)=>CrossValueKey(owner,branch.SourceColumnId,joinedLabel,cacheOwner);
            var groupKey=joinedLabel?BranchKey(group.Branches[0])+":shared":owner+":shared:"+group.Branches[0].SourceColumnId;
            origin=null;if(!sharedCrossValues.TryGetValue(groupKey,out var merged))
            {
                var scopes=new Dictionary<string,(NonRedundantCrossTableTargetScope Scope, string Name)>(StringComparer.Ordinal);
                foreach(var branch in group.Branches)
                {
                    if(!bindings.TryGetValue(branch.SourceColumnId,out var binding)||binding.Levels.Count!=branch.Slots.Count)throw new NotSupportedException("共享逻辑读取要求全部同伴完整固定的目标页范围。");var control=columns[table.Id].Values.Single(c=>c.Id==branch.SourceColumnId);var levels=Definition(control).GetProperty("levels").EnumerateArray().ToArray();
                    for(var index=0;index<branch.Slots.Count;index++)
                    {
                        var target=tables.Values.Single(t=>t.TableName==levels[index].GetProperty("table").GetString());var slot=branch.Slots[index];var scope=binding.Levels[index];
                        // 同表仍使用独立 SQL 别名。实际父键不能取自本组任何稀疏槽位。
                        if(target.Id==table.Id&&index>0&&group.Slots.Any(field=>string.Equals(field.ColumnName,Value(levels[index],"parentField"),StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException("共享来源角色的父键必须独立于整组稀疏槽位。");
                        // 各分支随后由 CrossValue 核验同一套目标页资格、条件及实际字段。
                        var display = CrossLevelName(levels[index], scope.NameField);
                        if(scopes.TryGetValue(slot.ColumnName,out var old)&&(old.Scope.PageId!=scope.PageId||
                            !SameSharedCondition(old.Scope.Condition,scope.Condition)||!old.Name.Equals(display,StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException("共享稀疏同一槽的候选页、名称或固定条件不一致。");
                        scopes[slot.ColumnName]=(scope,display);
                    }
                    _=CrossValue(table,owner,control,group.BranchSelection(branch.SourceColumnId),binding,branch.Slots[^1].ColumnName,labelPath,scopeOnly:scopedBindings is not null,cacheOwner:cacheOwner,joinedLabel:joinedLabel);
                }
                var values=group.Branches.Select(b=>crossValues[BranchKey(b)]).ToArray();var clauses=new List<string>();
                foreach(var slot in group.Slots)
                {
                    var peers=values.Where(v=>v.ContainsKey(slot.ColumnName)).Select(v=>v[slot.ColumnName].Sql).ToArray();
                    var text=group.Branches.Select(branch=>projections[BranchKey(branch)].Selection)
                        .Any(selection=>selection.Slots.Select((field,index)=>(field,index))
                            .Any(entry=>entry.field.ColumnName==slot.ColumnName&&selection.TextKeys[entry.index]));
                    string Bytes(string sql)=>text?"BINARY ("+sql+")":"BINARY CAST(("+sql+") AS CHAR)";
                    for(var i=0;i<peers.Length;i++)for(var j=i+1;j<peers.Length;j++)
                        clauses.Add("(("+peers[i]+") IS NULL OR ("+peers[j]+") IS NULL OR "+Bytes(peers[i])+"="+Bytes(peers[j])+")");
                }
                var result=new Dictionary<string,(string Sql,string Type)>(StringComparer.OrdinalIgnoreCase);
                foreach(var field in group.Slots.SelectMany(s=>new[]{s.ColumnName,s.ColumnName[..^3]+"_name"}))
                {
                    var peers=values.Where(v=>v.ContainsKey(field)).Select(v=>v[field]).ToArray();if(peers.Select(p=>p.Type).Distinct(StringComparer.Ordinal).Count()!=1)throw new InvalidOperationException("共享逻辑字段类型不一致。");var sql=peers.Length==1?peers[0].Sql:"COALESCE("+string.Join(",",peers.Select(p=>"("+p.Sql+")"))+")";result.Add(field,(sql,peers[0].Type));
                }
                var keys=group.Branches.Select(BranchKey).ToArray();var validity=string.Join(" AND ",keys.Select(k=>"("+projections[k].Validity+")").Concat(clauses));for(var index=0;index<keys.Length;index++){var projection=projections[keys[index]];projections[keys[index]]=projection with{SharedGroupKey=groupKey,RequireRowValidity=index==0,Validity=index==0?validity:projection.Validity};}
                merged=new ReadOnlyDictionary<string,(string Sql,string Type)>(result);sharedCrossValues.Add(groupKey,merged);
            }
            origin=null;
            if(joinedLabel||followPublishedKey)
            {
                var terminals=group.Branches.Select(branch=>joinedCrossOrigins.GetValueOrDefault((BranchKey(branch),name)))
                    .OfType<PublishedRelationKey>().Distinct().ToArray();
                if(terminals.Length!=1)throw new NotSupportedException("共享级联的联接字段要求唯一的物理终点。");
                if(followPublishedKey)
                {
                    // 共享祖先可以从任一有效分支还原，各分支只提交自己的可见值。
                    var visible=group.Branches.Select(BranchKey).Where(key=>crossValues[key].ContainsKey(name))
                        .Select(key=>"CASE WHEN "+projections[key].Reachable+" THEN "+crossValues[key][name].Sql+" END").ToArray();
                    var value=visible.Length==1?visible[0]:"COALESCE("+string.Join(",",visible)+")";
                    var sql="CASE WHEN "+projections[BranchKey(group.Branches[0])].Validity+" THEN "+value+" END";
                    return BindPublishedRelationKey((sql,merged[name].Type),terminals[0].Origin,terminals[0].CrossProjectScope);
                }
                origin=terminals[0].Origin;
                physicalOriginAlias=null;
            }
            return merged[name];
        }
        /// <summary>同一共享槽不合并不同的读取范围；空计划和未指定计划也保持明确区别。</summary>
        private static bool SameSharedCondition(FixedConditionSqlPlan? left,FixedConditionSqlPlan? right)=>left is null?right is null:right is not null&&left.SameConstants(right);
    }
}
