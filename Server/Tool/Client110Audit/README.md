# 110CN 三项 P0 检查

在仓库根目录用 Python 3.11 以上版本和 .NET 10 SDK 执行。资源应包含匹配的 Script.pvf、同目录 sk.dat 和 110CN profile。首次使用或更换客户端、协议材料后，按 [请求审计说明](../../../Tool/Client110RouteAudit/README.md) 更新本地知识库和客户端枚举缓存。

```powershell
python -X utf8 Docs/110CN/protocol-db/build_knowledge_db.py
python -B -X utf8 Server/Tool/Client110Audit/run.py --pvf $env:DNF110_PVF_PATH --profile $env:DNF110_PROFILE_PATH --output $outputDirectory --events $eventsPath
```

- `$outputDirectory` 指向新目录或空目录。保留上次结果即可对照新增问题。全量任务检查会逐项创建独立 SQLite 测试角色，运行时间受磁盘速度、扫描项数和并行数影响。
- `--events` 可省略、重复提供本地 JSONL 文件，或指定存有 events.jsonl* 的目录。使用未压缩文件。只导出按连接类型、包类别、指令号聚合的次数。按 RunId 和 RecordId 去重，截断或无效记录单独计数。未提供日志时只能判断静态路由。
- `--quest-shards 4` 把任务按 ID 升序轮流分给四个进程。默认单进程，可指定 1 到 4。各进程单独加载资源并使用独立测试目录，第一批额外检查 Q3160 → Q3168 的真实接取和交付流程。工具根据实际明细汇总，核对版本、资源摘要、任务数量、重复 ID、分组和迷宫记录。每批进度见 `quests/shard-*/progress.jsonl`。详见[任务验证](../../../Docs/110CN/QUEST_FLOW_VERIFICATION.md)。
- `--parallel` 同时执行至多两类检查，与任务分批叠加，适合内存充足的机器。`--skip-build` 复用已有 Release 程序集。运行期间保持程序和资源不变。程序读取客户端资源，禁用测试库配置，不启动对外游戏服务。
- 先看 `总览.md`、`请求待查.csv`、`任务待查.csv`、`主线明细.csv`、`道具待查.csv`。任务待查按未验证交付、依赖定义未收录、已提交但另有待核对项等情况分类。原始明细位于 routes、quests、items 子目录，输入哈希与启动时的 Git 状态位于 inputs.json。重复 ID、明细计数不符、输入变化、跳过礼包、目录异常和主线检查器报错均会令命令失败。调查清单允许保留待核实项。
- `python -B -X utf8 Server/Tool/Client110Audit/report.py $outputDirectory` 可重新核对原始结果、生成可筛选清单。

## 如何判断卡关

1. 请求检查按频道和游戏连接区分同号请求。优先看日志命中、仅观察且有应答证据的请求。历史缺路由、单向上报、只有名称的旧枚举分别统计。具体口径见 [请求说明](../../../Tool/Client110RouteAudit/README.md)。
2. 主线检查从真实任务索引展开主线、剧情外传和相关依赖。逐条准备职业、等级和前置条件，检查可接取、展示、路线和后继候选。清图验证通过生产房间映射提交合成清图事件。对话、清图和能命中坐标的范围任务走正式任务执行器，并检查提前提交、事务结果、完成收据、重放及资产版本。城镇采样使用默认 110CN 宽松地图门槛，能命中坐标也还需要验证玩家移动和剧情相位。队伍、客户端演出、怪物生成和完整连续升级过程需另外验证。
3. 道具检查按 stackable 索引逐 ID 记录脚本动作、期限和各类资源解析结果。制造与副职业配方分开统计。礼包批次耗尽公共预算时以独立目录重试，避免其他礼包影响判断。专用交互还可能依赖职业、目标槽位、活动时间和对话状态，优先从仍可获得且有玩家请求的候选查起。出现定义也需要事务测试。

## 独立回归

```powershell
python -B -m unittest discover -s Server/Tool/Client110Audit
python -B -m unittest discover -s Tool/Client110RouteAudit
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite basic --group Client110AllQuestsAndMazesGateTests
```

弓箭手为职业 16，超出旧 SQLite 建角范围。另行指定 S9A1_MYSQL_TEST_CONFIG 指向隔离测试实例和受限测试账号后，执行以下组。该命令创建和清理独立测试库，不得指向玩家实例。保持上述两个 110CN 资源环境变量有效，核对测试报告中弓箭手两条主线均被选中。

```powershell
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --suite full --group 'Client110ArcherMainlineMySql,Client110QuestClaimMySql,MainlineCommunicatorMySql,FatigueItemMySql,PetEvolutionMySql'
```
