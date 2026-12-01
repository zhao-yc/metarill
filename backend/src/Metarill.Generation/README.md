# 离线代码生成

执行：`dotnet run --project backend/src/Metarill.Cli -- generate --metadata backend/metadata/demo.json --output backend/generated/demo --namespace Metarill.Demo`。

生成目录需要在宿主项目中包含所有 `.cs`，并引用 `Metarill.Core`、`Metarill.Data` 和 `Microsoft.AspNetCore.App`。宿主注册真实 `IRuntimeAuthorization`、`IIdGenerator`、`DatabaseSession`，然后调用生成命名空间的 `GeneratedRegistration.AddGeneratedServices`。若平台与业务库不同，传入返回宿主管理会话的 `databaseFactory`；同一生成命名空间的 Mapper、Service 始终共享该会话。

- `.g.cs`、生成 Vue 和清单归生成器所有。`.cs` 手写 Service 仅首次创建；可实现 `BeforeSave`、`BeforeDelete` partial 钩子。派生字段应通过 `submittedFields.Add("数据库列名")` 明确加入更新。
- 常量列表/下拉字段的可读 VO 自动补齐 `字段名Show`，原字段保留原值；标签 switch 在生成时编译，未知值显示原文、null 保持空值。展示别名不能写回，和真实字段重名会在写文件前拒绝整批生成。平台及生成应用跟进只需重新生成、编译部署，无元数据回填或 SQL 迁移；手写 partial 不变。
- 普通写入经过页级编辑白名单。省略字段不修改，显式 null 清空；未知字段及系统字段拒绝绑定。审计字段来自真实 actor。
- 可选 `IRecordMutationGuard` 在新增、修改、删除、复制和整批导入的首次父记录/对象锁及写入之前执行；接收已验证身份、固定页面/表名和原事务。平台配置守卫先取得当前已授权项目锁，再进入对象写入；与配置工作台保持项目→对象的顺序。普通宿主未注册守卫时保持原流程。生成 Service 构造器新增可选末尾参数，旧四参手工构造仍兼容；发布须配套更新 Core、生成器、宿主注册和再生成源码，手写 partial 不变。该守卫本身不修改表结构，不能代替独立的索引变更计划。
- `IRecordMutationObserver` 在真实事务提交前执行，异常回滚；文件引用及平台联动可加入同一事务。新增传实际完整实体值，更新传实际已更新值和 id，删除传全实体及删除标志，键为数据库列名。
- 查询范围只接受明确列与身份/父记录参数的等值 AND 条件；其他原生 SQL 拒绝生成，不会静默扩大访问。筛选/排序限定开放字段，空筛选与空排序保持原 YZP 行为。
- 生成器先完成全部元数据、路径、归属、手改与冲突检查，才写入文件。`.metarill-generation.json` 保留摘要，不含连接信息；失败回滚触碰过的原文件。输出禁止通过目录联接或符号链接。
- 前端模板复用现有 `common/yzp`、uni-ui、文件库和定制组件，生成 `pages.generated.json` 供工程集成；不覆盖宿主自有 `pages.json`、应用入口或运行时。
- `generation-capabilities.json` 和 CLI 警告明确列出未接入的控件及关系，前端按只读保护。特殊 SQL、函数表、视图、复杂权限、聚合统计及定制导入不因代码编译成功而视为已支持；需逐项实现和真实验收。

回归命令：`dotnet test backend/tests/Metarill.Generation.Tests`。测试包含真实生成产物引用 Data 编译、JSON 字段存在性/数组协议、常量展示及授权拒绝；不连接本机数据库。设置 `METARILL_TEST_SETTINGS` 后，可选独立包 MySQL 导出测试只连接核对后的 Server-200 隔离业务库；缺少配置明确跳过。SQL 性能及多端设备验收另行完成。

## 复制、导入与导出

- 复制沿用 `POST copy/{id}`，检查独立复制权限，保留业务值但重建主键与审计，不复制子表；观察者按新记录创建执行。
- 普通导入沿用 `POST importDatas{pageId}` 和 `{requestJson:[{中文标题:单元格值}],parentId}`。未知列、系统列、只读列和Excel覆盖父键均拒绝；常量、日期及文件JSON数组规范化后复用标准Create/Update规则。全批次同事务，错误附行列。`OverWriteByFirstColumn`只在当前页面范围内唯一匹配，不会跨项目覆盖。
- 明确的单值或多值关联在新增、修改、复制、导入前检查目标存在、逻辑删除及项目归属；修改只检查实际提交的关系字段。仅显式global元数据可跨当前项目范围，不接受请求参数放宽。
- 导出沿用 `POST initExport` 返回票据。生成方法复用范围和筛选、固定list/edit投影，关系名称批量补全，64位整数输出文本；宿主实现 `IPageExportService` 负责Excel资源和 `/admin/sys/export/export?exportId=...` 下载。
- 定制导入及尚无安全候选规则的复杂关系会明确拒绝，不会退回裸表查询。数据库整批回滚及Excel票据下载需要在集成服务器继续验收。

## 独立应用包

执行：`dotnet run --project backend/src/Metarill.Cli -- package --metadata backend/metadata/demo.json --output .local/demo-application --namespace Example.Demo --source-root .`。

`ApplicationPackager.Create(catalog, outputDirectory, rootNamespace, sourceRoot)` 返回 `ApplicationPackageResult`（Files、MetadataSha256、RedactedPaths、Warnings）。HTTP 宿主必须由管理员配置可信 sourceRoot，不能让请求任意指定服务器源码路径。输出目录必须不存在或为空，失败清理临时目录，不覆盖既有项目。

包包含独立 ASP.NET Core 工程、Core/Data/Exports/Files 源码、元数据、生成代码、固定 SDK 和直接依赖版本；首次 restore 生成传递依赖锁文件。仅复制允许的源码/工程，不复制 `.local`、bin/obj、配置或凭据。已知敏感配置键递归剔除，密码等敏感列保留定义并清空默认值。所有文本与归属 JSON 固定 LF；相同输入重复打包逐字节一致，跨操作系统仍需 CI 对照验证。

默认拒绝匿名 API；仅已完成且标记 PUBLIC 的文件内容提供匿名 GET/HEAD。仅 Development 环境显式配置账号密码可启用开发会话，项目由包内元数据固定；正式认证通过同程序集 HostCustomization partial 替换。正常启动不执行 DDL，结构预览/执行必须使用显式命令。标准 XLSX 导出与私有票据下载随包提供，复用平台同一个 Metarill.Exports 工程，保留读取前门禁、账号/项目隔离、限额与到期清理。本地文件库复用平台同一个 Metarill.Files 工程，基础三表随包纳入显式结构同步，引用与业务 CRUD 共用原事务。Agent、完整 uni-app 工程不随包提供，不能宣称这些能力已经独立化。

本轮已用独立业务测试库验证包内宿主的 CRUD、复制、部分更新、系统字段拒绝、服务端项目隔离、退出和到期会话失效；显式结构预览无差异且未执行 DDL。自动测试额外验证完整包从自身 Core/Data/Exports/Files 工程编译、敏感值剔除、原子打包，以及无数据库固定投影的真实 HTTP 下载；可选 StandaloneExportMySqlTests 另在严格隔离的 metarill_business_test 库通过唯一随机表验证真实生成页新增、name 筛选导出、长编号文本、超限无部分文件和下载认证，缺少 METARILL_TEST_SETTINGS 时明确跳过；这些结果不代表复杂关系、其他数据库和前端设备验收。

导出 Controller/Service 需与新的 Core/Runtime 同步再生成：Controller 将延迟准备委托交给 `IPageExportService`；服务端传入行数上限，SQL最多读取上限加一条并显式拒绝超限，不静默截断。自定义导出实现未接入新重载时默认拒绝，不提前读取数据库。

文件基础设施独立包：`node tools/metadata/derive-files.mjs` 从 `backend/metadata/platform.json` 生成 `backend/metadata/files.json`，`--check` 只核对漂移，CI 在生成前执行核对。修改文件基础表元数据后必须重新派生并一并提交，不手写第二套结构。独立包携带 Core/Data/Exports/Files 源码、文件基础元数据、共享文件 Controller 和观察者；结构 CLI 合并物理模型，正常启动不自动建表。相同基础物理定义仅在无业务页面暴露时去重；保留表名及标识冲突提前失败。


## 生成类型的手写扩展

Entity、页级DTO/VO、Mapper、Service、Controller及导入请求均支持同程序集`partial`。生成的`.g.cs`继续归元数据所有；在同一命名空间另建`.Extension.cs`编写方法，重复生成与本地页面更新保留这些非归属文件。Service原手写壳仍只首次创建，继续实现`BeforeSave`、`BeforeDelete`；不再生成空转Business。

### 原分页查询前钩子

页面开启「列表查询前」后，可在同表 Service 的手写文件中实现 `partial void BeforePageQuery(string pageId, RuntimeActor actor, PageRequest request)`。在方法内可按页面和已认证账号调整该页开放的筛选、排序及分页参数。生成 Controller 在页面授权后执行一次钩子，分页结果及页脚统计共用同一份处理后的请求。项目和固定查询范围继续由服务端绑定，改变请求的父标识会被拒绝。独立 `/count` 和 Excel 沿用各自的原查询入口。关闭配置后，已有手写实现仍能随生成代码编译。

B968 在基线 `6f8b1da7` 复现冗余和非冗余分页缺少钩子。修复后验证实际生成 Service 和 Controller、页面授权顺序、请求复制、父范围拒绝以及关闭后保留手写代码。46 项定向回归通过，CLI 与 API 严格编译通过。相邻旧多选排序断言在该基线同样失败，作为独立历史项保留。平台和示例的 215 个文件连续再生成逐字一致。专项 MySQL 实库待验。

### 原详情返回前钩子

页面开启原设置「详情页查询前」后，Service 手写文件可实现 `partial void BeforePageReturn(string pageId, RuntimeActor actor, string? parentId, 本表实体类型 entity)`。钩子在按页面权限和记录范围找到实体后执行。原详情按调整后的已发布字段生成 VO，常量标签在钩子之后按返回值计算。非冗余详情只从固定查询的发布字段构造实体，对返回字段的调整作用于当前响应副本。记录身份、项目、父范围及精确权限字段仍由生成代码保护。写入回执使用实际持久值，普通查询关闭该设置时仍可保留已有手写实现。

B969 在生成 Controller 中验证了未授权和未找到记录、主键修改拒绝、常量标签变化、隐藏字段隔离和手写文件保护。23 项生成与 15 项元数据回归通过，包含非冗余的固定联接和 MCP 新建／更新。CLI 和 API 严格编译通过，平台与示例 215 个文件两轮生成逐字相同。专项 MySQL 实库待验。

### 表级写后钩子

原 v8 表级生命周期在 C# 中对应手写 Service partial 的 `AfterAdd`、`AfterSave` 和 `AfterDelete`。新增和复制先执行 `AfterAdd`，再执行 `AfterSave`。修改有实际写入时执行 `AfterSave`，删除成功后执行 `AfterDelete`。标准 Excel 的新增及覆盖沿用同一流程。钩子收到页面、真实账号和本次写入的强类型实体副本，新增的两个钩子共用副本。内存调整不会改变标准回执和文件引用观察者的输入。

钩子参数中的 `ref Task? work` 用于返回异步处理任务。生成 Service 等待该任务后才继续观察者和事务提交。异步读写同库时复用当前 Service 的 `session`，由同一事务负责回滚。实现 `AfterAdd` 或 `AfterSave` 的表在追加导入时逐行执行钩子。

B970 的 31 项定向回归覆盖真实生成 Service 的执行顺序、异步等待、回执隔离、Excel 第二行失败后的整批回滚和二进制字段兼容。CLI 和 API 严格编译通过，平台与示例 215 个文件两轮生成逐字相同。专项 MySQL 实库待验。

### 保存前后的旧记录

手写 Service 可以为 `BeforeSave` 和 `AfterSave` 选择带 `originalEntity` 的 partial 重载。普通修改、业务按钮修改及标准 Excel 覆盖都从当前事务内经过授权并锁定的行取旧值。新增、复制及标准 Excel 追加的 `originalEntity` 为 `null`。同一 Service 同时实现两种签名时，先调用原签名。

保存前可以修改当前待写实体，并用 `submittedFields` 明确追加需要落库的列。原记录的主键保持固定。保存后收到独立的新旧实体副本和本次纳入写入的列集合，`work` 仍由 Service 在同一事务中等待。旧值快照独立于待写实体，保存前后各自使用的副本也相互独立，包含可变二进制列。

### 实体变更订阅

手写 Business 可以实现 `IRecordChangeSubscriber<TEntity>`，在宿主配置中登记具体订阅类型和稳定 ID。注册在 `builder.Build()` 前完成，必要订阅声明由宿主独立维护。平台和独立包启动时均校验声明，业务订阅留到实际变更时才从当前作用域解析。

```csharp
builder.Services.AddScoped<CustomerChangeSubscriber>();
builder.Services.AddSingleton(RecordChangeSubscription.For<Customer, CustomerChangeSubscriber>(
    "customer.after-save", RecordMutationOperation.Create, RecordMutationOperation.Update));
builder.Services.AddSingleton(new RequiredRecordChangeSubscription(
    "customer.after-save", typeof(Customer), [RecordMutationOperation.Create, RecordMutationOperation.Update]));
```

标准新增、修改和删除在实际写入、表级钩子和文件引用等观察者完成后，提交前按实体类型和操作等待订阅。复制按新增通知，标准 Excel 逐行通知，任一行失败则整批回滚。旧值取自授权和锁定的原行，新值由同事务按主键回读。每次访问 `Before` 或 `After` 得到独立的元数据持久化字段副本，更新事件的 `UpdatedFields` 使用本次写入的数据库列名。只有匹配的操作才读取快照。

同一订阅在当前调用链重复处理同一实体和主键会失败。确需派生回写时，在最小服务端范围调用 `RecordChangePublisher.WithoutSubscriberAsync` 指定稳定 ID。同事务中的其他订阅仍逐项执行。业务写入沿用原 Service 和授权，事件只供服务端使用。

页级DTO/VO、Mapper、Controller保留`sealed`，`partial`只拆分同一个类型；手写文件不要重复生成属性、基类或主构造函数。Mapper/Controller的主构造函数仍仅由生成文件声明，其他分部可访问其参数及生成的private成员。Controller辅助方法加`[NonAction]`，公开业务动作仍需明确路由和权限；DTO/VO扩展属性会影响JSON协议，辅助值按需使用`[JsonIgnore]`，实体非持久化属性需明确`[Column(IsIgnore=true)]`。不通过手改生成属性调整数据库或标准接口。

已生成工程跟进时更新生成器、重新生成并编译；无需SQL迁移或元数据回填。公开完整包的其他能力门槛不因partial声明解除。
