# 原选择页名称筛选编译

本切片只交付独立编译模型、原辅助名共享及测试，不改 `BackendRenderer`，不声明 HTTP 名称筛选或任何数据库 JSON 方言已完成。

## 原合同与当前缺口

原 `UniappService.GenerateList` 的 SelectPage/MultiSelectPage 文本框提交稳定辅助名称键（如 `groupName` / `targetNames`）。原 `JavaService` 对冗余名称列做 like，非冗余 Multi 另用分页前 EXISTS。当前 C# 原列表也发该键，但普通 Query 仅编译 page.Searchable 的源 ID 键，因此辅助名称尚不能按原交互筛选。

C# Multi 名称是 JSON 数组文本，默认序列化可能转义中文。不能直接对序列化 JSON 字符串 Contains 冒充“任一名称匹配”；真正 JSON 方言必须解码数组成员并在分页/计数前匹配。

## 接线入口

`SelectionNameFilterCompilation.ForPage(model, table, page)` 返回：

- `Bindings`：固定 Source、StorageColumn、FilterKey、Kind（ScalarLike / JsonArrayAnyLike）。列和属性只来自该批受控元数据。
- `Gaps`：来源、请求键、明确原因；不猜字段、不回退到任意表或范围。
- `ConsumedKeys`：成功绑定的名称键。接入时只排除这些键的重复普通 case，保留其他原 ID 筛选合同。

`RenderCases(plan, renderJsonPredicate)` 生成完整 switch case：值仅接受字符串，null/空白不增加谓词；单值使用强类型 Where/Contains。JSON case 必须由调用方提供真实数据库适配分支；没有实现即拒绝。存在 Gaps 同样拒绝，避免名字键落到错误的普通字符串分支。回调只用于可信生成器接线，不能来自 HTTP、SQL 配置或用户脚本。

后端应先编译 plan、处理能力缺口，再将生成 case 放在既有 Query switch 中，并消除 ConsumedKeys 的重复 generic case。Page、Count、Export 必须复用这一 Query；不能在分页后拉全表或内存过滤。所有原 actor/project/parent Scope 和权限保持在同一读取入口。

## 已证明子集

- 冗余表，源 Select/Multi 字段已在当前页开放筛选。
- 原表级辅助名称确实声明为本页可读物理 string；联接/虚拟/隐藏或缺失名称不接受。
- 固定目标页属于明确目标表，目标名称为已开放 string；目标有项目键或明确 global 声明。
- Multi 必须通过既有 MultiSelectCompilation，且 Names 与稳定原辅助列一致。
- 页级 nameField 改变稳定名称取值、单选附加 where/order、未知映射、多来源争用同一别名、非冗余等保留明确缺口。nameField=id 属于独立 ID 合同，本切片不将它伪装为名称匹配。

`SelectionDisplayFieldCompilation.Resolve` 是原列表和新编译器共享的辅助属性规则；只返回已声明字段或原 ID 回退。页面覆盖不会重命名表级辅助属性。

## 验证范围

测试实际生成原 Vue 并由 Vue3 编译挂载，确认名称键和冻结请求；单值 case 加入真实生成 C# 项目并编译。缺列、隐藏、联接、类型、非冗余、目标归属/投影、覆盖、复杂范围和别名冲突均拒绝；JSON 无真实适配器不能输出降级分支。本切片没有访问数据库，没有运行 HBuilderX，也未完成真实 HTTP 筛选验收。接线后仍需 Server-200 隔离库验证 page/count/export、中文/引号/转义、分页和跨项目/父范围。

## B812 冗余单选名称筛选兼容 Excel 附加条件

普通冗余单选可以在保留原列表名称搜索的同时，为 Excel 名称反查配置表级条件或页面覆盖。列表仍以原名称键过滤来源表的物理辅助列，Excel 在实际目标页范围内绑定相应条件。附加条件使用现有单选编译器核对目标表、有效排序、字段类型和参数，无法证明的配置在生成阶段报告缺口。

同一项目内可沿用原命名规则对应的普通物理文本辅助列。已有名称的展示和搜索按该列读取，名称联接与副本维护仍由各自的元数据声明决定。

23 项定向回归通过。表级和页级两种用例均生成原列表及后端，编译后核对 Excel 专用参数。相邻用例覆盖追加、首列覆盖、目标页范围及不合法的过滤配置。平台 API 严格编译无警告。专项 MySQL 和浏览器验收留到后续。

## B821 冗余单选可只用于列表名称筛选

原页面只在筛选区开启单选时，允许使用同项目普通物理名称列。生成列表沿用原文本框和辅助键，例如 `groupName`，后端在来源表上使用对应名称列的既有匹配逻辑。单选 ID 和名称列按原页面配置决定是否返回，筛选本身不增加列表或详情响应字段。

固定配置仍核对实际单选目标、同表覆盖及目标页显示字段。在同目标表换单选页后可以继续使用相同名称列。目标改成普通列表或非法配置时，发布预检会给出错误。

2026-11-30 完成 33 项定向回归，普通目标与同表覆盖两种完整包均通过生成和原 Vue 请求验证，其中普通目标包独立编译通过。生成服务使用名称列谓词，响应模型不含两个筛选依赖字段。平台 API 和 CLI 严格编译零警告、零错误，仓库平台和示例再生成无差异。专项 MySQL 和浏览器验收留到后续。
