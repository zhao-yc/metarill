using System.Globalization;
using Metarill.Core.Metadata;

namespace Metarill.Core.Cascades;

/// <summary>固定SQL的最小内部投影；父键只在路径算法中使用。</summary>
public sealed record CascadeTreeNode(long Id,string? Name,string? ParentId)
{
    /// <summary>同一快照的排序只提供顺序，必须逐个匹配已读取的原节点才能返回候选。</summary>
    public static IReadOnlyList<CascadeTreeNode> OrderCandidates(IReadOnlyList<CascadeTreeNode> nodes, IReadOnlyList<long> orderedIds)=>
        OrderCandidates(nodes,orderedIds,node=>node.Id);

    internal static IReadOnlyList<T> OrderCandidates<T>(IReadOnlyList<T> nodes, IReadOnlyList<long> orderedIds, Func<T,long> cursor)
    {
        if (nodes.Count != orderedIds.Count)
            throw new InvalidOperationException("级联排序与原候选范围不一致。");

        var byId = new Dictionary<long,T>(nodes.Count);
        foreach (var node in nodes)
            if (!byId.TryAdd(cursor(node), node))
                throw new InvalidOperationException("级联原候选存在重复节点。");

        var result = new T[nodes.Count];
        for (var index = 0; index < orderedIds.Count; index++)
        {
            if (!byId.Remove(orderedIds[index], out var node))
                throw new InvalidOperationException("级联排序出现未知或重复节点。");
            result[index] = node;
        }
        return result;
    }
}
/// <summary>保留原组件五字段响应与字符串ID。</summary>
public sealed record CascadeTreeOption(string Id,string? Name,string Value,string? Text,bool HasChildren);
/// <summary>原路径每层只返回ID和名称。</summary>
public sealed record CascadeTreePathNode(string Id,string? Name);
/// <summary>原路径数组与完整展示文本。</summary>
public sealed record CascadeTreePath(IReadOnlyList<CascadeTreePathNode> Path,string DisplayText);

/// <summary>仅沿固定查询委托读取自关联树，不加载整表或解释元数据；写入及后代筛选另行接线。</summary>
public sealed class SelfTreeReader(
    Func<long,CancellationToken,Task<CascadeTreeNode?>> find,
    Func<long?,int,CancellationToken,Task<IReadOnlyList<CascadeTreeNode>>> children,
    Func<IReadOnlyList<long>,CancellationToken,Task<IReadOnlySet<long>>> parentsWithChildren,
    string displayJoiner)
{
    public const int MaximumDepth=64;
    private const int ChildProbeBatchSize=200;

    /// <summary>返回完整当前层。验证祖先链及整层父范围后分批查询下一层存在性，维持稳定候选顺序。</summary>
    public async Task<IReadOnlyList<CascadeTreeOption>> OptionsAsync(long? parentId,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(parentId is not null && (await PathAsync(parentId,cancellationToken)).Path.Count>=MaximumDepth)throw new InvalidOperationException("级联候选不能超过64层。");
        // 旧生成服务仍传入有界委托，保留签名并请求完整范围；新服务直接使用原无分页查询。
        var rows=await children(parentId,int.MaxValue,cancellationToken);
        var candidateIds=new HashSet<long>();
        if(rows.Any(row=>row.Id<=0||Parent(row.ParentId)!=parentId||!candidateIds.Add(row.Id)))
            throw new InvalidOperationException("级联候选不符合固定父范围。");
        var hasChildren=new HashSet<long>();
        foreach(var batch in candidateIds.Chunk(ChildProbeBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches=await parentsWithChildren(batch,cancellationToken);
            if(matches.Any(id=>!batch.Contains(id)))
                throw new InvalidOperationException("级联子节点标记超出候选范围。");
            hasChildren.UnionWith(matches);
        }
        // 原候选把没有名称的活动节点显示为空文本，节点ID及下一层标记仍有效。
        return rows.Select(row=>new CascadeTreeOption(Text(row.Id),row.Name??"",Text(row.Id),row.Name??"",hasChildren.Contains(row.Id))).ToArray();
    }

    /// <summary>已有自树工程继续使用同一候选范围校验。</summary>
    public static IReadOnlyList<CascadeTreeNode> OrderCandidates(IReadOnlyList<CascadeTreeNode> nodes, IReadOnlyList<long> orderedIds) =>
        CascadeTreeNode.OrderCandidates(nodes, orderedIds);

    /// <summary>循环、断链和超过64层均整体拒绝，路径不得静默截断。</summary>
    public async Task<CascadeTreePath> PathAsync(long? leafId,CancellationToken cancellationToken=default)=>
        (await ReadPathAsync(leafId,find,displayJoiner,false,cancellationToken))!;

    /// <summary>父范围将不可见节点视为缺失，仍拒绝非法键和循环。</summary>
    public Task<CascadeTreePath?> TryExistingPathAsync(long leafId,CancellationToken cancellationToken=default)=>
        ReadPathAsync(leafId,find,displayJoiner,true,cancellationToken);

    /// <summary>附件只提供固定节点查询，复用相同祖先遍历。</summary>
    public static Task<CascadeTreePath?> TryExistingPathAsync(long leafId,
        Func<long,CancellationToken,Task<CascadeTreeNode?>> read,CancellationToken cancellationToken)=>
        ReadPathAsync(leafId,read,"/",true,cancellationToken);

    private static async Task<CascadeTreePath?> ReadPathAsync(long? leafId,Func<long,CancellationToken,Task<CascadeTreeNode?>> read,
        string joiner,bool allowMissing,CancellationToken cancellationToken)
    {
        if(leafId is null)return new([],"");
        var path=new List<CascadeTreePathNode>();var visited=new HashSet<long>();var current=leafId;
        while(current is {} id)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(id<=0 || !visited.Add(id) || path.Count>=MaximumDepth) throw new InvalidOperationException("级联路径存在循环或超过64层。");
            var row=await read(id,cancellationToken);
            if(row is null&&allowMissing)return null;
            if(row is null || row.Id!=id)throw new InvalidOperationException("级联记录不存在、已删除或不在当前可读范围。");
            path.Add(new(Text(id),row.Name));current=Parent(row.ParentId);
        }
        path.Reverse();
        // 展示文案沿用原版跳过空白层，完整路径仍保留节点和真实名称供写入、Excel 校验。
        return new(path,string.Join(joiner,path.Where(row=>!JavaWhitespace.IsBlank(row.Name)).Select(row=>row.Name)));
    }

    /// <summary>根节点兼容原空文本与NULL，非空父键必须是有效正整数。</summary>
    private static long? Parent(string? text)
    {
        if(string.IsNullOrWhiteSpace(text))return null;
        if(!long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0)throw new InvalidOperationException("级联父ID无效。");
        return id;
    }
    /// <summary>ID文本转换始终使用固定文化，避免本地格式干扰协议。</summary>
    private static string Text(long id)=>id.ToString(CultureInfo.InvariantCulture);
}
