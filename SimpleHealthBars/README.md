# Simple Health Bars（简单血条 · 1.0.3）

在《20 Minutes Till Dawn》里给每个活着的怪物头顶画一条**红色血条**。

## 装机和验证

1. `SimpleHealthBars.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：每只怪物头顶出现一条 6px 高的红色血条（半透明黑底槽），打怪时红条按 `当前 HP / 最大 HP` 缩短；怪物死亡 / 消失后血条跟着消失；回主菜单血条全部隐藏

## 文件清单

| 文件 | 是什么 |
|---|---|
| `SimpleHealthBars.dll` | 模组本体（1.0.3）：常驻 Overlay Canvas（sortingOrder -100）+ `HealthBarLayer`（每帧刷新，只在 CombatState 显示，跳过 Passive 物件）+ 血条对象池 |
| `SimpleHealthBars.cs` | 源码，命名空间 `SimpleHealthBars`，插件 GUID `com.lmaxrouter.mtd.simplehealthbars`，显示名 `Simple Health Bars` |
| `SimpleHealthBars.csproj` | 工程文件：只写 `<AssemblyName>SimpleHealthBars</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（全部取自原版运行时对象，不碰资产、不改游戏逻辑）

- **敌人清单**：`flanne.AIController` 的静态私有列表 `aiComponents`（`AIComponent.Register / UnRegister` 维护），只画 `activeInHierarchy` 且 `Health.HP > 0` 的
- **血量**：敌人 GameObject 上的 `flanne.Health`（`HP` / `maxHP`）
- **头顶位置**：敌人 `SpriteRenderer.bounds` 的顶边中点 → `Camera.main.WorldToScreenPoint` → 写到 Overlay Canvas 坐标（`屏幕像素 / canvas.scaleFactor`，底边中点对准精灵顶边 + 4px）
- **血条尺寸**：宽 = 精灵宽度 × 屏幕像素换算 × 0.8，夹在 30~140px；高 6px
- **绘制**：每帧从对象池取条复用，用不到的条隐藏；红条宽度 = 整条宽 × `HP / maxHP`
- **显示时机**：只在游戏 `GameController.CurrentState` 是 `CombatState`（正常战斗）时画；升级选卡（`PowerupMenuState`）、ESC 暂停（`PauseState`）、宝箱 / 恶魔交易 / 武器进化等状态整套收起（对象池里所有条 SetActive(false)）
- **排序**：canvas sortingOrder -100。实测调成 -100 也压不到游戏 UI 下面（游戏 UI 不是普通 0 序 Overlay，大概是相机空间 Canvas 或更小的排序值），所以防盖 UI 靠的是上面的状态开关

- **只画真敌人**：树、石头这类被动物件也在 `aiComponents` 里、也挂着 `Health`，但它们的 tag 里带 `Passive`——和游戏自己 `AIController.GetClosestAIPos` 的排除判据一样（`ai.tag.Contains("Passive")` 就跳过），不给它们画血条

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