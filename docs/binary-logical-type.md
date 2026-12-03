# binary 逻辑字段：生成与离线验收

日期：2026-10-30；起点 1a8f4a5，本任务同提交。对应进度 C42。仅接通明确声明为 binary 的字段；既有 string、文件库、图片控件和原前端不改变。

## 合同与实现

- Entity／DTO／VO 使用 byte[]?，HTTP／Agent／MCP 的字段文本采用 System.Text.Json 原生 Base64。请求 schema 表示为字符串及 Base64 编码，不再错误描述为整数数组。
- 部分更新继续使用 Optional：省略保持原值，显式 null 清空，空字符串表示零字节。禁止用 JSON 整数数组、无效编码或任意对象绕过输入合同。
- Service 在手写 BeforeSave 后按实际字节数校验；超过配置长度即回滚，不依赖驱动截断，也不按 Base64 字符数计算。数据库 NOT NULL 与页面必填保持独立：前者拒绝 null，后者另拒绝零字节。
- 普通生成筛选保留原空筛选处理，非空单值／IN 使用字节参数；非冗余读取同样按已发布 logical binary 接收 byte[]，不得使用文本 LIKE；冻结时复制可变字节数组，调用方后续改写不能影响 COUNT／明细绑定。基础设施 SqlRowStore 也保留 null、空字节与原生 byte[]。
- MySQL 的未填长度映射为 longblob，整数长度映射为 varbinary(n)，只有空白字符时沿用 varbinary(255)。长度也可明确选择 tinyblob、blob、mediumblob 或 longblob。结构反查草案继续使用逻辑 binary，记录实际容量。
- 原 C# Excel 写出器已经将 byte[] 输出为 Base64 文本；本任务接通生成字段和导入解析。导入错误采用固定中文分类，不回显原值或底层异常。没有把二进制值改为图片。
- 当前候选包必须包含 BinaryFieldValue 源码；旧目标允许预览升级，但须显式同步运行时，保护手写 partial，不能删掉文件及清单条目绕过完整性检查。

原 Java 生成类型映射没有明确的 binary 分支，落入 String；其通用 Excel 写出器的 byte[] 图片分支不能证明普通 binary 字段已经完整往返。本任务没有自动迁移旧项目、改变原字符串字段或宣称所有旧二进制输入均等价。

## 已知边界

- 基础批次 e11ee13 曾在生成前拒绝非空数据库默认值；C44 已接通 [非空 Base64 默认的离线双向合同](binary-default-values.md)。非空默认已通过原 HTTP／XLSX 实库验收。V1346 补齐零字节默认的 MySQL DDL、字节读回及反查草案往返。
- JSON 省略／null／零字节已经分离。原 XLSX 空单元格及原前端解析可能不能区分 null 和空字节，未引入新标记或改变列／交互，整文件空值往返仍待原链路实测。
- 非空参数的离线 SQL／绑定不代表真实 MySQL 持久化、排序规则、BLOB/VARBINARY 不同长度和 SQL mode 已通过。
- 基础批次未解除派生二进制关系名称、级联和维护回填限制。项目内普通联接副本的后续支持见 [B1046 二进制回填](relation-maintenance.md#b1046-普通联接二进制副本的传播和回填)。原控件沿用既有二进制输入协议。
- B102 跨表 Excel 待批固定包和 C38 TIME 待批固定包未修改，不消费其授权，也不以本轮回归替代其正式验收。

## 验证记录

详细日志和 TRX 保存在本机 .local/binary-values-20261030；最初基础合同和生成样本记录保存在 .local/cross-table-excel-native-preparation-20261030。

- 基础 Base64／schema 合同 14 项通过。
- 首轮生成测试的引用和编译器入口拼写错误已修正，不计业务失败。
- 生成／升级首批 10 项通过；真实 DTO、Service、导入解析、省略/null/空字节、手写超限回滚、普通 SQL、非冗余筛选及手写文件保护已执行，写入传输为明确离线替身。
- 适配器专项复现一项标量白名单遗漏（4 通过／1 失败），补齐后 Data 全模块 1201 通过／23 实库跳过；Metadata 全模块 408 通过／25 实库跳过。
- 最终相关生成／升级／相邻 double、time 共 17 项通过，零跳过；包含独立完整应用从包内源码 restore／严格 build。补可变字节快照后 Data 再次 1201／23 实库跳过，二进制 4 项（含完整包）再验通过；这些与前述计数有重叠，不相加为覆盖总数。
- Agent 全模块 386 通过／25 实库跳过。Exports 首轮暴露已有容量超时；精确原因和修复见 [容量锁记录](testing/export-capacity-lock.md)，最终 Exports 全模块 29 项通过，零跳过。
- CLI、API、Generation.Tests 严格 Release 构建均零警告／零错误。两轮正式 CLI 生成平台／示例并执行原三项前端同步后，215 个后端产物（含 24 个手写 partial）和 492 个原前端文件逐字保持。
- B102 check-only 核验冻结摘要保持，授权仍 pending／租约 not-started，内部子进程 0，无数据库写入；本轮不执行正式样本。
- 完整包仅证明离线装配及编译。本轮无正式身份、浏览器、真机、数据库持久化或性能验收，不由上述结果替代。

首版 MySQL 总验收、原浏览器／真机及与 Java 同条件性能不因本行进入完成状态。

## V490 真实持久化与原 XLSX

Server-200 的完整独立应用已通过 VARBINARY／BLOB 默认、真实普通账号 HTTP、字段省略／null／零字节、原 XLSX／SheetJS 回导、整批回滚及重启。真实 MySQL 复现并修复默认快照截断，导入超长字节也已按本列输入分类返回。null 单元格沿原解析器省略，重建时使用默认。详细范围及剩余限制见 [V490](testing/binary-persistence-v490.md)。
