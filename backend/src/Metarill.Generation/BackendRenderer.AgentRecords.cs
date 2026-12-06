using System.Text;
namespace Metarill.Generation;

internal static partial class BackendRenderer
{
    /// <summary>只公开页面已启用的记录写操作；创建和整批导入没有当前原记录，不进入此合同。</summary>
    private static IReadOnlyList<string> AgentRecordOperations(PageModel page)
    {
        var operations=new List<string>();if(Metarill.Core.Metadata.PageUpdatePolicy.CanUpdate(page.Source))operations.Add("update");
        if(page.Source.IsDelete==1)operations.Add("delete");if(page.Source.IsCopy==1)operations.Add("copy");return operations;
    }

    /// <summary>普通复制会在实际写入前验证物理父记录。纯稀疏逻辑父继续由来源记录范围验证。</summary>
    private static bool AgentCopyParent(GenerationModel model,TableModel table,PageModel page)=>
        page.Source.IsCopy==1&&page.Scopes.Any(scope=>scope.Source=="parent"&&
            !NonRedundantCrossParentCompilation.Managed(model,table,page,scope.Column));

    /// <summary>提前检查普通父范围使用的整数位宽。逻辑级联和已发布文本业务键仍由原范围验证。</summary>
    private static string AgentParentInputCheck(GenerationModel model,TableModel table,PageModel page)
    {
        var columns=page.Scopes.Where(scope=>scope.Source=="parent").Select(scope=>scope.Column)
            .Where(column=>!NonRedundantCrossParentCompilation.Managed(model,table,page,column)&&
                !SharedRedundantParentCompilation.IsText(model,table,page,column)&&
                !CascadeTreeReadCompilation.IsTextSourceParent(model,table,page,column)).ToArray();
        if(columns.Length==0)return "";
        // 多字段共用 parentId，必须适配最窄的物理列。字符串存储的普通父键仍按长整数解释。
        var integerType=columns.Any(column=>column.Type=="int?")?"int":"long";
        return $"        if(!{integerType}.TryParse(parentId,NumberStyles.Integer,CultureInfo.InvariantCulture,out _))throw new ArgumentException(\"当前页面要求有效的整数 parentId。\");{Environment.NewLine}";
    }

    /// <summary>预检可识别正常的父范围拒绝。写事务保留原异常，查询失败继续由宿主处理。</summary>
    internal static string ParentScopeFailure(string messageLiteral,string locking)
    {
        var writeFailure=$"new InvalidOperationException({messageLiteral})";
        var readFailure=$"new global::Metarill.Core.Contracts.RecordParentScopeException({messageLiteral})";
        return locking switch
        {
            "true"=>writeFailure,
            "false"=>readFailure,
            _=>$"{locking} ? {writeFailure} : {readFailure}"
        };
    }

    /// <summary>复用实际写入scope读取原实体，身份/操作权限在SQL前验证，不额外索取页面query权限。</summary>
    private static string AgentRecordAccess(GenerationModel model,TableModel table,PageModel page)
    {
        var operations=AgentRecordOperations(page);if(operations.Count==0)return "";
        var suffix=page.Source.Id;
        var hasDerived=RuleRecordFields(model,table,page).Count>0;
        var validatesParent=HasPublishedPhysicalReadParent(model,table,page);
        var validatesCopyParent=!validatesParent&&AgentCopyParent(model,table,page);
        var read=hasDerived
            ?$"ReadRuleRecord{suffix}Async(id,parentId,operation,actor,false,false,cancellationToken)"
            :$"Scope{suffix}(actor,parentId{ExactDataManageCompilation.Argument(page,"operation")}{(ExactDataManageCompilation.Resolve(model,table,page) is {Derived:true}?",exactLocking:false":"")}).Where(row=>row.Id==id).FirstAsync(cancellationToken)";
        var result=new StringBuilder().AppendLine("    /// <summary>仅供宿主Agent记录写预检，路径及操作来自固定发布能力，不暴露HTTP读接口。</summary>")
            .AppendLine($"    public async Task<{table.EntityType}?> ReadAgentRecord{page.Source.Id}Async(long id,string? parentId,string operation,RuntimeActor actor,global::Metarill.Core.Security.IRuntimeAuthorization authorization,CancellationToken cancellationToken)")
            .AppendLine("    {")
            .AppendLine("        ValidateActor(actor);if(id<=0)throw new ArgumentException(\"记录标识无效。\");")
            .AppendLine($"        if(operation is not ({string.Join(" or ",operations.Select(Literal))}))throw new UnauthorizedAccessException(\"操作不属于当前已发布页面。\");")
            .AppendLine("        if(authorization.RequireActor()!=actor)throw new UnauthorizedAccessException(\"记录身份与当前真实身份不一致。\");")
            .AppendLine($"        authorization.RequirePagePermission({Literal(suffix)},operation);")
            .Append(AgentParentInputCheck(model,table,page));
        // 父字典与子记录使用同一只读快照，命中子记录外键也不能替代实际父页授权。
        if(validatesParent||validatesCopyParent)
        {
            var prefix=validatesCopyParent?"            ":"        ";
            if(validatesCopyParent)result.AppendLine("        if(operation==\"copy\")").AppendLine("        {");
            var check=validatesCopyParent
                ?$"await ValidateParents{suffix}Async(parentId,actor,cancellationToken{NonRedundantCrossParentCompilation.ParentArgument(model,table,page)},locking:false);"
                :NonRedundantReadParentCheck(page,true,"parentId");
            var scopedRead=hasDerived?$"ReadRuleRecord{suffix}CoreAsync(id,parentId,operation,actor,false,false,cancellationToken)":read;
            result.AppendLine($"{prefix}return await {GlobalCachedSourceCompilation.ReadSession(model)}.InReadSnapshotAsync<{table.EntityType}?>(async () =>")
                .AppendLine(prefix+"{")
                .AppendLine(prefix+"    "+check)
                .AppendLine($"{prefix}    return await {scopedRead};")
                .AppendLine(prefix+"},cancellationToken);");
            if(validatesCopyParent)result.AppendLine("        }");
        }
        if(!validatesParent)result.AppendLine($"        return await {read};");
        return result.AppendLine("    }").ToString();
    }
    /// <summary>同一程序集固定读取类型及方法；旧产物未再生成时不能伪装新预检合同。</summary>
    private static string AgentRecordAccessAttribute(GenerationModel model,TableModel table,PageModel page)
    {
        if (AgentRecordOperations(page).Count == 0) return "";
        // 与控制器使用同一生成条件，保证预检和实际写入读取相同的查询值。
        var parentKey = LegacyPageRequestRenderer.PreservesTextParentKey(model, table, page)
            ? ", PreservesTextParentKey = true"
            : "";
        return $"[global::Metarill.Core.Contracts.GeneratedAgentWriteAccess({Literal(model.Catalog.YzProjectId)}, {Literal(page.Source.Id)}, {Literal(table.Source.Id)}, typeof(global::{model.Namespace}.Generated.Entities.{table.Name}), typeof({table.Name}Service), nameof({table.Name}Service.ReadAgentRecord{page.Source.Id}Async){parentKey})]"+Environment.NewLine;
    }
}
