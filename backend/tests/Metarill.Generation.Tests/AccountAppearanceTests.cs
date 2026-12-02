using System.Text.Json;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Data;
using Metarill.Runtime.Persistence;
using Metarill.Runtime.Security;
using Xunit;

namespace Metarill.Generation.Tests;

public sealed class AccountAppearanceTests
{
    private const string Theme = "appearance_theme_key";
    private static readonly AuthenticatedIdentity Web = new(new RuntimeActor(10, "账号", false, "44", "88"), new HashSet<string>(), 1, null)
    { PrincipalProjectId = "20", PrincipalAdminTypeId = "30" };

    [Fact]
    public async Task 保存与恢复默认仅触及当前后台账号的主题字段()
    {
        var provider = CreateProvider();
        using var session = new DatabaseSession(new DatabaseOptions(), provider.Orm, provider);
        var appearance = new AccountAppearanceBusiness(new SqlRowStore(session, ReadSecurity()));
        Assert.Null((await appearance.ReadAsync(Web, default)).Data!.ThemeKey);

        var saved = await appearance.SaveAsync(Web, Parse("""{"themeKey":"purple"}"""), default);
        Assert.Equal(new AccountAppearance(true, "purple"), saved.Data);
        Assert.Equal("purple", (await appearance.ReadAsync(Web, default)).Data!.ThemeKey);
        Assert.Contains(provider.Commands, sql => sql.StartsWith("SELECT `appearance_theme_key` FROM `yz_manager`", StringComparison.Ordinal) && sql.EndsWith("FOR UPDATE", StringComparison.Ordinal));
        Assert.Contains(provider.Commands, sql => sql.StartsWith("UPDATE `yz_manager` SET `appearance_theme_key`=", StringComparison.Ordinal));

        var restored = await appearance.SaveAsync(Web, Parse("""{"themeKey":null}"""), default);
        Assert.Equal(new AccountAppearance(true, null), restored.Data);
        Assert.Null((await appearance.ReadAsync(Web, default)).Data!.ThemeKey);
        Assert.Equal("pink", provider.Rows["yz_manager"][1][Theme]);
        Assert.Equal(2, provider.Commits);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"themeKey":"red","id":"11"}""")]
    [InlineData("""{"themeKey":"red","themeKey":null}""")]
    [InlineData("""{"themeKey":"RED"}""")]
    [InlineData("""{"themeKey":7}""")]
    public async Task 无效请求不会创建事务或变更偏好(string body)
    {
        var provider = CreateProvider();
        using var session = new DatabaseSession(new DatabaseOptions(), provider.Orm, provider);
        var appearance = new AccountAppearanceBusiness(new SqlRowStore(session, ReadSecurity()));
        Assert.Equal(500, (await appearance.SaveAsync(Web, Parse(body), default)).Code);
        Assert.Empty(provider.Commands);
    }

    [Fact]
    public async Task 拒绝代理身份和已失效的原始后台归属()
    {
        var provider = CreateProvider();
        using var session = new DatabaseSession(new DatabaseOptions(), provider.Orm, provider);
        var appearance = new AccountAppearanceBusiness(new SqlRowStore(session, ReadSecurity()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => appearance.ReadAsync(Web with { GrantId = 55 }, default));
        Assert.Empty(provider.Commands);
        Assert.Equal(500, (await appearance.SaveAsync(Web with { PrincipalAdminTypeId = "99" }, Parse("""{"themeKey":"red"}"""), default)).Code);
        Assert.DoesNotContain(provider.Commands, sql => sql.StartsWith("UPDATE", StringComparison.Ordinal));
        Assert.Equal("history", provider.Rows["yz_manager"][0][Theme]);
    }

    private static TrustedSecurityMemoryProvider CreateProvider() => new()
    {
        Rows = new()
        {
            ["yz_manager"] =
            [
                new() { ["id"] = 10L, ["yz_project_id"] = 20L, ["yz_admin_type_id"] = 30L, [Theme] = "history" },
                new() { ["id"] = 11L, ["yz_project_id"] = 20L, ["yz_admin_type_id"] = 30L, [Theme] = "pink" }
            ]
        }
    };

    private static MetadataCatalog ReadSecurity() => JsonSerializer.Deserialize<MetadataCatalog>(
        File.ReadAllText(Path.Combine(NonRedundantApplicationFixture.Root(), "backend/metadata/security.json")),
        JsonSerializerOptions.Web)!;

    private static JsonElement Parse(string json)
    {
        using var parsed = JsonDocument.Parse(json);
        return parsed.RootElement.Clone();
    }
}
