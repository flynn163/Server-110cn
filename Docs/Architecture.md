# 五项目与真实边界

游戏服务位于 [Server](../Server/README.md)，使用 C#/.NET 10、Generic Host、原生 TCP、有界 Channel 和 MySQL 8.4/InnoDB。[云端账号网关](../CloudLauncher/Gateway/README.md) 单独构建，负责账号认证和游戏连接接入。SQLite 用于[旧存档迁移与历史回归](Modules/Storage-Sqlite-History.md)。

| 项目 | 责任与实际入口 |
| --- | --- |
| Host | Program、EffectiveConfiguration、TcpServer、Routing、LocalEntryModule；配置、连接、DTO与命令适配 |
| Protocol | PacketCodec、FrameAccumulator、LocalEntryPackets、LauncherCompatibility；字节与字段规则 |
| Game | GameSession、Contracts、LocalEntry、LocalTownRoutes；状态、命令、规则和实际接口 |
| Infrastructure | [MySqlStateStore](../Server/src/Serve100.Infrastructure/Storage/MySqlStateStore.cs) 负责持久化，PvfResourceProvider 提供资源，JsonLinesDiagnosticSink 记录帧诊断 |
| Tests | Cases登记、独立向量、真实TCP、事务/生命周期/入口和外部兼容验证 |

Host引用Protocol/Game/Infrastructure；Infrastructure实现Game接口。Game不引用Protocol或Infrastructure，不直接访问Socket或SQL。

一次普通玩法请求从 [TcpServer](../Server/src/Serve100.Host/TcpServer.cs) 收包开始。Protocol 拆帧解码，Host 从[玩法路由表](../Server/src/Serve100.Host/GameplayRoutes.cs)选择处理器，把协议字段转成命令。命令进入 [GameSession](../Server/src/Serve100.Game/GameSession.cs) 的会话串行队列。需要持久化时，模块准备事务，GameSession 在 COMMIT 前校验并构造结果快照，确定提交后发布，Host 再按协议顺序回复。

| 查找的玩法 | 从这里开始 |
| --- | --- |
| 登录、选角、城镇移动 | [角色入口](Modules/Entry.md)、[城镇](Modules/Town.md) |
| 道具使用、背包、购买 | [507 动作分派](../Server/src/Serve100.Host/LocalItemActionModule.cs)、[疲劳道具](Modules/FatigueItems.md)、[资产](Modules/Assets.md)、[商店](Modules/Commerce.md) |
| 组队、进图、战斗、结算 | [队伍](Modules/Party.md)、[副本](Modules/Dungeon.md)、[战斗](Modules/Combat.md) |
| 任务、技能、公会及其他玩法 | [任务](Modules/Quests.md)、[技能](Modules/Skills.md)、[公会](Modules/Guild.md)、[完整文档索引](README.md) |

共享状态只有一个owner。跨模块修改在同一事务维护不变量；未知提交保留原异常并退休，重连读取实际保存结果。提交后发送失败不撤销数据。长任务取消与资源释放纳入关闭等待。

示例Counter/Adjustment只用于独立测试模式，默认关闭，不作为DNF正式协议。新功能按实际依赖接入，无须新建第二套Socket或状态副本。

新增查询、缓存、批量计算和后台工作按实际用例确定owner、容量、失效、取消与关闭等待。领域合同由Game定义，Infrastructure负责原始资源和存储实现，Host显式装配；不通过全局容器查找依赖，不为单次调用增加空接口、转发包装或另一个项目。资源借用、目录与算法的责任见[Resources](Modules/Resources.md)。

[玩法入口](../Server/src/Serve100.Host/GameplayRoutes.cs)启动时在 [100 版路由](../Server/src/Serve100.Host/Client100GameplayRoutes.cs) 和 [110 版路由](../Server/src/Serve100.Host/Client110GameplayRoutes.cs) 之间选择一次。各自维护注册顺序、可选功能、消息转换和冲突校验。两版继续共用游戏业务和持久化接口，未注册的请求不跨版本重试。

## 自动依赖检查

[ArchitectureTests](../Server/tests/Serve100.Tests/ArchitectureTests.cs)已登记到smoke及现有basic/portable/full，CHECK默认在必要构建后随smoke执行，不增加第六个项目。项目或依赖变化核对这些用例及实际受影响边界，不要求完整basic。检查solution中的五项目集合、各项目显式ProjectReference，以及本次实际DLL的程序集/类型引用；允许依赖如下：

| 调用方 | 可引用的本项目程序集 |
| --- | --- |
| Host | Protocol、Game、Infrastructure |
| Protocol / Game | 无 |
| Infrastructure | Game |
| Tests | Host、Protocol、Game、Infrastructure |

Game与Protocol的编译类型引用禁止Socket和SQL API，包括System.Net.Sockets、System.Data、Microsoft.Data.Sqlite及SQLitePCL。元数据检查覆盖被编译使用的限定名、别名和静态引用，不靠源码关键词；独立构造PE元数据和错误项目声明验证检查器会拒绝违规。

这是构建后的静态依赖门禁，不是95的Roslyn构建分析器。它不检查同程序集内所有业务调用职责，不能发现任意反射/动态装载、未启用条件分支或所有MSBuild导入声明，也不能证明事务、副作用、并发、发布或网络行为正确；这些仍由合同、代码审查及实际回归验证。不得删除登记、跳过失败、放宽依赖或添加违规白名单绕过门禁；新增合法公共边界需先说明职责并同步规范和正反例。

## 公共规则与当前能力

MySQL 行锁、关键提交段、慢连接隔离和延迟测量见[并发、事务与响应延迟](ConcurrencyAndLatency.md)。物品、钱包、容器及奖励的共同约束见[资产接入约束](AssetRules.md)。

数据库结构检查、受支持的升级和恢复流程由[存储模块](Modules/Storage.md)维护。服务端诊断文件按时间或容量轮换，写入与归档边界见 [BoundedLogFile](../Server/src/Serve100.Infrastructure/Diagnostics/BoundedLogFile.cs)。
