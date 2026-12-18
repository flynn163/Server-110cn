# 公共框架合同

依赖图见[Architecture](../Architecture.md)。关键接口在[Contracts](../../Server/src/Serve100.Game/Contracts.cs)，状态发布在[GameSession](../../Server/src/Serve100.Game/GameSession.cs)，连接在[TcpServer](../../Server/src/Serve100.Host/TcpServer.cs)。

## 请求到回复

Host收完整帧，Protocol验证长度/校验并解析DTO，适配为SessionCommand，进入GameSession有界串行队列。ICommandExecutor读取CommandContext的owner快照，产生CommandEffect及实际模块结果。

IPreparedCommandEffect.Success在持久化提交前完成材料化；Commit返回null代表确定已提交，返回失败Effect代表确定未提交且无发布状态，意外异常表示未知提交。成功状态通过IModuleOutcome.StateChanges在同一ImmutableDictionary中一次发布。发送使用已提交结果，不重新执行业务。

命令等待与会话关闭同时完成时，已经完成的成功结果或原始故障优先于等待取消，避免把已发布提交误判为未执行。未完成及已取消的命令不因此视为成功；跨会话准入需要自行等待已排队命令的最终结果，并按实际 RunId 补偿。

模块状态只有一个owner，同一费用/资产/进度写入属于一个prepared事务。角色或账号的epoch/revision继续在存储核对。长任务取消后不允许迟到effect发布；退出等待所有持有资源的工作与重复Dispose。

TCP对端断线监测使用一字节异步Peek，只以非空缓冲读取返回0确认EOF，不用Poll与Available的两次状态观察判断关闭。接收泵仍是唯一字节消费者；Peek看到待读数据时按50ms节拍重试，接收队列阻塞而socket数据已读空时，真正的FIN仍能取消原owner及在途命令。关闭会取消待完成Peek并等待监测、收发、分派、owner及生命周期释放。

频道连接在生命周期初始化期间断开时，会话可能先于 TCP 取消令牌完成关闭。初始化返回后，连接目录在同一把锁内核对绑定和注册。仅当本目录的频道绑定已退役、注册已移除、会话已停用且正常结束时，TCP 跳过准入和分派，继续常规关闭清理。公开的 `Admit` 仍严格拒绝退役绑定。重复准入、目录归属错误、游戏账号或频道不匹配仍按原规则报错。

110CN 公共城镇向其他连接排队的入场、移动及换装通知，在发送时复核双方的角色、账号 epoch、选角代次、频道、区域及队伍或攻坚队范围。换装刷新（N2 mode 0）沿用同区域聊天的可见范围，任一方尚未在大厅落位时不向对方广播。同区走动不影响刷新，重选同一角色后丢弃先前排队的外观。离场只要求原接收方仍有效，允许已退出的角色清除原模型。发送泵只合并同角色、同类型的普通中途走步，保留停步和带动作状态或参数的通知。角色移除会中断该角色的合并，场景切换、压缩消息及有回执或完成回调的消息也会中断合并。

## 注册与扩展

IFrameHandler和RouteContext只适配，不直接操作SQL；RouteRegistry按transport、direction、class、opcode唯一注册，重复键启动即失败。Protocol与Game各自独立；Game不能引用Host/Protocol/Infrastructure、Socket或SQLite。CHECK.bat默认执行文件边界、必要构建和smoke，包含五项目及实际DLL依赖检查；框架变化按影响选择对应组或用例，并扩展实际受影响调用方，完整basic显式按需执行。具体能力与限制见[自动依赖检查](../Architecture.md#自动依赖检查)。同程序集内的调用职责及运行行为仍需代码审查和回归确认。

新增锁、长规划、临时占用、公共投递或后台工作遵循[并发规范](../ConcurrencyAndLatency.md)，明确快照、资格复验、容量、取消及关闭等待。沿既有串行队列和发送机制扩展，不能以第二套状态、无界任务或提前ACK降低局部耗时。

Counter/Adjustment是默认关闭的测试模块，仅独立测试库、临时回环端口，class0xFE不属于正式DNF协议。未接入玩法的基础观察入口只记录PENDING；启用本地账号时16/37由[Dungeon](Dungeon.md)实际路由接管，19由[Assets](Assets.md)与[SpecialAssets](SpecialAssets.md)处理普通与特殊物品。商务、技能、任务和复活模块包装既有副本/角色executor，使用同一GameSession和SqliteStateStore及共同prepared事务；恢复期间由统一屏障等待真实城镇确认。没有本地账号模块时仍保留证据观察，其他缺失玩法不返回虚构成功。

新增功能用[模块合同](../Templates/ModuleContract.md)，声明状态、实际接口、事务、重复语义和调用方；不为小功能增加空接口平台或第六个项目。现有套件与组合验证范围见[Testing](../Testing.md)。
