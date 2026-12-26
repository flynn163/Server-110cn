# 110CN 协议与函数知识库 (`dnf110_knowledge.db`)

> 生成时间：`2026-12-16T13:59:30Z` | 构建耗时：`1.16s` | 目标二进制：`DNF.exe` (ImageBase `0x140000000`)

## 1. 数据总览

| 维度 | 数量 | 说明 |
| :--- | ---: | :--- |
| **协议总记录 (`packets`)** | **4177** | C2S: 1317 / ACK: 1149 / NOTI: 1711 |
| **客户端函数 (`functions`)** | **497** | 含 Ghidra 符号、精标函数及关键反序列化原语 |
| **关键流程/避坑 (`flows`)** | **203** | 跨包顺序、13B基类头、dl_flag 极性等核心规则 |
| **DNF.exe 二进制直扫** | C2S 1297 / ACK 1147 / NOTI 1708 | 附官方枚举名表 CMD 2163 + NOTI 2475 |
| **C2S 服务端对接状态** | implemented 341 / silent 25 / missing 951 | 自动解析 `GameplayRoutes.CreateClient110BridgeRoutes` 与 `Client110BridgeModule` |
| **协议验证层级** | curated 839 / index_asset 0 / auto_binary 3332 / auto_server 6 | 合并优先级：`overrides/*.json` > `index-110cn` > 二进制/源码自动扫描 |

## 2. 常用秒查与增量回写命令

```powershell
# 按 Opcode 秒查（同时列出 C2S / ACK / NOTI + 关联函数 + 关联流程）
python query_110cn.py 2068
python query_110cn.py N2294

# 按 RVA / VA 查客户端函数及关联包
python query_110cn.py --rva 0x11f41f0

# 跨 packets / functions / flows 全文模糊搜索
python query_110cn.py --search 血量

# 按业务域浏览 / 查看客户端存在但服务端未对接的包
python query_110cn.py --domain bakal_legion
python query_110cn.py --missing --domain bakal_legion

# 新反编译结果一键回写到 overrides/manual_updates.json 并自动入库
python query_110cn.py --add-packet --opcode 2068 --direction C2S --name-cn 巴卡尔战报 --domain bakal_legion --logical-len 121
python query_110cn.py --add-func --rva 0x11f41f0 --name HandleBakalMonsterInfo --domain bakal_legion --summary-cn "怪物血量同步"
python query_110cn.py --add-flow --flow-id my_flow --domain bakal_legion --title "流程标题" --sequence "C2061 -> N2"

# 全量重建数据库（--no-cache 强制重新扫描 DNF.exe）
python build_knowledge_db.py
python build_knowledge_db.py --no-cache
```

## 3. 各业务域数量汇总

| 业务域 (`domain`) | 总协议数 | C2S | ACK | NOTI | C2S 已实现 | C2S 静默 | 精标 (`curated`) |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `uncategorized` | 1130 | 333 | 323 | 474 | 1 | 4 | 1 |
| `dungeon_combat` | 733 | 224 | 160 | 349 | 38 | 5 | 102 |
| `events_misc` | 360 | 70 | 75 | 215 | 10 | 2 | 23 |
| `inventory_assets` | 280 | 99 | 100 | 81 | 23 | 0 | 53 |
| `quest_adventure` | 275 | 110 | 99 | 66 | 29 | 2 | 65 |
| `social_guild` | 182 | 60 | 78 | 44 | 19 | 0 | 30 |
| `entry_assets` | 151 | 80 | 32 | 39 | 74 | 6 | 151 |
| `entry_system` | 151 | 48 | 43 | 60 | 3 | 1 | 9 |
| `commerce_mall` | 144 | 39 | 43 | 62 | 2 | 4 | 4 |
| `bakal_legion` | 128 | 44 | 29 | 55 | 36 | 1 | 121 |
| `party_coop` | 119 | 34 | 24 | 61 | 3 | 0 | 6 |
| `advanced_dungeon` | 103 | 36 | 30 | 37 | 36 | 0 | 103 |
| `raid_shared` | 97 | 23 | 17 | 57 | 0 | 0 | 0 |
| `social_chat` | 81 | 29 | 23 | 29 | 13 | 0 | 23 |
| `equipment_growth` | 68 | 23 | 25 | 20 | 2 | 0 | 6 |
| `skills_prefs` | 36 | 14 | 10 | 12 | 2 | 0 | 3 |
| `party_p2p` | 28 | 11 | 7 | 10 | 11 | 0 | 28 |
| `expert_job` | 27 | 11 | 10 | 6 | 11 | 0 | 27 |
| `equipment_craft` | 21 | 11 | 10 | 0 | 10 | 0 | 21 |
| `events_attendance` | 8 | 2 | 1 | 5 | 2 | 0 | 8 |
| `event_mall` | 7 | 3 | 0 | 4 | 3 | 0 | 7 |
| `return_system` | 6 | 1 | 1 | 4 | 1 | 0 | 6 |
| `adventure_farm` | 5 | 1 | 1 | 3 | 1 | 0 | 5 |
| `event_festival` | 5 | 1 | 2 | 2 | 1 | 0 | 5 |
| `main_mission_system` | 5 | 1 | 1 | 3 | 1 | 0 | 5 |
| `raid` | 5 | 1 | 0 | 4 | 1 | 0 | 5 |
| `dungeon_pve` | 4 | 1 | 1 | 2 | 1 | 0 | 4 |
| `pet` | 3 | 0 | 0 | 3 | 0 | 0 | 3 |
| `weiyang` | 3 | 1 | 1 | 1 | 1 | 0 | 3 |
| `mall_premium` | 2 | 0 | 0 | 2 | 0 | 0 | 2 |
| `manual_updates` | 2 | 1 | 1 | 0 | 1 | 0 | 2 |
| `quests_npc` | 2 | 1 | 1 | 0 | 1 | 0 | 2 |
| `town` | 2 | 1 | 1 | 0 | 1 | 0 | 2 |
| `activity` | 1 | 0 | 0 | 1 | 0 | 0 | 1 |
| `equipment` | 1 | 1 | 0 | 0 | 1 | 0 | 1 |
| `背包装备与喂养` | 1 | 1 | 0 | 0 | 1 | 0 | 1 |
| `选角建角与进城` | 1 | 1 | 0 | 0 | 1 | 0 | 1 |

## 4. 高频关键流程与避坑速查 (`flows`)

- **`account_cargo_deposit_capacity_240_limit_110cn`** (`inventory_assets`) — **110CN账号仓库点击存入金币按钮时N13 list=12容量不可超过etc/accountcargo.etc上限240**
  - 流程：客户端打开账号仓库点击存入金币弹窗时在0x55fef86取全局AccountCargoMgr(0xb498ed8)并调用0x15b9800精确查找当前AccountCargoCapacity，随后在0x55fef92直接读取[rax+4](金币上限)并与当前金币求差计算最大可存入金额。
  - 避坑：1) etc/accountcargo.etc最高阶段为240(金币上限800000000)，无256阶段；2) 0x55fef92对0x15b9800返回值未判空，若服务端下发N13 list=12 capacity=256，点击存入按钮在发C307前即空指针(0xC0000005)闪退；3) 服务端GM拉满上限应为240，且Client110AssetsPackets.Cargo应对存量>240且无240+槽位物品的账号下发钳制为240。
  - 关联包：`N13, C307, ACK307, C308, ACK308`
- **`account_material_inventory44_vs_common45_native_shop`** (`inventory_assets`) — **110CN账号材料44与账号共用45的原生tag、商店计数及N13容量边界**
  - 流程：1) [stack in account inventory] I32==1 -> token5E29 -> template+1A30 -> CountMaterialsAcrossCargos选择list44；[stack in account common item inventory]空标志 -> token5F0B -> template+1A5A -> list45。2) 商店[material account inventory type]空标志将resourc
  - 避坑：不得把数字账号材料tag与空common tag等价，也不得为解决计数迁入45、伪造第二份客户端库存或仅追加N13/list0制造完成。旧普通背包材料需要沿原资产owner、完整UID和同次事务迁入正确账号库存；客户端原生静态代码不证明生产迁移或UI验收已通过。N550扩容结构与64以上容量本轮未验证，不能宣称支持256槽。
  - 关联包：`C21, C742, N13, N14`
- **`action_source_acquisition_110cn_metadata`** (`entry_assets`) — **110CN 装扮变更券与动作源道具 PVF 元数据白名单铁律**
  - 流程：110CN C507 Action=65/66 ([change avatar]) 及 [open creature skin slot] 动作源在 LocalAvatarConversionCatalog.ParseSource / LocalPvfGiftItemTemplates.Parse 时须先通过 LocalPvfActionSourceAcquisition.RequireMetadata。110CN 实盘 PVF 装扮变更券除 [daily delete it
  - 避坑：若 LocalPvfActionSourceAcquisition.Fields 遗漏 [icon marks]/[/icon marks] 或 [fatiguetime monthly delete]，玩家使用对应装扮变更券 (C507 Action=66) 会触发 Client110AvatarConversionRejected (Action source has unsupported acquisition metadata)。需同时保持 [icon marks]
  - 关联包：`C507, ACK507`
- **`active_events_battlepass_return_rune_fix`** (`events_misc`) — **110CN 战令 N108(2520)、回归 C1758、符文随机礼盒(490026329)与收集箱(#12/#13)闭环修复**
  - 流程：1) 战令 2520: 110CN N108 须在主表携带 2520 并在尾段 EventParam 同时携带 2413(700/100ms 拍卖冷却) + 2520(battlePassEndsAt)，且军团/团本切频同步 N108 时不可冲掉 2520；2) 回归 C1758: 任务 203 领公会币需 CONVERT(p.state_json USING utf8mb4)，op=5(ReportWindowOpened) 须同时支持 target=201 与 222，且
  - 避坑：1) ACK680 失败包严格 7B (U8+U16+I32 eventId)，发 3B 会读穿流；2) 110CN N108 切军团/巴卡尔频道会由 Client110LegionPreBakalModule 重发，必须透传 battlePassEndsAt 防止覆盖 2520；3) etc/runesystem.etc 权重 9999 仅限 Client110 放行，100 级保持严格 10000。
- **`activity_reward_actions_149_308`** (`activity`) — **活动奖励 C507 Action=149 账号金库升级工具与 Action=308 刷图点数**
  - 流程：1. 账号金库升级工具(490714210, [upgrade account cargo]): 右键确认框0x692 -> C507(Action=149, arg0=0, arg1=0) -> ACK507(8B成/3B败) + N14(188B扣道具) + N13(list=12 账号金库新容量全量); 2. 刷图点数券([add fatigue mileage] N): C507(Action=308, arg0=0, arg1=0) -> ACK507(8B成/3B
  - 避坑：1) 490714210 走 C507 Action=149 而非 C306/C400，且允许直接跳过金币/材料/点券升级到 Stages 下一阶段(须已开通账号金库); 2) 原版 110CN Script.pvf 中 chn_490031252.stk 遗漏 [use action packet] 1，未补该行时客户端右键无发包，服务端已按标准 Action=308+N2171 就绪; 3) 2024 固定过期活动药水与玲珑徽章重铸器须在 LocalPotions/Loc
  - 关联包：`C507, ACK507, N13, N14, N2171`
- **`advanced_dungeons_20261205_full_audit`** (`advanced_dungeon`) — **110CN 全高级地下城 2026-12-05 全景修复铁律（通关 state=3 即时发奖 / 严格仿官周次与名望 / 未知之森 Ch87 / 贵族机要持久化）**
- **`advanced_dungeons_auto_entry_clear_cards_and_return_button`** (`advanced_dungeon`) — **110CN 五大周常高级本开局倒计时自动进图、Boss专属掉落、真实4选1翻牌与N261返回城镇按钮铁律**
- **`adventure_full_closure_110cn`** (`quest_adventure`) — **110CN 冒险团全功能闭环（收藏簿/胶囊/他人查看/阿拉德冒险/成就/收集箱/加百利）**
  - 流程：1) 进城: N1363 + N1331(mode=0 基本资料/勋章/胶囊+0x2080/+0x208C) + N1331(mode=2 0x157C 角色收藏簿) + N1337 + N1883 + N1969(12028B 3区) + N2176 + N2433(type=0/1); 2) 角色收藏簿: C1468/C1469(ACK1469 57B无7B组前缀)/C1470 成功后补推 N1331(mode=2); 3) 查看他人 C1395(other): N133
  - 避坑：1) N1331 mode=0 会清空收藏簿，平时增量刷新必须用 mode=1; 2) mode=2 组表遇首个 (0,0) 提前终止循环; 3) 110CN ACK1469 只有 U8(1)+Block(52B)，不能带 100 级 7B 组前缀; 4) C1801 招募在 110CN 必须走 ProjectOrdinaryBagChange110Async 禁发 153B N14; 5) N1884 商品项三元组顺序为 (itemId, stock, price)，C18
  - 关联包：`N1331, C1395, ACK1395, C1468, C1469, ACK1469, C1470, C1793, C1794, C1795, C1798, C1799, C1800, C1801, C1802, C1803, C1804, C1833, C1834, C1835, C1836, C1876, N1884, N1969, C2138, ACK2138, N2177, N2178, N2433`
- **`adventure_level_and_account_flag_110cn`** (`entry_assets`) — **110CN 冒险团等级加成升级与新版账号勋章/守护珠全链路**
  - 流程：进城 TownReady/Entered -> N1363(冒险团名) + N1331(0x20C4 infoBlob 含+0x209C 40B勋章/4守护珠) + N1337(等级/经验 -> 0x14481b730四维加成); 刷图/交任务 -> LocalAdventureEarnings.Apply -> TcpServer 推 N1337(+升级特效/刷新四维) + N1331; 勋章/守护珠升级强化: C2101(21B: 13B+opType+slot) -> 
  - 避坑：1) 110CN 新版勋章没有独立初始化 NOTI，而是内嵌在 N1331/ACK1395 的 infoBlob 偏移 +0x209C(40B)，infoBlob 必须发送 0x20C4(8388B) 完整覆盖勋章块但保留后续 -1 哨兵；2) 10341835/10341836 带 [stack in account inventory] 1，勋章扣料依次覆盖账号材料栏(44)、账号通用材料栏(45)、普通背包(0)与账号金库(12)；3) ACK2101 本身不写数据，必
  - 关联包：`N1331, N1337, N1363, C1395, ACK1395, C1406, C1491, C2101, ACK2101`
- **`avatar_disassembly_delta_n14_and_archer_gift_fixes`** (`inventory_assets`) — **110CN 装扮批量分解/徽章合成轻量 N14 增量同步、弓箭手多职业礼盒与僵尸公会排行过滤**
  - 流程：1) 达芙妮批量分解循环(0x52b948d..0x52b9557)对每件装扮连续发送 C202(6B)，服务端 Used 成功回 ACK202 + 轻量 N14(list=0) 增量（不发全量 N13 list=0/list=1，仅 Replay 兜底发 N13），同时允许镶嵌 grade=0 黯淡徽章按 0 分计入；2) C256 徽章合成 Used 成功同样发 ACK256 + 轻量 N14(list=0) 增量（同槽换模板先删后写）；3) LocalPvfItemTe
  - 避坑：1) C202 每次若发全量 N13(list=0 ~17KB + list=1 ~9KB = 26KB)，批量分解 24+ 件将灌入 624KB~1MB+ 并反复重建客户端背包 CItem* 指针，直接导致主线程卡顿、44 次 Disassembly target changed 及 Connection reset by peer 断线；2) LocalItemTemplate.UsableJobs 仅 16 位(job 0..15)，多职业含 [archer] 礼盒(如
  - 关联包：`C202, ACK202, C256, ACK256, C160, C1499, C737, N14`
- **`bakal_4p_boss_host_align_and_deferred_phase2`** (`bakal_legion`) — **巴卡尔多人 Boss 控权模 8 对齐队长、首房 N29 0xFF、正殿二阶段 DirectMove(0x3F) 无缝重入与二阶段 N570 全员就绪门控铁律**
  - 流程：1) 控权按模数 8 收敛到队长物理槽位：巴卡尔团本 C2061 进图时，LocalDungeonActorSpace.Reserve 按模数 8 与 leader.PartySlot(0..3) 对齐主 Boss 的 ActorId，使 abs(ActorId) % 8 == leader.PartySlot；同时对巴卡尔正殿 100003149 的有怪房间步进按 BakalPalaceActorAlignStep=8 向上取整，保证 (1,1) 一阶段 109014482
  - 避坑：① 客户端 0x471f5a0 取模除数是 0x45d1720 返回的固定常量 8 而非 partySize；② 多人正殿 (1,1)->(1,5) 若走运行态同图 N29 切房，UDP 0x15 与 TCP N29(CreateRoom=1) 时序竞态及 560ms 父对象 109014482 销毁会导致 PhaseShiftScreen(109105725) 无人销毁，Etc_InComing_1 永久锁死技能键（云服 events_805dada3 #7054..#70
  - 关联包：`C2061, N27, N29, C2069, C37, C2072, N30, N570, C654, C39, C45, ACK45, N488`
- **`bakal_banner_active_movie_then_town_candidate`** (`bakal_legion`) — **末击横幅活动期间排队AVI并同步回营的待测包序**
  - 流程：服务端试修：真实 C37/C2072 就绪按会话和当前 RunId 去重，整团在线参演成员最后首次就绪后约21260ms进入房内横幅。先完成返回的服务端准备，N588(0,0)→N574(2,2)启动横幅，实际写出后2300ms以同一发送批次投影N574(3)→N23→N24；原生N574(3)跳过活动横幅重启，N24同步切换场景，C35不重播已写出的影片。
  - 避坑：静态原生分支和资源时间已确认，真实客户端切图与AVI下一帧的先后仍待实机标定。完整前奏15110ms，白闪21260ms、黑幕23470ms、自然SET HP0为27470ms，原点是动作18，不是网络加载回执；不能使用load+6150ms。慢加载差超过约6.2秒时自然C39可先完成并走营地降级。先准备存储/会话，再发三帧批；入队不代表已写出，未知写出结果保持in-flight，不能并行发送降级回营。发送明确失败后的营地补播可能重复横幅。
  - 关联包：`N588, N574, N23, N24, C35, C37, C2072`
- **`bakal_camp_return_n9_and_c2115_grace`** (`bakal_legion`) — **巴卡尔退图回营等待全员 C35 落地再刷 N9 与 C2115 未启动宽限铁律**
  - 流程：1) 战斗中发生掉线重连或小队变更并挂起 PendingRosterRefresh 时，队长撤退回营(C72/C2073)仅先传送回营并保留 LocalTownRecovery；HasAnyOnlineMemberInActiveDungeon 同时拦截活跃副本(Loading/Ready)与 LocalTownRecovery 未确认成员，严禁在切城黑屏途中抢跑下发 N11->N9->N11->N26。
2) 每名回营成员发来真实 C35 落地营地且解除 LocalTown
  - 避坑：2026-12-01 云服 4 人巴卡尔实机日志 738360ce (12:47:39..12:47:42) 实锤：撤退 C72 后 67ms 即抢跑刷 N9，导致 3 名切城中队员未触发 C2115 UDP 探测仅注册了 :11003，营地内 1 名队员 3s 触发 TimeoutFallback(DirectPairs=0, RelayMask=0x0F)，跨三网丢包下 TCP 队头阻塞令 4 人锁步严重卡顿；而全员营地落地后再刷 N9 时 1.17s~2.08s 即可 
  - 关联包：`C72, C2073, C35, N9, N11, N26, C2115, N2380, N2381`
- **`bakal_chariot_c2070_palace_entry_revive_potion_rules`** (`bakal_legion`) — **巴卡尔钢铁龙战车 C2070(flag=0) 突破/占格锁、正殿(1,1)首进过场、复活无冷却与 C44 110CN 限药扣减**
  - 流程：1) 钢铁龙战车(109014479): C2061/C45 提交后须立即更新 party.CurrentLocation 与 ActiveDungeonId，StepInvaderWavesLocked 结合 OnlinePeer 的 LocalDungeonState.Room.MapId 执行双重占格锁防对战中逃跑；Dragonchariot Attack_0_1.act 60s 超时或路障 109014808 破损时客户端锁 0.1% 血并发 C2070(FlagBy
  - 避坑：1) C2070 常规上报会把 mon.ObjectState 置为 2(MonsterStateHpRefresh)，BuildActiveInvaderExtraMonstersByMapIdLocked / GetActiveInvaderMonstersForMapIdLocked 必须同时接受 ObjectState 0 和 2 且 HpPer10000>0；2) 110CN C44 由 Client110FestivalItemsModule 接管时返回 Outc
  - 关联包：`C2070, N2294, C2061, C45, C41, C44, N2299, N2293`
- **`bakal_commander_supports_0_to_4_and_erosion_alert`** (`bakal_legion`) — **巴卡尔 5 项指挥官支援 (0..4) 精确枚举、确保退路撤营与正殿蚕食/NPC 提醒全链路**
  - 流程：1) 枚举对齐：0..4 为 5 项指挥官支援（0高贵的义务60s, 1权宜之计0s/+3币, 2悲壮的一步30s/+20%伤, 3天界之祈愿10s无敌, 4确保退路0s免惩罚回营），5..24 为 20 项怪物击杀 Buff，0x19(25) 为 NONE。
2) 开团初始化：N570 必须同时下发 Symbol 107 ([1PHASE INIT]) = 1（解锁全部 8 处原版 NPC 弹窗提醒）与 Symbol 230 ([BAKAL PHASE]) = 0；N229
  - 避坑：1) 严禁按 bakalbuff.cos 文件文本顺序将怪物 Buff 编成 0..19、支援编成 20..24（不仅全表错位 5 位，且 3/4 颠倒，导致 5 项支援全部被 0xe79ba0 丢弃、三龙领域免疫 0xe78ff0 误判）；
2) 严禁在击杀怪加库存或断线重连快照的 N2296 中传 raid.LastActiveBuffId，必须传 0x19(NONE) 防止重播上次特效；
3) 严禁把 SymbolPhase1Init(107) 与 SymbolBaka
  - 关联包：`N570, N578, C2061, C2071, C2073, N2293, N2294, N2296, N2297`
- **`bakal_corridor_ignore_clear_and_specific_xy_deadroom`** (`bakal_legion`) — **走廊图 [ignore default dungeon clear] 与 8 张核心图 [LOCATION SPECIFIC XY] 死房规避**
  - 流程：1) 巴卡尔 17 张副本（100003149..100003165）在 PVF 均声明 [ignore default dungeon clear] / [disable clear reward]，客户端清怪后不走普通 C46 结算而直接切图或退图；2) 5 张走廊通路图（100003160 爆龙王御道 / 100003161 龙牙廊入口 / 100003162 南 / 100003163 北 / 100003164 龙爪廊）开团不刷固定 Boss（SpawnOnRaid
  - 避坑：1) 若不对 8 张核心图拦截 (0,0)，角色会刷在死房卡死无法开战；反之若误清空走廊图 (0,0) 则进错起始格；2) 非终结图若错置 N572/N573 为 Cleared(2)，客户端 0x11f8b84 触发 0x5f601c7 封锁所有跨格门；3) 声明 ignore default dungeon clear 的图在未发 C46 时直接 C42 退图或跨格 C2061 切图，服务端须在切换前幂等提交上一张图击破（CommitDungeonClearAsync）并
  - 关联包：`C2061, C45, C42, N572, N573, N2293`
- **`bakal_countdown_n2309_n583_phase2`** (`bakal_legion`) — **110CN 巴卡尔开团倒计时 N2309 门控、N583 键位与正殿二阶段/困难对策武器**
  - 流程：C658 -> ACK658 + N2309(1) + N584(1,3) + N581(3s倒计时) -> 3s后 N2309(0) + N578(2) + N574(2,0) + N584(0,3600) + N572/N570/N2293/N2294/N2296/N2299/N583 -> 正殿<=4500切二阶段(109014483) -> 困难三龙置N570(240/241/242=1) -> C2068聚合推N2308(1296B)
  - 避坑：1) 倒计时第0秒发 N574(1) 会触发 BakalRaidManager::UpdateUI(0x11ff7a0->0x11ffde2) 提前弹出 0xc5 详情窗，必须先发 N2309(flag=1) 置 [raidMgr+0x3f0]=1 经 0x11fc2be 抑制 UpdateUI，等 3s 结束再发 N2309(flag=0)+N578+N574(2); 2) N583 巴卡尔分支(0x39ba855->0x11fb360): keyKind 2/3/4=三龙
  - 关联包：`570, 574, 581, 583, 584, 2068, 2071, 2308, 2309`
- **`bakal_direct_move_keep_state_n27`** (`bakal_legion`) — **巴卡尔跨格直移(C2061)通过 N27[0..1] 保留 Buff/召唤物/HP·MP/CD 机制**
  - 流程：1) 国服 Script.pvf 中巴卡尔 16 张战斗/走廊图(100003149..100003164，不含 100003165 最后一击)均配置 [direct move keep state] 五项全 1，对应位掩码 0x3F = bit0(0x01 启用)|bit1(0x02 死亡态)|bit2(0x04 Buff与召唤物)|bit3(0x08 HP/MP)|bit4(0x10 技能CD)|bit5(0x20 技能次数)；2) 客户端 N27(0x4002cf0) 
  - 避坑：1) 仅副本内跨格 C2061 且目标图配置了 [direct move keep state] 时发 N27[0]=1, N27[1]=0x3F；从营地/城镇首次进图或撤退重进必须发 N27[0]=0, N27[1]=0；2) 若副本内跨格仍发 44B 全零 EmptyN27()，客户端会强制清空 Buff 与召唤物；3) 最后一击 100003165 未配置 [direct move keep state]，不应置位。
  - 关联包：`C2061, N27, N28, N29`
- **`bakal_door_spawn_and_c45_room_extension_passthrough`** (`bakal_legion`) — **巴卡尔跨图过门 C2061 门坐标落位与同副本 C45 18B RoomExtension 透传铁律**
  - 避坑：1) 丢弃 C2061 的 SpawnPixelX/Y/WidthX/Y 会导致客户端首房 N29 收到 spawnX/Y=-1，走 0x49f6e84->0x39e18a0 回落目标图默认出生点(常见表现为从下面门走出却落到下个房间的最右边)。2) 若对已被服务端重定向改房的 C2061 强套旧房间像素坐标会导致落点越界/卡墙，必须校验 actualRoom==(req.StartRoomX, req.StartRoomY)。
- **`bakal_dragon_awaken_symbol_clear_and_no_n31_ironrule`** (`bakal_legion`) — **巴卡尔三龙觉醒符号清零与非终结图严禁下发 N31 铁律**
  - 流程：1) 击杀三巨龙(邪龙 100003151 / 冰龙 100003150 / 狂龙 100003152)后，清零对应觉醒符号 205/206/207 并通过 N570 广播，且再次路过已击杀空龙房(ClearedDungeons.Contains)时绝不再写回 1u；2) 巴卡尔团本 15 张原生声明 [ignore default dungeon clear] 的非终结图(100003150..100003164)在单人战斗投影、多人镜像队友与 C117 确认路径统一抑制下
  - 避坑：① 漏清 205/206/207 或路过空龙房误置 1u，会导致 0xe7a782 持续施加区域负面效果且 0x1205bb0/0x122ad4b 大地图污染特效残留；② 100003159(恶斗之狱-雷之埃克莱尔 109014469)召唤的无敌隐藏血条小怪 109014475(电光龙托内尔，[hp destroy] 0/[hide hp gauge] 1)依赖 Tonnerre/Action/Common/Proc.act 以 [CHECK TIME EX] 100 [TI
  - 关联包：`N570, N31, C39, N38, C117`
- **`bakal_dragon_lady_buff_and_hidden_mobs`** (`bakal`) — **巴卡尔三龙女拿Buff与隐身龙人杂兵阻挡铁律**
  - 流程：大地图图标与重生倒计时N583统一对齐真实[boss map]槽位(100003153斯万=slot2/100007461(1,0), 100003155司特茨=slot28/100007473(1,0), 100003159埃克莱尔=slot35/100007489(0,1)) -> LocalDungeonCatalog.ClearBakalHiddenDragonBlocking解除三龙女与走廊图4种[init visible hide]龙人杂兵(109014490/1
  - 避坑：四种龙人杂兵.mob全带[init visible hide]不可见不可击杀，若BlocksRoom=true既锁死过渡门又阻塞击杀Boss后的清图发Buff；MapLocationId与TimerKeySwan/Steich/EclairRespawn槽位不可错配到(0,0)或走廊格
  - 关联包：`N2294, N2293, N2296, N2297, N583, C2061, C39`
- **`bakal_dragon_lady_hidden_spawn_cleanup`** (`bakal_legion`) — **三龙女真实首领通关时清理本房固定隐藏单位**
  - 流程：仅100003153/100007461(1,0)/109014474、100003155/100007473(1,0)/109014468、100003159/100007489(0,1)/109014469的真实首领通关提交，清理当前scene中109014490/491/492/525且BlocksRoom=false的存活actor。与首领死亡在同一提交内更新DeadActors，向击杀者及同run同房的镜像成员投影空N38，使用各收件人的scene actor ke
  - 避坑：不得以9位怪物代码或NativeSpawnIndex充当N38 actor；不得清理其他普通怪物或旁房单位，不生成额外击杀收据、经验和掉落。实际PVF证明这些固定隐藏对象存在；现场诊断尚未证明它们是不开门的唯一原因。
  - 关联包：`C39, N38, N31`
- **`bakal_flame_cube_c1903_ack2091_flow`** (`bakal_legion`) — **巴卡尔龙焰晶体(0x60d)点击属性变更走C1903+ACK2091双应答与C2092二选一(0应用新/1保留旧)铁律**
  - 流程：0x60d点属性变更(+0x6d0) -> 打开0x9f4排除窗 -> 确认(0x879580)发C1903(335B,subType=1,kind=2,80xU32排除池)并关闭0x9f4 -> 服务端仅扣1个晶体、不改武器Raw119、存PendingBakalRoll -> 按序回发N14(晶体槽)+ACK2091(8B)+ACK1903(7B) -> ACK2091(0x3f702a0->0x8762b0)渲染0x60d右侧变更后属性并启用双应用按钮 -> 点右按钮「
  - 避坑：1)仅回ACK1903绝不会刷新0x60d右侧属性或点亮双应用按钮,唯一写0x60d[+0x5c8]的是ACK2091(0x3f702a0->0x8762b0);2)C1903(1,2)单次扣1晶体且不直接覆写Raw119;3)C2092 byte[19]语义与直觉相反: 0=应用转换后的新属性, 1=应用当前旧属性(取消/放弃新属性)
  - 关联包：`C1903, ACK1903, C2091, ACK2091, C2092, ACK2092, N2071, N14`
- **`bakal_four_dragons_cross_party_hp_sync`** (`bakal_legion`) — **四龙与巴卡尔跨队血量同步闭环（对比增援怪实时刷新）**
  - 流程：【四龙/巴卡尔路径】1) 红/黄/绿三队战斗中通过 C654 上报小队累计伤害万分比（217..219 巴卡尔 / 220..222 邪龙 / 223..225 冰龙 / 226..228 狂龙）；2) 服务端 ApplyPartyDamageSymbolLocked 累加 3 队伤害算残血 remainHp = 10000 - sum，并对巴卡尔(loc 24) 施加三龙锁血下限（未杀龙锁 5500 / 杀1龙 3000 / 杀2龙 1000 / 杀3龙不锁）；3) 写入 
  - 避坑：1) N570 符号 230 ([1PHASE INIT]) 必须在开团时置为 1，否则大地图不渲染四龙血条；2) 四龙/巴卡尔聚合必须写 N2294 state=0（写缓存保图标）而非 state=2，防止误触发移动怪血量刷新逻辑；3) 巴卡尔锁血等级符号 231 初始为 3，每击杀一条龙减 1 并广播 N570。
  - 关联包：`C654, ACK654, N570, N2294, C2070`
- **`bakal_frozen_slot_party_architecture`** (`bakal_raid`) — **110CN 巴卡尔攻坚队冻结物理槽位、显式小队长、路由收口与两阶段原子进图架构**
  - 流程：1) 招募期(StateRaw=0)允许分队重排 0..n-1；攻坚启动后(StateRaw!=0)小队成员物理槽位(0..3)严格冻结不平移，由 BakalPartyState.LeaderSlot 显式标识小队长并递增 RosterVersion 防并发乱序覆盖。2) 战斗中(任意在线队员 Loading/Ready)严禁重发 N9，队长掉线或 C121 委任时仅补发 N26(LeaderSlot) 完成 Host 接管并置 PendingRosterRefresh=tr
  - 避坑：1) 战斗中一旦平移物理槽位或重发 N9，会同时破坏 P2P peerIndex、N29 recipientSlot 与客户端 PeerTransport，导致队友 C42 锁死或断链重连；2) 前一波阵亡留下的持久化 Hp=0 会导致 C2061 跟随者 Select 成功而 Enter 失败，若不回滚 Selecting 会永久卡死 dgn=Selecting 直到重新登录；3) C121/C14 若不纳入 SharedRaidOpcodes 会穿透空 LocalPart
  - 关联包：`2, 3, 7, 9, 10, 11, 14, 26, 27, 29, 39, 42, 45, 121, 658, 660, 2061, 2073`
- **`bakal_gatekeeper_c2069_safe_hub_and_p2p_nat34_carry`** (`bakal_legion`) — **巴卡尔门将/三龙 C2069 通关切 (0,0) 安全通行房、870s 冷却重进路由与 110CN P2P NAT3/NAT4 直连仲裁**
  - 流程：1) 4门将(3154/3156/3157/3158)与3龙(3150/3151/3152)在PVF中(0,0)为安全补给通行房(NPC+跨格传送门，无Boss)，[LOCATION SPECIFIC XY]为Boss战斗房；2) 击破后约2s客户端发 C2069(0,0)，服务端幂等CommitDungeonClear后以 AllowBakalAfterMoveMap=true 将全小队切至(0,0)安全房并清除 LocalDungeonSettlementState，下发
  - 避坑：1) 严禁将4门将/3龙的(0,0)一刀切视为死房覆盖为null，否则已击破门将冷却期内重进会重刷活门将陷入死循环；2) LocalDungeonEnterCommand 须带 AllowUnreachableStartRoom=true 才能突破 CanReachBossByGates 校验直落(0,0)；3) C2069 切房须在 LocalDungeonOutcome.StateChanges 中同步清除 LocalDungeonSettlementState，否则进入
  - 关联包：`C2069, C2061, N29, N36, N2293, C2115, N2380, N2381, N11`
- **`bakal_last_blow_and_minimal_clear_count_rewards_auction`** (`bakal_legion`) — **100003149 -> 100003165 最后一击衔接、[MINIMAL DUNGEON CLEAR COUNT]=2 与 110CN 结算协议与原生窗口入口**
  - 流程：1) 每次小队通关任一巴卡尔副本，参与队员 ClearedDungeonCount + 1；2) 击败爆龙王正殿(100003149) 时，若启用 EnableLastBlowTransition，服务端置符号 201=0、将最后一击(100003165) 从 Locked(1) 解锁为 Open(0) 并广播 N572 + N570，开启 180s 倒计时；3) 以下为服务端结算包与定时器顺序。100003165 为地图内最后一击。本服将各队直接送入演出房 (1,0) / 
  - 避坑：1) N587 每张奖励卡严格 37B(16B + 21B 词条成长块)，少 21B 会直接破坏客户端流解析；2) N2068 仅在 hasItemCore188==1 时紧跟 188B，!=1 时严禁附带；3) 中标者若在结标前离线/断线或金币不足，严禁免单发拍品或凭空分红，必须流拍；4) 翻牌与竞拍奖励邮件须等角色出图回到城镇就绪后投递，避免副本中改背包状态。 5) C652 表明选牌输入，不能作为自动翻牌结束的已证回执。
  - 关联包：`C117, C46, C72, C652, ACK652, C1901, ACK1901, N572, N574, N578, N587, N588, N2067, N2068, N2069`
- **`bakal_member_claim_mode0_servergroup_and_reconnect_flow`** (`bakal_legion`) — **110CN 非队长认领攻坚身份(N2 Mode0 Set4b4)、两阶段 C120 重连恢复与战况表/Boss血条同步铁律**
  - 流程：1) 进城/入团/重连 N2 Mode0 必须在倒数第 26 字节(0x43073ed->0x43073fa Set4b4)写入 character.ServerGroup(110CN=1)，使 [MyUser+0x4b4] 与 N578 成员 MatchRaw04(=1) 一致；2) 新入团或重连收到 N578(Action=0) 后，IsMeInRaid(0x39a2d80) 校验通过并调用 SetMyRaidId(0x39af5e0)，战况表(0x11f0fb0/0x1
  - 避坑：1) 致命坑：N2 Mode0 尾部 0x43073ed 若沿用 100 级写死 U8(0)，会导致 110CN 全客户端 214 处 GetServerGroup() 读 0，使 N578(0) 认领 100% 失败，同时触发队员看不到战况表、N574(2) 被丢弃、巴卡尔/四龙顶部 Boss 血条为空、且直到有人触发 N578(Action=3) 才突然恢复的假象；2) 严禁在第 1 次 C120(SpecialLobby Ready=false) 就消费 Disconn
  - 关联包：`N2, N578, N2309, N574, C120, C121, C654, C2071`
- **`bakal_multiplayer_c2061_direct_move_zero_blackscreen`** (`bakal_legion`) — **巴卡尔多人 C2061 零黑屏进图、C45 过门与攻城怪房间实体注入**
  - 流程：1) 小队长发 C2061(45B，跳13B)；2) 服务端校验小队长、1500ms 切营地冷却、正殿再入场冷却、[PARTY MAX]=1 互斥及 8 张核心图 (0,0) 死房覆盖，并按当前三条走廊活跃攻城怪(12->109014471 brute / 13->109014479 steel dragon)构造 ExtraMonstersByMapId(NativeSpawnIndex=10000, Level=140, Type=3, team=100)；3) 若分队 
  - 避坑：1) DNF.exe 0x49fbda0 -> 0x49f2b40(0x49f3493) 多人过门硬铁律：门框人数阈值 threshold = floor(N*0.5 + 1.0)（2人队必须2人都进门框，3人至少2人，4人至少3人，不足返回3永不发C45）；仅 Host([g_Party+0x120]==MySlot, 0x4a5abd0) 发 C45；任意成员 g_Party+0x1e0(0x4a57930) 或 +0x1d8(0x4a579a0) 非0均拦截 C45；N
  - 关联包：`C2061, ACK2061, N2, N3, N9, N11, N26, N27, N28, N29, C37, C39, C45, C72, C2072, N570, N571, N572, N2293, N2294, N2298`
- **`bakal_multiplayer_n38_n3_c2072_sync`** (`bakal_legion`) — **巴卡尔多人走廊清怪 N38 同房广播与进图 N3/C2072 对称同步**
  - 流程：1) C2061进图时，DirectMoveFollowerIntoDungeonAsync须在N29建房后与队长侧对称补发一轮全员N3 State；2) 队长发C2072(非Host客户端0x58e9770不发C2072)后须将N2293/N2294同步推送给同小队在图队友；3) 任意队员击杀怪物发C39后，MirrorMonsterDeathToPartyPeersAsync须对齐100级团本LocalRaidRecruitDelivery.Shared.cs:383-3
  - 避坑：1) DNF.exe 0x43fc0463/0x46c0294中CDungeon+0xcec实际为[individual map movement]标签(0x60ed0c5)，并非[check stuck in immovable](0x60ed0f3)，巴卡尔走廊100003160..3162的+0xcec为0，N29尾字节传物理槽位0..3与100团本Scene110完全一致；2) 仅修改队友内存DeadActors而不下发N38会导致非击杀方客户端缺少服务端死亡回执；3
  - 关联包：`C2061, C2072, C37, C39, N38, N3, N29, N2293, N2294`
- **`bakal_n29_per_recipient_room_publication`** (`bakal_legion`) — **巴卡尔过门时每个接收者的首次建房、轻量帧和加载确认**
  - 流程：1) 独立切房副本允许成员位于不同房间。对每名接收者按 RunId 和坐标维持首次建房顺序，先将完整 N29(CreateRoom=1) 放入同一接收者的有序发包队列，再投递依赖该建房的 N29(CreateRoom=0)。异人 N29(moverSlot) 紧跟 5B N30，同批清除客户端切房锁。该异人 N30 无法证明收到本人的 C37。
2) 本端切房 N29 后以本端 C37 的 N30 消锁。C2072 可由 Host 单独发出，当前实现的回退仅推进该发送者。N3
  - 避坑：历史实现将 CreatedRoomsBySession 标记置于 N29 入队之前，异人发送路径也曾忽略 TrySendBatchChunked 是否成功；需检查每名接收者的顺序、拒发和重试。N3 不能作为 C37 或 P2P 就绪证据。当前静态证据未发现必须等全员 C37 才能下发 N30 的原生约束。战斗中重发 N9 会重建 P2P transport。以上为协议和服务端时序证据，尚无出现白怪时的四人实机抓包确认该现象的根因。
  - 关联包：`C45, C37, N3, N9, N11, N26, N27, N29, N30, C2069, C2072`
