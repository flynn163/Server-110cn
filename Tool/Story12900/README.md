# 主线 12900：贝里科蒂斯路西法开场修复

剧情开场 13021 会隐藏索引 1 的真正路西法，然后把剧情演员移走、将真 Boss 移至 (894, 278)。原开场在最后一次移位后没有显示真 Boss 的动作。在配对的 110CN 原生客户端中，补上该动作后路西法恢复主动攻击。

修复只在最后一次移位后插入一个 `[OBJECT VISIBLE]` / `[VISIBLE] 1` 行为，复用同章演出 13029 已有的语法，不改变索引、位置、对白、前序演出、死亡演出、尾声、攻击脚本、阵营、奖励或存档。不接入运行时，不改客户端程序。仓库不包含游戏资源、配套文件、配置或真实运行输出。

## 生成与验证

需要 Python 3.11+ 和与 [已有 PVF 离线工具](../Festival2021/README.md) 配套的依赖。仅使用自行合法取得、与输入摘要匹配的原版资源及配套文件。从仓库根运行：

```powershell
python Tool/Story12900/repair_luciferre.py `
  --source '<原始 Script.pvf>' --sidecar '<配套 sk.dat>' `
  --profile '<配套 Client110Profile.json>' `
  --output '<新的候选 Script.pvf>' --receipt '<可选的新收据.json>'

python -m unittest discover -s Tool/Story12900 -p 'test_*.py' -v
python -m unittest discover -s Tool/Festival2021 -p 'test_*.py' -v
```

仅接受已验证的原档与目标/供体脚本；不匹配时停止。候选必须用新路径，打包器负责写入后回读与不覆盖发布。对已修的脚本重复执行显示 `ALREADY_FIXED`，不会写任何文件，也不会二次插入。用隔离客户端验证时，配套的服务端与客户端应使用同一候选 PVF；回退只需恢复各自保存的原配套资源。
