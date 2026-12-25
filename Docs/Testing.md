# 测试与结果身份

## 公共检查

从仓库根运行公共静态检查与快速smoke：

```powershell
.\Tool\Commands\CHECK.bat
```

CHECK默认编排公开文件/Markdown链接与平台模板一致性扫描、必要构建和快速smoke，另需Python3；可用`--group`/`--case`选择本轮回归，显式`--all`才运行完整basic。普通修复按影响编译并运行模块或用例，不把完整basic/full作为交付门槛；共享依赖变化扩展到实际受影响的调用方和组合边界。分层责任与依赖检查范围见[Architecture](Architecture.md)。各步骤也可单独执行：

```powershell
.\Tool\Commands\BUILD.bat
.\Tool\Commands\TEST.bat
.\Tool\Commands\TEST.bat --group quests
python .\Tool\Check-PublicSource.py --root .
python .\Tool\Check-Templates.py --root .
```

smoke/basic不依赖真实客户端/PVF/profile/原始抓包，也不要求自行提供PVF。Git提供三个配套资源，但basic不读取它们；普通启动及实际资源验证所需PVF按[Setup](Setup.md)在本地补齐。basic使用独立合成协议向量、合成资源、动态回环TCP和临时SQLite。构建要求0warning/0error；合成结果不证明真实客户端UI。

保留已有失败与实际输入；需要比较变更范围时可保存Check源码基线，完成后复用，简单修复不要求修改前生成完整源码清单：

```powershell
.\Tool\Commands\BUILD.bat -Mode Check -CaptureBaseline -TaskBaseline Work/CodeCheck/my-task.json
.\Tool\Commands\BUILD.bat -Mode Check -TaskBaseline Work/CodeCheck/my-task.json
```

CaptureBaseline只保存源码清单，不执行构建或测试；完成后的Check按提供的基线记录差异，并运行公共边界扫描、必要构建和快速smoke。基线不是Check的必填输入；完整basic须显式选择。Python3用于这个边界扫描；普通BUILD/basic不需要Python。生成器重新生成样本另需cryptography。

当前C#测试入口为[Program.cs](../Server/tests/Serve100.Tests/Program.cs)。`TEST.bat`支持测试组、用例名称筛选、失败复跑和显式套件选择：

| 套件 | 当前范围与入口 |
| --- | --- |
| 默认smoke | 编译身份快速校验、五项目依赖、帧协议、代表性TCP收发/停止/绑定失败和筛选器；不默认运行独立Host、BAT、退出监视或PVF |
| basic | 公共合成边界与真实回环TCP；显式`--suite basic`且无筛选或`--all`运行完整范围，Windows上仍含独立Host的文件路径边界验证 |
| portable | 与basic共用主要合成边界，排除BAT及仅Windows的用例；可通过TEST入口、[Check-Portable.ps1](../Server/Tool/Check-Portable.ps1)或C# DLL入口执行 |
| full | 加入实际PVF、资源集成及独立Host启动/重启验证；显式提供证据目录才加入原始兼容用例，包含Windows BAT集成 |

真实 MySQL 资产、邮件、任务、副本和存储集成用例属于 full 的定向分组。basic 和 portable 无需 MySQL 凭据，当前仍包含过渡期 SQLite 回归。可信 Windows runner 可运行 [MySQL 验收入口](CI.md#可信-windows-runner-的-mysql-验收)，使用独立回环实例的受限测试账号，无需实际 PVF。

本地诊断的完整启停用例使用真实 Host 和独立 MySQL 夹具。配置受限回环测试库后执行 `--suite full --group DiagnosticLifecycleTests`。其余诊断用例仍可在 basic 运行。Windows 账号没有创建符号链接的权限时，重解析点用例仅在系统返回 1314 时改用测试沙箱内的 NTFS 目录联接，验证入口拒绝重解析点。此时需在有权限的环境另测文件符号链接。

拍卖行与金币寄售使用 `--group auction`，公会使用 `--group guild`；两组的 `full` 定向用例需要受限独立MySQL配置，资源用例读取当前本地PVF。覆盖连续购买与旧请求重发、成交均价、离线成员、完整仓库存取、公告/备注、扩容三种扣费、公会点购买、86兼容捐献、精确旧结构升级、提交异常及冷恢复。创建认证覆盖开窗不提前发送N673、双连接731/733/734/68完整链、735无ACK、拒绝/过期/断线/身份变更、两名创始成员原子回滚重试及未知COMMIT双owner终止。公会副本覆盖六图/maze及原生入口、资格/死亡/结算凭据、净化度解锁与组队冻结重试；实际MySQL/TCP结果以报告中的独立用例为准。基础合成规则与协议用例不依赖外部输入，游戏内交互仍由用户验收。

定向命令示例：

```powershell
.\Tool\Commands\TEST.bat --group quests,storage
.\Tool\Commands\TEST.bat --group ServerLoggingTests --case '<用例名称子串>'
.\Tool\Commands\TEST.bat --rerun-failed '<此前JSON报告路径>'
.\Tool\Commands\TEST.bat --list --group diagnostics
.\Tool\Commands\TEST.bat --suite basic
.\Tool\Commands\CHECK.bat --group logging
.\Tool\Commands\CHECK.bat --all
```

`--group`接受业务别名或完整测试类名；逗号分组与重复`--group`取并集，与`--case`名称子串、`--rerun-failed`报告失败名单取交集。业务别名有`quests/town/dungeon/assets/commerce/mail/storage/resources/protocol/framework/logging/diagnostics/entry/client-tools/test-tools/smoke`；用`--list`查看实际用例，它不执行用例。未知组、空匹配、旧失败报告中的用例已不存在均报错，不能将空跑记为通过。

没有筛选且未显式选择`--suite`或`--all`时默认smoke；显式`--suite basic|portable|full`且没有筛选，或`--all`，才请求完整范围。`--all`与筛选互斥；选择full后仍可筛选实际资源相关用例。源码、构建配置和产物哈希匹配时复用已有构建，源码变化自动构建，`--rebuild`可强制重新编译。复用构建不等于复用未执行的测试结果。

portable的独立入口从仓库根运行如下；它只证明实际执行的平台：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Server\Tool\Check-Portable.ps1
```

## 本地多人负载验证

在仓库根目录按 Release 构建后执行。下面是 8 支队伍、每队 4 人、3 轮的例子。

```powershell
dotnet build Server/tests/Serve100.Tests/Serve100.Tests.csproj -c Release
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --party-load 8 3
```

`--party-load` 接受 1 至 32 支队伍和 1 至 100 轮。工具仅使用本机回环临时端口、合成角色和内存存档。任一断言失败时进程退出码非零。可按 2、8、16、32 支队伍递增，记录每轮机器负载与版本。

- `TcpLoopback` 单独运行一次真实 TCP 收发，每个连接收发 192 帧，检查逐字节回复、断开和端口回收。这里只验证传输与排队，使用合成回复。
- `SharedWorldInMemory` 先预热一局。每轮在同一个队伍管理器里创建所有角色，等到队伍都就绪再同时选图。走完入场、加载、并发上报、独立拾取、换房、领主确认、结算重放、个人翻牌与回城。报告中的 P50、P95 和 P99 统计实际执行的协调器命令耗时，整批用时另含建队、拒绝断言和清理。分配量与回收后的内存差值按进程统计。
- 两段测量没有连接正式账号库。线上容量还要单独测量真实数据库、网络与资源加载。常规回归可用 `--group LocalPartyDungeonCoordinatorTests,TcpTests`，同时覆盖跨队隔离、原进度保护、回滚与加载屏障。

## 外部兼容

110CN 黑钻商城候选包用例可用 `DNF110_BLACK_DIAMOND_PVF_PATH` 指定待验资源，用 `DNF110_PROFILE_PATH` 指定匹配的 110CN 配置。默认读取仓库下的 `artifacts/PvfPatch-20261209-BlackDiamond/Script.pvf` 和 `Server/Data/Client110Profile.json`。该用例要求候选包实际包含商品 105789，普通 110CN 商城不一定满足要求。

普通启动及full测试前按[Setup](Setup.md)自行提供匹配的 `Server/Data/Pvf/Script.pvf`；PVF不限制固定大小和SHA256，Git提供的三个资源仍校验登记的大小和SHA256。PVF保持本地只读，不加入Git。研究专项所需额外输入按Setup准备。原始证据以冻结33文件manifest验证，不随源码发布，也不回退合成样本。

```powershell
.\Tool\Commands\PRECHECK_INPUTS.bat --evidence-root '<实际原始证据目录>'
.\Tool\Commands\TEST.bat --suite full --evidence-root '<实际原始证据目录>'
```

full读取实际资源；只有显式提供--evidence-root才加入原始回放与冻结输入用例。上面的命令请求完整原始兼容验收；定向回放只报告实际覆盖，未提供证据不能声称原始回放已通过。预检是输入与资源检查，不启动Host或客户端，不证明UI。

## 用例影响

执行次序遵守[效率优先的修复流程](../CONTRIBUTING.md#效率优先的修复流程)：先编译并跑原故障路径及关键失败用例，修正基础问题后再进行必要关联回归。新夹具在编写前核对现有API、空值边界与独立协议预期；不靠大组回归反复试错函数名、压缩sequence或已存在的辅助合同。

先查当前代码、已有Cases和所属模块文档，再确定本次独有风险与验收位置。规则选择受影响的允许/拒绝、重复和不变量；存储按风险选择保存、真实SQL回滚、未知提交、发送失败恢复、升级和旧owner；跨模块核对共同事务；协议选择受影响的独立字节、真实TCP和消费者；涉及其他模块时补必要的组合流程。按风险选择覆盖不削弱已知失败边界，也不要求每次运行该类别的全部用例。

迭代与交付都按风险定位受影响的组或用例，完成必要编译及回归；协议、存储、公共夹具、资源共享、测试入口或其他任何改动类别都不自动要求完整套件。共享依赖变化先查使用关系，覆盖受影响的调用方与必要组合边界，不只验证受益用例；范围不明时先定位影响，确有广泛风险、完整验收目标或用户要求时再显式选择完整basic/full。外部兼容、目标平台和UI按本轮实际影响另验。相同代码、配置与输入已通过的结果可复用；源码修改、冲突解决、新失败或影响范围不明时补测并更新结果身份。

低影响文档修改使用链接/路径检查，不构建或启动服务，不机械复制实现测试。实际执行报告位于Server/artifacts/test-results，绑定当前提交、源码摘要、BuildId和程序集哈希，输出不提交。定向报告使用`latest-<suite>-selected.json`，完整套件报告保留`latest-<suite>.json`，单例通过不覆盖或改写整轮失败；失败复跑使用明确的报告路径，并分别记录原失败与复跑结果。

仅修正测试预期、编译错误或夹具后，先重建并运行对应修正用例及受影响组合。生产代码与实际输入未变化的已通过检查无需机械复跑；复用时注明原报告、源代码与输入身份，以及本次新报告实际执行的范围。BuildId或DLL变化不能把旧通过计数写成新产物已执行整轮；原失败报告继续保留。只有实际业务回归、共同合同变化或未决影响需要才扩大验证。

## 新增、修改与精简测试的约束

以下约束用于后续测试开发与评审，不表示现有所有用例已经完成改造。以独有风险覆盖、可读性和执行成本判断质量，不以文件数、断言数或测试代码行数作为完成指标。

1. **先查覆盖。** 新用例应对应明确的失败行为或边界，优先扩展所属模块已有用例。纯规则、字段解析、构包和schema使用最小合成输入；实际PVF用于资源合同和必要业务集成。可逆、低风险且没有独立行为的改动不机械新增测试，不逐行复刻实现。
2. **按层分工。** 必要组合矩阵放在Game纯规则层；事务、落库、回滚和恢复放在Game合同与Infrastructure存储边界；TCP聚焦Host的真实分派、完整帧/CRC/sequence、必要包序、保存回放及失败后的连接行为。TCP只选代表性成功、拒绝和关键边界，不再嵌套运行整套basic或规则矩阵；下层已有条件仅在存在独立集成风险时增加TCP覆盖。
3. **预期独立于被测实现。** 协议预期使用独立编码或已声明来源的冻结向量，不调用被测生产Builder/编码器生成同一包的期望值；资源、存储和规则预期从明确合同、独立输入或独立读库取得，不用生产计算结果证明自身正确。合成向量保持Synthetic身份，不伪装成原始证据。
4. **复用小辅助。** 沿用当前C#测试程序集、Cases登记、断言和wire/SQL辅助；相同流程用简短数据表表达，确有重复再抽取小辅助。不为压行数牺牲可读性，不复制同类函数、引入空包装、通用DSL或另一套业务实现。
5. **只读资源按轮共享，可变夹具隔离。** 同一输入的PVF归档和已准备的只读目录按需由一轮资源owner复用，在整轮结束时释放；驱动与同进程服务避免重复加载整份资源，不用跨轮全局缓存掩盖初始化问题。数据库、账号/角色状态、owner、会话、诊断输出、工作目录和端口分别隔离，不依赖上一用例的数据或顺序。涉及初始化、资源更换或释放风险的用例保留独立装载。
6. **按风险选择恢复级别。** 已提交数据回放优先断线重连；需要清空在线状态时重建服务、会话与仓储，可继续共享本轮只读资源。CLI、固定目录、启动/关闭生命周期、原生依赖装载及代表性持久化冷启动使用真实独立进程。新增冷启动说明现有覆盖不能验证的风险；不能将同进程服务重建报告为跨进程恢复，也不能因复用资源删除已有启动/重启覆盖。
7. **等待有条件、有截止时间。** 使用ACK、ready、owner完成、端口释放或同步信号建立先后关系；在等待前设置deadline，并把取消传到实际操作。固定睡眠不能代替完成条件；短时无包不能单独证明静默，需先用可观测屏障确认请求及发送队列已处理，再核对状态、诊断或后续包序。故障延时与压力规模对应本次风险，不将长延时、多档相同等待或全资源扫描作为普通回归默认成本。
8. **精简保留断言与风险。** 删除或合并用例时说明重复点及保留覆盖的位置；受影响的成功、拒绝、重复/过期请求、旧owner/epoch/revision、真实SQL回滚、完整资产/UID、回放与升级边界按层保留。不得跳过失败组、吞异常、放宽预期、缩小合法输入范围或隐藏覆盖减少来提速；失败先区分测试缺陷、输入差异与业务回归。

## 执行预算与停止边界

当前runner顺序执行用例、记录逐例耗时，并以120秒WaitAsync限制单例等待；实际PVF入口组包含两次独立冷启动，使用420秒总等待预算，每次Host启动仍有180秒ready截止及finally进程树回收。等待超时不等于底层任务已取消或资源已回收；现有报告没有统一的整轮时间、进程树峰值内存、进程数或冷启动次数统计。以下为执行与开发要求，实际记录不足的项目写明未测，不能据已有逐例耗时声称资源统计全部完成。

- 构建、实际资源测试与TCP阶段串行，运行期间不重建共享产物。并发任务使用各自检出/输出、独立库和端口；不并发重复加载同一整份PVF，也不连接正在运行的服务实例或使用玩家库充当自动测试夹具。
- 按本轮输入、平台和覆盖选择必要的耗时及进程树资源统计；将驱动及其启动的Host、shell和其他子进程计入，工作集与提交量分别注明口径及采样间隔。统计用于定位实际资源故障，不设置固定进程数量或项目总存储量上限，不因正常子进程增加中断验证；不能将单进程瞬时值当作进程树峰值。
- 每个等待和操作都有截止与取消边界。越界立即停止本轮输入、取消实际操作并定位，不靠加大超时、强制GC、反复重跑或无上限加压掩盖问题。输出流式写日志，限制内存中的stdout/stderr缓冲及错误摘要。
- 成功、失败和取消均通过finally或等价生命周期回收本轮连接、监听、owner任务、资源和子进程，并等待退出；检查端口、文件锁、子进程和待完成任务已释放。终止进程前核对完整路径、PID、启动时间及归属，只处理本轮夹具或已授权的本项目进程。不能仅停止等待就让旧任务进入下一例。
- 需要证明测试结构、资源复用或性能调整的效率变化时，在同构建配置、同输入身份和相同受影响覆盖下比较耗时及必要的进程树资源成本；完整套件仅在需要其覆盖时选择。报告实际测量口径，未测项目明确说明；覆盖范围变化单独列出，代码增长应对应独有风险或必要夹具支持，不设机械行数比例，也不把一次机器测量写成固定门槛。
- 只有当前改动或未决证据需要才做性能长测。预热、首次操作/冷启动、正常负载和故障注入分别记录；慢请求包含前序排队及完整必要响应，保留失败、超时、未完成和欠账样本。停止输入后检查欠账排空及存活资源；短观察不能证明无长期泄漏，完成既定正确性与预算验收后停止扩大压力矩阵。

## 登录器入口验证

使用 Windows PowerShell 5.1 运行 `powershell -NoProfile -File .\Tool\Test-LauncherUIStartup.ps1`，验证日常入口与非交互分流、编译复用、产物损坏重建、失败保留、进程归属及源码/发布包参数交接。独立子进程和合成文件替代启动副作用，不打开登录器、客户端或服务端；实际窗口和点击启动流程仍由用户验收。

该入口同时以独立 C# 探针验证 GM 客户端目录优先级、源码/发布包服务目录及 Git 同步参数。`powershell -NoProfile -File .\Tool\Test-OriginSync.ps1` 使用临时本地裸仓库作为 origin，验证分叉提交的强制同步、未提交和未跟踪文件的备份及真实恢复、重复同步、拉取失败和本地配置/PVF/存档保护；不访问真实 origin，不用玩家库，不启动游戏。使用 Node.js 运行 `node Tool/Test-LauncherUIFrontend.cjs`，检查 HTML 控件引用并以合成 DOM 执行实际面板代码，验证 GM 路径、角色列表失效及源码/发布包更新控件。前端改动另外检查 JavaScript 语法；实际窗口布局仍为用户验收项。

## UI、平台与审阅

登录器同步回归还覆盖本机 HEAD 离线读取、完整中文/多行提交列表、应用后实际提交、远端或本地 HEAD 变化后的拒绝、网络失败保留 HEAD 和代理提示、阶段进度与历史保留。前端合成 DOM 检查检查前禁用同步、提交展开文本、阶段/耗时/网络提示及更新前后标题切换；不代表真实网络或桌面验收。

客户端实际版本、步骤、画面/数值和对应帧单独记录；NOT_OBSERVED不填PASS。Sent和模拟请求不能替代客户端观察。内部无UI功能说明NOT_APPLICABLE理由。

默认由用户负责客户端和游戏内实际验收，Codex负责修复、构建及代码层面的自动验证；具体遵守[修复与验收分工](../AGENTS.md#修复与验收分工)。除非用户另行明确要求，Codex不自行启动或操作客户端进行流程验收，不额外准备客户端验收账号或测试服，也不等待UI验收才交付已完成的修复。交付时列出用户待验项，与自动夹具结果分别报告；未观察到的UI仍记录NOT_OBSERVED。

仓库提供[CI工作流](CI.md)，明确PR提交身份、Linux Debug/Release portable和按需Windows basic入口。工作流文件存在不证明runner已配置、远端执行通过或分支保护生效；本机结果在交付收据中记录，远端CI和Linux执行须有其实际运行记录才可填PASS。自动AI审阅尚未接入，AGENTS不等于自动审阅服务。

交付收据应注明实际代码基线、文档变化、被测快照和命令；历史报告只证明其绑定身份，不自动覆盖后续改动。未执行项目填NOT_RUN，未观察UI填NOT_OBSERVED。原包的Checks仅为历史交付清单，现已归档到本机忽略目录Work/S9EntryCleanup/PreviousPackage；后续应生成绑定当前源码的构建身份和报告。
