using Metarill.Core.Cascades;
using Xunit;

namespace Metarill.Data.Tests;

public sealed class CascadeTreeExcelPathTests
{
    /// <summary>自树保留名称的不换行字符，同时兼容忽略空段及修剪普通空白的旧表格。</summary>
    [Theory]
    [InlineData("\u00a0", "\u2007")]
    [InlineData("国甲\u202f", "\u00a0区甲")]
    public async Task Significant_spaces_round_trip_as_literal_tree_names(string root, string leaf)
    {
        const string joiner = "::";
        var path = new CascadeTreePath([new("1", root), new("2", leaf)], "");
        var records = new CascadeTreeNode[] { new(1, root, null), new(2, leaf, "1") };
        var text = CascadeTreeExcelPath.Format(path, joiner);

        Assert.Equal(root + joiner + leaf, text);
        Assert.Equal(2L, await CascadeTreeExcelPath.ResolveAsync(text, joiner, Find));
        Assert.Equal(2L, await CascadeTreeExcelPath.ResolveAsync($" {root} :: :: {leaf} ", joiner, Find));

        Task<IReadOnlyList<CascadeTreeNode>> Find(string name, long? parent, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CascadeTreeNode>>(records.Where(record => record.Name == name && record.ParentId == parent?.ToString()).ToArray());
    }
}
