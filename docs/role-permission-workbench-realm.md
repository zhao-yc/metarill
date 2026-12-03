# 角色工作台身份后台与原V8入口

本切片保留原URL、JSON、组件、交互和表结构，修复工作台身份范围、目录及revision，并恢复原V8的工作台动作授权。它不接角色复选控件，不关闭角色Gap，不开放其它平台配置页或Agent审批。

## 原行为证据与目标范围

旧YZP的 `backend/yzp/src/main/java/com/yinzon/yzp/runtime/permission/management/YzpPermissionManagementBusiness.java` 中，roles（29–35行）取真实manager后台并要求`is_query`；snapshot（39–44行）要求目标真实role后台的查询权；role（137–142行）明确拒绝目标role与manager不同后台。目录（106–108行）由目标role后台推导，不由客户端workspace推导。

同目录 `YzpPermissionAccess.java` 的29–48行先检查相同真实后台，再允许本后台super；普通账号须有该后台实际角色配置页的对应动作或`is_all`。原Workbench不要求操作者是平台全局超级管理员，也没有平台super选择其他workspace就能管理其他principal后台的例外。

因此操作人的身份后台与目标角色概念分别验证：实际账号→实际后台→实际项目建立principal；请求仅定位真实role，role→实际admin→project推导target并核对同principal。账号/角色兼容project列、客户端selectedProject及formParameters不作为授权。目录只包含target后台的菜单、页面和其按钮，同项目另一后台也不参与。

## 当前工作台入口

- `roles`和`snapshot`要求原`is_query`，`save`要求原`is_update`；同后台super按原规则绕过角色页资源授予。
- 普通账号只有已发布、同realm、实际表为`yz_role`的角色页动作或`is_all`才能授权。其它页面、跨后台页、未发布页及内部污染的permission字符串均不能冒充角色管理权。
- 工作台已移除迁移期间的`RequireAdministrator`门槛。它不修改全局`HttpRuntimeAuthorization`或Agent控制面，业务super的`Actor.IsAdministrator`仍为false。
- 保存回执由内部snapshot构造，不在已经提交后另调用查询鉴权；只有修改权而无查询权的合法原API不会产生“写成功却返回无权”。
- 原请求仍是GET roles、POST snapshot `{roleId}`、POST save `{roleId,revision,grants}`，长ID和RESOURCE响应结构不变。超级目标角色的资源授权只读规则沿用现有实现，不改变绑定super或role.isSuper的最终用户规则。

保存仍使用原事务和项目锁，新增授权行归真实target项目。revision包括角色ID/admin/super/scope、实际角色表归属及同后台菜单/页面/按钮目录与授权源行；变化使旧草稿冲突，摘要不输出SQL、连接或密码。

## 验证与未完成边界

离线测试执行真实AuthenticationService、RolePermissionBusiness、MetadataRepository和SqlRowStore，固定内存传输不联网。原query正例、普通update/is_all、业务同后台super，以及认证后实际账号后台变化五个反例在修复前全部失败。新增普通无权、其它页面/跨realm污染、修改无查询、工作区不换身份等正反验证；没有把普通夹具改成super以绕过权限。

旧API实库fixture原先由平台身份在Demo workspace管理Demo后台role，与原V8硬性同后台规则矛盾。现在为授予/撤销方建立真实Demo后台super账号，保留原“授读权→普通能读不能写→菜单不授读→撤权”完整断言，另明确平台super切Demo仍拒管理Demo角色。只清理本测试唯一ID归属的账号、角色、授权和会话；实库执行须等待Server-200独占窗口，不能将源码修正或离线测试冒充HTTP/MySQL通过。

尚未完成项目→后台预锁协调器及锁后session/operator/role/permission/目录current-read。现普通SELECT在MySQL RR事务中仍可能读旧快照，不能据此声称中途撤权或真实并发已安全。角色/账号标准CRUD的迁移暂态门禁仍待B按用户确认的原页权限恢复，不是最终增加的超级门槛。其它config写和工作台的中途撤权亦未在本片证明；工作区设备矩阵不在范围。本轮无schema变化、无实库/HBuilderX/浏览器验收，也不声称性能不变。

## C177 表类型变化后保护角色授权草稿

2026-12-03，基线 `9b77b06b`。B869 的「复制」和「导入」只针对普通记录表。将其改成视图或功能表时，这两个动作会从角色工作台移除，原版本摘要却只看到未变化的页面开关。两个基线用例均复现了持旧版本提交整份草稿时误报成功，并覆盖旧授权。

现在版本摘要记录因表类型失去复制或导入动作的页面。快照和保存均从各自事务目录计算，旧草稿返回原 `YZP_CONFLICT`，保留已有授权。重新读取后可按更新过的动作提交。普通记录页的版本摘要格式沿用原合同。

Agent 583 项通过、25 项条件跳过，安全核心 182 项通过、1 项条件跳过，API 和 CLI 严格构建均通过。Agent 原有 6 个失败用例已对齐当前发布页参数、自定义页面与按钮的锁读，以及文本导入方式的类型合同。专项实库和浏览器验收待执行。

## C178 新配置页面的角色授权保存

2026-12-03，基线 `9fbea121`。原 YZP 的角色工作台根据当前后台配置页的 `configTableId` 加载关联表，在保存时用相同范围锁读。C# 工作台读快照时也能展示新表页面，但保存的安全目录只读已发布表。新表页面开启复制或导入后，读取与保存得到的动作目录不同，未过期的草稿也会报 `YZP_CONFLICT`。

保存复用原身份、项目、后台与事务证明，只补读该后台已经锁定的页面所引用、且属于同项目的表。新增页面可在生成发布前保存查询、复制与导入授权，回执与后续快照使用同一版本摘要。关联表移除或转出项目会拒绝草稿并保留现有授权。实际登录按当前已发布目录生效。

角色工作台及协调器 76 项、生成的独立应用权限及事务目录 35 项通过，均无条件跳过。API、CLI 和测试中生成的独立应用宿主严格构建通过。正式 Web 和 MySQL 验收待执行。

## C179 角色授权撤销的批量保存回执

2026-12-03，基线 `0167dacb`。原 Java 工作台在独立授权写入失败时拒绝保存。C# 工作台替换授权时曾忽略撤销旧授权的写入回执。离线夹具模拟第二条旧授权影响 0 行，基线仍返回成功，留下本应撤销的权限。

工作台现在逐条确认撤销。任一旧授权未写入就返回原 `YZP_CONFLICT`，事务恢复前面已撤销的授权，随后可以重新保存。定向用例核对原授权逐条回滚、新授权未写入、重试后实际读取的账号权限与保存回执一致。

Agent 585 项通过、25 项条件跳过，安全核心 182 项通过、1 项条件跳过，API、CLI 严格构建通过。正式 Web 和 MySQL 验收待执行。
