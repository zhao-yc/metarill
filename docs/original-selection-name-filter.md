# 原选择页名称筛选接线

## 固定合同

原列表 SelectPage／MultiSelectPage 仍提交表级辅助名称键。生成器通过 `SelectionNameFilterCompilation` 将键绑定到来源字段、物理名称列或固定联接。不同来源争用同一个键、名称路径无法证明或配置条件不受支持时，完整包给出明确诊断。页级 List 名称输入的补充见 [B1113](#b1113-原下拉字段的列表名称筛选)。

标量名称通过StringNameQuery使用列LIKE，保留原物理列比较规则；JSON名称数组通过Metarill.Data.Queries.JsonArrayNameQuery按解码后的字符串成员做字面子串匹配，不把序列化JSON当普通文本。所有值作为参数，目标列来自已编译实体属性；请求不含可选择的表/列/SQL。JSON方言当前仅MySQL。沿Data已经验收的损坏历史值策略：非法JSON、非数组或包含非空嵌套结构的文档整行不匹配；平坦数组内数值/布尔/null不当作名称；空嵌套容器不引入递归字符串。

分页、计数和导出共用固定查询条件。查询先应用原项目、父级、软删除范围和名称条件，再排序、分页或应用导出上限。页面已开放的独立来源 ID 条件继续按自身契约执行。名称筛选使用已有冗余副本或本页固定联接。

## 缺口与冲突

名称键和另一普通开放筛选键或缺口来源冲突时，所有同名绑定从可执行集合移除，生成唯一固定拒绝case，不依元数据顺序选中，不回退普通JSON文本LIKE。初始null/空白名称条件仍忽略；非空缺口请求明确中文错误。成功名称条件只接受字符串，数组（含空数组）、数字和对象均拒绝。

同一Gap写入generation-capabilities.json和生成警告，完整应用包在原统一门禁拒绝。显式BackendOnly仍可生成/编译其他能力；这不表示缺口接口可用。无DDL或前端迁移，更新Data/Generation后重新生成即可，保护手写partial。

## 实测比较规则与边界

原v8 JavaService.java:1517-1534对冗余SelectPage/MultiSelectPage生成辅助名称列的`lqw.like`。直接用FreeSql Contains会改变重音比较；JSON_SEARCH的原生比较也不能假定等同旧列LIKE。修补后标量直接列LIKE，数组模式使用`CONCAT(LEFT(固定实际列,0),@pattern)`从该列继承排序规则，不读取运行时元数据、不猜默认值、不接受客户端collation，且仍只在解码后的成员中匹配。

Server-200 MySQL8.4.11同四行Cafe/cafe/Café/CAFÉ的参数化列LIKE基线与生成HTTP结果逐项比较：

| 实际两列排序规则 | cafe | Cafe | Café |
|---|---|---|---|
| utf8mb4_unicode_ci | 四行 | 四行 | 四行 |
| utf8mb4_bin | 仅cafe | 仅Cafe | 仅Café |
| utf8mb4_0900_ai_ci | 四行 | 四行 | 四行 |

标量与JSON成员均与上表对应的本列LIKE基线相同。测试只改变本轮随机表两列，完成后精确清理。官方[JSON数据类型](https://dev.mysql.com/doc/refman/8.4/en/json.html)说明默认JSON比较采用binary排序；[表达式排序规则优先级](https://dev.mysql.com/doc/refman/8.4/en/charset-collation-coercibility.html)解释列与字面值的优先级。本方案经实测保留列的大小写/重音规则，不能据此宣称其他字符集、MySQL5.7或其他数据库已验收。

**字面关键词是本计划明确采用的保护规则**：`!/%/_`先转义，不再把客户端关键词中的`%/_`当LIKE通配符。这与旧lqw.like直接包裹关键词的通配行为有意不同。JSON搜索也明确改为decoded成员ANY，不恢复序列化JSON跨成员/转义形式的误匹配。原页面和搜索交互保持不变。[JSON_SEARCH官方合同](https://dev.mysql.com/doc/refman/8.4/en/json-search-functions.html)说明模式及固定escape规则。

## 页级控件覆盖

生成器与原 `ListFilters` 按同一 `controlKind` 和 `filterControlKind` 优先级判断实际请求键。页面仅在筛选区使用 SelectPage 的名称输入时，表级 List 可沿已绑定关系编译，详见 [B1113](#b1113-原下拉字段的列表名称筛选)。Text 改为 SelectPage、改用另一种选择存储，或同一字段的详情编辑控件也从 List 改为 SelectPage 时，完整应用包继续报告存储证明缺口。基础 SelectPage／MultiSelectPage 改为 Text／TextArea／RTF 时，原页面提交源字段键。`int64` 接收合法字符串 ID。筛选控件设为复选框时优先使用源字段，单选关系按 ID 集合匹配。多值关系的显式复选按实际存储方式执行，非冗余匹配任一 ID，冗余按原整列匹配。见 [B315 原多值关系复选筛选](standalone-application.md#b315-原多值关系复选筛选) 和 [B314 原标量复选筛选](standalone-application.md#b314-原标量复选筛选)。

## 验证边界

- 最后Data适配修订：`name-query-data-final-v1.trx`5/5零skip，含原23行/19查询的真实成员、shape、特殊符号、别名与参数回归。
- `name-query-collation-adapter-v1.trx`17/17零skip：16编译规则/生成/原Vue合同，1真实生成HTTP加MySQL。随机三表18条来源记录（含外项目、外父、软删），三collation的旧参数化LIKE基线、生成page/count/export、中文/Unicode转义、引号反斜杠、SQL文本及JSON成员边界均通过；Scalar特殊引号载荷仅有离线ToSql及共用参数规则证明，不把它混称为所有输入均逐项实测。
- 页级覆盖与原列表的最新离线矩阵`name-query-effective-kind-v3.trx`33/33零skip：六种Text/List→Select/Multi与反向Text覆盖均真实生成、引用Core/Data编译、真实Vue发键；实际生成私有Query离线调用验证合法长ID与非法文本拒绝。另四组CheckBox优先级（单/多选×有/无文本覆盖）保持Gap。该批只构建表达式，不连接数据库；没有新增共享库DDL。
- 接线初版曾扩大7类56/56通过；该回归早于Latin比较修正，不代替当前修订的完整Generation最终验收。

IPageExportService接收器只核真实生成Service投影，不称Excel字节或下载验收。Data原23行fixture按结构指纹/完整行/FK/trigger核验后清理，本片18行fixture仅三张随机独占表并反查已清；私有日志位于本克隆`.local/selection-name-query/`，不提交环境、连接串、日志、产物。最新33项包含前述17项中的16编译用例，不能相加；当前组合有39个唯一通过用例（33离线生成/原列表、真实HTTP/MySQL1、Data5）。初期v2矩阵唯一失败为负证明误把现有FormatException断成JsonException，实际非法文本已拒；更正异常断言及组合优先级后v3全过。此片不包含浏览器或全部数据库支持验收。

## B1113 原下拉字段的列表名称筛选

表字段为 List，且页级 SelectPage 配置只影响列表筛选时，C# 后端消费原 Vue 名称文本框提交的辅助键，例如 `groupName`。冗余表查询已有的物理名称。非冗余表使用显式或自动单值联接，沿原 List 绑定的实际字典页及固定条件取值。隐藏的外键和名称仅用于生成查询。分页、计数和 Excel 导出复用同一文本条件，名称联接保留在独立包的运行目录中。

该项覆盖表级原名称和已发布字典名一致的配置。目标页与声明外键不一致或名称列联接到另一字段时，完整包给出明确诊断。页级简称和主键显示见 [B1114](#b1114-原下拉按页显示简称与主键的筛选)。详情里的控件类型变更继续使用原有生成校验。

定向回归覆盖 24 项。三个完整 Web 包离线构建并运行生成 Vue 的筛选请求，两种非冗余包另从实际程序集初始化列表和导出的读取计划。最终六项名称用例复验通过，包含三个无效配置，已计在 24 项内。API、CLI 严格构建通过。专项 MySQL、浏览器和性能验收留到后续阶段。

## B1114 原下拉按页显示简称与主键的筛选

非冗余来源页按原 List 配置使用同一字典发布的简称时，名称文本框继续提交表级辅助键，列表、计数和 Excel 导出按实际简称筛选。显式及自动联接都沿同一个外键，已发布的数字简称用原显示文本匹配。冗余来源页在已有写入和物理副本证明时，按原列表实际返回的表级名称筛选。

原 List 显示真实主键时，文本框提交源外键，例如 `groupId`。查询按整数精确匹配，超过 JavaScript 安全范围的 ID 继续作为字符串传递。生成应用沿用原搜索框和页面配置，无需数据库迁移。

15 项定向生成回归和 52 项离线读取计划回归通过。七个名称模型构建了完整 Web 包，并验证原 Vue 筛选请求。两个主键模型复验实际生成查询，核对 `9007199254740993` 的精确比较和参数。API、CLI 严格构建通过。专项 MySQL 实库、浏览器和性能验收留到后续。
