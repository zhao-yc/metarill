# 独立应用MCP接线与验收

## 目标与当前边界

平台及完整应用共用 `Metarill.Mcp` 的固定强类型页面执行器。该工程只引用Core、Security、ASP.NET Core与已固定版本的MCP SDK，不引用平台Runtime、API、生成器、设计器或Agent实现。平台原元数据/结构工具仍由平台提供；原 `call_generated_page` 工具名、六操作、parent参数、强DTO字段存在性和确认要求继续。普通应用不获得平台设计器或任意SQL入口。

完整应用新增同路径 `/api/mcp` 的Stateless Streamable HTTP，使用同一已核编译目录、实际生成程序集与原Web/Agent认证管线。显式Development身份不发布该MCP，缺配置/匿名请求在工具及数据库服务构造前拒绝。BackendOnly仍不包含该正式宿主和MCP。

## 工具合同

| 工具 | 行为 | 权限与边界 |
| --- | --- | --- |
| `list_generated_pages` | 当前允许的固定项目/页面标识、名称、表名及动作 | 每次重新按当前身份页权过滤；不返回连接、SQL或隐藏默认值，Agent仅列出读取动作 |
| `describe_generated_page` | 查询当前动作的实际DTO结构、parent位置和确认要求 | 每次校验持久身份及同一动作页权；Agent只允许批准项目的list/detail；不构造Service或返回默认配置 |
| `call_generated_page` | list/detail/create/update/delete/copy，调用原生成Service | 先验证真实持久身份及页权；写入必须明确confirmed=true；DTO拒绝未知字段，保留省略/null；原parent、取消令牌及对象规则继续 |

服务类型、命名空间、程序集和方法只来自宿主注册的可信目录。客户端不能提供类型名、源码路径或自报项目权限；源元数据对象在建立目录后变化也不能扩充该快照。当前工具返回对象使用公共JSON合同，长整数以字符串输出；原字符串结果保持字符串。

Agent的授权项目必须与页面项目一致，MCP写入一律拒绝，即使confirmed=true；写入仍使用已有带UUID、明确确认及任务账本的HTTP能力入口。工具的ReadOnly标记只是协议提示，不能替代服务端逐次检查。菜单可见性也不能替代页面动作授权。

## 更新方式

旧完整应用通过原运行时更新预览/应用流程，配套同步Mcp基础工程、中央NuGet版本/依赖、宿主引用、McpIntegration与Program；不直接修改已生成业务Service或原页面。平台需同步新公共工程及原工具适配后重编译。没有新增数据库表、元数据或DDL，不改变原界面、样式、交互及手写partial；现有Agent基础结构仍按其独立安装要求审查。

## 实际验证

公共执行器14项离线合同通过，覆盖六操作形状、身份与parent/取消参数、强DTO省略/null/未知字段、字符串ID、写入确认、Agent写拒绝/跨项目、无会话/身份不一致、页权及目录冻结。初次新测试夹具的身份构造漏参编译失败，修正后复验，原日志保留。

新增真实MCP SDK Streamable HTTP用例后全项目15/15通过、零跳过：工具Schema只暴露原五个请求字段，不把服务/授权器放入客户端参数；实际TextContent检查字符串ID；无确认/Agent写拒绝、Agent读取及下一次页权撤销生效。该传输测试使用明确标注的静态身份和Service形状夹具，不连接数据库，不能算正式Web/OAuth、实际SQL、RR或原生设备验收。

新增未知方法不能借反射执行的反例后，共享MCP全项目16/16通过、零跳过。真实完整包编译/原页面/匿名三模式30/30通过，平台API53通过/46实库跳过；运行时更新范围及未知相邻partial保护5/5通过。均零失败，各批次不累加。正式再生成结果另记。正式身份下的独立MCP完整业务、文件/关系/导出、并发、浏览器、设备与性能仍未验收。

C12待授权的固定32bbce6包不含本轮MCP代码；新代码不能替换其固定源、程序集或测试范围，也不复用已结束租约。完整C08与MySQL首版仍保持部分完成。

最终正式生成核对：平台/示例各两轮，191份受管文件及清单稳定、24份手写partial未变；Release构建0警告/0错误。原前端、元数据及表级生成产物无Git差异。正常CLI导出590文件审查包，元数据摘要仍为 `58ed1e8a8db53a9cbf9fcbd207bc64621a2340083383416e7b047e47e8d97add`；逐条核验包清单匹配。

本轮17份变化源码/工程/模板/测试摘要 `dd127b5c6d71dc1ba55bb143dd9e2656ca75b4c641b7eb0fbef85456c466c9d8`；真实TRX、原编译失败记录、更新策略与包摘要保存在私有 `.local/standalone-mcp/validation-receipt.json` 和早期 `.local/standalone-agent-full/mcp-*.log`。日志、配置、依赖和编译产物不进入Git。没有外部数据库写入、Docker、正式MCP身份、浏览器、设备或性能验收；C08及首版整体继续部分完成。

## 2026-10-28 C15：请求结构发现

新增只读 `describe_generated_page(pageId, operation)`，平台与完整应用共用同一实现。描述 `call_generated_page` 的 `data` 对象：分页使用真实PageRequest，创建/更新使用已发布程序集的对应强DTO，记录操作使用既有ID合同；更新及记录操作明确ID必填。分页父范围在 `data.parentId`，其余操作使用外层 `parentId`。长整数仍接受字符串或整数；可选包装、未知字段拒绝及数据库复选的兼容输入沿既有Agent结构描述规则。

描述只反射类型，不解析Service、读取数据库、实例化DTO或获取属性默认值，不返回连接、SQL、隐藏元数据。未知动作、未发布方法、当前页权拒绝、无持久会话及身份不一致均拒绝。Agent不获得写动作结构且仍受批准项目限制；每次查询重新校验，返回对象的修改不会污染下次结果。此结构只描述输入形状；业务必填、默认值、关系、父范围及对象规则仍由原Service执行，不能把结构查询成功当作写入授权或合法性保证。

既有Agent内部入口保留兼容转发，规则提取到Core，MCP不引用Agent。无数据库、元数据、原前端、生成表级代码或待授权C12固定包变化。旧完整包通过原运行时同步流程配套更新Core/Mcp及宿主后重编译；平台同步Core/Agent/Mcp及工具适配。无需DDL或数据回填，回退使用前一配套版本，保留手写partial。

最终MCP30/30通过，包含实际SDK传输中的结构发现、服务参数隐藏、Agent写结构拒绝及撤权；Agent226通过/25实库跳过，完整包与BackendOnly相关11/11通过，平台API53通过/46实库跳过；严格Release构建0警告/0错误。可空引用补充后，最终再次执行实际完整包编译/三模式启动1/1及严格Release零警告错误；此前11项包组合与53项API另保留，不混写为最终全量。各批独立，不累加为全量。Agent保留原默认描述模式，MCP显式补充可空引用注解（含分页parentId及orderBy）；原前端、元数据、表级生成文件及C12固定包未改变，不需要表级再生成或DDL。初次传输测试误用了SDK客户端不公开的Annotations属性，修正测试后完整MCP复验通过，初次编译日志保留。

7份源码/测试摘要 `c1c71c62dedaf69f94d8b6f5267c6176ee52e885eb05e3eb8522c52f3708a4b5`；TRX、包编译日志、原失败记录和回执保存在私有 `.local/mcp-request-schema/validation-receipt.json`。真实Web/OAuth/业务SQL、浏览器、设备和性能仍待验收，C08及MySQL首版不据此标为完成。

## 2026-10-28 C16：当前管理Program的正式Web／MCP／MySQL

在内部工厂签发的固定三管理页目录上，实际编译当前生产Program及完整模板／依赖，复用原表单登录创建的真实持久Web会话，通过实际MCP SDK Streamable HTTP验证公共模块。没有注入身份、授权、Service、数据库或MCP业务替身；也没有将此内部验收宿主表述成已公开可下发的管理Full。

实际工具发现包含列表、结构描述和原强类型调用；结构查询明确更新ID必填且DTO拒绝未知字段。角色创建、更新、列表、明细和逻辑删除均经原Service及安全协调器；用原库精确主键／项目读回名称、排序及墓碑。缺少confirmed的创建不新增，未知字段更新被拒且目标完整摘要不变。原权限工作台清空普通编辑身份的动作后，同一MCP客户端的结构和读取立即拒绝，可用页面列表为空；目标墓碑摘要不变。原HTTP注销后，同令牌在MCP协议前返回401。测试只使用自有项目中的角色，不执行初始化或DDL。

本轮真实用例1/1通过、零跳过，测试工程严格Release构建0警告/0错误；编译预检0通过/1实库跳过另存，不能计作正式通过。初次预检发现探针仓储Task泛型返回声明不匹配，仅修正测试类型后编译成功；失败日志保留。现有HTTP管理、跨后台拒绝、普通账号绑定同后台超级角色、配置密码、工作台revision和注销断言仍完整执行，原三项并发场景未在本轮重跑。

原夹具按随机项目和两个后台所有权检查，在同一事务清理六表活动／墓碑行；新的独立只读连接重新核验实例与六表COUNT均为0，临时Program连接配置已移除。核验器未读取锁观测列或执行补清理。没有创建数据库、MySQL账号或GRANT；C12待授权独占单库及A14两库仍未执行，旧租约不复用。

源码／测试摘要 `0cb98bad5c2671155bcc685896d51106990dcf617c2da6e4b396824d9fcb8511`；真实TRX、原预检失败、逐阶段MCP回执及独立核零见私有 `.local/management-mcp-web/validation-receipt.json` 与本轮 `.local/trusted-security-runtime/mysql-*/`。原前端、元数据、模板和产品源码未改变，无需再生成、DDL或回填；仅CI测试项目新增公共Mcp工程引用。C05管理完整包发布、C06初始化、Agent正式复验、普通业务／文件／关系完整矩阵、原浏览器、设备和同条件性能仍未完成。

## 平台原布局专用工具（C60，2026-10-30）

平台另外注册原 `getPageDetailLayout(pageId)` 与 `savePageDetailLayout(request)`，使用同一布局聚合、当前管理员/项目、完整归属和revision；保留原ok/message/data及error JSON。参数前检/版本冲突明确not_applied，其余执行失败要求回读且禁止自动重试。详情与实际证据见[布局MCP专项](testing/detail-layout-mcp.md)。这两项属于平台设计器，不加入普通完整应用的三工具集合，也不改变原生成页面写入的confirmed要求。19项真实SDK/HTTP及真实Program注册通过；正式MCP/MySQL/排队撤权与原工作台浏览器仍待。

## C121 平台原配置查询工具

平台 `/api/mcp` 提供下列原工具。先读取当前已选项目的表，再使用返回的字符串标识查询字段、页面及页面字段。

| 工具 | 参数 |
| --- | --- |
| `listTables`、`getTable` | `projectId`、`tableId` |
| `listColumns`、`getColumn`、`getColumnReferences` | `tableId`、`columnId`、`columnId` |
| `listPages`、`getPage` | `tableId`、`pageId` |
| `listPageColumns`、`getPageColumn` | `pageId`、`pageColumnId` |

工具沿用 `ok`、`message`、`data` 回执，列表通过 `data.items` 和 `data.count` 返回结果。配置读取使用真实网页登录管理员的当前项目。页面字段回读同时核对父页面及基础字段所属表。表配置使用原字段白名单，字段引用由平台的引用查询业务提供。

已验证实际宿主的工具注册、字符串参数 Schema 和匿名拒绝。本机使用平台物理模型及合成查询驱动验证读取快照、跨项目和已删除记录拒绝、无损 ID、显示名、连接字段投影边界及非法输入。正式身份与 MySQL 联调留到后续验收，C08 继续按进度表追踪其余配置工具。

## C122 项目、菜单及关联配置查询

C121 的表、字段与页面查询之外，平台 `/api/mcp` 继续提供以下原工具。

| 范围 | 工具 |
| --- | --- |
| 项目与后台类型 | `listProjects`、`getProject`、`listAdminTypes`、`getAdminType` |
| 自定义页面、按钮与主子关系 | `listCustomPages`、`getCustomPage`、`listButtons`、`getButton`、`listChildRelations` |
| 索引及字段 | `listTableIndexes`、`getIndexConfig` |
| 菜单 | `listFirstMenus`、`getFirstMenu`、`listSecondMenus`、`getSecondMenu` |

项目列表与详情采用原平台项目选择器的管理员范围，回显实际模板版本。其余工具按认证管理员当前项目读取，关联名称来自同一读快照。项目和后台类型使用固定字段投影。

旧一级菜单工具读单表树的根，二级菜单工具读根下后代，保留直接父级 `parentMenuId` 和根归属 `configFirstMenuId`。菜单归属及目标检查复用原工作台规则。索引按配置顺序返回字段及 `ASC`、`DESC` 方向。所有工具继续返回原 JSON 外层和字符串 ID。

基线 `df4b963c` 未注册这15个工具。实际宿主注册及两组本机读回共3项通过，覆盖多层菜单、索引排序、跨项目及已删除配置拒绝、固定投影和凭据隔离。API 与 CLI 严格编译通过，两轮平台和示例的215个生成文件逐字一致。正式身份和 MySQL 实库联调留到后续，元数据写入及原生成、结构工具继续按 C08 跟踪。

## C123 表配置新增、修改与逻辑删除

平台 `/api/mcp` 恢复 `createTableConfig`、`updateTableConfig` 和 `deleteTableConfig`。三个入口调用原管理页对应的强类型生成 Service，沿用项目准备锁、表名校验、默认字段和页面联动、存储模式保护及删除前引用校验。写入范围是当前项目的配置，物理结构由既有的显式结构工具处理。

新建保留原默认冗余和选传的非冗余模式。修改时省略的字段保留原值。可用 `yzAdminTypeId` 指定现有后台归属。旧 `firstMenuId` 可省略，提交实际值时返回明确的菜单树配置提示。成功回执沿用原外层，创建返回配置摘要，修改和逻辑删除返回无损字符串 ID。异常结果无法确定时要求先回读。

实际宿主的工具 Schema、匿名拒绝、本机生成服务的事务前检和错误回执纳入4项定向回归。事务夹具在实际写入前停止。API 和 CLI 严格编译通过，两轮平台及示例的215个生成文件逐字一致。真实身份、实库提交及联动验收留待后续，C08 继续跟踪字段、页面和关联配置的写入。

## C124 字段配置预检与新增

平台 `/api/mcp` 恢复 `previewColumnConfigs`、`createColumnConfigs` 和 `createColumnConfig`。批量工具保留默认 `tableId` 与 `columnsJson`，每行可用 `configTableId` 指定当前项目的表。单项新增保留原命名参数。预检返回 `valid`、`errorCount` 和原输入顺序的逐行问题。批量保存拒绝时在 `error.details` 返回同样的诊断。

字段配置、页面联动和保存后回读共用一个事务。任一行失败会撤销整批。创建回执保留原单项或 `items`／`count` 结构及字符串 ID。旧字段选项、显式排序和关联页面随保存回读。兼容旧 `varbinary` 输入，归一到当前逻辑二进制类型。原 `POINT` 的结构、生成和写入仍按 A41 跟踪。字段修改、明确清空和逻辑删除见 C125。

520 项元数据回归和 4 项 API 回归通过，覆盖两表保存、目标页显示字段、64 位 ID 精度、越权拒绝、尾部失败整批回滚及真实宿主的工具参数和匿名拒绝。API 和 CLI 严格编译通过。正式 MCP 身份与 MySQL 实库留待验收。

## C125 字段配置修改、清空与逻辑删除

平台 `/api/mcp` 恢复 `updateColumnConfig` 和 `deleteColumnConfig`，按真实管理员的当前项目及字段页权限锁定字段和所属表。修改保留原命名参数与字符串 ID 回执。参数省略或普通 `null` 保留原值。通过 `clearFields` 明确清空可空属性，清空和赋值互斥，平台必填属性（包括 `isAutoPostBackQuery`）受非空约束。空补丁只核对权限及记录归属。

修改复用配置页的事务守卫和对象联动。关联表与页按真实归属核验。小数长度与精度同步，显式 `DOUBLE` 延续新增工具的映射。字段改名、调整排序和相应页面回读共用事务，改名同步索引字段快照。活动索引引用会阻止将字段改为虚拟或联接字段，并阻止删除。删除采用逻辑删除，联动当前字段的页面配置，任一写入失败则回滚。物理列由结构工具管理。

523 项元数据回归及 4 项 API 回归通过，覆盖旧补丁语义、关联与索引保护、名称回读、页面联动回滚及实际宿主注册。API 和 CLI 严格编译通过。正式 MCP、MySQL 实库验收以及 A41 的原 `POINT` 支持继续跟踪。
