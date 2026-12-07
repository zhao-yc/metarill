using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Metarill.Core.Metadata;

namespace Metarill.Generation;

internal sealed record FrontendCustomSources(string Root, IReadOnlyList<string> PreviousFiles);
internal sealed record FrontendCustomRoute(CustomPageMetadata Page, string Path);
internal sealed record FrontendCustomControl(string PageId, string Tag, string Path);

public sealed partial class FrontendPackager
{
    private const string CustomDependencyList = "metarill-custom-frontend.json";
    private const string FixedWorkbenchPage = "2062363000000000002";
    private const string SystemMaintenanceRoute = "pages/custom/system_maintenance";
    private const string SystemMaintenanceMainRoute = "pages/main/system_maintenance";
    internal const string SystemMaintenancePage = SystemMaintenanceRoute + ".vue";
    internal const string SystemMaintenanceMainPage = SystemMaintenanceMainRoute + ".vue";
    private static readonly HashSet<string> CustomExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".vue", ".js", ".mjs", ".ts", ".json", ".css", ".scss", ".sass", ".less",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".avif", ".ico", ".woff", ".woff2", ".ttf", ".otf"
    };

    /// <summary>项目的手写声明只能引用前端资源路径，不能指定配置、构建脚本或目录扫描。</summary>
    internal static bool IsCustomFrontendFile(string path)
    {
        try { LocalGenerationUpdater.ValidateRelative(path); }
        catch (InvalidOperationException) { return false; }
        var segments=path.Split('/');
        return segments.Length>1 && segments[0] is ("pages" or "components" or "common" or "static" or "uni_modules") &&
            !path.StartsWith("pages/yzp/",StringComparison.OrdinalIgnoreCase) &&
            !path.StartsWith("common/yzp_runtime/",StringComparison.OrdinalIgnoreCase) &&
            !segments.Any(part=>part.StartsWith('.') || part.Equals("node_modules",StringComparison.OrdinalIgnoreCase) ||
                part.Equals("unpackage",StringComparison.OrdinalIgnoreCase) || part.EndsWith(".local",StringComparison.OrdinalIgnoreCase) ||
                part.Contains(".local.",StringComparison.OrdinalIgnoreCase)) &&
            CustomExtensions.Contains(Path.GetExtension(path));
    }

    /// <summary>原登记参与路由排序，页面名称及开关供原壳使用。后台归属必须与菜单目标一致。</summary>
    internal static IReadOnlyList<FrontendCustomRoute> ConfiguredCustomRoutes(MetadataCatalog catalog)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var routes=new List<FrontendCustomRoute>();
        foreach (var page in catalog.ConfigCustomPages.OrderBy(page=>page.SortNo).ThenBy(page=>page.Id,StringComparer.Ordinal))
        {
            var path=page.PagePath?.TrimStart('/')??"";
            if (page.YzProjectId!=catalog.YzProjectId || !MetadataValidation.IsCustomPagePath(path) ||
                !IsCustomFrontendFile(path+".vue") || !seen.Add(path) || !ids.Add(page.Id))
                throw new InvalidOperationException("自定义页面路由无效、重复或不属于当前项目：" + page.Id);
            routes.Add(new(page,path));
        }
        return routes;
    }

    /// <summary>组件标签只映射到 uni-app 的固定组件路径，页级覆盖与原生成页面使用同一解析。</summary>
    internal static IReadOnlyList<FrontendCustomControl> ConfiguredCustomControls(GenerationModel model)
    {
        if (!model.Catalog.ConfigColumns.Any(column => column.ControlKind == "CustomControl")) return [];
        var fields = model.Catalog.ConfigPageColumns.ToDictionary(field => (field.ConfigPageId, field.ConfigColumnId));
        var controls = new List<FrontendCustomControl>();
        foreach (var page in model.Tables.SelectMany(table => table.Pages).Where(page => OriginalDetailContext.EmitsPage(page.Source)))
        foreach (var column in page.DetailColumns.Where(column => column.Source.ControlKind == "CustomControl"))
        {
            var tag = OriginalDetailContext.ControlDetail(column, fields.GetValueOrDefault((page.Source.Id, column.Source.Id)));
            if (!OriginalDetailContext.IsCustomTag(tag))
                throw new InvalidOperationException("原详情自定义组件名称无效，页面：" + page.Source.Id);
            if (Components.Contains(tag, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("手写自定义控件不能覆盖固定前端组件：" + tag);
            controls.Add(new(page.Source.Id, tag, $"components/{tag}/{tag}.vue"));
        }
        return controls;
    }

    /// <summary>普通完整包只在提供本机源码时交付定制控件，远端元数据本身没有读文件的权限。</summary>
    private static void RequireCustomControls(IReadOnlyList<FrontendCustomControl> controls, string? sourceRoot)
    {
        if (controls.Count == 0) return;
        if (sourceRoot is null)
            throw new InvalidOperationException("独立前端自定义控件缺少手写前端源码：" +
                string.Join("、", controls.Select(control => $"页面{control.PageId}：{control.Tag}").Distinct()) +
                "。完整包可使用 --custom-frontend，或显式选择 --backend-only。");
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot));
        foreach (var control in controls.DistinctBy(control => control.Path))
            if (!File.Exists(CSharpGenerator.SafePath(source, control.Path)))
                throw new InvalidOperationException("自定义控件源码缺失：" + control.Path);
    }

    /// <summary>逐字纳入开发者指定的手写源码，已注册菜单及定制控件须有真实组件或页面。</summary>
    private static string[] AddCustomFrontend(MetadataCatalog catalog, Dictionary<string,byte[]> files, JsonArray routes,
        FrontendCustomSources? input, bool management, IEnumerable<string> dependencyNames,
        IReadOnlyList<FrontendCustomControl> controls)
    {
        RequireCustomControls(controls, input?.Root);
        var configured=ConfiguredCustomRoutes(catalog);
        var targetMenus=catalog.ConfigMenus.Where(menu=>menu.Kind=="CUSTOM_PAGE"&&menu.IsHidden!=1)
            .Select(menu=>menu.ConfigCustomPageId).ToHashSet(StringComparer.Ordinal);
        var registered=routes.Select(route=>route!["path"]!.GetValue<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previous= input?.PreviousFiles ?? [];
        var source=input is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(input.Root));
        var handFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (page,path) in configured)
        {
            if (management && page.Id==FixedWorkbenchPage && path=="pages/main/set_role_permission") continue;
            if (registered.Contains(path))
                throw new InvalidOperationException("自定义页面与固定或生成路由冲突：" + path);
            var pageFile = path + ".vue";
            // 原运行时只在项目缺少此页时提供默认源码。路由及菜单仍由实际发布配置决定。
            if (path is SystemMaintenanceRoute or SystemMaintenanceMainRoute &&
                (source is null || !File.Exists(CSharpGenerator.SafePath(source, pageFile))))
                files.Add(pageFile, Encoding.UTF8.GetBytes(Template("frontend-system-maintenance.vue.tpl")));
            else if (source is null)
            {
                if (targetMenus.Contains(page.Id)) throw new InvalidOperationException("自定义菜单缺少手写前端源码：" + path + "。CLI 打包可使用 --custom-frontend。");
                continue;
            }
            else Add(pageFile);
            routes.Add(JsonSerializer.SerializeToNode(new{path,style=CustomStyle(page)}));
            registered.Add(path);
        }
        if (source is null) return [];
        foreach (var path in controls.Select(control => control.Path).Distinct(StringComparer.Ordinal)) Add(path);
        if (configured.Count == 0 && previous.Count == 0 && controls.Count == 0) return [];
        if (!Directory.Exists(source)) throw new InvalidOperationException("手写前端源码目录不存在。");
        var declaration=CSharpGenerator.SafePath(source,CustomDependencyList);
        var explicitList=File.Exists(declaration);
        var listed=explicitList
            ? JsonSerializer.Deserialize<string[]>(ReadCustomBytes(declaration,256*1024)) ?? throw new InvalidOperationException("手写前端依赖清单必须是路径数组。")
            : previous;
        var entryFiles=configured.Select(route=>route.Path+".vue").Concat(controls.Select(control=>control.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var declared=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dependency in listed)
        {
            if (dependency is null || !IsCustomFrontendFile(dependency) || !declared.Add(dependency))
                throw new InvalidOperationException("手写前端依赖路径无效或重复。");
            // 旧清单可能还记录已由开发者删去的无路由文件。当前页面和显式依赖仍必须完整。
            if (!entryFiles.Contains(dependency) &&
                (explicitList || File.Exists(CSharpGenerator.SafePath(source,dependency)))) Add(dependency);
        }
        LocalGenerationUpdater.ValidateFrontendImports(files.Keys,dependencyNames,path=>files[path],handFiles);
        // 原维护页属于只首次创建的骨架。旧包若已按通用手写页登记，保留原有归属。
        return handFiles.Where(path => path is not (SystemMaintenancePage or SystemMaintenanceMainPage) ||
                previous.Contains(path, StringComparer.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();

        void Add(string path)
        {
            if (files.ContainsKey(path) || !handFiles.Add(path))
                throw new InvalidOperationException("手写前端不能覆盖固定或重复资源：" + path);
            var full=CSharpGenerator.SafePath(source!,path);
            if (!File.Exists(full)) throw new InvalidOperationException("手写前端源码缺失：" + path);
            var bytes=ReadCustomBytes(full,32*1024*1024);
            if (bytes.Length==0 && Path.GetExtension(path).Equals(".vue",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("手写 Vue 页面或组件为空：" + path);
            files.Add(path,bytes);
        }
    }

    /// <summary>与原 uni-app 页面注册表使用相同标题和开关语义。</summary>
    private static Dictionary<string,object> CustomStyle(CustomPageMetadata page)
    {
        string Read(string key)=>page.Extra.TryGetValue(key,out var value)?value.ToString():"";
        var navigation=Read("navigationStyle");
        var style=new Dictionary<string,object>{["navigationBarTitleText"]=page.Name,["navigationStyle"]=string.IsNullOrWhiteSpace(navigation)?"custom":navigation};
        if (Read("enablePullDownRefresh")=="1") style["enablePullDownRefresh"]=true;
        if (Read("isShowLeft")=="0") style["leftWindow"]=false;
        if (Read("isShowTop")=="0") style["topWindow"]=false;
        return style;
    }

    /// <summary>按打开的文件读取有界字节，阻止打包时增长的资源越过上限。</summary>
    private static byte[] ReadCustomBytes(string path,int maximum)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length>maximum)throw new InvalidOperationException("手写前端资源超过大小限制。");
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidOperationException("手写前端资源读入期间发生变化。");
        return bytes;
    }
}
