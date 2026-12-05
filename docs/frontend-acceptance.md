# 前端与 Agent 接入验收

首版发布范围见[MySQL 首版交付节点](mysql-first-release-milestone.md)。此处保留分批验收证据，旧 AppID 阻塞属于历史记录。

当前固定发行源码为 `0b65780c`。平台 502 份和独立 Full 391 份原前端源码与前一发行包逐字一致，当前包的合同选择器已通过桌面与移动 Web。平台管理端和独立 Full 的六条桌面与移动流程已通过，实际下载包的原生成页也通过两种视口，原 Excel 选档、整批回滚、导出及移动只读回查已通过，真实 Tiny Cloud 编辑仍待有效配置。[当前发行包](testing/text-projection-linux-release-v943.md) · [合同选择器](testing/current-contract-web-package-v948.md) · [双视口 Web](testing/current-exact-release-web-v913.md#v976-正式结果) · [原 Excel](testing/integrated-original-web-excel-v713.md#v984-当前发行包原-web-excel-正式通过) · [V988 当前实际下载包原 Web](testing/current-downloaded-package-web-v918.md#v988-当前实际下载包原-web-正式通过)

2026-10-18：用户提供AppID __UNI__CF80CAE后，HBuilderX已实际编译并导出Web成功；发行产物经静态服务完成真实登录、项目选择、菜单、配置表列表与详情回读。保留原交互及组件许可占位；完整写入闭环和多端仍待验收。

2026-10-19：在独立示例开发项目的一张随机临时表完成真实浏览器保存并刷新回读、批量字段预检/保存、原按钮跳转结构预览、确认执行与零差异核验、生成 ZIP 下载、删除元数据。初始表及后台类型通过现有 HTTP 接口准备，因为原选择器仍待许可确认，不能把本次记成纯界面从零建表。临时物理表先核对为空，再独占清理；既有平台配置与原示例业务记录未修改。公共请求修复标准 DELETE 的完整实体载荷兼容，服务端仍严格要求只含 ID。

## 首轮完成记录

- 独立 HBuilderX uni-app Vue 3 工程，默认 C# API 8088、H5 5188；未改成 CLI/Vite 工程。
- 仅导入通用配置页面及组件；项目详情的私有业务子表已排除。当前自举20页中的菜单ID2200000000000099000映射树形工作台，旧菜单双表CRUD不发布。
- 页面直接使用 yzAdminTypeId / yzAdminTypeName 选择后台归属；工作台沿用 snapshot / revision / kind 外观，由后端单表存储。
- 运行时行为测试以协调者最新集成报告为准；旧Java模板逐字对照和旧元数据迁移脚本测试没有迁入，C#生成器的一致性由其自身测试负责。
- tools/metarill-agent-cli 本地测试19项通过，入口语法检查通过；保留 X-Yzp-Agent-* 协议头、请求预览、凭据隔离、拒绝重定向、不自动重试写请求和任务恢复提示。

## 首轮待验记录与后续说明

- 原选择器已确认 MIT 并恢复搜索/多选；自有 Tiny Cloud 已恢复原协议接线，key 按用户要求留空。真实 Cloud 加载、中文/付费资源和实际编辑未验收。前序许可占位描述为当时记录。
- HBuilderX 5.26.2026091802 / CLI 1.0.0.0 已发行Web成功。launch web界面模式仅下发命令、直接CLI也未启动预览，本轮使用发行产物的本地静态服务验证；HBuilderX热更新预览仍未通过。
- C# 核心接口与 CLI 已通过真实 MySQL 联调。首版继续核对完整接口、桌面及移动 Web 浏览器业务和性能对照。微信小程序、Android、iOS 真机和原生签名转入后续兼容性验收。
- Agent CLI client_id 为 metarill-agent-cli；服务端设备授权、身份核对、能力目录、撤权、刷新和任务协议已通过真实CLI联调，浏览器授权交互仍待验收。

## 交付验收顺序

首版验收依次覆盖元数据 CRUD、结构预览和同步、生成及独立项目 CRUD、菜单与权限、文件与导入导出、Agent、桌面及移动 Web 浏览器，以及 Server-200 同资源性能对照。原选择器已接回，Tiny Cloud 已接线，真实编辑待配置。

HBuilderX 自带条件编译预处理器与 Vue SFC 编译器检查了 74 个项目 Vue 文件，脚本与模板描述语法零错误；这仍不替代完整 H5 构建。官方组件源码按原样保留，未做项目格式化。

## C# 后端兼容路径表

以下路径均相对 /api。除登录外，请求头为 loginStateId 与 URL 编码的 JSON sysParams（设备/项目选择）；服务端必须重新校验身份、归属和权限。

| 调用 | 方法与路径 | 请求与必要响应 |
| --- | --- | --- |
| 登录 | POST /admin/sys/yz_manager/login | form-urlencoded: username,password,captchaVerification；R.data 为用户，R.map.loginStateId 为令牌 |
| 登录验证配置 | GET /admin/sys/yz_manager/cap-config | R.data:{enabled,apiEndpoint}；禁用仍返回 enabled:false |
| 设备候选 | GET /admin/sys/index/findNameIdYzManagerDevices | R.data:[{value,text}]，ID 为字符串 |
| 项目候选 | GET /admin/sys/index/findNameIdYzProject | query yzManagerDevicesId；R.data:[{value,text}]；选择动作仅写本机 sysParams |
| 菜单与权限 | GET /admin/sys/yz_manager/getMenu | 特例：顶层 menu 数组、permissions 对象，不能只装入 data |
| 当前权限 | GET /admin/sys/yz_manager/getCurrentPermissions | R.data:{isSuper,pagePermissions:{页面ID:[动作]},buttonPermissions:[按钮ID]} |
| 表配置列表 | POST /admin/auto/config_table/6191083005411328/page | JSON:{orderBy,pageNo,pageSize,filters,parentId}；R.data:{records,total} |
| 表配置详情 | GET /admin/auto/config_table/6191083005411328/detail/{id} | 可带 parentId query；R.data 为完整实体 |
| 表配置新增/更新 | POST /admin/auto/config_table/6191083005411328/add 或 /update | JSON 为提交实体，R.data 必须返回完整保存实体与字符串 id；afterAdd 服务端创建默认页面 |
| 字段配置新增/更新 | POST /admin/custom/index/preview_batch_create_columns、/save_batch_create_columns；标准 /update 保留 | 原页 isNew=0，标准 /add 不开放；批量请求为表单或JSON:{config_table_id,content}，保存由同事务配置观察器创建全部页面字段 |
| 标准删除 | DELETE /admin/auto/{table}/{pageId} | JSON 含 id，可带 parentId query；权限和引用检查在服务端 |
| 自定义按钮 | POST /admin/sys/config_button/execute | JSON:{buttonId,entityId,entity?}，列表另带 visibleScheme/visibleRuleJson；以服务端配置为准，不能信任客户端规则 |
| 表级生成 | POST /admin/custom/config_table/generate_all?id={tableId} | 首页直接调用；生成目标现为 C#，不改现有按钮路径 |
| 页级生成 | POST /admin/custom/config_page/generate_all?id={pageId} | 同上；生成不等于部署 |
| 生成配置/运行时/全部页面 | GET /admin/custom/index/generate_project_config、/sync_runtime、/generate_all_page | 首页目前省略 method，实际为 GET；若改为 POST 须同步前端并记录兼容变更 |
| 菜单项目列表 | POST /admin/custom/menu_workbench/projects | {}→R.data:[{id,name,isV8}] |
| 菜单快照 | POST /admin/custom/menu_workbench/snapshot | {projectId,adminTypeId}→见下文 |
| 菜单保存 | POST /admin/custom/menu_workbench/save | {projectId,adminTypeId,revision,id,kind,parentId,name,icon,sortNo,hidden,targetPageId,showCount,visibleScheme}→完整新快照 |
| 菜单删除 | POST /admin/custom/menu_workbench/delete | {projectId,adminTypeId,revision,id}→完整新快照 |
| 详情布局快照 | POST /admin/custom/page_detail_layout/snapshot | {pageId}→R.data:{pageName,revision,detailLayout,fields} |
| 详情布局保存 | POST /admin/custom/page_detail_layout/save | {pageId,revision,detailLayout:{version:1,mode:none或tabs,groups:[{key,name}]},fields:[{pageColumnId,detailGroupKey}]}→新快照或至少新revision |
| 页面字段批量读取 | GET /admin/custom/index/config_page_columns?configPageId={id} | R.data 为页面字段数组 |
| 页面字段批量保存 | POST /admin/custom/index/save_config_page_columns | body 直接为数组，包含 id 与 isInGrid/isInEdit/isMust/isReadOnly/isInFilter/isImportant/isPrint 等标志 |
| 字段排序读取/保存 | GET /admin/custom/index/config_columns?configTableId={id}；POST /admin/custom/index/save_config_columns | 保存 body 直接为字段数组 |
| 文件列表 | POST /admin/sys/file-library/list | {configColumnId,keyword,folderId}；搜索时folderId:null，根目录为空字符串；R.data 为数组 |
| 文件访问解析 | POST /admin/sys/file-library/resolve | {fileIds:[字符串]}→R.data:[{fileId,originalName,url,previewUrl?,mode,mimeType,sizeBytes,folderId}] |
| 上传计划 | POST /admin/sys/file-library/upload-plan | {configColumnId,originalName,mimeType,sizeBytes,folderId}→{fileId,plan:{uploadMode,uploadUrl,headers,formData}} |
| 完成上传 | POST /admin/sys/file-library/complete | {fileId}→完整文件对象；SERVER_MULTIPART 上传使用 name:file 且附认证头，DIRECT_FORM 不附平台认证头 |
| 文件夹列表/创建 | POST /admin/sys/file-library/folders/list、/folders | 列表{configColumnId}；创建{configColumnId,parentId,name} |
| 文件夹更名/移动/删除 | PUT /admin/sys/file-library/folders/{id}、PUT .../{id}/move、DELETE .../{id} | 更名{name}；移动{targetParentId}；非空目录删除由后端拒绝 |
| 文件更名/移动/删除 | PUT /admin/sys/file-library/{id}/name、POST /admin/sys/file-library/move、DELETE /admin/sys/file-library/{id} | 更名{name}；移动{fileId,targetFolderId}；已被业务引用文件删除由后端拒绝 |

菜单工作台快照至少包含 projectId、adminTypeId、adminTypes、revision、isV8:true、canWrite、capabilities.first/second 的 create/update/delete 布尔值、tree 和 targets。tree 使用 id、parentId、firstMenuId、kind、name、children；targets 使用 id、kind、name、route、showCountSupported。根节点显示为 DIRECTORY，保存草稿里的 FIRST_MENU 是根分组语义；不要求底层保留两张表。冲突不能自动覆盖。

运行时 getMenu 与工作台 tree 的模型不同：运行时节点使用 menu_id（兼容 id）、text（组件展示）、name（兼容）、icon、projectId、adminTypeId、nodeType、children 及 target:{route,tableName,pageId,tableId,countEndpoint}。角标 isShowCount 生效时才 POST countEndpoint，载荷 {filters:{},parentId:''}。菜单导航查询参数 yzpMenuId 仅用于恢复选中，不能授予权限。

结构按钮现在由兼容网关解释：1696359699042168834（创建表）、1764267649526751234（创建字段）、1696360770502291457（初始化数据库）只返回 type:path 到 pages/custom/schema_sync，不能直接执行 DDL。1696795154426523650（删除表）和1764274114228662273（删除字段）明确拒绝。新预览页源码与状态机测试已补齐；真实 H5/多端验收仍受新 AppID 缺口阻塞，不能据单元测试宣称完整操作验收。

来源证据：pages/custom/select_project.vue、common/yzp_runtime/menuRuntime.js、common/menuWorkbench.js、pages/yzp/config_table-detail-6191083005411328.vue、pages/yzp/config_column-detail-6217715532627968.vue、pages/custom/page_detail_layout.vue、pages/custom/config_page_columns.vue、components/yzp-file-library/yzp-file-library.vue，以及原平台 ConfigTableServiceImpl.afterAdd / ConfigColumnServiceImpl.afterAdd。本节只是实际调用对照，没有修改 Core 或 Runtime。

## 后台归属配套修正

依据当前 platform.json 按列名查得 config_table.yz_admin_type_id 列ID 2200000000000000087、config_page.yz_admin_type_id 列ID 2200000000000000104。表配置详情/列表及首页按后台类型展示，移除旧一级菜单选择页弹窗、静态导入及回调。候选接口统一为 POST /admin/auto/config_table/6191083005411328/findNameIdYzAdminType2200000000000000087，三个配置页面各使用自身pageId与 findNameIdYzAdminType2200000000000000104；请求体仍为 {formParameters}，候选仍为原选择器组件接口，没有替换交互。插件许可与新AppID缺口保持原状态，以上修正不等于H5或真实后端联调完成。

## 严格 DTO 前端适配

生成器输出的 createFields/updateFields 是提交字段唯一来源。scripts/merge-page-write-schemas.mjs 确定性合并 platform 与 demo 的版本1清单，冲突或输入缺失时报错；当前21页清单两次合并SHA-256均为 e64e607baa93c1320208aa644ea41ae980ca963a3fc695eba50d244e458fdf9f。共享 yzp.request 在 uni.request 前只裁剪清单中标准 POST add/update 请求，保留自身字段的null/false/0/空字符串，缺失字段不补值；不修改调用者entity，不改变其他路由与方法。服务端白名单、认证和权限规则不变。新增7项清单/请求入口行为验证后，共165项前端测试通过；选择器、富文本许可与AppID/H5缺口仍保留。
## 元数据工作台服务端兼容

新增 MetadataWorkbenchBusiness 与独立 MetadataWorkbenchController。详情布局snapshot/save、页面字段批量读取/保存、表字段排序沿用原路由；两处bulk仍提交数组，通过 X-Metarill-Metadata-Revision 携带读取时 map.revision，前端save只序列化ID与允许标志/顺序，界面和第三方控件不变。服务端仅管理员入口，当前项目来自认证身份；先锁项目行，再锁页面/表/原列及页面字段，完整核验ID、同表/同页/同项目和revision后在同一事务更新。缺失标志保持不变，null标志拒绝；布局要求完整字段集合，显式空detailGroupKey回常显，null或缺失不隐式清空。

PageColumn加载同步 isInEdit→IsEdit、isInGrid→IsShow、isMust→IsRequired，保留原UI别名但不新增不存在的物理列。当前普通config_column页isNew=0仍保持关闭；新增列通过原preview_batch_create_columns与save_batch_create_columns专门配置领域入口，接受原form-urlencoded或JSON的 {config_table_id,content}，两列文本/JSON七字段白名单、500行/1MB与行错误协议沿用。保存锁内重检，重复字段或坏行整批拒绝；配置insert与ConfigurationMutationObserver的afterAdd同事务，成功明确返回database/generation:pending，不执行DDL或代码生成。另补workbench_columns读取已有字段列表。当前C#生成器尚未支持point/varbinary，预览会明确拒绝，不假称兼容。

验证：19项服务端单元+6项200隔离metarill_test真实集成测试，共25/25，无跳过；包括双连接同版本竞争、跨页/表整批拒绝、标志与Core同步、布局回读、原batch预览不写入、批量保存与两页afterAdd联动、重复保存重检。测试只使用随机项目ID并清理其记录。独立Controller与Runtime编译零警告；此分支前端160项测试通过，主分支叠加其他请求清单测试后以协调者计数为准。

集成需注册 AddScoped<MetadataWorkbenchBusiness>()、AddScoped<ConfigurationMutationObserver>()；保留原IRecordMutationObserver注册。测试项目 backend/tests/Metarill.Metadata.Tests，无隔离配置会明确跳过真实数据库项；CI应同时运行该项目。Repository别名归一仅在Read<T>局部，主分支新增ConfigCustomPages读取应保留。HBuilderX AppID、插件许可及真机未验收状态不变。

## 按钮兼容网关与结构预览

服务端新增 CompatibilityButtonBusiness 和 CompatibilityButtonController，协调者须注册 AddScoped<CompatibilityButtonBusiness>()。POST /admin/sys/config_button/execute 接收原 buttonId、entityId、entity，以及列表页 visibleScheme/visibleRuleJson 显示提示；后面三者不参与权限或动作判定。真实数据库 config_button 的 action_type=1、平台项目归属、发布配置页面和精确动作白名单必须同时匹配。实体及其关联表重新读库，核验当前项目；管理员也不能跨项目提交实体。sql 字段只进行路由字符串精确比对，禁止作为 SQL、脚本或动态地址执行。未知、删除结构和初始化账号均明确拒绝，不返回伪成功。

已映射原表/页的列排序、批量字段、页面字段、详情布局、配置表跳转与索引配置页。索引导航可用不代表其保存业务已移植；联接字段、数据库视图SQL、单独生成客户端、运行时同步和 Token 重置暂不支持。页面复制、创建页面与创建菜单的后续实现见下节。首页原表/页 generate_all 和导航直调接口也由同一网关处理，支持 query id、表单 id 和JSON id，冲突标识拒绝。生成返回 type:metarillGenerate、projectId；公共按钮处理器向当前API认证POST /admin/sys/generation/generate下载ZIP，错误JSON不能被当成ZIP保存。Web外平台明确提示暂未接入ZIP保存。

结构预览 POST /admin/sys/database/preview {projectId,tableId?} 显示服务器计划和完整SQL。确认后POST /admin/sys/database/apply {projectId,plan} 原样提交完整计划；客户端不编辑SQL，也不删除未知计划属性。一次确认只提交一次，成功或失败后再preview一次核验；核验计划不会自动执行。apply的R.data（失败时map.result或map.journal）作为执行记录显示。网络结果未知、部分DDL失败或核验仍有差异时，保留结果并要求手动重新预览，绝不自动重试。项目/登录变化和离开页面会阻止迟到响应继续执行。

专用路由声明于 frontend/metarill_uni_admin/scripts/custom-routes.json，在前端目录运行 npm run sync:custom-routes 确定性合并到 pages.json；每次重新生成路由后须运行此命令。脚本保持既有生成路由，重复运行changed:false，不能只手改pages.json。

本次验证：后端21项通过（含3项只读隔离MySQL网关/Controller测试，0跳过），并链接编译实际Controller；前端176项通过；75个项目Vue脚本通过H5条件预处理与SFC语法检查；别名导入缺失0。此处未执行DDL、未完成浏览器操作验收，未重新尝试无AppID构建。选择器/富文本继续保留现有设计与许可占位，不替换为picker或原生editor。

## 页面复制、从表创建页面与快捷创建菜单

新增 ConfigurationActionsBusiness，协调者须注册 AddScoped<ConfigurationActionsBusiness>()。原 copy_page、create_page、create_menu 按钮及已登记旧接口别名进入该领域入口，不能由客户端替换执行路由。所有动作要求管理员和真实当前项目，按项目→表/页聚合取得数据库锁；元数据新增、默认字段及审计写入使用同一事务，发生中途失败整体回滚。联接字段、数据库视图SQL和初始化账号继续明确拒绝。

copy_page 按原 Java ConfigPageController 复制页面、页面字段、按钮和原页面出向的 config_child；仅 parent_config_page_id 改为副本，child_config_page_id 仍是原目标（包括自引用原页），不复制入向关系或角色权限。主键及审计重建，保留原详情布局和分组key，并返回原页面字段ID→新ID映射；每个字段必须引用同表列，父页、联接页/表及子页关联必须属于当前项目。

config_table/create_page 的原按钮实际创建页面配置，不创建数据库视图。新页沿用表所属后台和既有CRUD默认配置，复用 ConfigurationMutationObserver 在事务中补齐当前页字段；已有字段不重复。系统字段默认只读、联接派生字段只读，sort_no沿用默认99及必填规则。观察器对config_page限定当前页的修正由根集成，表/字段新增仍补全部关联页。

create_menu 使用页面直接归属后台，在该后台根目录“页面”下增加标准页面入口；没有该根目录时同事务创建，同后台有多个匹配根目录则拒绝，页面已存在导航时幂等返回。父链、后台、目标、深度和环校验复用 MenuWorkbenchBusiness.Validate，版本复用其Revision并按落库后快照返回。为避免锁顺序反转，不在已持有项目数据库锁后嵌套调用菜单Save的进程gate；所有菜单新增仍在同项目数据库锁与同事务内。子表页面不创建独立入口，不自动授予任何角色权限。

成功返回 type:metarillRefresh 与配置回执，共享按钮处理器沿原详情/列表刷新和自动关闭设置处理，不把回执覆盖到entity；菜单动作发送既有onMenuConfigurationChanged事件。选择器、富文本及多端操作设计没有替换，H5 AppID和许可验收缺口不变。

本批验证：兼容网关/领域动作后端29项通过，包含8项随机独占项目的真实MySQL动作测试及原3项只读网关/Controller测试，0跳过；前端182项通过，新增4项实际公共按钮处理器测试覆盖实体不被回执污染、菜单刷新、自动关闭与原实体响应兼容。执行中途ID生成失败能回滚已插入页面与字段；并发菜单创建验证使用两条独立数据库连接。未运行H5或设备操作验收。

## Agent 授权页面协议兼容补充（2026-10-19）

授权列表的 createdAt / expiresAt 保留原 YZP 的 UTC 毫秒语义；C# 通过统一 long 转换器输出数字字符串，避免 DateTime 转换器的无时区文本导致浏览器误读。前端 formatTime 同时兼容数字毫秒、数字字符串与带时区 ISO 日期，空值及非法日期显示明确占位。当前没有 lastUsedAt 数据字段，不新增数据库列，也不伪造最近使用时间。

验证：`node --test frontend/metarill_uni_admin/tests/agentBrowserCompat.test.mjs` 共 5 项通过，直接执行实际 Vue 页面方法，覆盖登录回跳、查询与确认分离、重复提交保护、网络结果未知后的重新查询提示及人工确认撤销。使用 `METARILL_TEST_SETTINGS` 指向不提交的隔离配置，`METARILL_PLATFORM_METADATA` 指向本克隆平台元数据，执行 `dotnet test backend/tests/Metarill.Agent.Tests/Metarill.Agent.Tests.csproj --nologo --verbosity minimal` 共 17 项通过、0 失败、0 跳过；新增 HTTP 列表测试核对 UTC 毫秒精度及凭据不回显。HTTP 经 ASP.NET TestServer 和真实 MySQL，测试强制限定 metarill_test / metarill_business_test，仅创建随机测试账号、角色及其关联记录，按本次主键清理，不写开发库。

本轮未启动 8088/5188 服务，未完成浏览器人工授权操作、H5 构建或真机验收；上述方法测试与 TestServer HTTP 测试不能替代这些验收。
## 标准删除载荷与实际写入验收（2026-10-19）

原详情页保留完整 entity 及删除确认交互。公共 `pageWritePayload` 仅对生成清单已登记的精确标准 DELETE 路由提取自有 id，保留 parentId 查询串；未知路由、文件库删除和其他方法不变。省略或非法 ID 继续交服务端拒绝，不修改调用者实体。新增真实公共请求行为测试；后端真实 HTTP 仍拒绝完整实体的删除载荷，并确认失败没有删除记录。

最终前端 **195/195**、CLI **19/19**，HBuilderX Vue3 Web 发行再次成功。浏览器实际删除临时元数据并返回首页，随后 HTTP 回读确认记录不可用。下载包为 84204 字节、58 条目，含 `src/Metarill.Exports/Metarill.Exports.csproj` 与真实导出源码，SHA-256 为 2912254B471D443090030F447C8508AA6AD8E2126D883FC14780E9B6860466B9。

本次不更换选择器或富文本，不包含从零纯界面建表、生成业务前端写入、复杂关系或真机验收。服务与临时 Web 预览仍在本机回环地址运行，没有部署到服务器。


## 原选择器许可确认与接回（2026-10-19）

作者发布页 https://ext.dcloud.net.cn/plugin?name=zxz-uni-data-select 同时列出 1.0.20（2024-05-09）和 MIT 协议，匹配原 YZP 下载包版本；按用户“待确认原组件许可后再接入”的决定恢复原组件。共享源位于 `components/zxz-uni-data-select`，所有配置页与生成页继续按原组件名使用；没有手改生成页面或替换交互。保留原搜索、单选、多选、禁用、清空、候选对象回调、折叠标签和上下展开逻辑，导入前摘要追加到 `SOURCE-MANIFEST.json`，MIT 正文、来源声明与 DCloud 基底 Apache-2.0 副本随组件保留。

新增 6 项 Node 测试运行实际组件 Vue3 脚本，覆盖搜索、自定义数据字段、字符串长 ID、多选连续选择/取消/标签移除、禁用、清空和异步候选回显；`npm test --prefix frontend/metarill_uni_admin` 共 201 项通过，0 失败、0 跳过。这些测试不替代 HBuilderX Web 编译、浏览器操作和移动真机验收；完整构建由集成者统一执行。当前 C# 前端生成器提供页面与路由片段，完整独立前端工程尚未打包；复用页面时需同时携带本共享组件及其许可文件。

TinyMCE 核心 8.3.2 本地 `license.md` 与官方 https://www.tiny.cloud/docs/tinymce/latest/license-key/ 均确认 GPLv2+ 或商业许可；Vue 封装 6.3.0 自身为 MIT。原接入使用 Tiny Cloud API key，不能把该 key 当作新的 Metarill 商业授权或提交到开源仓库；旧中文包无明确来源，官方又区分商业与社区译包。因此富文本仍保留当前占位和原事件约定，待确定合法部署方式，未擅自改用其他编辑器。


## 自有 Tiny Cloud 接线（2026-10-19）

用户已选择使用自有 Tiny Cloud 并要求 key 暂留空。恢复原富文本编辑/预览和事件回传，固定 MIT Vue 封装 6.3.0；只在认证配置接口返回有效官方 Cloud 配置后挂载编辑器，缺配置不加载远端脚本且不清空既有 HTML。共享媒体配置接口同时下发给平台和独立宿主，不改平台 `Program.cs`；两个私有配置示例均留空。原中文包、旧 key 与 TinyMCE 核心均未复制，npm 锁文件中没有安装 `tinymce` 核心条目。具体配置、许可与边界见 `docs/tiny-cloud.md`。

配置单元测试 9 项通过，覆盖先认证、缺配置、普通认证账号、其他秘密不披露、非法 key/频道/插件拒绝；新增前端 7 项验证配置、生命周期、原 HTML 回传和图片上传头部协议；全部前端 `npm test` 共 208 项通过，0 失败、0 跳过。图片只接受成功顶层 `location`，后端原公开上传兼容由独立文件服务切片完成。以上均没有使用真实 Cloud key，不宣称 Cloud 实际加载、中文/付费资源或图片端到端验收通过。


## SheetJS 实际高危依赖升级（2026-10-19）

`npm audit` 唯一高危依赖为 xlsx 0.18.5，包含原型污染和 ReDoS 两项公告。已按官方 CE 安装说明替换为 vendored 0.20.3 原始归档，记录 SHA-256 / SRI / Apache-2.0 许可；原共享导入方法和交互未改。新增 5 项真实 SheetJS 格式与原选择文件回归，完整前端 213 项通过，0 失败、0 跳过；真实重新安装后的 `npm audit --json` 全部级别 0 项。升级导致的既有 XLSX 日期解析偏差修正及完整证据边界见 `docs/frontend-dependencies.md`，未用模拟结果代替审计或 HBuilderX 验收。

## 原选择器纯界面建表闭环（2026-10-19）

协调者在真实内嵌浏览器中从零选择示例后台、新建临时配置表、回读8个系统字段，再预检保存2个业务字段；没有以 API 预先准备表。通过原“在数据库创建表”按钮预览唯一随机表的 SQL，确认执行后自动核验剩余 0 项差异。临时配置经界面软删除，列表重新读取只剩原示例客户；独占物理表确认空表后精确清理。浏览器随后注销。新默认布局修复另有真实 API 新建与回写测试，不以旧临时记录冒充修复后字段证据。

集成后完整前端 217/217 通过，依赖 audit 全级别为 0；实际命令 `D:/HBuilderX/cli.exe publish web --project E:/git/metarill/frontend/metarill_uni_admin --webTitle Metarill --webHosting false` 再次成功。Tiny Cloud 仍为空配置，用户已明确延期真实加载/编辑。生成列表/详情的新增交互通过实际生成方法探针，本节浏览器所用管理端保留原页面，不能混称其已验证所有新生成模板。

## 原登录与首页的跨端编译跟进（2026-10-28）

实际微信编译暴露的动态组件阻断已从平台手写页和独立应用模板源头修正，H5原HTML/CSS逐字保持。两个从原配置链路产出的新Full与平台副本共三微信/三Web构建成功；283项前端及19项包合同通过，实际产物核对和失败保留见[跨端编译范围](cross-platform-build.md)。只证明构建与代码合同，微信工具/AppID及设备运行、真实登录/CRUD仍未验；不会把历史H5或静态方法验证转记为多端业务验收。Tiny Cloud继续按用户要求留空。

## V89 独立示例原登录页实际 Web 验证

使用 V88 固定 86865b1 的 H5 产物与同一独立 C# 宿主，先逐项验证 Web 文件摘要和宿主二进制。独立回环预览沿原 5080 配置转发至本轮 Production／Web 宿主，数据库和 Redis 连接显式为空。ego-browser 实际打开原示例登录页，公开 Cap 配置返回 200。空表单显示原提示且无 POST。填入合成文本后恰有一次原登录 POST，真实返回 401，原页面显示认证拒绝。

实际浏览器记录桌面 935 像素和模拟移动视口 390 像素，两输入框均在视口内且无横向溢出。移动截图捕获了拒绝提示消退过渡，移动布局以尺寸记录为准。浏览器任务空间已关闭，宿主及预览代理两个进程与端口均已核验关闭。该子集不包含有效登录、后台业务、实库或物理移动端运行。

## 当前下载包的原 Web

[V1019 当前实际下载包原 Web](testing/current-downloaded-package-web-v918.md#v1019-当前实际下载包原-web-正式通过)已通过。普通编辑在原生成页新增、修改与删除，普通只读在移动视口回查同一记录。

## C149 原管理端复制表

开发菜单中的「复制表」继续由原功能表模板生成。源项目、源表和目标项目沿用原下拉，目标菜单沿用原单选弹层。源表候选按源项目读取，菜单候选按目标项目读取当前单表菜单树的一级目录。旧选择页中「新增」指向未注册的详情地址，目录创建沿用现有菜单工作台。

原中央按钮和 `/admin/custom/copy_table/copy` 共用真实操作身份及复制事务。目标表归属由所选目录的后台决定。复制范围是表与字段元数据，显式关联重映射到目标项目中唯一同名的表、页面和字段，无法确定时整笔拒绝。平台新部署由种子注册此入口，已有库需要同步本次新增的功能页、菜单、按钮及相关配置。

MySQL 定向用例通过目标归属校验、非管理员拒绝、重复复制拒绝，以及晚段字段主键冲突后的整笔回滚。首轮测试库缺少的无关按钮列由收窄读范围解决，两轮合成记录均独立核零。15 项平台元数据重建、15 项 C# 路由、12 项原 Vue 请求及 2 项引用映射通过，两份原 Vue 单文件均编译成功。原页面请求覆盖候选读取、目标项目切换后拒收旧弹层选择、目标目录分页和实际复制按钮。真实浏览器操作和已有库升级留到正式验收。

### C192 复制表重绑下拉父级归属字段

原复制事务把下拉控件的 `sourceParentOwnerColumnId` 重绑到目标项目中对应来源父表的同名字段。目标字段缺失或存在多个活动匹配时，整笔复制失败并指出该表和字段。下拉目标表、页面和固定父级归属分别使用各自的目标 ID，原候选条件文本及大整数字符串 ID 保持原格式。

2026-12-05，基线 `ca333bb1` 在目标字段缺失和重复两种情形均继续复制。两个修复用例通过同名异表排除、软删记录排除、整笔回滚及成功后的目标 ID 回读。元数据全套 1,353 项通过，42 项按实库条件跳过。API 与 CLI 严格构建通过，两轮再生成的 225 份受管文件一致。正式 Web 与 MySQL 专项留待后续。

## C150 自定义页面创建菜单

恢复详情的「一级菜单」选择器、「创建菜单」按钮和列表名称。目录候选按当前项目、表单所选后台和活动一级目录筛选，详情多个实例各读自己的表单。切换所属后台时清除旧目录。按原顺序保存页面后再点「创建菜单」，未保存的目录会被拒绝。桌面和移动详情继续使用原按钮及操作菜单。

原中央按钮和 `POST /admin/custom/config_custom_page/create_menu?id=…` 共用固定登记及项目事务。菜单使用已保存的页面名称和路由，创建于单表菜单树。相同后台已有该页面入口时，回执沿用已存在的菜单。列表和详情从活动目录读取名称，无须配置冗余名称列。

定向回归覆盖空库自举、三个目录拒绝场景、实际创建、同一目录和另一已保存目录的两次复用、候选分页及生成列表和详情的名称。Server-200 本轮独占合成库和账号独立核零。16 项 MVC／原路由、29 项平台元数据与 Vue 请求、6 项安全模块派生检查及四个 Vue 单文件编译通过。正式浏览器验收和共享库升级待后续执行。已有库升级须先预览新增 `config_custom_page.config_first_menu_id` 可空 BIGINT，并登记对应字段、页级字段和按钮。新平台由自举元数据初始化，无需修改旧 Java 库。

## C151 自定义页面动作开关

恢复原详情中的「查看、新建、修改、删除、导出」五个复选控件，以及桌面列表和移动卡片的动作回显。新增和修改继续使用原详情表单，其结果直接用于角色工作台的可授予动作。新登记默认关闭未设置的动作。网页和 MCP 在同一项目锁及保存事务内校验动作值。已有角色授权的动作须先在角色工作台撤销，才能关闭。

沿用 C131 已发布的五个 MySQL 动作列、标识和默认值，恢复原页级字段标识。已有平台须同步本次页级字段元数据和五项展示名称。尚未实施 C131 的实例仍要先核对 C131 的物理结构升级。

Server-200 定向验证通过原新增、更新、列表、详情、角色目录读取、MCP 关闭、活动授权阻止关闭、无权写入和失败回滚。本轮隔离库和账号已独立核零。37 项前端、元数据和派生回归，4 项 MCP 与 12 项种子回归及四个 Vue 单文件编译通过。正式浏览器验收留到后续。

## C152 自定义页面按钮子表

恢复自定义页面详情下原「按钮」子表，沿用原页面标识、桌面与移动列表、名称筛选和新页面详情。详情保留只读 ID、名称与排序号，支持原新增、修改、复制和删除。父页面未保存时，沿用原列表的先保存提示。

新建在服务端绑定当前项目和实际自定义父页面，采用原手写动作默认值。子表只编辑名称和排序号。复制留在原父页面，已有角色授权的按钮须先撤权才能逻辑删除。已有平台需同步一页、二十个页级字段及原主子关系。C132 已提供物理关联列，本项的表、列和索引目录逐项相同。

Server-200 定向验证覆盖上述 CRUD、名称筛选、长 ID、跨父和跨项目拒绝、授权引用与实际软删除。首轮用例的预期文案按原提示修正后，完整复验通过。两轮合成库及账号均独立核零。38 项前端／元数据、16 项 MVC／路由和严格编译通过。正式浏览器验收留待后续。

## C153 按钮配置的自定义页面关联

原项目「按钮」和生成页面详情下的「按钮」子表恢复「自定义页面」字段。详情继续使用原 List 选择器和已选回读，桌面列表与移动卡片显示名称。沿用原「视图」及父页面的归属规则。实际自定义按钮的新增、修改和删除仍通过自定义页面详情下的原子表操作，见 C152。

旧字段编号 2122976756578258944 的候选地址在两张原按钮页继续有效。原地址和发布字段编号 2300000000013020001 均支持候选、分页搜索和已选项独立回读。名称来自本项目未删除的自定义页面，目标改名后重新读取即可回显。后台继续拒绝同时绑定生成页面和自定义页面，已有按钮也不能更换自定义页面归属。

Server-200 的独占 MySQL 库通过实际回显、改名、长 ID、分页、跨项目和墓碑拒绝、原父范围以及双归属拒绝后零写入。首次记录及复验分别独立清理，成功轮编号 d5aa3f2525af4e2f。48 项前端／元数据、16 项 MVC 路由、8 个 Vue 单文件编译及严格 C# 编译通过。185 个生成文件重复生成一致。

新装平台由自举种子提供配置。已部署 C132 物理列的平台需同步该字段的 List 配置及原页级字段 2122976756994686977、2122976756965326849。正式浏览器验收和共享环境升级留到后续。

## C154 项目默认主题色

项目详情接回原 YZP 提交 c27fdf00 的主题色预设、十六进制输入、颜色提示和既有表单保存。桌面及移动列表恢复「项目主题色」文案和原色值回显。业务应用生成继续读取所选项目已保存的颜色，应用到原主题和导航模板。

现有物理列及记录标识沿用。已有平台需同步同一字段、同一页级字段的中文名和原控件配置，新装由自举种子带入。原组件、色板及颜色计算模块逐文件核对与源一致。

Server-200 独占 MySQL 验证预设色和自定义十六进制色的原保存、列表／详情回读、业务生成读取、其它项目隔离及原请求省略该字段时保留已存值。本轮库和账号已独立核验清空，编号 63fd46dda8264e74。52 项前端／元数据、27 项 C# 生成回归和 6 个 Vue 单文件编译通过，CLI 与 API 严格编译，重复生成 185 个文件一致。正式浏览器验收及共享库升级留到后续。

## C156 原菜单批量排序

单表菜单工作台选中已保存的一级目录时可打开「菜单排序」，沿用原共用排序页的模板和样式。排序页列出该组的全部有效下级菜单，显示实际父名称和排序号，提交发生变化的行。保存返回后刷新菜单树和对应后台导航。一级目录已有的编辑草稿在刷新时保留，目录本身发生并发变化时按工作台的版本规则提示。

原 `POST /api/admin/custom/config_first_menu/menu_sort` 保留打开、读取和保存三种请求。旧请求使用登录项目，原保存成功仍返回空数据。工作台传入项目和后台，服务端沿用平台管理员权限并校验真实归属。写入与现有菜单操作共用项目锁，一批内先核对所有行的旧排序号，再在同一事务中更新排序和审计字段。复用现有 `config_menu`，上线本项无需表结构或种子变更。

Server-200 独占 MySQL 验证了原打开与响应、长 ID 和空排序号、同组全量和实际父名称、保存后重载树和版本、项目和后台隔离、并发旧值拒绝，以及末笔真实 MySQL 约束失败后的整批回滚。两轮独占库和账号已分别独立核验清空，编号 `156001a233145c59`、`156101a233161115`。26 项前端定向回归、2 项 MVC 原路由回归、2 个 Vue 单文件编译和 API 严格构建通过。正式桌面及移动 Web 验收待后续。

## C157 原 V8 单页面菜单入口

对照原 YZP V8 提交 `45dcd9ad`，菜单工作台沿用现有目标页选择器。标准页面和自定义页面分别判断占用，新增或改绑时只列当前后台未绑定的目标；编辑时可保留当前菜单已绑定的页面。

网页和 MCP 统一在项目锁内检查新绑定。已有同页入口仍可改名、移动及解除绑定，历史菜单 ID 和角色引用保留。原标准页和自定义页快捷创建跨分组复用已绑定入口。沿用现有单表树及种子。

Server-200 独占 MySQL 验证网页与 MCP 新增、改绑拒绝、两类快捷创建、不同连接竞争同一空闲页面、历史重复入口改名和移动、授权回读、逻辑删除后重新绑定。独占库和账号已独立核验清空，编号 `157001a2331d7de3`。68 项前端、10 项 API 定向回归、Vue 单文件编译及 API 严格构建通过。正式桌面及移动 Web 验收留到后续。

## C158 原移动单选页整行回填

YZP V8 生成器为三种原移动单选列表布局绑定整行选择。基线 `8a5a1ee5` 的普通单选页走详情点击，弹窗收不到选中的记录。平台现用的「选择配置页面」也复现该问题，配置主子页面时会用到这个弹窗。

生成器为原移动单选行绑定与桌面选择按钮相同的 `onPopSelect` 事件，将完整行交给打开选择器的表单。平台受管选择页由实际 CLI 生成，现用管理端同步了同一处点击绑定。已有业务应用重新生成相应前端列表后即可使用。

最终 15 项定向回归通过。Vue 编译并挂载三种生成布局和平台现用页后，实际调用渲染行的点击事件，核对弹窗收到完整长 ID、名称和原记录。普通列表分页与排序、原多选确认及关闭详情页的相邻用例通过。CLI、API 严格构建零警告、零错误，平台 46 项受管前端摘要核对一致。正式移动 Web 浏览器验收留到后续阶段。

## C159 原项目扩展控制子页签显示

对照原 YZP V8 提交 `05dfc129`，主子详情配置为页签时，从项目的 `common/project.js` 读取 `detailPageMixins[父页面ID]`。扩展提供的 `hiddenChildPageIds` 使用子页面 ID 字符串。隐藏或恢复时保持原配置顺序。当前页签被隐藏后显示第一个可见子页，已挂载的可见子页继续接收当前父记录键和只读状态。

基线 `45bb039e` 的四个生成用例均缺少原子页 ID 顺序和项目扩展接线。修复后 54 项定向回归通过，覆盖 Vue 实际挂载、显隐切换、只读父范围、原弹窗和移动导航、重复生成，以及本机更新保护 `common/project.js`。同步校正了受 B869 独立复制授权影响的旧测试断言。API 严格构建零警告、零错误。已有工程用更新后的生成器再生成相应详情页。正式 Web 浏览器验收留到后续。

## C160 原只读多行文本和下拉候选对齐

按原 YZP V8 提交 `7b755dfb`，标准多行字段在只读时展示纯文本，保留换行并允许连续长文本在字段内折行。可编辑时沿用原输入组件、字段绑定及字数限制。共享下拉的候选文字左对齐，空态和加载提示继续居中，沿用现有选择、搜索和回填方式。

使用平台元数据重新生成配置页面的三份受管详情，生成清单的差异仅涉及这三份文件。管理端实际使用的两份页面同步了生成片段，沿用各自的主题值。新独立包核对了在用详情、生成源码和共享组件。既有业务应用可通过同步公共运行时更新选择器，再生成含多行字段的详情页并重新构建前端。

修复前的详情生成器在两种原按钮布局下均仍挂载只读输入框，选择器基线也未匹配原左对齐规则。修复后 53 项生成与独立包定向回归通过，其中 18 项详情测试另行复验。32 项选择器和远程回填回归、六份 Vue 模板编译、CLI 和 API 严格构建通过。正式桌面及移动 Web 验收留待后续。

## C161 原下拉独立搜索及拼音检索

按原 YZP V8 的普通下拉恢复展开面板搜索栏、候选数量和独立滚动区。桌面单选展开后聚焦搜索框，触屏和多选由用户点搜索框。触发框显示已选值或标签，按真实 ID 标记已选项，重名候选可分别选择。

可搜索的本地候选按原文、全拼和首字母过滤，支持常见姓氏读音及词组，候选顺序沿用原数据。分页候选沿用服务端搜索、下拉续页和独立已选回读，计数显示当前已加载数量。云端候选继续使用原文本筛选。

检索模块和 MIT 离线字典取自原 YZP 提交 `439ca9a6`，随完整包下发。既有项目执行公共运行时同步后重建 H5 即可应用。本次用实际 CLI 将三个新资源和组件同步到上一版完整包，业务元数据及手写扩展摘要一致。

修复前四项新增回归复现搜索栏、拼音、窄屏及分页差异。修复后 36 项前端、40 项独立包及本机更新定向回归通过，CLI 和 API 严格构建通过。HBuilderX 实际编译的隔离 H5 完成桌面原版组件对照以及 390 像素宽度下的搜索、回填和分页计数验证。分页数据采用合成响应，真实业务及发布验收另行记录。

## C163 原一级菜单角标按需查询

按原 YZP V8 提交 `bc84797d` 恢复一级目录的角标行为。进入无选中菜单的首页时，一级目录默认收起。展开目录后请求这一组配置了角标的页面；从地址直接进入页面时，自动展开其父目录并查询对应组。独立一级页面在选中后查询。

同一个计数地址在桌面和移动菜单间共享结果。收起目录或卸载菜单会撤回其尚未发出的请求，已发出的请求完成后可供再次展开使用。业务写入会标记相关角标需要刷新，收起的目录在下次展开时读取；失败可单独重试。切换账号、项目或重新获取菜单时清除旧请求及计数。沿用原单项 `/count` 路由、授权、菜单布局和角标样式。

管理端及新生成的完整 Web 包已在 `main.js` 启用该模式。已有工程先同步公共运行时，再给现有 `installMenuRuntime` 调用增加第二个参数 `{ countMode: 'expanded' }`，然后重建 H5。同步保留工程自己的 `main.js`。使用自定义侧栏的宿主可沿用旧模式；如启用按需模式，需要通过 `registerCountView()` 按当前展开树更新展示范围，并在卸载时释放。无需重新生成业务页或执行 SQL。

57 项菜单、桥接、排序和工作台回归，以及 3 项完整包和运行时更新定向回归通过。使用真实 Vue 挂载新完整包菜单，验证首页零角标请求、展开和收起、角标回显及直达路由。CLI 用上一版完整包验证三个菜单运行时文件同步，确认手写入口逐字保留。正式 Web 浏览器与真实业务账号的验收留到后续。

## C164 原 H5 桌面与移动布局切换

按原 YZP V8 提交 `7a368915`，管理端与独立完整包使用同一个 768 像素视口断点。桌面左窗直接承载原菜单，宽 240 像素。移动 Web 从原底栏进入独立菜单页。宽度变化时同步更新设备状态和图片控件样式。在移动菜单前台跨到桌面时回工作台，其他页面保留当前路由。

已有工程的 `App.vue`、`main.js`、`pages/main/left.vue` 和 `pages/main/menu.vue` 均由宿主维护。合并新版完整包这四处布局接线后重建 H5，保留各自的环境配置、启动逻辑、项目扩展和页面清单。实际 CLI 运行时同步预览与应用均保留这四份文件，不需要数据库变更或重新生成业务页。

修复前四个定向用例中有三个复现旧行为，修复后 41 项导航和布局回归通过。CLI 严格构建通过，完整包前端闭包通过。使用 HBuilderX 5.34 从隔离包导出 H5，在 ego lite 里用合成接口完成登录，在同一文档验证 390、767、768 和 1440 像素下的菜单、布局及「我的」路由。正式 Web 和真实账号验收留到后续。

## C166 原子表页签标题

按原 YZP V8 提交 `c4eaacf8` 恢复子表页签展示。页签名称已经标识子表，共享样式隐藏该页签里的子表区块标题栏。选择器适配 Metarill 在父记录就绪后挂载子表的外层容器。顺排子表和子表查看弹窗保留各自标题。

实际生成带两个子页签、顺排子表和查看弹窗的完整包。HBuilderX 5.34 编译后以合成数据验证，桌面页签标题栏由原先 42.5 像素变为整行隐藏，切换后仍可查看子表记录及原弹窗标题。390 像素下复验页签切换和顺排标题。26 项原详情及列表生成回归通过。

新旧 743 个完整包文件的差异为 `common/yzp.scss` 及其清单摘要。实际 CLI 运行时同步后逐字核对受管样式和生成页面。已有工程同步公共运行时后重建 H5 即可，无需改动元数据或数据库。正式 Web 验收留到后续。

### B1282 子表空排序号排在末尾

原 YZP V8 详情生成将未填写排序号的子表置于末尾。Metarill 生成详情时沿用该规则，排序号省略和显式为空均排在已编号的子表之后。已填写的正负整数、0 和兼容的整数字符串按数值排序。同一排序号继续按关系 ID 稳定排序。页签与顺排使用同一序列。

已有工程重新生成受影响的父详情页即可。项目自定义布局、子页父范围和打开方式继续使用现有规则。

基线 `8dfe341b` 在四组生成用例中均把空号提前。修复后 58 项回归通过，包含页签顺序、顺排顺序、空值和省略值、显式 0 和最大整数、父范围及原子页交互。API 和 CLI 严格构建零警告、零错误，平台和示例两轮 225 份已跟踪产物一致。专项 Web 验收留到后续。

## C167 原 H5 个人外观设置

恢复原 V8 的桌面账号菜单、移动 Web「我的」入口和 12 色色板。保存后的配色随当前登录账号回读，选色时即时预览，保存失败恢复到上一次确认的颜色。「恢复默认」保存 `null` 并使用项目默认主色。首次启动和登录事件读取偏好，切回浏览器标签页继续沿用当前值。

平台和生成的完整应用共用 `/api/admin/sys/runtime/appearance`。GET 回传 `enabled` 和 `themeKey`，PUT 接收唯一的 `themeKey` 字段。后端从真实 Web 会话获取账号及原所属后台，用当前账号行锁保存偏好。字段 `yz_manager.appearance_theme_key` 允许为空，由平台和独立包安全基础元数据维护，账号管理页继续沿用原字段配置。

新安装由原自举或结构同步创建字段。已安装的 MySQL 实例升级前需分别核对实际平台库或独立应用库，显式预览并应用 `yz_manager.appearance_theme_key varchar(16) NULL` 的增量变更，确认列已存在再切换宿主。平台选项为 `Metarill:Appearance:Enabled`，独立应用选项为 `Appearance:Enabled`。独立包示例配置默认关闭，启用后账号入口可见。

新生成包带齐 H5 接线。已有工程同步公共运行时及相关配置、页面产物后，参照新版生成包将外观接线合入自己的 `App.vue`、`pages/main/top.vue` 与 `pages/main/my.vue`，保留已有启动逻辑和自定义操作，再重建 H5。定向验证包含 26 项 C#、9 项前端回归、平台与独立宿主严格构建，以及旧管理包三动作实际更新。旧包的三个手写入口和 AppID 配置逐字保留。

HBuilderX 5.34 编译完整管理包后，在隔离 H5 用合成接口核对 1440 像素桌面的 12 色面板、保存和刷新回读，以及 390 像素「我的」入口和恢复项目默认色。正式 Web 与实库验收留到后续。

## C168 原桌面账号操作浮层

沿用原 YZP V8 顶栏组件及账号头像位置。桌面 Web 的菜单锚定在头像下方，支持外部点击关闭、Esc 回焦及方向键、Home、End 和 Enter。修改密码、外观设置、Agent 授权管理和退出复用原有入口及各自的业务条件。

打开菜单时，支持 Agent 的宿主按当前网页登录会话读取 `GET /api/admin/sys/runtime/config`。响应使用原 `R` 包装、`data.agent.enabled` 和 `no-store`。关闭菜单、换登录账号或卸载顶栏后，旧响应不会改变选项；读取失败时保留改密及退出等基础操作。

平台开关为 `Metarill:Agent:Enabled`，独立完整应用为 `Agent:Enabled`，均默认启用。关闭时隐藏授权管理入口，同时拒绝 Agent OAuth、授权管理接口和 Bearer Agent 调用。普通 Web 和其自身登录认证沿用原路径。重新启用后按原有效期及授权状态核验。该开关无需数据库结构变更。

新生成包包含组件、配置读取及顶栏接线。已有工程通过 `sync-runtime` 同步后，参照新版 `pages/main/top.vue` 合入浮层接线并重建 H5。旧完整包的实际同步保留手写顶栏，并核对四份新运行时文件与候选包摘要一致。

25 项前端定向回归通过。37 项 C# 配置、生成及旧包保护用例均有通过证据，包含修正旧 H5 生命周期夹具及 C167 登录样式基线后的两项复验。API、CLI 和独立宿主通过严格构建。HBuilderX 5.34 导出的完整管理包在 1440 像素隔离桌面验证浮层定位、开关重新读取、键盘选择以及原外观入口。正式 Web 业务验收留到后续。

## C169 原页面底色与角色权限返回栏

按原 V8 `514d173d` 恢复 `--yzp-page-bg`，统一页面、桌面列表与详情画布以及移动列表卡片外的底色。顶层业务卡片沿用白色。按原 `b5bac5ff` 在桌面和移动 Web 显示角色权限页返回栏。返回继续经过当前草稿的离开检查。

隔离 Web 在 1440 像素实测列表、详情的浅灰画布和白色卡片，点击角色权限页返回栏能离开。390 像素下再次核对权限页底色和返回栏。原页面及角色工作台定向用例纳入同批 28 项前端回归。

新包已包含两处源头。旧完整管理包通过 `sync-runtime` 与 `generate-all-page` 应用公共样式和固定权限页，校验两份受管权限页与候选一致，保留手写 `App.vue`、顶栏和 AppID。正式 Web 验收留到后续。

## C170 原 V8 公共按钮

将原 V8 `yz-button` 纳入平台与普通、管理完整包的公共运行时。H5 使用原生 `button`，支持普通操作、原生提交或重置、禁用和加载。原图标、主题变体、刷新旋转和普通按钮事件沿用原组件。生成的标准按钮继续使用各自的模板，定制控件可直接使用公共组件。

普通包和管理包通过定制控件实际导入按钮，覆盖打包、依赖闭包、本机更新和源码保护。本批 17 项 C# 生成及更新回归、7 项按钮行为用例通过。生成包使用 HBuilderX 5.34 导出后，隔离 Web 验证了普通点击不会误提交、原生表单点击及空格提交、加载禁用。自动化工具的 Enter 在组件和裸 HTML 对照上均未触发默认提交，留到正式 Web 键盘验收补核。

旧工程可通过运行时同步取得组件。预览发现同名未登记文件时会中止，已有手写源码由开发者核对归属后处理。无需数据库结构变更。

## C174 原列排序归一化

「列排序」继续使用原 `POST /api/admin/custom/index/save_config_columns` 和读取快照时取得的版本。按原 Java `b6d64fb2` 的保存规则，服务端将本次提交的字段按输入值升序排列，同号沿用提交顺序，再写入 `10、20、30…`。页面字段的排序缓存同步为最终序号，复制页面使用实际保存的表字段排序。

同一项目事务负责版本、字段归属和保存。任一字段没有写入，整批字段与缓存一起回滚。原工作台只提交 ID、排序值与快照版本。

修复前，事务用例复现了同号按 ID 回显、直接保存输入值及后项零行后继续提交。修复后元数据 1056 项、原 API 路由及 MCP 注册 3 项、原工作台 Vue 载荷 2 项通过，API 和 CLI 严格构建通过。元数据中 41 项实库用例跳过。正式 Web 与实库验收留到后续。

## C175 列权限批量保存回滚

原列权限工作台的 `POST /api/admin/custom/index/save_config_page_columns` 在同一项目事务内校验版本、整批字段归属和发布依赖。本次实际改动的每个字段均须写入一行。任一行写入失败时，前面的改动一起回滚，接口返回原 `R.code=409`。前端保留当前勾选及原版本供处理冲突。

工作台会提交整页字段。已持久化且等值的标志保留原存储和审计，全部等值时沿用原版本。显式提交的空字符串或数字 `0` 与已存的 `null` 分别处理。

旧基线在后项零行时返回 `200`，并在全部等值时改写版本。修复后用原控制器验证 `409`、回滚、原版本和同一草稿重试。元数据 1058 项、原 API／MCP 3 项和工作台 Vue 3 项通过，API 与 CLI 严格构建通过。41 项实库用例跳过，正式 Web 与实库验收留到后续。

## C180 单表菜单的授权引用和保存回执

2026-12-03，基线 `89a4e3b9`。原 YZP 的菜单工作台和菜单 Service 在删除入口或替换目标页前检查角色导航授权。单表菜单现由原 Web 和 MCP 共用这条检查，在已锁定项目的事务内确认有效菜单引用。被授权的入口仍可改名、移动和排序。撤销导航授权后可改绑或删除，独立页面权限和原页面记录保留。

Web 编辑及删除须确认实际写入。零行回执向工作台报告失败，同一草稿可重试。未改变的表单保留已有数据及版本。基线 6 项分别复现仍有导航授权时删除、改绑，及零行返回成功。修复后角色和菜单事务 38 项、原菜单 API／MCP 5 项通过，均无跳过，API、CLI 严格构建通过。正式 Web 和 MySQL 验收待执行。

## C181 菜单目标版本与功能页角标

2026-12-03，基线 `98552c40`。原 YZP 的菜单快照摘要包含目标页路由和可用能力，数量角标由实际计数端点决定。C# 基线漏掉了生成页所属表名与类型、自定义页名称与路由，并把功能页标成可显示角标。

菜单工作台与配置快捷入口共享补齐后的版本。目标目录变化时旧草稿返回原 `YZP_CONFLICT`，重读后可正常保存。功能页沿原路径直达详情，候选、工作台及导航按实际端点显示能力，Web 和 MCP 拒绝新开启无端点的角标。历史角标值保留在原记录中，回显按实际能力计算。

6 项基线用例分别复现旧版本误保存与功能页角标误报。修复后角色及菜单事务 44 项、原 API／MCP 19 项通过，均无跳过，API、CLI 严格构建通过。正式 Web 和 MySQL 验收待执行。

## C182 独立菜单的父记录范围

2026-12-03，基线 `970c4838`。原 V8 不将需要父记录的子页作为独立菜单候选。C# 的工作台和 MCP 可直接绑定这类页面，配置页快捷创建只检查 `@parent_id` 文本，既会漏过 `@parentId`，也会把同样的字面量当成父记录引用。

工作台候选、Web 和 MCP 新增或改绑、配置页快捷创建共用判断。两种父变量拼写及已配置的父页关系均保留子页限制，合法条件中的固定文字可创建入口。不能解析的旧条件沿用原快捷入口判断，配置保存和生成仍校验条件语法。已有子页入口继续显示和维护，原菜单 ID、授权和页面路由保留。

8 项基线用例复现错误。修复后菜单及角色定向回归 52 项、原 API／MCP 19 项通过，均无跳过，API 和 CLI 严格构建通过。正式 Web 和 MySQL 验收待执行。

## C183 菜单保存的一级分组边界

2026-12-03，基线 `d3e53db1`。原 V8 和已有工作台页面保留一级分组身份，带子项的目录只能留在原分组。C# 保存原先可接受跨组分支、把一级分组移到别处或改成导航页，以及缺少上级的普通入口。

原 Web 与 MCP 的公共保存校验沿用现有单表树，在持久化前拒绝这类请求。Web 收到同时声明一级分组和上级的请求时明确拒绝。组内可继续改名，独立页面允许跨组移动并保留原 ID、页面绑定及导航授权。旧根节点仍可编辑原类型。

基线复现 6 项误保存，合法移动的对照用例已通过。修复后菜单及角色 59 项、原 API／MCP 19 项、原工作台及排序脚本 20 项全部通过，API 和 CLI 严格构建通过。正式浏览器和 MySQL 验收待执行。

## C184 原导航按可见子项保留分组

2026-12-03，基线 `6b6f9354`。原 V8 导航先筛选子项，再决定是否显示一级分组或子目录。C# 平台和生成应用原先会返回没有可访问子项的分组或未授权的空子目录。现按原规则自底向上生成导航。一级分组有可见子项才显示，子目录有可见子项或自身有导航授权即可显示。已有独立一级页面沿用实际授权，页面动作、菜单角标及工作台配置继续走原接口。

平台用实际认证角色复现 2 项，独立 Full 的真实编译模板复现 6 项。修复后菜单及角色 61 项、原 API／MCP 19 项、独立包和更新 182 项、原导航脚本 57 项通过。打包合同逐列比对安全目录与源码，覆盖基线已有的 155 列。API、CLI 和新生成的 BackendOnly 宿主严格构建通过。

从同一旧提交编译 CLI 并生成独占旧包，预览和应用原运行时同步。仅替换独立导航源码、共享元数据源码及包清单三文件，406 份前端文件和本地手写 Service 摘要保持，旧包更新后严格构建通过。正式浏览器和 MySQL 验收待执行。

## C185 自定义页面的所属后台回显

基线 `cd5875be` 的保留平台页已使用原下拉切换后台。列表与详情生成回执缺少 `yzAdminTypeName`，重新生成的详情也漏掉选择名称的赋值。

列表、详情和保存回执复用平台已有的后台名称读取，同批取当前项目的活动后台。外项目、已删除或空后台的名称返回空值。名称属于显示字段，原表单回传仍以后台 ID 保存。重新生成的原详情选择后台时同步显示名称，切换到不同后台才清空原一级菜单。一级菜单沿实际表单后台获取候选，旧请求回执失效。详情组合后台和一级目录名称时，目录只读取一次。

三个基线用例复现了生成页面缺少名称绑定和生成回执缺少名称。修复后 43 项生成、28 项 API 回归通过，含重新生成的原 Vue 和实际生成服务的列表与详情。平台原详情五项前端回归通过，前端全量 498 项通过，一项既有顶栏快照断言失败。API、CLI 严格构建通过，225 份产物连续生成一致。专项 MySQL 和正式浏览器验收后置。

## C186 自定义页面一级菜单引用保护

2026-12-04，基线 `19f51ab0`。原 V8 会保护仍被页面配置引用的一级分组。自定义页面可先保存一级菜单，之后再创建导航入口。Metarill 的菜单工作台和原 MCP 入口原先会将这类分组视为空目录，导致删除分组或将其转到其他后台时留下失效的页面配置。

Web 与 MCP 删除、MCP 更换分组后台均在已有项目锁和写事务中检查同项目的活动自定义页面引用。分组仍可改名，移除页面的一级菜单引用后可继续删除或更换后台。逻辑删除的页面及仍引用其他分组的页面不会阻止操作。已生成页面直接归属后台，其导航关联沿用单表树的子节点检查。本项复用现有字段，升级无需改表或重新生成页面。

三个基线用例复现误操作。修复后菜单及角色 67 项、原 MCP／API 9 项通过，覆盖引用保护、重试、项目锁及逻辑删除过滤。API 和 CLI 严格构建通过。正式浏览器和 MySQL 验收后置。

## C189 当前菜单路径、入口参数与角标

2026-12-05，基线 `082952e3`。原 V8 允许绑定页的菜单携带查询参数和片段，也识别标准页的旧短路径。C# 导航曾丢掉同目标参数，MCP 标准页会读回旧表名或旧类型对应的地址，Web 改绑也未更新兼容地址。

平台、MCP 和生成宿主从当前绑定计算路径。旧入口仍指向同一页面时保留查询与片段。表名变化、列表改为功能页详情或重新绑定目标时，采用当前地址，旧目标上的参数随之失效。改名、排序与移动继续保留入口配置。功能页、自定义页和目录的导航均按实际能力关闭角标。完整包允许同目标的自定义菜单参数，仍拒绝其他路径。

角色工作台的版本继续用原始菜单配置计算。读取草稿与事务内保存使用同一表示，修复 C188 路径兼容值进入只读侧版本后导致的误冲突。已有应用通过原同步运行时更新共享代码和宿主导航模板，无需改表。正式浏览器和 MySQL 验收后置。

72 项菜单和角色、10 项 API／MCP、7 项自定义页元数据及 13 项独立包回归通过。此前误冲突的 13 项角色测试全部恢复。API、CLI 和开发宿主严格构建通过，独立 Web 包用例编译并执行实际导航。生成测试项目按常规构建运行，保留旧用例的可空性警告。

## C191 桌面头像菜单按打开时的会话执行

基线 `16516b03` 中，平台和独立应用的头像菜单打开后，另一标签页更新共享登录状态，旧菜单仍能打开新会话的 Agent 授权页。两处复现都执行了一次旧菜单操作。

平台及新生成 Web 顶栏在菜单打开时记录当前登录会话。点击菜单项时核对会话，每次打开最多派发一次操作，之后关闭浮层。会话变化、菜单关闭或顶栏卸载后，已打开菜单的操作失效。新打开的菜单按当前会话执行，修改密码、外观、授权和退出仍使用原入口。

前端全量 502 项和独立包及运行时 12 项通过。真实生成包执行了切换登录后拒绝旧菜单操作，再打开菜单并进入原改密页。顶栏快照分别核对桌面浮层内的原头像触发器和原生触发器。「我的」外观入口按 C167 单独检查，其余 DOM 和原样式继续比对冻结摘要。API 和 CLI 严格构建通过，225 份产物两轮一致，24 份手写文件逐字核对通过。已有独立应用的顶栏属于手写保护范围，按 C168 的既有方式同步组件并合入新版顶栏接线。正式 Web 验收留到后续。
