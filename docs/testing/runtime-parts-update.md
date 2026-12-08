# 原设备前后端开关的离线更新范围

2026-10-31 的 C64 以 `ca20a60` 为起点，实现分端范围控制。当时原批量入口、设备绑定和前端汇总由后续任务接入。[原批量按钮接线方案](../bulk-runtime-assistant-decision.md)

2026-12-08 核对：后续 C66 已验证完整管理工程的 v2 分端更新，C81 已按批准范围登记设备关联动作。原批量按钮已通过逐项目授权、实际应用及刷新后只读恢复验收。首版最终候选继续按当前验收台账跟踪。[C87 双工程验收](device-runtime-native.md) · [C88 原浏览器验收](device-runtime-browser-native.md) · [首版功能核对](../generation-assistant.md#首版助手与独立管理功能核对)

## 实现范围

原设备项目配置保留is_java/java_path/is_uniapp/uniapp_path。C#完整应用更新器新增固定GenerationRuntimeParts(Backend,Frontend)，只表示两端是否选择，不接受路径列表、SQL或任意动作。

- 普通三个单项目请求仍为v1；新增可选字段为null时不序列化。独立旧字段顺序测试核对请求及计划字节/摘要，不能令原确认或持久记录因新增null字段失效。
- 选择分端时，请求和预览计划明确为v2，且只允许一个sync-runtime动作、至少一端；两bool字段必须明确出现。旧CLI不认识新字段/版本时拒绝，不会静默退回两端更新。
- 原始候选仍按完整可信来源生成和严格校验。预览同时约束新增、替换及删除；未选端的源码和旧归属保留，受保护手写文件/原壳不被覆盖。未启用前端时不补建缺失前端壳。
- 根构建文件及src/后端宿主归后端，frontend/归前端。归属清单作为明确的内部记账项合并，可规范排序；未选端清单的原文件记录保持，不能直接用候选整包清单接管。不能以manifest标签伪装另一端源码写入。
- 应用时按原范围重新预览并核对确认摘要。只读状态查询、持久计划及原事务恢复共用范围检查，v2不是仅在预览界面过滤文件。其他配置/页面依赖仍明确返回，不自动增加动作；认证profile迁移不能借分端运行时完成。

本切片只涉及生成基础设施和测试，未修改原页面、样式、组件、交互、前端生成模板或生成产物，也没有执行数据库结构或数据写入。

## 实际验证

| 验证 | 结果与边界 |
| --- | --- |
| 新分端专项 | 严格29通过、0失败/跳过；实际普通FullApplication双端变更的三种选择，新增/替换/删除、旧归属及随后另一端继续应用、重复空操作、实际离线准备、缺失原壳、配置依赖、真实替换后回滚及独立状态核验；同时覆盖旧v1字节、v2坏封套和重算摘要后的越权计划。 |
| 原更新与管理模式 | 137通过、0失败/跳过，完整运行原LocalGenerationUpdateTests（排除新Runtime_parts）和ManagementGenerationUpdateTests；含原请求、保护、CLI、事务恢复、普通与管理完整工程，37分18秒。管理模式此轮是既有v1回归，不能计为v2分端管理专项已验。 |
| API | 严格89通过、49条件跳过、0失败；包括既有助手队列、原三个生成请求与HTTP边界。未提供实库配置，不能计真实登录/OAuth或MySQL验收。 |
| CLI | 明确从当前源码严格构建，0警告/错误；不以构建代替本机助手实际应用。 |
| 前端/生成产物 | git差异核对无变化；未运行页面再生成，不把此项当作新浏览器/跨端验收。 |

首轮23专项为22通过/1失败：测试把frontend归属清单的规范排序也当作前端源码修改。最终按“源码保持、清单记录保持并可记账”的产品边界排除manifest写入，保留真实文件与归属、后续独立更新和状态/回滚断言，未放宽源码写入范围；新增其他护栏后29全部通过。原失败、后续结果与TRX保留，不改记原失败。

原137项回归长时间占用CPU时，实际核对到13:36、13:38、13:39先后新建不同的管理工程临时目录，证实仍在推进；没有重复启动、终止进程、修改其活读源码或把运行中当作通过，最终正常返回上述结果。未安装诊断工具、抓取进程内存或读取真实配置。

私有证据在E:\git\metarill\.local：runtime-parts-first.log、runtime-parts-second.log、runtime-parts-original-regression.log、runtime-parts-api-final.log、runtime-parts-cli-final.log，以及对应TestResults中的TRX；不提交日志、构建产物或临时工程。

## 升级与后续

无需DDL、数据迁移、回填或前端再生成。API/CLI/Generation依赖需从配套源码完整重编译，不支持单独替换Generation.dll。现有三个单项目按钮继续使用v1协议；批量v2需后续CLI能力声明、设备关联、逐项目真实grant校验及Node助手保留原v2计划的接线，不能重新用不带分端范围的旧preview覆盖计划。

管理完整工程的 v2 离线分端由下列 C66 验证。设备关联批准、真实 Web／OAuth／CLI 应用、原按钮逐项汇总及回执未知恢复已进入后续验收台账。正式最终候选继续跟踪相关组合。[首版功能核对](../generation-assistant.md#首版助手与独立管理功能核对)

## C66：完整管理工程v2离线分端

2026-10-31，起点74e5830。本次只补测试，产品更新器、中间件、原前端/模板与生成产物均未修改。

严格专项5通过、0失败/跳过，持续4分39秒：实际生成两份FullManagementApplication，分别仅后端、仅前端、两端同步；同时核对预览无写入、持久v2计划、实际应用/独立状态、未选端源码与外层/前端两层归属保留、第四份管理来源声明及管理绑定有效、重复空操作、另一端随后独立更新。另两项在所选端实际替换后注入故障，独立更新器证实rolled-back，所有原工程字节及来源身份恢复。

命令：`dotnet test backend/tests/Metarill.Generation.Tests/Metarill.Generation.Tests.csproj -c Release --nologo --disable-build-servers --verbosity quiet -warnaserror --filter FullyQualifiedName~Managed_runtime_parts_`（通过DOTNET_HOST_PATH固定本项目SDK，另输出TRX）。证据：E:\git\metarill\.local\management-runtime-parts.log及TestResults\management-runtime-parts.trx。所有测试正常结束后才编辑本说明；没有重跑上一轮137项，未虚增回归次数。

本次属于离线专项。上轮 `49c6e84` 的 GitHub 两项后端任务被后续推送取消，前端成功。记录时 `74e5830` 的前端成功，两项后端仍在运行。后续设备通道及真实端到端证据见 C81、C87 和 C88。[设备通道批准范围](../device-control-gate-decision.md)
