# TomeOfGlassNoInstantKill（玻璃之书不再秒杀）· 1.0.1

一个独立的 BepInEx 插件：把《20 Minutes Till Dawn》里**玻璃之书（Tome of Glass）**的负面效果从「受到任何伤害立即死亡」改成「**受到的伤害 ×5**」。正面效果（造成的所有伤害双倍）不变。

## 效果

| 场景 | 原版 | 装了本插件 |
|---|---|---|
| 带着玻璃之书挨打 | 立刻死亡（`KillPlayerAction` → `AutoKill()`，hp 直接归零） | 不秒杀；这一下伤害 ×5，正常扣血，血量到 0 才死 |
| 词条描述 | 闪避几率上限 -100%<br>造成的所有伤害都是双倍。但受到任何伤害会立即死亡。 | 闪避几率上限 -100%（保留不动）<br>造成的所有伤害都是双倍。但受到的伤害变为 5 倍。 |
| 不带玻璃之书 | 一切照旧 | 一切照旧（补丁只在装备了玻璃之书时生效） |

识别方式不依赖语言文本：全图鉴 167 个词条里只有玻璃之书的词条带 `KillPlayerAction`，有它就是玻璃之书。

## 三个补丁

1. `PlayerHealth.TakeDamage` Prefix：装备了玻璃之书时 `damage *= 5`
2. `KillPlayerAction.Activate` Prefix：装备了玻璃之书时直接跳过（不再 `AutoKill`）
3. `Powerup.get_description` Postfix：**只替换描述里「受到任何伤害会立即死亡」那一句**为「受到的伤害变为 5 倍」（中文简体 / 繁体 / 英文三套），原版 `get_description` 在描述前面自动拼的数值行（闪避几率上限 -100%<br>，带颜色标签）原样保留。1.0.1 修正：之前整段覆盖 `__result`，把闪避 -100% 那一行吞了

## 装机

1. `TomeOfGlassNoInstantKill.dll` → 游戏目录 `BepInEx/plugins/`
2. 进游戏，在升级里拿到「玻璃之书」后故意挨一下：应掉血而不是直接死；图鉴里该词条描述应显示「但受到的伤害变为 5 倍。」

## 文件清单

| 文件 | 是什么 |
|---|---|
| `TomeOfGlassNoInstantKill.cs` | 源码：`TomeUtil` + 3 个 Harmony 补丁 |
| `TomeOfGlassNoInstantKill.csproj` | 工程文件：只写 `<AssemblyName>TomeOfGlassNoInstantKill</AssemblyName>`；`net462`、游戏目录 `MTDGameDir`（默认 `E:\!GAME\20 Minutes Till Dawn v1.0.3`）和全部引用都在仓库根 `Directory.Build.props` |
| `bin\Debug\net462\TomeOfGlassNoInstantKill.dll` | 编译产物（0 警告 0 错误） |

插件信息：GUID `com.lmaxrouter.mtd.tomeofglass.noinstantkill`，显示名 `Tome of Glass - No Instant Kill`，版本 `1.0.0`，类 `TomeOfGlassPlugin`。

## 重建

仓库根 `20MTD-LMaxMods\` 下：`dotnet build LMaxMods.sln -c Debug`（或只编本包 `dotnet build TomeOfGlassNoInstantKill\TomeOfGlassNoInstantKill.csproj`）→ `TomeOfGlassNoInstantKill\bin\Debug\net462\TomeOfGlassNoInstantKill.dll`