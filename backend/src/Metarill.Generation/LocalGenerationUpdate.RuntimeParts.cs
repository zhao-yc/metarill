using System.Text.Json.Serialization;

namespace Metarill.Generation;

/// <summary>原设备前后端开关的固定快照；两字段必须明确出现，不能从缺省值猜测另一端授权。</summary>
public sealed record GenerationRuntimeParts([property:JsonRequired] bool Backend,[property:JsonRequired] bool Frontend);

public sealed partial class LocalGenerationUpdater
{
    /// <summary>只读协议能力来自实际更新器，不从用户配置声称分端支持。</summary>
    public static object ProtocolCapabilities()=>new{schemaVersion=1,requestSchemaVersions=new[]{1,2,3,4,5},planSchemaVersions=new[]{1,2,3,4,5},runtimePartsProtocol=2,uniappPathsProtocol=4,tableModelProtocol=5};

    private const string FrontendPrefix = "frontend/";
    private static readonly Lazy<HashSet<string>> SelectableFrontendFiles = new(ReadSelectableFrontendFiles);

    // 首次校验时从已初始化的打包和更新清单构造索引。
    private static HashSet<string> ReadSelectableFrontendFiles() => FrontendAssets.Value
        .Concat(RuntimeFiles).Concat(FirstCreateFrontend).Where(path => path.StartsWith(FrontendPrefix, StringComparison.Ordinal))
        .Select(path => path[FrontendPrefix.Length..]).Concat(FrontendPackager.RuntimeModulePaths)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>缺省时表示整包。显式路径必须精确匹配打包清单，按原工具的集合语义去重。</summary>
    public static IReadOnlyList<string>? NormalizeUniappPaths(IReadOnlyList<string>? paths)
    {
        if (paths is null) return null;
        if (paths.Count is 0 or > 1024 || paths.Any(path => path is null || !SelectableFrontendFiles.Value.Contains(path)))
            throw new ArgumentException("请指定至少一个精确匹配前端运行时清单的相对文件路径。", nameof(paths));
        return paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>定向同步使用独立协议，旧助手无法把它降级成全量操作。</summary>
    private static int UpdateVersion(GenerationRuntimeParts? parts, string? pageId, IReadOnlyList<string>? paths, string? tableId) =>
        tableId is not null ? 5 : paths is not null ? 4 : pageId is not null ? 3 : parts is not null ? 2 : 1;

    /// <summary>候选必须真实登记项目可同步的资源。原公共壳沿用初次补建保护。</summary>
    private static HashSet<string> SelectFrontendFiles(PackageSnapshot before, PackageSnapshot candidate, IReadOnlyList<string> paths)
    {
        var selection = paths.Select(path => FrontendPrefix + path).ToHashSet(StringComparer.Ordinal);
        foreach (var path in selection)
        {
            if (!candidate.Frontend.Files.Any(entry => entry.Path == path[FrontendPrefix.Length..]) ||
                Role(path, candidate) != Runtime && !FirstCreateFrontend.Contains(path) ||
                before.Entries.ContainsKey(path) && Role(path, before) != Runtime && !FirstCreateFrontend.Contains(path))
                throw new InvalidOperationException("当前项目不适用该前端运行时条目：" + path[FrontendPrefix.Length..]);
            if ((path is "frontend/uni.scss" or "frontend/common/yzp_runtime/appearanceDefault.mjs") &&
                before.Metadata.PrimaryColor != candidate.Metadata.PrimaryColor)
                throw new InvalidOperationException("定向同步不能修改项目配置中的默认主题。");
        }
        return selection;
    }

    /// <summary>无范围保持原v1字节/行为；分端必须v2且仅单个运行时动作，旧CLI会按版本拒绝。</summary>
    private static void ValidateRuntimeParts(int version,IReadOnlyList<string> actions,GenerationRuntimeParts? parts)
    {
        ArgumentNullException.ThrowIfNull(actions);
        if(parts is null)
        {
            if(version!=1)throw new InvalidOperationException("分端运行时协议缺少明确范围。");
            return;
        }
        if(version!=2||(!parts.Backend&&!parts.Frontend)||actions.Count!=1||actions[0]!=Runtime)
            throw new InvalidOperationException("分端范围只允许v2单个运行时同步动作，且至少选择一端。");
    }

    /// <summary>完整应用的前端根归前端，src/后端宿主/根构建文件归后端；不从客户端接收路径清单。</summary>
    private static bool RuntimePartAllows(GenerationRuntimeParts parts,string path)
        =>path.StartsWith("frontend/",StringComparison.Ordinal)?parts.Frontend:parts.Backend;

    /// <summary>只有实际归属清单能作跨端记账，不能用manifest标签伪装另一端源码。</summary>
    private static bool IsUpdateManifest(string path)=>path is PackageMarker or GenerationMarker or FrontendMarker or RetiredPageBuildPath||path==PreparedSecurityManagementSource.SourceMarker;

    /// <summary>应用、回执查询与恢复共用范围校验，不能重算摘要后借计划写入未选端或其他动作。</summary>
    private static void ValidateScopedPlan(GenerationUpdatePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ValidateUpdateScope(plan.SchemaVersion, plan.Actions, plan.RuntimeParts, plan.ConfigPageId, plan.UniappPaths, plan.ConfigTableId);
        if (plan.UniappPaths is { } paths)
        {
            if (plan.Files is null || plan.Files.Any(file => file is null || file.Action != "preserve" &&
                (file.Scope == "manifest" ? file.Path is not (PackageMarker or FrontendMarker) :
                    file.Scope != Runtime || file.Action is not ("create" or "replace") ||
                    !file.Path.StartsWith(FrontendPrefix, StringComparison.Ordinal) ||
                    !paths.Contains(file.Path[FrontendPrefix.Length..], StringComparer.Ordinal) ||
                    Protected.Contains(file.Path) && (file.Action != "create" || !FirstCreateFrontend.Contains(file.Path)))))
                throw new InvalidOperationException("定向计划包含未选择的前端运行时。");
            return;
        }
        if (plan.ConfigPageId is not null || plan.ConfigTableId is not null)
        {
            if (plan.Files is null || plan.Files.Any(file => file is null || file.Action != "preserve" &&
                (file.Scope == "manifest" ? !IsUpdateManifest(file.Path) : file.Scope != SinglePage)))
                throw new InvalidOperationException("定向生成计划包含未选择的源码范围。");
            return;
        }
        if(plan.RuntimeParts is null)return;
        if(plan.Files is null||plan.Files.Any(file=>file is null||file.Action!="preserve"&&(file.Scope=="manifest"?!IsUpdateManifest(file.Path):file.Scope!=Runtime||!RuntimePartAllows(plan.RuntimeParts,file.Path))))
            throw new InvalidOperationException("分端计划包含未选择的源码范围。");
    }
}
