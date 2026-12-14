# 第三方来源与通知

顶层许可待定，见[LICENSE_STATUS](LICENSE_STATUS.md)。本说明记录来源，不授予整个工程或外部资源的新许可。

| 内容 | 来源/署名 | 已有许可与处理 |
| --- | --- | --- |
| 服务端和框架源码来源 | 整理自本项目私有开发快照6e8ab067e3bf7788d656c84ef28ee835fe5ca7f0；可核实旧来源贡献包括enoughnow与hongye | 不改署为整理者原创；整仓授权与贡献范围待维护者落实 |
| NativePvf100 | 原来源记录为DNF-100CN-PVF / DNF-100CNGM；原署名Copyright (c) 2026 rewio | 保留[原LICENSE](Server/src/Serve100.Infrastructure/Resources/NativePvf100/LICENSE)、SOURCE-SHA256与实际代码；子许可不覆盖外部profile和游戏资产 |
| .NET、NuGet依赖 | 以实际csproj和还原依赖为准 | 各组件继续适用各自条款，二进制分发另核对通知 |
| Iced 1.21.0 | [icedland/iced](https://github.com/icedland/iced/tree/601c40570d6c986c8e1a6a2e483dd2fdf5ade552)，iced project and contributors | 未改动的 NuGet 包，用于启动器的 x64 系统入口指令解码与重定位；保留 [MIT 许可](Licenses/Iced-MIT.txt) |
| DNF100Launcher、ResourceCompatibility | 本项目历史 `Serve100/Patch/Launcher` 与 `ClientCompatibility/TexturePaths100` 开发源码；后续修改位于 `ClientTools` | 保留来源和版本限定，沿用顶层许可待定边界；不包含客户端、原始证据或游戏资产，不将生成机器码的迁入视为新增授权 |

初始公开整理保留当时运行实现并调整配置示例、文档和测试样本组织；随后新增格兰入口/普通首房间加载与已保存单武器投影。初始来源对照及后续代码基线在[SourceOrigin](Docs/SourceOrigin.json)中登记，当前文件摘要见交付清单。新仓库不携带原Git对象或完整私有历史，但仍保留必要来源与署名。

增加第三方代码时记录实际来源、版本、改动和许可范围，不由邻近MIT推导所有文件的许可。

PVF缓存与加载协调参考Serve100提交fd59e68的Server/Serve100/GameWorld/ResourceReadCache.cs、ResourceCatalog.cs和NativePvf100/PvfArchive.cs，在本仓库Infrastructure内适配固定归档身份、Provider读租约、每调用读取预算及关闭排空。具体来源摘要和本地变更见[NativePvf100说明](Server/src/Serve100.Infrastructure/Resources/NativePvf100/README.md)及其SOURCE-SHA256。该参考沿用本项目既有来源与许可待定边界，不把这些工程适配归为原上游pin代码，也不从NativePvf100子目录许可推导新增缓存或整仓许可。

二进制发布保留 .NET 运行时通知、NuGet 依赖元数据和 MySqlConnector 2.6.2 的 MIT 许可及 Bradley Grainger 的原署名。许可取自 NuGet 包声明的上游提交。[随包许可](Licenses/MySqlConnector-MIT.txt) · [上游原文](https://github.com/mysql-net/MySqlConnector/blob/775689bb3e1ab55d16171e0795264fa746e364c4/LICENSE)

离线旧库工具及历史测试仍使用 SQLitePCLRaw。相关许可见 [Apache-2.0](Licenses/Apache-2.0.txt)。

## 配套运行资源

当前Git仅交付Server/Data/resource-manifest.json中IncludedInGit=true的频道脚本、sk.dat和资源解码配置；Script.pvf排除于Git，保留为用户自行提供的本地只读输入，大小与SHA256仍受清单校验。PVF及sk.dat原样取自匹配客户端；另两项取自已验证可运行的服务端配套资料。此前含四资源的交接包属于历史范围，当前本地程序发布工具仍可校验并携带四个输入，本次Git调整未更改历史包。保留其现有来源，不将它们署名为整理者原创，也不声称子目录源码许可覆盖这些资源。精确来源与范围见[BundledResources](Docs/BundledResources.md)。

## A21 印章掉落算法适配

觉醒印章目录中的世界权重抽样、独立直接物品抽样及三步 LCG 参考 ServerS4A21（86JP-main-1）提交 `2396e28` 的 `Server/DfoServer/Game/Dungeon/WorldDropSystem.cs`、`IndependentDropSystem.cs`、`DnfLcg.cs`、`DropGenerator.cs` 及 `GameWorld/IndependentDropDefinitionCatalog.cs`。原署名 Copyright (c) 2026 rewio，保留完整 [MIT 许可](Licenses/ServerS4A21-MIT.txt)。

本仓库适配位于 `Server/src/Serve100.Infrastructure/Resources/LocalAwakeningMaterialDropCatalog.cs` 及同目录印章资源辅助文件：增加本版 PVF 替换段解析、仅两种印章的投影、启动前不可变快照、稳定事件随机种子和既有事务接入。它是参考算法移植，不是匹配 100 客户端原生服务端源码，也不扩展到全部物品掉落或整个工程的许可。

## A21 剧情经验语义参考

普通副本难度倍率及剧情任务资格、按难度选择经验百分比的语义参考 ServerS4A21 提交 `04e04b43c65c464a9f48833dcaa5d06725342919` 的 `Server/DfoServer/Game/Dungeon/DungeonExperienceCalculator.cs`、`Server/DfoServer/Game/Quests/QuestCompletionExperienceBonusPolicy.cs` 和 `Tool/PvfLib/Models/DungeonFile.cs`，并核对本版只读PVF。原署名 Copyright (c) 2026 rewio，许可仍见 [MIT 许可](Licenses/ServerS4A21-MIT.txt)。

本仓库接入位于 `LocalDungeonCatalog.cs` 和 `LocalDungeonExperienceCatalog.cs`：沿用自身冻结迷宫资格、等级差和死亡事务，仅补齐资源倍率。参考工程并非匹配100客户端的原生服务端依据；其通关经验基数、队伍和其他奖励公式未据此移植。

绿名经验三倍（替代精英倍率）及评分最高五档映射另参考同一提交的`DungeonExperienceCalculator.cs`、`MonsterRewardTable.cs`与`DungeonSettlementHandler.cs`，项目来源为[rewio/ServerS4A21](https://gitgud.io/rewio/ServerS4A21)。本仓库保留自身基础经验取整、等级差、通关基数、事务和重放合同，适配为`LocalDungeonNamedExperienceRules`、`LocalDungeonClearExperienceRules`及资源目录；另外根据匹配100客户端补充编号区间识别及原生绿名明细。评分继续采用客户端委托输入，不把参考算法描述成100官方服务端源码。该语义参考沿用上述MIT许可与署名。

城镇连续换装的首件立即显示、末件延迟合并参考 ServerS4A21 提交 `5ffb766` 的 `Server/DfoServer/Network/Handlers/AppearanceRefreshCoalescer.cs` 和 `InventoryRefreshSender.cs`。本仓库在 100 版串行连接与角色投影上实现该时序。原署名 Copyright (c) 2026 rewio，见 [MIT 许可](Licenses/ServerS4A21-MIT.txt)。

## Vue 3.5.22

110CN 管理台使用 Vue 3.5.22 的浏览器生产版，来自 npm 的 vue 包。Copyright (c) 2018-present, Yuxi (Evan) You，见 [MIT 许可](Server/src/Serve100.Host/GmWeb/110/vue.LICENSE.txt)。
