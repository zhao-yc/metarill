# 现有 YZP 数据库接管

2026-12-07 确认正式启用时继续使用现有 YZP 数据库。备份恢复到隔离库用于演练，正式启用仍连接原库。开源包的全新安装继续使用独立的首次安装流程。

## 原设备 Token

原设备页的「生成或重置 Token」和「停用 Token」接到 C# 的中央按钮执行入口，并保留原设备路由。设备所属账号才能操作，重置一次返回新 Token，停用清空原凭据，轮换前的凭据立即失效。`yz_manager_devices.token` 继续存储与 Java 兼容的 BCrypt 哈希。现有 `yzpmcp_` 格式的设备凭据可用于平台 MCP 的 Bearer 或旧 URL 查询参数方式，使用范围按设备绑定、账号当前访问权和项目权限核对。[原设备入口](../backend/src/Metarill.Api/Controllers/LegacyDeviceTokenController.cs)｜[验收用例](../backend/tests/Metarill.Api.Tests/LegacyDeviceTokenAcceptanceTests.cs)

已使用 Java Spring Security 生成的合成哈希，在隔离 MySQL 验证旧 Token 登录 MCP、项目隔离、所属账号限制、原按钮轮换及停用。本轮 MCP 验证范围为仍具 Metarill 平台管理权限、且设备已绑定目标项目的账号。接管演练时逐项核对旧账号与设备绑定能否落入该范围。旧 URL 查询参数兼容时，上线代理需避免在访问日志中记录查询串凭据。设备 MCP Token 与现有 OAuth 和本地生成助手授权分别核对，Java 原助手的 WebSocket 协议单独验证。

## 存量密码验证

平台接管已启用的 YZP 库时，可在服务端配置 `Metarill:Authentication:AllowLegacyYzpPasswords`，环境变量形式为 `Metarill__Authentication__AllowLegacyYzpPasswords=true`。开源包和常规新安装的缺省值为关闭。开启后，原登录和改密入口识别有盐的 YZP 当前密码摘要。YZP 的 `old_password` 字段不参与验证。

登录成功只写原登录审计及新 Web 会话，旧密码摘要和盐保持原样。主动改密会写入 PBKDF2 并清除旧凭据。接管升级应先扩充 `yz_manager.password` 至随包模型的 255 字符长度。保留的旧密码可由 Java 回读。

2026-12-08 核对 YZP V8 `b5c4182b` 的 `YzManagerControllerSys`，当前 Java 登录与改密只读取带盐 MD5，直接切回该 Java 版本后，Metarill 已改密账号的 PBKDF2 摘要不能通过原密码验证。Metarill `b38ccaad` 的 6 项原登录、改密与会话离线回归通过，覆盖登录保留旧摘要、改密清除旧摘要和盐、旧密码拒绝及新密码登录。正式接管仍需演练账号恢复，并验证改密前和改密后两类账号。

## 菜单与角色授权的离线转换

使用 [接管预检工具](../tools/metadata/plan-yzp-cutover.mjs)读取一份 YZP V8 单项目 JSON 快照，输出菜单树、配置表和页面的后台归属，以及按角色合并的菜单／页面／按钮授权。旧菜单标识、三级父链、排序、图标和绑定页面的原路由参数保留。配置表使用自身的旧一级目录确定后台，原目录为空的表保留空归属。未分配目录的自定义页面单列标识，供核对归属。

```powershell
metarill cutover data-capture --settings .local/yzp-readonly.settings.json --server-uuid $yzpServerUuid --source-policy .local/yzp-source-policy.json > .local/yzp-cutover-snapshot.json
node tools/metadata/plan-yzp-cutover.mjs .local/yzp-cutover-snapshot.json
```

连接配置与[结构预检](#旧库结构预检)共用。设置 `$yzpServerUuid` 为已核验的旧库实例 UUID，另在私有的 `yzp-source-policy.json` 中写明实际项目 ID、授权模式及三项显式布尔值。下面的数值和开关仅为文件格式示例。

```json
{
  "yzProjectId": "9007199254740993",
  "permissionMode": "RESOURCE",
  "permissionFlags": {
    "supplementalEnabled": true,
    "childPageGrantsEnabled": false,
    "registeredMenuUsesPagePermission": false
  }
}
```

采集核对 MySQL 实例和库名，在同一只读可重复读事务中读取固定 InnoDB 表的有效行。菜单、页面和按钮按项目及父级找回旧版缺少项目 ID 的记录，角色授权按所属后台和有效角色筛选。输入仅包含转换所需的字段。标识以字符串保留 BIGINT 精度，菜单及页面沿用 YZP 的 camelCase 字段，`permissionValues` 保留库中原 JSON 字符串。请将导出物保留在本机私有目录。自行提供的快照也可使用；其中 `deleteNo` 非空的行不参加转换。

原按钮表缺少 `config_custom_page_id` 时，采集按原项目和标准页归属读取，快照中的 `configCustomPageId` 为 NULL。已有该列时照常读取实际值，并按自定义页补齐按钮。只有明确缺列才启用兼容读取，权限及连接错误仍使采集停止。目标数据预览与写入要求结构计划已补齐该列。

| 快照字段 | 来源与约束 |
| --- | --- |
| `schemaVersion`、`yzProjectId`、`permissionMode` | 版本 `1`、唯一项目 ID、原宿主已启用的 `RESOURCE` 模式。 |
| `permissionFlags` | 三项布尔值。`supplementalEnabled` 对应 `yzp.permission.page-grants-enabled`，`childPageGrantsEnabled` 对应 `yzp.permission.child-page-grants-enabled`。`registeredMenuUsesPagePermission` 按实际部署的 Java 源码确认：旧版标准菜单独立授权为 `false`，新版已登记入口随页面查看权显示为 `true`。 |
| `configFirstMenus`、`configSecondMenus`、`configTables`、`configPages`、`configCustomPages`、`configButtons`、`configChildren`、`yzAdminTypes` | 同项目的对应配置表行。自定义页使用 `config_custom_page` 的归属字段，项目生成配置中的 `menuCustomPages` 摘要可能缺少一级目录。 |
| `yzRoles`、`yzRolePermissions`、`yzRolePageGrants` | 对应项目后台的角色、`yz_role_permission` 行及 `yz_role_page_grant` 补充文档。查实没有记录的表提供空数组。 |

独立菜单模式保留有效的原入口勾选。随页面权限显示的源版本按旧查看规则为原入口补齐导航授权，保持同页多入口。页面动作与按钮按原有效资源转换，旧数组授权仅记录行 ID，避免把 V8 已忽略的权限恢复。子页缺少有效父子关系、请求了未开放动作、跨后台引用、双目标、旧地址与页面不一致等情形会停止预检。

旧宿主启用显式子页授权时，转换结果在 `roleGrants[].pageGrantDocuments` 中保留该角色对应页面的规则。将该对象序列化到同一角色、同一标准页的 `yz_role_permission.permission_values`，覆盖该页的普通动作数组。显式空数组继续阻断该角色从父页、选择来源继承；其他明确授权的角色仍按自身数据范围生效。通过旧补充授权直接获得的标准页动作，也用此文档保留其中可以作为真实父页继承来源的动作。原工作台继续收发原动作数组，保存时从已存在的授权行保留覆盖和来源语义。

工具只读本机文件，输出 `sourceSha256` 和 `readyForApply: false`。相同快照重复生成相同结果。目标库现状及实际发布目录通过下一节的命令核对。预检材料保留在本机私有目录。

2026-12-07 离线验证。以原 YZP 提交 `66ce0752` 的已生成项目配置回放菜单结构，自定义页面中的已链接记录用原入口目录补齐归属，输出 30 个菜单、29 个表归属与 47 个页面归属，另列 4 个未分配目录的自定义页。该份源码快照没有实库角色授权文档。角色转换使用合成 V8 文档验证两种导航规则、角色隔离、继承查询、显式允许和空撤权。28 项接管转换测试通过。现有 52 项元数据回归和四个派生目录已在菜单转换引入时核对，平台发布快照两轮逐字一致。

## 旧库结构预检

使用已有的 Metarill CLI 采集固定范围的 MySQL 表结构。通过私有 JSON 中的 `Metarill.Database` 提供只读账号及 `ExpectedDatabase`，命令额外要求目标 MySQL 的服务器 UUID。在同一连接核对实际库名及实例，再按固定的 24 张表采集结构和生成摘要。清单包括双表菜单、页面及角色引用、账号和设备绑定、文件库及待补的基础表。尚未安装的表留给后续结构预览。该命令可在原库仍由 Java 宿主使用时独立运行，只读取数据库结构。通用反查仍接受至多 16 个表名。

```powershell
metarill cutover schema-capture --settings .local/yzp-readonly.settings.json --server-uuid $yzpServerUuid > .local/yzp-cutover-schema.json
metarill cutover schema-preview --snapshot .local/yzp-cutover-schema.json --source-root .
```

预检用元数据编译当前发布结构，输出待建的 `config_menu`、`sys_session`、`sys_agent_grant`、`sys_agent_task`，以及缺失的六个后台和授权引用列。自定义页表缺少查询开关或一级菜单列时，分别新增 `is_query` 或可空有符号 BIGINT 的 `config_first_menu_id`。可识别的旧 VARCHAR 一级菜单列列为改型，存量值由目标库预览核验。旧 `yz_manager.password` 短于 255 字符时清单列出扩宽，已达标或更宽则保留原长度。已有基础表或归属列存在不兼容的结构差异时停止。离线输出包含旧物理快照及发布模型的摘要，`readyForApply` 为 `false`。

结构计划也补齐下列七个元数据列，已兼容的列保持原有定义。

| 表 | 缺失时新增 |
| --- | --- |
| `config_table` | `scope_kind` |
| `config_column` | `logical_type`、`precision`、`scale`、`is_empty_string_default` |
| `config_page_column` | `yz_project_id` |
| `config_index` | `is_unique` |

旧库缺少 `logical_type` 时新增可空列，旧记录留空。小数精度与位数、页面字段项目和索引唯一性一同由下节接管事务回填。原库没有显式空串默认值标志，因此新增 `is_empty_string_default` 用 `0` 延续旧行为。字段类型和归属补齐前，切换 C# 模板版本会被拦截。

### 目标库结构计划与执行

`schema-prepare` 在已核验的目标库生成实际 DDL 和 `confirmation`。确认摘要绑定服务器、库名、当前结构、发布模型、DDL 及相关物理布局。完成备份并停止旧应用写入后，`schema-apply` 重新编译现场计划，取得结构锁并再次核对后执行。

```powershell
$schema = @('--settings', '.local/yzp-target.settings.json', '--server-uuid', $yzpServerUuid, '--source-root', '.')
metarill cutover schema-prepare @schema > .local/yzp-schema-review.json
$review = Get-Content .local/yzp-schema-review.json -Raw | ConvertFrom-Json
metarill cutover schema-apply @schema --confirm-sha $review.confirmation
```

密码列沿用旧的可空性、默认值、字符集、排序规则和注释，扩宽也检查相关索引的键长。执行后回读受影响结构及原表定义。MySQL DDL 分条生效，失败回执的 `appliedStatements` 统计已收到成功结果的语句数。失败或回执不确定时，以现场重新预览为准，审核剩余差异后继续。全部完成后预览应显示零变更。

#### 审计姓名列扩宽

核对原 YZP V8 `66ce0752` 的建表源与 Metarill 当前发布模型。原配置表中存在 `varchar(45)` 和 `varchar(50)` 的审计姓名列，当前发布模型有 `varchar(100)` 定义。文件库、文件夹和文件引用表中也有旧 `varchar(50)` 审计姓名列，当前模型要求 `varchar(255)`。

结构预览按表匹配已发布的 `insert_manager_real_name`、`update_manager_real_name`、`insert_user_name` 和 `update_user_name`，只扩大已存在且容量不足的 VARCHAR 列。扩列保留原可空性、默认值、字符集、排序规则和注释，先按同表扩宽后的全部列检查原索引键长，再在执行后回读原列和索引。离线回归覆盖较宽旧列、同表多列扩宽、复合索引超限和重复预览零差异。旧库接管与实际 DDL 验收仍按 A58 追踪。

2026-12-08，141 项数据层及 135 项接管元数据和 CLI 回归通过。固定清单采集同时验证了未绑定实例、错误实例和通用反查超限时的拒绝结果。

#### 配置条件和脚本文本扩容

原 YZP V8 `66ce0752` 建表脚本的 `config_page.where_sql` 与 `config_table` 的 `after_import_sql`、`after_save_sql`、`before_delete_sql`、`document_ready`、`group_by`、`oracle_sql`、`order_by`、`sql`、`sql_grid`、`sql_more`、`where_sql` 使用 `TEXT`。当前发布模型为这 12 列声明 `LONGTEXT`。旧库接管预览按实际类型扩大这些列的可用容量。已经达到发布容量的列无需执行 DDL。

扩容保留列的可空性、原默认值、字符集、排序规则、注释和已有索引。离线复现中旧计划漏掉 12 项扩容，修复后的计划生成全部 12 项。模拟第二项扩容失败后，重新预览只列出尚未执行的语句，续跑后再次预览为零。旧 `config_button.sql` 在回归中保留 `TEXT`。实际存量库执行仍按 A58 跟踪。

2026-12-08，145 项数据层与 136 项接管元数据和 CLI 回归通过。随包模型核对了 `config_page.where_sql` 的目标容量，源结构缺少生成服务读取的列时，预览会报告具体表和列。

#### 配置选项字符列扩宽

原 YZP V8 `66ce0752` 的 `config_column.align`、`column_length`、`match_type`，以及 `config_page.export_method`、`config_page_column.match_type` 为 `varchar(10)`，`config_column.column_type` 为 `varchar(20)`。接管预览按随包模型将容量不足的列扩至 `varchar(50)`，保留旧值、默认值、字符集、排序规则、注释和索引。

当同一索引包含原 `is_copy` 等先行改型的字段时，扩宽预览会使用此前改型完成后的类型及字符集核对整组索引。离线夹具复现两种修改分别可以执行、组合后需要 800 字节的复合索引。在上限为 768 字节的结构中，预览明确指出索引并停止。正式旧库的页大小和索引结构仍在接管演练中按现场核对。

2026-12-08，逐列核对原建表源和正式发布模型，147 项数据层与 136 项接管元数据和 CLI 回归通过。

#### 审计时间列精度

原 YZP V8 `66ce0752` 的建表源中，九张配置相关表和三张文件表使用秒级 `insert_time`、`update_time` 和 `delete_no`，共 36 列。当前发布模型对应列使用 `DATETIME(6)`。接管预览按实际精度提高这组已存在的列，归一原 `CURRENT_TIMESTAMP` 默认值的精度，保留空值、旧时间及其它物理列属性。未知表达式和自动更新列仍需核对原声明。列定义内的精度匹配规则见 [MySQL 8.4 手册](https://dev.mysql.com/doc/refman/8.4/en/timestamp-initialization.html)。

原子页排序改型以 `delete_no IS NULL` 判断活动记录，既适用旧秒级列，也适用已经提高精度的 DATETIME。离线复现覆盖秒级、三位小数秒、已有六位精度及原默认值，验证同次排序改型和时间列升级后预览为零差异。真实库 DDL、历史值和业务写入仍按 A58 验收。

2026-12-08，149 项数据层与 136 项接管元数据和 CLI 回归通过。

#### 原配置文本列的发布容量

原 YZP V8 `66ce0752` 的数据库为按钮确认文案和页面提示保留 100 字符，为联接字段完整路径保留 200 字符，为页面字段说明和开发备注各保留 500 字符。Metarill 早期发布模型对五列均使用 `varchar(50)`，联接字段工作台写入有效的较长「关系名.字段名」时可能被数据库拒绝。

平台元数据恢复这五列的原容量，旧 YZP 库已达标的列直接保留。接管结构预览也识别早期 Metarill 的短列，按现场长度生成扩宽计划。原平台页面继续使用原校验和输入上限。平台重新生成并运行原前端同步后，原前端与生成的页面内容逐字相同。真实旧库 DDL 和业务写入仍按 A58 验收。

2026-12-08，82 项元数据重建与派生测试、186 项后端接管与联接规则回归通过。四个派生目录与发布源一致，两轮平台生成目录的 328 份文件摘要相同。

#### 原按钮脚本和可见规则存储

原 YZP V8 `66ce0752` 的 `config_button.sql` 和 `visible_rule_json` 使用 `TEXT`。平台发布模型恢复这两个声明，原按钮编辑器的输入和校验规则沿用原界面。旧 YZP 库中符合容量的列直接保留。较早 Metarill 使用 `varchar(500)` 和 `varchar(2000)`，可在结构预览中按原字符集扩大到 `TEXT`。

跨类型扩容要求目标能够容纳原列的最大字节数，并核对原列及目标无非空默认值、原列没有索引或未解析的表达式索引依赖。生成的 DDL 保留原可空性、字符集、排序规则和注释。旧 `DEFAULT NULL` 与可空 `TEXT` 的隐式默认值按同一语义核验。真实旧库执行与长文本写入留待 A58 演练。[MySQL 默认值规则](https://dev.mysql.com/doc/refman/8.4/en/data-type-defaults.html)

2026-12-08，211 项数据层、186 项元数据与联接规则、82 项重建及派生测试通过。平台生成目录两轮 328 份文件逐字一致，管理端和生成页面与修复前完全一致。

#### 原标准页面的空动作开关

原 YZP V8 仅在 `is_new`、`is_update` 或 `is_delete` 值为 `1` 时登记相应动作。接管快照中的显式 `NULL` 按关闭理解。若已发布的目标标准页面把该动作开启，发布预检列出页面和动作，待目标目录对齐后才能写入。

接管事务把原快照明确记录为 `NULL` 的上述列写为 `0`，既有非空值继续沿用。重新核对快照时只对这次计划内的 `NULL` 与 `0` 视为同一关闭状态，回读则要求实际写入为 `0`。普通运行时读取数据库时同样把空的新增和删除开关视为关闭，已有 Metarill 页面仍可沿用保存别名。实际旧库和原角色验收留待 A58 演练。

2026-12-08，149 项后端接管、物理解码和现有页面规则回归，以及 28 项菜单转换回归通过。覆盖发布目录开关不一致、原快照与回读等价、实际开启值漂移拒绝和重复预览零变更。

#### 自定义页面目录 ID 改型

现场预览按主键读取旧 `config_custom_page.config_first_menu_id`，给出总行数、NULL 数、空串数、有效 ID 数和原值及预期值摘要。只在存在精确空字符串时生成清理语句，将这些值置为 NULL。支持原生正整数的完整十进制表示，发现空白文本、前导零、小数、零、负数或越界值时停止。已有目录 ID、普通索引、注释和其它列继续保留。字符串列的字符集和排序规则随数字改型移除。

执行取得结构锁后，再取当前表的写锁并复核结构、值摘要和清理范围。清理空串的账号需要该表的触发器可见权限，存在触发器、生成列副作用或目录外键依赖时需先核对。原自动更新时间列在清理时保持原值。先验证空串清理并提交，再执行改列。MySQL 改列可能释放显式表锁，执行器重新取锁后比对每个主键的目录值摘要。改列失败时，已确认提交的空串清理仍会计入回执，重新预览可继续从剩余改型执行。正式操作仍需停止旧应用写入并提前备份。[MySQL 表锁规则](https://dev.mysql.com/doc/refman/8.4/en/lock-tables.html)

2026-12-08 离线回归。旧库夹具的 18 条结构操作覆盖新元数据列和基础设施。模拟连接验证同结构重新预览、错误确认、实例与结构漂移、扩宽保留原列属性、部分 DDL 执行后重跑及审核范围外的结构变化。实际扩列和存量回填继续跟踪。

#### 设备与项目绑定 ID 改型

结构预览按实际物理类型核对下列四个引用。已符合可空有符号 BIGINT 的列保留。旧 VARCHAR 仅接受 NULL、可无损转换的正整数或精确空串。旧快照需要重新采集，包含两张设备表。

| 表 | 关联列 |
| --- | --- |
| `yz_manager_devices` | `yz_manager_id` |
| `yz_manager_devices_project` | `yz_manager_id`、`yz_manager_devices_id`、`yz_project_id` |

`schema-prepare` 的 `deviceReferenceIds` 为需要改型的列记录原值与预期值摘要。执行按表加锁复核，空串置 NULL 后保留完整 ID、原注释和普通索引。已有外键依赖、残缺结构和无法保留的旧值须先审查。Token、设备及项目的主键、路径和其它列均保留。单列改型失败后，重新预览将以已提交的空串清理及已完成列为基础续跑。当前已用离线夹具验证，实际旧库迁移及原 Token 登录纳入接管演练。

#### 子页排序号改型

原 YZP V8 的 `config_child.sort_no` 是 `varchar(50)`，Metarill 发布模型使用有符号 `INT`。旧结构快照缺少 `config_child` 时，需用包含该表的新版本命令重新采集。可空有符号 `INT` 已存在时仅核对结构。

现场预览在 `childSortOrder` 中汇总原值、预期值以及各父页面活动子页的顺序摘要。仅接受规范的有符号 INT 文本、NULL 和精确空串。精确空串可转为 NULL，前提是每个父页面下的可见顺序保持一致。比如同一父页中旧文本 `10` 排在 `2` 前面，整数改型会反转两项，预览因此停止。任何越界、非整数、非规范文本或无法保留的默认值也停止。YZP V8 `66ce0752` 配置快照的 24 条排序号均为规范整数，17 个父页面分别对照两种顺序一致。

执行在原表写锁内重新核对摘要和清理条件，沿用空串清理及严格改型步骤，保留原注释、可保留的整数默认值和原索引。改列后重新取锁并核对值及活动父级顺序。旧列原有索引或其它约束无法保持时先核对结构。结构升级完成后再执行旧元数据回填，由实际 INT 读值证明发布逻辑类型 `int32`。2026-12-08 在 Release 严格编译下，36 项结构执行和 96 项接管元数据测试全部通过。目标实库接管留待演练。

#### 按钮类型与自定义页归属

原 YZP V8 的 `config_button.type` 是可空 `varchar(50)`，Metarill 发布模型使用可空有符号 `INT`。旧结构快照缺少 `config_button` 时，使用当前 CLI 重新采集。旧表缺少 `config_custom_page_id` 时新增可空有符号 `BIGINT`。已存在的兼容归属列及其值保持原样。

现场预览在 `buttonType` 中汇总行数、空值、空串、整数及按主键核对的原值与预期值摘要。只将精确空串转为 NULL，保留规范整数、原注释、兼容的默认值及普通索引。无法无损转换的文本、超出 INT 范围的值或预览后发生的原值漂移会阻止执行。改型过程在严格会话下执行并回读核对。按钮动作及存量页面引用沿用原记录。

按只读采集、结构预览与执行、数据预览与执行的顺序接管。原库没有自定义页归属时，结构阶段新增空列仍与原按钮快照一致。旧确认摘要需按当前 CLI 重新预览。2026-12-08 的严格 Release 编译通过，40 项结构执行和 98 项接管元数据专项离线通过。实际库改型及原按钮操作留待接管演练。

#### 复制与控件宽度

原 YZP V8 建表脚本将 `config_column.is_copy` 和 `config_column.control_width` 定义为可空有符号 `INT`，原 Java 实体和 Metarill 发布元数据均按文本使用这两个字段。接管先将旧物理列改为可空 `varchar(50)`，再根据现场物理类型回填 `logical_type=string`。已是发布结构的列会保留原有的值和默认值。

结构预览的 `columnOptionText` 按列记录行数、空值、整数及按主键计算的摘要。改型保留 NULL、十进制值、常量默认值及注释，并检查受影响索引的键长。执行前在锁内重核，改型后回读原值。无需更新字段控件声明或改写行数据。使用当前 CLI 重新预览取得确认摘要，再执行结构和数据阶段。

2026-12-08 严格 Release 编译下 46 项结构执行及 125 项接管定向回归通过。覆盖两个原物理声明、默认值、INT 边界、NULL、原值漂移及已迁移文本配置的重复预览。实际库改型留待接管演练。

#### 平台配置关联 ID

按原 YZP V8 `66ce0752` 建表脚本、A19 历史库结构记录及 Metarill 发布模型，接管计划检查七张表的 20 个关联列。A19 涉及的六列已合入同一条接管链，仍是旧文本类型时按表锁和数据摘要流程改型。

| 表 | 改为有符号 BIGINT 的关联列 |
| --- | --- |
| `config_page` | `config_table_id`、`parent_config_table_id`、`parent_config_page_id`、`yz_project_id` |
| `config_child` | `child_config_page_id` |
| `config_column` | `config_table_id`、`yz_project_id`、`link_config_table_id`、`link_config_page_id` |
| `config_page_column` | `config_column_id`、`config_page_id`、`link_config_table_id`、`link_config_page_id`、`combine_super_column_id` |
| `config_index` | `config_table_id`、`yz_project_id`，均必填 |
| `config_index_column` | `config_index_id`、`config_column_id`、`yz_project_id`，索引及项目 ID 必填 |
| `yz_admin_type` | `yz_project_id` |

先前 14 列的原快照逐值核对有 1,746 个有效 ID 和 460 个空值。A19 六列的历史开发库统计见[开发库六列改型](testing/platform-schema-readonly-audit.md#2026-12-07-a19-开发库六列改型)。现场以 `platformReferenceIds` 的核验结果为准。可空列仅将精确空串置为 NULL。必填列保留 `NOT NULL`，发现 NULL、空串、非规范整数或越界时停止。已兼容的物理列无需改型。缺少后台类型的 `insert_user_name`、`update_user_name` 时，补为发布模型的可空 `varchar(100)`，历史行留空。

重新采集结构以包含 `config_index_column`、`yz_admin_type`，并按当前 CLI 重新预览确认。数据采集中的项目和父级 ID 按完整十进制字节比较，使文本和数值列混用时保持雪花 ID 精度。结构执行前后，用相同规则投影允许清理的旧空串。旧数据快照应使用当前 CLI 重新采集。 [MySQL 类型比较规则](https://dev.mysql.com/doc/refman/8.4/en/type-conversion.html)

2026-12-08 严格 Release 编译通过，42 项结构执行和 100 项接管元数据专项离线通过。覆盖 14 列调度、必填列拒绝空串、完整长 ID 回读、两列审计补缺和重复预览零变化。实际接管及普通角色操作留待演练。

合入 A19 六列后，严格 Release 编译下的 46 项结构执行和 126 项接管定向回归通过。以发布模型核对六列从 `varchar(50)` 无损改为可空 BIGINT，以及当前 BIGINT 结构重复预览无改动。子页 ID 和排序号同时改型时，分别核对 ID、原值和父页内顺序。目标库执行留待接管演练。

#### 账号与角色项目归属

原 YZP V8 的账号和角色通过 `yz_admin_type_id` 归属后台，授权通过 `yz_role_id` 归属角色。旧结构中 `yz_manager`、`yz_role`、`yz_role_permission` 可能缺少 C# 发布模型的 `yz_project_id`。预览补齐可空 BIGINT 列。原账号表缺少的个人主题色和两列钉钉标识按发布模型补齐，保留已有值。使用当前 CLI 重新采集包含 `yz_role` 的结构快照，重新生成结构确认摘要。

数据预览通过当前活动后台确定本项目账号和角色的归属，在 `changes.realmProjectBackfills` 中列出空项目列的写入计划。已有匹配的归属直接保留，异值停止预览。执行前复核记录及所属后台，在同一事务回填并核对账号、角色和项目 ID。保留原后台、密码、角色成员关系和业务更新时间。旧授权记录保留原值，新转换授权填写当前项目 ID。重新生成数据预览摘要后执行。

2026-12-08 严格 Release 编译通过，43 项结构和 106 项接管元数据专项离线通过。验证缺列与密码列合并计划、旧值漂移拒绝、写入失败回滚、归属回读不符拒绝提交及重复预览零变化。原库登录和权限回放留待接管演练。

#### 原文件库目录与引用

原 YZP V8 的附件记录、目录和业务引用位于 `yz_file_library`、`yz_file_library_folder` 和 `yz_file_ref`。结构接管对缺失表使用发布模型建表，对已有旧表仅新增缺失的 C# 字段。用于承接历史数据的新增列先允许 NULL，原字段、原主键、原索引和对象定位继续保留。重新采集包含三张文件表的结构快照，再生成当前版本确认摘要。

数据预览在 `changes.fileRelationBackfills` 列出当前项目未删除目录及引用的待补字段。

| 行 | 旧字段 | C# 字段 |
| --- | --- | --- |
| 文件夹 | `owner_yz_manager_id`、`parent_id` | `owner_id`、`parent_folder_id` |
| 文件引用 | `source_config_page_id`、`source_record_id`、`source_column_name` | `page_id`、`record_id`、`field_name` |

保留 `file_id`、目录和引用 ID、项目归属、原字段和更新时间。已有 C# 写入记录沿用现有值。发现来源缺失、已有改绑或回读异常时停止当前事务。旧引用仍须通过 C# 的现有页面权限和原业务记录附件值核验。

2026-12-08 严格 Release 编译通过，44 项结构执行和 111 项接管元数据专项离线通过。覆盖已有表补列、空库建表、精确长 ID、重复预览零变化、来源漂移及回读缺失拒绝提交。

#### 原附件正文接管

结构补列后，`files-preview` 只读取项目里已完成的旧 `READY` 文件。旧本地文件按原 `public` 或 `protected` 分区及项目对象键读取。旧 S3 和阿里云 OSS 对象使用私有导出副本，逐项验证原定位和实际字节。接管先落到 C# 宿主已有的本地文件根目录，后续上传可继续使用宿主配置的默认存储方式。

在同一私有配置中使用已核对的 `Metarill.Database` 和绝对路径 `Metarill.Files.RootDirectory`。平台项目使用该根，平台宿主管理的业务项目使用 `projects/<项目ID>` 子目录。独立宿主使用 `Metarill.CutoverFiles.TargetRoot` 指定实际文件根。按旧供应商配置 `Metarill.CutoverFiles.LegacyLocalRoot` 或 `Metarill.CutoverFiles.ExportRoot`，源和目标目录须各自独立。本地根目录为原 `public` 与 `protected` 的共同上级。

云端导出按原文件 ID 将实际对象放为 `<文件ID>.blob`。旁边保存同名 `.json`，字段为 `provider`、`objectKey`、`locatorSha256`、`sha256`。供应商为 `s3` 或 `aliyun-oss`，定位摘要是数据库中原 `storage_locator_json` UTF-8 字节的 SHA-256，正文摘要由从原桶导出的文件计算。对照旧表的活跃项目、`provider_code`、`object_key`、`storage_locator_json` 和 `size_bytes` 确定对象；导出材料与凭据留在私有目录。

```powershell
$filesCutover = @('--settings', '.local/yzp-target.settings.json', '--server-uuid', $yzpServerUuid, '--project-id', $projectId)
metarill cutover files-preview @filesCutover
metarill cutover files-apply @filesCutover --confirm-sha $fileReviewSha256
```

审核摘要绑定数据库、项目、目标文件根、原行以及逐个对象的尺寸和 SHA-256。确认后再次读取源字节，复用相同的目标键且拒绝覆盖不同内容。对象核验完成后，文件元数据及状态在同一数据库事务切换，保留文件 ID、项目、目录、访问模式、原定位、引用及业务更新时间。响应类型按原对象扩展名安全映射。草稿和已删除记录保留原状态。数据库操作失败或提交状态不明时，已核验对象保留在私有根目录，重试按同键和摘要复用。

原 V8 文件名中的冒号、问号等显示标点原样接管。显示名作为元数据保存，源路径按原对象键或导出凭据确定，目标键按数据库、项目和文件 ID 确定。含路径分隔符、控制字符或其他无效名称时，错误会指出文件 ID。新上传继续使用现有文件名规则。

原 V8 分步上传可用满 `original_name` 的 500 个字符。随包模型将 C# `yz_file_library.name` 声明为 `VARCHAR(500)`，新补别名使用该容量，已有较短别名由结构预览提出扩宽并保留原列属性。待接管的旧文件存在时，正文预览检查目标列容量。旧显示名按 MySQL 字符数计算，补充字符计为一个字符，超出旧列上限的记录按原文件 ID 报错。

已完成的旧对象可能超过 100 MiB，例如原 S3／OSS 字段允许的直传文件。正文接管按旧库记录的实际字节数和审核摘要流式校验。从同一目标根的临时文件无覆盖地落盘，同键对象只有字节一致时才复用。命令仍受现有时限约束，新上传继续执行各自的大小限制。

顺序为结构补齐、正文接管、目录和引用回填及模板切换。切换模板前仍存在旧 `READY` 文件时，数据预览会提示先完成正文接管。对已接管的活动旧文件，数据预览和提交前回读按同一配置打开应用目标目录中的对象并核对长度。审核摘要包含目标目录摘要及已接管文件清单摘要。清单使用正文接管时存下的 SHA-256，模板切换只重新打开文件和校验长度。项目没有待核对的旧文件时，数据切换可以沿用仅数据库的配置。切换宿主前用实际项目验证原文件 ID 的公开和受保护下载，以及旧公开链接所用的服务地址。回退演练须恢复备份中的原文件记录状态，原对象可继续从原存储读取。

2026-12-08 严格 Release 编译及 123 项离线回归通过。合成文件覆盖原本地两个分区、S3／OSS 导出凭据、实际字节、同键重试、变更拒绝、C# 对象读取及平台和独立应用的目标目录。真实云端导出、旧库写入和原页面附件下载留待演练。

#### 原公开附件地址

原 YZP V8 `66ce0752` 的默认公开入口为 `/api/files/public/<原对象键>`。C# 平台和生成宿主恢复该 GET／HEAD 路由，复用现有文件流的单段 Range、ETag、最后修改时间和安全响应头。原 URL 中保存的对象键用来查询已接管的真实文件记录。查询同时核对发布项目、PUBLIC、完成状态、原供应商定位和正文摘要。同键私有记录、墓碑、未完成记录或不一致定位均返回空正文 404。网关须将原路径转发到 C# API。直接指向旧对象存储或 CDN 的地址继续由原域名提供。

平台运行时与接管工具使用相同的 `Metarill.Files.RootDirectory`。缺省仍使用平台目录下的 `.local/files`，发布业务项目使用该根下的项目子目录。自定义根目录需与运行宿主可见的实际文件目录一致。

现有生成应用通过同步运行时和重新构建取得原公开入口。实际接管时需核对网关到 C# API 的原地址转发，以及从旧本地或云端接管的公开和受保护附件。

2026-12-08，严格 Release 下 7 项对象键和本地文件读取、26 项文件流 HTTP、123 项接管与项目隔离回归通过，独立完整包构建及其 HTTP 探针 1 项通过。旧地址在回环 Kestrel 验证了 GET、HEAD、Range、单次解码及空正文 404。实际部署网关和旧库下载继续按接管演练跟踪。

## 发布目录离线核对

将原快照、转换计划和准备部署的发布元数据一并交给 CLI。检查会在本机输出三份文件的摘要，以及受菜单或角色引用的后台、菜单、页面和按钮的差异标识。菜单报告包含原父节点及目标 ID，标准页和按钮报告包含原绑定 ID。输出只含标识、摘要和差异原因，原配置和授权正文留在私有文件中。

```powershell
node tools/metadata/plan-yzp-cutover.mjs .local/yzp-cutover-snapshot.json > .local/yzp-cutover-plan.json
metarill cutover publication-check --snapshot .local/yzp-cutover-snapshot.json --plan .local/yzp-cutover-plan.json --published .local/yzp-published-metadata.json
```

发布目录对齐时返回退出码 `0`。目录存在差异时返回 `3`，逐项区分未发布、绑定不一致、标准页对应的物理表或列表／详情入口改变、自定义页路径改变。快照、转换或后续授权校验失败时返回 CLI 错误。数据预览与数据写入都会先执行相同校验，目录异常时在读取数据库连接配置前停止。离线核对通过后，仍须执行目标库预览和普通角色回放。

2026-12-08 回放 YZP 提交 `66ce0752` 的平台配置。公开种子覆盖旧目录 30 个菜单中的 19 个。其余 11 个涉及原菜单管理、版本页、项目监控和商务模块，对应 10 个未发布的标准页。另发现原「系统维护」入口指向 `pages/main/system_maintenance`，包含配置重载和回填，当前公开种子登记为 `pages/custom/system_maintenance`。合计 22 项绑定差异，仍需逐项核对实际交付目录。使用同一旧快照构造对齐的离线夹具时，CLI 返回零差异。

同日恢复原「系统维护」主路由，沿用原页面及菜单 ID，旧地址保留参数跳转。相同快照和公开种子再次对照，已消除这项自定义页差异，剩余 11 个菜单及 10 个标准页。原 YZP 平台明确停用配置重载并以数据库为准。Metarill 平台保留这个默认值，并为生成完整包恢复原按钮和校验入口。配置变化通过发布和再生成，结构变化通过显式预览与确认。见[原系统维护主路由](relation-maintenance.md#原系统维护主路由)。

### 接管平台菜单管理入口

同项目的 C# 发布目录具备单表菜单工作台时，离线核对会验证旧「一级菜单」「二级菜单」的固定页面和路由、共同父目录及后台归属。原授权文档、转换结果、菜单和主子页关系也必须同时满足替换范围。涉及旧入口的有效角色授权、自定义路由参数或跨范围引用时，仍列为未对齐，供现场逐项处理。

原授权按采集时声明的宿主规则解释。登记页面随查看权显示时，以原页面权限判断旧标准页入口，单独残留的 `menuIds` 不参与。普通页面权限中的空数组和关闭的补充授权不阻止替换。启用显式子页规则时，空数组表达撤权，仍保留为待核对引用。转换结果遗漏有效授权时，原授权文档仍会阻止自动替换。

遇到有效授权时，`publication-check` 在 `issues` 输出 `roleId`、原资源类型和原资源 ID，原文与转换结果中的同一引用只报一次。`workbench-role-reference` 指向仍引用旧菜单、页面、按钮或显式子页规则的角色。`workbench-role-document-invalid` 指向无法核验的授权记录。授权明细只包含定位标识和原因。命令返回退出码 `3`，同一组输入无法进入数据预览或写入。

满足条件时，报告在 `workbenchReplacement` 列出两个原入口和一个替代入口。数据预览在 `changes.workbenchSeeds` 中报告缺失的工作台配置，由同一事务先安装种子，再写入原分组下的新导航。当前公开目录包含 52 条工作台种子，覆盖表、列、页面、页面字段、索引及索引字段。种子与普通初始化使用同一参数投影，已存在且一致的配置保留，旧快照复核仅排除两个新增的固定表、页标识。

目标库缺少种子写入所需的物理列时，预览列出缺失的表和列名称。已存在的异值或墓碑、重复的单表配置、发布范围外的工作台字段或索引、已启用的旧导航或已经分配后台的旧管理页均会阻止执行。接管保留旧表和原权限记录，菜单工作台继续由既有平台管理员权限保护。

2026-12-08 使用原配置无角色授权夹具回放，登记工作台替换后尚有 9 个菜单及 8 个标准页待对齐。为相同配置加入一条普通角色的原菜单授权后，仍报告 11 个菜单及 10 个标准页，替换未进入待写范围。现场需用包含实际角色的快照复核。

同日完成种子事务离线验证。覆盖已有种子跳过、预览后变化拒绝、已有异值和墓碑保留、种子写入后导航失败整体回滚和重复预览零变化。工作台所需的缺失列已纳入结构计划，旧库实际扩列及安装验证继续跟踪。

2026-12-08 修复无效历史授权导致的误阻断。严格 Release 下 133 项接管回归及 28 项原权限转换测试通过。覆盖两种导航规则、普通空授权、补充授权开关、显式子页撤权及转换结果遗漏有效授权。替换通过时不产生新角色授权，现场角色和菜单引用仍须用原库快照核对。

同日补齐阻断角色的定位明细。严格 Release 下 135 项接管回归通过，离线 CLI 实际返回两角色的全部有效引用，验证长 ID 字符串、同一角色引用去重、无效授权文档定位及原授权内容不出现在回执中。

### 复制表的菜单选择器

接管保留原复制表单、选择页及字段 ID。原选择页改为单表菜单的只读选择页，六个候选字段指向同名新列。表单的目标菜单字段指向同一选择页，清除指向旧一级菜单的页面控件覆盖值。候选继续由原弹层接口按选中项目和有效后台查询，写入动作复用原复制表入口。

发布核对在 `copyPickerBindingCount` 中报告符合条件的 9 条配置绑定。预览在 `changes.copyPickerRebindings` 中列出需要修改的行与列。执行先锁定活动字段和原配置，安装工作台后通过同一事务写入绑定并回读。额外字段、已删除的目标行、不同的原控件或回读未达到发布绑定时停止。使用同一份原快照重跑时，只还原快照投影中本次已确认的写入列，其他列继续按原快照核验。

配置字段的项目 ID 仍由下节元数据回填补齐。原应用停止写入后再执行接管，保留原快照和本次变更回执。2026-12-08 原配置回放识别 9 条重绑定，接管专项 85 项通过，实际库升级及使用者验证继续跟踪。

### 原商务客户及付款记录

保留「商务」目录、客户管理菜单及原页面标识。客户管理沿用原筛选、排序和增删改查。客户详情按原方式打开付款子页；付款列表、计数、明细和金额合计均从实际未删除的客户取父范围，校验平台项目与页面操作权限。付款合同和银行流水显示原库保存的历史名称，回款凭证仍在只读详情显示。

客户和回款记录沿用原平台共享范围，发布元数据保留固定表和字段标识。历史回款数据、旧凭证访问和普通角色操作需随目标库接管验收。

### 原商务合同、银行及关联页

2026-12-08 以 YZP V8 提交 `66ce0752` 的配置为准，恢复合同管理、回款记录、银行账户和银行流水四个原菜单。发布目录增加五张原表、三个银行索引和十一个标准页，保留项目下的合同、合同下的付款计划／发票／回款、账户下的流水和流水下的回款。标准页用原字段配置和控件生成。银行收入选择器沿用正收入条件及历史文本 ID，银行流水导入仍走原自定义页。

普通角色按原项目、后台、页面和操作授权访问。C# 子页通过实际未删除的父记录和子记录父键限定查询及写入，合同的 `yz_project_id` 继续保存业务项目关联。商务页恢复后的原快照核对剩余三个菜单及三个标准页。目标库接管、实际写入与性能仍待验收。

### 原 YZP 版本管理

保留原「YZP版本」菜单 `1696344282198331394` 和页面 `6186339797041152`。通过原列表和详情维护共享表 `yz_yzp_version` 的版本号和备注，按实际项目、后台和原页面动作校验权限。项目详情的模板下拉继续由固定目录提供 `Metarill C# v1`。接管时通过版本切换预览查看目标库版本记录和原值。[接管时切换项目模板版本](#接管时切换项目模板版本)

版本页恢复后，原快照只剩「项目监控目标」和「项目监控记录」两个菜单及两个绑定标准页。

### 原项目监控

恢复原监控目标、监控记录和目标下的检查记录子页。沿用原「立即检测」确认和回执，中央按钮和 `/api/admin/custom/project_monitor/check` 共用原按钮权限及记录归属。通过数据库中已保存的地址执行普通 HTTP 或 YZP 健康探测。探测结束后重新核对保存配置，在同一事务写入记录及更新看板、下次检查时间和连续失败数。监控列表沿用原投影范围，令牌由有权限的详情维护。

定时扫描由 `Metarill:ProjectMonitoring:SchedulerEnabled` 开启，启动 30 秒后首次执行，此后每轮结束 1 分钟再扫描，每轮最多 50 个启用的到期目标。内网监控源配置在 `Metarill:ProjectMonitoring:AllowedInternalOrigins`，填写协议、主机和端口。探测令牌随原目标和同源跳转发送，归档摘要移除令牌原文。

平台和正式生成应用使用原 `GET /api/runtime/health/check` 健康协议。请求携带 `X-YZP-Monitor-Token` 后读取数据库、Redis 和文件分区。平台在私有 `Metarill:ProjectMonitoring` 中设置 `HealthToken`，生成应用使用私有 `ProjectMonitoring`。`DiskPath` 默认取文件目录，`DiskMinFreePercent` 默认 `10`。平台未启用明细时，原无令牌请求仍返回能力信息。生成应用的 `/health` 存活检查继续按原方式使用。

异常记录和看板状态提交后，依据原 `yz_manager.ding_userid` 与账号启用状态发送钉钉工作通知。收件标识拆分去重，每批最多 100 人。平台私有 `Metarill:ProjectMonitoring:DingTalk` 读取 `AppId`、`AppSecret`、`AgentId` 及可选 `Enabled`。通知回执失败保留已归档记录，日志只记录相应记录 ID 和批次结果。真实企业应用凭据及接收人验收在部署时进行。[钉钉工作通知](https://open.dingtalk.com/document/development/asynchronous-sending-of-enterprise-session-messages)

YZP V8 `66ce0752` 原配置快照的发布目录回放已无差异。此用例使用原菜单配置及菜单工作台替换方案，目标库真实角色、实际探测和接管演练仍须按现场快照验收。

2026-12-08 用 `1baa4d61` 的 CLI 和平台发布目录重新生成转换计划并核对。原 V8 冻结快照的 30 个菜单全部对齐，退出码 `0`。同目录加入有效旧菜单授权的样本退出码为 `3`，报告保留两处旧工作台入口的角色引用和四处未对齐资源。两次均从私有快照和仓库发布元数据读取，目标库真实授权及导航回放留待接管演练。

### 首页待回款清单

恢复 YZP V8 `66ce0752` 首页「待回款清单」的桌面表格、移动卡片、分期展开、合同详情链接和搜索切换。同一会话及工作区从搜索结果返回时保留原搜索，旧会话的迟到响应不更新新首页。

原 `POST /api/admin/custom/index/pending_receivables` 按付款计划分页，`pending_receivables_by_contract` 按合同分页并返回本页合同的完整待回款分期。两者共用同一只读快照中的筛选、合计和分页。取消计划、终止合同、软删除及已付清记录不计入清单。历史空状态保留，金额沿用两位小数字符串，付款日按上海日期标记。

固定平台合同页的查看权通过后才读取账目。普通账号仍按实际项目和后台核验。平台管理员切换开发工作区时读取同一平台库。原无权回执在 `map.permissionDenied` 标记权限不足，首页沿用隐藏清单的交互。合同、项目及客户 ID 以完整十进制关联，响应中的合同和计划 ID 仍为字符串。

2026-12-08，29 项首页与助手前端回归、19 项商务查询与结算回归、3 项实际平台路由用例及 11 项运行时打包更新回归通过。原区块模板与样式逐字节核对。现场账目、正式 Web 浏览器和性能验收后置。

### 合同回款结算

以 YZP V8 源码 `66ce0752` 的结算规则为基线。平台 C# 写入守卫在首个业务记录锁前锁定固定平台项目行。回款或付款计划修改前记录实际旧合同，提交前按实际新旧合同重算活动回款、合同已收金额及各计划状态。分摊顺序为序号、计划日期、字符串 ID 倒序，空序号和空日期排最后。取消计划保持原状态且分摊为零。整个过程使用原事务，派生更新失败会随本次写入回滚。

银行流水联动复用同一个事务锁。已有回款的原流水和本次指定流水均要求原流水页查询权限。已关联流水须为正数贷方收入，累加其他活动回款后，本次分配不能超过原流水额度。解除关联保留显式 null 与空字符串的区别。银行流水删除会先检查关联回款，编辑也会校验方向和已分配金额。银行账号保留文本，人工编辑保留导入来源。变更流水后重算旧、新账户，按实际交易时间和同秒余额链重排，并从末笔记录回写账户余额和时间。

已发布商务页允许原项目、原后台内持相应页面动作的普通账号访问。平台配置页继续按各自的权限校验。

### 原银行流水文件预览及导入

原 `/api/admin/custom/bank_transaction/preview` 与 `/import` 接收重复的 `files` multipart 字段。普通账号须具有银行账户和银行流水两项明确新增授权。预览读取只读快照。确认时重新读取提交的原始 XLSX，按老版本的字段、金额文本及 SHA-256 指纹去重。文件错误保留原行号，确认失败返回 `R500` 和预览明细。

导入沿用民生活期明细规则，保留账号前导零、同流水号的独立手续费以及同秒交易顺序。账户按银行、账号和币种识别。银行账面累计笔数、金额和文件内余额须一致，跨历史断点按原方式提示。有效批次在统一平台事务锁下重查指纹、写入、重算账户余额，任一写入失败回滚整批。旧 FastJSON2 的指纹通过独立 Java 输出与 C# 合成工作簿比较。

自定义导入页 `2096811457675993090` 已按原文件和导航注册在发布目录内，原导入按钮继续打开同一路由。实际浏览器登录、上传及实库事务留待接管验收。

### 自定义页面的一级菜单选择器

保留原自定义页面、一级菜单字段及「创建菜单」按钮 ID。接管用单表菜单替换旧一级菜单控件来源，候选限定当前项目、所选后台和顶级目录。新增的所属后台字段及其页面字段复用发布种子，保留原按钮入口和业务记录里存储的目录 ID。回放会核对旧目录 ID 仍指向同项目、同后台的顶级目录。

发布报告中的 `customPickerBindingCount` 为 5，包括目录选择器两条配置及三条原文本筛选配置。`customPickerSeedCount` 为 2，对应新增的所属后台字段及页面字段。数据预览的 `changes.customPickerRebindings` 和 `changes.customPickerSeeds` 列出实际待写记录。执行与工作台种子、菜单及归属共用同一事务。发布条件改变、原按钮入口改变、存在同名不同 ID 的字段、种子冲突或提交前回读不符时停止。

物理列 `config_custom_page.config_first_menu_id` 与 `yz_admin_type_id` 均须可空且为有符号 BIGINT。结构步骤支持补缺，以及经预览确认的旧 `config_first_menu_id` 文本改型。

原列表「一级菜单」筛选在 PC 和移动 Web 复用原下拉控件，按当前项目读取各后台的活动顶级目录，显示所属后台，按目录 ID 精确筛选。候选分页及已选回读均核对来源与目标页面的读取权限。详情仍按所选后台限选。ID、页面名称和页面路径沿用原输入框与 MySQL LIKE 规则。ID 以原字符串提交，直接匹配库内 BIGINT，不经过前端数值转换。接管预览核验三条原页字段的实际身份，仅补关闭或缺省的筛选开关。缺少任一条原记录、重复活动绑定或已有异值时停止。实库接管演练继续跟踪。

## 目标库数据预览与写入

目标库须已具备预检列及单表菜单，使用本次部署的同项目发布元数据。预览核对物理库和服务器 UUID、原快照、转换摘要、发布的菜单与页面、角色所在后台以及已有目标行。所有指定的配置和权限表均通过实体表与 InnoDB 检查，写入表另须有单列 `id` 主键。菜单归属与绑定冲突、目标授权重复或已撤销、目标配置缺失等情况下停止。

```powershell
node tools/metadata/plan-yzp-cutover.mjs .local/yzp-cutover-snapshot.json > .local/yzp-cutover-plan.json
$cutover = @('--settings', '.local/yzp-target.settings.json', '--server-uuid', $yzpServerUuid,
  '--snapshot', '.local/yzp-cutover-snapshot.json', '--plan', '.local/yzp-cutover-plan.json',
  '--published', '.local/yzp-published-metadata.json')
metarill cutover data-preview @cutover
# 完成备份与切换确认后，使用已审核预览返回的 reviewSha256。
metarill cutover data-apply @cutover --confirm-sha $reviewSha256
```

执行阶段锁定读取原配置与授权，重新计算摘要后在单个事务插入新菜单、补归属和写入目标授权。旧授权文档保留，新增授权使用非空的旧菜单键 `0`，使原 V8 的空键文档查询继续识别原记录。提交前重新比较预期数据。成功后再次预览应显示零变更，遇到提交回执不确定时也先重新预览。项目模板版本可随同数据显式切换，结构升级仍按上节执行。

2026-12-08，以 Release 严格编译运行元数据测试，1,592 项通过、42 项条件跳过，其中接管专项 22 项全部通过。离线事务用例覆盖预览与确认之间的漂移、写到一半失败、提交前回读不符和重复预览零变化，实库专项继续跟踪。

### 接管时回填旧元数据

结构升级后，在数据预览和执行中启用 `--backfill-legacy-metadata`。该选项只读取当前项目活动表和父页下的活动记录，可以与模板切换在同一事务完成。

```powershell
metarill cutover data-preview @cutover --backfill-legacy-metadata --switch-template-version
metarill cutover data-apply @cutover --backfill-legacy-metadata --switch-template-version --confirm-sha $reviewSha256
```

- 字段逻辑类型优先依据自举项目在当前库的实际存储类型。其余字段使用明确的旧类型，旧类型为空时可使用同项目、同表、同字段 ID 和名称的显式发布类型。明确的旧类型或实际类型与同一字段的目标声明冲突时停止，保留原记录。
- 小数精度与位数来自旧长度或可核实的实际小数声明。已有一个数值时，核对其与来源一致后补齐另一个。完整、合法的现有标记继续使用。
- 配置字段及索引的项目从当前活动父表取得，页面字段从活动父页取得。索引字段经活动索引定位父表，实际引用列也须属于同一张活动表。只补缺失的项目列，已有项目与父级冲突时停止。索引唯一性按旧 `NORMAL`／`UNIQUE` 依次写入 `0`／`1`，已有合法标记继续使用。
- `changes.metadataBackfills` 列出精确的字符串 ID、旧值、父级标识和目标赋值。项目及父记录按完整 ID 联接，兼容旧 VARCHAR 关联列。写入时复核旧值和父级，并保留原业务更新时间。提交前逐项回读新值及关联。任一冲突或写入失败时整批回滚。完成后重复预览应无回填变化。

2026-12-08 的 76 项接管专项通过。已覆盖缺失值、精度冲突、跨项目归属、未知索引、旧依据改变、末段回滚和有效但错误的回读值。`config_child.sort_no` 的旧文本类型按上节先做结构核验及改型，之后再回填逻辑类型。实际库回填及其余类型差异处理继续跟踪。

原 YZP V8 `66ce0752` 冻结配置的 376 个字段可沿当前项目活动父表确认为同一项目，源字段记录均缺少独立项目 ID。C# 加载目录时按字段的项目列筛选。接管回填补齐这一列，以及缺失的索引及索引字段项目列。选择切换模板而跳过回填时，仍会先检查这些归属和索引字段引用。

2026-12-08 严格 Release 编译下 124 项接管专项通过。覆盖已有逻辑类型的字段补项目、索引及索引字段的项目回填、跨项目旧值和跨表索引字段拒绝、父级漂移、提交前回读及重跑零变化。实库字段回填和生成后的业务操作留待接管演练。

### 接管时切换项目模板版本

旧项目的 `yz_project.yz_yzp_version_id` 仍指向 Java 版本时，C# 会拒绝读取该项目用于生成。采用 C# 发布目录接管时，可在同一次数据预览及执行中加入 `--switch-template-version`，只处理当前快照绑定的一个项目。

```powershell
metarill cutover data-preview @cutover --switch-template-version
# 保留原版本回执，确认对应的 C# 发布物后应用同一计划。
metarill cutover data-apply @cutover --switch-template-version --confirm-sha $reviewSha256
```

预览在实际库核对旧 ID 所指向的未删除版本及名称 `v8`，并把原值和 C# v1 的新值作为字符串列入 `changes.projectVersion`。执行锁定原项目和原版本记录，重新核对摘要，最后在同一事务更新这一列。版本写入、菜单或授权写入、提交前回读任一环节失败都整批回滚。已有 C# v1 的项目不产生版本变更，空值、失效或其它版本留待明确处理。应在旧应用停止写入后执行，并保留原版本回执与备份用于回退。原 Java 工程的生成目录由既有交付方式保留。

## 当前差异与后续工作

下表来自 YZP 与 Metarill 开发库结构的只读核对。正式目标库仍需单独预检。

| 差异 | 接管时需要完成 |
| --- | --- |
| 原 `config_first_menu`、`config_second_menu` 与 Metarill 的 `config_menu` | 单表树、页面归属的离线转换和事务写入入口已实现。实际发布目录对齐及导航验证继续跟踪。 |
| 原 `config_page.config_first_menu_id`、`yz_role_permission.config_second_menu_id` 与新后台及授权引用 | V8 两种导航规则、显式子页限制和有效资源文档可生成离线计划，事务写入已实现。实库执行及普通账号权限回放继续跟踪。 |
| `yz_manager.password` 在 YZP 中为 `varchar(50)`，Java 使用旧盐值和 MD5，C# 使用 PBKDF2 | 旧密码验证和扩宽预检已接通。登录保留原摘要，主动改密写 PBKDF2。实际扩宽、旧账号登录和回退演练继续跟踪。 |
| 原库缺少 `sys_session`、`sys_agent_grant`、`sys_agent_task` 等目标表 | 已纳入结构预检。实际升级补齐并核对其它必要的元数据、列及索引，记录旧会话、重新登录与新授权边界。 |
| `yz_manager_devices.token` 两边均为可空 `varchar(500)`，旧设备和项目绑定可能使用文本 ID | 四列的无损改型已接入结构计划，保留原哈希和值。实际改型及旧 Token 登录继续跟踪。 |
| 原 `config_child.sort_no` 为文本，Metarill 发布形状为 `INT` | 已接入结构预览、父页面内顺序检查、无损改型及现有逻辑类型回填。实际库结构和历史值需在演练时核对。 |
| 原按钮类型为文本，原表可能缺少 `config_custom_page_id` | 只读采集已兼容缺列。结构预览支持无损改型至可空 `INT` 及补齐可空 `BIGINT` 归属列。实际迁移及按钮权限留待演练。 |
| 原 `config_column.is_copy`、`control_width` 为 `INT`，发布字段为文本 | 已接入可空 `varchar(50)` 改型与按原值回读核对，然后可按现场类型回填。实际改型留待演练。 |
| 原六张配置表的 14 个关联列为文本，后台类型缺少两列审计账号名 | 已接入精确采集、无损结构计划及回读。实库改型与原配置操作留待演练。 |
| A19 历史结构的六个子页和关联 ID 列可能为文本 | 已纳入同一结构计划，现场按物理类型决定是否改型。已为兼容 BIGINT 的列直接通过，旧文本列保留合法长 ID，仅空串置 NULL。 |
| 原账号、角色与授权缺少项目列 | 已接入结构补齐和同一数据事务。兼容项目列按原账号与角色所属后台补齐。实际登录与角色权限留待演练。 |
| 原文件库目录、业务引用和对象定位与发布模型不同 | 已接入结构、目录／引用回填和正文接管。支持旧本地目录与 S3／OSS 导出，按原文件 ID 切换到 C# 可读键。真实附件和旧链接仍待接管演练。 |
| 原 `config_page.is_no_check` 已从两边新版本移除 | 停止旧应用并备份旧列，在接管副本执行[旧列清理 SQL](migrations/20261207-remove-page-auth-bypass.sql)，核对配置及页面授权。 |

接管演练先在副本上输出结构和数据预检，验证菜单映射、已有码值及 ID、密码登录、原设备 Token、普通角色和业务 CRUD。演练同时核对备份恢复与停止新写入后的回退，包含 Metarill 改密账号恢复后重新登录 Java。实际启用时先停止原库相关写入、取得可恢复备份，再在原库执行已验证计划并复核。保留原 YZP 业务表和历史记录。旧版业务源码与暂未映射的配置在接管清单中保留并逐项核对。
