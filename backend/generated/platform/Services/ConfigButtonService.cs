using Metarill.Core.Contracts;
using Metarill.Core.Metadata;
using Metarill.Core.Security;
using Metarill.Platform.Generated.Entities;

namespace Metarill.Platform.Generated.Services;

/// <summary>原按钮工作台保存弹窗定义时沿用 sql 字段，普通按钮不改变。</summary>
public partial class ConfigButtonService
{
    partial void BeforeSave(ConfigButton entity, RuntimeActor actor, bool creating, ISet<string> submittedFields)
    {
        if (!ButtonInputAction.IsDefinition(entity.Sql)) return;
        if (entity.ConfigPageId is not > 0 || entity.ConfigCustomPageId is > 0)
            throw new BusinessRuleException("输入弹窗须绑定标准详情页面");
        try
        {
            var sql = ButtonInputAction.Normalize(entity.Sql, entity.Name, entity.Place, entity.ActionType == 1,
                entity.SaveOption, entity.IsBatchSelectButton == 1);
            if (creating || submittedFields.Contains("sql")) entity.Sql = sql;
        }
        catch (ArgumentException error) { throw new BusinessRuleException(error.Message); }
    }
}
