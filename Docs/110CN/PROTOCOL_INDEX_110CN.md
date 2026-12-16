# 110CN 全链路协议索引总览

> 本文档由 `build_protocol_index.py` 基于 `feat/110cn-bridge` 工作树真实源码、排查历史记录与运行服 `frames.jsonl` 帧日志自动聚合生成，严格遵循事实依据，所有未实测确认的 UI 触发入口均显式标明“待实测确认”。

## 1. 统计摘要

| 指标 | 数值 | 说明 |
| :--- | :---: | :--- |
| 生成时间 (UTC) | `2026-11-24T02:05:16Z` | 可通过 `build_protocol_index.py` 重复运行刷新 |
| 全链路协议条目总数 | **129** | 覆盖 12 大功能域（含 127 条 C2S/路由条目与 2 条纯 S2C/包装推送） |
| 去重 S2C 回包/通知 Opcode 数 | **150** | 涵盖 Channel Class 124、Game Class 0 (NOTI) 与 Class 1 (ACK) |
| 覆盖服务端源码模块 | **19 Protocol / 18 Host** | 14 个 `Client110*.cs` + `LocalChannelInformationPackets.cs` 与 7 个 `Client110*Module.cs` + 8 个核心宿主文件 |
| 客户端 VA/RVA 符号总数 (`ghidra_symbols`) | **411** | 全部规范化至 `ImageBase = 0x140000000`，供阶段三 Ghidra 直接批量导入 |
| `frames.jsonl` 实测总行数 / 运行轮次 | **19508 行 / 15 轮** | 最新运行 `082f38fb`（4,185 行，0 个 Unsupported / 0 个 ParseError） |
| 实测捕获 Opcode 种类 | **C2S 71 种 / S2C 90 种** | 跨 Channel 与 Game 双传输层 |
| 实测高优先级缺口 / 旁路条目 | **26 项** | P1: 9 项、P2: 10 项、P3(纯观测/已修复): 7 项 |
| 单元测试覆盖文件 / 用例数 | **23 文件 / 146 用例** | 来自 `Serve100.Tests/Client110*.cs` |

### 1.1 功能域覆盖分布

| # | 功能域 | 协议条目数 | 实测已触发条目 | 含客户端 RVA 条目 |
| :-: | :--- | :---: | :---: | :---: |
| 1 | 频道与登录握手 | 10 | 9 | 5 |
| 2 | 选角建角与进城 | 14 | 11 | 9 |
| 3 | 赛丽亚与偏好/选项 | 6 | 2 | 5 |
| 4 | 背包装备与喂养 | 14 | 3 | 10 |
| 5 | 技能与邮件 | 8 | 2 | 7 |
| 6 | 任务与商店 | 7 | 3 | 7 |
| 7 | 商城与礼包 | 7 | 3 | 7 |
| 8 | 春节与活动道具 | 7 | 1 | 6 |
| 9 | 地下城与结算 | 19 | 16 | 11 |
| 10 | 社交与组队 | 6 | 4 | 6 |
| 11 | 客户端遥测与零填充裁剪 | 27 | 10 | 2 |
| 12 | 静默旁路与未适配缺口 | 4 | 4 | 4 |

## 2. 传输层帧结构、14 槽密码表与零填充裁剪速查

### 2.1 帧头结构与加解密差异

| 传输方向 | 帧头长度 | 字段布局 | 校验与加密规则 |
| :--- | :---: | :--- | :--- |
| **Channel C2S / S2C** | 11B | 与 100 级频道头一致 | C2S: op11(32B)/op9(0B)/op17(24B)；S2C: op12(36B 密钥)、op10(AES-ECB→zlib 频道脚本，组1含尾空串)、op18(AES-ECB→zlib 目录，每条 64B 含 32B IPv4，广告 `127.0.0.2`) |
| **Game S2C (110CN)** | **16B** | `[0]=class`, `[1..2]=op`, `[3..6]=totalLen`, `[7..10]=0`, `[11..14]=CRC32(encBody)`, `[15]=zlibFlag` | **N1 (class=0, op=1)**：单字节 `ror8(b ^ 0xB5, 6)`，不压缩无块填充，携带 field3=334B 14槽密钥材料；**其余帧**：可选 zlib → 零填充并按 `slot[op % 14]` ECB 加密 → `CRC32(encryptedBody)` |
| **Game C2S (110CN)** | **13B** | `[0]=class`, `[1..2]=op`, `[3..6]=totalLen`, `[7..10]=CRC32(seq+paddedPlain)`, `[11..12]=seq`, `[13..]=encBody` | 客户端先将所有非空 C2S 正文零填充至 `BlockSize(op)` 倍数，计算 `CRC32(seq + paddedPlain)` 后按 `slot[op % 14]` ECB 加密；服务端解密校检后经 `TrimKnownC2SPadding` 严格裁剪已知白名单尾部全零填充 |

### 2.2 14 槽 ECB 密码表（`slot = opcode % 14`，总材料 334B）

| Slot | 算法实现类 | 密钥长度 (B) | 分组块大小 (B) |
| :-: | :--- | :---: | :---: |
| `0` | `BigEndianXteaSlot` | 16 | 16 |
| `1` | `Cast5Slot` | 16 | 8 |
| `2` | `CustomByteKeyRc6Slot` | 60 | 16 |
| `3` | `Twofish256Slot` | 32 | 16 |
| `4` | `Aes128EcbSlot` | 16 | 16 |
| `5` | `SkipjackSlot` | 10 | 8 |
| `6` | `KasumiSlot` | 16 | 8 |
| `7` | `HalfInitBlowfishSlot` | 56 | 8 |
| `8` | `LittleEndianXteaSlot` | 16 | 8 |
| `9` | `TweakedAnubisSlot` | 16 | 16 |
| `10` | `Xor32Slot` | 8 | 4 |
| `11` | `KhazadSlot` | 16 | 8 |
| `12` | `NoekeonSlot` | 16 | 16 |
| `13` | `Multi2Slot` | 40 | 8 |

### 2.3 `GameplayRoutes.cs` 110CN 桥接路由挂载顺序与覆盖关系

```text
1. LocalEntryModule.Routes()                          [频道 9/11/17 + 登录/选角/进城/偏好/冒险团等 39 个 Game 路由]
2. Client110AssetsSkillsModule.Routes(...)            [包装 120/143；接管背包/整理/技能/指令锁/邮箱 14 个路由]
3. Client110QuestsCommerceModule.Routes(...)          [包装 120/143；接管任务 31..34、商店 21/22/310、经验/礼盒/转职 13 个路由]
4. Client110MallGiftModule.Routes(...)                [包装 120/143/63/507；接管商城 64/707、礼盒 160(覆盖M3)/510、魔盒、金库、战令 20 个路由]
5. Client110FestivalItemsModule.Routes(...)           [包装 120/143；接管大礼包 510(覆盖M6)/507(覆盖M6)、强化增幅、徽章、收集箱、抽奖 1934 等 21 个路由]
6. Client110DungeonModule.Routes(...)                 [包装 4/120/143/35/191；接管地下城全流程/战斗/掉落/复活/结算/修理/高塔 24 个路由]
7. Client110SocialModule.Routes(...)                  [包装 120/143/35/36/1418/623/7/3 同屏可见性；接管聊天 C17/C416]
8. LocalClientReportModule.Routes()                   [27 个客户端遥测与未开放功能上报]
9. LocalClient100HandshakeModule.HandshakeRoutes()    [兼容握手 C1554 / C637]
10. Client110BridgeModule.Routes()                    [静态桩 C2/C140/C666 + 静默观测 C495/C1952/C2159/C2161]
```

### 2.4 C2S 零填充裁剪白名单速查（共 195 个 Opcode）

> 红线规则：仅当 `class == 1`、被裁字节严格全为 `0x00` 且裁剪字节数 `< BlockSize(opcode)` 时生效；任何非零尾或整块尾均原样交由严格解析器拒绝。

| Opcode | 密码 Slot / BlockSize | 逻辑长度推导规则 (`Client110PacketCodec.TrimKnownC2SPadding`) |
| :---: | :---: | :--- |
| `C2` | slot 2 / 16B | `TryUdpReportLength(decryptedBody)` |
| `C3` | slot 3 / 16B | `1` |
| `C4` | slot 4 / 16B | `2` |
| `C5` | slot 5 / 8B | `TryCreateCharacterLength(decryptedBody, bs) [条件: decryptedBody.Length >= 5]` |
| `C8` | slot 8 / 8B | `3` |
| `C10` | slot 10 / 4B | `TryPartyPeerLength(decryptedBody)` |
| `C11` | slot 11 / 8B | `TryPartyAnswerLength(decryptedBody)` |
| `C12` | slot 12 / 16B | `TryPartyCreateLength(decryptedBody, bs)` |
| `C13` | slot 13 / 8B | `4` |
| `C14` | slot 0 / 16B | `1` |
| `C15` | slot 1 / 8B | `TrySelectorLength(decryptedBody)` |
| `C16` | slot 2 / 16B | `TryDungeonEnterLength(decryptedBody)` |
| `C17` | slot 3 / 16B | `Client110SocialPackets.TryChatLength(decryptedBody)` |
| `C18` | slot 4 / 16B | `Client110AssetsPackets.TryDiscardRequestLength(decryptedBody)` |
| `C19` | slot 5 / 8B | `28` |
| `C20` | slot 6 / 8B | `Client110AssetsPackets.TrySortRequestLength(decryptedBody)` |
| `C21` | slot 7 / 8B | `17` |
| `C22` | slot 8 / 8B | `9 + 11 * decryptedBody[8] [条件: decryptedBody.Length >= 9 && decryptedBody[8] > 0]` |
| `C23` | slot 9 / 16B | `8` |
| `C26` | slot 12 / 16B | `8 + 2 * decryptedBody[7] [条件: decryptedBody.Length >= 8 && decryptedBody[7] is >= 1 and <= 56]` |
| `C27` | slot 13 / 8B | `TryLotteryLength(decryptedBody)` |
| `C28` | slot 0 / 16B | `12` |
| `C29` | slot 1 / 8B | `Client110SkillsMailPackets.TrySkillTrainingLength(decryptedBody)` |
| `C30` | slot 2 / 16B | `Client110CommercePackets.ExperienceBookRequestBytes` |
| `C31` | slot 3 / 16B | `TryQuestAcceptLength(decryptedBody) [条件: decryptedBody.Length >= 4]` |
| `C32` | slot 4 / 16B | `4` |
| `C33` | slot 5 / 8B | `Client110QuestPackets.TryTriggerRequestLength(decryptedBody)` |
| `C34` | slot 6 / 8B | `10` |
| `C35` | slot 7 / 8B | `7` |
| `C36` | slot 8 / 8B | `Client110EntryPackets.TownChangeRequestBytes` |
| `C37` | slot 9 / 16B | `8` |
| `C38` | slot 10 / 4B | `11` |
| `C39` | slot 11 / 8B | `Client110DungeonPackets.TryMonsterDeathLength(decryptedBody)` |
| `C40` | slot 12 / 16B | `Client110DungeonPackets.TryPlayerDeathLength(decryptedBody)` |
| `C41` | slot 13 / 8B | `Client110DungeonPackets.ReviveRequestBytes` |
| `C43` | slot 1 / 8B | `Client110DungeonPackets.TryGroundPickupLength(decryptedBody)` |
| `C44` | slot 2 / 16B | `15` |
| `C45` | slot 3 / 16B | `Client110DungeonPackets.TryMoveRoomLength(decryptedBody)` |
| `C46` | slot 4 / 16B | `Client110DungeonPackets.TryPlayResultLength(decryptedBody)` |
| `C48` | slot 6 / 8B | `1` |
| `C64` | slot 8 / 8B | `4 + 15 * decryptedBody[2] [条件: decryptedBody.Length >= 4 && decryptedBody[1] == 0 && decryptedBody[2] > 0]` |
| `C71` | slot 1 / 8B | `Client110DungeonPackets.TryCardSelectionLength(decryptedBody)` |
| `C72` | slot 2 / 16B | `Client110DungeonPackets.SettlementExitRequestBytes` |
| `C80` | slot 10 / 4B | `TryEquipmentUpgradeLength(decryptedBody)` |
| `C81` | slot 11 / 8B | `11` |
| `C94` | slot 10 / 4B | `TryPlayerMailSendLength(decryptedBody)` |
| `C95` | slot 11 / 8B | `Client110SkillsMailPackets.TryReceiveMailLength(decryptedBody)` |
| `C96` | slot 12 / 16B | `1` |
| `C99` | slot 1 / 8B | `22` |
| `C100` | slot 2 / 16B | `TryDynamicStringLength(decryptedBody, 3, 30)` |
| `C117` | slot 5 / 8B | `Client110DungeonPackets.BossConfirmationRequestBytes` |
| `C121` | slot 9 / 16B | `1` |
| `C122` | slot 10 / 4B | `TryDynamicStringLength(decryptedBody, 7, LocalClientReportPackets.MaximumBody - 11) [条件: decryptedBody.Length >= 11 && decryptedBody[0] is 2 or 3 && decryptedBody[1] == 0 && decryptedBody[2] == 0]` |
| `C123` | slot 11 / 8B | `24` |
| `C134` | slot 8 / 8B | `Client110SkillsMailPackets.TryMailStateChangeLength(decryptedBody)` |
| `C140` | slot 0 / 16B | `4` |
| `C143` | slot 3 / 16B | `6` |
| `C160` | slot 6 / 8B | `TryGiftBoxUseLength(decryptedBody, bs)` |
| `C171` | slot 3 / 16B | `39 [条件: decryptedBody.Length >= 3 && decryptedBody[2] == 4]` |
| `C191` | slot 9 / 16B | `2` |
| `C194` | slot 12 / 16B | `LocalClientReportPackets.PerformanceTelemetryBytes + decryptedBody[361] * 5 [条件: decryptedBody.Length >= LocalClientReportPackets.PerformanceTelemetryBytes && decryptedBody[361] <= 64]` |
| `C197` | slot 1 / 8B | `Client110PreferencePackets.GameOptionBytes + 4` |
| `C198` | slot 2 / 16B | `TryHotkeySaveLength(decryptedBody) [条件: decryptedBody.Length >= 7]` |
| `C201` | slot 5 / 8B | `9 + 7 * decryptedBody[7] [条件: decryptedBody.Length >= 9 && decryptedBody[7] is >= 1 and <= 32]` |
| `C205` | slot 9 / 16B | `18` |
| `C208` | slot 12 / 16B | `5` |
| `C217` | slot 7 / 8B | `3` |
| `C237` | slot 13 / 8B | `TryTeleportLength(decryptedBody)` |
| `C260` | slot 8 / 8B | `5` |
| `C272` | slot 6 / 8B | `10` |
| `C295` | slot 1 / 8B | `decryptedBody[0] switch { 0 => 12, 1 => 11, _ => (int?)null }` |
| `C307` | slot 13 / 8B | `4` |
| `C308` | slot 0 / 16B | `4` |
| `C310` | slot 2 / 16B | `Client110CommercePackets.RepurchaseRequestBytes` |
| `C324` | slot 2 / 16B | `TryMailRecipientLength(decryptedBody)` |
| `C331` | slot 9 / 16B | `Client110SkillsMailPackets.TryManualCommandSaveLength(decryptedBody)` |
| `C368` | slot 4 / 16B | `Client110SocialPackets.QuickChatSaveBytes` |
| `C400` | slot 8 / 8B | `2` |
| `C410` | slot 4 / 16B | `3` |
| `C416` | slot 10 / 4B | `Client110SocialPackets.TryLinkedChatLength(decryptedBody)` |
| `C417` | slot 11 / 8B | `TryDynamicStringLength(decryptedBody, 1, LocalClientReportPackets.MaximumBody - 5) [条件: decryptedBody.Length >= 5 && decryptedBody[0] == 0]` |
| `C422` | slot 2 / 16B | `2` |
| `C430` | slot 10 / 4B | `TryForgeLength(decryptedBody)` |
| `C433` | slot 13 / 8B | `1 + decryptedBody[0]` |
| `C439` | slot 5 / 8B | `Client110SkillsMailPackets.CommandLockPacketBytes` |
| `C451` | slot 3 / 16B | `13` |
| `C465` | slot 3 / 16B | `TryClientReport465Length(decryptedBody)` |
| `C468` | slot 6 / 8B | `16` |
| `C483` | slot 7 / 8B | `2` |
| `C490` | slot 0 / 16B | `4` |
| `C494` | slot 4 / 16B | `Client110CommercePackets.TryClassChangeScrollLength(decryptedBody)` |
| `C495` | slot 5 / 8B | `5` |
| `C498` | slot 8 / 8B | `1 + 4 * decryptedBody[0] [条件: decryptedBody[0] <= 4]` |
| `C507` | slot 3 / 16B | `19` |
| `C510` | slot 6 / 8B | `TryCashPackageOpenLength(decryptedBody)` |
| `C527` | slot 9 / 16B | `2` |
| `C585` | slot 11 / 8B | `TrySecurityReportLength(decryptedBody)` |
| `C595` | slot 7 / 8B | `4 + 3 * decryptedBody[3] [条件: decryptedBody.Length >= 4 && decryptedBody[3] is >= 1 and <= 32]` |
| `C623` | slot 7 / 8B | `13` |
| `C650` | slot 6 / 8B | `1` |
| `C652` | slot 8 / 8B | `2` |
| `C654` | slot 10 / 4B | `9` |
| `C656` | slot 12 / 16B | `TryRaidCreateLength(decryptedBody)` |
| `C657` | slot 13 / 8B | `2` |
| `C659` | slot 1 / 8B | `2` |
| `C660` | slot 2 / 16B | `4` |
| `C661` | slot 3 / 16B | `12` |
| `C662` | slot 4 / 16B | `TryRaidModifyLength(decryptedBody)` |
| `C679` | slot 7 / 8B | `2` |
| `C682` | slot 10 / 4B | `1` |
| `C692` | slot 6 / 8B | `TryDynamicStringLength(decryptedBody, 0, 30) [条件: decryptedBody.Length >= 4]` |
| `C707` | slot 7 / 8B | `4` |
| `C744` | slot 2 / 16B | `744` |
| `C777` | slot 7 / 8B | `15` |
| `C778` | slot 8 / 8B | `28` |
| `C825` | slot 13 / 8B | `TryRaidSearchLength(decryptedBody)` |
| `C857` | slot 3 / 16B | `4` |
| `C862` | slot 8 / 8B | `1` |
| `C874` | slot 6 / 8B | `10` |
| `C883` | slot 1 / 8B | `4` |
| `C897` | slot 1 / 8B | `76` |
| `C907` | slot 11 / 8B | `8 + 7 * decryptedBody[6] [条件: decryptedBody.Length >= 8 && decryptedBody[6] is >= 1 and <= 32]` |
| `C908` | slot 12 / 16B | `8` |
| `C943` | slot 5 / 8B | `15` |
| `C972` | slot 6 / 8B | `14` |
| `C1015` | slot 7 / 8B | `1` |
| `C1016` | slot 8 / 8B | `8` |
| `C1017` | slot 9 / 16B | `5` |
| `C1018` | slot 10 / 4B | `8` |
| `C1122` | slot 2 / 16B | `15` |
| `C1134` | slot 0 / 16B | `TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumLagRows, 17)` |
| `C1256` | slot 10 / 4B | `21` |
| `C1280` | slot 6 / 8B | `4` |
| `C1281` | slot 7 / 8B | `TryU16RowCountLength(decryptedBody, 0, 2, 64, 11)` |
| `C1314` | slot 12 / 16B | `29` |
| `C1395` | slot 9 / 16B | `2` |
| `C1396` | slot 10 / 4B | `Client110PartyPackets.SearchRequestBytes` |
| `C1417` | slot 3 / 16B | `2` |
| `C1419` | slot 5 / 8B | `TryU16RowCountLength(decryptedBody, 4, 6, 64, 42)` |
| `C1422` | slot 8 / 8B | `4` |
| `C1430` | slot 2 / 16B | `TryDynamicStringLength(decryptedBody, 0, 16) [条件: decryptedBody.Length >= 4]` |
| `C1436` | slot 8 / 8B | `TryDynamicStringLength(decryptedBody, 0, 16) [条件: decryptedBody.Length >= 4]` |
| `C1468` | slot 12 / 16B | `2` |
| `C1469` | slot 13 / 8B | `7` |
| `C1470` | slot 0 / 16B | `2` |
| `C1499` | slot 1 / 8B | `4` |
| `C1532` | slot 6 / 8B | `1 + decryptedBody[0] * 4 [条件: decryptedBody[0] is >= 1 and <= 64]` |
| `C1538` | slot 12 / 16B | `20` |
| `C1563` | slot 9 / 16B | `TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumMemoryRows, 8)` |
| `C1565` | slot 11 / 8B | `44` |
| `C1566` | slot 12 / 16B | `4` |
| `C1634` | slot 10 / 4B | `12` |
| `C1645` | slot 7 / 8B | `1` |
| `C1703` | slot 9 / 16B | `18` |
| `C1715` | slot 7 / 8B | `17` |
| `C1719` | slot 11 / 8B | `20` |
| `C1722` | slot 0 / 16B | `23` |
| `C1723` | slot 1 / 8B | `2` |
| `C1724` | slot 2 / 16B | `3` |
| `C1733` | slot 11 / 8B | `5` |
| `C1734` | slot 12 / 16B | `9` |
| `C1767` | slot 3 / 16B | `29` |
| `C1768` | slot 4 / 16B | `19` |
| `C1772` | slot 8 / 8B | `15` |
| `C1782` | slot 4 / 16B | `18` |
| `C1783` | slot 5 / 8B | `34` |
| `C1784` | slot 6 / 8B | `25` |
| `C1822` | slot 2 / 16B | `45` |
| `C1823` | slot 3 / 16B | `25` |
| `C1826` | slot 6 / 8B | `6` |
| `C1829` | slot 9 / 16B | `24` |
| `C1830` | slot 10 / 4B | `13` |
| `C1831` | slot 11 / 8B | `13` |
| `C1875` | slot 13 / 8B | `37` |
| `C1880` | slot 4 / 16B | `14` |
| `C1901` | slot 11 / 8B | `Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody)` |
| `C1927` | slot 9 / 16B | `17` |
| `C1934` | slot 2 / 16B | `21` |
| `C1935` | slot 3 / 16B | `21` |
| `C1952` | slot 6 / 8B | `17` |
| `C2039` | slot 9 / 16B | `20` |
| `C2042` | slot 12 / 16B | `Client110LegionPreBakalPackets.TryKnownC2SLength(opcode, decryptedBody)` |
| `C2043` | slot 13 / 8B | `Client110LegionPreBakalPackets.TryKnownC2SLength(opcode, decryptedBody)` |
| `C2044` | slot 0 / 16B | `Client110LegionPreBakalPackets.TryKnownC2SLength(opcode, decryptedBody)` |
| `C2045` | slot 1 / 8B | `Client110LegionPreBakalPackets.TryKnownC2SLength(opcode, decryptedBody)` |
| `C2046` | slot 2 / 16B | `Client110LegionPreBakalPackets.TryKnownC2SLength(opcode, decryptedBody)` |
| `C2069` | slot 11 / 8B | `Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody)` |
| `C2070` | slot 12 / 16B | `Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody)` |
| `C2071` | slot 13 / 8B | `Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody)` |
| `C2073` | slot 1 / 8B | `Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody)` |
| `C2079` | slot 7 / 8B | `Client110LegionPreBakalPackets.TryKnownC2SLength(opcode, decryptedBody)` |
| `C2088` | slot 2 / 16B | `Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody)` |
| `C2120` | slot 6 / 8B | `Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody)` |
| `C2159` | slot 3 / 16B | `TryDynamicStringLength(decryptedBody, 0, WireRules.MaximumFrameBytes - 17)` |
| `C2161` | slot 5 / 8B | `TryDynamicStringLength(decryptedBody, 0, WireRules.MaximumFrameBytes - 17)` |

## 3. 基于 `frames.jsonl` 的未适配 / 高优先级缺口 TOP 榜单

### 3.1 跨 10 轮运行演进时间线

| RunId | 时间窗口 (UTC) | 总行数 | C2S/S2C 种类 | UnsupportedOpcode | RejectedProtocol |
| :--- | :--- | :---: | :---: | :--- | :--- |
| `42490b54` | 14:11:30..14:35:52 | 69 | 15/2 | 无 | Game:C171×1 |
| `c72e4d4a` | 14:55:26..14:56:10 | 63 | 6/7 | 无 | 无 |
| `2db93205` | 15:05:49..15:24:36 | 1712 | 16/20 | Game:C1554×37 | Game:C3×1 |
| `9fc8a262` | 15:28:49..15:30:10 | 343 | 28/20 | Game:C1952×1, Game:C2159×25, Game:C2161×1, Game:C2×1, Game:C140×1, Game:C707×1, Game:C666×1 | Game:C31×1 |
| `148313f8` | 15:46:42..15:48:06 | 385 | 31/23 | Game:C1952×1, Game:C2159×24, Game:C2161×1, Game:C140×1, Game:C707×1, Game:C666×1, Game:C495×1 | Game:C1499×1 |
| `68db80b6` | 16:23:15..16:27:18 | 1008 | 37/28 | Game:C1952×1, Game:C2159×42, Game:C2161×7, Game:C2×1, Game:C140×1, Game:C707×1, Game:C666×1, Game:C495×1, Game:C132×6 | 无 |
| `288b0912` | 17:20:07..17:20:08 | 165 | 16/22 | 无 | Game:C197×1 |
| `7bc2d3ec` | 17:36:41..17:40:18 | 840 | 21/27 | 无 | 无 |
| `5acdc13f` | 18:55:04..18:55:53 | 627 | 25/38 | 无 | Game:C20×1 |
| `72890e65` | 20:15:59..23:58:58 | 4189 | 65/84 | 无 | 无 |
| `291ece65` | 00:27:27..00:27:32 | 561 | 30/55 | 无 | 无 |
| `6c501739` | 00:42:31..00:42:42 | 1449 | 34/61 | 无 | 无 |
| `cd1733e4` | 00:49:33..00:49:38 | 1687 | 39/67 | 无 | 无 |
| `40358d3c` | 00:56:25..00:58:33 | 4036 | 43/70 | 无 | 无 |
| `082f38fb` | 01:26:47..01:28:11 | 2374 | 44/73 | 无 | 无 |

### 3.2 高优先级缺口 / 旁路 / 异常 TOP 榜（按优先级与实测频次排序）

| 优先级 | Opcode | 名称 | 缺口类型 | 全量实测次数 | 最新 Run 次数 | 实测包长范围 | 详细诊断 |
| :-: | :---: | :--- | :--- | :---: | :---: | :---: | :--- |
| **P1** | `C666` | `RecentFriendsQuery (C666)` | 固定空/不可用静态桩（StaticAckHandler） | 433 | 69 | 0..0B | 实测全量 433 次（最新 Run 69 次），当前仅返回固定空/拒绝桩包，尚未接入真实 110CN 业务。 |
| **P1** | `C2159` | `SilentObserve2159 (C2159)` | 静默旁路（ObservedNoReply，吞掉无业务实现） | 156 | 0 | 25..176B | 实测全量 156 次（最新 Run 0 次），历史曾触发 UnsupportedOpcode 91 次，当前由 Client110BridgeModule.SilentObserveHandler 静默吞掉。 |
| **P1** | `C1554` | `Client100Handshake1554` | 历史未支持（已合入代码，最新 Run 未复测） | 43 | 0 | 16..16B | 早期运行（68db80b6）出现 37 次 UnsupportedOpcode；代码已在 Client110DungeonModule.RevivalHandler 补齐，但最新 Run 尚未复测。 |
| **P1** | `C197` | `SaveGameOptions (C197)` | 实测曾触发协议解析/持久化报错（边界回归关注） | 22 | 1 | 510..510B | 实测全量 22 次，历史触发 RejectedProtocol=1，ParseError=[No confirmed wire failure envelope for this local entry rejection: PersistenceFailure (2次)]。 |
| **P1** | `C433` | `MercenaryInfo (C433)` | 客户端功能未实现（返回 Unavailable 3B [0,0,0]） | 18 | 0 | 7..8B | 实测全量 18 次（最新 Run 0 次），LocalClientReportModule 返回 LocalClientFeatureUnavailable (MercenaryInfo)。 |
| **P1** | `C2161` | `SilentObserve2161 (C2161)` | 静默旁路（ObservedNoReply，吞掉无业务实现） | 14 | 0 | 96..168B | 实测全量 14 次（最新 Run 0 次），历史曾触发 UnsupportedOpcode 9 次，当前由 Client110BridgeModule.SilentObserveHandler 静默吞掉。 |
| **P1** | `C20` | `InventorySort (C20)` | 实测曾触发协议解析/持久化报错（边界回归关注） | 10 | 1 | 6..8B | 实测全量 10 次，历史触发 RejectedProtocol=1，ParseError=[110CN inventory sort position count is out of range (2次)]。 |
| **P1** | `C31` | `QuestLifecycle (C31接取 / C32放弃 / C33触发&答题 / C34完成)` | 实测曾触发协议解析/持久化报错（边界回归关注） | 9 | 0 | 4..16B | 实测全量 9 次，历史触发 RejectedProtocol=1，ParseError=[Quest accept request must be two or four bytes (2次)]。 |
| **P1** | `C132` | `CancelDungeonSelector (C132)` | 历史未支持（已合入代码，最新 Run 未复测） | 6 | 0 | 0..0B | 早期运行（68db80b6）出现 6 次 UnsupportedOpcode；代码已在 Client110DungeonModule.RevivalHandler 补齐，但最新 Run 尚未复测。 |
| **P2** | `C3` | `ExitRequest (C3)` | 实测曾触发协议解析/持久化报错（边界回归关注） | 54 | 4 | 1..29B | 实测全量 54 次，历史触发 RejectedProtocol=1，ParseError=[]。 |
| **P2** | `C1499` | `SearchGuildRanking (C1499)` | 实测曾触发协议解析/持久化报错（边界回归关注） | 18 | 1 | 4..8B | 实测全量 18 次，历史触发 RejectedProtocol=1，ParseError=[Guild ranking report requires four bytes (2次)]。 |
| **P2** | `C943` | `IgaVersion (C943)` | 客户端功能未实现（返回 Unavailable 3B [0,0,0]） | 9 | 0 | 15..16B | 实测全量 9 次（最新 Run 0 次），LocalClientReportModule 返回 LocalClientFeatureUnavailable (IgaVersion)。 |
| **P2** | `C38` | `DungeonCombatAuxAction (C38)` | 地下城战斗辅助动作静默观测 | 8 | 1 | 11..11B | 实测全量 8 次（最新 Run 1 次），11B 帧由 SilentCombatActionHandler 仅观测不处理。 |
| **P2** | `C897` | `HpMpRecoveryService (C897)` | 业务未完全支持（HpMpRecoveryUnsupported） | 8 | 1 | 76..76B | 实测全量 8 次（最新 Run 1 次），均触发 Client110HpMpRecoveryUnsupported（76B 角色服务动作尚未全部验证）。 |
| **P2** | `C171` | `ClientSpecStatistic (C171)` | 实测曾触发协议解析/持久化报错（边界回归关注） | 6 | 0 | 39..48B | 实测全量 6 次，历史触发 RejectedProtocol=1，ParseError=[Unexpected field tail (2次)]。 |
| **P2** | `C1952` | `SilentObserve1952 (C1952)` | 静默旁路（ObservedNoReply，吞掉无业务实现） | 6 | 0 | 17..24B | 实测全量 6 次（最新 Run 0 次），历史曾触发 UnsupportedOpcode 3 次，当前由 Client110BridgeModule.SilentObserveHandler 静默吞掉。 |
| **P2** | `C140` | `GuildAllMembersQuery (C140)` | 固定空/不可用静态桩（StaticAckHandler） | 5 | 0 | 4..16B | 实测全量 5 次（最新 Run 0 次），当前仅返回固定空/拒绝桩包，尚未接入真实 110CN 业务。 |
| **P2** | `C2` | `UdpReport (C2)` | 固定空/不可用静态桩（StaticAckHandler） | 4 | 0 | 31..32B | 实测全量 4 次（最新 Run 0 次），当前仅返回固定空/拒绝桩包，尚未接入真实 110CN 业务。 |
| **P2** | `C495` | `SilentObserve495 (C495)` | 静默旁路（ObservedNoReply，吞掉无业务实现） | 4 | 0 | 5..8B | 实测全量 4 次（最新 Run 0 次），历史曾触发 UnsupportedOpcode 2 次，当前由 Client110BridgeModule.SilentObserveHandler 静默吞掉。 |
| **P3** | `C1270` | `CheckUserConnection (C1270)` | 纯遥测日志观测（单向无回包） | 32 | 0 | 0..0B | 实测全量 32 次（最新 Run 0 次），单向遥测由 LocalClientReportModule 观测元数据。 |
| **P3** | `C707` | `ShopPurchaseCount (C707)` | 历史未支持（最新 Run 已适配） | 19 | 1 | 4..8B | 早期运行触发 UnsupportedOpcode 3 次，最新 Run 已正常路由（recv=1）。 |
| **P3** | `C1563` | `ClientBeginningMemory (C1563)` | 纯遥测日志观测（单向无回包） | 18 | 1 | 28..32B | 实测全量 18 次（最新 Run 1 次），单向遥测由 LocalClientReportModule 观测元数据。 |
| **P3** | `C1256` | `LogConnectProcess (C1256)` | 纯遥测日志观测（单向无回包） | 17 | 0 | 21..24B | 实测全量 17 次（最新 Run 0 次），单向遥测由 LocalClientReportModule 观测元数据。 |
| **P3** | `C468` | `CompatibilityIndex (C468)` | 纯遥测日志观测（单向无回包） | 6 | 0 | 16..16B | 实测全量 6 次（最新 Run 0 次），单向遥测由 LocalClientReportModule 观测元数据。 |
| **P3** | `C585` | `SecurityStatus (C585)` | 纯遥测日志观测（单向无回包） | 6 | 0 | 20..24B | 实测全量 6 次（最新 Run 0 次），单向遥测由 LocalClientReportModule 观测元数据。 |
| **P3** | `C1314` | `LogDomainConnect (C1314)` | 纯遥测日志观测（单向无回包） | 6 | 0 | 29..32B | 实测全量 6 次（最新 Run 0 次），单向遥测由 LocalClientReportModule 观测元数据。 |

### 3.3 已实现 110CN 桥接但尚未在 `frames.jsonl` 触发实测的协议（共 42 项）

| 功能域 | Opcode | 名称 | 功能摘要 |
| :--- | :---: | :--- | :--- |
| 选角建角与进城 | `C679` | `EmptyRosterProbe (C679)` | 空角色槽位探测 |
| 选角建角与进城 | `C295` | `RosterLayoutUpdate (C295)` | 选角展示位与排序保存 |
| 选角建角与进城 | `C195` | `DuelChannelInfo (C195)` | 决斗场频道信息查询 |
| 赛丽亚与偏好/选项 | `C198` | `SaveHotkeys (C198)` | 快捷键设置保存 |
| 赛丽亚与偏好/选项 | `C368` | `SaveQuickChat (C368)` | 快捷聊天语保存（+1B 账号级标志） |
| 赛丽亚与偏好/选项 | `C1417` | `CinematicSkip (C1417)` | 剧情动画跳过位图上报（110CN 扩容至 40000 位） |
| 赛丽亚与偏好/选项 | `C498` | `QuestNotifications (C498)` | 任务追踪提醒保存 |
| 背包装备与喂养 | `C19` | `InventoryMove (C19)` | 背包/仓库/穿戴物品移动与穿脱 |
| 背包装备与喂养 | `C18` | `InventoryDiscard (C18)` | 物品丢弃 |
| 背包装备与喂养 | `C26` | `EquipmentDisassemble (C26)` | 装备分解 |
| 背包装备与喂养 | `C80` | `EquipmentUpgrade (C80)` | 装备强化/增幅（+10B 武器流光尾） |
| 背包装备与喂养 | `C430` | `EquipmentForge (C430)` | 武器锻造 |
| 背包装备与喂养 | `C205` | `AmplifyBook (C205)` | 黄金增幅书/异界气息净化书 |
| 背包装备与喂养 | `C81` | `QualityBox (C81; 同组 C1733 / C1826)` | 装备品级调整箱（普通/神话全属性/神话单属性） |
| 背包装备与喂养 | `C272` | `BeadEnchant (C272)` | 宝珠附魔（装备附魔 & 宠物附魔） |
| 背包装备与喂养 | `C201` | `AvatarEmblem (C201; 同组 C907 / C908)` | 时装徽章镶嵌 / 装备徽章镶嵌 / 装备镶嵌栏开启 |
| 背包装备与喂养 | `C393` | `MagicSeal (C393)` | 魔法封印解封/变换 |
| 背包装备与喂养 | `C305` | `AccountCargoOps (C305开启 / C306升级 / C307存金币 / C308取金币)` | 账号金库开启/升级与存取金币 |
| 技能与邮件 | `C29` | `SkillTraining (C29)` | 技能学习/升级与返还 |
| 技能与邮件 | `C28` | `SkillSlotAndStyle (C28配置 / C260切换 / C483重置 / C778排序)` | 技能快捷栏配置/重置/双技能栏切换/快捷栏排序 |
| 技能与邮件 | `C331` | `ManualCommandSave (C331)` | 技能自定义手搓指令保存 |
| 技能与邮件 | `C95` | `ReceiveMail (C95)` | 提取邮件附件/金币（64位 ClaimId） |
| 技能与邮件 | `C134` | `MailStateChange (C134)` | 邮件已读/保存/删除状态变更 |
| 技能与邮件 | `C324` | `MailRecipientLookupAndSend (C324查人 / C94发信)` | 寄信收件人查询与发送玩家邮件 |
| 任务与商店 | `C21` | `NpcShopBuy (C21)` | NPC 商店购买物品（188B 行 ACK21） |
| 任务与商店 | `C22` | `NpcShopSell (C22)` | NPC 商店出售物品并写入回购账本 |
| 任务与商店 | `C30` | `ExperienceBookAndLevelTicket (C30经验书 / C410升级券)` | 经验书 / 升级券使用 |
| 任务与商店 | `C494` | `ClassChange (C494转职书 / C777替换 / C1880转职)` | 转职书 / 职业变更 / 转职确认 |
| 商城与礼包 | `C160` | `GiftBoxUse (C160)` | 自选/随机/活动礼盒开启（C160） |
| 商城与礼包 | `C27` | `LotteryAndRandomBox (C27抽奖 / C208魔盒单开 / C1122魔盒多开)` | 礼盒抽奖 / 魔盒单开与十连开（188B 行） |
| 商城与礼包 | `C400` | `UtilityCommerce (C400仓库券 / C422背包券 / C527晶体契约 / C972金币扩展)` | 仓库/背包扩容券、晶体契约与金币上限扩展 |
| 商城与礼包 | `C1767` | `BattlePassMissionAndReward (C1767任务 action=0/1/2 / C1768领奖)` | 阿拉德探险记（战令）任务与领奖（110CN 419B/25B） |
| 春节与活动道具 | `C510` | `CashPackageOpen (C510)` | 春节/点券大礼包开启（白名单热配表驱动） |
| 春节与活动道具 | `C44` | `PotionAndPetFeed (C44)` | 药水使用与宠物喂养（10B N103 饱食度） |
| 春节与活动道具 | `C507` | `ItemAction (C507)` | 万能道具动作（疲劳药/积分/百级胶囊/伤害字体/背景/战令经验/任务券） |
| 春节与活动道具 | `C1015` | `CollectBoxOps (C1015选择 / C1016放入 / C1017取出 / C1018延期)` | 春节/历代宝珠收集箱（选择/放入/取出/延期） |
| 春节与活动道具 | `C237` | `TeleportItem (C237)` | 瞬移药剂 / 区域瞬移 |
| 春节与活动道具 | `C874` | `PetEvolution (C874)` | 宠物进化 / 道具转化 |
| 地下城与结算 | `C40` | `RevivalAndAbandon (C40死亡 / C41复活 / C42放弃回城)` | 玩家死亡 / 复活币复活 / 放弃回城（C40/C41/C42） |
| 地下城与结算 | `C191` | `DungeonSceneControl (C191 / C1590)` | 副本场景控制与代号希望选择（C191 / C1590） |
| 地下城与结算 | `C1701` | `AbaddonMechanics (C1701 / C1702 / C1703)` | 流放者山脉/冥灵之塔机制（Abaddon） |
| 社交与组队 | `C13` | `PartyLeave (C13)` | 退出队伍 |

## 4. 分功能域全链路协议索引（触发入口 → C2S → 服务端处理 → S2C 回包 → 客户端 RVA → 实测与测试状态）

### 4.1 频道与登录握手

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **频道密钥交换请求**<br>客户端启动连接频道服（历史实测 031/039/042 证实） | `Channel C11` `ChannelKeyExchangeRequest`<br>固定 32B 正文（Channel 11B 帧头，无块填充） | `LocalEntryModule.cs :: LocalEntryModule.Handler.Channel (op=11)` | `cls=124 op=12` **ChannelKeyExchangeReply**: 36B，偏移 4 处写 14B ASCII 日期密钥 yyyyMMdd000006 | `0x3F09E50` (`0x143F09E50`)<br>`0x3F0BCA0` (`0x143F0BCA0`) | 实测 C2S=49次 (最新Run=2, len=32..32B)<br>测试: Client110HostPartyTests.cs, Client110TransportTests.cs (12例) |
| **频道脚本下载请求**<br>首次启动或本地频道脚本缓存失效时自动请求（历史实测 039/048 证实） | `Channel C9` `ChannelScriptRequest`<br>固定 0B 正文（Channel 11B 帧头） | `LocalEntryModule.cs :: LocalEntryModule.Handler.Channel (op=9) + LocalChannelCatalog.ChannelScriptFor(true)` | `cls=124 op=10` **ChannelScriptReply**: AES-ECB -> zlib 保护的 110CN 频道脚本（[server] 组 1，含末尾空字符串 ``） | `0x3AAB997` (`0x143AAB997`)<br>`0x3AABA8C` (`0x143AABA8C`)<br>`0x3A94D00` (`0x143A94D00`)<br>`0x68ECBC0` (`0x1468ECBC0`)<br>`0x3F0BCA0` (`0x143F0BCA0`)<br>`0x3FF3900` (`0x143FF3900`) | 实测 C2S=25次 (最新Run=2, len=0..0B)<br>测试: Client110HostPartyTests.cs, Client110HostSemiRaidTests.cs, Client110TransportTests.cs (13例) |
| **频道目录与实时在线人数查询**<br>客户端选频界面的周期刷新/自动选频（历史实测 039/042/043 证实） | `Channel C17` `ChannelDirectoryRequest`<br>固定 24B 正文（含 server group 标识，Channel 11B 帧头） | `LocalEntryModule.cs :: LocalEntryModule.Handler.Channel (op=17) + Client110ChannelDirectoryPackets.Directory` | `cls=124 op=18` **ChannelDirectoryReply**: AES-ECB -> zlib 保护；110CN 每条 64B（IPv4 宽 32B，发布 127.0.0.2 避开自动选频跳过 127.0.0.1），serverGroup=1 | `0x3F08D80` (`0x143F08D80`)<br>`0x3F06AB0` (`0x143F06AB0`)<br>`0x3F06EF1` (`0x143F06EF1`)<br>`0x3F06F1E` (`0x143F06F1E`)<br>`0x3F06F34` (`0x143F06F34`)<br>`0x3F06F55` (`0x143F06F55`)<br>...(+5) | 实测 C2S=49次 (最新Run=2, len=24..24B)<br>测试: Client110HostM5Tests.cs, Client110M5Tests.cs, Client110TransportTests.cs (12例) |
| **游戏连接初始化推送（N1 密码材料下发）**<br>客户端 TCP 连入游戏端口后服务端主动下发（历史实测 082 证实） | `Game` `(ServerPushOnConnect)`<br>纯 S2C 主动推送；TcpServer 提取 N1 protobuf field 3 的 334B 材料并初始化 14 槽密码器 | `LocalEntryModule.cs :: LocalEntryModule.OpenedAsync + TcpServer.cs (N1 拦截转码)` | `cls=0 op=1` **ChannelInformationNotice (N1)**: 单字节 ror8(b^0xB5,6) 加密，不压缩无块填充；含 field3=334B 14槽密钥材料、field7=serverGroup(1)、field8=channelId | 待 Ghidra 定位 | S2C实测: S1:116次(54..398B)<br>测试: Client110TransportTests.cs (11例) |
| **游戏服登录握手与计时器确认**<br>连接游戏端口收到 N1 后客户端自动发送（历史实测 082 证实） | `Game C1` `LoginHandshake (C1)`<br>有界不透明包体（实测 8B / 616B，不裁剪） | slot=1(Cast5Slot, bs=8B) | 无自动裁剪 | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=1)` | `cls=1 op=1` **LoginHandshakeAck (ACK1)**: 54B 登录确认（含中继端口/频道类型/PeerKey），并延迟补发已保存偏好 N173/N440<br>`cls=0 op=173` **GameOptionsNotice (N173)**: 若账号已有内存保存的 506B 选项则补发（518B / 1118B）<br>`cls=0 op=440` **HotkeyNotice (N440)**: 若账号已有键位配置则补发 | `0x3FD9A90` (`0x143FD9A90`)<br>`0x3FDCC60` (`0x143FDCC60`) | 实测 C2S=39次 (最新Run=5, len=8..616B)<br>测试: Client110M1Tests.cs, Client110TransportTests.cs (13例) |
| **100/110 兼容登录前置握手（C1554）**<br>连接游戏服后客户端登录流程自动发送（实测 082 证实） | `Game C1554` `Client100Handshake1554`<br>实测 16B（未裁剪） | slot=0(BigEndianXteaSlot, bs=16B) | 无自动裁剪 | `LocalClient100HandshakeModule.cs :: HandshakeRoutes -> Handler(1554)` | `cls=1 op=1554` **Client100HandshakeAck1554**: 固定 1B [0x01] | 待 Ghidra 定位 | 实测 C2S=43次 (最新Run=0, len=16..16B)<br>测试: Client110TransportTests.cs (10例) |
| **100/110 兼容登录前置握手（C637）**<br>登录握手阶段客户端自动发送（frames.jsonl 实测证实） | `Game C637` `Client100Handshake637`<br>固定 0B 正文 | slot=7(HalfInitBlowfishSlot, bs=8B) | 无自动裁剪 | `LocalClient100HandshakeModule.cs :: HandshakeRoutes -> Handler(637)` | `cls=1 op=637` **Client100HandshakeAck637**: 固定 2B [0x01, 0x00] | 待 Ghidra 定位 | 实测 C2S=6次 (最新Run=0, len=0..0B)<br>测试: Client110TransportTests.cs (10例) |
| **UDP 端口/MAC 地址上报**<br>登录后客户端网络探测自动发送（frames.jsonl 实测证实） | `Game C2` `UdpReport (C2)`<br>15B + DSTR(mac)，自动裁剪块对齐零填充（实测 31B/32B） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: TryUdpReportLength(decryptedBody) | `Client110BridgeModule.cs :: StaticAckHandler(Client110UdpReport)` | `cls=1 op=2` **UdpReportAck (ACK2)**: 1B [0x01]，消费者 0x3f62550 立即返回 | `0x51FB150` (`0x1451FB150`)<br>`0x51FB84A` (`0x1451FB84A`)<br>`0x3F62550` (`0x143F62550`)<br>`0x3FCA626` (`0x143FCA626`)<br>`0x3FCA67F` (`0x143FCA67F`)<br>`0x3FD6D45` (`0x143FD6D45`)<br>...(+10) | 实测 C2S=4次 (最新Run=0, len=31..32B)<br>测试: Client110HostM5Tests.cs, Client110HostM8Tests.cs, Client110HostPartyTests.cs, Client110HostWeiyangTests.cs, Client110M1Tests.cs, Client110M5Tests.cs, Client110TransportTests.cs (18例) |
| **周期心跳 Ping**<br>客户端周期性定时发送（frames.jsonl 实测证实） | `Game C1715` `PingRequest (C1715)`<br>固定 17B（自动裁剪块对齐零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 17 | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=1715)` | `cls=1 op=1715` **PingAccepted (ACK1715)**: 5B（1B 成功 + U32 tick）；110CN 桥接下不附加 100 级疲劳刷新包 | 待 Ghidra 定位 | 实测 C2S=39次 (最新Run=0, len=17..17B)<br>测试: Client110TransportTests.cs (10例) |
| **退出游戏/返回频道确认**<br>点击退出游戏/选择频道或关闭客户端触发（frames.jsonl 实测证实） | `Game C3` `ExitRequest (C3)`<br>固定 1B reason（自动裁剪块对齐零填充） | slot=3(Twofish256Slot, bs=16B) | Trim: 1 | `Client110SocialModule.VisibilityHandler -> LocalEntryModule.Handler.HandleAsync (op=3)` | `cls=1 op=3` **ExitAccepted (ACK3)**: 5B 退出确认 | 待 Ghidra 定位 | 实测 C2S=54次 (最新Run=4, len=1..29B)<br>测试: Client110HostM5Tests.cs (1例) |

### 4.2 选角建角与进城

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **角色列表拉取（含 Mode3 他人信息查询）**<br>进入选角界面自动拉取（frames.jsonl 实测证实） | `Game C8` `CharacterListRequest (C8)`<br>固定 3B（自动裁剪块对齐零填充） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: 3 | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=8) + Client110EntryPackets.Roster` | `cls=0 op=2` **ActorNotice Mode2 Roster (N2)**: 110CN 角色列表：含 35B 装备外观摘要 (0x4301710)、80B 尾块（+64 为 1-based 展示位）、支持职业 0..16（含弓箭手） | `0x42FF409` (`0x1442FF409`)<br>`0x4305CB0` (`0x144305CB0`)<br>`0x4305EA8` (`0x144305EA8`)<br>`0x4306212` (`0x144306212`)<br>`0x43062CE` (`0x1443062CE`)<br>`0x4301710` (`0x144301710`) | 实测 C2S=38次 (最新Run=5, len=3..3B)<br>测试: Client110M1Tests.cs (2例) |
| **空角色槽位探测**<br>账号无角色进入选角界面时自动发送（源码 0x36ef90e 证实） | `Game C679` `EmptyRosterProbe (C679)`<br>固定 2B（[00,00] 或兼容 [20,00]，自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 2 | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=679)` | `cls=1 op=679` **EmptyRosterProbeRejected (ACK679)**: 3B [0,0,0]（Class1 统一 3B 失败包） | `0x36EF90E` (`0x1436EF90E`)<br>`0x45CA255` (`0x1445CA255`)<br>`0x45CA296` (`0x1445CA296`) | 未在日志触发<br>测试: Client110M1Tests.cs (2例) |
| **角色名查重**<br>创建角色界面点击检查重名/确认创建触发（frames.jsonl 实测证实） | `Game C692` `CharacterNameCheck (C692)`<br>DSTR(name, max 30)，自动裁剪零填充 | slot=6(KasumiSlot, bs=8B) | Trim: TryDynamicStringLength(decryptedBody, 0, 30) [条件: decryptedBody.Length >= 4] | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=692)` | `cls=1 op=692` **NameCheckAck (ACK692)**: 成功 1B [1]；重名/非法 3B [0, errLo, errHi] (err=20/23) | 待 Ghidra 定位 | 实测 C2S=4次 (最新Run=0, len=15..15B)<br>测试: Client110M1Tests.cs (2例) |
| **创建角色（支持 110CN 弓箭手 job=16）**<br>创建角色界面点击创建按钮（frames.jsonl 实测证实） | `Game C5` `CreateCharacter (C5)`<br>U8(job<=16) + DSTR(name<=30) + 12B/9B options，自动裁剪零填充 | slot=5(SkipjackSlot, bs=8B) | Trim: TryCreateCharacterLength(decryptedBody, bs) [条件: decryptedBody.Length >= 5] | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=5) + Client110EntryPackets.IsSupportedCreateOptions` | `cls=1 op=5` **CreateAccepted (ACK5)**: 成功返回建角摘要；失败 3B [0, errLo, errHi]<br>`cls=0 op=2` **ActorNotice Mode2 Roster (N2)**: 刷新最新 110CN 角色列表 | `0x6F0B90` (`0x1406F0B90`)<br>`0x420660` (`0x140420660`) | 实测 C2S=3次 (最新Run=0, len=28..28B)<br>测试: Client110HostM4Tests.cs, Client110M1Tests.cs (3例) |
| **选角展示位与排序保存**<br>待实测确认（选角界面拖拽排序/设置展示角色） | `Game C295` `RosterLayoutUpdate (C295)`<br>body[0]==0 为 12B，body[0]==1 为 11B（自动裁剪零填充） | slot=1(Cast5Slot, bs=8B) | Trim: decryptedBody[0] switch { 0 => 12, 1 => 11, _ => (int?)null } | `LocalEntryModule.cs -> LocalRosterLayoutModule.HandleAsync (op=295)` | `cls=1 op=295` **RosterLayoutAck (ACK295)**: 复用 100 级布局保存确认 | `0x4306212` (`0x144306212`) | 未在日志触发<br>测试: Client110M1Tests.cs (2例) |
| **选择角色进入游戏**<br>选角界面双击角色或点击“开始游戏”（frames.jsonl 实测证实） | `Game C4` `SelectCharacter (C4)`<br>固定 2B U16(index)（自动裁剪零填充） | slot=4(Aes128EcbSlot, bs=16B) | Trim: 2 | `Client110DungeonModule.SpecialRewardEntryWrapper -> LocalEntryModule.Handler.HandleAsync (op=4)` | `cls=1 op=4` **SelectAck (ACK4)**: 242B 110CN 选角回包 (0x3f60a40..0x3f6183e)：含 U32 initialTown、契约剩余时间、任务提醒及尾字段<br>`cls=0 op=1378` **ConvenienceWarpgateReset (N1378)**: 12B，regionId=0xFFFFFFFF 重置瞬移门避免污染目标地 (0x4007e30)<br>`cls=0 op=1734` **DungeonSpecialRewardCount (N1734)**: 46B 地下城特殊奖励次数计数 | `0x3F60A40` (`0x143F60A40`)<br>`0x3F60F7D` (`0x143F60F7D`)<br>`0x3F6128E` (`0x143F6128E`)<br>`0x3F617E0` (`0x143F617E0`)<br>`0x3F6183E` (`0x143F6183E`)<br>`0x587D5D0` (`0x14587D5D0`)<br>...(+2) | 实测 C2S=33次 (最新Run=4, len=2..2B)<br>测试: Client110HostM8Tests.cs, Client110M1Tests.cs (2例) |
| **返回角色选择界面**<br>游戏内菜单点击“选择角色”（frames.jsonl 实测证实） | `Game C7` `ReturnToRoster (C7)`<br>固定 0B 正文 | slot=7(HalfInitBlowfishSlot, bs=8B) | 无自动裁剪 | `Client110SocialModule.VisibilityHandler -> LocalEntryModule.Handler.HandleAsync (op=7)` | `cls=1 op=7` **ReturnAccepted (ACK7)**: 5B [1,0,0,0,0]（消费者 0x3f5f6a0 读取 U32）<br>`cls=0 op=2` **ActorNotice Mode2 Roster (N2)**: 重新下发 110CN 角色列表 | `0x3F5F6A0` (`0x143F5F6A0`)<br>`0x400C2A0` (`0x14400C2A0`)<br>`0x400C3F2` (`0x14400C3F2`)<br>`0x400C3FC` (`0x14400C3FC`) | 实测 C2S=7次 (最新Run=1, len=0..0B)<br>测试: Client110HostM5Tests.cs, Client110HostPartyTests.cs, Client110M1Tests.cs (4例) |
| **进城主同步与全模块初始投影（C120）**<br>选角后客户端完成场景加载自动触发（frames.jsonl 实测证实） | `Game C120` `TownSync (C120)`<br>固定 0B 正文 | slot=8(LittleEndianXteaSlot, bs=8B) | 无自动裁剪 | `包装链：Social -> Dungeon(SpecialReward) -> Festival -> MallGift -> QuestsCommerce -> AssetsSkills -> LocalEntryModule (op=120)` | `cls=1 op=120` **SyncAccepted (ACK120)**: 3B [0,0,0] (0x3f91f10)<br>`cls=0 op=362` **SceneIndexInitialize (N362)**: 3B 110CN 场景索引初始化 (0x447cb70，区别于 100 级 N376)<br>`cls=0 op=2` **ActorNotice Mode0 & Mode1 (N2)**: Mode0 含 196B 头部与 35B 装备摘要；Mode1 含 61B 头部、92B 属性与双技能树<br>`cls=0 op=13` **Inventory/CargoNotice (N13)**: list=0 背包(188B行)、list=2 个人仓库(6B+188B)、list=0x31 扩展仓(5B)、list=12 账号仓(9B)及特殊容器 list=1/7/45/46<br>`cls=0 op=14` **WornDeltaNotice (N14)**: list=3 穿戴装备 188B 行同步<br>`cls=0 op=124` **SceneComplete (N124)**: 4B U32(0) (0x4001550)<br>`cls=0 op=120` **TownSceneNotice (N120)**: 2B 城镇场景就绪<br>`cls=0 op=22` **PositionNotice (N22)**: 9B 坐标广播<br>`cls=0 op=23` **AreaNotice (N23)**: 16B U16(id)+U32(town)+U32(area)+U16(x)+U16(y)+U8(dir)+U8(state) (0x400ea60)<br>`cls=0 op=24` **TownNotice (N24)**: 10+9*n B 城镇角色投影 (0x3ffcc30)<br>`cls=0 op=53` **CeraWalletNotice (N53)**: 13B 点券钱包<br>`cls=0 op=376` **CommandLockNotice (N376)**: 1028B 技能指令锁 (0x144288b20)<br>`cls=0 op=19` **SkillsNotice (N19)**: 技能树与快捷栏快照<br>`cls=0 op=561` **ActiveQuestsNotice (N561)**: 3 组活跃任务列表 (0x3fcb9a0)<br>`cls=0 op=342` **ClearedQuestsNotice (N342)**: 稀疏 U32 已完成任务 ID (<40000, 0x3fd1a50)<br>`cls=0 op=292` **RepurchaseListNotice (N292)**: 回购列表 (188B行, 0x3fe5300)<br>`cls=0 op=413` **MileageNotice (N413)**: 13B 积分快照<br>`cls=0 op=851` **CashPurchaseLimitNotice (N851)**: 商城限购状态<br>`cls=0 op=889` **CrystalContractNotice (N889)**: 2B 晶体契约选择<br>`cls=0 op=938` **GoldExpansionNotice (N938)**: 1B 金币上限扩展状态<br>`cls=0 op=1850` **BattlePassInfoNotice (N1850)**: 21B 战令等级经验<br>`cls=0 op=1851` **BattlePassMissionsNotice (N1851)**: 419B 战令任务<br>`cls=0 op=1852` **BattlePassRewardsNotice (N1852)**: 25B 战令奖励位图<br>`cls=0 op=108` **EventVisibilityNotice (N108)**: 3+15*n B 活动开关总表<br>`cls=0 op=1018` **CollectBoxNotice (N1018)**: 收集箱槽位状态<br>`cls=0 op=2105` **FestivalLotteryNotice (N2105)**: 13B 节日抽奖面板状态 | `0x3F91F10` (`0x143F91F10`)<br>`0x447CB70` (`0x14447CB70`)<br>`0x3FDDA00` (`0x143FDDA00`)<br>`0x3FF9119` (`0x143FF9119`)<br>`0x4001550` (`0x144001550`)<br>`0x400EA60` (`0x14400EA60`)<br>...(+7) | 实测 C2S=38次 (最新Run=4, len=0..0B)<br>测试: Client110HostM2Tests.cs, Client110HostM3Tests.cs, Client110HostM6Tests.cs, Client110HostM7Tests.cs, Client110HostM8Tests.cs (4例) |
| **进城引导/开场同步（C143）**<br>进城或开场教学阶段客户端自动触发（frames.jsonl 实测证实） | `Game C143` `TownBootstrapSync (C143)`<br>固定 6B（自动裁剪零填充） | slot=3(Twofish256Slot, bs=16B) | Trim: 6 | `同 C120 包装链 -> LocalEntryModule.Handler.HandleAsync (op=143)` | `cls=1 op=143` **BootstrapAccepted (ACK143)**: 2B 引导同步确认，并视进城阶段触发与 C120 相同的投影 | 待 Ghidra 定位 | 实测 C2S=5次 (最新Run=0, len=6..6B)<br>测试: Client110HostM3Tests.cs, Client110HostM7Tests.cs (3例) |
| **城镇跨区域移动/赛丽亚房间传送门（C36）**<br>走入城镇传送门或点击赛丽亚快捷传送触发（frames.jsonl 实测证实） | `Game C36` `TownChangeRequest (C36)`<br>110CN 固定 25B（body[24]=warpKind，prevArea 支持 0xFFFF，自动裁剪零填充） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: Client110EntryPackets.TownChangeRequestBytes | `Client110SocialModule.VisibilityHandler -> LocalEntryModule.Handler.HandleAsync (op=36)` | `cls=0 op=23` **AreaNotice (N23)**: 16B 目标区域切换通知 (0x400ea60)<br>`cls=0 op=24` **TownNotice (N24)**: 10+9*n B 目标城镇快照 (0x3ffcc30)<br>`cls=1 op=36` **TownChangeRejected (ACK36)**: 失败时 11B：U8(0)+U16(0)+U32(town)+U32(area) (0x3f9ce70) | `0x3A3F87A` (`0x143A3F87A`)<br>`0x58B92E9` (`0x1458B92E9`)<br>`0x58B9371` (`0x1458B9371`)<br>`0x3F9CE70` (`0x143F9CE70`)<br>`0x3FD8B00` (`0x143FD8B00`) | 实测 C2S=17次 (最新Run=1, len=25..25B)<br>测试: Client110HostM4Tests.cs, Client110HostM7Tests.cs, Client110HostWeiyangTests.cs, Client110M1Tests.cs (6例) |
| **返回赛丽亚房间**<br>点击右下角/快捷按钮“返回赛丽亚房间”（frames.jsonl 实测证实） | `Game C1418` `RoomReturnRequest (C1418)`<br>固定 0B 正文 | slot=4(Aes128EcbSlot, bs=16B) | 无自动裁剪 | `Client110SocialModule.VisibilityHandler -> LocalEntryModule.Handler.HandleAsync (op=1418)` | `cls=1 op=1418` **RoomReturnAccepted (ACK1418)**: 5B 成功确认；拒绝 3B [0,0,0]<br>`cls=0 op=23` **AreaNotice (N23)**: 16B 切换至 (38, 1) 赛丽亚房间<br>`cls=0 op=24` **TownNotice (N24)**: 19B 赛丽亚房间快照 | 待 Ghidra 定位 | 实测 C2S=33次 (最新Run=2, len=0..0B)<br>测试: Client110HostM5Tests.cs (2例) |
| **城镇角色位置保存与副本断点恢复触发**<br>城镇内移动自动周期上报（frames.jsonl 实测证实） | `Game C35` `TownPositionReport (C35)`<br>固定 7B（自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 7 | `Client110SocialModule.VisibilityHandler -> Client110DungeonModule.TownRecoveryHandler -> LocalEntryModule (op=35)` | `cls=0 op=24` **TownNotice (N24)**: 单人无额外回包；多人同屏时向同场景在线玩家广播 N24；若有副本断点则触发 SendRecoveredEntryAsync | `0x3FAFF90` (`0x143FAFF90`)<br>`0x3FB0A49` (`0x143FB0A49`)<br>`0x3FB13B8` (`0x143FB13B8`) | 实测 C2S=37次 (最新Run=1, len=7..7B)<br>测试: Client110HostM4Tests.cs, Client110HostM5Tests.cs, Client110HostM8Tests.cs, Client110HostRubyHopeBPTests.cs, Client110HostWeiyangTests.cs, Client110M4Tests.cs (7例) |
| **城镇移动/站姿动作上报**<br>城镇内走动/转向/交互动作时自动发送（frames.jsonl 实测证实） | `Game C623` `TownMotionReport (C623)`<br>固定 13B（自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 13 | `Client110SocialModule.VisibilityHandler -> LocalEntryModule.Handler.HandleAsync (op=623)` | `cls=0 op=24` **TownNotice (N24)**: 单人无回包；多人公共城镇时广播位置变化 | 待 Ghidra 定位 | 实测 C2S=28次 (最新Run=0, len=13..13B)<br>测试: Client110HostM5Tests.cs (2例) |
| **决斗场频道信息查询**<br>待实测确认（进入决斗场频道查询） | `Game C195` `DuelChannelInfo (C195)`<br>固定 0B 正文 | slot=13(Multi2Slot, bs=8B) | 无自动裁剪 | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=195)` | `cls=1 op=195` **DuelChannelInfoAck (ACK195)**: 返回决斗场信息或不可用 | 待 Ghidra 定位 | 未在日志触发<br>测试: 无专项 Client110 用例 |

### 4.3 赛丽亚与偏好/选项

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **游戏设置保存（110CN 扩展至 506B）**<br>打开游戏设置并点击确认/切图或退场自动保存（frames.jsonl 实测证实） | `Game C197` `SaveGameOptions (C197)`<br>固定 510B = U32(506) + Raw(506)（由 100 级 372B 扩容；自动裁剪零填充） | slot=1(Cast5Slot, bs=8B) | Trim: Client110PreferencePackets.GameOptionBytes + 4 | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=197, 110CN 独立内存字典 _client110GameOptions)` | `cls=0 op=173` **RestoreGameOptions (N173)**: 518B（无快捷语）或 1118B（含双 300B 快捷语），消费者 0x3fd9a90 -> 0x4288fe0 + 0x4289df0 | `0x4289677` (`0x144289677`)<br>`0x428A416` (`0x14428A416`)<br>`0x3FD9A90` (`0x143FD9A90`)<br>`0x4288FE0` (`0x144288FE0`)<br>`0x4289DF0` (`0x144289DF0`) | 实测 C2S=22次 (最新Run=1, len=510..510B)<br>测试: Client110M1Tests.cs (3例) |
| **快捷键设置保存**<br>待实测确认（键位设置界面点击保存） | `Game C198` `SaveHotkeys (C198)`<br>6 + len B = U32(len<=1399) + Raw(len) + U8(isPerChar) + U8(layout)，自动裁剪零填充 | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: TryHotkeySaveLength(decryptedBody) [条件: decryptedBody.Length >= 7] | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=198) + Client110PreferencePackets.ReadHotkeySave` | `cls=0 op=440` **HotkeyNotice (N440)**: 进城/重登时通过 N440 还原 (0x3fdcc60，与 100 级线格式兼容) | `0x428A746` (`0x14428A746`)<br>`0x428A78B` (`0x14428A78B`)<br>`0x3FDCC60` (`0x143FDCC60`) | 未在日志触发<br>测试: Client110M1Tests.cs (3例) |
| **快捷聊天语保存（+1B 账号级标志）**<br>待实测确认（快捷聊天语编辑确认） | `Game C368` `SaveQuickChat (C368)`<br>固定 306B = U8(block 0|1) + U32(300) + Raw(300) + U8(isPerChar 0|1)（自动裁剪零填充） | slot=4(Aes128EcbSlot, bs=16B) | Trim: Client110SocialPackets.QuickChatSaveBytes | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=368) + Client110PreferencePackets.ReadQuickChatSave` | `cls=0 op=173` **RestoreGameOptions (N173)**: 随游戏设置 N173 下发还原（单向保存无 ACK） | `0x428A944` (`0x14428A944`)<br>`0x428A991` (`0x14428A991`) | S2C实测: S173:32次(518..518B)<br>测试: Client110M1Tests.cs, Client110M5Tests.cs (4例) |
| **剧情动画跳过位图上报（110CN 扩容至 40000 位）**<br>待实测确认（按 ESC 跳过剧情动画） | `Game C1417` `CinematicSkip (C1417)`<br>固定 2B U16(movieId < 40000)（自动裁剪零填充） | slot=3(Twofish256Slot, bs=16B) | Trim: 2 | `LocalClientPreferenceModule.cs :: LocalClientPreferenceModule.HandleAsync (op=1417)` | `cls=0 op=1352` **CinematicBitmap (N1352)**: 单向保存无 ACK；完整还原时 N1352 为 5004B (U32(5000)+5000B位图, 0x2a77970) | `0x2A73CE5` (`0x142A73CE5`)<br>`0x2A73D35` (`0x142A73D35`)<br>`0x2A77970` (`0x142A77970`)<br>`0x2A77A13` (`0x142A77A13`) | 未在日志触发<br>测试: Client110M1Tests.cs (3例) |
| **任务追踪提醒保存**<br>待实测确认（勾选/取消右侧任务追踪） | `Game C498` `QuestNotifications (C498)`<br>1 + 4*count B (count<=4, questId<65535)（自动裁剪零填充） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: 1 + 4 * decryptedBody[0] [条件: decryptedBody[0] <= 4] | `LocalClientPreferenceModule.cs :: LocalClientPreferenceModule.HandleAsync (op=498)` | （单向无回包） | `0x3EBC460` (`0x143EBC460`) | 未在日志触发<br>测试: Client110M1Tests.cs (3例) |
| **冒险团资料/命名/远征/挑战/每日（基础路由）**<br>打开冒险团界面（C1395 已有 frames.jsonl 实测；其余待实测确认） | `Game C1395` `AdventureProfileRequest (C1395; 另含 1430/1436/1468/1469/1470/1723/1805)`<br>C1395=2B, C1430/1436=DSTR(<=16), C1468/1470/1723=2B, C1469=7B（均含零填充裁剪） | slot=9(TweakedAnubisSlot, bs=16B) | Trim: 2 | `LocalEntryModule.cs -> LocalAdventureModule / LocalAradDailyModule` | `cls=1 op=1395` **AdventureProfileAck (ACK1395)**: 1B [1]（实测 len=1） | 待 Ghidra 定位 | 实测 C2S=2次 (最新Run=0, len=2..2B)<br>测试: 无专项 Client110 用例 |

### 4.4 背包装备与喂养

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **背包/仓库/穿戴物品移动与穿脱**<br>待实测确认（拖拽移动背包/仓库/装备栏物品或右键穿脱） | `Game C19` `InventoryMove (C19)`<br>固定 28B（自动裁剪零填充） | slot=5(SkipjackSlot, bs=8B) | Trim: 28 | `Client110AssetsSkillsModule.cs :: MoveHandler (op=19)` | `cls=1 op=19` **MoveAck (ACK19)**: 接受/拒绝移动确认<br>`cls=0 op=13` **BagOrCargoRefresh (N13)**: 按涉及容器下发 188B 行（list=0/2/0x31/12）(0x143fdda00)<br>`cls=0 op=14` **WornDelta (N14)**: 涉及穿戴 list=3 时下发 188B 穿戴增量，拒绝时重断言槽位 (0x143fed210)<br>`cls=0 op=2` **ActorNotice Mode0/Mode1 (N2)**: 非副本穿脱装备时刷新属性与武器外观 | `0x3FDDA00` (`0x143FDDA00`)<br>`0x3FED210` (`0x143FED210`)<br>`0x3FEDCAE` (`0x143FEDCAE`)<br>`0x3FEDDAC` (`0x143FEDDAC`)<br>`0x4301710` (`0x144301710`) | S2C实测: S19:20次(140..214B), S13:161次(3..3765B)<br>测试: Client110HostM2Tests.cs, Client110HostWeiyangTests.cs, Client110M2Tests.cs (5例) |
| **背包/仓库整理（110CN 非 Protobuf 置换数组）**<br>点击背包/仓库“整理”按钮（frames.jsonl 实测证实） | `Game C20` `InventorySort (C20)`<br>4 + 2*count B = U8(list) + U8(cat) + U16(cnt) + cnt*U16(newPos)（自动裁剪零填充） | slot=6(KasumiSlot, bs=8B) | Trim: Client110AssetsPackets.TrySortRequestLength(decryptedBody) | `Client110AssetsSkillsModule.cs :: SortHandler (op=20)` | `cls=0 op=13` **BagOrCargoRefresh (N13)**: 刷新对应容器 188B 快照（支持 list=0/2/0x31/12）<br>`cls=1 op=20` **SortAccepted (ACK20)**: 9B 整理完成确认 | `0x4698CB0` (`0x144698CB0`)<br>`0x4301710` (`0x144301710`) | 实测 C2S=10次 (最新Run=1, len=6..8B)<br>测试: Client110HostM2Tests.cs, Client110M2Tests.cs (4例) |
| **物品丢弃**<br>待实测确认（拖出背包丢弃物品） | `Game C18` `InventoryDiscard (C18)`<br>5 + pbLen B = U32(pbLen) + protobuf + U8(state)（仅零填充裁剪已接入，110CN Host 未单独挂载路由） | slot=4(Aes128EcbSlot, bs=16B) | Trim: Client110AssetsPackets.TryDiscardRequestLength(decryptedBody) | `未在 GameplayRoutes client110Bridge 链中挂载（仅 Client110PacketCodec.TrimKnownC2SPadding 已支持）` | （单向无回包） | `0x3AAA480` (`0x143AAA480`)<br>`0x3F06AB0` (`0x143F06AB0`)<br>`0x3F06EF1` (`0x143F06EF1`)<br>`0x3F06F1E` (`0x143F06F1E`)<br>`0x3F06F34` (`0x143F06F34`)<br>`0x3F06F55` (`0x143F06F55`)<br>...(+7) | 未在日志触发<br>测试: Client110M2Tests.cs (2例) |
| **装备分解**<br>待实测确认（NPC/玩家分解机分解装备） | `Game C26` `EquipmentDisassemble (C26)`<br>8 + 2*count B (1<=count<=56)（自动裁剪零填充） | slot=12(NoekeonSlot, bs=16B) | Trim: 8 + 2 * decryptedBody[7] [条件: decryptedBody.Length >= 8 && decryptedBody[7] is >= 1 and <= 56] | `Client110FestivalItemsModule.cs :: DisassembleHandler (op=26)` | `cls=1 op=26` **DisassembleAck (ACK26)**: 分解结果确认；失败严格 3B [0,errLo,errHi]<br>`cls=0 op=13` **OrdinaryBag (N13)**: 188B 背包刷新 | 待 Ghidra 定位 | S2C实测: S13:161次(3..3765B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **装备强化/增幅（+10B 武器流光尾）**<br>待实测确认（凯丽/克伦特强化或增幅装备） | `Game C80` `EquipmentUpgrade (C80)`<br>12B + DSTR(name<=512) + 4B + U8(110CN extraTail)（slot 10, bs=4，自动裁剪零填充） | slot=10(Xor32Slot, bs=4B) | Trim: TryEquipmentUpgradeLength(decryptedBody) | `Client110FestivalItemsModule.cs :: Upgrade80Handler (op=80)` | `cls=1 op=80` **UpgradeAccepted37 (ACK80)**: 37B 标准（27B 旧版 + 10B 武器流光 0x3fa3b13..34）；失败 3B<br>`cls=0 op=13` **OrdinaryBag (N13)**: 188B 背包刷新<br>`cls=0 op=14` **WornDelta (N14)**: 188B 穿戴装备刷新<br>`cls=0 op=2` **ActorNotice Mode0/Mode1 (N2)**: 属性与武器流光外观刷新 | `0x468E31D` (`0x14468E31D`)<br>`0x468E42B` (`0x14468E42B`)<br>`0x468EB6F` (`0x14468EB6F`)<br>`0x468ECAF` (`0x14468ECAF`)<br>`0x3FA2950` (`0x143FA2950`)<br>`0x3FA3B13` (`0x143FA3B13`)<br>...(+1) | S2C实测: S13:161次(3..3765B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **武器锻造**<br>待实测确认（小铁柱锻造武器） | `Game C430` `EquipmentForge (C430)`<br>9B + DSTR(name<=512) + U8(mode)（slot 10, bs=4，自动裁剪零填充） | slot=10(Xor32Slot, bs=4B) | Trim: TryForgeLength(decryptedBody) | `Client110FestivalItemsModule.cs :: Forge430Handler (op=430)` | `cls=1 op=430` **ForgeAck (ACK430)**: 锻造结果确认；失败 3B<br>`cls=0 op=13` **OrdinaryBag (N13)**: 188B 背包刷新<br>`cls=0 op=14` **WornDelta (N14)**: 188B 穿戴刷新 | `0x468773F` (`0x14468773F`) | S2C实测: S13:161次(3..3765B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **黄金增幅书/异界气息净化书**<br>待实测确认（使用黄金增幅书/异界气息清除卷/净化书） | `Game C205` `AmplifyBook (C205)`<br>固定 18B（无 DSTR，新增前置 U32 prefixParam；slot 9, bs=16，自动裁剪零填充） | slot=9(TweakedAnubisSlot, bs=16B) | Trim: 18 | `Client110FestivalItemsModule.cs :: AmplifyBook205Handler (op=205)` | `cls=1 op=205` **AmplifyBookAccepted110 (ACK205)**: 17B (action!=2) / 18B (action==2，含 U8 level)，偏移 8 的 U32 为目标容器（背包 0、穿戴 3，0x3f89c51）<br>`cls=0 op=13` **OrdinaryBag (N13)**: 188B 背包刷新<br>`cls=0 op=14` **WornDelta (N14)**: 188B 穿戴刷新 | `0x466EDD0` (`0x14466EDD0`)<br>`0x466EE99` (`0x14466EE99`)<br>`0x3F898B0` (`0x143F898B0`)<br>`0x3F89BA5` (`0x143F89BA5`)<br>`0x3F89BE6` (`0x143F89BE6`)<br>`0x3F89C01` (`0x143F89C01`) | S2C实测: S13:161次(3..3765B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **装备品级调整箱（普通/神话全属性/神话单属性）**<br>待实测确认（使用品级调整箱 C81 / 神话转换器 C1733 / C1826） | `Game C81` `QualityBox (C81; 同组 C1733 / C1826)`<br>C81=11B, C1733=5B, C1826=6B（110CN 均插入 1B dstList，自动裁剪零填充） | slot=11(KhazadSlot, bs=8B) | Trim: 11 | `Client110FestivalItemsModule.cs :: QualityBoxHandler (op=81, 1733, 1826)` | `cls=1 op=81` **QualityBoxAck (ACK81 / ACK1733 / ACK1826)**: 调整结果确认；失败 3B<br>`cls=0 op=14` **BagOrWornDelta (N14)**: 188B 目标装备与消耗品刷新 | `0x468C242` (`0x14468C242`)<br>`0x468C2C2` (`0x14468C2C2`)<br>`0x1B1C84F` (`0x141B1C84F`)<br>`0x1B1C899` (`0x141B1C899`)<br>`0x44353EB` (`0x1444353EB`)<br>`0x4435438` (`0x144435438`) | S2C实测: S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **宝珠附魔（装备附魔 & 宠物附魔）**<br>待实测确认（右键使用附魔宝珠点击装备或宠物） | `Game C272` `BeadEnchant (C272)`<br>固定 10B（自动裁剪零填充） | slot=6(KasumiSlot, bs=8B) | Trim: 10 | `Client110FestivalItemsModule.cs :: BeadEnchantHandler (op=272)` | `cls=1 op=272` **BeadEnchantAck (ACK272)**: 附魔成功确认；失败 3B [0,19,0]<br>`cls=0 op=13` **OrdinaryBag / PetBag (N13)**: 188B 背包/宠物栏刷新<br>`cls=0 op=14` **WornDelta (N14)**: 188B 穿戴装备/宠物刷新<br>`cls=0 op=2` **ActorNotice Mode0/Mode1 (N2)**: 属性与外观刷新 | 待 Ghidra 定位 | S2C实测: S13:161次(3..3765B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs (2例) |
| **时装徽章镶嵌 / 装备徽章镶嵌 / 装备镶嵌栏开启**<br>待实测确认（Shift+右键镶嵌徽章或使用镶嵌栏开启装置） | `Game C201` `AvatarEmblem (C201; 同组 C907 / C908)`<br>C201=9+7*n B, C907=8+7*n B（尾增 1B extraTail）, C908=8B（均自动裁剪零填充） | slot=5(SkipjackSlot, bs=8B) | Trim: 9 + 7 * decryptedBody[7] [条件: decryptedBody.Length >= 9 && decryptedBody[7] is >= 1 and <= 32] | `Client110FestivalItemsModule.cs :: AvatarEmblemHandler(201) / EquipmentEmblemHandler(907) / EquipmentSocketHandler(908)` | `cls=1 op=201` **EmblemAck (ACK201 / ACK907)**: 镶嵌确认；失败 3B<br>`cls=1 op=908` **EquipmentSocketAccepted5 (ACK908)**: 5B 重构布局：U8(1)+U16(targetSlot)+U16(materialSlot) (0x3f6c870)<br>`cls=0 op=13` **BagOrAvatarRefresh (N13)**: 188B 背包/时装栏刷新<br>`cls=0 op=14` **WornDelta (N14)**: 188B 穿戴刷新 | `0x559192E` (`0x14559192E`)<br>`0x55918F2` (`0x1455918F2`)<br>`0x55919F7` (`0x1455919F7`)<br>`0x43F5DDE` (`0x1443F5DDE`)<br>`0x43F5E43` (`0x1443F5E43`)<br>`0x3F6C870` (`0x143F6C870`)<br>...(+3) | S2C实测: S13:161次(3..3765B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **一键修理装备**<br>商店/副本结算界面的“全部修理”按钮（frames.jsonl 实测证实） | `Game C217` `OneClickRepair (C217)`<br>固定 3B（自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 3 | `Client110MallGiftModule.cs :: OneClickRepairHandler (op=217)` | `cls=1 op=217` **OneClickRepairAck (ACK217)**: 成功 10B / 失败 3B<br>`cls=0 op=14` **BagAndWornDelta (N14)**: 188B 金币与穿戴耐久度更新 | 待 Ghidra 定位 | 实测 C2S=2次 (最新Run=0, len=3..3B)<br>测试: Client110HostM6Tests.cs (1例) |
| **装备自动修理（契约权限检查）**<br>进图或装备耐久下降时客户端自动触发（frames.jsonl 实测证实） | `Game C23` `AutomaticRepair (C23)`<br>固定 8B（自动裁剪零填充；兼容 7B/8B 形态） | slot=9(TweakedAnubisSlot, bs=16B) | Trim: 8 | `Client110DungeonModule.cs :: RepairHandler (op=23)` | `cls=1 op=23` **AutomaticRepairAck (ACK23)**: 无自动修理契约时 3B 拒绝；有权限时修理并刷新 188B N13/N14 | `0x400EA60` (`0x14400EA60`) | 实测 C2S=8次 (最新Run=1, len=8..8B)<br>测试: Client110HostM4Tests.cs, Client110HostM8Tests.cs, Client110HostPartyTests.cs, Client110HostSemiRaidTests.cs (6例) |
| **魔法封印解封/变换**<br>解封走 C393；变换窗口按钮走 C429 | `Game C393` `MagicSeal (C393)` 解封 4B；`Game C429` 变换 6B（U16槽 + U16保留0 + U8保留0 + U8词条下标，16B分组零填充） | slot=1(Cast5Slot, bs=8B) / C429 slot=9(bs=16B) | C429 Trim: 6 | `Client110MallGiftModule.cs :: MagicSealHandler (op=393) / MagicSealChangeHandler (op=429)` | `cls=1 op=393` **MagicSealAck (ACK393)**: 解封确认<br>`cls=1 op=429` **MagicSealChangeAck (ACK429)**: 变换确认<br>`cls=0 op=14` **OrdinaryBagDelta (N14)**: 金币钱包行 + 188B 装备行 | 待 Ghidra 定位 | S2C实测: S14:60次(191..2823B); C429实测 `1500000000` 槽21词条0<br>测试: Client110HostM6Tests.cs, MagicSealProtocolTests.cs |
| **账号金库开启/升级与存取金币**<br>待实测确认（仓库界面点击账号金库开启/升级/存钱/取钱） | `Game C305` `AccountCargoOps (C305开启 / C306升级 / C307存金币 / C308取金币)`<br>C305/306=0B, C307/308=4B U32(gold)（自动裁剪零填充） | slot=11(KhazadSlot, bs=8B) | 无自动裁剪 | `Client110MallGiftModule.cs :: AccountCargoUpgradeHandler(305/306) / AccountCargoGoldHandler(307/308)` | `cls=1 op=305` **AccountCargoAck (ACK305..308)**: 操作确认 (0x3f8f180 / 0x3f8f240 / 0x3f8f310 / 0x3f8f3d0)<br>`cls=0 op=13` **CargoAndBagRefresh (N13)**: 188B 账号仓(list=12)与背包(list=0)刷新 | `0x3F8F180` (`0x143F8F180`)<br>`0x3F8F240` (`0x143F8F240`)<br>`0x3F8F310` (`0x143F8F310`)<br>`0x3F8F3D0` (`0x143F8F3D0`) | S2C实测: S13:161次(3..3765B)<br>测试: Client110HostM6Tests.cs (1例) |

### 4.5 技能与邮件

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **技能学习/升级与返还**<br>待实测确认（技能窗口点击学习/加点确认） | `Game C29` `SkillTraining (C29)`<br>3 + 4*cnt (+4B校验尾) B（自动裁剪零填充） | slot=1(Cast5Slot, bs=8B) | Trim: Client110SkillsMailPackets.TrySkillTrainingLength(decryptedBody) | `Client110AssetsSkillsModule.cs :: SkillHandler (op=29)` | `cls=1 op=29` **SkillTrainingAck (ACK29)**: SP/TP 与变更技能行；失败 3B<br>`cls=0 op=19` **SkillsNotice (N19)**: 刷新技能与连招快照 | `0x3FBF740` (`0x143FBF740`) | S2C实测: S29:32次(129..217B), S19:20次(140..214B)<br>测试: Client110HostM2Tests.cs, Client110HostM4Tests.cs, Client110HostM8Tests.cs, Client110HostPartyTests.cs, Client110HostWeiyangTests.cs, Client110M2Tests.cs, Client110M4Tests.cs (8例) |
| **技能快捷栏配置/重置/双技能栏切换/快捷栏排序**<br>待实测确认（拖拽技能到快捷栏 C28 / 切换流派 C260 / 洗点 C483 / 排序 C778） | `Game C28` `SkillSlotAndStyle (C28配置 / C260切换 / C483重置 / C778排序)`<br>C28=12B, C260=5B, C483=2B, C778=28B（全部自动裁剪零填充） | slot=0(BigEndianXteaSlot, bs=16B) | Trim: 12 | `Client110AssetsSkillsModule.cs :: SkillHandler(28/260/483) & QuickSlotSortHandler(778)` | `cls=1 op=28` **SkillAck (ACK28 / ACK260 / ACK483 / ACK778)**: 各操作对应确认；失败 3B<br>`cls=0 op=376` **CommandLockNotice (N376)**: 切换/重置时重投影 1028B 指令锁<br>`cls=0 op=19` **SkillsNotice (N19)**: 技能与快捷栏刷新 | `0x3FB5650` (`0x143FB5650`) | S2C实测: S28:8次(41..41B), S376:36次(1028..1028B)<br>测试: Client110HostM2Tests.cs, Client110HostM4Tests.cs, Client110HostM8Tests.cs, Client110HostPartyTests.cs, Client110HostSemiRaidTests.cs, Client110HostWeiyangTests.cs, Client110M4Tests.cs (7例) |
| **技能手搓指令锁保存（110CN 翻倍至 1024B）**<br>技能面板右键锁定/解锁手搓指令或进城同步触发（frames.jsonl 实测证实） | `Game C439` `SkillCommandLockSave (C439)`<br>固定 1028B = U32(1024) + Raw(1024)（100 级为 512B；自动裁剪零填充） | slot=5(SkipjackSlot, bs=8B) | Trim: Client110SkillsMailPackets.CommandLockPacketBytes | `Client110AssetsSkillsModule.cs :: CommandLocksHandler (op=439)` | `cls=0 op=376` **CommandLockNotice (N376)**: 1028B 技能指令锁块 (0x144288b20)<br>`cls=1 op=439` **CommandLockSaveAck (ACK439)**: 成功 1B [1]；失败 3B [0,errLo,errHi] | `0x4288B20` (`0x144288B20`)<br>`0x428A38C` (`0x14428A38C`) | 实测 C2S=16次 (最新Run=1, len=1028..1028B)<br>测试: Client110HostM2Tests.cs, Client110M2Tests.cs (4例) |
| **技能自定义手搓指令保存**<br>待实测确认（技能窗口修改自定义按键指令点击确定） | `Game C331` `ManualCommandSave (C331)`<br>1 + sum(3 + keyLen) B（自动裁剪零填充） | slot=9(TweakedAnubisSlot, bs=16B) | Trim: Client110SkillsMailPackets.TryManualCommandSaveLength(decryptedBody) | `Client110AssetsSkillsModule.cs :: CommandSaveHandler (op=331)` | `cls=1 op=331` **ManualCommandAck (ACK331)**: 成功 1B [1]；失败 3B [0,errLo,errHi] (0x143f9e560，0流读) | `0x3F9E560` (`0x143F9E560`) | 未在日志触发<br>测试: Client110HostM2Tests.cs, Client110M2Tests.cs (4例) |
| **打开邮箱并拉取邮件列表**<br>点击城镇邮箱或快捷邮箱图标（frames.jsonl 实测证实） | `Game C96` `OpenMailbox (C96)`<br>固定 1B U8(tab)（0=普通邮箱；自动裁剪零填充） | slot=12(NoekeonSlot, bs=16B) | Trim: 1 | `Client110AssetsSkillsModule.cs :: OpenMailboxHandler (op=96)` | `cls=1 op=96` **OpenMailboxAck (ACK96)**: 4B = U8(1)+U8(tab)+U16(notLoaded) (0x143f8a950)<br>`cls=0 op=97` **MailListNotice (N97)**: 110CN 邮件列表，附件内嵌 188B ItemRow (0x1440080c0) | `0x4AFC757` (`0x144AFC757`)<br>`0x3F8A950` (`0x143F8A950`)<br>`0x40080C0` (`0x1440080C0`) | 实测 C2S=14次 (最新Run=1, len=1..1B)<br>测试: Client110HostM2Tests.cs, Client110M2Tests.cs (4例) |
| **提取邮件附件/金币（64位 ClaimId）**<br>待实测确认（邮箱内点击收取单封或全部收取） | `Game C95` `ReceiveMail (C95)`<br>5 + 8*cnt B = U8(tab) + U32(cnt) + cnt*I64(claimId)（自动裁剪零填充） | slot=11(KhazadSlot, bs=8B) | Trim: Client110SkillsMailPackets.TryReceiveMailLength(decryptedBody) | `Client110AssetsSkillsModule.cs :: ReceiveMailHandler (op=95)` | `cls=1 op=95` **ReceiveMailAck (ACK95)**: 6 + 20*cnt B = U8(1)+U8(tab)+U32(cnt)+cnt*[I64(mailId)+I64(claimId)+U32(0)] (0x143f8a770)<br>`cls=0 op=13` **OrdinaryBag (N13)**: 188B 背包刷新<br>`cls=0 op=97` **MailListNotice (N97)**: 刷新邮件列表 | `0x4AF7CF1` (`0x144AF7CF1`)<br>`0x4AFE897` (`0x144AFE897`)<br>`0x3F8A770` (`0x143F8A770`) | S2C实测: S13:161次(3..3765B), S97:14次(6..6B)<br>测试: Client110HostM2Tests.cs, Client110M2Tests.cs (4例) |
| **邮件已读/保存/删除状态变更**<br>待实测确认（点开阅读、勾选保存或删除邮件） | `Game C134` `MailStateChange (C134)`<br>6 + 8*cnt B = U32(cnt) + cnt*I64 + U16(state)（自动裁剪零填充） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: Client110SkillsMailPackets.TryMailStateChangeLength(decryptedBody) | `Client110AssetsSkillsModule.cs :: MailStateChangeHandler (op=134)` | `cls=1 op=134` **MailChangedAck (ACK134)**: 状态更新确认<br>`cls=0 op=97` **MailListNotice (N97)**: 刷新邮件列表 | 待 Ghidra 定位 | S2C实测: S97:14次(6..6B)<br>测试: Client110HostM2Tests.cs, Client110M2Tests.cs (3例) |
| **寄信收件人查询与发送玩家邮件**<br>待实测确认（写信页点击查询角色 C324 / 点击发送邮件 C94） | `Game C324` `MailRecipientLookupAndSend (C324查人 / C94发信)`<br>C324=DSTR(name<=19)+U8(server); C94=DSTR(name)+U32(gold)+11B+DSTR(body<=510)+U32+U8（均自动裁剪零填充） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: TryMailRecipientLength(decryptedBody) | `Client110AssetsSkillsModule.cs :: RecipientLookupHandler(324) & SendPlayerMailHandler(94)` | `cls=1 op=324` **RecipientFoundAck (ACK324)**: 尾随 4x U8(0)（100级为3字节，第3字节非0会弹阻断窗, 0x143f8f100）<br>`cls=1 op=94` **PlayerMailSendAck (ACK94)**: 发送结果确认 + 188B N13 背包刷新 | `0x4AE34A5` (`0x144AE34A5`)<br>`0x4AEB4BD` (`0x144AEB4BD`)<br>`0x3F8F100` (`0x143F8F100`) | 未在日志触发<br>测试: Client110HostM2Tests.cs, Client110M2Tests.cs (4例) |

### 4.6 任务与商店

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **接取任务 / 放弃任务 / 触发进度与答题 / 提交完成**<br>任务面板接取/触发/完成任务（C31 已有 frames.jsonl 实测，C32/C33/C34 待实测确认） | `Game C31` `QuestLifecycle (C31接取 / C32放弃 / C33触发&答题 / C34完成)`<br>C31=2B/4B, C32=4B, C33=9B/10B(U16(33)+U16(id)+U32(trigger)+[U8(inc)]+U8(0)), C34=10B（均自动裁剪零填充） | slot=3(Twofish256Slot, bs=16B) | Trim: TryQuestAcceptLength(decryptedBody) [条件: decryptedBody.Length >= 4] | `Client110QuestsCommerceModule.cs :: QuestHandler (op=31, 32, 33, 34)` | `cls=1 op=31` **QuestAck (ACK31 / ACK32 / ACK33 / ACK34)**: 对应操作确认（C34 含普通/觉醒/副职业完成）<br>`cls=0 op=561` **ActiveQuestsNotice (N561)**: 110CN 三组活跃任务列表 (0x3fcb9a0)<br>`cls=0 op=342` **ClearedQuestsNotice (N342)**: 稀疏 U32 已完成 ID (<40000, 0x3fd1a50)<br>`cls=0 op=13` **OrdinaryBag (N13)**: 发放任务物品/奖励时刷新 188B 背包<br>`cls=0 op=37` **CharacterStateNotice (N37)**: 升级时先于 N2 Mode0 下发 (0x3fd6d45) | `0x3EBC530` (`0x143EBC530`)<br>`0x3EBC5A4` (`0x143EBC5A4`)<br>`0x3EBC5BF` (`0x143EBC5BF`)<br>`0x3EBC5CE` (`0x143EBC5CE`)<br>`0x3C5EF20` (`0x143C5EF20`)<br>`0x3FCB9A0` (`0x143FCB9A0`)<br>...(+6) | 实测 C2S=9次 (最新Run=0, len=4..16B)<br>测试: Client110HostM3Tests.cs, Client110HostM4Tests.cs, Client110HostRubyHopeBPTests.cs, Client110HostWeiyangTests.cs, Client110M3Tests.cs, Client110M4Tests.cs (5例) |
| **NPC 商店购买物品（188B 行 ACK21）**<br>待实测确认（NPC 商店界面点击购买） | `Game C21` `NpcShopBuy (C21)`<br>固定 17B（自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 17 | `Client110QuestsCommerceModule.cs :: NpcBuyHandler (op=21)` | `cls=1 op=21` **BuyAccepted (ACK21)**: 206B 固定（1+4*U32+188B itemRow+U8 tailCount, 0x3f715b0）；失败 3B<br>`cls=0 op=14` **BagDelta (N14)**: 多槽发放时 188B 增量<br>`cls=0 op=13` **OrdinaryBag (N13)**: 188B 背包刷新 | `0x3F715B0` (`0x143F715B0`)<br>`0x13FAF40` (`0x1413FAF40`) | S2C实测: S14:60次(191..2823B), S13:161次(3..3765B)<br>测试: Client110HostM3Tests.cs, Client110M3Tests.cs (2例) |
| **NPC 商店出售物品并写入回购账本**<br>待实测确认（NPC 商店出售物品） | `Game C22` `NpcShopSell (C22)`<br>9 + 11*count B (count>0)（自动裁剪零填充） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: 9 + 11 * decryptedBody[8] [条件: decryptedBody.Length >= 9 && decryptedBody[8] > 0] | `Client110QuestsCommerceModule.cs :: NpcSellHandler (op=22)` | `cls=1 op=22` **SoldAck (ACK22)**: 出售确认<br>`cls=0 op=13` **OrdinaryBag (N13)**: 188B 背包刷新<br>`cls=0 op=292` **RepurchaseList (N292)**: 1 + 192*n B（每条 U32价格 + 188B ItemRow, 0x3fe5300） | `0x3FE5300` (`0x143FE5300`) | S2C实测: S22:33次(9..9B), S13:161次(3..3765B)<br>测试: Client110HostM3Tests.cs, Client110M3Tests.cs (1例) |
| **NPC 商店回购已售物品**<br>NPC 商店回购页点击回购（frames.jsonl 实测证实） | `Game C310` `NpcRepurchase (C310)`<br>固定 5B = U8(index) + U32(npcId)（自动裁剪零填充） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: Client110CommercePackets.RepurchaseRequestBytes | `Client110QuestsCommerceModule.cs :: RepurchaseHandler (op=310)` | `cls=1 op=310` **RepurchaseAck (ACK310)**: 成功 3B = U8(1)+U16(targetSlot)；失败 3B = U8(0)+U16(err) (0x3f900b0)<br>`cls=0 op=292` **RepurchaseList (N292)**: 刷新剩余回购列表 | `0x539704A` (`0x14539704A`)<br>`0x539771F` (`0x14539771F`)<br>`0x3F900B0` (`0x143F900B0`) | 实测 C2S=9次 (最新Run=1, len=5..5B)<br>测试: Client110HostM3Tests.cs, Client110M3Tests.cs (2例) |
| **NPC 限购次数查询（110CN 6 张限购表）**<br>打开 NPC 商店时客户端自动查询（frames.jsonl 实测证实） | `Game C707` `ShopPurchaseCount (C707)`<br>固定 4B U32(npcId)（自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 4 | `Client110MallGiftModule.cs :: ShopPurchaseCountHandler (op=707)` | `cls=1 op=707` **ShopPurchaseCount6Tables (ACK707)**: 空表严格 25B = U8(1) + 6*I32(0)（100级为4表，110CN新增2张第三维限购表, 0x3f9e220） | `0x3BF123C` (`0x143BF123C`)<br>`0x3F9E220` (`0x143F9E220`) | 实测 C2S=19次 (最新Run=1, len=4..8B)<br>测试: Client110HostM6Tests.cs, Client110M1Tests.cs (4例) |
| **经验书 / 升级券使用**<br>待实测确认（右键使用经验胶囊 C30 / 升级券 C410） | `Game C30` `ExperienceBookAndLevelTicket (C30经验书 / C410升级券)`<br>C30=3B (U16 slot + U8 flag), C410=3B（均自动裁剪零填充） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: Client110CommercePackets.ExperienceBookRequestBytes | `Client110QuestsCommerceModule.cs :: ExperienceBookHandler(30) & LevelTicketHandler(410)` | `cls=1 op=30` **ExperienceBookAck (ACK30)**: 经验书使用确认<br>`cls=1 op=410` **LevelTicketAccepted (ACK410)**: 16B = U8(1)+U16(slot)+U8(list)+U64(expDelta)+U16(sp)+U16(tp) (0x3f94860)<br>`cls=0 op=37` **CharacterStateNotice (N37)**: 升级时刷新等级经验 SP/TP<br>`cls=0 op=2` **ActorNotice Mode0 (N2)**: 等级外观刷新 | `0x46961D0` (`0x1446961D0`)<br>`0x3F94860` (`0x143F94860`) | S2C实测: S30:32次(5..5B), S37:231次(1..91B)<br>测试: Client110HostM3Tests.cs, Client110M3Tests.cs (2例) |
| **转职书 / 职业变更 / 转职确认**<br>待实测确认（使用转职书 C494 / 职业替换 C777 / 转职选择 C1880） | `Game C494` `ClassChange (C494转职书 / C777替换 / C1880转职)`<br>C494=3B/4B (AES16裁剪至4B), C777=15B, C1880=14B（全部自动裁剪零填充） | slot=4(Aes128EcbSlot, bs=16B) | Trim: Client110CommercePackets.TryClassChangeScrollLength(decryptedBody) | `Client110QuestsCommerceModule.cs :: ClassChangeHandler (op=494, 777, 1880)` | `cls=1 op=494` **ClassChangeAck (ACK494 / ACK777 / ACK1880)**: 转职结果确认 + N2 Mode0/Mode1 + 技能/任务刷新 | `0x2AAD13E` (`0x142AAD13E`)<br>`0x4590E97` (`0x144590E97`)<br>`0x2D532D1` (`0x142D532D1`)<br>`0x2D55D6B` (`0x142D55D6B`) | 未在日志触发<br>测试: Client110HostM3Tests.cs, Client110M3Tests.cs (2例) |

### 4.7 商城与礼包

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **点券余额查询**<br>打开商城或进城时自动请求（frames.jsonl 实测证实） | `Game C63` `CeraQuery (C63)`<br>固定 0B 正文 (0x3870edd) | slot=7(HalfInitBlowfishSlot, bs=8B) | 无自动裁剪 | `Client110MallGiftModule.cs :: CeraQueryHandler -> LocalEntryModule (op=63)` | `cls=1 op=63` **CeraQueryAck (ACK63)**: 1B [1]<br>`cls=0 op=53` **CeraWalletNotice (N53)**: 13B 点券钱包通知 (0x3ffecf0) | `0x3870EDD` (`0x143870EDD`)<br>`0x3FFECF0` (`0x143FFECF0`) | 实测 C2S=13次 (最新Run=1, len=0..0B)<br>测试: Client110HostM6Tests.cs (1例) |
| **商城购物车购买与多买多送奖励**<br>商城点击购买商品（frames.jsonl 实测证实） | `Game C64` `CashBuy (C64)`<br>非赠送购物车 4 + 15*count B (body[1]==0, count>0)（自动裁剪零填充，赠送单 body[1]==1 保护不误裁） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: 4 + 15 * decryptedBody[2] [条件: decryptedBody.Length >= 4 && decryptedBody[1] == 0 && decryptedBody[2] > 0] | `Client110MallGiftModule.cs :: CashBuyHandler (op=64)` | `cls=1 op=64` **CashBoughtWithBonus (ACK64)**: 24 + 8*bonusCount B (0x3f706e0)；失败返回 CashRejected<br>`cls=0 op=53` **CeraWalletNotice (N53)**: 13B 点券余额更新<br>`cls=0 op=413` **MileageNotice (N413)**: 13B 积分更新 (0x3fe1620)<br>`cls=0 op=68` **PurchasedCodesNotice (N68)**: 已购商品码列表 (0x3fff0f0)<br>`cls=0 op=843` **CeraBonusNotice (N843)**: 13B 多买多送赠品通知 (0x3ffefd0)<br>`cls=0 op=1026` **BuyCountNotice (N1026)**: 4B 节日多买计数 (0x3fce420)<br>`cls=0 op=1037` **BuyCountExtraNotice (N1037)**: 4B 节日额外计数 (0x3fce510)<br>`cls=0 op=851` **CashPurchaseLimitNotice (N851)**: 限购表更新 (0x3fce560)<br>`cls=0 op=66` **PremiumNotice (N66)**: 契约/角色槽位更新 (0x3fcec10)<br>`cls=0 op=1755` **PremiumBatchNotice (N1755)**: 批量契约通知 (0x4009d50)<br>`cls=0 op=13` **InventoryAndSpecialRefresh (N13)**: 188B 普通/时装/宠物/共用库存刷新 | `0x5612BDC` (`0x145612BDC`)<br>`0x3F706E0` (`0x143F706E0`)<br>`0x3FE1620` (`0x143FE1620`)<br>`0x3FFF0F0` (`0x143FFF0F0`)<br>`0x3FFEFD0` (`0x143FFEFD0`)<br>`0x3FCE420` (`0x143FCE420`)<br>...(+4) | 实测 C2S=3次 (最新Run=0, len=19..19B)<br>测试: Client110HostM6Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **自选/随机/活动礼盒开启（C160）**<br>待实测确认（右键开启背包内自选或随机礼盒） | `Game C160` `GiftBoxUse (C160)`<br>6B单开 / 8B批量 / 10+4*N+5*A+16*R 变长自选（slot 6, bs=8，严格校验非零唯一 itemId 裁剪） | slot=6(KasumiSlot, bs=8B) | Trim: TryGiftBoxUseLength(decryptedBody, bs) | `Client110MallGiftModule.cs :: GiftBoxHandler (op=160，覆盖 M3 BoxOpenHandler)` | `cls=1 op=160` **BoxOpenAccepted (ACK160)**: 19 + 11*rewards B (0x3fa4220)；失败 3B<br>`cls=0 op=13` **ContainerRefresh (N13)**: 188B 背包/时装/宠物/共用库存刷新 | `0x3FA4220` (`0x143FA4220`) | S2C实测: S13:161次(3..3765B)<br>测试: Client110HostM3Tests.cs, Client110HostM6Tests.cs, Client110M3Tests.cs, Client110Wave5CodecTests.cs (7例) |
| **礼盒抽奖 / 魔盒单开与十连开（188B 行）**<br>待实测确认（开启单抽礼盒 C27 / 魔盒单开 C208 / 魔盒多开 C1122） | `Game C27` `LotteryAndRandomBox (C27抽奖 / C208魔盒单开 / C1122魔盒多开)`<br>C27=2B/4B (0x52a2123), C208=5B, C1122=15B（全部自动裁剪零填充） | slot=13(Multi2Slot, bs=8B) | Trim: TryLotteryLength(decryptedBody) | `Client110MallGiftModule.cs :: LotteryHandler(27) / RandomBoxSingleHandler(208) / RandomBoxExpandHandler(1122)` | `cls=1 op=27` **LotteryAccepted188 (ACK27)**: 非时装严格 195B = 1+2+188+4 (0x3fa7030)<br>`cls=1 op=208` **FateBoxAccepted188 (ACK208)**: 9 + 188*cnt B (0x3f630a0)<br>`cls=1 op=1122` **RandomBoxAccepted188 (ACK1122)**: 15 + 188*(normal+double) B (0x3f65480 / 0x3f66830) | `0x52A2123` (`0x1452A2123`)<br>`0x3FA7030` (`0x143FA7030`)<br>`0x43C043E` (`0x1443C043E`)<br>`0x1EF73EB` (`0x141EF73EB`)<br>`0x3F630A0` (`0x143F630A0`)<br>`0x3F6312E` (`0x143F6312E`)<br>...(+4) | S2C实测: S27:9次(44..47B)<br>测试: Client110HostM4Tests.cs, Client110HostM6Tests.cs, Client110HostM8Tests.cs, Client110HostPartyTests.cs, Client110HostSemiRaidTests.cs, Client110HostWeiyangTests.cs, Client110M4Tests.cs, Client110Wave5CodecTests.cs (10例) |
| **仓库/背包扩容券、晶体契约与金币上限扩展**<br>待实测确认（使用仓库扩容券 C400 / 背包扩容券 C422 / 切换晶体契约 C527 / 扩展金币上限 C972） | `Game C400` `UtilityCommerce (C400仓库券 / C422背包券 / C527晶体契约 / C972金币扩展)`<br>C400=2B, C422=2B(无ACK), C527=2B, C972=14B（全部自动裁剪零填充） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: 2 | `Client110MallGiftModule.cs :: ContainerCouponHandler(400/422) / CrystalContractHandler(527) / GoldExpansionHandler(972)` | `cls=1 op=400` **CargoCouponAck (ACK400)**: 仓库扩容确认 (0x3f93fc0) + 188B N13<br>`cls=1 op=527` **CrystalContractAck (ACK527)**: 晶体契约确认 (0x3f964e0) + 2B N889 (0x3fce600)<br>`cls=1 op=972` **GoldExpansionAck (ACK972)**: 金币扩展确认 (0x3f9fd30) + 1B N938 (0x3fd0400) | `0x458E2A0` (`0x14458E2A0`)<br>`0x3F93FC0` (`0x143F93FC0`)<br>`0x458E360` (`0x14458E360`)<br>`0x2A8E430` (`0x142A8E430`)<br>`0x3F964E0` (`0x143F964E0`)<br>`0x3FCE600` (`0x143FCE600`)<br>...(+3) | 未在日志触发<br>测试: Client110HostM6Tests.cs, Client110Wave5CodecTests.cs (4例) |
| **阿拉德探险记（战令）任务与领奖（110CN 419B/25B）**<br>待实测确认（战令面板访问商店/领取任务经验 C1767 / 领取等级奖励 C1768） | `Game C1767` `BattlePassMissionAndReward (C1767任务 action=0/1/2 / C1768领奖)`<br>C1767=29B(slot3 bs=16), C1768=19B（全部自动裁剪零填充） | slot=3(Twofish256Slot, bs=16B) | Trim: 29 | `Client110MallGiftModule.cs :: BattlePassHandler (op=1767, 1768)` | `cls=1 op=1767` **BattlePassMissionAck (ACK1767)**: 17B = U8(1)+req[13..29] (0x1d06d00)<br>`cls=1 op=1768` **BattlePassRewardAck (ACK1768)**: 领奖确认 (0x1d06df0)<br>`cls=0 op=1850` **BattlePassInfoNotice (N1850)**: 21B 战令等级经验 (0x1d065e0)<br>`cls=0 op=1851` **BattlePassMissions419 (N1851)**: 严格 419B (0x1A3，13*12B 任务行 @ +0x100, 0x1d066f0)<br>`cls=0 op=1852` **BattlePassRewards25 (N1852)**: 严格 25B (3*8B 位图 + 1B tail, 0x1d06ba0 / 0x1d08070)<br>`cls=0 op=1863` **BattlePassExpInfoNotice (N1863)**: 8B 经验同步 (0x1d06c40) | `0x1D0827B` (`0x141D0827B`)<br>`0x1D08339` (`0x141D08339`)<br>`0x1D08380` (`0x141D08380`)<br>`0x1D083BF` (`0x141D083BF`)<br>`0x1D06D00` (`0x141D06D00`)<br>`0x1D08420` (`0x141D08420`)<br>...(+6) | S2C实测: S1767:1次(4..4B), S1850:5次(21..21B)<br>测试: Client110HostM6Tests.cs, Client110Wave5CodecTests.cs (4例) |
| **阿拉德探险记（战令）社交/协助查询**<br>打开阿拉德探险记界面自动触发（frames.jsonl 实测证实） | `Game C1772` `BattlePassSocial (C1772)`<br>固定 15B（自动裁剪零填充） | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: 15 | `Client110MallGiftModule.cs :: BattlePassHandler (op=1772)` | `cls=1 op=1772` **BattlePassSocialAck (ACK1772)**: 1B [1] (0x1d06e80)<br>`cls=0 op=1863` **BattlePassExpInfoNotice (N1863)**: 8B 经验同步 (0x1d06c40) | `0x1D084A0` (`0x141D084A0`)<br>`0x1D06E80` (`0x141D06E80`)<br>`0x1CED000` (`0x141CED000`) | 实测 C2S=2次 (最新Run=0, len=15..15B)<br>测试: Client110HostM6Tests.cs, Client110HostM8Tests.cs, Client110Wave5CodecTests.cs (5例) |

### 4.8 春节与活动道具

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **春节/点券大礼包开启（白名单热配表驱动）**<br>待实测确认（右键开启春节大礼包/金秋大礼包） | `Game C510` `CashPackageOpen (C510)`<br>3 + 5*count B = U16(slot)+U8(cnt)+cnt*(U32+U8)（slot 6, bs=8，自动裁剪零填充） | slot=6(KasumiSlot, bs=8B) | Trim: TryCashPackageOpenLength(decryptedBody) | `Client110FestivalItemsModule.cs :: CashPackage510Handler (op=510，覆盖 M6 CashPackageHandler)` | `cls=1 op=510` **CashPackageOpened (ACK510)**: 3B 成功/失败确认 (0x3fa9130)<br>`cls=0 op=13` **AllContainers188 (N13)**: 188B 普通/时装(list=1)/宠物(list=7)/护石(list=46)/仓库(list=2)<br>`cls=0 op=105` **CreaturesNotice (N105)**: 宠物详情刷新 (0x3fd2470)<br>`cls=0 op=14` **RuneWorn188 (N14)**: 188B 穿戴护石刷新 | `0x414E8A3` (`0x14414E8A3`)<br>`0x444F128` (`0x14444F128`)<br>`0x3FA9130` (`0x143FA9130`)<br>`0x3FD2470` (`0x143FD2470`) | S2C实测: S13:161次(3..3765B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **药水使用与宠物喂养（10B N103 饱食度）**<br>待实测确认（使用消耗品药水或宠物饲料） | `Game C44` `PotionAndPetFeed (C44)`<br>固定 15B（自动裁剪零填充） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: 15 | `Client110FestivalItemsModule.cs :: PotionHandler (op=44)` | `cls=1 op=44` **PotionAck (ACK44)**: 药水使用结果确认<br>`cls=0 op=103` **PetSatiety10 (N103)**: 10B = U32(serial)+U32(satiety)+U16(actorId)（100级为8B, 0x3fb2400）<br>`cls=0 op=13` **PetBag188 (N13)**: 188B 宠物栏刷新<br>`cls=0 op=14` **ConsumableDelta188 (N14)**: 188B 消耗品槽位更新 | `0x3FB2400` (`0x143FB2400`)<br>`0x3FC2B2F` (`0x143FC2B2F`) | S2C实测: S13:161次(3..3765B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs, Client110M5Tests.cs (2例) |
| **万能道具动作（疲劳药/积分/百级胶囊/伤害字体/背景/战令经验/任务券）**<br>待实测确认（右键使用疲劳药 action=58、积分袋 72、胶囊 193、字体 203、背景 242、战令经验 245 等） | `Game C507` `ItemAction (C507)`<br>固定 19B（自动裁剪零填充） | slot=3(Twofish256Slot, bs=16B) | Trim: 19 | `Client110FestivalItemsModule.cs :: ItemAction507Handler (op=507，覆盖 M6 ItemAction110Handler)` | `cls=1 op=507` **ItemActionAck (ACK507)**: 道具动作执行确认<br>`cls=0 op=36` **FatigueNotice (N36)**: action=58 疲劳药下发 11B 110CN 疲劳值 (0x3fd8b00)<br>`cls=0 op=413` **MileageNotice (N413)**: action=72 积分袋下发 13B 积分<br>`cls=0 op=14` **ConsumableDelta188 (N14)**: 188B 消耗品槽位扣减 | `0x3FD8B00` (`0x143FD8B00`) | S2C实测: S36:78次(10..11B), S413:17次(13..13B)<br>测试: Client110HostM6Tests.cs, Client110HostM7Tests.cs (2例) |
| **春节/历代宝珠收集箱（选择/放入/取出/延期）**<br>待实测确认（收集箱界面切换/镶嵌/卸下/延期收集箱） | `Game C1015` `CollectBoxOps (C1015选择 / C1016放入 / C1017取出 / C1018延期)`<br>C1015=1B, C1016=8B, C1017=5B, C1018=8B（全部自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: 1 | `Client110FestivalItemsModule.cs :: CollectBoxHandler (op=1015, 1016, 1017, 1018)` | `cls=1 op=1015` **CollectBoxAck (ACK1015..1018)**: 操作确认；失败严格 3B<br>`cls=0 op=1018` **CollectBoxNotice (N1018)**: 收集箱槽位状态广播（进城也会按目录投影）<br>`cls=0 op=14` **ConsumableDelta188 (N14)**: 188B 宝珠消耗更新 | 待 Ghidra 定位 | S2C实测: S1018:264次(8..8B), S14:60次(191..2823B)<br>测试: Client110HostM7Tests.cs (2例) |
| **瞬移药剂 / 区域瞬移**<br>待实测确认（使用瞬移药剂选择城镇区域） | `Game C237` `TeleportItem (C237)`<br>16B（块对齐）或 17B（含非零 NativeMode 1..3，自动裁剪零填充） | slot=13(Multi2Slot, bs=8B) | Trim: TryTeleportLength(decryptedBody) | `Client110FestivalItemsModule.cs :: TeleportHandler (op=237)` | `cls=1 op=237` **TeleportAccepted8 (ACK237)**: 8B = U8(1)+U16(slot)+U32(templateId)+U8(modeOrList) (0x3f9f0a0)<br>`cls=0 op=23` **AreaNotice (N23)**: 16B 目标区域<br>`cls=0 op=24` **TownNotice (N24)**: 目标城镇快照 | `0xCF8D56` (`0x140CF8D56`)<br>`0x4464265` (`0x144464265`)<br>`0x44E959E` (`0x1444E959E`)<br>`0x3F9F0A0` (`0x143F9F0A0`)<br>`0x3F9F0DC` (`0x143F9F0DC`) | S2C实测: S23:95次(3..16B), S24:87次(19..19B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **宠物进化 / 道具转化**<br>待实测确认（使用宠物进化石/升级券） | `Game C874` `PetEvolution (C874)`<br>固定 10B = 9B + U8(0xFF)（自动裁剪零填充） | slot=6(KasumiSlot, bs=8B) | Trim: 10 | `Client110FestivalItemsModule.cs :: PetEvolution874Handler (op=874)` | `cls=1 op=874` **PetEvolutionAccepted6 (ACK874)**: 6B = U8(1)+U8(0)+U8(list)+U16(slot)+U8(extraFlag) (0x3fa0590)<br>`cls=0 op=13` **PetBag188 (N13)**: 188B 宠物栏刷新<br>`cls=0 op=105` **CreaturesNotice (N105)**: 宠物对象刷新 | `0x10E98E8` (`0x1410E98E8`)<br>`0x10E998F` (`0x1410E998F`)<br>`0x442B21C` (`0x14442B21C`)<br>`0x442B2C3` (`0x14442B2C3`)<br>`0x3FA0590` (`0x143FA0590`)<br>`0x3FA06EA` (`0x143FA06EA`) | S2C实测: S13:161次(3..3765B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |
| **新版节日/仲夏抽奖（严禁使用旧 1910/2090）**<br>点击活动图标/抽奖按钮（frames.jsonl 实测证实；活动 ID=2599/0x0A27） | `Game C1934` `FestivalLottery (C1934)`<br>固定 21B = 13B prefix + I32(action 0|1) + I32(extraParam)（slot 2, bs=16，自动裁剪零填充） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: 21 | `Client110FestivalItemsModule.cs :: FestivalLottery1934Handler (op=1934)` | `cls=1 op=1934` **FestivalLotteryAck (ACK1934)**: 成功 5B (U8(1)+I32)；失败 7B (U8(0)+U16+I32) (0x118b530)<br>`cls=0 op=2105` **FestivalLotteryNotice13 (N2105)**: 13B 抽奖进度与中奖索引 (0x118b6a0)，严禁发 100 级 N2090（110CN 为魔界农场）<br>`cls=0 op=108` **EventVisibility108 (N108)**: 3+15*n B 活动开关表 (0x434e6f0) | `0x118FA8B` (`0x14118FA8B`)<br>`0x118FAC1` (`0x14118FAC1`)<br>`0x118B530` (`0x14118B530`)<br>`0x118B544` (`0x14118B544`)<br>`0x118B5AA` (`0x14118B5AA`)<br>`0x118B6A0` (`0x14118B6A0`)<br>...(+6) | 实测 C2S=8次 (最新Run=1, len=21..21B)<br>测试: Client110HostM7Tests.cs, Client110Wave5CodecTests.cs (5例) |

### 4.9 地下城与结算

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **打开地下城选择界面（选图）**<br>角色走入城镇右侧地下城入口触发（frames.jsonl 实测证实） | `Game C15` `DungeonSelect (C15)`<br>4B U32(target) 或 6B U32+U16(0)（slot 1, bs=8，自动裁剪零填充） | slot=1(Cast5Slot, bs=8B) | Trim: TrySelectorLength(decryptedBody) | `Client110DungeonModule.cs :: DungeonFlowHandler (op=15)` | `cls=1 op=15` **SelectAck (ACK15)**: 成功 1B [1]；失败 3B（err==22 疲劳不足为 4B）(0x3f5a490)<br>`cls=0 op=36` **FatigueNotice (N36)**: 11B 疲劳值同步 (0x3fd8b00)<br>`cls=0 op=5` **PartyOrSelectorNotice (N5)**: 7B 选图准备状态<br>`cls=0 op=27` **EmptyN27 (N27)**: 44B 20次固定读的空怪物/队伍表 (0x4002cf0)<br>`cls=0 op=1734` **DungeonSpecialRewardCount (N1734)**: 46B 特殊地下城剩余次数 (0x1b35520) | `0x3F5A490` (`0x143F5A490`)<br>`0x4002CF0` (`0x144002CF0`)<br>`0x3FD8B00` (`0x143FD8B00`)<br>`0x1B35520` (`0x141B35520`)<br>`0x3FD3AC0` (`0x143FD3AC0`) | 实测 C2S=10次 (最新Run=1, len=4..4B)<br>测试: Client110HostM4Tests.cs, Client110HostPartyTests.cs, Client110HostRubyHopeBPTests.cs, Client110M4Tests.cs (4例) |
| **选择并进入地下城**<br>选图界面点击进入地下城（frames.jsonl 实测证实） | `Game C16` `DungeonEnter (C16)`<br>21B 或 25B（自动裁剪零填充） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: TryDungeonEnterLength(decryptedBody) | `Client110DungeonModule.cs :: DungeonFlowHandler (op=16)` | `cls=1 op=16` **EnterAck (ACK16)**: 成功 1B [1] (0x3f51090)；失败 4B (0x3f528f0，严禁 err=0 以防多读 4B)<br>`cls=0 op=28` **DungeonStateN28 (N28)**: 41B 地下城元数据（+18 为 1B，+19 哨兵 0xFFFFFFFF，新增 3xU16, 0x3fb5650）<br>`cls=0 op=29` **RoomStateN29 (N29)**: 41 + 22*n B 起始房间创建（含 18B RoomExtension，刷怪行 +16 必须为 0xFF, 0x3fbf740）<br>`cls=0 op=2` **ActorNotice Mode1 (N2)**: 进图角色同步<br>`cls=0 op=14` **OrdinaryWornDelta (N14)**: P0-1 紧随 Mode1 补发 188B list=3 穿戴装备，防止裸装进图 (0x3fca626)<br>`cls=0 op=12` **SpecialRemainingMessageN12 (N12)**: 特殊地下城剩余次数提示（+4B 尾 U32, 0x4008bb0） | `0x3F51090` (`0x143F51090`)<br>`0x3F528F0` (`0x143F528F0`)<br>`0x3F550BF` (`0x143F550BF`)<br>`0x3FB5650` (`0x143FB5650`)<br>`0x3FBF740` (`0x143FBF740`)<br>`0x3FCA626` (`0x143FCA626`) | 实测 C2S=8次 (最新Run=1, len=21..21B)<br>测试: Client110HostM4Tests.cs, Client110HostM8Tests.cs, Client110HostPartyTests.cs, Client110HostRubyHopeBPTests.cs, Client110M4Tests.cs (5例) |
| **房间加载完成上报**<br>进入地下城或切房黑屏加载完成时客户端自动上报（frames.jsonl 实测证实） | `Game C37` `DungeonRoomLoaded (C37)`<br>固定 8B（自动裁剪零填充） | slot=9(TweakedAnubisSlot, bs=16B) | Trim: 8 | `Client110DungeonModule.cs :: DungeonFlowHandler (op=37)` | `cls=1 op=37` **DungeonLoadedAck (ACK37)**: 1B [1]<br>`cls=0 op=30` **RoomReadyNotice (N30)**: 5B 房间战斗就绪<br>`cls=0 op=37` **CharacterStateNotice (N37)**: 91B 角色经验/属性状态<br>`cls=0 op=36` **FatigueNotice (N36)**: 11B 扣减后的疲劳值<br>`cls=0 op=1734` **DungeonSpecialRewardCount (N1734)**: 46B 特殊地下城次数更新 | `0x3FD6D45` (`0x143FD6D45`) | 实测 C2S=32次 (最新Run=5, len=8..8B)<br>测试: Client110HostM3Tests.cs, Client110HostM4Tests.cs (2例) |
| **地下城切房请求（110CN 固定 118B）**<br>清怪后走入地下城房间门触发（frames.jsonl 实测证实） | `Game C45` `DungeonMoveRoom (C45)`<br>严格 118B = 100B 统计 + 18B RoomExtension（自动裁剪零填充，拒绝 100B 旧包） | slot=3(Twofish256Slot, bs=16B) | Trim: Client110DungeonPackets.TryMoveRoomLength(decryptedBody) | `Client110DungeonModule.cs :: DungeonFlowHandler (op=45)` | `cls=1 op=45` **MoveRoomAck (ACK45)**: 成功 1B [1]；阻断/无效 3B<br>`cls=0 op=29` **RoomStateN29 (N29)**: 新房 41+22*n B / 已探索缓存房 34B (CreateRoom=0, 0x3fbf740) | `0x39F1935` (`0x1439F1935`)<br>`0x39F1DDA` (`0x1439F1DDA`)<br>`0x3FBF740` (`0x143FBF740`) | 实测 C2S=33次 (最新Run=5, len=118..118B)<br>测试: Client110HostM4Tests.cs, Client110HostPartyTests.cs, Client110HostSemiRaidTests.cs, Client110M4Tests.cs (4例) |
| **击杀怪物上报与地面掉落（200B N38）**<br>地下城内击杀普通/领主怪物自动上报（frames.jsonl 实测证实） | `Game C39` `MonsterDeathReport (C39)`<br>70 + 14*count B（无旧版 4B 尾；slot 11, bs=8，自动裁剪零填充） | slot=11(KhazadSlot, bs=8B) | Trim: Client110DungeonPackets.TryMonsterDeathLength(decryptedBody) | `Client110DungeonModule.cs :: CombatHandler (op=39)` | `cls=1 op=39` **MonsterDeathAck (ACK39)**: 成功返回击杀确认；失败严格 5B = U8(0)+U16(err)+U16(actorId) (0x3f4e2a0)<br>`cls=0 op=38` **GroundDropsN38 (N38)**: 空掉落 9B；有掉落 9+200*n B（每项 U32+188B ItemCore+U32(0)+U16(0xFFFF)+U16(owner), 0x3fc3690）<br>`cls=0 op=37` **CharacterStateNotice (N37)**: 击杀经验与升级通知<br>`cls=0 op=31` **DungeonClearedN31 (N31)**: 击杀领主时下发 0B 通关通知 (0x3fb7080) | `0x4740BAC` (`0x144740BAC`)<br>`0x47FA10C` (`0x1447FA10C`)<br>`0x4935976` (`0x144935976`)<br>`0x3F4E2A0` (`0x143F4E2A0`)<br>`0x3F4E2BD` (`0x143F4E2BD`)<br>`0x3FC3690` (`0x143FC3690`)<br>...(+2) | 实测 C2S=167次 (最新Run=27, len=70..70B)<br>测试: Client110HostM4Tests.cs, Client110HostRubyHopeBPTests.cs, Client110HostSemiRaidTests.cs, Client110LegionPreBakalTests.cs, Client110M4Tests.cs (6例) |
| **地下城拾取地面物品/金币**<br>地下城内按 X 键或跑过拾取掉落物（frames.jsonl 实测证实） | `Game C43` `GroundPickup (C43)`<br>固定 20B（slot 1, bs=8，24B 裁剪至 20B） | slot=1(Cast5Slot, bs=8B) | Trim: Client110DungeonPackets.TryGroundPickupLength(decryptedBody) | `Client110DungeonModule.cs :: PickupHandler (op=43)` | `cls=1 op=43` **PickupAck (ACK43)**: 1B [1]<br>`cls=0 op=14` **BagDelta188 (N14)**: 191B+ 188B 背包金币/物品增量 | `0x4695C57` (`0x144695C57`) | 实测 C2S=42次 (最新Run=5, len=20..20B)<br>测试: Client110HostM4Tests.cs, Client110HostM8Tests.cs, Client110M4Tests.cs (3例) |
| **玩家死亡 / 复活币复活 / 放弃回城（C40/C41/C42）**<br>待实测确认（角色死亡 C40 / 按 X 使用复活币 C41 / 放弃回城 C42） | `Game C40` `RevivalAndAbandon (C40死亡 / C41复活 / C42放弃回城)`<br>C40=4B/6B (slot12 bs=16), C41=2B U16(actor), C42=0B（均自动裁剪零填充） | slot=12(NoekeonSlot, bs=16B) | Trim: Client110DungeonPackets.TryPlayerDeathLength(decryptedBody) | `Client110DungeonModule.cs :: RevivalHandler (op=40, 41, 42)` | `cls=1 op=41` **ReviveAccepted (ACK41)**: 3B = U8(1)+U16(actorId)（无旧版尾 U8, 0x3f51aa0）<br>`cls=0 op=14` **ReviveCoinUpdate (N14)**: 191B = list0 1行 188B 复活币扣减<br>`cls=0 op=23` **AreaNotice (N23)**: C42 回城切回城镇区域<br>`cls=0 op=24` **TownNotice (N24)**: C42 回城投影 | `0x48971EB` (`0x1448971EB`)<br>`0x48973E8` (`0x1448973E8`)<br>`0x3F51AA0` (`0x143F51AA0`) | S2C实测: S14:60次(191..2823B), S23:95次(3..16B)<br>测试: Client110HostM4Tests.cs, Client110HostSemiRaidTests.cs, Client110M4Tests.cs (3例) |
| **取消选图返回城镇（C132）**<br>选图界面点击返回城镇/按 ESC 取消选图（frames.jsonl 68db80b6 实测 6 次） | `Game C132` `CancelDungeonSelector (C132)`<br>固定 0B 正文 | slot=6(KasumiSlot, bs=8B) | 无自动裁剪 | `Client110DungeonModule.cs :: RevivalHandler (op=132)` | `cls=0 op=23` **AreaNotice (N23)**: 切回城镇区域<br>`cls=0 op=24` **TownNotice (N24)**: 刷新城镇角色投影 | 待 Ghidra 定位 | 实测 C2S=6次 (最新Run=0, len=0..0B)<br>测试: Client110HostM4Tests.cs (1例) |
| **击杀领主确认进入结算（C117）**<br>击杀领主后客户端自动进入结算确认（frames.jsonl 实测证实） | `Game C117` `BossConfirmation (C117)`<br>固定 39B（.tvm0 0x0d429a34..0x0d429d02，自动裁剪零填充） | slot=5(SkipjackSlot, bs=8B) | Trim: Client110DungeonPackets.BossConfirmationRequestBytes | `Client110DungeonModule.cs :: SettlementHandler (op=117)` | `cls=0 op=31` **DungeonClearedN31 (N31)**: 0B 通关确认 | `0xD429A34` (`0x14D429A34`)<br>`0xD429D02` (`0x14D429D02`) | 实测 C2S=6次 (最新Run=1, len=39..39B)<br>测试: Client110HostM4Tests.cs, Client110HostM8Tests.cs, Client110HostSemiRaidTests.cs (2例) |
| **地下城通关战绩上报与翻牌奖励表下发（C46）**<br>领主确认后客户端自动上报通关统计（frames.jsonl 实测证实） | `Game C46` `DungeonPlayResult (C46)`<br>42+7*n 或 46+7*n B（slot 4, bs=16，自动裁剪零填充，实测 49B） | slot=4(Aes128EcbSlot, bs=16B) | Trim: Client110DungeonPackets.TryPlayResultLength(decryptedBody) | `Client110DungeonModule.cs :: SettlementHandler (op=46)` | `cls=0 op=34` **SettlementRankNotice (N34)**: 16B 评分通知<br>`cls=0 op=35` **SettlementCardsN35 (N35)**: 277B 基础 + 29B/免费卡(含21B尾) + 8B/Kind1 + 56B 尾7空组 (0x3faff90..0x3fb13b8) | `0x498B694` (`0x14498B694`)<br>`0x3FAFF90` (`0x143FAFF90`)<br>`0x3FB0A49` (`0x143FB0A49`)<br>`0x3FB13B8` (`0x143FB13B8`) | 实测 C2S=6次 (最新Run=1, len=49..49B)<br>测试: Client110HostM4Tests.cs, Client110HostWeiyangTests.cs, Client110M4Tests.cs (3例) |
| **结算卷轴请求（C69）**<br>结算界面自动请求评分卷轴（frames.jsonl 实测证实） | `Game C69` `SettlementScroll (C69)`<br>固定 0B 正文 | slot=13(Multi2Slot, bs=8B) | 无自动裁剪 | `Client110DungeonModule.cs :: SettlementHandler (op=69)` | `cls=1 op=69` **SettlementScrollAck (ACK69)**: 1B [1] | 待 Ghidra 定位 | 实测 C2S=5次 (最新Run=1, len=0..0B)<br>测试: Client110HostM4Tests.cs (1例) |
| **结算翻牌布局请求（C70）**<br>结算界面自动请求翻牌布局（frames.jsonl 实测证实） | `Game C70` `SettlementLayout (C70)`<br>固定 0B 正文 | slot=0(BigEndianXteaSlot, bs=16B) | 无自动裁剪 | `Client110DungeonModule.cs :: SettlementHandler (op=70)` | `cls=1 op=70` **SettlementLayoutAck (ACK70)**: 17B 翻牌布局确认 | 待 Ghidra 定位 | 实测 C2S=5次 (最新Run=1, len=0..0B)<br>测试: Client110HostM4Tests.cs (1例) |
| **通关翻牌选择（免费/付费黄金牌 C71）**<br>结算翻牌界面点击卡牌或倒计时自动翻牌（frames.jsonl 实测证实） | `Game C71` `SettlementCardSelect (C71)`<br>1B [member] 自动免费牌或 2B [paid, member] 手动翻牌（slot 1, bs=8，上下文成员感知裁剪） | slot=1(Cast5Slot, bs=8B) | Trim: Client110DungeonPackets.TryCardSelectionLength(decryptedBody) | `Client110DungeonModule.cs :: SettlementHandler (op=71)` | `cls=1 op=71` **SettlementCardAck (ACK71)**: 33B 翻牌结果确认<br>`cls=0 op=14` **BagDelta188 (N14)**: 188B 奖励入包<br>`cls=0 op=1734` **DungeonSpecialRewardCount (N1734)**: 46B 特殊地下城次数更新 | 待 Ghidra 定位 | 实测 C2S=5次 (最新Run=1, len=2..2B)<br>测试: Client110HostM4Tests.cs, Client110M4Tests.cs, Client110Wave5CodecTests.cs (3例) |
| **通关结算退出地下城 / 返回城镇 / 再次挑战（C72 / C1426）**<br>翻牌结束后点击返回城镇或按 F12/F10（frames.jsonl 实测证实） | `Game C72` `SettlementExit (C72退图 / C1426再挑战)`<br>C72=固定 3B（43 个原生发送点均写 3B），C1426=0B（自动裁剪零填充） | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: Client110DungeonPackets.SettlementExitRequestBytes | `Client110DungeonModule.cs :: SettlementHandler (op=72, 1426)` | `cls=1 op=72` **SettlementExitAck (ACK72)**: 3B 退图确认<br>`cls=0 op=115` **SettlementFinishNotice (N115)**: 4B 结算收尾<br>`cls=0 op=23` **AreaNotice (N23)**: 16B 返回城镇区域<br>`cls=0 op=24` **TownNotice (N24)**: 19B 返回城镇投影 | 待 Ghidra 定位 | 实测 C2S=5次 (最新Run=1, len=3..3B)<br>测试: Client110HostM4Tests.cs, Client110HostM8Tests.cs (1例) |
| **装备耐久损耗上报（C48）**<br>地下城战斗攻击/受击消耗耐久自动上报（frames.jsonl 实测证实） | `Game C48` `EquipmentDurabilityLoss (C48)`<br>固定 1B slot（自动裁剪零填充） | slot=6(KasumiSlot, bs=8B) | Trim: 1 | `Client110DungeonModule.cs :: DurabilityHandler (op=48)` | `cls=0 op=14` **DurabilityDelta188 (N14)**: 191B list=3 耐久更新（无 ACK48） | 待 Ghidra 定位 | 实测 C2S=8次 (最新Run=1, len=1..1B)<br>测试: Client110HostM8Tests.cs (1例) |
| **地下城内战斗辅助动作上报（C38 静默观测）**<br>地下城战斗中客户端自动上报（frames.jsonl 实测 2 次，len=11B） | `Game C38` `DungeonCombatAuxAction (C38)`<br>固定 11B（自动裁剪零填充） | slot=10(Xor32Slot, bs=4B) | Trim: 11 | `Client110DungeonModule.cs :: SilentCombatActionHandler (op=38)` | （单向无回包） | `0x3FC3690` (`0x143FC3690`) | 实测 C2S=8次 (最新Run=1, len=11..11B)<br>测试: Client110HostM4Tests.cs, Client110HostM8Tests.cs, Client110M4Tests.cs (4例) |
| **地下城/城镇 HP-MP 恢复与角色服务请求（C897）**<br>地下城结算或角色恢复触发（frames.jsonl 实测 2 次，len=76B，当前返回未支持） | `Game C897` `HpMpRecoveryService (C897)`<br>固定 76B（自动裁剪零填充） | slot=1(Cast5Slot, bs=8B) | Trim: 76 | `Client110DungeonModule.cs :: HpMpRecoveryHandler (op=897)` | `cls=1 op=897` **HpMpRecoveryAck (ACK897)**: 4B 拒绝/未支持状态 | 待 Ghidra 定位 | 实测 C2S=8次 (最新Run=1, len=76..76B)<br>测试: Client110HostM8Tests.cs (1例) |
| **副本场景控制与代号希望选择（C191 / C1590）**<br>待实测确认（副本内场景控制 C191 / 代号希望选择 C1590） | `Game C191` `DungeonSceneControl (C191 / C1590)`<br>C191=2B（自动裁剪零填充）, C1590=0B | slot=9(TweakedAnubisSlot, bs=16B) | Trim: 2 | `Client110DungeonModule (Serialize Wrapper) -> LocalEntryModule (op=191, 1590)` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110HostM8Tests.cs (1例) |
| **流放者山脉/冥灵之塔机制（Abaddon）**<br>待实测确认（冥灵之塔/高塔玩法机制交互） | `Game C1701` `AbaddonMechanics (C1701 / C1702 / C1703)`<br>C1703=18B（自动裁剪零填充） | slot=7(HalfInitBlowfishSlot, bs=8B) | 无自动裁剪 | `Client110DungeonModule.cs :: AbaddonMechanicsHandler (op=1701, 1702, 1703)` | `cls=0 op=1722` **AbaddonNotice1722 (N1722)**: 110CN 消费者 0x1ced000 兼容<br>`cls=0 op=1772` **AbaddonRankNotice (N1772)**: 0x1ced1d0 读取角色开票与领奖视图<br>`cls=0 op=1723` **AbaddonNotice1723 (N1723)**: 机制状态更新<br>`cls=0 op=99` **AbaddonNotice99 (N99)**: 辅助状态通知 | `0x1CED000` (`0x141CED000`) | S2C实测: S99:10次(2..2B)<br>测试: Client110HostM8Tests.cs (1例) |

### 4.10 社交与组队

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **普通聊天广播（110CN N12 尾增 4B）**<br>聊天框输入文本按回车发送（frames.jsonl 实测证实） | `Game C17` `PlainChat (C17)`<br>7B + DSTR(text<=4096) + [NamesTarget ? DSTR(<=124)+U8]（slot 3, bs=16，自动裁剪零填充） | slot=3(Twofish256Slot, bs=16B) | Trim: Client110SocialPackets.TryChatLength(decryptedBody) | `Client110SocialModule.cs :: PlainChatHandler (op=17)` | `cls=1 op=17` **ChatAck (ACK17)**: 1B [1]；失败 3B [0,0,0]<br>`cls=0 op=12` **ChatNoticeN12 (N12)**: 原 100 级 N12 末尾追加 U32(0) (+4B)；kind<0x53, flag<0xFA，由 actorId 查名 (0x4008bb0 -> 0x144a533d0) | `0x4B2EF0B` (`0x144B2EF0B`)<br>`0x4B2F143` (`0x144B2F143`)<br>`0x4008BB0` (`0x144008BB0`)<br>`0x4008BE6` (`0x144008BE6`)<br>`0x4008C1B` (`0x144008C1B`)<br>`0x4008CAB` (`0x144008CAB`)<br>...(+2) | 实测 C2S=14次 (最新Run=1, len=21..21B)<br>测试: Client110HostM5Tests.cs, Client110M5Tests.cs (3例) |
| **带物品链接聊天与喇叭（240B 物品链接前置）**<br>Shift+点击物品发链接聊天（frames.jsonl 实测证实） | `Game C416` `LinkedChat (C416)`<br>7B + [target] + U8(cnt>=1) + cnt*240B + DSTR(text)（110CN 将 240B 链接数组置于文本之前，slot 10 bs=4，自动裁剪） | slot=10(Xor32Slot, bs=4B) | Trim: Client110SocialPackets.TryLinkedChatLength(decryptedBody) | `Client110SocialModule.cs :: LinkedChatHandler (op=416)` | `cls=1 op=416` **LinkedChatAck (ACK416)**: 1B [1]<br>`cls=0 op=358` **LinkedMegaphoneNotice (N358)**: 含 240B 透传链接数组（严禁 206B 旧链接, 0x4b09530 / 0x4b078a0）；另已登记 N356(0x4b09b80)/N357(0x4b09f90) | `0x4B2EF0B` (`0x144B2EF0B`)<br>`0x4B2F1ED` (`0x144B2F1ED`)<br>`0x4B2F223` (`0x144B2F223`)<br>`0x4B07971` (`0x144B07971`)<br>`0x4B09530` (`0x144B09530`)<br>`0x4B0959C` (`0x144B0959C`)<br>...(+4) | 实测 C2S=10次 (最新Run=1, len=259..261B)<br>测试: Client110HostM5Tests.cs, Client110M5Tests.cs (3例) |
| **多人城镇同屏可见性投影（赛丽亚私房零干扰隔离）**<br>同频道多名角色进入公共室外城镇触发（源码与单元测试实证） | `Game` `(VisibilityWrapper on C120/143/35/36/1418/623/7/3)`<br>包装器机制：单人在线或位于赛丽亚房间(38,1)时零额外发包 | `Client110SocialModule.cs :: VisibilityHandler & LocalSocialPresenceModule.cs` | `cls=0 op=2` **ActorNotice Mode3ShellPrefix (N2)**: Mode3 67B 头部壳前缀 (0x430019f -> 0x4307ff0 -> 0x4308098)<br>`cls=0 op=24` **TownSnapshot (N24)**: 多人批量城镇快照 10+9*n B (0x3ffcc30)<br>`cls=0 op=6` **RemoveActorNotice (N6)**: 离开室外公共场景时向原同屏玩家发送移除残影 | `0x430019F` (`0x14430019F`)<br>`0x4307FF0` (`0x144307FF0`)<br>`0x4308098` (`0x144308098`)<br>`0x3FFD5FB` (`0x143FFD5FB`)<br>`0x3FFD65B` (`0x143FFD65B`)<br>`0x3FFD870` (`0x143FFD870`)<br>...(+1) | S2C实测: S2:138次(1..348B), S24:87次(19..19B)<br>测试: Client110HostM5Tests.cs, Client110M5Tests.cs (12例) |
| **退出队伍**<br>待实测确认（右键头像退出队伍） | `Game C13` `PartyLeave (C13)`<br>固定 4B（自动裁剪零填充） | slot=13(Multi2Slot, bs=8B) | Trim: 4 | `LocalEntryModule.cs :: LocalEntryModule.Handler.HandleAsync (op=13)` | `cls=1 op=13` **PartyLeaveAck (ACK13)**: 退队结果确认<br>`cls=0 op=9` **PartyRemoveNotice (N9)**: 成功退队时通知移除队友 | `0x3FDDA00` (`0x143FDDA00`)<br>`0x3FDDD51` (`0x143FDDD51`)<br>`0x3FDE03E` (`0x143FDE03E`)<br>`0x3FED210` (`0x143FED210`)<br>`0x3FF9119` (`0x143FF9119`) | S2C实测: S13:161次(3..3765B)<br>测试: Client110HostM2Tests.cs, Client110HostM3Tests.cs, Client110HostM4Tests.cs, Client110HostM6Tests.cs, Client110HostM8Tests.cs, Client110HostPartyTests.cs, Client110HostRubyHopeBPTests.cs, Client110HostWeiyangTests.cs, Client110M1Tests.cs, Client110M2Tests.cs (19例) |
| **公会全员列表查询（空/不可用静态应答）**<br>进城或打开公会面板时客户端自动请求（frames.jsonl 实测证实） | `Game C140` `GuildAllMembersQuery (C140)`<br>固定 4B（自动裁剪零填充） | slot=0(BigEndianXteaSlot, bs=16B) | Trim: 4 | `Client110BridgeModule.cs :: StaticAckHandler(Client110GuildMembersUnavailable)` | `cls=1 op=140` **GuildAllMembersUnavailable (ACK140)**: 3B [0,0,0]（0x3f5bf70 -> 0x3f84d00，尚未接入 110CN 公会业务） | `0x4A662BB` (`0x144A662BB`)<br>`0x3F5BF70` (`0x143F5BF70`)<br>`0x3F84D00` (`0x143F84D00`) | 实测 C2S=5次 (最新Run=0, len=4..16B)<br>测试: Client110M1Tests.cs (2例) |
| **最近组队好友列表查询（空表静态应答）**<br>进城及切图/面板刷新时高频自动请求（frames.jsonl 实测 95 次） | `Game C666` `RecentFriendsQuery (C666)`<br>固定 0B 正文 | slot=8(LittleEndianXteaSlot, bs=8B) | 无自动裁剪 | `Client110BridgeModule.cs :: StaticAckHandler(Client110RecentFriendsEmpty)` | `cls=1 op=666` **RecentFriendsEmpty (ACK666)**: 5B [1,0,0,0,0]（标记已初始化避免重复卡死, 0x53ce220） | `0x53D2343` (`0x1453D2343`)<br>`0x53CE220` (`0x1453CE220`) | 实测 C2S=433次 (最新Run=69, len=0..0B)<br>测试: Client110M1Tests.cs (2例) |

### 4.11 客户端遥测与零填充裁剪

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **客户端遥测/上报：CheckUserConnection**<br>客户端定期连接活性检查（frames.jsonl 实测 32 次） | `Game C1270` `CheckUserConnection (C1270)`<br>无专用零填充裁剪规则（直接校验原长） | slot=10(Xor32Slot, bs=4B) | 无自动裁剪 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=32次 (最新Run=0, len=0..0B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：CharacterStatistic**<br>待实测确认（客户端自动遥测上报） | `Game C123` `CharacterStatistic (C123)`<br>TrimKnownC2SPadding: 24 | slot=11(KhazadSlot, bs=8B) | Trim: 24 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientSpecStatistic**<br>登录/进城后上报客户端硬件规格（历史 082/084 实测证实） | `Game C171` `ClientSpecStatistic (C171)`<br>TrimKnownC2SPadding: 39 [条件: decryptedBody.Length >= 3 && decryptedBody[2] == 4] | slot=3(Twofish256Slot, bs=16B) | Trim: 39 [条件: decryptedBody.Length >= 3 && decryptedBody[2] == 4] | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=6次 (最新Run=0, len=39..48B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：LogConnectProcess**<br>连接过程耗时日志上报（frames.jsonl 实测 17 次） | `Game C1256` `LogConnectProcess (C1256)`<br>TrimKnownC2SPadding: 21 | slot=10(Xor32Slot, bs=4B) | Trim: 21 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=17次 (最新Run=0, len=21..24B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：LogDomainConnect**<br>域名连接耗时日志上报（frames.jsonl 实测 6 次） | `Game C1314` `LogDomainConnect (C1314)`<br>TrimKnownC2SPadding: 29 | slot=12(NoekeonSlot, bs=16B) | Trim: 29 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=6次 (最新Run=0, len=29..32B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientBeginningMemory**<br>客户端初始内存占用上报（frames.jsonl 实测 12 次） | `Game C1563` `ClientBeginningMemory (C1563)`<br>TrimKnownC2SPadding: TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumMemoryRows, 8) | slot=9(TweakedAnubisSlot, bs=16B) | Trim: TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumMemoryRows, 8) | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=18次 (最新Run=1, len=28..32B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：FrameLagPerDungeon**<br>待实测确认（客户端自动遥测上报） | `Game C1134` `FrameLagPerDungeon (C1134)`<br>TrimKnownC2SPadding: TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumLagRows, 17) | slot=0(BigEndianXteaSlot, bs=16B) | Trim: TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumLagRows, 17) | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：CompatibilityIndex**<br>客户端兼容性指数上报（frames.jsonl 实测 6 次） | `Game C468` `CompatibilityIndex (C468)`<br>TrimKnownC2SPadding: 16 | slot=6(KasumiSlot, bs=8B) | Trim: 16 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=6次 (最新Run=0, len=16..16B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：SecurityStatus**<br>安全模块状态事件上报（frames.jsonl 实测 6 次） | `Game C585` `SecurityStatus (C585)`<br>TrimKnownC2SPadding: TrySecurityReportLength(decryptedBody) | slot=11(KhazadSlot, bs=8B) | Trim: TrySecurityReportLength(decryptedBody) | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=6次 (最新Run=0, len=20..24B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：MercenaryInfo**<br>进城/选角自动请求佣兵团信息（frames.jsonl 实测 18 次，返回不可用） | `Game C433` `MercenaryInfo (C433)`<br>TrimKnownC2SPadding: 1 + decryptedBody[0] | slot=13(Multi2Slot, bs=8B) | Trim: 1 + decryptedBody[0] | `LocalClientReportModule.cs :: Handler.HandleAsync` | `cls=1 op=433` **MercenaryInfoUnavailable (ACK433)**: 3B [0,0,0]（业务未实现，显式告知客户端不可用） | 待 Ghidra 定位 | 实测 C2S=18次 (最新Run=0, len=7..8B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：IgaVersion**<br>进城/选角自动上报 IGA 版本（frames.jsonl 实测 9 次，返回不可用） | `Game C943` `IgaVersion (C943)`<br>TrimKnownC2SPadding: 15 | slot=5(SkipjackSlot, bs=8B) | Trim: 15 | `LocalClientReportModule.cs :: Handler.HandleAsync` | `cls=1 op=943` **IgaVersionUnavailable (ACK943)**: 3B [0,0,0]（业务未实现，显式告知客户端不可用） | 待 Ghidra 定位 | 实测 C2S=9次 (最新Run=0, len=15..16B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientCounter1566**<br>待实测确认（客户端自动遥测上报） | `Game C1566` `ClientCounter1566 (C1566)`<br>TrimKnownC2SPadding: 4 | slot=12(NoekeonSlot, bs=16B) | Trim: 4 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientStatistics744**<br>待实测确认（客户端自动遥测上报） | `Game C744` `ClientStatistics744 (C744)`<br>TrimKnownC2SPadding: 744 | slot=2(CustomByteKeyRc6Slot, bs=16B) | Trim: 744 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientStatistics1419**<br>待实测确认（客户端自动遥测上报） | `Game C1419` `ClientStatistics1419 (C1419)`<br>TrimKnownC2SPadding: TryU16RowCountLength(decryptedBody, 4, 6, 64, 42) | slot=5(SkipjackSlot, bs=8B) | Trim: TryU16RowCountLength(decryptedBody, 4, 6, 64, 42) | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：WishItemInfo**<br>待实测确认（客户端自动遥测上报） | `Game C1280` `WishItemInfo (C1280)`<br>TrimKnownC2SPadding: 4 | slot=6(KasumiSlot, bs=8B) | Trim: 4 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：WishItemList**<br>待实测确认（客户端自动遥测上报） | `Game C1281` `WishItemList (C1281)`<br>TrimKnownC2SPadding: TryU16RowCountLength(decryptedBody, 0, 2, 64, 11) | slot=7(HalfInitBlowfishSlot, bs=8B) | Trim: TryU16RowCountLength(decryptedBody, 0, 2, 64, 11) | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientStatistics250**<br>待实测确认（客户端自动遥测上报） | `Game C250` `ClientStatistics250 (C250)`<br>无专用零填充裁剪规则（直接校验原长） | slot=12(NoekeonSlot, bs=16B) | 无自动裁剪 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：NoticeListReport**<br>待实测确认（客户端自动遥测上报） | `Game C279` `NoticeListReport (C279)`<br>无专用零填充裁剪规则（直接校验原长） | slot=13(Multi2Slot, bs=8B) | 无自动裁剪 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：PerformanceTelemetry194**<br>待实测确认（客户端自动遥测上报） | `Game C194` `PerformanceTelemetry194 (C194)`<br>TrimKnownC2SPadding: LocalClientReportPackets.PerformanceTelemetryBytes + decryptedBody[361] * 5 [条件: decryptedBody.Length >= LocalClientReportPackets.PerformanceTelemetryBytes && decryptedBody[361] <= 64] | slot=12(NoekeonSlot, bs=16B) | Trim: LocalClientReportPackets.PerformanceTelemetryBytes + decryptedBody[361] * 5 [条件: decryptedBody.Length >= LocalClientReportPackets.PerformanceTelemetryBytes && decryptedBody[361] <= 64] | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientReport862**<br>待实测确认（客户端自动遥测上报） | `Game C862` `ClientReport862 (C862)`<br>TrimKnownC2SPadding: 1 | slot=8(LittleEndianXteaSlot, bs=8B) | Trim: 1 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：SearchGuildRanking**<br>公会排行查询上报（frames.jsonl 实测 12 次，历史 148313f8 曾因未裁剪 8B 报错） | `Game C1499` `SearchGuildRanking (C1499)`<br>TrimKnownC2SPadding: 4 | slot=1(Cast5Slot, bs=8B) | Trim: 4 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 实测 C2S=18次 (最新Run=1, len=4..8B)<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientReport1532**<br>待实测确认（客户端自动遥测上报） | `Game C1532` `ClientReport1532 (C1532)`<br>TrimKnownC2SPadding: 1 + decryptedBody[0] * 4 [条件: decryptedBody[0] is >= 1 and <= 64] | slot=6(KasumiSlot, bs=8B) | Trim: 1 + decryptedBody[0] * 4 [条件: decryptedBody[0] is >= 1 and <= 64] | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：TencentCloudSystemLoginCheck**<br>待实测确认（客户端自动遥测上报） | `Game C1927` `TencentCloudSystemLoginCheck (C1927)`<br>TrimKnownC2SPadding: 17 | slot=9(TweakedAnubisSlot, bs=16B) | Trim: 17 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | `0x1BA7020` (`0x141BA7020`) | 未在日志触发<br>测试: Client110HostWeiyangTests.cs, Client110TransportTests.cs (11例) |
| **客户端遥测/上报：ClientReport465**<br>待实测确认（客户端自动遥测上报） | `Game C465` `ClientReport465 (C465)`<br>TrimKnownC2SPadding: TryClientReport465Length(decryptedBody) | slot=3(Twofish256Slot, bs=16B) | Trim: TryClientReport465Length(decryptedBody) | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | `0x5952CC8` (`0x145952CC8`) | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientMetric417**<br>待实测确认（客户端自动遥测上报） | `Game C417` `ClientMetric417 (C417)`<br>TrimKnownC2SPadding: TryDynamicStringLength(decryptedBody, 1, LocalClientReportPackets.MaximumBody - 5) [条件: decryptedBody.Length >= 5 && decryptedBody[0] == 0] | slot=11(KhazadSlot, bs=8B) | Trim: TryDynamicStringLength(decryptedBody, 1, LocalClientReportPackets.MaximumBody - 5) [条件: decryptedBody.Length >= 5 && decryptedBody[0] == 0] | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：ClientExitStatus682**<br>待实测确认（客户端自动遥测上报） | `Game C682` `ClientExitStatus682 (C682)`<br>TrimKnownC2SPadding: 1 | slot=10(Xor32Slot, bs=4B) | Trim: 1 | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |
| **客户端遥测/上报：CompanionMonologue122**<br>待实测确认（客户端自动遥测上报） | `Game C122` `CompanionMonologue122 (C122)`<br>TrimKnownC2SPadding: TryDynamicStringLength(decryptedBody, 7, LocalClientReportPackets.MaximumBody - 11) [条件: decryptedBody.Length >= 11 && decryptedBody[0] is 2 or 3 && decryptedBody[1] == 0 && decryptedBody[2] == 0] | slot=10(Xor32Slot, bs=4B) | Trim: TryDynamicStringLength(decryptedBody, 7, LocalClientReportPackets.MaximumBody - 11) [条件: decryptedBody.Length >= 11 && decryptedBody[0] is 2 or 3 && decryptedBody[1] == 0 && decryptedBody[2] == 0] | `LocalClientReportModule.cs :: Handler.HandleAsync` | （单向无回包） | 待 Ghidra 定位 | 未在日志触发<br>测试: Client110TransportTests.cs (10例) |

### 4.12 静默旁路与未适配缺口

| 触发入口 / UI | C2S 请求包 & 长度/裁剪 | 服务端处理 | S2C 回包 / 通知 | 客户端消费者/生产方 RVA | 实测帧 & 测试覆盖 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **二级提示/公告单向通知（Notice2nd）**<br>进城/切图时客户端自动发送（frames.jsonl 实测 4 次） | `Game C495` `SilentObserve495 (C495)`<br>固定 5B（自动裁剪零填充，无 ACK 消费者） | slot=5(SkipjackSlot, bs=8B) | Trim: 5 | `Client110BridgeModule.cs :: SilentObserveHandler` | （单向无回包） | `0x42C5CB6` (`0x1442C5CB6`) | 实测 C2S=4次 (最新Run=0, len=5..8B)<br>测试: Client110TransportTests.cs (10例) |
| **腾讯安全/云登录检查（由 100 级 C1927 偏移至 C1952）**<br>登录后客户端自动发送（frames.jsonl 实测 6 次） | `Game C1952` `SilentObserve1952 (C1952)`<br>固定 17B（自动裁剪零填充，静默观测无回包） | slot=6(KasumiSlot, bs=8B) | Trim: 17 | `Client110BridgeModule.cs :: SilentObserveHandler` | （单向无回包） | `0x3F5CCDB` (`0x143F5CCDB`) | 实测 C2S=6次 (最新Run=0, len=17..24B)<br>测试: Client110TransportTests.cs (10例) |
| **AntiBot 反外挂心跳/上报（单向旁路）**<br>客户端高频周期发送（frames.jsonl 实测 156 次，全场最高频缺口/旁路） | `Game C2159` `SilentObserve2159 (C2159)`<br>DSTR 变长（自动裁剪零填充，静默吞掉无回包） | slot=3(Twofish256Slot, bs=16B) | Trim: TryDynamicStringLength(decryptedBody, 0, WireRules.MaximumFrameBytes - 17) | `Client110BridgeModule.cs :: SilentObserveHandler` | （单向无回包） | `0x5953480` (`0x145953480`) | 实测 C2S=156次 (最新Run=0, len=25..176B)<br>测试: Client110TransportTests.cs (10例) |
| **DProtoCallback 客户端协议回调上报（单向旁路）**<br>客户端周期/事件发送（frames.jsonl 实测 14 次） | `Game C2161` `SilentObserve2161 (C2161)`<br>DSTR 变长（自动裁剪零填充，静默吞掉无回包） | slot=5(SkipjackSlot, bs=8B) | Trim: TryDynamicStringLength(decryptedBody, 0, WireRules.MaximumFrameBytes - 17) | `Client110BridgeModule.cs :: SilentObserveHandler` | （单向无回包） | `0x59533B0` (`0x1459533B0`) | 实测 C2S=14次 (最新Run=0, len=96..168B)<br>测试: Client110TransportTests.cs (10例) |

## 5. 阶段三 Ghidra 符号批量导入准备与脚本复现

- 本次共提取 **411** 个去重且规范化的 110CN DNF.exe (`ImageBase = 0x140000000`) VA/RVA 符号，保存在 `protocol-index-110cn.json` 顶层 `ghidra_symbols` 数组中。
- 每条符号均包含 `va`、`rva`、`suggested_name`、`comment`、`source_file`、`opcodes`，可直接由阶段三 Ghidra Python/Java 脚本读取并批量执行 `createLabel` 与 `setPlateComment`。
- 重复生成命令：

```powershell
python C:\Games\110CN\analysis-20261123\index-110cn\build_protocol_index.py
```
