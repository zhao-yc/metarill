using System.Collections;
using System.Reflection;
using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Data.Queries;
using Metarill.Data.Relations;
using Metarill.Testing;
using Xunit;
namespace Metarill.Data.Tests;

/// <summary>全局名称缓存位于根/中/末时仍保留原稀疏ID、父关系、来源项目和固定页面。</summary>
public sealed class GlobalCrossCachedTargetTests
{
    /// <summary>实际R0跨表SQL读已有物理名称缓存，不额外联接上游字典或取消普通角色范围。</summary>
    [Theory][InlineData(0,"string","string",false)][InlineData(1,"string","int64",false)][InlineData(2,"int64","string",false)][InlineData(0,"int64","int64",true)]
    public void Cached_global_role_compiles_r0_paths_with_original_scopes(int role,string key,string parent,bool allGlobal)
    {
        var c=GlobalCrossCachedTargetFixture.Create(0,role,key,parent,allGlobal);var before=JsonSerializer.Serialize(c);var plan=MySqlNonRedundantReadCompiler.CompileWithCrossTables(c,"3",["country_name","area_name","place_name"],Scopes(c));
        var from=Get<string>(plan,"From");Assert.Contains("LEFT JOIN `cached_global`",from);Assert.DoesNotContain("JOIN `lookup`",from);Assert.Contains("b.`yz_project_id`=@project_scope_number",Get<string>(plan,"Scope"));Assert.Contains("`lookup_name`",Get<IReadOnlyDictionary<string,string>>(plan,"Expressions")[new[]{"country_name","area_name","place_name"}[role]]);Assert.Equal(before,JsonSerializer.Serialize(c));
    }
    /// <summary>完整三层定义必须共同进入R1物理传播与原维护，而不是只放宽候选读取。</summary>
    [Theory][InlineData(0,"string","string",false)][InlineData(1,"string","int64",false)][InlineData(2,"int64","string",false)][InlineData(0,"int64","int64",true)]
    public void Cached_global_role_compiles_complete_r1_propagation_and_maintenance(int role,string key,string parent,bool allGlobal)
    {
        var c=GlobalCrossCachedTargetFixture.Create(1,role,key,parent,allGlobal);var defs=Definitions(c);var mutation=RelationMutationPlan.Compile(c,defs);Assert.Equal(3,Get<IEnumerable>(mutation,"Bindings").Cast<object>().Count());var maintenance=RelationMaintenanceCatalog.Compile(c,defs);var pair=Assert.Single(Get<IEnumerable>(maintenance,"Plans").Cast<object>(),x=>Get<string>(x,"Key")=="3");var plan=Get<object>(pair,"Value");Assert.Null(Get<object?>(plan,"Error"));Assert.Contains("b.`yz_project_id`=@project_scope_number",Get<string>(Get<object>(plan,"Read"),"Scope"));
    }
    /// <summary>新全局缓存资格不能放宽来源、父键、其它全局层或缓存生产链的旧门槛。</summary>
    [Theory][InlineData("sourceProject")][InlineData("producerProject")][InlineData("privateTerminal")][InlineData("unpublished")][InlineData("pageForeign")][InlineData("pageVariable")][InlineData("badPath")][InlineData("credential")][InlineData("virtual")][InlineData("file")][InlineData("arrayProducer")][InlineData("parentJoin")][InlineData("fakeOtherCache")]
    public void Unproven_cached_role_rejects_whole_read_and_write_chain(string invalid)
    {
        foreach(var mode in new[]{0,1})
        {
            var c=GlobalCrossCachedTargetFixture.Create(mode,1,"string","int64",true);var cache=c.ConfigColumns.Single(x=>x.Id=="114");
            switch(invalid)
            {
                case "sourceProject":c.ConfigColumns.RemoveAll(x=>x.Id=="303");break;
                case "producerProject":c.ConfigColumns.Add(new(){Id="199",ConfigTableId="1",YzProjectId="100",ColumnName="yz_project_id",LogicalType="int64"});break;
                case "privateTerminal":c.ConfigTables.Single(x=>x.Id=="2").Extra.Clear();break;
                case "unpublished":c.ConfigTables.Single(x=>x.Id=="1").YzProjectId="";break;
                case "pageForeign":c.ConfigPages.Single(x=>x.Id=="10").YzProjectId="101";break;
                case "pageVariable":c.ConfigPages.Single(x=>x.Id=="10").WhereSql="id=@parent_id";break;
                case "badPath":cache.Extra["columnFullName"]=JsonSerializer.SerializeToElement("unknown.name");break;
                case "credential":c.ConfigColumns.Single(x=>x.Id=="205").ColumnName="password";c.ConfigColumns.Single(x=>x.Id=="113").ControlDetail=c.ConfigColumns.Single(x=>x.Id=="113").ControlDetail.Replace("\"name\"","\"password\"",StringComparison.Ordinal);break;
                case "virtual":cache.IsVirtualColumn=1;break;
                case "file":cache.ControlKind="FileLibrary";break;
                case "arrayProducer":c.ConfigColumns.Single(x=>x.Id=="113").ControlKind="MultiSelectPage";break;
                case "parentJoin":c.ConfigColumns.Single(x=>x.Id=="p1").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);break;
                case "fakeOtherCache":c.ConfigColumns.Single(x=>x.Id=="405").Extra["isJoinColumn"]=JsonSerializer.SerializeToElement(1);break;
            }
            if(mode==0)Assert.ThrowsAny<Exception>(()=>MySqlNonRedundantReadCompiler.CompileWithCrossTables(c,"3",["country_name","area_name","place_name"],Scopes(c)));else Assert.ThrowsAny<Exception>(()=>RelationMutationPlan.Compile(c,Definitions(c)));
        }
    }
    /// <summary>带物理项目列的全局 R0 业务来源保留按行限定的项目范围。</summary>
    [Fact]
    public void Global_live_source_with_a_project_column_keeps_its_project_scope()
    {
        var catalog=GlobalCrossCachedTargetFixture.Create(0,1,"string","int64",true);
        catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var plan=MySqlNonRedundantReadCompiler.CompileWithCrossTables(catalog,"3",
            ["country_name","area_name","place_name"],Scopes(catalog));
        Assert.Contains("b.`yz_project_id`=@project_scope_number",Get<string>(plan,"Scope"));
        Assert.Contains("LEFT JOIN `cached_global`",Get<string>(plan,"From"));
        Assert.Contains("`lookup_name`",Get<IReadOnlyDictionary<string,string>>(plan,"Expressions")["area_name"]);
    }

    /// <summary>来源页限定当前项目后，冗余名称传播和维护均保留实际行项目。</summary>
    [Fact]
    public void Global_stored_source_with_a_project_page_keeps_its_project_scope()
    {
        var catalog=GlobalCrossCachedTargetFixture.Create(1,1,"string","int64",true);
        catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        var definitions=Definitions(catalog);
        var propagation=RelationMutationPlan.Compile(catalog,definitions);
        var bindings=Get<IEnumerable>(propagation,"Bindings").Cast<object>().ToArray();
        Assert.Equal(3,bindings.Length);
        Assert.All(bindings,binding=>Assert.Equal("int64",Get<string>(Get<object>(binding,"Source"),"ProjectType")));
        var maintenance=RelationMaintenanceCatalog.Compile(catalog,definitions);
        var entry=Assert.Single(Get<IEnumerable>(maintenance,"Plans").Cast<object>(),item=>Get<string>(item,"Key")=="3");
        var plan=Get<object>(entry,"Value");
        Assert.Null(Get<object?>(plan,"Error"));
        Assert.Contains("b.`yz_project_id`=@project_scope_number",Get<string>(Get<object>(plan,"Read"),"Scope"));
    }

    /// <summary>物理项目列只有在真实来源页绑定当前身份项目时，才能用于全局名称传播。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yz_project_id=100")]
    public void Global_stored_source_rejects_absent_or_unscoped_published_pages(string? condition)
    {
        var catalog=GlobalCrossCachedTargetFixture.Create(1,1,"string","int64",true);
        catalog.ConfigTables.Single(table=>table.Id=="3").Extra["scopeKind"]=JsonSerializer.SerializeToElement("global");
        if(condition is null)
        {
            catalog.ConfigPages.RemoveAll(page=>page.Id=="30");
            catalog.ConfigPageColumns.RemoveAll(field=>field.ConfigPageId=="30");
            catalog.ConfigMenus.RemoveAll(menu=>menu.ConfigPageId=="30");
            catalog.ConfigButtons.RemoveAll(button=>button.GetProperty("configPageId").GetString()=="30");
        }
        else catalog.ConfigPages.Single(page=>page.Id=="30").WhereSql=condition;

        if(condition is null)
            Assert.Throws<NotSupportedException>(()=>RelationMutationPlan.Compile(catalog,Definitions(catalog)));
        else
            Assert.Throws<InvalidOperationException>(()=>RelationMutationPlan.Compile(catalog,Definitions(catalog)));
    }

    /// <summary>实际发布的名称副本可用于固定条件，并进入实时读、传播和回填计划。</summary>
    [Fact]
    public void Published_stored_name_condition_applies_to_read_propagation_and_maintenance()
    {
        var live=GlobalCrossCachedTargetFixture.Create(0,1,"string","int64",true);
        live.ConfigPages.Single(page=>page.Id=="10").WhereSql="lookup_name='甲'";
        var read=MySqlNonRedundantReadCompiler.CompileWithCrossTables(live,"3",["area_name"],Scopes(live));
        AssertStoredCondition(read);

        var stored=GlobalCrossCachedTargetFixture.Create(1,1,"string","int64",true);
        stored.ConfigPages.Single(page=>page.Id=="10").WhereSql="lookup_name='甲'";
        var definitions=Definitions(stored);
        var mutation=RelationMutationPlan.Compile(stored,definitions);
        var binding=Assert.Single(Get<IEnumerable>(mutation,"Bindings").Cast<object>(),item=>Get<string>(item,"Cache")=="area_name");
        var condition=Get<object>(binding,"PublishedCondition");
        Assert.Equal(new[]{"lookup_name"},Get<IReadOnlyList<string>>(condition,"Fields"));
        Assert.Equal("10",RelationMutationPlan.PublishedStoredCrossPageId(stored,definitions.Single(item=>item.CrossTableLevelKey=="area")));

        var maintenance=RelationMaintenanceCatalog.Compile(stored,definitions);
        var entry=Assert.Single(Get<IEnumerable>(maintenance,"Plans").Cast<object>(),item=>Get<string>(item,"Key")=="3");
        var plan=Get<object>(entry,"Value");
        Assert.Null(Get<object?>(plan,"Error"));
        AssertStoredCondition(Get<object>(plan,"Read"));
    }

    /// <summary>字典的已存名称条件使用实际缓存列和绑定参数。</summary>
    private static void AssertStoredCondition(object read)
    {
        var constants=Get<IReadOnlyDictionary<string,object?>>(read,"Constants");
        var parameter=Assert.Single(constants,pair=>Equals(pair.Value,"甲")).Key;
        var from=Get<string>(read,"From");
        var lookupJoin=Assert.Single(from.Split(" LEFT JOIN "),part=>part.StartsWith("`cached_global` ",StringComparison.Ordinal));
        Assert.Contains(".`lookup_name`=@"+parameter,lookupJoin);
        Assert.DoesNotContain("'甲'",lookupJoin);
    }

    /// <summary>目标页绑定不能被换成另一表页面，即使名称生产链本身正确也拒绝。</summary>
    [Fact]
    public void Read_binding_cannot_replace_a_published_role_page()
    {var c=GlobalCrossCachedTargetFixture.Create(0,1,"int64","string");var scopes=Scopes(c);var levels=scopes[0].Levels.Select((x,i)=>i==1?x with{PageId="20"}:x).ToArray();Assert.ThrowsAny<Exception>(()=>MySqlNonRedundantReadCompiler.CompileWithCrossTables(c,"3",["area_name"],[new("334",levels)]));}
    /// <summary>全部目标绑定来自同一公开元数据及其固定常量，不能在读计划里丢弃页面条件。</summary>
    internal static NonRedundantCrossTableScope[] Scopes(MetadataCatalog c)=>[new("334",GlobalCrossCachedTargetFixture.Levels(c).Select(level=>{var table=c.ConfigTables.Single(x=>x.TableName==level.GetProperty("table").GetString());var page=c.ConfigPages.Single(x=>x.ConfigTableId==table.Id);return new NonRedundantCrossTableTargetScope(page.Id,FixedConditionSqlPlan.Compile(FixedConditionPlan.Compile(page.WhereSql,c.ConfigColumns.Where(x=>x.ConfigTableId==table.Id).Select(x=>x.ColumnName)),c.ConfigColumns.Where(x=>x.ConfigTableId==table.Id).ToDictionary(x=>x.ColumnName,x=>x.LogicalType,StringComparer.Ordinal)));}).ToArray())];
    /// <summary>定义只提供真实字段ID及完整层/页，不向生产API传SQL或重写物理列。</summary>
    internal static RelationCacheDefinition[] Definitions(MetadataCatalog c)
    {
        var source=c.ConfigTables.Single(x=>x.Id=="3");var cols=RelationStorageColumns.Expand(source,c.ConfigColumns.Where(x=>x.ConfigTableId=="3"));return GlobalCrossCachedTargetFixture.Levels(c).Select(level=>{var target=c.ConfigTables.Single(x=>x.TableName==level.GetProperty("table").GetString());var prefix=level.GetProperty("columnPrefix").GetString()!;var field=level.GetProperty("nameField").GetString();return new RelationCacheDefinition("3",cols.Single(x=>x.ColumnName==prefix+"_id").Id,target.Id,c.ConfigColumns.Single(x=>x.ConfigTableId==target.Id&&x.ColumnName==field).Id,cols.Single(x=>x.ColumnName==prefix+"_name").Id,false){CrossTableColumnId="334",CrossTableLevelKey=level.GetProperty("key").GetString(),CrossTablePageId=GlobalCrossTableTarget.Declared(target)?target.Id+"0":null};}).ToArray();
    }
    /// <summary>只读冻结计划的实际字段，不复制计划算法。</summary>
    private static T Get<T>(object source,string name)=>(T)source.GetType().GetProperty(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!.GetValue(source)!;
}
