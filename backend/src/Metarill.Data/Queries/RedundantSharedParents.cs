using System.Collections.ObjectModel;
using System.Text.Json;
using Metarill.Core.Cascades;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Relations;
namespace Metarill.Data.Queries;

/// <summary>物理下拉父级的固定条件及认证账号绑定，可按同一类型重新生成。</summary>
public sealed record RedundantListParentScope(string Definition,IReadOnlyDictionary<string,string> Types)
{
    internal FixedConditionSqlPlan Sql { get; } = FixedConditionSqlPlan.Compile(
        FixedConditionPlan.Compile(Definition,Types.Keys),Types);
    /// <summary>文件和业务查询都从真实账号绑定已发布变量。</summary>
    public FixedConditionSqlPlan BindAccount(RuntimeActor actor) => Sql.BindAccount(actor);
}

/// <summary>需要真实来源行才能复核的物理下拉条件及已发布的字段绑定。</summary>
public sealed record RedundantListParentFormScope(FixedConditionSqlPlan Condition,IReadOnlyDictionary<string,ColumnMetadata> Forms);

/// <summary>发布时冻结的R1父路径及目标条件。</summary>
public sealed record RedundantSharedParentLevel(string Key,string Prefix,string TableId,string TableName,string PageId,string NameId,string? Parent,string? ProjectType,bool SoftDelete,string ConditionDefinition,FixedConditionSqlPlan? Condition)
{
    /// <summary>原级联 ID 字段默认使用实体主键，业务键参与父路径的身份。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public string? AlternateKey{get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string KeyColumn=>AlternateKey??"id";

    /// <summary>文本键和普通字符串承载的整数键使用各自的父路径协议。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool TextKey{get;init;}
    public bool Int32Key{get;init;}

    /// <summary>逻辑条件使用已发布非冗余读计划，物理父列仍来自当前来源记录。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public NonRedundantReadPlan? RecursiveCandidate{get;init;}
    /// <summary>仅附加到实际物理下拉绑定的终点，级联自己同一层的条件独立。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public RedundantListParentScope? ListScope{get;init;}
    /// <summary>来源表单条件沿真实来源行执行，单独提供父键的预检只使用静态范围。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public RedundantListParentFormScope? FormScope{get;init;}
    /// <summary>下拉的独立上级及其他附加条件沿同一实际来源记录复核。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public GlobalListParentRecordPlan? ListRecord{get;init;}
    /// <summary>动态页面范围、文本业务键和物理下拉条件均需在实际读取中复核。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool RequiresCurrentScope=>TextKey||Condition?.Variables.Count>0||RecursiveCandidate is not null||ListScope is not null;
}
/// <summary>来源实际物理父键及其唯一已证明目标角色。</summary>
public sealed record RedundantSharedParentPlan(string ColumnId,string ColumnName,string LogicalType,string ControlId,IReadOnlyList<RedundantSharedParentLevel> Levels);
/// <summary>生成与文件运行时共用R1物理父定义，覆盖独立单链和共享链。</summary>
public static class RedundantSharedParents
{
    private sealed record Branch(ColumnMetadata Control,IReadOnlyList<RedundantSharedParentLevel> Levels,IReadOnlyList<ColumnMetadata> Ids,IReadOnlyList<ColumnMetadata> Names);
    /// <summary>单链和共享链采用同一物理槽、目标范围与缓存传播证明；普通物理外键由调用者验证。</summary>
    public static IReadOnlyDictionary<string,RedundantSharedParentPlan> Compile(MetadataCatalog catalog,string tableId,string pageId)
    {
        var table=catalog.ConfigTables.Single(t=>t.Id==tableId);var page=catalog.ConfigPages.Single(p=>p.Id==pageId&&p.ConfigTableId==tableId);var controls=catalog.ConfigColumns.Where(c=>c.ConfigTableId==tableId&&c.ControlKind=="CascadeTree").ToArray();if(table.IsRongyu!=1||controls.Length==0)return Empty();
        if(catalog.DatabaseProvider!="mysql")return Empty();
        var storage=MetadataStoragePolicy.ForTable(catalog,table);var syntax=FixedConditionPlan.Compile(page.WhereSql,storage.PhysicalColumns.Select(c=>c.ColumnName));var parents=syntax.Terms.Where(t=>t.Values.Any(v=>v.Kind==FixedConditionValueKind.Variable&&(v.Text.Equals("parentId",StringComparison.OrdinalIgnoreCase)||v.Text.Equals("parent_id",StringComparison.OrdinalIgnoreCase)))).ToArray();if(parents.Length==0)return Empty();
        if(!controls.Any(IsCrossControl))return Empty();
        var columns=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(c=>c.ConfigTableId==tableId));
        var crossControls=controls.Where(c=>CrossControl(catalog,table,page,c)).ToArray();
        var branches=crossControls.Select(c=>CompileBranch(catalog,table,page,c,columns,crossControls)).ToArray();
        var remaining=branches.ToList();var groups=new List<Branch[]>();
        while(remaining.Count>0){var group=new List<Branch>{remaining[0]};remaining.RemoveAt(0);bool changed;do{changed=false;foreach(var other in remaining.ToArray())if(group.Any(b=>b.Ids.Any(id=>other.Ids.Any(candidate=>candidate.ColumnName==id.ColumnName)))){group.Add(other);remaining.Remove(other);changed=true;}}while(changed);groups.Add(group.ToArray());}
        if(groups.Count==0)return Empty();
        Realm(catalog,table,page);
        var sourceProject=storage.PhysicalColumns.SingleOrDefault(c=>c.ColumnName=="yz_project_id");
        if(sourceProject is null||!Scalar(storage,table,sourceProject)||sourceProject.LogicalType is not("string" or "int64")||
            GlobalCrossTableTarget.Declared(table)&&!GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog,table))
            throw Unsupported();
        if(Exact(page))
        {
            var field=ExactDataManageValues.Field(page.Extra["exactDataManageMatchField"].GetString());
            var exact=columns.SingleOrDefault(column=>ExactDataManageValues.Field(column.ColumnName)==field);
            if(exact is null||!Scalar(storage,table,exact))throw Unsupported();
            _=ExactDataManageValues.Unrestricted.ReadLogical(exact.LogicalType);
        }
        foreach(var group in groups)Prove(catalog,table,group);
        var result=new Dictionary<string,RedundantSharedParentPlan>(StringComparer.Ordinal);
        foreach(var term in parents)
        {
            if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||term.Values[0].Kind!=FixedConditionValueKind.Variable)throw Unsupported();var column=columns.Single(c=>c.ColumnName==term.Field);if(column.LogicalType is not("string" or "int64" or "int32")||!storage.IsPhysical(column))throw Unsupported();if(branches.Any(b=>b.Names.Any(n=>n.Id==column.Id)))throw Unsupported();
            var matches=groups.SelectMany(g=>g).SelectMany(b=>b.Ids.Select((id,index)=>(Branch:b,Index:index,Column:id))).Where(x=>x.Column.Id==column.Id).Select(x=>new RedundantSharedParentPlan(column.Id,column.ColumnName,column.LogicalType,x.Branch.Control.Id,Array.AsReadOnly(x.Branch.Levels.Take(x.Index+1).ToArray()))).ToArray();
            // 物理 INT 来源父必须是已证明的级联槽，不能回退到默认 BIGINT 实体主键。
            if(column.LogicalType=="int32"&&(matches.Length==0||matches.Any(path=>!path.Levels[^1].Int32Key)))
                throw Unsupported();
            if(matches.Length==0)
            {
                // 附件与业务生成沿下拉的实际字典页匹配固定路径、物理主键和名称。
                var target=MultiTargetParentScope.DeclaredPhysicalParent(catalog,column);
                if(target is null)continue;
                var global=GlobalCrossTableTarget.Declared(target);
                if(!global&&column.ControlKind!="List")continue;
                var overlay=catalog.ConfigPageColumns.SingleOrDefault(f=>f.ConfigPageId==pageId&&f.ConfigColumnId==column.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();
                var control=ProjectScopedSingleRelationTarget.ControlScope(catalog,table,column,target,page);
                var listScope=ListParentScope(catalog,target,control);
                var hasUpper=control.Terms.Any(MySqlNonRedundantReadCompiler.UsesListParentParameter);
                var formTerms=control.Terms.Where(term=>term.Values.Any(value=>
                    value.Kind==FixedConditionValueKind.Variable&&value.Text.StartsWith(RelationConditionForm.Prefix,StringComparison.Ordinal))).ToArray();
                string dictionaryPage;
                string nameId;
                if(global)
                {
                    CrossTableParentCondition.RequireListControlOverlay(catalog,page,column);
                    var single=GlobalSingleRelationTarget.RequireCached(catalog,table,column,target);
                    dictionaryPage=single.Page.Id;
                    nameId=single.Name.Id;
                }
                else
                {
                    if((listScope is null&&formTerms.Length==0&&!hasUpper)||ProjectScopedSingleRelationTarget.ListPageId(catalog,page,column) is not {Length:>0} boundPage||
                        ProjectScopedSingleRelationTarget.TreeIntermediatePage(catalog,table,page,column,target) is not {} published||
                        published.Id!=boundPage)continue;
                    var baseline=SelectionControlDetail.Resolve(column.ControlDetail,null);
                    var effective=SelectionControlDetail.Resolve(column.ControlDetail,overlay);
                    if(!baseline.MatchesTarget(column,effective,target))throw Unsupported();
                    var name=catalog.ConfigColumns.SingleOrDefault(member=>member.ConfigTableId==target.Id&&member.ColumnName==effective.NameField);
                    if(name is null)continue;
                    dictionaryPage=published.Id;
                    nameId=name.Id;
                }
                var paths=groups.SelectMany(g=>g).SelectMany(b=>b.Levels.Select((level,index)=>(b,level,index)))
                    .Where(x=>x.level.TableId==target.Id&&x.level.PageId==dictionaryPage&&x.level.NameId==nameId&&x.level.AlternateKey is null)
                    .ToArray();
                if(!global&&paths.Length==0)continue;
                RedundantListParentFormScope? formScope=null;
                GlobalListParentRecordPlan? listRecord=null;
                if(paths.Length>0&&hasUpper)
                {
                    var published=catalog.ConfigPages.Single(item=>item.Id==dictionaryPage&&item.ConfigTableId==target.Id);
                    listRecord=CrossTableParentCondition.CompileListControl(catalog,table,page,column,target,published,
                        redundantSharedParent:true)?.UpperRecord
                        ??throw Unsupported();
                }
                else if(paths.Length>0&&formTerms.Length>0)
                {
                    var syntaxForForm=FixedConditionPlan.Compile(string.Join(" AND ",formTerms.Select(item=>item.ToDefinition())),control.Fields);
                    var (_,condition,forms)=CrossTableParentCondition.CompileListTerms(catalog,table,page,target,syntaxForForm);
                    formScope=new(condition,forms);
                }
                matches=paths.Select(x=>new RedundantSharedParentPlan(column.Id,column.ColumnName,column.LogicalType,x.b.Control.Id,
                    Array.AsReadOnly(x.b.Levels.Take(x.index).Append(x.level with
                    {
                        ListScope=listScope,FormScope=formScope,ListRecord=listRecord
                    }).ToArray()))).ToArray();
            }
            var unique=matches.DistinctBy(Identity,StringComparer.Ordinal).ToArray();if(unique.Length!=1)throw Unsupported();result.Add(column.Id,unique[0]);
        }
        return new ReadOnlyDictionary<string,RedundantSharedParentPlan>(result);
    }

    /// <summary>独立父级预检只复核可直接从实际父记录取得的固定条件及账号条件。</summary>
    private static RedundantListParentScope? ListParentScope(MetadataCatalog catalog,TableMetadata target,FixedConditionPlan syntax)
    {
        if(syntax.Terms.Count==0)return null;
        var storage=MetadataStoragePolicy.ForTable(catalog,target);
        var types=storage.PhysicalColumns.Where(column=>GlobalPhysicalRelationValue.IsScalar(storage,target,column))
            .ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.Ordinal);
        var terms=syntax.Terms.Where(term=>types.ContainsKey(term.Field)&&term.Values.All(value=>
            value.Kind!=FixedConditionValueKind.Variable||term is {Comparison:FixedConditionComparison.Equal,Values:[_]}&&
            term.Field!="yz_project_id"&&types[term.Field] is "string" or "int32" or "int64"&&
            AccountConditionVariables.IsPageField(value.Text,term.Field))).ToArray();
        if(terms.Length==0)return null;
        var definition=string.Join(" AND ",terms.Select(term=>term.ToDefinition()));
        return new(definition,new ReadOnlyDictionary<string,string>(terms.Select(term=>term.Field).Distinct(StringComparer.Ordinal)
            .ToDictionary(field=>field,field=>types[field],StringComparer.Ordinal)));
    }

    /// <summary>按实际跨表发布层编译名称副本及其递归字典依赖，供配置保存核对旧计划。</summary>
    public static (IReadOnlyList<string> Dictionaries,IReadOnlySet<string> Dependencies) CompilePublishedCacheConditions(
        MetadataCatalog catalog,TableMetadata source,ColumnMetadata control)
    {
        var columns=RelationStorageColumns.Expand(source,catalog.ConfigColumns.Where(column=>column.ConfigTableId==source.Id));
        var branch=PublishedBranches(catalog,source,[control],columns).Single();
        var derived=Prove(catalog,source,[branch]);
        var dependencies=new HashSet<string>(StringComparer.Ordinal);
        if(derived.Count>0)
        {
            // 完整刷新表达式使用最终业务行归属，记录实际执行的子路径条件页。
            var fields=derived.Select(binding=>columns.Single(column=>column.Id==binding.CacheColumnId).ColumnName).ToArray();
            var read=MySqlNonRedundantReadCompiler.CompileRefresh(catalog,source.Id,fields,derived);
            dependencies.UnionWith(read.CascadeLabelPages);
        }
        return(branch.Levels.Select(level=>level.PageId).Distinct(StringComparer.Ordinal).ToArray(),dependencies);
    }

    /// <summary>沿与名称回填相同的层定位定义及实际字典页，供原联接配置校验类型和范围。</summary>
    internal static (RelationCacheDefinition Definition,IReadOnlyList<string> Pages)? FindPublishedScalarJoin(
        MetadataCatalog catalog,TableMetadata source,ColumnMetadata cache)
    {
        if(source.IsRongyu!=1||!Join(cache)||
            RelationStorageColumns.ReadJoinPath(cache).Split('.') is not [var prefix,var field])return null;

        var declared=catalog.ConfigColumns.Where(column=>column.ConfigTableId==source.Id).ToArray();
        var controls=declared.Where(column=>column.ControlKind=="CascadeTree"&&
            CrossTableStorageColumns.DictionaryLevels(column).Any(level=>Matches(level.Prefix))).ToArray();
        if(controls.Length==0)return null;

        var columns=RelationStorageColumns.Expand(source,declared);
        var branches=PublishedBranches(catalog,source,controls,columns);
        // 旧名称缓存的资格和共享槽身份仍使用原证明，不把另一个控制列当作等价的候选范围。
        _=Prove(catalog,source,branches);
        var uses=branches.SelectMany(branch=>branch.Levels.Select((level,index)=>(Branch:branch,Level:level,Index:index)))
            .Where(use=>Matches(use.Level.Prefix)).ToArray();
        if(uses.Select(use=>use.Branch.Ids[use.Index].Id).Distinct(StringComparer.Ordinal).Count()!=1)throw Unsupported();
        var chosen=uses.OrderBy(use=>use.Branch.Control.Id==use.Branch.Ids[use.Index].Id?0:1)
            .ThenBy(use=>use.Branch.Control.Id,StringComparer.Ordinal).First();
        var target=catalog.ConfigTables.Single(table=>table.Id==chosen.Level.TableId);
        // 原联接末段采用物理列匹配，实际层角色和生成字段名仍来自目录。
        var value=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&
            string.Equals(column.ColumnName,field,StringComparison.OrdinalIgnoreCase));
        var definition=CacheDefinition(catalog,source,chosen.Branch,chosen.Index,value.Id,cache.Id) with{CrossTableScalarProjection=true};
        DerivedCrossTableCaches.Validate(catalog,[definition],[]);
        var pages=branches.SelectMany(branch=>branch.Levels).Select(level=>level.PageId).Distinct(StringComparer.Ordinal).ToArray();
        return(definition,pages);

        bool Matches(string candidate)=>!cache.ColumnName.Equals(candidate+"_name",StringComparison.OrdinalIgnoreCase)&&
            CrossTableStorageColumns.MatchesJoinLayer(prefix,candidate);
    }

    /// <summary>同一发布链校验来源页、覆盖及物理槽，名称和普通标量均沿实际候选。</summary>
    private static Branch[] PublishedBranches(MetadataCatalog catalog,TableMetadata source,
        IReadOnlyList<ColumnMetadata> selected,IReadOnlyList<ColumnMetadata> columns)
    {
        var pages=catalog.ConfigPages.Where(page=>page.ConfigTableId==source.Id).ToArray();
        if(source.IsRongyu!=1||source.IsView!=0||source.IsFunctionTable!=0||pages.Length==0||
            selected.Any(control=>control.ConfigTableId!=source.Id||!IsCrossControl(control)))
            throw Unsupported();
        var pageIds=pages.Select(page=>page.Id).ToHashSet(StringComparer.Ordinal);
        if(selected.Any(control=>catalog.ConfigPageColumns.Any(field=>field.ConfigColumnId==control.Id&&pageIds.Contains(field.ConfigPageId)&&
            !CrossTableStorageColumns.KeepsDefinition(control.ControlDetail,field.Extra.GetValueOrDefault("controlDetail").ToString(),
                allowPageRoleAliases:true))))
            throw Unsupported();

        var controls=columns.Where(column=>column.ControlKind=="CascadeTree"&&
            CrossTableStorageColumns.ContainsPathField(column,column.ColumnName)).ToArray();
        var branches=selected.Select(control=>CompileBranch(catalog,source,pages[0],control,columns,controls,allowDictionaryList:true)).ToArray();
        if(GlobalCrossTableTarget.Declared(source)&&!GlobalDerivedRelationSource.HasRedundantRowProjectScope(catalog,source))
            throw AccountScopedCrossCache.MissingSourceOwnership(branches[0].Levels[0].PageId,projectScope:true);
        return branches;
    }

    /// <summary>只报告完整跨表字典的来源归属缺失。尚无明确候选的配置草稿仍可逐步补齐。</summary>
    public static (string PageId,bool ProjectScope)? FindPublishedCacheOwnershipConflict(
        MetadataCatalog catalog,TableMetadata source,ColumnMetadata control) =>
        AccountScopedCrossCache.FindSourceOwnershipFailure(() => CompilePublishedCacheConditions(catalog,source,control));
    /// <summary>自树同伴按原表级定义独立证明缓存，页级显示与查找设置不改变跨表父范围。</summary>
    private static bool CrossControl(MetadataCatalog catalog,TableMetadata source,PageMetadata page,ColumnMetadata control)
    {
        if(IsCrossControl(control))return true;
        var overlay=catalog.ConfigPageColumns.SingleOrDefault(field=>field.ConfigPageId==page.Id&&
            field.ConfigColumnId==control.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();
        if(!CascadeTreeStorageColumns.KeepsDefinition(control.ControlDetail,overlay))throw Unsupported();
        _=SelfTreeCache.Compile(catalog,source.Id,control.Id);
        return false;
    }
    /// <summary>按物理字段的表级定义识别跨表路径，拒绝歧义 JSON。</summary>
    private static bool IsCrossControl(ColumnMetadata control)
    {
        using var json=JsonDocument.Parse(control.ControlDetail);
        Object(json.RootElement);
        return CascadeSourceMode.Read(json.RootElement)!="selfTree";
    }

    /// <summary>完整目标、页面及每个物理ID／缓存先冻结；坏同伴、变化覆盖和额外SQL不能被忽略。</summary>
    private static Branch CompileBranch(MetadataCatalog catalog,TableMetadata source,PageMetadata page,ColumnMetadata control,
        IReadOnlyList<ColumnMetadata> sourceColumns,IReadOnlyList<ColumnMetadata> controls,bool allowDictionaryList=false)
    {
        var sourceStorage=MetadataStoragePolicy.ForTable(catalog,source);if(control.IsVirtualColumn!=0||Join(control)||!sourceStorage.IsPhysical(control)||control.LogicalType is not("string" or "int64" or "int32"))throw Unsupported();
        var overlay=catalog.ConfigPageColumns.SingleOrDefault(f=>f.ConfigPageId==page.Id&&f.ConfigColumnId==control.Id)?.Extra.GetValueOrDefault("controlDetail").ToString();
        if (!CrossTableStorageColumns.KeepsDefinition(control.ControlDetail, overlay, allowPageRoleAliases:true)) throw Unsupported();
        using var json=JsonDocument.Parse(control.ControlDetail);var root=json.RootElement;Object(root);if(CascadeSourceMode.Read(root)!="crossTable"||Extra(root)||!root.TryGetProperty("levels",out var levels)||levels.ValueKind!=JsonValueKind.Array||levels.GetArrayLength()<2)throw Unsupported();
        var result=new List<RedundantSharedParentLevel>();var ids=new List<ColumnMetadata>();var names=new List<ColumnMetadata>();var keys=new HashSet<string>(StringComparer.Ordinal);var prefixes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);TableMetadata? previous=null;
        ColumnMetadata? previousKey=null;
        foreach(var level in levels.EnumerateArray())
        {
            Object(level);if(Extra(level))throw Unsupported();var target=catalog.ConfigTables.Single(t=>t.TableName==Text(level,"table",""));if(target.IsRongyu is not(0 or 1)||target.IsView!=0||target.IsFunctionTable!=0)throw Unsupported();var prefix=Text(level,"columnPrefix",target.TableName);var key=Text(level,"key",target.TableName);MetadataValidation.RequireIdentifier(prefix);if(!prefixes.Add(prefix)||!keys.Add(key)||prefix is "yz_project" or "insert_manager" or "update_manager" or "insert_user" or "update_user")throw Unsupported();
            var alternate=CrossTableStorageColumns.AlternateLevelKey(catalog,target,level);
            var targetColumns=RelationStorageColumns.Expand(target,catalog.ConfigColumns.Where(c=>c.ConfigTableId==target.Id));var ts=MetadataStoragePolicy.ForTable(catalog,target);var primary=targetColumns.SingleOrDefault(c=>c.ColumnName=="id");var project=targetColumns.SingleOrDefault(c=>c.ColumnName=="yz_project_id");var global=GlobalCrossTableTarget.Declared(target);if(primary is null||primary.LogicalType!="int64"||primary.IsDbNotNull!=1||!Scalar(ts,target,primary)||!global&&(project is null||project.LogicalType is not("string" or "int64")||!Scalar(ts,target,project)))throw Unsupported();
            var display=targetColumns.Single(c=>string.Equals(c.ColumnName,Text(level,"nameField","name"),StringComparison.OrdinalIgnoreCase));
            // 显示名沿候选及缓存的统一标量合同，父身份仍使用原节点键。
            if(display.ColumnName=="id"||display.IsVirtualColumn!=0||
                display.LogicalType!="string"&&!MultiValueLabel.IsTyped(display.LogicalType))throw Unsupported();
            var parent=previous is null?null:targetColumns.Single(c=>string.Equals(c.ColumnName,Text(level,"parentField",""),StringComparison.OrdinalIgnoreCase));
            if(parent is not null&&(!Scalar(ts,target,parent)||!CascadeTreeStorageColumns.CanStoreParentKey(parent,previousKey)||
                parent.LinkConfigTableId.Length>0&&parent.LinkConfigTableId!=previous!.Id))throw Unsupported();
            var textKey=alternate?.LogicalType=="string";
            var required=new[]{display.Id}.Concat(parent is null?[]:new[]{parent.Id}).ToArray();
            var candidates=catalog.ConfigPages.Where(p=>p.ConfigTableId==target.Id&&required.All(id=>
                    catalog.ConfigPageColumns.Any(f=>f.ConfigPageId==p.Id&&f.ConfigColumnId==id&&Readable(f))))
                .Select(p=>(Page:p,Condition:CrossTableParentCondition.CompileNestedCandidate(catalog,target,p,ts)))
                .Where(candidate=>candidate.Condition.Allowed).ToArray();
            if(candidates.Length!=1)throw Unsupported();
            var chosen=candidates[0];
            Realm(catalog,target,chosen.Page);
            if(!ts.IsPhysical(display)&&!global)
            {
                // 先固定实际候选页，再按同一投影检查名称终点和回到来源表的循环。
                var read=NonRedundantReads.CompilePublishedScalarMatch(catalog,target.Id,chosen.Page.Id,display.ColumnName);
                if(read.OutputTypes[display.ColumnName]!=display.LogicalType||
                    read.MySql.PhysicalReferences.Any(reference=>reference.Table==source.TableName))throw Unsupported();
            }
            NonRedundantReadPlan? recursive=null;
            if(chosen.Condition.HasLogical)
            {
                if(global)
                {
                    if(chosen.Condition.HasSelfTree)GlobalCrossTableTarget.RequireScopedSelfTreeName(catalog,target,chosen.Page,display);
                    else GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,target,chosen.Page,display,projectBoundLevel:true);
                }
                recursive=NonRedundantReads.CompileCrossLevelCandidate(catalog,target.Id,chosen.Page.Id,
                    new[]{"id",parent?.ColumnName,alternate?.ColumnName}.OfType<string>().Distinct(StringComparer.Ordinal).ToArray(),[]);
            }
            else
            {
                if(global)GlobalCrossTableTarget.RequireCrossTableName(catalog,target,chosen.Page,display,
                    allowAccount:true,projectBoundLevel:true);
            }
            var deleted=targetColumns.SingleOrDefault(c=>c.ColumnName=="delete_no");
            if(deleted is not null&&(deleted.LogicalType!="datetime"||deleted.IsDbNotNull!=0||!ts.IsPhysical(deleted)))throw Unsupported();
            var id=sourceColumns.Single(c=>c.ColumnName==prefix+"_id");var name=sourceColumns.Single(c=>c.ColumnName==prefix+"_name");
            var sharedList=allowDictionaryList&&alternate is null&&id.ControlKind=="List"&&
                NonRedundantReads.MatchesCrossTableDictionaryList(catalog,source,id,target,chosen.Page,display);
            var plain=allowDictionaryList?CrossTableStorageColumns.IsPlainAuxiliary(id):id.ControlKind.Length==0;
            var controlSlot=id.ControlKind=="CascadeTree"&&controls.Any(c=>c.Id==id.Id);
            // INT 层只有在使用真实的同位宽业务键时才能参加现有名称和父范围证明。
            var compatibleKey=id.LogicalType is "string" or "int64"||id.LogicalType=="int32"&&alternate?.LogicalType=="int32";
            if(!compatibleKey||id.IsDbNotNull!=0||!sourceStorage.IsPhysical(id)||id.IsVirtualColumn!=0||Join(id)||
                !plain&&!controlSlot&&!sharedList||
                id.LinkConfigTableId.Length>0&&id.LinkConfigTableId!=target.Id||name.LogicalType!="string"||name.IsDbNotNull!=0||!sourceStorage.IsPhysical(name))throw Unsupported();
            if(textKey&&id.LogicalType!="string")throw Unsupported();
            // 是否声明全局与本页是否按项目读取是两种独立的元数据事实。
            var projectScoped=!global||GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,chosen.Page,allowListPage:true);
            result.Add(new(key,prefix,target.Id,target.TableName,chosen.Page.Id,display.Id,parent?.ColumnName,projectScoped?project!.LogicalType:null,deleted is not null,chosen.Page.WhereSql,chosen.Condition.Plan)
            {
                AlternateKey=alternate?.ColumnName,
                TextKey=textKey,
                Int32Key=alternate?.LogicalType=="int32",
                RecursiveCandidate=recursive
            });ids.Add(id);names.Add(name);previous=target;previousKey=alternate;
        }
        if(ids[^1].Id!=control.Id)throw Unsupported();
        // 来源兼任候选时，真实父和名称不能被同一条链的归一化改写。
        var managed=ids.Concat(names).Select(field=>field.ColumnName).ToHashSet(StringComparer.Ordinal);
        if(result.Where(level=>level.TableId==source.Id).Any(level=>
            level.Parent is not null&&managed.Contains(level.Parent)||
            managed.Contains(sourceColumns.Single(field=>field.Id==level.NameId).ColumnName)))throw Unsupported();
        return new(control,Array.AsReadOnly(result.ToArray()),Array.AsReadOnly(ids.ToArray()),Array.AsReadOnly(names.ToArray()));
    }
    /// <summary>共享前缀由协调器验证；单链和共享链均由正式数据层证明缓存归属及派生名称。</summary>
    private static IReadOnlyList<RelationCacheDefinition> Prove(MetadataCatalog catalog,TableMetadata source,IReadOnlyList<Branch> branches)
    {
        if(branches.Count>1)_=new SharedCrossTableCoordinator(branches.Select(b=>new SharedCrossTableBranch(b.Control.Id,b.Levels.Select((level,index)=>new SharedCrossTableSlot(b.Ids[index].ColumnName,b.Names[index].ColumnName,b.Ids[index].LogicalType,LevelIdentity(level)){TextKey=level.TextKey}).ToArray())).ToArray());
        var physical=new List<RelationCacheDefinition>();var derived=new List<RelationCacheDefinition>();
        foreach(var uses in branches.SelectMany(b=>b.Ids.Select((id,index)=>(Branch:b,Id:id,Index:index))).GroupBy(x=>x.Id.Id,StringComparer.Ordinal))
        {
            var chosen=uses.OrderBy(x=>x.Branch.Control.Id==x.Id.Id?0:1).ThenBy(x=>x.Branch.Control.Id,StringComparer.Ordinal).First();var b=chosen.Branch;var level=b.Levels[chosen.Index];var target=catalog.ConfigTables.Single(t=>t.Id==level.TableId);var value=catalog.ConfigColumns.Single(c=>c.ConfigTableId==target.Id&&c.Id==level.NameId);
            var definition=CacheDefinition(catalog,source,b,chosen.Index,value.Id,b.Names[chosen.Index].Id);
            if(definition.CrossTableAccountPageId is null&&definition.CrossTableRecursivePageId is null&&MetadataStoragePolicy.ForTable(catalog,target).IsPhysical(value))physical.Add(definition);else derived.Add(definition);
        }
        _=RelationMutationPlan.Compile(catalog,physical);DerivedCrossTableCaches.Validate(catalog,derived,physical);
        return derived;
    }

    /// <summary>各类副本共用该层冻结的目标页、账号及递归范围。</summary>
    private static RelationCacheDefinition CacheDefinition(MetadataCatalog catalog,TableMetadata source,Branch branch,int index,
        string valueId,string cacheId)
    {
        var level=branch.Levels[index];
        var globalPages=branch.Levels.Where(item=>GlobalCrossTableTarget.Declared(catalog.ConfigTables.Single(table=>table.Id==item.TableId)))
            .ToDictionary(item=>item.Key,item=>item.PageId,StringComparer.Ordinal);
        var recursivePage=level.RecursiveCandidate is not null?level.PageId:null;
        return new(source.Id,branch.Ids[index].Id,level.TableId,valueId,cacheId,false)
        {
            CrossTableColumnId=branch.Control.Id,CrossTableLevelKey=level.Key,
            CrossTablePageId=globalPages.GetValueOrDefault(level.Key),
            CrossTableGlobalPages=globalPages.Count==0?null:new ReadOnlyDictionary<string,string>(globalPages),
            CrossTableAccountPageId=recursivePage is null&&level.Condition?.Variables.Count>0?level.PageId:null,
            CrossTableRecursivePageId=recursivePage
        };
    }
    /// <summary>目标角色包含完整祖先，重复表名或数值ID不代表同一父身份。</summary>
    internal static string Identity(RedundantSharedParentPlan plan)=>JsonSerializer.Serialize(plan.Levels.Select(LevelIdentity));
    /// <summary>层内身份及条件冻结为普通文本，不序列化可执行SQL计划的私有状态。</summary>
    private static string LevelIdentity(RedundantSharedParentLevel level)=>JsonSerializer.Serialize(new{level.TableId,level.PageId,level.NameId,level.Parent,level.ConditionDefinition,level.AlternateKey,level.TextKey});
    /// <summary>来源和目标均须显式发布，后台选择不是请求授权。</summary>
    private static void Realm(MetadataCatalog catalog,TableMetadata table,PageMetadata page){if(table.YzProjectId!=catalog.YzProjectId||page.YzProjectId!=catalog.YzProjectId||!catalog.YzAdminTypes.Any(a=>a.Id==page.YzAdminTypeId&&a.YzProjectId==catalog.YzProjectId))throw Unsupported();}
    /// <summary>真实物理标量身份排除虚拟、联接及凭据；字段类型由调用点继续限制。</summary>
    private static bool Scalar(MetadataStoragePlan plan,TableMetadata table,ColumnMetadata column)=>column.ConfigTableId==table.Id&&plan.IsPhysical(column)&&column.IsVirtualColumn==0&&!Join(column)&&!ExactDataManageValues.IsSensitiveField(column.ColumnName)&&column.ControlKind is not("FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CheckBoxList" or "MultiList")&&column.LogicalType is not("json" or "binary");
    /// <summary>沿原显示／编辑开关判断候选字段可读性。</summary>
    private static bool Readable(PageColumnMetadata field)=>Flag(field,"isInGrid",field.IsShow==1)||Flag(field,"isInEdit",field.IsEdit==1);
    /// <summary>整数／布尔开关不接受普通字符串true。</summary>
    private static bool Flag(PageColumnMetadata field,string key,bool fallback)=>field.Extra.TryGetValue(key,out var value)?value.ValueKind==JsonValueKind.True||value.ToString()=="1":fallback;
    /// <summary>精确页不能通过另一范围降级。</summary>
    private static bool Exact(PageMetadata page)=>page.Extra.TryGetValue("exactDataManageMatchField",out var value)&&value.ValueKind!=JsonValueKind.Null&&!string.IsNullOrWhiteSpace(value.ToString());
    /// <summary>结构JSON必须为无重复键对象。</summary>
    private static void Object(JsonElement value){if(value.ValueKind!=JsonValueKind.Object||value.EnumerateObject().Select(p=>p.Name).Distinct(StringComparer.Ordinal).Count()!=value.EnumerateObject().Count())throw Unsupported();}
    /// <summary>固定定义不接受附加查询或动态页面。</summary>
    private static bool Extra(JsonElement value)=>new[]{"whereSql","where","sql","pageId","filterMatchMode"}.Any(k=>value.TryGetProperty(k,out _));
    /// <summary>标识符只接收文本，不将对象或数值隐式转换。</summary>
    private static string Text(JsonElement value,string key,string fallback)=>!value.TryGetProperty(key,out var item)||item.ValueKind==JsonValueKind.Null?fallback:item.ValueKind==JsonValueKind.String?JavaWhitespace.IsBlank(item.GetString())?fallback:item.GetString()!:throw Unsupported();
    /// <summary>联接标志仅采用原布尔及整数语义。</summary>
    private static bool Join(ColumnMetadata column)=>column.Extra.TryGetValue("isJoinColumn",out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
    /// <summary>不适用的旧路径返回只读空计划，不开放新用途。</summary>
    private static IReadOnlyDictionary<string,RedundantSharedParentPlan> Empty()=>new ReadOnlyDictionary<string,RedundantSharedParentPlan>(new Dictionary<string,RedundantSharedParentPlan>(StringComparer.Ordinal));
    /// <summary>拒绝信息不包含连接或业务内容。</summary>
    private static NotSupportedException Unsupported()=>new("R1跨表父范围尚未取得完整固定元数据证明。");
}
