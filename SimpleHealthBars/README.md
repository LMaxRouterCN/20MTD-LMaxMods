# Simple Health Bars（简单血条 · 1.1.1）

在《20 Minutes Till Dawn》里给每个活着的怪物头顶画一条**红色血条**。

## 装机和验证

1. `SimpleHealthBars.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：每只怪物头顶出现一条 6px 高的红色血条（半透明黑底槽），打怪时红条按 `当前 HP / 最大 HP` 缩短；怪物死亡 / 消失后血条跟着消失；回主菜单血条全部隐藏；升级选卡时血条仍然在，但**排在选卡面板下面**（不会被面板盖图案，也不盖面板）

## 文件清单

| 文件 | 是什么 |
|---|---|
| `SimpleHealthBars.dll` | 模组本体（1.1.1）：`HealthBarLayer`（世界空间 SpriteRenderer，每帧刷新）+ 血条对象池 |
| `SimpleHealthBars.cs` | 源码，命名空间 `SimpleHealthBars`，插件 GUID `com.lmaxrouter.mtd.simplehealthbars`，显示名 `Simple Health Bars` |
| `SimpleHealthBars.csproj` | 工程文件：只写 `<AssemblyName>SimpleHealthBars</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（全部取自原版运行时对象，不碰资产、不改游戏逻辑）

- **敌人清单**：`flanne.AIController` 的静态私有列表 `aiComponents`（`AIComponent.Register / UnRegister` 维护），只画 `activeInHierarchy` 且 `Health.HP > 0` 的（所有带 Health 的 AI 都画，不做 Passive 过滤）
- **血量**：敌人 GameObject 上的 `flanne.Health`（`HP` / `maxHP`）
- **头顶位置**：敌人 `SpriteRenderer.bounds` 顶边中点再往上 `4px + 半条高`（按主相机正交尺寸换算成世界单位），血条直接摆在那个世界坐标
- **血条尺寸**：宽 = 精灵宽 × 0.8，夹在 30~140 屏幕像素换算的世界单位；高 6 屏幕像素
- **绘制**：世界空间里的两个 `SpriteRenderer`（半透明黑底槽 + 红条，共用一张 4×4 纯白 Sprite，长宽用 `localScale` 表示世界单位）；每帧从对象池取条复用，用不到的条隐藏；红条宽度 = 整条宽 × `HP / maxHP`
- **为什么是「世界空间」**：游戏的界面（HUD、升级选卡、ESC 暂停菜单…）挂在 **ScreenSpaceCamera** 画布（相机 `UICam`，CanvasScaler scaleFactor=2.4）上；ScreenSpaceOverlay 画布永远在所有相机之后绘制，所以 1.0.x 不管 `sortingOrder` 调多小都压不到游戏 UI 下面。改成世界里的 `SpriteRenderer` 后：主相机把场景画完 → UI 相机再把界面画在上面，血条天然在所有 UI 之下；世界内用 `sortingOrder = 30000`（fill 30001）排在敌人精灵之上
- **显示时机**：不再按游戏状态隐藏——升级选卡、ESC 暂停等界面出现时血条照常留在下面；切回主菜单 / 场景切换后敌人列表清空，血条自动全部隐藏

## 1.1.1（相对 1.1.0）改了什么

- **删掉 1.0.3 的 Passive 过滤**：不再跳过 tag 带 `Passive` 的物件，所有挂在 `aiComponents` 里、有 `Health` 且血值大于 0 的 AI 都画血条

## 1.1.0（相对 1.0.3）改了什么

- **血条改成世界空间 SpriteRenderer**：不再用常驻 Overlay Canvas，从根上解决「血条盖在升级选卡 UI 上面」——Overlay 永远画在游戏 UI（ScreenSpaceCamera 画布）之上，只有回世界空间才能在 UI 之下又在敌人之上
- **删掉 1.0.2 的 CombatState 门控**：不再隐藏血条（升级选卡、ESC 暂停时血条仍在选卡面板 / 暂停菜单下面），`GameController` 缓存与 `using flanne.Core / UnityEngine.UI` 一并移除
- 视觉保持原样：6 屏幕像素高、半透明黑底槽 + 红条、底边离精灵顶边 4 像素、宽 30~140 像素夹取；红条按 HP 比例从左往右缩
- 1.0.3 的「跳过 tag 带 Passive 的被动物件」保留

## 1.0.3（相对 1.0.2）改了什么

- **不再给树等被动物件画血条**：之前每个 `aiComponents` 里带 `Health` 的物体都会画，结果战斗画面里 4 棵树头顶也飘着红条，很突兀。现在 `LateUpdate` 里照抄游戏自己的排除判据 `ai.tag.Contains("Passive")`，被动物件直接跳过

## 1.0.2（相对 1.0.1）改了什么

- **真正修掉血条显示在升级选卡 UI 上面**：1.0.1 只把 sortingOrder 调到 -100 没用——Overlay 血条层仍然排在游戏 UI 上面。现在改成按游戏状态显示：`LateUpdate` 里取 `GameController.CurrentState`，只有 `CombatState`（正常战斗）才画血条，升级选卡（`PowerupMenuState`）等其它状态直接跳到隐藏循环把血条全套收起
- 顺带覆盖：ESC 暂停（`PauseState`）、宝箱（`ChestState`）、恶魔交易（`DevilDealState`）、武器进化、协同界面、死亡结算等所有非战斗状态期间血条都不显示
- `GameController` 用 `FindObjectOfType` 找一次缓存，场景切换销毁后自动重找

## 1.0.1（相对 1.0.0）改了什么

- sortingOrder 500 → -100（本意是把血条垫到游戏 UI 之下；实测无效，见 1.0.2，实际起作用的是 1.0.2 的状态开关）

## 已知取舍

- 只做「显示」，不改任何伤害 / 血量逻辑
- 血条尺寸按敌人精灵包围盒宽度走，特别大 / 特别小的怪会夹在上限 / 下限；不做暴击闪白、伤害数字之类的花活（保持简单）