using System.Text.Json;
namespace Metarill.Generation;

/// <summary>每个生成项目只持有一份不可变传播计划，写入方法执行固定计划而不再解析元数据。</summary>
internal static class RelationPropagationRenderer
{
    /// <summary>静态初始化只编译一次，快照是局部变量，不提供在线改写计划入口。</summary>
    internal static string Catalog(GenerationModel model)
    {
        var bindings=RelationPropagationCompilation.Bindings(model);if(bindings.Count==0)return "";var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);var published=RelationPropagationCompilation.Definitions(bindings);
        var crossSources=published.Where(definition=>definition.CrossTableColumnId is not null)
            .Select(definition=>definition.SourceTableId).ToHashSet(StringComparer.Ordinal);
        // 物理传播仍验证整条级联。混合链的冻结目录保留其他层的候选、联接与归属证明。
        var derived=RelationPropagationCompilation.Definitions(RelationPropagationCompilation.DerivedBindings(model)
            .Where(binding=>binding.CrossTableColumnId is not null&&crossSources.Contains(binding.Source.Source.Id)).ToArray());
        var metadata=JsonSerializer.Serialize(ProofMetadata(),options);
        var definitions=JsonSerializer.Serialize(published,options);
        return $$"""

/// <summary>发布项目的关系传播快照，不从HTTP或MCP接收SQL／计划。</summary>
internal static class GeneratedRelationMutation
{
    internal static readonly Metarill.Data.Relations.RelationMutationPlan Plan=Create();
    /// <summary>同时固定元数据与精确字段ID，执行阶段不再持有可变目录。</summary>
    private static Metarill.Data.Relations.RelationMutationPlan Create()
    {
        var options=new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var catalog=System.Text.Json.JsonSerializer.Deserialize<Metarill.Core.Metadata.MetadataCatalog>({{JsonSerializer.Serialize(metadata)}},options)!;
        var definitions=System.Text.Json.JsonSerializer.Deserialize<Metarill.Data.Relations.RelationCacheDefinition[]>({{JsonSerializer.Serialize(definitions)}},options)!;
        return Metarill.Data.Relations.RelationMutationPlan.Compile(catalog,definitions);
    }
}

""";

        Metarill.Core.Metadata.MetadataCatalog ProofMetadata()
        {
            if(derived.Length>0)
                return RelationPropagationCompilation.PublishedMaintenanceMetadata(model,[..published,..derived]);
            var pages=RelationPropagationCompilation.PublishedCascadePages(model,published,out var staticMultiPages);
            var proofFields=RelationPropagationCompilation.PublishedCacheProofFields(model,published,out var rootListPages);
            return GenerationMetadataPublisher.ForRelations(model.Catalog,pages,
                cacheProofFields:proofFields,staticMultiPages:staticMultiPages,rootListPages:rootListPages);
        }
    }
    /// <summary>只在实际被引用的业务键目标生成独立快照，避免扩大权限守卫的入参。</summary>
    internal static IReadOnlyList<ColumnModel> PreviousKeys(GenerationModel model,TableModel table)=>
        RelationPropagationCompilation.Bindings(model)
            .Where(binding=>binding.Target.Source.Id==table.Source.Id&&binding.TargetKey is not null)
            .Select(binding=>binding.TargetKey!)
            .Concat(MixedRelationPropagationCompilation.ForModel(model).MixedTargetKeys(table.Source.TableName))
            .Distinct(StringComparer.Ordinal)
            .Select(key=>table.Columns.Single(column=>column.Source.ColumnName==key)).ToArray();

    /// <summary>通知观察者前传播，异常由同一外层事务回滚；自身被刷新字段补回实体以保证VO一致。</summary>
    internal static string Notify(GenerationModel model,TableModel table,string project,bool batchInsert)
    {
        var bindings=RelationPropagationCompilation.Bindings(model);var catalog=MixedRelationPropagationCompilation.ForModel(model);if(!bindings.Any(binding=>binding.Target.Source.Id==table.Source.Id)&&!catalog.MixedTargets.Contains(table.Source.TableName)&&!catalog.MixedSourceColumns.ContainsKey(table.Source.TableName))return "";
        // 全局目标的记录项目值可能为空或属于其它项目；消费者只使用当前已认证宿主项目。
        if(table.IsGlobal)project="actor.ProjectId";
        var text=$"        var relationPatch={(batchInsert?"insertedCache ?? ":"")}await new Metarill.Data.Relations.ProjectRelationMutationPropagator(session).AfterMutationAsync(global::{model.Namespace}.Generated.GeneratedRelationMaintenance.Catalog, {JsonSerializer.Serialize(table.Source.TableName)},entity.Id,{project},new HashSet<string>(submitted,StringComparer.Ordinal),deleting||allFields,!deleting,cancellationToken{(PreviousKeys(model,table).Count>0?", previousValues: previousRelationKeys":"")});\n";
        var caches=bindings.Where(binding=>binding.Source.Source.Id==table.Source.Id).Select(binding=>binding.Cache).Concat(catalog.MixedSourceColumns.GetValueOrDefault(table.Source.TableName,[]).Select(name=>table.Columns.Single(column=>column.Source.ColumnName==name))).DistinctBy(cache=>cache.Source.Id);
        foreach(var cache in caches)text+=$"        if(relationPatch.ContainsKey({JsonSerializer.Serialize(cache.Source.ColumnName)})){{entity.{cache.Property}=Metarill.Data.Queries.NonRedundantReads.Value<{cache.Type}>(relationPatch,{JsonSerializer.Serialize(cache.Source.ColumnName)});submitted.Add({JsonSerializer.Serialize(cache.Source.ColumnName)});}}\n";
        return text;
    }
}
