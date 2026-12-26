# LMax Level Boosts（LMax 的等级增益 · 1.1.0）

在《20 Minutes Till Dawn》里，**玩家的等级每比上一级大一级（升级），移速、射速、子弹伤害就再乘 102%（×1.02）；降级就除回去**。

- 等价说法：第 N 级时，这三项是「不含本模组时」数值的 1.02^(N-1) 倍
- 例：10 级 → 20 级 = 连乘 1.02^10 ≈ 1.219 倍；20 级 → 10 级 = 连除回来，回到 1.02^9

## 装机和验证

1. `LMaxLevelBoosts.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局，捡经验球升级：每升一级移速、射速、伤害比上一级高 2%；等级降回去时数值跟着降回去；新开一局属性重置回正常
3. 升级 / 降级瞬间 `Player.log` 里有一行 `[LMaxLevelBoosts] 等级 X -> Y，移速/射速/子弹伤害倍率 ×0.98…/1.02…` 可核对

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxLevelBoosts.dll` | 模组本体（1.1.0）：`LevelBoostWatcher`（每帧比对 `PlayerXP.level` 与上次等级，按差值连乘 / 连除 1.02 倍率） |
| `LMaxLevelBoosts.cs` | 源码，命名空间 `LMaxLevelBoosts`，插件 GUID `com.lmaxrouter.mtd.levelboosts`，显示名 `LMax Level Boosts` |
| `LMaxLevelBoosts.csproj` | 工程文件：只写 `<AssemblyName>LMaxLevelBoosts</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（只动原版属性修正器，不碰资产、不改游戏逻辑）

- **等级来源**：`flanne.Player.PlayerXP` 的 `level` 属性（每局一个实例，挂在玩家身上；初始 1 级）
- **升降级都管**：不用 `OnLevelChanged` 事件（它只在 `GainXP` 升级时触发，降级不发），改成 `Update` 里每帧比对 `xp.level` 与 `lastLevel`，差值 `step = level - lastLevel`：升 n 级 `ratio = 1.02^n`，降 n 级 `ratio = 1.02^-n`
- **每局跟踪**：`Update` 里通过 `PlayerController.Instance` 找玩家的 `PlayerXP`，新实例只记下当前等级当基准（开局 1 级不补乘）；回主菜单 `PlayerController.Instance == null` 就清引用
- **改哪三条属性**：`PlayerController.stats`（`flanne.StatsHolder`）里的 `StatType.MoveSpeed`（移速）、`StatType.FireRate`（射速）、`StatType.BulletDamage`（子弹伤害）。召唤伤害（`SummonDamage`）、召唤攻速（`SummonAttackSpeed`）没动
- **怎么乘 / 除**：原版 `StatMod.Modify(x) = (x + flatBonus) × (1 + _multiplierBonus) × _multiplierReduction`；`_multiplierBonus` 是私有字段（反射读总倍率），公开方法 `AddMultiplierBonus(delta)`。要「当前总倍率 × ratio」就传 `delta = (1 + bonus) × (ratio - 1)`——升级连乘、降级连除，精确可逆
- **和其它强化词条的关系**：原版所有百分比强化都加在同一个 `_multiplierBonus` 上（线性相加），本模组的倍率是在「当前总倍率」上乘 / 除，之后新拿的百分比词条仍按原版线性叠加，不会被本模组再乘一遍

## 已知取舍

- 「攻速」按原版语义取 `FireRate`（射速）；「伤害」取 `BulletDamage`（子弹伤害）
- 只盯 XP 等级；宝箱、恶魔交易、夏娜重掷等不触发
- 不写存档、不加 UI；卸掉 DLL 即完全恢复原版

## Changelog

- **1.1.0**：每级倍率 1.05 → **1.02**；从「只在升级时乘」改成「盯等级差」：升级乘 1.02^n、降级除 1.02^n（连乘连除，可逆）；去掉 `OnLevelChanged` 订阅
- **1.0.0**：首版，每升一级移速 / 射速 / 子弹伤害 ×1.05