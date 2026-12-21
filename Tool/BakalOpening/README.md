# 110CN 巴卡尔困难模式二阶段 12 球开场

正殿从一阶段转到二阶段时，队伍需要重新加载房间，清除上一阶段残留的遮屏和相机对象。重载会丢失客户端原先的副本开场变量。配套服务端改为在建房前给入场队员发送临时标记，客户端脚本读取该标记，并保留邪龙对策武器的原有条件。

此工具只在本机从自备资源生成一个新的候选文件。它不会覆盖输入，不会改动游戏程序、启动器、数据库或联机配置。请勿将生成的文件、配套资源、个人配置或日志提交到仓库。

## 生成候选文件

需要与本次服务端改动配套的 110CN 资源、Python 3.11 或更高版本，以及[仓库现有 PVF 工具](../Festival2021/README.md)的 Python 依赖。请使用未安装本补丁的源文件。以下命令在仓库根目录运行，先把示例路径替换成自己的路径。输出目录应位于仓库外，且目标文件必须不存在。

```powershell
$source = '<原始 Script.pvf 路径>'
$sidecar = '<配套 sk.dat 路径>'
$profile = '<配套 Client110Profile.json 路径>'
$output = '<独立候选目录>\Script.pvf'
Get-FileHash -LiteralPath $source -Algorithm SHA256
python -B Tool/BakalOpening/build_candidate.py --source $source --sidecar $sidecar --profile $profile --output $output
if ($LASTEXITCODE -ne 0) { throw '生成失败，请保留原文件并核对资源版本。' }
Get-FileHash -LiteralPath $output -Algorithm SHA256
```

工具检查目标脚本摘要、原表达式、新引用和对策武器条件。仅替换 `etc_incoming_1.act` 中从 0 开始的第 104、261 个词元。生成时复用仓库的候选写入和回读校验，文件总长度可能改变。重复安装、未知脚本或字符串表不匹配时会拒绝生成。请勿通过修改校验值强行适配。

## 安装与还原

1. 在测试环境操作。全队退出游戏和启动器，停止相关服务端。分别备份原始资源、配套服务端版本和配置，记录原文件摘要。保留一份未改动的原件。
2. 部署包含本修复的服务端。使用现有资源部署流程，让服务端和全队客户端使用相同版本的候选文件及配套资源。若部署环境启用版本清单，按原流程更新清单并核对 SHA-256，一致后再启动。不要关闭版本校验。
3. 如需还原，先退出并停服，再把全队资源、服务端和配置一起恢复至备份版本，核对原始摘要后启动。不要在已修改文件上反复运行工具。
4. 出现不兼容、生成中断或校验失败时，不部署候选文件。重新生成请另选新路径。

## 验证

```powershell
python -B -m unittest discover -s Tool/BakalOpening -p "test_*.py" -v
dotnet build Server/tests/Serve100.Tests/Serve100.Tests.csproj -c Release
dotnet Server/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll --root Server --group Client110BakalRaidTests,Client110BakalRound2LifecycleTests,Client110BakalRound2BattleTests,Client110BakalRound2AuctionTests
```

实机验收时，先在困难模式启用邪龙对策武器，三人首次转入二阶段，核对所有入场队员能正常看到开场、解除遮屏并恢复操作。另测普通模式、未启用对策武器、撤退后重进和重复切图请求，确认不会额外触发开场。其他队伍应不受影响。自动测试只验证候选脚本和服务端行为，画面与机制仍需实机确认。
