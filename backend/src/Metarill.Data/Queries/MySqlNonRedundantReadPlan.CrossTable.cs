using System.Collections.ObjectModel;
using System.Text.Json;
using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;

namespace Metarill.Data.Queries;

/// <summary>隐藏原始ID位只供存储核验，不能混入公开VO；有效性表达式供同范围COUNT／统计复用。</summary>
internal sealed record MySqlCrossTableProjection(CrossTableSparseSelection Selection,IReadOnlyDictionary<string,string> RawSlots,string Validity,string Reachable,
    IReadOnlySet<string> Int32NodeFields,string? SharedGroupKey=null,bool RequireRowValidity=false);

public static partial class MySqlNonRedundantReadCompiler
{
    /// <summary>固定页面提供名称时，表级节点和父键仍从原层位读取。</summary>
    private static string CrossLevelName(JsonElement entry, string? pageName = null)
    {
        var name = pageName ?? Value(entry, "nameField");
        return CascadeTreeStorageColumns.NormalizePrimaryField(name.Length == 0 ? "name" : name);
    }

    private sealed partial class Builder
    {
        private readonly Dictionary<string,NonRedundantCrossTableScope> crossTables;
        internal string CrossAliasPrefix{get;init;}="cross";
        private readonly Dictionary<string,MySqlCrossTableProjection> crossProjections=new(StringComparer.Ordinal);
        private readonly Dictionary<string,IReadOnlyDictionary<string,(string Sql,string Type)>> crossValues=new(StringComparer.Ordinal);
        private readonly Dictionary<(string Path,string Field),PublishedRelationKey> joinedCrossOrigins=new();
        private readonly Dictionary<string,object?> crossConstants=new(StringComparer.Ordinal);
        private readonly Dictionary<string,PageMetadata> crossNameSourcePages=new(StringComparer.Ordinal);
        internal PageMetadata? CrossNameSourcePage { get; init; }

        /// <summary>层位别名逐段带上已发布页面，重复目标表也各自使用自己的页面。</summary>
        private PageMetadata? CrossNamePage(string alias)=>
            alias==rootAlias?CrossNameSourcePage??(ControlConditionJoins.Contains(output)?ConditionSourcePage:null):
                crossNameSourcePages.GetValueOrDefault(alias);
        private sealed record CrossLevel(TableMetadata Table,ColumnMetadata Name,ColumnMetadata? Parent,NonRedundantCrossTableTargetScope Scope,PageMetadata Page,IReadOnlySet<string> LogicalFields,IReadOnlySet<string>? SelfTreeFields=null,ColumnMetadata? AlternateKey=null,IReadOnlySet<string>? JoinedFields=null)
        {
            internal bool HasNestedScope=>LogicalFields.Count>0||JoinedFields is {Count:>0};
            internal bool PublishedProjectScope{get;init;}
            internal string KeyColumn=>AlternateKey?.ColumnName??"id";
            internal bool TextKey=>AlternateKey?.LogicalType=="string";
        }

        /// <summary>中间行使用独立的级联路径；按请求取值和按持有副本的行取值采用各自的绑定。</summary>
        private static string CrossValueKey(string owner,string source,bool joinedLabel,CascadeCacheOwner? cacheOwner)
            =>!joinedLabel?owner+":"+source:owner+":"+source+":joined-label:"+cacheOwner?.Alias;

        /// <summary>逻辑祖先可能没有关联表字段，直接联接只认本页已绑定的层位与目标表。</summary>
        private (TableMetadata Table,PageMetadata Page)? PublishedRootCrossTarget(ColumnMetadata relation,string? ownerAlias)
        {
            if(ownerAlias!=rootAlias||matching||root.IsRongyu!=0||relation.ConfigTableId!=root.Id)return null;
            (TableMetadata Table,PageMetadata Page)? target=null;
            foreach(var binding in crossTables.Values)
            {
                var control=columns[root.Id].Values.Single(column=>column.Id==binding.SourceColumnId);
                var levels=CrossTableStorageColumns.DictionaryLevels(control);
                for(var index=0;index<levels.Count;index++)
                {
                    var level=levels[index];
                    if(relation.ColumnName!=level.Prefix+"_id")continue;
                    if(levels.Count!=binding.Levels.Count||
                        catalog.ConfigPages.SingleOrDefault(page=>page.Id==binding.Levels[index].PageId) is not{} selected||
                        !tables.TryGetValue(selected.ConfigTableId,out var candidate)||candidate.TableName!=level.Table||
                        target is{} previous&&selected.Id!=previous.Page.Id)
                        throw new InvalidOperationException("级联联接字段没有唯一的实际发布目标表。");
                    target=(candidate,selected);
                }
            }
            return target;
        }

        /// <summary>通过级联键读取当前层实际公开的单值，沿用目标列原类型。</summary>
        private bool IsPublishedCrossScalar(TableMetadata target,PageMetadata page,ColumnMetadata value,ColumnMetadata output)=>
            IsOrdinaryJoinedScalar(storage[target.Id],target,value,output)||
            value.LogicalType==output.LogicalType&&!ExactDataManageValues.IsSensitiveField(output.ColumnName)&&
            (CrossTableStorageColumns.IsPublishedStoredProjection(catalog,target,storage[target.Id],page,value)||
                NonRedundantReads.PublishedCrossDerivedProjection(catalog,target,page,value) is not null);

        /// <summary>全局业务页可从本页已绑定的稀疏层级续接同类型物理字段，实际层级键由读取计划再次核对。</summary>
        private bool IsPublishedGlobalCrossJoin(ColumnMetadata output)
        {
            if(output.IsVirtualColumn!=0||!CrossEnabled(output,"isJoinColumn"))return false;
            var path=RelationStorageColumns.ReadJoinPath(output).Split('.');
            if(path.Length!=2||path.Any(segment=>!MetadataValidation.IsIdentifier(segment))||
                JoinForeign(root,path[0]) is not {} key||!key.ColumnName.EndsWith("_id",StringComparison.Ordinal)||
                PublishedRootCrossTarget(key,rootAlias) is not{} published)return false;
            var target=Target(key,ownerAlias:rootAlias);
            return columns[target.Id].TryGetValue(path[1],out var terminal)&&
                IsPublishedCrossScalar(target,published.Page,terminal,output);
        }

        /// <summary>从末层向根还原整条路径，联接名称保留已证明的物理终点。</summary>
        private (string Sql,string Type) CrossValue(TableMetadata table,string owner,ColumnMetadata source,CrossTableSparseSelection selection,NonRedundantCrossTableScope binding,string name,bool labelPath=false,bool scopeOnly=false,CascadeCacheOwner? cacheOwner=null,bool joinedLabel=false,bool followPublishedKey=false)
        {
            origin=null;var key=CrossValueKey(owner,source.Id,joinedLabel,cacheOwner);
            var rootPath=!scopeOnly&&table.Id==root.Id&&owner==rootAlias;
            if(!crossValues.TryGetValue(key,out var values))
            {
                if(!labelPath&&!scopeOnly&&(table.Id!=root.Id||owner!=rootAlias))
                    throw new NotSupportedException("跨表逻辑投影要求当前实体或已证明的嵌套候选。");
                if(GlobalCrossTableTarget.Declared(table))
                {
                    if(labelPath&&!scopeOnly&&(SelectedMultiPage is null||table.Id!=root.Id||owner!=rootAlias))
                        throw new NotSupportedException("全局递归名称要求实际绑定的多值目标页。");
                    GlobalDerivedRelationSource.RequireTable(catalog,table);
                }
                else if(!columns[table.Id].TryGetValue("yz_project_id",out var sourceProject)||!storage[table.Id].IsPhysical(sourceProject))
                    throw new NotSupportedException("项目内跨表逻辑投影要求真实物理项目列。");
                var rootDefinition=Definition(source);if(HasExtraScope(rootDefinition))throw new NotSupportedException("跨表额外范围不能在固定读取中忽略。");
                var entries=rootDefinition.GetProperty("levels").EnumerateArray().ToArray();if(entries.Length!=binding.Levels.Count)throw new InvalidOperationException("跨表目标页绑定与固定层数不符。");
                var levels=new List<CrossLevel>();
                for(var index=0;index<entries.Length;index++)
                {
                    var entry=entries[index];if(HasExtraScope(entry))throw new NotSupportedException("跨表层级额外范围不能忽略。");
                    var target=tables.Values.SingleOrDefault(item=>item.TableName==Value(entry,"table"))??throw new InvalidOperationException("跨表目标不属于当前发布项目。");
                    if(target.IsRongyu is not(0 or 1))throw new NotSupportedException("跨表读取要求普通实体目标。");ValidateTarget(target);
                    var bindingLevel = binding.Levels[index];
                    var page=catalog.ConfigPages.SingleOrDefault(item=>item.Id==bindingLevel.PageId&&item.ConfigTableId==target.Id)??throw new InvalidOperationException("跨表目标页与固定目标表不符。");
                    if(page.YzProjectId.Length>0&&page.YzProjectId!=catalog.YzProjectId||CrossText(page,"exactDataManageMatchField").Length>0)throw new NotSupportedException("跨表目标页的项目／精确权限范围尚未接线。");
                    var alternate=CrossTableStorageColumns.AlternateLevelKey(catalog,target,entry);
                    var global=GlobalCrossTableTarget.Declared(target);if(!global&&(!columns[target.Id].TryGetValue("yz_project_id",out var project)||!storage[target.Id].IsPhysical(project)))throw new InvalidOperationException("跨表目标缺少真实物理项目范围。");
                    var baseName = CrossLevelName(entry);
                    var display=Column(target,CrossLevelName(entry,bindingLevel.NameField));
                    if (!display.ColumnName.Equals(baseName, StringComparison.OrdinalIgnoreCase))
                    {
                        var parentField = index == 0 ? "" : Value(entry, "parentField");
                        if (!columns[target.Id].TryGetValue(baseName, out var originalDisplay) ||
                            CrossTableStorageColumns.DictionaryListPage(catalog, target, originalDisplay, parentField)?.Id != page.Id ||
                            CrossTableStorageColumns.DictionaryListPage(catalog, target, display, parentField)?.Id != page.Id)
                            throw new NotSupportedException("跨表页面名称须在原表级使用的同一字典页开放。");
                    }
                    if((display.LogicalType!="string"&&!MultiValueLabel.IsTyped(display.LogicalType))||ExactDataManageValues.IsSensitiveField(display.ColumnName))
                        throw new NotSupportedException("跨表名称须为已证明的非凭据单值。");
                    var selfTreeFields=PublishedSelfTreeConditionFields(catalog,target,page,columns[target.Id].Values.ToArray());
                    var joined=PublishedCascadeJoinedFields(catalog,target,page);
                    var publishedProject=global&&GlobalCrossTableTarget.IsProjectSinglePage(catalog,target,page,allowListPage:true);
                    if(global)
                    {
                        if(selfTreeFields.Count>0)GlobalCrossTableTarget.RequireScopedSelfTreeName(catalog,target,page,display);
                        else GlobalCrossTableTarget.RequireCrossTableCandidate(catalog,target,page,display,projectBoundLevel:true);
                    }
                    if(target.IsRongyu==0)
                    {
                        var proof=new Builder(catalog,target.Id,matching:!global,deferCascadeNames:selfTreeFields.Count>0){CrossNameSourcePage=page}.Compile([display.ColumnName],[]);if(proof.Types[display.ColumnName]!=display.LogicalType||proof.MultiProjections.Count>0||proof.Crosses.Count>0||!proof.Origins.TryGetValue(display.ColumnName,out var terminal)||ExactDataManageValues.IsSensitiveField(terminal.Column))throw new NotSupportedException("跨表派生名称不能借数组、级联或凭据绕过固定终点证明。");
                    }
                    else if(!global&&!CrossPhysical(target,display)&&
                        (!ProjectScopedSingleRelationTarget.IsStoredProjectLabel(catalog,target,display)||
                            CrossTableStorageColumns.DictionaryListPage(catalog,target,display,index==0?"":Value(entry,"parentField"))?.Id!=page.Id))
                        throw new NotSupportedException("冗余目标联接名称必须是实际级联页开放的物理副本。");
                    ColumnMetadata? parent=null;
                    if(index>0)
                    {
                        parent=Column(target,Value(entry,"parentField"));
                        if(target.Id==table.Id&&selection.Slots.Any(slot=>slot.ColumnName==parent.ColumnName))throw new InvalidOperationException("来源角色的父键必须是独立物理外键，不能使用稀疏选择位。");
                        if(levels[^1].TextKey&&parent.LogicalType!="string")throw new NotSupportedException("文本跨表上级键要求真实文本父列。");
                        if(!CrossPhysical(target,parent)||!CascadeTreeStorageColumns.CanStoreParentKey(parent,levels[^1].AlternateKey)||
                            parent.ColumnName is "id" or "yz_project_id" or "insert_manager_id" or "update_manager_id" or "insert_user_id" or "update_user_id"||
                            parent.LinkConfigTableId.Length>0&&parent.LinkConfigTableId!=levels[^1].Table.Id)
                            throw new InvalidOperationException("跨表父键不是上一层的已证明物理外键。");
                    }
                    var slot=columns[table.Id][selection.Slots[index].ColumnName];
                    if(slot.LinkConfigTableId.Length>0&&slot.LinkConfigTableId!=target.Id)
                        throw new InvalidOperationException("跨表来源ID位与目标表声明不一致。");
                    if(selection.Slots[index].LogicalType=="int32"&&alternate?.LogicalType!="int32")
                        throw new InvalidOperationException("稀疏 INT 存储位须引用实际 INT 业务节点键。");
                    var label=selection.Slots[index].ColumnName[..^3]+"_name";if(columns[table.Id].TryGetValue(label,out var declared)&&declared.LogicalType.ToLowerInvariant()!="string")throw new InvalidOperationException("跨表来源显示字段类型与逻辑名称不符。");
                    var logical=RequireCrossCondition(target,page,bindingLevel.Condition,selfTreeFields:selfTreeFields,joinedFields:joined);
                    var level=new CrossLevel(target,display,parent,bindingLevel,page,logical,selfTreeFields,alternate,joined)
                    {PublishedProjectScope=publishedProject};
                    if(global&&(publishedProject||level.HasNestedScope||scopeOnly&&cacheOwner is not null))scopedGlobalCrossTarget=true;
                    levels.Add(level);
                }
                if(levels.Any(level=>level.TextKey))selection=selection.WithTextKeys(levels.Select(level=>level.TextKey).ToArray());
                if(trackReverse&&(labelPath||scopeOnly))
                    foreach(var slot in selection.Slots)
                    {
                        Use(table,columns[table.Id][slot.ColumnName]);
                        Touch(owner,slot.ColumnName);
                    }
                var raw=selection.Slots.ToDictionary(slot=>slot.ColumnName,slot=>owner+"."+Q(slot.ColumnName),StringComparer.Ordinal);var selected=selection.Slots.Select(slot=>Nonempty(raw[slot.ColumnName])).ToArray();
                var valid=string.Join(" AND ",selection.Slots.Select((slot,index)=>
                    ValidCrossSlot(raw[slot.ColumnName],slot.LogicalType,levels[index].TextKey)));
                valid="("+valid+") AND ("+string.Join("+",selected.Select(item=>"(CASE WHEN "+item+" THEN 1 ELSE 0 END)"))+")<=1";
                var targetAliases=new string[levels.Count];
                var rowConditions=new string?[levels.Count];
                for(var index=levels.Count-1;index>=0;index--)
                {
                    var level=levels[index];var alias=CrossAliasPrefix+aliases.Count;aliases.Add("cross:"+key+":"+index,alias);targetAliases[index]=alias;
                    var storedValue=raw[selection.Slots[index].ColumnName];
                    var effective=level.TextKey?NonblankTextKey(storedValue):"NULLIF(BINARY CAST("+storedValue+" AS CHAR),BINARY '')";
                    if(index+1<levels.Count){var parent=levels[index+1].Parent!;var parentValue=targetAliases[index+1]+"."+Q(parent.ColumnName);var parentText=level.TextKey?NonblankTextKey(parentValue):parent.LogicalType.ToLowerInvariant()=="string"?PositiveText(parentValue):"CASE WHEN "+parentValue+">0 THEN CAST("+parentValue+" AS CHAR) END";effective="COALESCE("+effective+","+parentText+")";}
                    if(trackReverse&&(labelPath||scopeOnly))
                    {
                        Touch(alias,"id");
                        if(level.Parent is {} parent)Touch(alias,parent.ColumnName);
                        RegisterReverse(alias,level.Table," FROM "+Q(root.TableName)+" "+rootAlias+string.Concat(joins),effective,"string",level.AlternateKey);
                    }
                    var scope=Scope(level.Table,alias,projectScoped:level.PublishedProjectScope||!GlobalCrossTableTarget.Declared(level.Table));
                    if(level.Scope.Condition is{} condition&&!level.HasNestedScope)
                    {
                        var conditionSql=CascadeLabelCondition(level.Table,level.Page,condition,alias,
                            "mt_cross_scope_"+(multiLabel?aliasPrefix:"")+alias,cacheOwner,globalProjectScope:level.PublishedProjectScope);
                        // 缓存可见性从外层已锁来源行取值，校验有效路径时再使用它。
                        if((cacheOwner??cascadeCacheOwner) is not null&&condition.Variables.Count>0)
                            rowConditions[index]=" AND "+conditionSql;
                        else if(conditionSql.Length>0)scope+=(scope.Length==0?"":" AND ")+conditionSql;
                    }
                    var targetKey=alias+"."+Q(level.KeyColumn);
                    var compareKey=level.TextKey?targetKey:"CAST("+targetKey+" AS CHAR)";
                    var join=" LEFT JOIN "+Q(level.Table.TableName)+" "+alias+" ON BINARY "+compareKey+"=BINARY "+effective+(scope.Length==0?"":" AND "+scope);
                    joins.Add(join);
                    if(refreshFields is not null)maintenanceJoins.Add((alias,join));
                    // 子路径联接使用本层别名，先发布本层联接，再用完整子路径限制本层是否可见。
                    if(level.HasNestedScope)
                    {
                        // 先把别名绑定至原候选页，内部联接才能重用该页的名称规则和反查范围。
                        crossNameSourcePages[alias]=level.Page;
                        if((cacheOwner??cascadeCacheOwner) is not null&&level.JoinedFields is {Count:>0})
                            singleCachePages[alias]=level.Page;
                        rowConditions[index]=" AND "+NestedCrossCondition(level,alias,cacheOwner,selfTreeFields:level.SelfTreeFields,
                            joinedFields:level.JoinedFields,publishedProjectScope:level.PublishedProjectScope);
                    }
                }
                var paths=Enumerable.Range(0,levels.Count).Select(deepest=>"("+selected[deepest]+" AND "+string.Join(" AND ",targetAliases.Take(deepest+1).Select((alias,index)=>alias+".`id` IS NOT NULL"+rowConditions[index]))+")").ToArray();
                var requireVisible=scopeOnly||GlobalCrossCandidate||ScopedRootControls.Contains(source.Id)||
                    levels.Any(level=>level.PublishedProjectScope||level.Scope.Condition?.Variables.Count>0||level.HasNestedScope);
                var result=new Dictionary<string,(string Sql,string Type)>(StringComparer.OrdinalIgnoreCase);
                for(var index=0;index<levels.Count;index++)
                {
                    var slot=selection.Slots[index];var resolved=targetAliases[index]+"."+Q(levels[index].KeyColumn);if(slot.LogicalType=="string")resolved="CAST("+resolved+" AS CHAR)";
                    var ancestors=index+1<levels.Count?string.Join(" OR ",paths.Skip(index+1)):"FALSE";
                    // 账号范围之外的目标不能借直接选择的物理ID参与公开投影、匹配或统计。
                    var direct=requireVisible?paths[index]:selected[index];
                    var idExpression="CASE WHEN "+direct+" THEN "+raw[slot.ColumnName]+" WHEN "+ancestors+" THEN "+resolved+" END";
                    // 来源varchar与目标CAST可能采用不同默认排序规则；逻辑ID显式保持二进制精确比较。
                    if(slot.LogicalType=="string")idExpression="CONVERT(("+idExpression+") USING utf8mb4) COLLATE utf8mb4_bin";
                    result.Add(slot.ColumnName,(idExpression,slot.LogicalType));
                    var level=levels[index];
                    if(joinedLabel||rootPath)joinedCrossOrigins.Add((key,slot.ColumnName),
                        new(new(level.Table.TableName,level.KeyColumn),level.PublishedProjectScope));
                    var labelAlias=targetAliases[index];
                    if(trackReverse&&(labelPath||scopeOnly)&&level.Table.IsRongyu==1)Touch(labelAlias,level.Name.ColumnName);
                    CascadeCacheOwner? nameOwner=null;
                    // 同一表可以在不同层担任不同角色，各名称联接使用本级发布页。
                    if(level.Table.IsRongyu==0)
                    {
                        crossNameSourcePages[labelAlias]=level.Page;
                        if((cacheOwner??cascadeCacheOwner) is {} row&&storage[level.Table.Id].Kind(level.Name)==MetadataFieldStorage.Join)
                        {
                            // 递归名称条件参与副本维护时，内层字典沿原持久来源行绑定账号范围。
                            singleCachePages[labelAlias]=level.Page;
                            nameOwner=row;
                        }
                    }
                    origin=null;
                    var label=level.Table.IsRongyu==0?Resolve(level.Table,labelAlias,level.Name.ColumnName,nameOwner).Sql:
                        labelAlias+"."+Q(level.Name.ColumnName);
                    var text=MySqlMultiValueLabel.Text(label,level.Name.LogicalType);
                    var nameField=slot.ColumnName[..^3]+"_name";
                    if(joinedLabel)
                    {
                        var terminal=level.Table.IsRongyu==0?origin:new(level.Table.TableName,level.Name.ColumnName);
                        MySqlNonRedundantReadPlan.RequireScalarLabelOrigin(terminal);
                        joinedCrossOrigins.Add((key,nameField),new(terminal!));
                    }
                    result.Add(nameField,("CASE WHEN "+string.Join(" OR ",paths.Skip(index))+" THEN "+text+" END","string"));
                }
                // 原槽可用 BIGINT 或文本，实际节点位宽独立保留给父范围校验。
                var int32NodeFields = selection.Slots.Where((_, index) => levels[index].AlternateKey?.LogicalType == "int32")
                    .Select(slot => slot.ColumnName).ToHashSet(StringComparer.Ordinal);
                (scopeOnly?scopedCrossProjections:crossProjections).Add(key,new(selection,new ReadOnlyDictionary<string,string>(raw),
                    valid,"("+string.Join(" OR ",paths)+")",int32NodeFields));
                values=new ReadOnlyDictionary<string,(string Sql,string Type)>(result);crossValues.Add(key,values);
            }
            var value=values[name];
            if(followPublishedKey)
            {
                var projection=crossProjections[key];
                var sql="CASE WHEN ("+projection.Validity+") AND "+projection.Reachable+" THEN "+value.Sql+" END";
                var keyScope=joinedCrossOrigins.GetValueOrDefault((key,name));
                return BindPublishedRelationKey((sql,value.Type),keyScope?.Origin,keyScope?.CrossProjectScope);
            }
            // 联接终点用于标识匹配及回填目录，表达式仍须校验整条路径。
            origin=joinedLabel?joinedCrossOrigins.GetValueOrDefault((key,name))?.Origin:null;
            if(joinedLabel)physicalOriginAlias=null;
            return value;
        }

        /// <summary>文本槽保留原字节，纯空白是坏记录，空串和 null 沿用旧未选择表示。</summary>
        private static string ValidCrossSlot(string value,string type,bool textKey)
        {
            if(type=="int64")return "("+value+" IS NULL OR "+value+">0)";
            var valid=textKey?TextCascadeTreeSql.HasTextKey(value):"BINARY "+value+"=BINARY "+PositiveText(value);
            return "("+value+" IS NULL OR BINARY "+value+"=BINARY '' OR "+valid+")";
        }

        /// <summary>从文本父列得到原字节，不将数字外观解释成整数。</summary>
        private static string NonblankTextKey(string value)=>
            "CASE WHEN "+TextCascadeTreeSql.HasTextKey(value)+" THEN BINARY "+value+" END";

        /// <summary>旧父键允许前导零，但必须是正整数且不越界；按文本规范化，不经浮点或宽松数值转换。</summary>
        private static string PositiveText(string expression)
        {
            var normalized="TRIM(LEADING '0' FROM "+expression+")";return "CASE WHEN "+expression+" REGEXP '^[0-9]+$' AND CHAR_LENGTH("+normalized+") BETWEEN 1 AND 19 AND (CHAR_LENGTH("+normalized+")<19 OR BINARY "+normalized+"<=BINARY '9223372036854775807') THEN "+normalized+" END";
        }
        /// <summary>空文本与null是未选，空格不是规范ID，不依赖数据库忽略尾空格的比较。</summary>
        private static string Nonempty(string expression)=>"("+expression+" IS NOT NULL AND BINARY CAST("+expression+" AS CHAR)<>BINARY '')";
        /// <summary>名称回填和传播用相同来源行范围，目标归属及常量列加入反向依赖。</summary>
        private string AccountCacheScope(AccountScopedCrossCache account,TableMetadata target,string alias,string owner,bool render,
            TableMetadata? sourceTable=null,string? parameterPrefix=null,Func<string,string>? projection=null)
        {
            var predicates=new List<string>();
            foreach(var (targetColumn,sourceColumn) in account.Ownership)
            {
                Use(target,targetColumn);Touch(alias,targetColumn.ColumnName);
                Use(sourceTable??root,sourceColumn);
                if(!render)continue;
                // 文本和整数使用规范十进制字节，拒绝 NULL、前导零和相邻雪花 ID 的近似匹配。
                var sourceText="CAST("+owner+"."+Q(sourceColumn.ColumnName)+" AS CHAR)";
                var targetText="CAST("+alias+"."+Q(targetColumn.ColumnName)+" AS CHAR)";
                predicates.Add("(BINARY "+targetText+"=BINARY "+sourceText+" AND BINARY "+sourceText+"=BINARY "+PositiveText(sourceText)+")");
            }
            if(account.Constants is{} constants)
            {
                var clause=constants.RenderConstants(new MySqlDatabaseProvider(),parameterPrefix??"mt_cross_cache_"+alias,field=>
                {
                    if(projection is not null)return projection(field);
                    Use(target,Column(target,field));Touch(alias,field);
                    return alias+"."+Q(field);
                });
                if(render)
                {
                    foreach(var pair in clause.Parameters)crossConstants.Add(pair.Key,pair.Value);
                    predicates.Add(clause.Sql);
                }
            }
            return string.Join(" AND ",predicates);
        }

        /// <summary>真实物理标量与凭据排除共用发布类型，不把JSON或文件数组当作父键或名称。</summary>
        private bool CrossPhysical(TableMetadata table,ColumnMetadata column)=>storage[table.Id].IsPhysical(column)&&column.IsVirtualColumn==0&&!CrossEnabled(column,"isJoinColumn")&&!ExactDataManageValues.IsSensitiveField(column.ColumnName)&&column.ControlKind is not("FileLibrary" or "MultiSelectPage" or "MultiCheckBoxDatabase" or "CheckBoxList" or "MultiList")&&column.LogicalType.ToLowerInvariant() is not("json" or "binary");
        /// <summary>完整元数据中的目标固定条件必须与绑定相符；精简发布目录也必须提供冻结的常量绑定。</summary>
        private IReadOnlySet<string> RequireCrossCondition(TableMetadata table,PageMetadata page,FixedConditionSqlPlan? binding,
            ColumnMetadata? multiParent=null,IReadOnlySet<string>? selfTreeFields=null,IReadOnlySet<string>? additionalParents=null,
            IReadOnlySet<string>? joinedFields=null)
        {
            var physical=columns[table.Id].Values.Where(column=>CrossPhysical(table,column))
                .ToDictionary(column=>column.ColumnName,column=>column.LogicalType,StringComparer.OrdinalIgnoreCase);
            var syntax=FixedConditionPlan.Compile(page.WhereSql,columns[table.Id].Keys);
            var logical=syntax.Fields.Where(field=>CrossTableStorageColumns.IsLogicalPathField(table,catalog.ConfigColumns,field)||
                selfTreeFields?.Contains(field)==true)
                .ToHashSet(StringComparer.Ordinal);
            var types=new Dictionary<string,string>(physical,StringComparer.OrdinalIgnoreCase);
            foreach(var field in logical)types[field]=Column(table,field).LogicalType;
            foreach(var field in joinedFields??Enumerable.Empty<string>())types[field]=Column(table,field).LogicalType;
            foreach(var field in GlobalPhysicalRelationValue.StoredPageConditionFields(catalog,table,page))
                types[field]=Column(table,field).LogicalType;
            binding?.RequirePhysicalTypes(types);
            var conditions=new List<FixedConditionTerm>();
            foreach(var term in syntax.Terms)
            {
                var variables=term.Values.Where(value=>value.Kind==FixedConditionValueKind.Variable).ToArray();
                if(variables.Length==0){conditions.Add(term);continue;}
                if(term.Comparison!=FixedConditionComparison.Equal||term.Values.Count!=1||variables.Length!=1)
                    throw new NotSupportedException("跨表目标的变量条件必须是物理列等值。");
                var variable=variables[0].Text;
                if((multiParent?.ColumnName==term.Field||additionalParents?.Contains(term.Field)==true)&&
                    MultiTargetParentScope.IsParameter(variable))continue;
                if(term.Field=="yz_project_id"&&variable.Equals("current_yz_project_id",StringComparison.OrdinalIgnoreCase))continue;
                if(term.Field=="yz_project_id"||!AccountConditionVariables.IsPageField(variable,term.Field)||
                    logical.Contains(term.Field)||!physical.TryGetValue(term.Field,out var physicalType)||
                    physicalType is not("string" or "int32" or "int64"))
                    throw new NotSupportedException("跨表目标的父上下文或未知账号范围不能忽略。");
                conditions.Add(term);
            }
            if(conditions.Count>0)
            {
                var expected=FixedConditionSqlPlan.Compile(FixedConditionPlan.Compile(string.Join(" AND ",conditions.Select(term=>term.ToDefinition())),types.Keys),types);
                if(binding is null||!binding.SameConstants(expected))throw new InvalidOperationException("跨表目标固定条件缺失或与发布目录不一致。");
            }
            if(binding?.Variables.Count>0&&conditions.Count==0)
                throw new InvalidOperationException("跨表账号条件必须来自完整发布页。");
            return logical;
        }
        /// <summary>沿原整数1／布尔true合同判断开关，不额外解释文本true为启用。</summary>
        private static bool CrossEnabled(ColumnMetadata column,string key)=>column.Extra.TryGetValue(key,out var value)&&(value.ValueKind==JsonValueKind.True||value.ToString()=="1");
        /// <summary>仅从记录扩展读取固定标量，不把表／页面元数据转成字段或SQL。</summary>
        private static string CrossText(MetadataRecord record,string key)=>record.Extra.TryGetValue(key,out var value)&&value.ValueKind!=JsonValueKind.Null?value.ToString():"";
        /// <summary>层级结构外的动态SQL／目标页映射仍保留原门禁，不默认为空范围。</summary>
        private static bool HasExtraScope(JsonElement element)=>new[]{"whereSql","where","sql","pageId","filterMatchMode"}.Any(key=>element.TryGetProperty(key,out _));
    }
}
