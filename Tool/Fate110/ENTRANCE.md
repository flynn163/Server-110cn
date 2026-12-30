# 恢复命运的抉择Ⅱ入口及欧贝斯七种材料礼盒

需要 Python 3.11 或更高版本及 [Festival2021](../Festival2021/README.md) 使用的 `cryptography`。在仓库根目录运行合成测试，无需游戏资源。

```powershell
python -X utf8 Tool/Fate110/test_entrance.py
```

## 准备输入

自行准备匹配的 110CN PVF 及同目录的 `sk.dat`。工具根据输入包的 SHA-256 选择步骤。礼盒沿用首版商品的账号限购和印章价格，使用对应材料的图标。具体数量见[活动规则](../../Docs/Modules/Fate.md)。

| 输入 | SHA-256 | 构建步骤 |
|---|---|---|
| 110CN 原版 | `e988ae05f854962153607ce203a126f6c52fcc65e5dc3ca92e5d89ee9771ebd6` | 恢复四张索引、两张赛丽亚地图上的欧贝斯和 43 件活动物品的有效期，再更新七件商品 |
| 入口首版 | `1864b7518661098051412d3f98277a89c152447f4a3be3a354121752909767ea` | 只更新七件商品 |

其他输入，包括已应用本更新的版本，均停止构建。此范围仅用于离线制作候选包。服务端独立核对实际加载的活动资源。使用未登记入口的原包时活动关闭，登记不全或礼盒版本混用时拒绝加载。

## 生成候选包

将 `$source` 设为自备 PVF 的路径。下面的命令在相同目录建立新文件，原包与 `sk.dat` 保持不变。输出文件或报告已存在时请使用新路径。

```powershell
$profile = 'Server/Data/Client110Profile.json'
$folder = Split-Path -Parent (Resolve-Path -LiteralPath $source)
$output = Join-Path $folder 'FateShop.pvf'
$report = Join-Path $folder 'FateShop.json'
python -X utf8 Tool/Fate110/entrance.py $source $profile $output $report
```

每一步均回读变更成员。核对报告中 `steps` 各步的 `replacements` 数量，原版为 49 和 7，首版仅有 7。两条路径得到的最终活动内容应一致。工具只生成候选及报告，未安装到客户端或服务端。

继续制作活动文字或猎犬修复时，将上一步的输出用作下一步输入。保留可回退的原包，最终包须在客户端与服务端同步使用。已持有的首版礼盒仅在原脚本摘要及其他模板字段匹配时按新版开启，购买记录和已使用物品不重置。

## 实机抽测

用 100 至 110 级角色在赛丽亚房间向欧贝斯接取第一条引导，进入营地找露西尔继续第二条。检查返回位置、两处欧贝斯的共享限购和印章余额，再核对新旧礼盒开出的材料与说明是否一致。
