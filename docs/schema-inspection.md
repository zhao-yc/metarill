# 数据库结构只读反查

平台提供 `POST /api/admin/sys/database/inspect`，请求为 `{}` 或 `{"tableId":"当前项目配置表ID"}`。MCP 工具 `inspect_database_schema` 使用 `data` 参数接收同样对象。接口要求真实网页登录管理员；项目由认证上下文选择，客户端不能传项目、连接串、物理表名或 SQL。未知/重复键、无效或越项目 ID、显式 null 均拒绝。

响应包含当前项目、适配器读取的库/表/字段/索引/SHOW CREATE 快照、结构指纹、受管及缺失表名，以及被排除的非实体定义。项目级反查在 excludedTables 标出功能表及视图。指定已登记视图的 tableId 可读取其列投影，详见[已登记视图的只读列投影](#a37-已登记视图的只读列投影)。功能表没有物理结构。完整项目范围组合由平台元数据派生的同库文件基础表；单表范围仅返回所选有效定义。数据库适配层检查实际连接库与预期一致。响应始终 `executable: false`，没有执行计划 ID，读取不会新增执行记录、写入元数据或执行 DDL。SQL 定义是只读快照，执行仍必须走原显式 preview → apply → 核验链路。

这是顺序读取的结构快照，外部并发 DDL 可能改变后续结果；反向导入和执行前需要重新反查及核对指纹。inspect 覆盖已登记受管表和显式选择的已登记视图，未登记对象通过下文的物理目录查看。未登记实体表的逻辑草案及显式确认配置保存已接A11固定子集；A38 接通未登记视图的只读列草案，视图审核保存及其它不支持类型仍按[反向草案边界](schema-import-draft.md#a38-未登记视图的只读草案)处理。首期适配仍为 MySQL，其他数据库须完成对应适配和验收。

验收使用 Server-200 隔离业务库验证 HTTP/MCP 指纹一致、文件基础表组合、单表范围、匿名/非管理员/Agent/跨项目拒绝及未知SQL/重复键拒绝。快照前后执行历史不变，重复只读指纹相同。缺少私有测试配置的 CI 场景明确跳过；数据库真实性以协调者实际执行的 TRX 为准。

## MySQL 普通索引对照

同名物理索引若为前缀、不可见或非 BTREE，不能满足普通逻辑索引声明，结构预览按索引冲突拒绝。未声明索引由数据库管理员维护。反查继续返回原快照，若确需调整已有同名索引，须核对 DDL 后单独迁移。见 [V642 实库验证](testing/mysql-index-physical-drift-v642.md)。

## 独立包的固定受管结构命令

在独立包根目录运行 `dotnet run --project backend/Application.Host -- --schema-inspect`。该命令固定读取包内 `project.json` 与 `files.json` 合并的 physical metadata，以及部署者的私有 `Database` 配置，复用 `SchemaService.InspectSnapshotAsync`。标准输出是单一 JSON：`executable:false`、`provider`、`databaseSchema` 和 `fingerprint`；`databaseSchema` 包含实际受管表、列、索引与 SHOW CREATE 快照，不包含业务行数据。

命令不创建执行计划、不保存元数据或执行历史、不执行 DDL，也不启动 HTTP/后台服务。普通 Web 启动不因该能力读取或修改结构。`--schema-inspect`、`--schema-preview`、`--schema-apply` 互斥，不可重复；混用、赋值变体或未知 `--schema-*` 参数在构造宿主前明确拒绝。预期库和连接实际目标不一致时拒绝，不回退到其它数据库。

这是独立包本地管理员对固定受管模型的只读命令，不是 Metarill 平台 CLI 选项目，不提供未登记表目录、元数据反向导入或任意 SQL 入口；不会把快照当可执行计划。当前仍只有 MySQL 实现，顺序快照不保证外部并发 DDL 下的一致时刻，后续变更前须重新核验指纹。

2026-10-19 独立命令定向回归 2/2、0 跳过：无数据库配置的真实子进程覆盖三命令重复/混合、赋值和未知参数拒绝；Server-200 隔离测试使用元数据创建自己的随机表，经真实生成 HTTP 新增后停止服务，再执行只读命令，核对实际快照与指纹、完整行摘要、包内元数据和已有 journal 字节不变。缺表时反查不创建表，错误目标拒绝；固定文件表只反查复用，测试仅清理自身随机表和临时包。首次 Windows 中文错误输出编码匹配失败的记录保留，固定 UTF8 后实际复验通过，未把失败或跳过计作成功。

原有独立包真实 MySQL 文件/CRUD 用例另定向 1/1 通过，继续覆盖正常 Web 启动不建表、包内 --schema-preview / --schema-apply、零差异核验和既有文件事务链路；不把这一单用例重复运行叠加为新功能用例。


## 平台 CLI 与未登记物理对象目录

平台 CLI 新增两个在线只读命令，使用现有网页登录的 `loginStateId`，不使用 Agent Bearer、不建立数据库直连、不保存或刷新会话。先从本机私有配置或密钥管理工具向环境注入 `METARILL_LOGIN_STATE_ID`，避免把会话值放进命令行、源码或文档。可用 `--token-env 变量名` 指定另一个环境变量；会话到期后须按原登录流程取得新会话。

```powershell
# 当前项目的已登记受管结构，复用原inspect接口。
dotnet run --project backend/src/Metarill.Cli -- schema inspect --server https://你的平台域名/api --project-id 项目ID
# 仅反查一张当前项目已登记表；table-id是元数据ID，不是物理表名。
dotnet run --project backend/src/Metarill.Cli -- schema inspect --server https://你的平台域名/api --project-id 项目ID --table-id 受管表ID
# 当前项目服务端数据库的物理目录；不会自动导入元数据。
dotnet run --project backend/src/Metarill.Cli -- schema catalog --server https://你的平台域名/api --project-id 项目ID
# 用毕可清除当前终端的会话环境变量。
Remove-Item Env:METARILL_LOGIN_STATE_ID
```

`--project-id` 仅经原 `sysParams` 头选择项目，服务器逐请求重新认证管理员及项目访问；选择不等于授权。`schema inspect` 的可选 `--table-id` 进入原请求体。目录命令不能传 `--table-id`。未知/重复/缺值参数、非规范整数、直接 token、SQL和连接配置均拒绝。远程地址须为 HTTPS，仅 localhost/回环 IP 允许 HTTP；地址路径仅接受 `/`、`/api` 或 `/api/`，不接受 URL 内凭据、查询串和片段。HTTP 不跟随重定向，不使用 Cookie，响应最多8 MiB，客户端超时30秒。HTTP 200 中的原 R 错误同样失败；跨项目或 executable 非 false 的响应拒绝，标准输出为空，标准错误不回显服务端正文、会话或异常链。中文及JSON输出统一UTF8。

新接口 `POST /api/admin/sys/database/catalog` 只接受 `{}`，MCP `inspect_database_catalog` 的 `data` 使用同样对象。二者复用受管反查的真实网页登录平台管理员边界，匿名、普通账号及 Agent 身份不允许使用。当前项目数据库只能来自服务端已配置连接，不允许请求库名、表名或任意 SQL。普通业务原页面和原 inspect 合同保持。

返回 `projectId`、`provider`、`database`、`objects`、`catalogFingerprint`、`caseSensitiveNames` 和固定的 `executable:false`。每个对象只包含物理名称、类型、引擎、`supportedIdentifier` 及 `registeredInCurrentProject`：

- 目录可见范围是平台管理员当前选中项目所连数据库中的表/视图；共享库可能显示其他项目的物理名称，不读取其业务行、字段或DDL正文。
- 登记状态包含当前项目的同库文件基础表；功能表不冒充实体。名称比较依据适配器读取的 MySQL `lower_case_table_names`，不用平台运行系统推断。
- `registeredInCurrentProject:false` 只表示本项目没有对应有效定义，不能证明对象无其他归属、可以导入或可以覆盖；跨项目同库归属确认由后续导入流程单独处理。
- 旧表名称不符合平台标识符规则时仍可在目录中识别，`supportedIdentifier:false`；符合名称规则也不代表其类型、引擎、主键或关系已支持导入。目录仅列出视图。需要查看选中视图的列时，走[只读草案](schema-import-draft.md#a38-未登记视图的只读草案)。
- 最多4096个物理对象；第4097个触发明确失败，不将截断目录当完整结果。此预算与客户端8 MiB响应预算均独立生效。
- 目录指纹覆盖数据库名、名称比较规则、对象名称/类型/引擎；不覆盖业务行、字段、索引、元数据登记状态或授权，也不替代原结构指纹和DDL执行前复核。

目录查询不创建执行计划或历史，不创建/变更表，也不写入元数据。A11已有结构→逻辑草案→审核→明确确认→元数据事务保存固定子集；不能把目录结果直接提交给结构执行或当作可导入授权。外部并发DDL时目录可能变化，后续操作应重新核对。

### 本轮验证记录

2026-10-28完成A10固定MySQL范围：元数据全量328/328、API全量87/87、原本地更新／包兼容74/74，均零失败零跳过。真实CLI子进程连接Kestrel平台及Server-200业务测试库，实际完成catalog/inspect、非法会话／无效项目拒绝；真实默认传输拒绝重定向，不转发会话或打印服务端错误，响应头后持续不结束的流也在总期限内失败。无Content-Length的8 MiB超量流由专用夹具验证逐块读取预算，不能用MemoryStream的可计算长度替代该分支。

目录实库覆盖已登记普通表与文件基础表、未登记表、视图及不符合标识符规则的旧名称；HTTP／MCP／CLI目录指纹一致。原受管反查不混入未登记表，当前项目有效配置及结构执行历史不变。最终两张独占随机表和一个视图均在finally清理，并以独立数据库连接确认剩余0。没有创建额外数据库／账号、授权或执行真实元数据导入。没有为验证4097对象上限创建数千张表，也未切换MySQL名称大小写模式；这些实现边界不能冒充相应大库／配置矩阵已实测。

两轮正式生成215文件（含24手写）稳定，原前端／模板／元数据546文件逐字保持。最终API及CLI严格Release构建0警告0错误。原首页三个按钮、页面、样式和交互未变；测试覆盖其本地更新底层协议，不代替完整浏览器操作验收。本轮未新增浏览器、设备、多数据库或同条件性能结论，A11与MySQL首版完整验收仍未完成。

私有证据位于 `.local/platform-schema-cli`：API/更新固定来源 `b5cfc1c5471e`（1530文件）；随后只加强无长度头测试夹具，元数据328项再次通过。两轮产品源1051文件完全相同，摘要 `a7dc58d02a9ce8fdcc29da4397a37adf34787e286260e1ad79b4c7d05b9cfc1b`。各轮TRX、来源快照、独占对象意图及清理、验证回执分别保留，不累加试跑为覆盖。初次Windows输出编码失败、带点新文件名被原更新白名单拒绝的两项失败均保留；通过UTF8输出及改名SchemaCatalog.cs修正，没有放宽原更新路径规则。

## 部署者跟进

没有数据库结构、元数据或旧数据迁移。平台后端按既有部署流程更新并重启，CLI需重新编译；MCP客户端重新发现工具即可。已有独立应用可继续使用原固定 `--schema-inspect`，本次平台CLI不要求修改原页面。下发同版基础设施时沿原 `sync-runtime` 同步Data源文件，不能只复制新增partial文件而遗漏SchemaService的partial声明。此次仅提交源码与文档，未部署生产或合入main。


## A11后续：未登记表的只读逻辑草案

`schema import-preview`、HTTP `/api/admin/sys/database/import/preview` 和MCP `preview_database_metadata_import` 已补齐源结构到逻辑草案的第一阶段；固定canImport:false，符号ID不能保存。确认保存另用prepare/apply/status，不改变该只读草案合同。具体持锁、类型缺口、实际验证及尚缺的完整归属/生成矩阵见[反向逻辑草案](schema-import-draft.md)。这不改变A10的受管inspect/catalog合同，也不代表A11已完成。

## A37 已登记视图的只读列投影

真实网页登录管理员可通过现有 `inspect` 接口选择当前项目的视图配置 ID。MCP 和平台 CLI 复用同一入口。返回视图列名、类型、可空性和投影指纹。视图缺失时列入本次 `missingTables`，同名对象为实体表时明确拒绝。MySQL 大小写规则及实际数据库归属均在适配层核对。

适配器查询 `information_schema`，返回范围限于元数据列投影。视图的 `snapshotDefinition`、默认值和实体索引为空，响应继续为 `executable:false`。全项目快照和显式结构同步沿用现有实体范围，视图定义由数据库维护。

73 项数据层回归及 50 项审核计划和 CLI 回归通过。已登记视图的实际 HTTP 查询测试完成编译，MySQL 专项复验后置。

## C146 原网页定向结构操作

原表配置和字段配置按钮打开现有数据库结构预览页。建表和删表使用当前表配置 ID，增列、改列和删列使用当前字段配置 ID。计划依据项目实际绑定的 MySQL 数据库和所选配置生成，关系字段的物理附属列沿用 C142 的存储规则。

网页使用 `/api/admin/sys/database/operation/preview` 和 `/api/admin/sys/database/operation/apply`。预览展示所选操作涉及的 SQL。确认只提交配置 ID、操作、计划编号和确认摘要，服务端核对当前网页登录管理员、项目、会话和实时结构。删表、删列在确认框内提示数据删除。执行失败仍显示结果并按同一配置重新预览，进一步执行需重新确认。

## A46 快照保留默认值和注释正文

MySQL 实体表快照保留字段名、默认值和注释中的 `AUTO_INCREMENT=123` 等文字，也保留列的自增属性。生成结构指纹时只忽略 InnoDB 表级的当前自增计数。写入数据推进计数后仍可以使用结构不变的预览计划，修改注释正文会使旧计划失效。受管反查和未登记源表审核共用同一快照读取。

Server-200 的独占 MySQL 8.4.11 在默认模式及 `NO_BACKSLASH_ESCAPES` 下各通过一项实库回归，核对插入前后、注释修改及定义原文。两轮容器均已独立核清。数据层定向回归 267 项通过、2 项因本机缺少实库配置跳过，其中新增实库用例已单独通过两种模式。平台 API 严格构建零警告、零错误。本项不需要修改数据库结构。

## A47 改列保留字符集、排序规则及注释

全表同步和定向改列从现有 MySQL 列读取字符集、排序规则和注释，并带入预览的 `MODIFY COLUMN`。多个关联物理列合并时沿用已编译的子句。执行连接的转义模式若会改变已确认 SQL，会要求重新预览。执行后再次读取物理属性，核对原有列。公开快照仍通过原 `SHOW CREATE TABLE` 返回完整定义。 [MySQL 改列语义](https://dev.mysql.com/doc/refman/8.4/en/alter-table.html)

两种转义模式的独占 MySQL 8.4.11 均验证了全表同步、定向改列、原默认值、带引号和反斜杠的注释文本、原行数据和区分大小写的查询。隔离容器已独立核清。153 项数据层定向回归和 API 严格构建通过。现有应用在下次结构预览时使用新行为。

## A48 结构同步识别不同大小写的列和索引

MySQL 同一张表中的列和索引按不区分大小写的标识符规则匹配。结构相同的已有列和索引不会生成重复 DDL，改列使用数据库返回的原拼写。索引的唯一性、字段顺序、排序方向和物理特征继续逐项比较。表及库仍按实际数据库的名称规则定位。 [MySQL 标识符大小写](https://dev.mysql.com/doc/refman/8.4/en/identifier-case-sensitivity.html)

Server-200 的独占 MySQL 8.4.11 核验了混合大小写主键、普通字段及复合降序索引的零差异预览，验证了同名索引唯一性不符时拒绝及定向扩宽后原列名、索引和数据保持。测试容器已独立核清。157 项数据层定向回归及 API、CLI 严格构建通过。

## A55 拦截新增的完全重复索引

基线 `c0db44f7` 的整库和定向建表预览可生成两个同定义索引。已有表用另一个索引名提交原定义时，也会生成追加语句。Web 索引工作台和 MCP 可保存同类重复配置。

原写入入口在同一项目锁下检查最终启用的普通索引。两索引的唯一性、有序字段和逐字段升降序相同即判为重复，字段名按 MySQL 的列名规则比较，省略方向按升序处理。失败时返回两个索引名，批次写入前结束。已有重复项可保留、停用或修复，工作台继续保留基础索引。

整库和定向建表预览共用检查。对已有表，新增索引同反查出的完整 BTREE 索引及本次待新增项比较。同名且定义相符的已有索引仍为零差异。前缀、函数及不可见索引继续按各自物理属性处理，读取既有结构时保留原信息。物理索引清理由独立结构变更处理。 [MySQL CREATE INDEX](https://dev.mysql.com/doc/refman/8.4/en/create-index.html)

数据层 149 项、索引元数据 70 项及 API 5 项通过。API 回归包含平台和示例随包模型的空库预览。10 项实库条件跳过，API 与 CLI 严格构建均为零警告、零错误。正式浏览器与 MySQL 验收留到后续阶段。

## A56 已有表的索引键长预检

整库同步和定向结构预览在已有表追加普通全列索引或扩宽已有索引字段时，按变更后的列定义预检索引键长。字符列使用各自字符集的最大字节数，同批新增列使用表默认字符集；二进制列和支持的定长类型分别按声明长度与存储字节计入。按反查到的 InnoDB 页大小计算总键长，`COMPACT` 和 `REDUNDANT` 同时检查单列上限。超限时指出表和索引，单列超限也会指出字段。 [MySQL InnoDB 键长限制](https://dev.mysql.com/doc/refman/8.4/en/innodb-limits.html) · [MySQL 字符集元数据](https://dev.mysql.com/doc/refman/8.4/en/information-schema-character-sets-table.html) · [MySQL 数据类型字节数](https://dev.mysql.com/doc/refman/8.4/en/storage-requirements.html)

公开快照和原接口格式沿用，执行前重新确认参与预检的物理属性。前缀、函数及不可见索引继续按现有结构策略读取。无法确定的物理类型只计已知下界，最终 DDL 由 MySQL 校验。新表的实例限制见 [A57](#a57-新表索引按目标实例预检)。

基线 `c327725f` 缺少新增超长索引及扩宽现有索引字段的拦截。修复后 219 项数据层定向回归通过，覆盖整库和定向扩宽、物理列与表默认字符集、8 KiB 页和旧行格式、布局漂移后执行前拒绝；5 项 API 回归通过，包含平台和示例随包预览。两组均无跳过，API、CLI 严格构建均为零警告、零错误。正式 MySQL 和浏览器验收留到后续阶段。

## A57 新表索引按目标实例预检

整库同步和单表建表预览遇到缺表时，通过目标连接读取实例的 InnoDB 页大小和默认行格式。按新表声明的 `utf8mb4` 核算索引键长，支持 4 KiB、8 KiB 页的较低总键长上限，以及旧行格式的单列上限。确认执行前重新读取实例配置，预览后配置变化时要求重新预览。平台自举和 Web／MCP 结构预览复用该行为。离线结构编译仍使用通用上限。 [MySQL InnoDB 键长限制](https://dev.mysql.com/doc/refman/8.4/en/innodb-limits.html) · [MySQL 默认行格式](https://dev.mysql.com/doc/refman/8.4/en/innodb-parameters.html#sysvar_innodb_default_row_format)

`cd4d4597` 基线中，三个超限场景仍生成建表 SQL，默认行格式变化后执行入口仍尝试下发 DDL。修复后 225 项数据层定向回归、5 项 API 回归通过，均无跳过。API、CLI 严格构建均为零警告、零错误。实库复验属于后续验收阶段。
