using System.Globalization;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data.Queries;
using Metarill.Runtime.Persistence;
namespace Metarill.Runtime.Files;

/// <summary>文件父范围读取已锁来源的R0真实稀疏选择或R1实际物理父键，不接收请求伪造值。</summary>
internal sealed class FileCrossParentScope
{
    private sealed record Target(string Table,string PageId,string NameId,string? ProjectType,bool SoftDelete,string? Parent,FixedConditionSqlPlan? Condition,
        NonRedundantReadPlan? LogicalPlan=null,string KeyColumn="id",bool TextKey=false,RedundantListParentScope? ListScope=null,
        RedundantListParentFormScope? FormScope=null,GlobalListParentRecordPlan? ListRecord=null,bool Int32Key=false);
    private readonly CrossTableSparseSelection? selection;
    private readonly FileSharedCrossParentScope? shared;
    private readonly RedundantSharedParentPlan? redundant;
    private readonly Target[] targets;
    internal string SourceId{get;}
    internal int Level{get;}
    internal bool IsShared=>shared is not null;
    internal bool TextKey=>shared?.TextKeyAt(Level)??targets[Level].TextKey;

    /// <summary>共享组键类型取自每个已验证的独立分支。</summary>
    internal bool TextKeyAt(int index)=>targets[index].TextKey;
    /// <summary>文件精确读取复用当前父级已发布的绑定，R1 只读取物理父键。</summary>
    internal IReadOnlyList<NonRedundantCrossTableScope> ReadBindings{get;}=[];
    internal IReadOnlyList<string> StorageNames=>redundant is not null?new[]{redundant.ColumnName}:shared?.StorageNames??selection!.Slots.Select(slot=>slot.ColumnName).ToArray();
    /// <summary>来源表单依赖随实际记录读取，路径身份仍由原物理父键决定。</summary>
    internal IEnumerable<string> ListSourceFields=>targets.SelectMany(target=>
        target.ListRecord?.SourceFields??target.FormScope?.Forms.Values.Select(column=>column.ColumnName)??[]);
    /// <summary>只有当前父层可提供等值证明，目标页、名称和物理主键须一致。</summary>
    internal bool CoversGlobalParent(string table,string page,string name)=>shared is not null
        ?shared.CoversTarget(StorageNames[Level],table,page,name)
        :redundant is null&&CoversTargetAt(Level,table,page,name);
    /// <summary>共享编译器只读取已冻结的分支目标身份，不重新解释目录。</summary>
    internal bool CoversTargetAt(int level,string table,string page,string name)=>level>=0&&level<targets.Length&&targets[level].Table==table&&targets[level].PageId==page&&targets[level].NameId==name&&targets[level].KeyColumn=="id";
    /// <summary>路径字段、目标与常量在发布时冻结；构造器不暴露任意SQL或在线替换入口。</summary>
    private FileCrossParentScope(string sourceId,int level,CrossTableSparseSelection selection,Target[] targets,
        NonRedundantCrossTableScope binding)
    {
        SourceId=sourceId;Level=level;this.selection=selection;this.targets=targets;ReadBindings=[binding];
    }
    /// <summary>共享包装器使用同一组身份与全局槽位，不能冒充某一条分支。</summary>
    internal FileCrossParentScope(string sourceId,int level,FileSharedCrossParentScope shared,
        IReadOnlyList<NonRedundantCrossTableScope> bindings)
    {
        SourceId=sourceId;Level=level;this.shared=shared;targets=[];ReadBindings=bindings;
    }
    /// <summary>R1只读取实际物理父键，目标路径在发布时冻结，不重新编码来源祖先。</summary>
    internal FileCrossParentScope(RedundantSharedParentPlan plan)
    {
        redundant=plan;
        SourceId="r1:"+plan.ColumnId;
        Level=plan.Levels.Count-1;
        targets=plan.Levels.Select(level=>new Target(level.TableName,level.PageId,level.NameId,level.ProjectType,
            level.SoftDelete,level.Parent,level.Condition,level.RecursiveCandidate,level.KeyColumn,level.TextKey,
            level.ListScope,level.FormScope,level.ListRecord,level.Int32Key)).ToArray();
    }
    /// <summary>只有普通R0固定跨表的ID位可取得逻辑父证明，selfTree及普通外键继续原边界。</summary>
    internal static FileCrossParentScope? Compile(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata column)
    {
        if(table.IsRongyu!=0)return null;var groups=SharedCrossTableSparseSelection.CompileAll(table,catalog.ConfigColumns.Where(c=>c.ConfigTableId==table.Id));var group=groups.SingleOrDefault(g=>g.Slots.Any(slot=>slot.ColumnName==column.ColumnName));if(group is not null)return FileSharedCrossParentScope.Compile(catalog,table,page,column,group);var members=groups.SelectMany(g=>g.Branches).Select(b=>b.SourceColumnId).ToHashSet(StringComparer.Ordinal);var matches=new List<(ColumnMetadata Source,CrossTableSparseSelection Selection,int Level)>();
        foreach(var source in catalog.ConfigColumns.Where(field=>field.ConfigTableId==table.Id&&field.ControlKind=="CascadeTree"))
        {
            if(members.Contains(source.Id))continue;using var json=JsonDocument.Parse(source.ControlDetail);if(CascadeSourceMode.Read(json.RootElement)=="selfTree")continue;
            var codec=CrossTableSparseSelection.Compile(table,source.Id,catalog.ConfigColumns.Where(field=>field.ConfigTableId==table.Id));var index=codec.Slots.ToList().FindIndex(slot=>slot.ColumnName==column.ColumnName);if(index>=0)matches.Add((source,codec,index));
        }
        if(matches.Count==0)return null;if(matches.Count!=1)throw new NotSupportedException("文件逻辑父范围不能共享稀疏层位。");var match=matches[0];
        var branch=CompileBranch(catalog,table,page,match.Source,match.Selection,match.Level,
            allowExactSource:true,allowTextKeys:true);
        // 单控件继续完整数据层证明；共享组在收齐所有同伴范围后一次证明。
        _=NonRedundantReads.CompileWithCrossTables(catalog,table.Id,["id"],[branch.Binding],[column.ColumnName]);return branch.Scope;
    }
    /// <summary>固定分支的页覆盖、目标页／常量与物理身份共用同一编译器，构造器不提供在线替换入口。</summary>
    internal static (FileCrossParentScope Scope,NonRedundantCrossTableScope Binding) CompileBranch(MetadataCatalog catalog,TableMetadata table,PageMetadata page,ColumnMetadata source,CrossTableSparseSelection selection,int levelIndex,bool allowExactSource=false,bool allowTextKeys=false)
    {
        var overlay = catalog.ConfigPageColumns.SingleOrDefault(field => field.ConfigPageId == page.Id && field.ConfigColumnId == source.Id)
            ?.Extra.GetValueOrDefault("controlDetail").ToString();
        if (!CrossTableStorageColumns.KeepsDefinition(source.ControlDetail, overlay, allowPageRoleAliases: true,
            allowPageNames: table.IsRongyu == 0))
            throw new NotSupportedException("文件跨表页覆盖不能改变固定存储链。");
        if(!allowExactSource&&page.Extra.TryGetValue("exactDataManageMatchField",out var exact)&&exact.ValueKind!=JsonValueKind.Null&&!string.IsNullOrWhiteSpace(exact.ToString()))throw new NotSupportedException("文件跨表精确权限尚需独立证明。");
        using var definition=JsonDocument.Parse(source.ControlDetail);
        using var pageDefinition=string.IsNullOrWhiteSpace(overlay)?null:JsonDocument.Parse(overlay);
        var bindings=new List<NonRedundantCrossTableTargetScope>();var targets=new List<Target>();
        foreach(var level in definition.RootElement.GetProperty("levels").EnumerateArray())
        {
            var target=catalog.ConfigTables.Single(item=>item.TableName==level.GetProperty("table").GetString());var storage=MetadataStoragePolicy.ForTable(catalog,target);var columns=storage.PhysicalColumns;
            var displayedLevel=pageDefinition?.RootElement.GetProperty("levels")[targets.Count]??level;
            var name=LevelName(displayedLevel);
            var originalName=LevelName(level);
            var parent=targets.Count==0?null:level.GetProperty("parentField").GetString();
            var display=catalog.ConfigColumns.Single(column=>column.ConfigTableId==target.Id&&
                column.ColumnName.Equals(name,StringComparison.OrdinalIgnoreCase));
            // 名称可来自已证明的单值联接，父键仍必须物理；下方完整跨表编译继续证明类型、终点与范围。
            var parentColumn=parent is null ? null : columns.Single(column=>column.ColumnName==parent);
            IEnumerable<PageMetadata> candidates;
            if (!name.Equals(originalName, StringComparison.OrdinalIgnoreCase))
            {
                // 使用原字典页的父范围及条件。其它字典公开同一简称时也不能参与附件授权。
                var original = catalog.ConfigColumns.Single(column => column.ConfigTableId == target.Id &&
                    column.ColumnName.Equals(originalName, StringComparison.OrdinalIgnoreCase));
                var bound = CrossTableStorageColumns.DictionaryNameOverridePage(catalog, target, original, display, parent ?? "");
                if (bound is null) throw new NotSupportedException("附件级联名称须在原表级使用的同一字典页开放。");
                candidates = [bound];
            }
            else
            {
                var implicitPrimary = CrossTableStorageColumns.IsImplicitDictionaryPrimaryLabel(catalog, target, display, storage);
                var required = new[] { implicitPrimary ? null : display, parentColumn }.OfType<ColumnMetadata>()
                    .Select(column => column.Id).ToArray();
                candidates = catalog.ConfigPages.Where(candidate => candidate.ConfigTableId == target.Id &&
                    required.All(id => catalog.ConfigPageColumns.Any(field => field.ConfigPageId == candidate.Id &&
                        field.ConfigColumnId == id && Readable(field))));
            }
            var pages=candidates.Select(candidate=>(Page:candidate,Condition:CrossTableParentCondition.CompileNestedCandidate(catalog,target,candidate,storage)))
                .Where(item=>item.Condition.Allowed).ToArray();
            if(pages.Length!=1)throw new NotSupportedException("文件跨表每层需要唯一固定可读目标页。");
            var chosen=pages[0];bindings.Add(new(chosen.Page.Id,chosen.Condition.Plan){NameField=display.ColumnName});
            var global=GlobalCrossTableTarget.Declared(target);
            if(global)
            {
                if(chosen.Condition.HasSelfTree)GlobalCrossTableTarget.RequireScopedSelfTreeName(catalog,target,chosen.Page,display);
                else GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,target,chosen.Page,display,projectBoundLevel:true);
            }
            // 附件路径与原级联按实际字典页的项目范围读取。
            var projectScoped=!global||GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,chosen.Page,allowListPage:true);
            var project=projectScoped?columns.Single(field=>field.ColumnName=="yz_project_id"):null;
            var alternate=CrossTableStorageColumns.AlternateLevelKey(catalog,target,level);
            var logical=chosen.Condition.HasLogical?NonRedundantReads.CompileCrossLevelCandidate(catalog,target.Id,chosen.Page.Id,
                new[]{"id",parent,alternate?.ColumnName}.OfType<string>().Distinct(StringComparer.Ordinal).ToArray(),[]):null;
            targets.Add(new(target.TableName,chosen.Page.Id,display.Id,project?.LogicalType,
                columns.Any(field=>field.ColumnName=="delete_no"),parent,chosen.Condition.Plan,logical,alternate?.ColumnName??"id",
                alternate?.LogicalType=="string",Int32Key:alternate?.LogicalType=="int32"));
        }
        if(targets.Any(target=>target.TextKey))
        {
            if(!allowTextKeys||catalog.DatabaseProvider!="mysql")throw new NotSupportedException("文件文本父键要求已发布的 MySQL 跨表路径。");
            selection=selection.WithTextKeys(targets.Select(target=>target.TextKey).ToArray());
        }
        var binding=new NonRedundantCrossTableScope(source.Id,bindings.AsReadOnly());
        return(new FileCrossParentScope(source.Id,levelIndex,selection,targets.ToArray(),binding),binding);

        static string LevelName(JsonElement level) =>
            level.TryGetProperty("nameField", out var label) && !string.IsNullOrWhiteSpace(label.GetString())
                ? CascadeTreeStorageColumns.NormalizePrimaryField(label.GetString()!) : "name";
    }
    /// <summary>原页面显式显示／编辑标志优先，与文件可读列及生成目标页规则保持同一语义。</summary>
    private static bool Readable(PageColumnMetadata field)=>field.IsVisibleInGrid()||field.IsVisibleInEdit();
    /// <summary>同一控件只解析一次完整父链，多条父等值条件共同消费同一组实际节点。</summary>
    internal static async Task<long[]> ValuesAsync(IReadOnlyList<FileCrossParentScope> scopes,SqlRowStore store,IReadOnlyDictionary<string,object?> record,RuntimeActor actor,bool locking,CancellationToken token)=>
        (await KeyValuesAsync(scopes,store,record,actor,locking,token)).Select(FileReferenceScope.CanonicalId).ToArray();

    /// <summary>从真实稀疏路径返回各父级的规范整数文本或精确业务文本。</summary>
    internal static async Task<string[]> KeyValuesAsync(IReadOnlyList<FileCrossParentScope> scopes,SqlRowStore store,IReadOnlyDictionary<string,object?> record,RuntimeActor actor,bool locking,CancellationToken token)
    {
        var values=new Dictionary<string,string[]>(StringComparer.Ordinal);
        foreach(var group in scopes.GroupBy(scope=>scope.SourceId,StringComparer.Ordinal))
            values.Add(group.Key,await group.First().PathKeysAsync(store,record,actor,locking,token));
        return scopes.Select(scope=>scope.Level<values[scope.SourceId].Length&&values[scope.SourceId][scope.Level].Length>0?values[scope.SourceId][scope.Level]:
            throw new UnauthorizedAccessException("所选层位未提供当前文件父范围。")).ToArray();
    }
    /// <summary>只读使用同一快照，写入及删除复用原事务的当前锁读，值与元数据标识符分别处理。</summary>
    internal async Task<long[]> PathAsync(SqlRowStore store,IReadOnlyDictionary<string,object?> record,RuntimeActor actor,bool locking,CancellationToken token)=>
        (await PathKeysAsync(store,record,actor,locking,token)).Select(FileReferenceScope.CanonicalId).ToArray();

    internal async Task<string[]> PathKeysAsync(SqlRowStore store,IReadOnlyDictionary<string,object?> record,RuntimeActor actor,bool locking,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(shared is not null)return await shared.PathKeysAsync(store,record,actor,locking,token);
        var selected=redundant is null?ReadSelection(record):new CrossTableSelectedKey(Level,ReadPhysicalParent(record));
        if(selected is null)throw new UnauthorizedAccessException("文件来源没有真实跨表父选择。");
        // 按实际选中的路径一次绑定账号，缺少归属时不向数据库发出只带固定常量的查询。
        var project=FileReferenceScope.PositiveId(actor.ProjectId);
        var logical=targets.Take(selected.Level+1).Select(target=>target.LogicalPlan?.BindAccount(actor)).ToArray();
        var conditions=targets.Take(selected.Level+1).Select(target=>target.Condition?.BindAccount(actor)).ToArray();
        var listConditions=redundant is null?[]:targets.Select(target=>BindListCondition(target,actor,record)).ToArray();
        var session=store.Session;var transaction=session.CurrentTransaction;
        if(locking&&transaction is null)throw new InvalidOperationException("文件逻辑父锁必须加入原事务。");
        var listRecord=targets[selected.Level].ListRecord;
        if(transaction is null&&(listRecord is not null||logical.Any(plan=>plan is not null)))
            return await session.InReadSnapshotAsync(()=>PathKeysAsync(store,record,actor,false,token),token);
        if(listRecord is not null&&!await listRecord.ExistsAsync(session,FileReferenceScope.CanonicalId(selected.Id),actor,record,locking,token))
            throw new UnauthorizedAccessException("实际下拉父级不在已发布的上级范围。");
        await using var owned=transaction is null?session.Provider.CreateConnection(session.Options):null;var connection=transaction?.Connection??owned??throw new InvalidOperationException("文件父路径连接不可用。");if(owned is not null)await owned.OpenAsync(token);
        var result=new string[selected.Level+1];var current=selected.Id;
        for(var index=selected.Level;index>=0;index--)
        {
            var target=targets[index];string? parent;
            var listCondition=redundant is null?null:listConditions[index];
            if(logical[index] is{} plan)
            {
                var reader=new NonRedundantReader(session);
                var key=NodeValue(target,current);
                var filters=new FixedReadFilter[]{target.TextKey?FixedReadFilter.ForTextTree(target.KeyColumn,[current]):new(target.KeyColumn,FixedReadComparison.Equal,key)};
                var rows=target.KeyColumn=="id"?await reader.KeyRowsAsync(plan,[],[(long)key],token,actor.ProjectId,currentRead:locking):
                    locking?await reader.CurrentRowsAsync(plan,filters,[],2,token,actor.ProjectId):
                    await reader.RowsAsync(plan,filters,[],2,token,actor.ProjectId);
                if(rows.Count!=1||KeyText(rows[0][target.KeyColumn],target.TextKey)!=current)
                    throw new UnauthorizedAccessException("文件跨表目标缺失、已删除或不在固定范围。");
                parent=target.Parent is null?null:Convert.ToString(rows[0][target.Parent],CultureInfo.InvariantCulture);
                if(listCondition is not null)
                    await ReadPhysicalNode(target,listCondition,current,project,session,connection,locking,token);
            }
            else
            {
                var condition=conditions[index];
                if(listCondition is not null)condition=condition?.And(listCondition)??listCondition;
                parent=await ReadPhysicalNode(target,condition,current,project,session,connection,locking,token);
            }
            result[index]=current;
            if(index>0)current=KeyText(parent,targets[index-1].TextKey);
        }
        return result;
    }

    /// <summary>从读取快照或写事务中的实际来源行绑定下拉条件。</summary>
    private static FixedConditionSqlPlan? BindListCondition(Target target,RuntimeActor actor,IReadOnlyDictionary<string,object?> record)
    {
        if(target.ListRecord is not null)return null;
        var fixedScope=target.ListScope?.BindAccount(actor);
        if(target.FormScope is not { } form)return fixedScope;
        var formScope=FileParentScope.BindRecordCondition(form.Condition,form.Forms,actor,record);
        return fixedScope?.And(formScope)??formScope;
    }

    /// <summary>纯物理目标继续执行原精确键读取；逻辑目标从固定候选读计划取得同样的父键。</summary>
    private static async Task<string?> ReadPhysicalNode(Target target,FixedConditionSqlPlan? condition,string current,long project,
        Metarill.Data.DatabaseSession session,System.Data.Common.DbConnection connection,bool locking,CancellationToken token)
    {
        var provider=session.Provider;
        await using var command=provider.CreateCommand(connection);
        command.Transaction=session.CurrentTransaction;

        string Parameter(string name,object value)
        {
            var parameter=command.CreateParameter();
            parameter.ParameterName=name;
            parameter.Value=value;
            command.Parameters.Add(parameter);
            return provider.ParameterPlaceholder(name);
        }

        var select="SELECT "+provider.QuoteIdentifier(target.KeyColumn)+(target.Parent is null?"":","+provider.QuoteIdentifier(target.Parent));
        var field=provider.QuoteIdentifier(target.KeyColumn);
        var node=Parameter("node",NodeValue(target,current));
        var sql=select+" FROM "+provider.QuoteIdentifier(target.Table)+" WHERE "+
            (target.TextKey?"BINARY "+field+"=BINARY "+node:field+"="+node);
        if(target.ProjectType is not null)
            sql+=" AND "+provider.QuoteIdentifier("yz_project_id")+"="+Parameter("project",
                target.ProjectType=="string"?project.ToString(CultureInfo.InvariantCulture):(object)project);
        if(target.SoftDelete)sql+=" AND "+provider.QuoteIdentifier("delete_no")+" IS NULL";
        if(condition is not null)sql+=" AND "+condition.BindConstants(command,session,"file_cross");
        command.CommandText=locking?provider.BuildSelectForUpdate(sql):sql;

        await using var reader=await command.ExecuteReaderAsync(token);
        if(!await reader.ReadAsync(token)||KeyText(reader.GetValue(0),target.TextKey)!=current)
            throw new UnauthorizedAccessException("文件跨表目标缺失、已删除或不在固定范围。");
        return target.Parent is null||await reader.IsDBNullAsync(1,token)?null:
            Convert.ToString(reader.GetValue(1),CultureInfo.InvariantCulture);
    }

    /// <summary>实际列值必须符合已声明的标量类型。只有整数协议拒绝前导零。</summary>
    private string ReadPhysicalParent(IReadOnlyDictionary<string,object?> record)
    {
        if(redundant is null||!record.TryGetValue(redundant.ColumnName,out var value)||
            (redundant.LogicalType,value) is not (("string",string) or ("int64",long) or ("int32",int)))
            throw new UnauthorizedAccessException("实际R1物理父键类型无效。");
        return KeyText(value,TextKey);
    }
    private static string NumberText(long value)=>value.ToString(CultureInfo.InvariantCulture);
    private static string KeyText(object? value,bool textKey)=>textKey?FileTextKey(value):NumberText(FileReferenceScope.CanonicalId(value));

    /// <summary>附件路径按已发布的节点键类型绑定，越界时直接拒绝当前父级。</summary>
    private static object NodeValue(Target target,string current)
    {
        if(target.TextKey)return FileTextKey(current);
        var id=FileReferenceScope.CanonicalId(current);
        if(!target.Int32Key)return id;
        if(id>int.MaxValue)throw new UnauthorizedAccessException("文件跨表父键超出实际字段范围。");
        return (int)id;
    }

    private static string FileTextKey(object? value)=>value is string key&&!JavaWhitespace.IsBlank(key)
        ?key:throw new UnauthorizedAccessException("文件跨表实际文本父键无效。");

    /// <summary>仅转换编码器的纯存储异常，数据库与连接异常必须向上传播。</summary>
    private CrossTableSelectedKey? ReadSelection(IReadOnlyDictionary<string,object?> record)
    {
        try{return selection!.ReadStoredKey(selection.Slots.ToDictionary(slot=>slot.ColumnName,slot=>record.TryGetValue(slot.ColumnName,out var value)?value:throw new InvalidOperationException("缺少实际稀疏位。")));}
        catch(InvalidOperationException invalid){throw new UnauthorizedAccessException("文件来源稀疏选择无效。",invalid);}
    }
}
