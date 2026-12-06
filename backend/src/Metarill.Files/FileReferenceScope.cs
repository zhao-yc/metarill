using System.Globalization;
using System.Text.Json;
using Metarill.Data;
using Metarill.Data.Queries;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Runtime.Files;

/// <summary>同一页可比较父键原值，数值键仍按整数顺序取得文件父锁。</summary>
internal readonly record struct FileParentKey(long Id,string? Text=null)
{
    internal string Identity=>Text??Id.ToString(CultureInfo.InvariantCulture);
}

internal sealed record FileParentScope(ColumnMetadata Source, TableMetadata Parent, ColumnMetadata? Project, bool HasSoftDelete,
    string? PublishedPageId = null, FixedConditionSqlPlan? PublishedCondition = null, NonRedundantReadPlan? PublishedRead = null,
    GlobalListParentRecordPlan? PublishedRecord = null, GlobalExactListParentPlan? PublishedExact = null,
    IReadOnlyDictionary<string,ColumnMetadata>? PublishedForms = null)
{
    internal NumericSelfTreeParentPlan? SelfTree { get; init; }
    internal TextSelfTreeParentPlan? TextSelfTree { get; init; }

    /// <summary>已发布的文本祖先路径保留实际存储值及字节，其余父键使用原数值合同。</summary>
    internal FileParentKey ReadStoredKey(IReadOnlyDictionary<string,object?> record)
    {
        if(TextSelfTree is null)return new(ReadStoredId(record));
        if(record.GetValueOrDefault(Source.ColumnName) is not string key||JavaWhitespace.IsBlank(key))
            throw new UnauthorizedAccessException("文件来源的文本树父键无效。");
        return new(0,key);
    }

    /// <summary>按来源字段声明选择实际字典读取计划。</summary>
    internal Task<bool> ExistsAsync(DatabaseSession session,FileParentKey key,RuntimeActor actor,bool locking,
        CancellationToken token,IReadOnlyDictionary<string,object?> record,IRuntimeAuthorization? authorization)=>
        TextSelfTree is { } tree
            ?key.Text is { } text?tree.ExistsAsync(session,text,actor,locking,token):Task.FromResult(false)
            :ExistsAsync(session,key.Id,actor,locking,token,record,authorization);

    /// <summary>来源快照同时投影真实父键和已发布的条件依赖。</summary>
    internal IEnumerable<string> StoredFields =>
        (PublishedExact?.SourceFields ?? PublishedRecord?.SourceFields ??
            PublishedForms?.Values.Select(column => column.ColumnName) ?? []).Prepend(Source.ColumnName);

    /// <summary>文本外键必须保留父主键的唯一拼写，下载和写事务都核对实际存储值。</summary>
    internal long ReadStoredId(IReadOnlyDictionary<string, object?> record)
    {
        var value = record.GetValueOrDefault(Source.ColumnName);
        if(SelfTree is { } tree)
        {
            // 已存类型与物理选值列一致。字符串存储保留原协议并验证规范拼写。
            var key=(Source.LogicalType,value) switch
            {
                ("int32",int narrow)=>narrow,
                ("int64",long wide)=>wide,
                ("string",string text)=>FileReferenceScope.CanonicalId(text),
                _=>0L
            };
            if(key<=0||tree.Key.LogicalType=="int32"&&key>int.MaxValue)
                throw new UnauthorizedAccessException("文件来源的整数树父键无效。");
            return key;
        }
        return Project is null || Source.LogicalType.ToLowerInvariant() is "string" or "text" or "varchar"
            ? FileReferenceScope.CanonicalId(value)
            : FileReferenceScope.PositiveId(value);
    }

    /// <summary>附件读取和写入共用已发布父范围。当前读沿原事务持锁，普通读取复用来源快照。</summary>
    internal async Task<bool> ExistsAsync(DatabaseSession session, long id, RuntimeActor actor, bool locking, CancellationToken token,
        IReadOnlyDictionary<string,object?>? record=null,IRuntimeAuthorization? authorization=null)
    {
        if(SelfTree is { } tree)
            return await tree.ExistsAsync(session,id,actor,locking,token);
        if(PublishedExact is { } exact)
            return await exact.ExistsAsync(session,id,actor,authorization,locking,token,
                record??throw new UnauthorizedAccessException("父范围缺少实际来源记录。"));
        if(PublishedRecord is { } source)
            return await source.ExistsAsync(session,id,actor,
                record??throw new UnauthorizedAccessException("父范围缺少实际来源记录。"),locking,token);
        if (PublishedRead is { } read)
        {
            // 派生条件由业务父页计划执行，当前读同时保护判定所依赖的级联记录。
            var rows = await new NonRedundantReader(session).KeyRowsAsync(read.BindAccount(actor), [], [id],
                token, actor.ProjectId, currentRead: locking);
            return rows.Count == 1;
        }
        var condition = BindCondition(actor, record);
        var provider = session.Provider;
        var transaction = session.CurrentTransaction;
        await using var owned = transaction is null ? provider.CreateConnection(session.Options) : null;
        var connection = transaction?.Connection ?? owned ?? throw new InvalidOperationException("文件读取事务连接不可用。");
        if (owned is not null) await connection.OpenAsync(token);
        await using var command = provider.CreateCommand(connection);
        command.Transaction = transaction;

        string Parameter(string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
            return provider.ParameterPlaceholder(name);
        }

        var key = provider.QuoteIdentifier("id");
        var query = "SELECT " + key + " FROM " + provider.QuoteIdentifier(Parent.TableName) +
            " WHERE " + key + "=" + Parameter("parent_id", id);
        if (Project is { } owner)
            query += " AND " + provider.QuoteIdentifier("yz_project_id") + "=" +
                Parameter("parent_project", FileReferenceScope.IdentityValue(owner, FileReferenceScope.PositiveId(actor.ProjectId)));
        if (HasSoftDelete) query += " AND " + provider.QuoteIdentifier("delete_no") + " IS NULL";
        if (condition is not null) query += " AND " + condition.BindConstants(command, session, "file_parent");
        command.CommandText = locking ? provider.BuildSelectForUpdate(query) : query;
        return await command.ExecuteScalarAsync(token) is not null;
    }

    /// <summary>附件从实际持久行取得下拉依赖，区分投影漏列与真实空值。</summary>
    private FixedConditionSqlPlan? BindCondition(RuntimeActor actor, IReadOnlyDictionary<string,object?>? record)
    {
        if (PublishedCondition is not { } condition) return null;
        return BindRecordCondition(condition, PublishedForms, actor, record);
    }

    /// <summary>物理父键和级联父路径共用已发布的表单字段与真实账号绑定。</summary>
    internal static FixedConditionSqlPlan BindRecordCondition(FixedConditionSqlPlan condition,
        IReadOnlyDictionary<string,ColumnMetadata>? forms, RuntimeActor actor, IReadOnlyDictionary<string,object?>? record)
    {
        if (forms is not { Count: > 0 }) return condition.BindAccount(actor);
        var variables = new Dictionary<string,object?>(StringComparer.Ordinal);
        foreach (var variable in condition.Variables)
        {
            if (!forms.TryGetValue(variable, out var field))
            {
                variables.Add(variable, AccountConditionVariables.Require(actor, variable));
                continue;
            }
            if (record is null || !record.TryGetValue(field.ColumnName, out var value))
                throw new UnauthorizedAccessException("实际来源记录缺少已发布的下拉依赖字段。");
            variables.Add(variable, FixedConditionSqlPlan.BindScalar(value, field.LogicalType));
        }
        return condition.BindVariables(variables);
    }
}

internal sealed record FilePageScope(IReadOnlyList<FileParentScope> Parents,FixedConditionSqlPlan? Condition,IReadOnlyList<string> ConditionFields)
{
    /// <summary>逻辑父路径与物理外键分开保存，不能覆盖已锁来源记录的真实列值。</summary>
    internal IReadOnlyList<FileCrossParentScope> Crosses{get;init;}=[];
    /// <summary>同页共享路径已经证明的物理全局父，只比较实际锁定源值，不再按不存在的项目列查询。</summary>
    internal IReadOnlyList<ColumnMetadata> GlobalParents{get;init;}=[];
    internal NonRedundantReadPlan? LogicalConditionPlan { get; init; }
    /// <summary>已授权业务写入后，只保留当前账号的物理归属条件。</summary>
    internal FixedConditionSqlPlan? AccountCondition { get; init; }

    /// <summary>附件来源只投影实际父外键及本页已发布的表单依赖。</summary>
    internal IEnumerable<string> StoredParentFields => Parents.SelectMany(parent => parent.StoredFields)
        .Concat(Crosses.SelectMany(cross => cross.ListSourceFields));

    /// <summary>同一固定条件只验证真实来源主键；调用方沿文件读取快照或业务写事务执行。</summary>
    internal static async Task<bool> MatchesAsync(Metarill.Data.DatabaseSession session,NonRedundantReadPlan plan,
        FixedConditionSqlPlan? condition,long recordId,string projectId,bool currentRead,CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(condition);
        var rows=await new NonRedundantReader(session).KeyRowsAsync(plan,[],[recordId],token,projectId,condition,currentRead);
        return rows.Count==1;
    }
}

/// <summary>发布时固定项目/父等值及物理标量常量，与生成页面共用条件AST和数据类型绑定。</summary>
internal static class FileReferenceScope
{
    /// <summary>兼容父范围编译调用；生产观察者和读取器消费发布时缓存的完整计划。</summary>
    internal static IReadOnlyList<FileParentScope> Compile(MetadataCatalog catalog,TableMetadata table,PageMetadata page)=>CompilePage(catalog,table,page).Parents;
    /// <summary>未知变量/数组/派生/凭据条件整体拒绝；不会只保留已知父项而丢弃其它限制。</summary>
    internal static FilePageScope CompilePage(MetadataCatalog catalog,TableMetadata table,PageMetadata page)
    {
        try
        {
            var result=new List<FileParentScope>();var globalParents=new List<ColumnMetadata>();var pending=new List<(ColumnMetadata Source,TableMetadata Parent,ColumnMetadata? Project,bool Deleted)>();var crosses=new List<FileCrossParentScope>();var constants=new List<FixedConditionTerm>();
            var storage=MetadataStoragePolicy.ForTable(catalog,table);
            var columns=storage.PhysicalColumns;
            var declared=RelationStorageColumns.Expand(table,catalog.ConfigColumns.Where(column=>column.ConfigTableId==table.Id));
            var crossFields=new HashSet<string>(StringComparer.Ordinal);
            var selfTreeFields=new HashSet<string>(StringComparer.Ordinal);
            var syntax=FixedConditionPlan.Compile(page.WhereSql,declared.Select(column=>column.ColumnName));
            // 文件范围与生成业务页使用各自发布角色的同一联接证明。
            var joinedFields=GlobalCrossTableTarget.Declared(table)
                ?GlobalCrossTableTarget.PageJoinedConditionFields(catalog,table,page)
                :ProjectScopedSingleRelationTarget.JoinedPageFields(catalog,table,page);
            var redundant=RedundantSharedParents.Compile(catalog,table.Id,page.Id);
            foreach(var term in syntax.Terms)
            {
                var column=declared.Single(candidate=>candidate.ColumnName==term.Field);
                var crossField=CrossTableStorageColumns.IsLogicalPathField(table,declared,column.ColumnName);
                var selfTree=CascadeTreeStorageColumns.IsLogicalNameField(table,declared,column.ColumnName);
                var logical=crossField||selfTree||joinedFields.Contains(column.ColumnName);
                var variables=term.Values.Where(value=>value.Kind==FixedConditionValueKind.Variable).ToArray();
                if(variables.Length==0)
                {
                    var multiNames=columns.Any(source=>source.ControlKind=="MultiSelectPage"&&source.ColumnName.EndsWith("_ids",StringComparison.Ordinal)&&column.ColumnName==source.ColumnName[..^4]+"_names");
                    var credential=table.Id=="6031906809708544"&&table.TableName=="yz_manager"&&column.ColumnName is "password" or "salt" or "old_password";
                    if(column.IsVirtualColumn!=0||(!logical&&!storage.IsPhysical(column))||
                        column.LogicalType.Equals("json",StringComparison.OrdinalIgnoreCase)||column.ControlKind is "FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase"||multiNames||credential)throw Unsupported();
                    if(crossField)crossFields.Add(column.ColumnName);
                    if(selfTree)selfTreeFields.Add(column.ColumnName);
                    constants.Add(term);continue;
                }
                if(!storage.IsPhysical(column))throw Unsupported();
                if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||variables.Length!=1)throw Unsupported();
                var variable=variables[0].Text;
                if(AccountConditionVariables.IsSupported(variable))
                {
                    if(column.ColumnName=="yz_project_id"||!AccountConditionVariables.IsPageField(variable,column.ColumnName)||!IdentityType(column.LogicalType)||
                        !GlobalPhysicalRelationValue.IsScalar(MetadataStoragePolicy.ForTable(catalog,table),table,column)||
                        logical)throw Unsupported();
                    constants.Add(term);
                    continue;
                }
                var project=variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase);
                if(!project&&!variable.Equals("parent_id",StringComparison.OrdinalIgnoreCase)&&!variable.Equals("parentId",StringComparison.OrdinalIgnoreCase))throw Unsupported();
                if((column.ColumnName=="yz_project_id")!=project||!IdentityType(column.LogicalType))throw Unsupported();
                if(project)continue;
                if(redundant.TryGetValue(column.Id,out var physicalParent)){crosses.Add(new FileCrossParentScope(physicalParent));continue;}
                if(FileCrossParentScope.Compile(catalog,table,page,column) is{} cross){crosses.Add(cross);continue;}
                if(MySqlNonRedundantReadCompiler.CompileNumericSelfTreeParent(catalog,table,page,column) is{} tree)
                {
                    result.Add(new(column,tree.Target,null,false){SelfTree=tree});
                    continue;
                }
                if(MySqlNonRedundantReadCompiler.CompileTextSelfTreeParent(catalog,table,page,column) is{} textTree)
                {
                    result.Add(new(column,textTree.Target,null,false){TextSelfTree=textTree});
                    continue;
                }
                // 声明为树业务键的列需要完整树范围，不能回退成同名主键查询。
                if(column.ControlKind=="CascadeTree"&&CascadeTreeStorageColumns.BusinessNodeReference(column.ControlDetail) is not null)
                    throw Unsupported();
                var declaredParent=MultiTargetParentScope.DeclaredPhysicalParent(catalog,column);
                var parents=declaredParent is not null?[declaredParent]:
                    catalog.ConfigTables.Where(candidate=>!string.IsNullOrWhiteSpace(column.LinkConfigTableId)?candidate.Id==column.LinkConfigTableId:candidate.TableName+"_id"==column.ColumnName).ToArray();
                if(parents.Length!=1||parents[0].IsFunctionTable!=0||parents[0].IsView!=0)throw Unsupported();
                var parent=parents[0];var parentColumns=MetadataStoragePolicy.ForTable(catalog,parent).PhysicalColumns;
                var id=parentColumns.SingleOrDefault(candidate=>candidate.ColumnName=="id");var owner=parentColumns.SingleOrDefault(candidate=>candidate.ColumnName=="yz_project_id");
                if(id is null||!LongType(id.LogicalType)||owner is not null&&!IdentityType(owner.LogicalType))throw Unsupported();
                var deleted=parentColumns.SingleOrDefault(candidate=>candidate.ColumnName=="delete_no");
                if(deleted is not null&&(deleted.LogicalType.ToLowerInvariant() is not("datetime" or "timestamp")||deleted.IsDbNotNull!=0))throw Unsupported();
                // 无项目列来源只在同一已发布物理List证明下省略父项目谓词，不能按字段缺失降级。
                if(table.IsRongyu==1&&GlobalCrossTableTarget.Declared(table)&&GlobalCrossTableTarget.Declared(parent)&&
                    !GlobalSingleRelationTarget.HasIndependentGlobalParentPage(catalog,table,page))
                {
                    var published=catalog.ConfigColumns.Single(field=>field.Id==column.Id&&field.ConfigTableId==table.Id);
                    var proof=GlobalSingleRelationTarget.RequireCached(catalog,table,published,parent);
                    result.Add(proof.FixedPhysicalConstantPage
                        ?CompilePublishedPhysicalCondition(catalog,column,parent,null,deleted is not null,proof.Page)
                        :new(column,parent,null,deleted is not null));
                    continue;
                }
                if(GlobalCrossTableTarget.Declared(parent)&&(table.IsRongyu==0||table.IsRongyu==1&&
                    column is ({ControlKind:"List"} or {ControlKind:"SelectPage",LogicalType:"int64"})))
                    pending.Add((column,parent,owner,deleted is not null));
                else{if(owner is null)throw Unsupported();result.Add(new(column,parent,owner,deleted is not null));}
            }
            // 收齐页中实际逻辑父后再验证全局物理父声明与同页等值。
            foreach(var candidate in pending)
            {
                // 独立物理父键按实际发布的单值页验证，逻辑父级已有的范围仍按原路径复核。
                if(crosses.Count==0&&
                    candidate.Source is ({ControlKind:"List"} or {ControlKind:"SelectPage",LogicalType:"int64"})&&
                    (!GlobalCrossTableTarget.Declared(table)||GlobalSingleRelationTarget.HasIndependentGlobalParentPage(catalog,table,page))&&
                    (candidate.Project is null||catalog.ConfigPages.Any(dictionary=>dictionary.ConfigTableId==candidate.Parent.Id&&
                        (GlobalCrossTableTarget.DeclaresExactSingle(candidate.Parent,dictionary)||
                            GlobalCrossTableTarget.IsProjectPhysicalSinglePage(catalog,candidate.Parent,dictionary,allowListPage:candidate.Source.ControlKind=="List")))))
                {
                    var single=table.IsRongyu==0?GlobalSingleRelationTarget.Require(catalog,table,candidate.Source,candidate.Parent,page):
                        GlobalSingleRelationTarget.RequireCached(catalog,table,candidate.Source,candidate.Parent);
                    if(candidate.Project is null||GlobalCrossTableTarget.DeclaresExactSingle(candidate.Parent,single.Page)||
                        GlobalCrossTableTarget.IsProjectPhysicalSinglePage(catalog,candidate.Parent,single.Page,allowListPage:candidate.Source.ControlKind=="List"))
                    {
                        result.Add(CompilePublishedPhysicalParent(catalog,table,page,candidate.Source,candidate.Parent,candidate.Project,candidate.Deleted,single));
                        continue;
                    }
                }
                // 独立路径同样取本页编译出的父层。全局来源还须明确发布实际行项目范围。
                var canUseIndependent = candidate.Source.ControlKind is ("List" or "SelectPage") &&
                    (!GlobalCrossTableTarget.Declared(table) ||
                        GlobalCrossTableTarget.HasExplicitPageProjectScope(catalog, table, page));
                var paths = crosses.Where(cross => cross.IsShared || canUseIndependent).ToArray();
                if(table.IsRongyu!=0||paths.Length==0){if(candidate.Project is null)throw Unsupported();result.Add(new(candidate.Source,candidate.Parent,candidate.Project,candidate.Deleted));continue;}
                CrossTableParentCondition.RequireListControlOverlay(catalog, page, candidate.Source);
                // 实际逻辑父负责发布页范围，物理外键另行执行该下拉自己的附加条件。
                var proof=GlobalSingleRelationTarget.RequireRealtimeForPage(catalog,table,candidate.Source,candidate.Parent,page);
                if(!paths.Any(cross=>cross.CoversGlobalParent(candidate.Parent.TableName,proof.Page.Id,proof.Name.Id)))
                    throw Unsupported();
                var control = CrossTableParentCondition.CompileListControl(catalog, table, page, candidate.Source,
                    candidate.Parent, proof.Page);
                if (control is { } filter)
                    result.Add(new(candidate.Source, candidate.Parent, null, candidate.Deleted, proof.Page.Id,
                        PublishedCondition:filter.UpperRecord is null ? filter.Sql : null,
                        PublishedRecord:filter.UpperRecord, PublishedForms:filter.Forms));
                else
                    globalParents.Add(candidate.Source);
            }
            var fields=constants.Select(term=>term.Field).Distinct(StringComparer.Ordinal).ToArray();
            var condition=CompileConditions(constants,fields);
            var accountTerms=constants.Where(term=>term.Values.Any(value=>value.Kind==FixedConditionValueKind.Variable)).ToArray();
            var accountCondition=accountTerms.Length==constants.Count?condition:
                CompileConditions(accountTerms,accountTerms.Select(term=>term.Field).Distinct(StringComparer.Ordinal).ToArray());
            var membership=crossFields.Count==0&&selfTreeFields.Count==0&&joinedFields.Count==0?null:
                NonRedundantReads.CompilePageMembership(catalog,table,page,fields,crossFields,selfTreeFields);
            return new(result.AsReadOnly(),condition,Array.AsReadOnly(fields))
            {
                Crosses=crosses.AsReadOnly(),GlobalParents=globalParents.AsReadOnly(),LogicalConditionPlan=membership,
                AccountCondition=accountCondition
            };

            FixedConditionSqlPlan? CompileConditions(IReadOnlyList<FixedConditionTerm> terms,string[] allowedFields)
            {
                if(terms.Count==0)return null;
                var definition=string.Join(" AND ",terms.Select(term=>term.ToDefinition()));
                var types=allowedFields.ToDictionary(field=>field,
                    field=>declared.Single(column=>column.ColumnName==field).LogicalType,StringComparer.Ordinal);
                return FixedConditionSqlPlan.Compile(FixedConditionPlan.Compile(definition,allowedFields),types);
            }
        }
        catch(Exception invalid)when(invalid is ArgumentException or InvalidOperationException or JsonException){throw Unsupported();}
    }

    /// <summary>独立物理父键只校验原控件实际发布的父页，派生条件复用业务父级计划。</summary>
    private static FileParentScope CompilePublishedPhysicalParent(MetadataCatalog catalog,TableMetadata table,PageMetadata sourcePage,
        ColumnMetadata source,TableMetadata parent,ColumnMetadata? project,bool deleted,GlobalSingleRelationPlan proof)
    {
        var control=ProjectScopedSingleRelationTarget.ControlScope(catalog,table,source,parent,sourcePage);
        if(GlobalCrossTableTarget.DeclaresExactPage(parent,proof.Page))
        {
            var exact=NonRedundantReads.CompileExactGlobalListParent(catalog,table.Id,sourcePage.Id,source.Id);
            if(exact?.PageId!=proof.Page.Id)throw Unsupported();
            return new(source,parent,project,deleted,proof.Page.Id,PublishedExact:exact);
        }
        var scopedRead=proof.Parent is not null||proof.ScopedLogicalPage||control.Terms.Count>0;
        // 使用同一发布页，防止附件借同表另一页的较宽范围。
        if((scopedRead||source.ControlKind=="SelectPage")&&NonRedundantReads.MultiGlobalParentPageId(catalog,table.Id,sourcePage.Id)!=proof.Page.Id)
            throw Unsupported();
        if(scopedRead)
        {
            if(proof.Parent is not null||control.Variables.Any(variable=>!AccountConditionVariables.IsSupported(variable)))
                return new(source,parent,project,deleted,proof.Page.Id,PublishedRecord:
                    NonRedundantReads.CompileRecordGlobalListParent(catalog,table.Id,sourcePage.Id,source.Id));
            var read=control.Terms.Count==0
                ?NonRedundantReads.CompileMultiGlobalParent(catalog,table.Id,sourcePage.Id)
                :NonRedundantReads.CompileMultiGlobalParent(catalog,table.Id,sourcePage.Id,source.Id);
            return new(source,parent,project,deleted,proof.Page.Id,PublishedRead:read);
        }
        return CompilePublishedPhysicalCondition(catalog,source,parent,project,deleted,proof.Page);
    }

    /// <summary>原物理常量计划和普通发布计划共用相同的固定父记录条件。</summary>
    private static FileParentScope CompilePublishedPhysicalCondition(MetadataCatalog catalog,ColumnMetadata source,
        TableMetadata parent,ColumnMetadata? project,bool deleted,PageMetadata published)
    {
        var condition=CrossTableParentCondition.CompileNestedCandidate(catalog,parent,published,MetadataStoragePolicy.ForTable(catalog,parent));
        if(!condition.Allowed||condition.HasLogical)throw Unsupported();
        return new(source,parent,project,deleted,published.Id,condition.Plan);
    }

    /// <summary>实际父键必须是可表示的正整数，不能把null、浮点或表达式解释为记录身份。</summary>
    internal static long PositiveId(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture);
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new UnauthorizedAccessException("实际记录的父范围无效。");
    }

    /// <summary>范围标识使用正整数的唯一十进制拼写，避免为同一记录引入文本别名。</summary>
    internal static long CanonicalId(object? value)
    {
        var id = PositiveId(value);
        if (Convert.ToString(value, CultureInfo.InvariantCulture) != id.ToString(CultureInfo.InvariantCulture))
            throw new UnauthorizedAccessException("实际记录范围ID不规范。");
        return id;
    }

    /// <summary>查询参数沿用生成器的字符串/整型身份映射，范围不依赖MySQL隐式数值转换。</summary>
    internal static object IdentityValue(ColumnMetadata column, long value) => column.LogicalType.ToLowerInvariant() switch
    {
        "string" or "text" or "varchar" => value.ToString(CultureInfo.InvariantCulture),
        "id" or "long" or "bigint" or "int64" => value,
        "integer" or "int" or "int32" => checked((int)value),
        _ => throw Unsupported()
    };

    /// <summary>只接受生成器明确支持的身份逻辑类型，JSON/日期/小数不作为父键。</summary>
    private static bool IdentityType(string type) => LongType(type) || type.ToLowerInvariant() is "string" or "text" or "varchar" or "integer" or "int" or "int32";
    /// <summary>父主键与生成实体一致，必须为64位整数。</summary>
    private static bool LongType(string type) => type.ToLowerInvariant() is "id" or "long" or "bigint" or "int64";
    /// <summary>能力缺口必须明确拒绝，不能退化成不带范围的查询。</summary>
    private static NotSupportedException Unsupported() => new("该页面包含尚未证明的记录范围或父表定义，文件引用同步拒绝执行。");
}
