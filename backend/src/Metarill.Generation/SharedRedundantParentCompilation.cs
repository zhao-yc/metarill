using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Metarill.Data.Queries;
using System.Text;
using System.Text.Json;
using Metarill.Core.Metadata;
namespace Metarill.Generation;

internal sealed record SharedRedundantParentPath(CrossTableReadModel Read,int Index)
{
    internal CrossTableLevelModel Level=>Read.Levels[Index];
}
/// <summary>R1来源父范围使用已持久化的物理父键，单链和共享目标链均验证真实父记录的固定可见范围。</summary>
internal static class SharedRedundantParentCompilation
{
    private static readonly ConditionalWeakTable<GenerationModel,ConcurrentDictionary<(string,string),IReadOnlyDictionary<string,RedundantSharedParentPlan>>> ParentPlans=new();
    /// <summary>固定跨表父页使用同一范围证明，独立自树与其它跨表控件各有自己的路径。</summary>
    internal static bool Enabled(GenerationModel model,TableModel table,PageModel page)=>
        table.Source.IsRongyu==1&&model.Catalog.DatabaseProvider=="mysql"&&page.Scopes.Any(scope=>scope.Source=="parent")&&
        CrossTableWriteCompilation.ForService(model,table,page).Count>0;
    /// <summary>同一物理父键只能指向一个已冻结目标角色，不能从不同页或名字借用证明。</summary>
    internal static IReadOnlyList<SharedRedundantParentPath> ForColumn(GenerationModel model,TableModel table,PageModel page,ColumnModel column)
    {
        if(table.Source.IsRongyu!=1||!page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.Id==column.Source.Id))return [];
        var shared=SharedCrossTableCompilation.ForPage(model,table,page);
        var plans=CrossTableWriteCompilation.ForService(model,table,page);
        if(shared.Gaps.Count>0)throw new NotSupportedException("R1父范围的全部共享同伴必须通过完整证明。");
        // 原物理 List 父由自己的发布证明处理；仅存在跨表写入链时才匹配级联目标角色。
        if(plans.Count==0)return [];
        var paths=plans.SelectMany(plan=>plan.Levels.Select((level,index)=>new SharedRedundantParentPath(plan.Read,index))).ToArray();
        var matches=paths.Where(path=>path.Level.Prefix+"_id"==column.Source.ColumnName).ToArray();
        var cascadeParent=matches.Length>0;
        if(!cascadeParent)
        {
            // 旧下拉可仅声明字典页；该页仍须匹配级联中已发布的同一父角色。
            var target=MultiTargetParentScope.DeclaredPhysicalParent(model.Catalog,column.Source);
            if(target is null)return [];
            // 项目内下拉与附件共用父级证明，实际目标一致才进入同一条级联路径。
            if(!GlobalCrossTableTarget.Declared(target)&&column.Source.ControlKind!="List")return [];
            if(!CompiledParents(model,table,page).TryGetValue(column.Source.Id,out var physical))return [];
            matches=paths.Where(path=>Matches(physical,path)).ToArray();
        }
        var result=matches.DistinctBy(Identity,StringComparer.Ordinal).ToArray();
        if(result.Length!=1)throw new NotSupportedException("R1跨表父字段缺少唯一固定目标角色。");
        var level=result[0].Level;
        if(level.Target.IsGlobal)
        {
            // 两类物理父键都走已匹配的级联层，使用相同的账号条件和事务读范围。
            if(FixedPageConditionCompilation.HasLogicalFields(level.Page))
                NonRedundantCrossTargetsCompilation.RequireGlobal(model,level.Target,level.Page,level.Name);
            else
                GlobalCrossTableTarget.RequireCrossTableName(model.Catalog,level.Target.Source,level.Page.Source,level.Name.Source,
                    allowAccount:true,projectBoundLevel:true);
        }
        return result;
    }
    /// <summary>仅原层级明确声明的文本业务键进入非数值父协议。</summary>
    internal static bool IsText(GenerationModel model,TableModel table,PageModel page,ColumnModel column)=>
        column.Type=="string?"&&ForColumn(model,table,page,column).Any(path=>path.Level.TextKey);

    /// <summary>两页以相同已发布祖先路径使用文本业务键，才能共享原 parentId。</summary>
    internal static ColumnModel? CommonTextParent(GenerationModel model,TableModel source,PageModel sourcePage,
        TableModel target,PageModel targetPage,bool allowSparseTarget=false,bool allowCompoundSource=false,
        bool allowGlobalExactTarget=false,bool allowGlobalStoredSingleSource=false)
    {
        // 同一文本祖先来自实际发布的字典。全局冗余来源的单值副本仍须逐页证明来源项目。
        var scopedGlobal=allowGlobalExactTarget&&(target.Source.IsRongyu==0||
            (!source.IsGlobal||allowGlobalStoredSingleSource)&&
            CrossTableStorageColumns.DeclaresStoredTextParent(model.Catalog,target.Source,targetPage.Source))&&
            GlobalCrossTableTarget.HasExactPageProjectScope(model.Catalog,target.Source,targetPage.Source);
        if(source.Source.IsRongyu!=1||target.Source.IsRongyu!=1&&(!allowSparseTarget||target.Source.IsRongyu!=0)||
            source.IsGlobal&&(!scopedGlobal||!GlobalDerivedRelationSource.HasRedundantRowProjectScope(model.Catalog,source.Source))||
            target.IsGlobal&&!scopedGlobal||
            source.Source.YzProjectId!=model.Catalog.YzProjectId||target.Source.YzProjectId!=model.Catalog.YzProjectId||
            sourcePage.Source.YzProjectId!=model.Catalog.YzProjectId||targetPage.Source.YzProjectId!=model.Catalog.YzProjectId)
            return null;
        var sourceFields=sourcePage.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column)
            .DistinctBy(column=>column.Source.Id).ToArray();
        if(sourceFields.Length==0||sourceFields.Length>1&&(!allowCompoundSource||target.Source.IsRongyu!=0))
            return null;
        // 共用参数的每个物理字段都须证明同一发布范围和业务键。
        var paths=sourceFields.Select(column=>column.Type=="string?"&&ForColumn(model,source,sourcePage,column) is [var path]?path:null).ToArray();
        if(paths.Any(path=>path is not {Level.TextKey:true})||
            paths.Select(path=>Identity(path!)).Distinct(StringComparer.Ordinal).Count()!=1)
            return null;
        return NonRedundantCrossParentCompilation.SharedTextTarget(model,target,targetPage,paths[0]!);
    }

    /// <summary>完整包逐个证明物理父字段，来源项目与后台必须明确发布。</summary>
    internal static void Require(GenerationModel model,TableModel table,PageModel page)
    {
        if(!Enabled(model,table,page)||table.IsGlobal&&
            !GlobalDerivedRelationSource.HasRedundantRowProjectScope(model.Catalog,table.Source)||
            table.Source.YzProjectId!=model.Catalog.YzProjectId||page.Source.YzProjectId!=model.Catalog.YzProjectId||
            !model.Catalog.YzAdminTypes.Any(admin=>admin.Id==page.Source.YzAdminTypeId&&admin.YzProjectId==model.Catalog.YzProjectId))
            throw new NotSupportedException("R1跨表父范围要求已发布来源及明确项目和后台。");
        if(ExactDataManageCompilation.Declared(page)&&ExactDataManageCompilation.Resolve(model,table,page) is not {Derived:false})
            throw new NotSupportedException("R1跨表父范围的精确管理要求物理单值范围列。");
        var physical=MetadataStoragePolicy.ForTable(model.Catalog,table.Source).PhysicalColumns;
        var plans=CompiledParents(model,table,page);
        foreach(var scope in page.Scopes.Where(scope=>scope.Source=="parent"))
        {
            // 范围在准备前建立，数组及缓存身份以准备后的同ID列为准。
            var prepared=table.Columns.Single(column=>column.Source.Id==scope.Column.Source.Id);
            if(prepared.Type is not("string?" or "long?" or "int?")||prepared.IsJsonArray||prepared.IsManagedCascadeName||
                !physical.Any(column=>column.Id==prepared.Source.Id))
                throw new NotSupportedException("R1父范围必须使用真实标量身份列。");
            var typed=ForColumn(model,table,page,prepared);
            if(typed.Count>0)
            {
                if(!plans.TryGetValue(prepared.Source.Id,out var plan)||typed.Any(path=>!Matches(plan,path)))
                    throw new NotSupportedException("生成及文件R1父定义不一致。");
                continue;
            }
            // 普通外键仍走原 BIGINT 主键身份，只有已发布级联可使用 INT。
            if(prepared.Type=="int?")throw new NotSupportedException("R1 INT 父范围缺少已发布的同位宽级联键。");
            var parent=RelationCompilation.PhysicalParent(model,prepared);
            if(parent is null||parent.Source.Id==table.Source.Id||parent.IsGlobal||parent.Source.IsView!=0||
                parent.Source.IsFunctionTable!=0||parent.Source.YzProjectId!=model.Catalog.YzProjectId||
                !parent.Columns.Any(column=>column.Source.ColumnName=="id"&&column.Type=="long"&&
                    NonRedundantReadCompilation.Physical(model,parent,column)&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn"))||
                !parent.Columns.Any(column=>column.Source.ColumnName=="yz_project_id"&&(column.Type is "long?" or "string?")&&
                    NonRedundantReadCompilation.Physical(model,parent,column)&&!GenerationModel.Enabled(column.Source.Extra,"isJoinColumn")))
                throw new NotSupportedException("R1独立物理父缺少原项目身份，不能猜测全局范围。");
        }
    }
    /// <summary>同一生成快照内缓存业务和附件共用的全量父级证明。</summary>
    private static IReadOnlyDictionary<string,RedundantSharedParentPlan> CompiledParents(GenerationModel model,TableModel table,PageModel page)=>
        ParentPlans.GetValue(model,_=>new()).GetOrAdd((table.Source.Id,page.Source.Id),_=>CompileParents(model,table,page));

    /// <summary>只在业务与附件已证明使用同一实际字典页时接通下拉的独立上级。</summary>
    internal static bool HasListUpper(GenerationModel model, TableModel table, PageModel page, ColumnModel column, PageModel targetPage) =>
        PublishedListLevel(model, table, page, column, targetPage)?.ListRecord is not null;

    /// <summary>名称副本只认领同一物理父键实际使用的已发布条件。</summary>
    internal static bool HasPublishedListScope(GenerationModel model, TableModel table, PageModel page, ColumnModel column, PageModel targetPage) =>
        PublishedListLevel(model, table, page, column, targetPage) is
            { ListRecord: not null } or { FormScope: not null } or { ListScope: not null };

    private static RedundantSharedParentLevel? PublishedListLevel(GenerationModel model, TableModel table, PageModel page,
        ColumnModel column, PageModel targetPage) =>
        table.Source.IsRongyu == 1 && page.Scopes.Any(scope => scope.Source == "parent" && scope.Column.Source.Id == column.Source.Id) &&
        CompiledParents(model, table, page).TryGetValue(column.Source.Id, out var parent) &&
        parent.Levels[^1].PageId == targetPage.Source.Id ? parent.Levels[^1] : null;

    /// <summary>保持原生成器的不支持异常合同，公共编译器仍保留首因供诊断。</summary>
    private static IReadOnlyDictionary<string,RedundantSharedParentPlan> CompileParents(GenerationModel model,TableModel table,PageModel page)
    {
        try{return RedundantSharedParents.Compile(model.Catalog,table.Source.Id,page.Source.Id);}catch(Exception invalid)when(invalid is InvalidOperationException or ArgumentException or JsonException){throw new NotSupportedException("R1公共父定义尚未通过完整证明。",invalid);}
    }
    /// <summary>公共元数据计划与生成器完整读取角色逐层一致，不能单独借用某个有效同伴。</summary>
    private static bool Matches(RedundantSharedParentPlan plan,SharedRedundantParentPath path)=>plan.Levels.Count==path.Index+1&&plan.Levels.Select((level,index)=>level.TableId==path.Read.Levels[index].Target.Source.Id&&level.PageId==path.Read.Levels[index].Page.Source.Id&&level.NameId==path.Read.Levels[index].Name.Source.Id&&level.Parent==path.Read.Levels[index].Parent?.Source.ColumnName&&level.KeyColumn==path.Read.Levels[index].KeyColumn&&level.TextKey==path.Read.Levels[index].TextKey&&level.Int32Key==path.Read.Levels[index].Int32Key).All(value=>value);
    /// <summary>账号、递归、文本业务键和物理下拉条件均进入当前父范围。</summary>
    internal static IReadOnlyList<RedundantSharedParentPlan> AccountPlans(GenerationModel model,TableModel table,PageModel page,
        bool includeInt32Paths=false)
    {
        if(table.Source.IsRongyu!=1||!page.Scopes.Any(scope=>scope.Source=="parent")||
            !Enabled(model,table,page)||
            !includeInt32Paths&&!CrossTableReadCompilation.ForService(model,table,page).Any(read=>read.HasTextKeys)&&
            !page.Scopes.Any(scope=>scope.Source=="parent"&&scope.Column.Source.ControlKind=="List")&&
            !model.Tables.SelectMany(candidate=>candidate.Pages).Any(candidate=>
                FixedPageConditionCompilation.HasAccountVariables(candidate)||FixedPageConditionCompilation.HasLogicalFields(candidate)))return [];
        // 功能表仅传父键时也验证已发布祖先的常量、归属和软删除范围。
        return CompiledParents(model,table,page)
            .Values.Where(path=>includeInt32Paths&&path.Levels[^1].Int32Key||path.Levels.Any(level=>level.RequiresCurrentScope))
            .OrderBy(path=>path.ColumnName,StringComparer.Ordinal).ToArray();
    }

    internal static bool HasAccountPath(GenerationModel model,TableModel table,PageModel page)=>AccountPlans(model,table,page).Count>0;

    /// <summary>按记录入口可用的实际物理下拉范围决定是否先检查父记录。</summary>
    internal static bool HasListParentScope(GenerationModel model,TableModel table,PageModel page)=>
        AccountPlans(model,table,page).Any(path=>path.Levels[^1].ListScope is not null);

    /// <summary>固定源码只携带物理路径和类型化原条件，运行时不重新解释页面元数据。</summary>
    internal static string AccountDeclaration(GenerationModel model,TableModel table,PageModel page,string name,
        bool includeInt32Paths=false)
    {
        var paths=AccountPlans(model,table,page,includeInt32Paths);
        if(paths.Count==0)return "";
        string Level(RedundantSharedParentLevel level)
        {
            var target=model.Tables.Single(candidate=>candidate.Source.Id==level.TableId);
            var scope=target.Pages.Single(candidate=>candidate.Source.Id==level.PageId).Condition;
            var declaration=$"new({Literal(level.Key)},{Literal(level.Prefix)},{Literal(level.TableId)},{Literal(level.TableName)},{Literal(level.PageId)},{Literal(level.NameId)},{Literal(level.Parent)},{Literal(level.ProjectType)},{(level.SoftDelete?"true":"false")},{Literal(level.ConditionDefinition)},{FixedPageConditionCompilation.ConditionExpression(scope)})";
            var members=new List<string>();
            if(level.AlternateKey is not null)members.Add("AlternateKey="+Literal(level.AlternateKey));
            if(level.TextKey)members.Add("TextKey=true");
            if(level.Int32Key)members.Add("Int32Key=true");
            if(level.ListScope is { } list)
                members.Add($"ListScope=new({Literal(list.Definition)},new Dictionary<string,string>{{{string.Join(",",list.Types.Select(pair=>$"[{Literal(pair.Key)}]={Literal(pair.Value)}"))}}})");
            if(level.RecursiveCandidate is not null)
            {
                var outputs=string.Join(",",new[]{"id",level.Parent,level.AlternateKey}.OfType<string>().Distinct(StringComparer.Ordinal).Select(Literal));
                members.Add($"RecursiveCandidate=global::{model.Namespace}.Generated.GeneratedNonRedundantReadCatalog.CompileCrossLevelCandidate({Literal(level.TableId)},{Literal(level.PageId)},new string[]{{{outputs}}},new string[]{{}})");
            }
            return members.Count==0?declaration:declaration+"{"+string.Join(",",members)+"}";
        }
        return $"    private static readonly global::Metarill.Data.Queries.RedundantSharedParentPlan[] {name}=[{string.Join(",",paths.Select(path=>$"new({Literal(path.ColumnId)},{Literal(path.ColumnName)},{Literal(path.LogicalType)},{Literal(path.ControlId)},new global::Metarill.Data.Queries.RedundantSharedParentLevel[]{{{string.Join(",",path.Levels.Select(Level))}}})"))}];\n";
    }
    /// <summary>在查询中验证真实物理父键和目标账号范围；当前写入查询明确取锁。</summary>
    internal static string ApplyAccountScope(GenerationModel model,TableModel table,PageModel page,string plan,string prefix,string locking)=>
        HasAccountPath(model,table,page)?$"        query=global::Metarill.Data.Queries.RedundantSharedParentScopeSql.Apply(query,session,{plan},actor,{Literal(prefix)},{locking});\n":"";

    /// <summary>父参数入口复用同一固定 SQL，候选按实际来源父表缩小计划范围。</summary>
    internal static string RequireListParent(GenerationModel model,TableModel table,PageModel page,string locking,TableModel? target=null)
    {
        if(!AccountPlans(model,table,page).Any(path=>path.Levels[^1].ListScope is not null&&
            (target is null||path.Levels[^1].TableId==target.Source.Id)))return "";
        var filter=target is null?"":$"&&path.Levels[^1].TableId=={Literal(target.Source.Id)}";
        return $$"""
            {
                if(!long.TryParse(parentId,NumberStyles.None,CultureInfo.InvariantCulture,out var listParentKey)||
                    listParentKey<=0||parentId!=listParentKey.ToString(CultureInfo.InvariantCulture))
                    throw new ArgumentException("当前下拉父级要求规范正整数parentId。");
                await global::Metarill.Data.Queries.RedundantSharedParentScopeSql.RequireParentAsync(session,
                    AccountParentScope{{page.Source.Id}}.Where(path=>path.Levels[^1].ListScope is not null{{filter}}).ToArray(),
                    listParentKey,actor,{{locking}},cancellationToken);
            }
        """+"\n";
    }

    private static string Literal(string? value)=>JsonSerializer.Serialize(value);

    /// <summary>候选只验证来源父，目标候选自身的父上下文仍走原逻辑。</summary>
    internal static IReadOnlyList<SharedRedundantParentPath> ForTable(GenerationModel model,TableModel table,PageModel page,TableModel target)=>page.Scopes.Where(scope=>scope.Source=="parent").SelectMany(scope=>ForColumn(model,table,page,scope.Column)).Where(path=>path.Level.Target.Source.Id==target.Source.Id).DistinctBy(Identity,StringComparer.Ordinal).ToArray();
    /// <summary>共享目标角色按完整祖先定义比较，重复表名不能合并两个角色。</summary>
    internal static string Identity(SharedRedundantParentPath path)=>JsonSerializer.Serialize(path.Read.Levels.Take(path.Index+1).Select(level=>new{table=level.Target.Source.Id,page=level.Page.Source.Id,name=level.Name.Source.Id,parent=level.Parent?.Source.Id,condition=level.Page.Source.WhereSql,key=level.AlternateKey?.Source.Id}));
    /// <summary>混合父链按层选键协议。写入及导入使用当前事务的锁读。</summary>
    internal static string ReadPath(SharedRedundantParentPath path,PageModel page,string locking,string parent)=>
        $"CrossReader{page.Source.Id}_{path.Read.Source.Source.Id}(actor,{locking},false)"+
        NonRedundantCrossParentCompilation.PathSuffix(path.Read,path.Index,$"SharedR1ParentKey{page.Source.Id}({parent})");
    internal static string Call(SharedRedundantParentPath path,PageModel page,string locking)=>$"        await {ReadPath(path,page,locking,"parentId")};\n";
    /// <summary>原多值保存和导入沿每条实际物理父路径锁定祖先，目标固定查询继续接收字符串父参数。</summary>
    internal static string ValidateBusinessParent(GenerationModel model,TableModel table,PageModel page,string argument)
    {
        var paths=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column)
            .DistinctBy(column=>column.Source.Id).SelectMany(column=>ForColumn(model,table,page,column)).ToArray();
        if(paths.All(path=>!path.Level.Int32Key))
            return $"        var targetParentId=SharedR1ParentKey{page.Source.Id}({argument});\n"+
                string.Join("\n",paths.Select(path=>$"        await {ReadPath(path,page,"true","targetParentId")};"));
        return $"        var sharedParentKey=SharedR1ParentKey{page.Source.Id}({argument});\n"+
            "        var targetParentId=sharedParentKey.ToString(CultureInfo.InvariantCulture);\n"+
            string.Join("\n",paths.Select(path=>$"        await CrossReader{page.Source.Id}_{path.Read.Source.Source.Id}(actor,true,false)"+
                NonRedundantCrossParentCompilation.PathSuffix(path.Read,path.Index,"sharedParentKey")+";"));
    }
    /// <summary>实际存储复核沿用原父键，只有已写入的记录可以离开固定筛选。</summary>
    internal static string VerifyCall(GenerationModel model,TableModel table,PageModel page,bool afterWrite=true)=>
        Enabled(model,table,page)?$"        await VerifySharedR1Parent{page.Source.Id}Async(entity,actor,parentId,cancellationToken{(afterWrite&&FixedPageConditionCompilation.HasLiteralFilters(page)?",afterWrite:true":"")});\n":"";
    /// <summary>为已证明的R1跨表父页生成私有键解析及写后／删除前实际行复核。</summary>
    internal static string Service(GenerationModel model,TableModel table,PageModel page)
    {
        if(!Enabled(model,table,page))return "";Require(model,table,page);
        // 写前已按真实动作授权。写后以该事务的主键和项目／父键重新核验，避免要求额外详情权限。
        var exact=ExactDataManageCompilation.Declared(page);
        var identity=FixedPageQueryCompilation.For(table,page);
        var fields=identity.IdentityScopes.Where(scope=>exact||scope.Source=="parent").Select(scope=>scope.Column).DistinctBy(column=>column.Source.Id).ToArray();
        var storedQuery=exact?"query":$"Scope{page.Source.Id}(actor,parentId{(HasAccountPath(model,table,page)?",locking:true":"")})";
        var postWriteScope=FixedPageConditionCompilation.HasLiteralFilters(page);
        if(postWriteScope)storedQuery=$"(afterWrite ? SharedR1PostWriteScope{page.Source.Id}(actor,parentId) : {storedQuery})";
        var result=new StringBuilder();
        var textParent=page.Scopes.Any(scope=>scope.Source=="parent"&&IsText(model,table,page,scope.Column));
        if(textParent)
            result.AppendLine("    /// <summary>保留当前页明确发布的文本业务父键。</summary>")
                .AppendLine($"    private static string SharedR1ParentKey{page.Source.Id}(string? value)=>!global::Metarill.Core.Metadata.JavaWhitespace.IsBlank(value)?value:throw new ArgumentException(\"当前页面要求非空文本parentId。\");");
        else
        {
            // 存储槽可以比节点键宽，父参数仍按实际范围的最窄整数类型校验。
            var integerType = fields.Any(field => field.Type == "int?" ||
                ForColumn(model, table, page, field).Any(path => path.Level.Int32Key)) ? "int" : "long";
            result.AppendLine(integerType=="int"
                ?"    /// <summary>父ID必须符合已发布位宽且不接受前导零、符号或空白。</summary>"
                :"    /// <summary>父ID不接受前导零、符号或空白。</summary>")
                .AppendLine($"    private static long SharedR1ParentKey{page.Source.Id}(string? value){{if(!{integerType}.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0||value!=id.ToString(CultureInfo.InvariantCulture))throw new ArgumentException(\"当前页面要求规范正整数parentId。\");return id;}}");
        }
        result.AppendLine("    /// <summary>按实际物理父及来源项目复核，目标父保持固定范围和当前锁读。</summary>").AppendLine($"    private async Task VerifySharedR1Parent{page.Source.Id}Async({table.EntityType} entity,RuntimeActor actor,string? parentId,CancellationToken cancellationToken{(postWriteScope?",bool afterWrite=false":"")})").AppendLine("    {").AppendLine($"        _=SharedR1ParentKey{page.Source.Id}(parentId);")
            .Append(exact?"        var query=mapper.Query();\n"+FixedPageConditionCompilation.Apply(page,"PageCondition"+page.Source.Id,"verify_parent"):"")
            .AppendLine($"        var stored=await {storedQuery}.Where(row=>row.Id==entity.Id).ForUpdate().FirstAsync(row=>new {table.EntityType}{{Id=row.Id,{string.Join(",",fields.Select(column=>column.Property+"=row."+column.Property))}}},cancellationToken);")
            .AppendLine($"        if(stored is null||{string.Join("||",fields.Select(column=>"stored."+column.Property+"!=entity."+column.Property))})throw new InvalidOperationException(\"共享R1实际父归属发生变化，未提交。\");")
            .AppendLine($"        await ValidateParents{page.Source.Id}Async(parentId,actor,cancellationToken);").AppendLine("    }");
        if(postWriteScope)
        {
            result.AppendLine("    /// <summary>写前已授权，当前读按真实账号、项目及原父键核验已保存记录。</summary>")
                .AppendLine($"    private ISelect<{table.EntityType}> SharedR1PostWriteScope{page.Source.Id}(RuntimeActor actor,string? parentId)")
                .AppendLine("    {")
                .AppendLine("        ValidateActor(actor);")
                .AppendLine("        var query = mapper.Query();")
                .Append(BackendRenderer.PhysicalPageIdentity(model,table,page,identity));
            result.Append(BackendRenderer.ApplyAccountIdentity(table,page))
                .Append(ApplyAccountScope(model,table,page,"AccountParentScope"+page.Source.Id,"r1_write","true"))
                .AppendLine("        return query;").AppendLine("    }");
        }
        return result.ToString();
    }
}
