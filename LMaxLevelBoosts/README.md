# LMax Level Boosts（LMax 的等级增益 · 1.2.0）

在《20 Minutes Till Dawn》里，**玩家的等级每比上一级大一级（升级），移速、射速、子弹伤害就再乘 102%（×1.02）；降级就除回去**。

- 等价说法：第 N 级时，这三项是「不含本模组时」数值的 1.02^(N-1) 倍
- 例：10 级 → 20 级 = 连乘 1.02^10 ≈ 1.219 倍；20 级 → 10 级 = 连除回来，回到 1.02^9

1.2.0 起：**按 ESC 暂停时，角色左边会出现一个信息框**（与游戏自己的暂停菜单左右对称，带向左弹出的动画）：

```
LMaxLevelBoosts
倍率:×1.02/级
等级:n
移速:×n        当前<当前数值>
攻速:×n        当前<当前数值>
伤害:×n        当前<当前数值>
```

- 三条属性行右侧的 **整段「当前<n>」右对齐**（「当前」两字跟着数值一起贴右边，不是只有数字右对齐）
- 「当前数值」：移速 = `PlayerController.finalMoveSpeed`；攻速 = `1 / gun.shotCooldown`（和武器面板「射速」同口径）；伤害 = `gun.damage`
- 离开暂停状态（继续 / 选项 / 多重能力 / 放弃）就收起；每次暂停重新显示时重算当前数值、重播弹出动画

## 装机和验证

1. `LMaxLevelBoosts.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局，捡经验球升级：每升一级移速、射速、伤害比上一级高 2%；等级降回去时数值跟着降回去；新开一局属性重置回正常
3. 升级 / 降级瞬间 `Player.log` 里有一行 `[LMaxLevelBoosts] 等级 X -> Y，移速/射速/子弹伤害倍率 ×0.98…/1.02…` 可核对
4. 按 ESC：角色左边弹出信息框（游戏暂停菜单在角色右边，两边大致对称）；点「继续」后框消失，再按 ESC 框带弹出动画重新出现，数值是当前等级 / 当前属性

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxLevelBoosts.dll` | 模组本体（1.2.0）：`LevelBoostWatcher`（每帧比对 `PlayerXP.level` 与上次等级，按差值连乘 / 连除 1.02 倍率）+ `LevelBoostPanel`（ESC 暂停时的信息框）|
| `LMaxLevelBoosts.cs` | 源码，命名空间 `LMaxLevelBoosts`，插件 GUID `com.lmaxrouter.mtd.levelboosts`，显示名 `LMax Level Boosts` |
| `LMaxLevelBoosts.csproj` | 工程文件：只写 `<AssemblyName>LMaxLevelBoosts</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（只动原版属性修正器，不碰资产、不改游戏逻辑）

- **等级来源**：`flanne.Player.PlayerXP` 的 `level` 属性（每局一个实例，挂在玩家身上；初始 1 级）
- **升降级都管**：不用 `OnLevelChanged` 事件（它只在 `GainXP` 升级时触发，降级不发），改成 `Update` 里每帧比对 `xp.level` 与 `lastLevel`，差值 `step = level - lastLevel`：升 n 级 `ratio = 1.02^n`，降 n 级 `ratio = 1.02^-n`
- **每局跟踪**：`Update` 里通过 `PlayerController.Instance` 找玩家的 `PlayerXP`，新实例只记下当前等级当基准（开局 1 级不补乘）；回主菜单 `PlayerController.Instance == null` 就清引用
- **改哪三条属性**：`PlayerController.stats`（`flanne.StatsHolder`）里的 `StatType.MoveSpeed`（移速）、`StatType.FireRate`（射速）、`StatType.BulletDamage`（子弹伤害）。召唤伤害（`SummonDamage`）、召唤攻速（`SummonAttackSpeed`）没动
- **怎么乘 / 除**：原版 `StatMod.Modify(x) = (x + flatBonus) × (1 + _multiplierBonus) × _multiplierReduction`；`_multiplierBonus` 是私有字段（反射读总倍率），公开方法 `AddMultiplierBonus(delta)`。要「当前总倍率 × ratio」就传 `delta = (1 + bonus) × (ratio - 1)`——升级连乘、降级连除，精确可逆
- **和其它强化词条的关系**：原版所有百分比强化都加在同一个 `_multiplierBonus` 上（线性相加），本模组的倍率是在「当前总倍率」上乘 / 除，之后新拿的百分比词条仍按原版线性叠加，不会被本模组再乘一遍

### ESC 暂停信息框怎么挂上去的

- Harmony 补丁挂在 `flanne.Core.PauseState.Enter` / `Exit` 的 Postfix 上：进暂停显示、离暂停隐藏
- 框建在自己的一块 `ScreenSpaceOverlay` Canvas 上（`sortingOrder = 32755`），天然盖在游戏 UI（ScreenSpaceCamera 画布）之上，但**在升级图鉴（LMaxCodex 的 32760）下面**——图鉴打开时本框被压在后面；暂停时 `Time.timeScale = 0`，所以动画走 `Time.unscaledDeltaTime`
- **位置不硬编码**：`PauseState.Enter` 执行完时游戏暂停菜单（继续 / 选项 / 多重能力 / 放弃）已经 Show，拿它的 `RectTransform` 四角转屏幕像素，**以屏幕中线为轴镜像**到左边，垂直方向与暂停菜单同一水平带——暂停菜单在角色右边，本框就落在角色左边，换分辨率 / 相机偏移都自动跟着走
- **向左弹出**：`SlideOutLeft` 组件在 `OnEnable` 时把 `anchoredPosition` 从「最终位置右移 56px」用到最终位置（easeOutBack，0.26s，带一点过冲再弹回）

## 已知取舍

- 「攻速」按原版语义取 `FireRate`（射速）；「伤害」取 `BulletDamage`（子弹伤害）
- 只盯 XP 等级；宝箱、恶魔交易、夏娜重掷等不触发
- 面板只读不改任何游戏状态；不写存档；卸掉 DLL 即完全恢复原版

## Changelog

- **1.2.0**：新增 ESC 暂停信息框（角色左边、与暂停菜单镜像对称、向左弹出动画；倍率 / 等级 / 移速·攻速·伤害的 ×倍率与右对齐的整段「当前<数值>」；图层在升级图鉴下面）
- **1.1.0**：每级倍率 1.05 → **1.02**；从「只在升级时乘」改成「盯等级差」：升级乘 1.02^n、降级除 1.02^n（连乘连除，可逆）；去掉 `OnLevelChanged` 订阅
- **1.0.0**：首版，每升一级移速 / 射速 / 子弹伤害 ×1.05