# LMax Level Boosts（LMax 的等级增益 · 1.0.0）

在《20 Minutes Till Dawn》里，玩家每升一级（XP 攒满自动升级 / 弹出升级三选一的那一刻），**移速、射速、子弹伤害各再乘 105%（×1.05）**，可连乘叠加：第 N 级时这三项是基础值的 1.05^N 倍。

## 装机和验证

1. `LMaxLevelBoosts.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局，捡经验球升级：每次升级后移速、射速、伤害都比上一级高约 5%（打开武器面板看射速/伤害，或直接感受手感）；新开一局属性重置回正常

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxLevelBoosts.dll` | 模组本体（1.0.0）：`LevelBoostWatcher`（订阅 `PlayerXP.OnLevelChanged`，每次升级给三条属性加 ×1.05 倍率） |
| `LMaxLevelBoosts.cs` | 源码，命名空间 `LMaxLevelBoosts`，插件 GUID `com.lmaxrouter.mtd.levelboosts`，显示名 `LMax Level Boosts` |
| `LMaxLevelBoosts.csproj` | 工程文件：只写 `<AssemblyName>LMaxLevelBoosts</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（只动原版属性修正器，不碰资产、不改游戏逻辑）

- **升级事件**：`flanne.Player.PlayerXP` 的 `OnLevelChanged`（`UnityIntEvent`，`PlayerXP.GainXP` 里 `level + 1` 后触发；`Awake` 把初始 level 设为 1 时不触发，所以每次回调都是真的升了一级）
- **每局订阅**：`Update` 里通过 `PlayerController.Instance` 找玩家身上的 `PlayerXP`，是新实例就 `AddListener`（新开一局是一个新的 `PlayerXP`，自动换订阅；回主菜单 `PlayerController.Instance == null` 就清掉引用）
- **改哪三条属性**：`PlayerController.stats`（`flanne.StatsHolder`）里的 `StatType.MoveSpeed`（移速）、`StatType.FireRate`（射速）、`StatType.BulletDamage`（子弹伤害）。召唤伤害（`SummonDamage`）、召唤攻速（`SummonAttackSpeed`）没动
- **怎么乘 105%**：原版 `StatMod.Modify(x) = (x + flatBonus) × (1 + _multiplierBonus) × _multiplierReduction`；`_multiplierBonus` 是私有字段（反射读），`AddMultiplierBonus(delta)` 是公开方法。想让 `(1 + bonus)` 变成 `(1 + bonus) × 1.05`，传 `delta = (1 + bonus) × 0.05`——连乘，每级滚 5%
- **和其它强化词条的关系**：原版所有百分比强化都加在同一个 `_multiplierBonus` 上（线性相加），本模组的 ×1.05 是在「当前总倍率」上连乘，之后新拿的百分比词条仍按原版线性叠加，不会被本模组再乘一遍

## 已知取舍

- 「攻速」按原版语义取 `FireRate`（射速）；「伤害」取 `BulletDamage`（子弹伤害）
- 只响应 XP 升级；宝箱、恶魔交易、夏娜重掷等不触发
- 不写存档、不加 UI；卸掉 DLL 即完全恢复原版