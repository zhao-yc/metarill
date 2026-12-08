using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;

namespace Metarill.Generation;

internal static partial class NonRedundantReadCompilation
{
    /// <summary>从实际投影或查询依赖收集项目内名称路径。没有固定条件的中间段只传递下一页的绑定。</summary>
    internal static IReadOnlyList<NonRedundantSingleTargetScope> ProjectPathTargets(GenerationModel model,TableModel table,
        PageModel page,IEnumerable<string> fields,bool multiValuePath=false,bool includeStoredNameScope=false)
    {
        if(table.Source.IsRongyu!=0)return [];
        var active=new HashSet<(string Table,string Field)>();
        return MergeProjectTargets(fields.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(field=>ProjectPathTarget(model,table,page,[field],active,multiValuePath,includeStoredNameScope||multiValuePath,
                page.Condition?.JoinedFields.Contains(field)==true)).OfType<NonRedundantSingleTargetScope>());
    }

    /// <summary>显式联接和原自动名称使用与 SQL 相同的物理关系字段及表级显示名。</summary>
    private static NonRedundantSingleTargetScope? ProjectPathTarget(GenerationModel model,TableModel table,PageModel page,
        string[] path,HashSet<(string Table,string Field)> active,bool multiValuePath,bool includeStoredNameScope,bool conditionPath)
    {
        if(path[0].Length==0)return null;
        var field=path[0];
        ColumnModel? Find(string name)=>table.Columns.FirstOrDefault(column=>column.Source.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase));
        if(path.Length>1)
            return Step(Find(field+"_id")??Find(field),path[1..]);

        var column=Find(field);
        if(column is not null)
        {
            if(!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"))return null;
            if(!active.Add((table.Source.Id,column.Source.Id)))throw new InvalidOperationException("非冗余字段存在循环依赖。");
            try
            {
                var declared=RelationStorageColumns.ReadJoinPath(column.Source).Split('.');
                return declared.Length<2?null:ProjectPathTarget(model,table,page,declared,active,multiValuePath,includeStoredNameScope,conditionPath);
            }
            finally{active.Remove((table.Source.Id,column.Source.Id));}
        }

        foreach(var foreign in table.Columns.Where(column=>column.Source.ControlKind is "List" or "SelectPage"&&
            column.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal)&&
            field.StartsWith(column.Source.ColumnName[..^3]+"_",StringComparison.OrdinalIgnoreCase)))
        {
            var name="name";
            if(!string.IsNullOrWhiteSpace(foreign.Source.ControlDetail))
            {
                using var json=JsonDocument.Parse(foreign.Source.ControlDetail);
                if(json.RootElement.ValueKind==JsonValueKind.Object&&json.RootElement.TryGetProperty("nameField",out var label)&&
                    label.ValueKind==JsonValueKind.String&&!string.IsNullOrWhiteSpace(label.GetString()))
                    name=label.GetString()!;
            }
            if(name!="id"&&field.Equals(foreign.Source.ColumnName[..^3]+"_"+name,StringComparison.OrdinalIgnoreCase))
                return Step(foreign,[name]);
        }
        return null;

        NonRedundantSingleTargetScope? Step(ColumnModel? foreign,string[] tail)
        {
            if(foreign is null||foreign.Source.ControlKind is not("List" or "SelectPage")||!Physical(model,table,foreign))
                return null;
            var relation=RelationCompilation.ForPage(model,page,scopeSourceId:foreign.Source.Id).SingleOrDefault();
            if(relation is null||table.IsGlobal&&!relation.Target.IsGlobal||relation.ParentBinding?.Declared==true)
                return null;
            if(relation.ScopedStoredSingle)
                return ProjectTarget(model,table,page,relation);
            // 树联接的中间页可由原页面覆盖，普通投影也要保留这次实际选择。
            if(!multiValuePath&&!relation.Target.IsGlobal&&relation.Target.Source.IsRongyu is (0 or 1)&&
                IsProjectTreePath(relation.Target,tail))
                return ProjectTarget(model,table,page,relation) with
                    {SourcePageId=page.Source.Id,ApplyPageCondition=relation.Target.Source.IsRongyu==1||UsesProjectSingleRead(relation)};
            if(relation.Target.Source.IsRongyu!=0)
            {
                // 实际物理字典页限定名称可见性，来源页也须保留供运行时复核。
                if(UsesPageBoundGlobalSingle(relation))
                    return ProjectTarget(model,table,page,relation) with{ApplyPageCondition=false};
                // 普通页查询和写入条件须用同一已发布的冗余字典页，条件字段即使隐藏也不能丢掉账号范围。
                if(conditionPath&&!relation.Target.IsGlobal&&
                    Metarill.Core.Metadata.ProjectScopedSingleRelationTarget.NestedPage(model.Catalog,table.Source,page.Source,
                        foreign.Source,relation.Target.Source,allowStoredTarget:true) is {Scoped:true} conditionPage&&
                    conditionPage.Page.Id==relation.TargetPage.Source.Id)
                    return ProjectTarget(model,table,page,relation) with{SourcePageId=page.Source.Id};
                if(!includeStoredNameScope||relation.Target.Source.IsRongyu!=1)return null;
                var storedPage=relation.Target.IsGlobal
                    ?Metarill.Core.Metadata.GlobalSingleRelationTarget.StoredMultiName(model.Catalog,table.Source,page.Source,
                        foreign.Source,relation.Target.Source)?.Page
                    :Metarill.Core.Metadata.ProjectScopedSingleRelationTarget.NestedPage(model.Catalog,table.Source,page.Source,
                        foreign.Source,relation.Target.Source,allowStoredTarget:true) is {Scoped:true} local?local.Page:null;
                return storedPage is null?null:new(foreign.Source.Id,storedPage.Id){SourcePageId=page.Source.Id};
            }
            var downstream=ProjectPathTarget(model,relation.Target,relation.TargetPage,tail,active,multiValuePath,includeStoredNameScope,conditionPath);
            IReadOnlyList<NonRedundantSingleTargetScope> nested=downstream is null?[]:[downstream];
            // 即使原 List 未声明附加条件，名称依旧受实际全局页的物理常量限制。
            var globalLiteralScope=multiValuePath&&relation.Target.IsGlobal&&relation.TargetPage.Scopes.Count==0&&
                relation.TargetPage.Condition is {Syntax.Variables.Count:0,CrossFields.Count:0,SelfTreeFields.Count:0};
            var scoped=UsesProjectSingleRead(relation)||globalLiteralScope;
            if(scoped||UsesPageBoundGlobalSingle(relation))
            {
                var scope=ProjectTarget(model,table,page,relation);
                return scope with{ApplyPageCondition=scoped,NestedTargets=nested,SourcePageId=globalLiteralScope?page.Source.Id:scope.SourcePageId};
            }
            if (downstream is null) return null;
            // 全局中间页仍需保留实际来源父键，才能与同一外键的直接显示绑定合并。
            var intermediate = relation.Target.IsGlobal
                ? ProjectTarget(model,table,page,relation) with {SourcePageId=page.Source.Id}
                : new NonRedundantSingleTargetScope(foreign.Source.Id,relation.TargetPage.Source.Id);
            return intermediate with {ApplyPageCondition=false,NestedTargets=nested};
        }
    }

    /// <summary>中间层按真实自树外键保留原字典页，包括配置保存的完整 ID 字段名。</summary>
    private static bool IsProjectTreePath(TableModel table,string[] path)
    {
        if(path.Length is not(1 or 2))return false;
        var name=path[0];
        if(path.Length==2)
        {
            var key=table.Columns.SingleOrDefault(column=>column.Source.ColumnName.Equals(path[0]+"_id",StringComparison.OrdinalIgnoreCase))??
                table.Columns.SingleOrDefault(column=>column.Source.ColumnName.Equals(path[0],StringComparison.OrdinalIgnoreCase));
            if(key is null||!key.Source.ColumnName.EndsWith("_id",StringComparison.Ordinal))return false;
            name=key.Source.ColumnName[..^3]+"_name";
        }
        return CascadeTreeStorageColumns.IsSelfTreeNameField(table.Source,table.Columns.Select(column=>column.Source),name);
    }

    /// <summary>同一路径的不同列复用页绑定，同表不同关系角色依然各自编译。</summary>
    internal static IReadOnlyList<NonRedundantSingleTargetScope> MergeProjectTargets(IEnumerable<NonRedundantSingleTargetScope> scopes)
    {
        var result=new List<NonRedundantSingleTargetScope>();
        foreach(var group in scopes.GroupBy(scope=>scope.ColumnId,StringComparer.Ordinal))
        {
            var first=group.First();
            // 直接显示与同页树投影可能共用这个外键，保留两者提供的唯一实际来源页。
            var sourcePages=group.Select(scope=>scope.SourcePageId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            if(group.Any(scope=>scope.PageId!=first.PageId||scope.SourceParentId!=first.SourceParentId||
                scope.ControlSourcePageId!=first.ControlSourcePageId||scope.ApplyPageCondition!=first.ApplyPageCondition)||
                sourcePages.Length>1)
                throw new InvalidOperationException("同一名称路径不能借用不同页面的固定目标范围。");
            var display=group.Select(scope=>scope.DisplayNameColumnId).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            if(display.Length>1)throw new InvalidOperationException("同一名称路径不能借用另一页面的显示列。");
            result.Add(first with{SourcePageId=sourcePages.SingleOrDefault(),DisplayNameColumnId=display.SingleOrDefault(),
                NestedTargets=MergeProjectTargets(group.SelectMany(scope=>scope.NestedTargets))});
        }
        return result;
    }

    /// <summary>生成固定树字面量，普通单段保持原构造形式。</summary>
    private static string SingleTargetArray(IReadOnlyList<NonRedundantSingleTargetScope> scopes)=>
        "new NonRedundantSingleTargetScope[]{"+string.Join(",",scopes.Select(TargetLiteral))+"}";

    private static string TargetLiteral(NonRedundantSingleTargetScope scope)
    {
        var literal="new("+JsonSerializer.Serialize(scope.ColumnId)+","+JsonSerializer.Serialize(scope.PageId)+","+
            JsonSerializer.Serialize(scope.SourceParentId)+")";
        var properties=new List<string>();
        if(scope.SourcePageId is not null)properties.Add("SourcePageId="+JsonSerializer.Serialize(scope.SourcePageId));
        if(scope.ControlSourcePageId is not null)properties.Add("ControlSourcePageId="+JsonSerializer.Serialize(scope.ControlSourcePageId));
        if(scope.DisplayNameColumnId is not null)properties.Add("DisplayNameColumnId="+JsonSerializer.Serialize(scope.DisplayNameColumnId));
        if(scope.NestedTargets.Count>0)properties.Add("NestedTargets="+SingleTargetArray(scope.NestedTargets));
        if(!scope.ApplyPageCondition)properties.Add("ApplyPageCondition=false");
        return properties.Count==0?literal:literal+"{"+string.Join(",",properties)+"}";
    }
}
