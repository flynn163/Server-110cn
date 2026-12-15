# 110CN 主线任务验证

实际资源验证读取匹配版本的 `Script.pvf` 和 `Client110Profile.json`。使用隔离测试角色与临时 SQLite，专项射手验证使用独立 MySQL 测试库。运行结果中的客户端 UI 均为 `NOT_OBSERVED`。

C35/C623 的普通行走上报也检查当前场景的活动范围任务。首次满足目标时，移动位置与到达凭证随原事务一起保存，随后发送 ACK33。范围外行走和同一目标的重复经过继续只更新会话位置。

| 用例组 | 覆盖 |
| --- | --- |
| `Client110MainlineAuditTests` 的 Q3160 → Q3168 | 实际任务和城镇资源，经过 110CN Host 接取、进度确认、移动到达、领奖及接受下一环。验证提前接下一环、提前领奖和已清任务重发接取的拒绝，重复接取与重复领奖不改变持久事实。 |
| `Client110MainlineAuditTests` 的 inventory and flow audit | 遍历实际 PVF 的 epic、episode 及传递依赖项。使用预置前置标志和候选角色检查资格、手册、路线和目标。具备目标输入的对话、清图与范围任务走正式任务存储事务，检查提前领奖、重复接取、重连后重放领奖、清除后拒绝重新接取。仅从实际提交结果计算后续解锁。 |
| `Client110QuestDungeonRouteTests` | 核对实际 12 条副本路线，其中 10 条以加载好的目标房为起点，经正式加载、场景切层、战斗死亡或脚本终点推进任务，覆盖正式接取、提前领奖拒绝、单次奖励和重连后只读重放。 |
| `Client110ArcherMainlineMySql` | 两项射手一觉任务的实际资源、路线、正式接取、领取和重放。旧 SQLite 测试角色创建只支持职业 0～15。 |

批量审计逐项输出 `inventory.json`，汇总输出 `summary.json`，副本准备缺项输出 `maze-issues.json`。运行中可从 `progress.jsonl` 检查已处理条目。每个明确副本目标仅保留一个满足资格的选图见证，省去同一场景在多个通用选图门上的重复确认。`Submission` 区分已提交、拒绝和未执行。`Findings` 记录需继续定位的条目，审计用例执行成功仅表示报告生成。批量清图使用合成通关输入，范围任务从隔离角色已保存的目标点启动同坐标移动确认。真实场景进度和实际客户端操作分别由专项用例和实机验收覆盖。

在仓库根设置 `DNF110_PVF_PATH`、`DNF110_PROFILE_PATH` 和 `DNF110_MAINLINE_AUDIT`，最后一项为独立审计报告目录。定向运行：

```powershell
.\Tool\Commands\TEST.bat --group Client110MainlineAuditTests,Client110QuestDungeonRouteTests
```

射手专项另设隔离 MySQL 测试配置，再运行 `TEST.bat --suite full --group Client110ArcherMainlineMySql`。

全量审计可用多个独立测试进程分摊。各进程使用相同只读 PVF/Profile 与 `DNF110_MAINLINE_AUDIT`，设置一致的 `DNF110_MAINLINE_AUDIT_SHARDS`（总片数），以及不同的 `DNF110_MAINLINE_AUDIT_SHARD`（从 0 起算）。程序按任务 ID 排序分配，每片在 `shard-<编号>-of-<总数>` 中生成独立报告。使用同一个已构建的 Release 测试 DLL，并让各运行的 `--root` 指向独立测试工作目录，避免测试执行器的 `latest.json` 相互覆盖。合并时核对所有报告的 PVF/Profile 摘要、分片号、`ExpectedRows` 一致，并检查 `inventory.json` 的任务号无重复、总数等于 `ExpectedRows`。两个变量均未设置时，审计直接写单份报告。

## 按任务编号复核

通过 `Tool/Tests/Invoke-Client110MainlineAudit.ps1` 的 `-QuestId 3173,6210` 或进程变量 `DNF110_MAINLINE_AUDIT_IDS=3173,6210` 可只复核指定任务。定向模式补充材料交付、问答、演出、道具使用和击杀验证。报告中的 `Targeted` 标明是否按编号筛选。

清单使用各自满足前置条件的测试角色。已加载目标地图的战斗事务、模拟清房事件和从入口走完整张图属于不同的验证范围，应按每条任务的 `Submission` 判断。缺少决斗等级、胜点来源或活动副本的条目保留为待验证，不用客户端通用回调补齐进度。
