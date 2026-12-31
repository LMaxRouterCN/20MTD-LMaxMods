# Simple Health Bars（简单血条 · 1.4.0）

在《20 Minutes Till Dawn》里给每个活着的怪物头顶画一条**红色血条**。

## 装机和验证

1. `SimpleHealthBars.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：每只怪物头顶出现一条 6px 高的红色血条（半透明黑底槽），打怪时红条按 `当前 HP / 最大 HP` 缩短；怪物死亡 / 消失后血条跟着消失；回主菜单血条全部隐藏；升级选卡时血条仍然在，但**排在选卡面板下面**（不会被面板盖图案，也不盖面板）

## 文件清单

| 文件 | 是什么 |
|---|---|
| `SimpleHealthBars.dll` | 模组本体（1.4.0）：`HealthBarLayer`（世界空间按排序层/序号分组的合批 MeshRenderer，每帧重建血条四边形） |
| `SimpleHealthBars.cs` | 源码，命名空间 `SimpleHealthBars`，插件 GUID `com.lmaxrouter.mtd.simplehealthbars`，显示名 `Simple Health Bars` |
| `SimpleHealthBars.csproj` | 工程文件：只写 `<AssemblyName>SimpleHealthBars</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（全部取自原版运行时对象，不碰资产、不改游戏逻辑）

- **敌人清单**：`flanne.AIController` 的静态私有列表 `aiComponents`（`AIComponent.Register / UnRegister` 维护），只画 `activeInHierarchy` 且 `Health.HP > 0` 的（所有带 Health 的 AI 都画，不做 Passive 过滤）
- **联机影子敌人（1.4.0）**：若装了 `LMaxLanCoop`，房客端通过可选反射读取 `CoopSession._enemyPuppets`（仅 `Role=Client` 时），把没有 `AIComponent` 的影子木偶按其影子 `Health` 与 `SpriteRenderer` 接入同一套血条绘制；未安装联机模组时反射解析失败后每秒最多重试一次，不影响原版敌人
- **血量**：敌人 GameObject 上的 `flanne.Health`（`HP` / `maxHP`）
- **头顶位置**：敌人 `SpriteRenderer.bounds` 顶边中点再往上 `4px + 半条高`（按主相机正交尺寸换算成世界单位），血条直接摆在那个世界坐标
- **血条尺寸**：宽 = 精灵宽 × 0.8，夹在 30~140 屏幕像素换算的世界单位；高 6 屏幕像素
- **绘制（1.3.0）**：不再给每条血条创建 2 个 SpriteRenderer，而是按 `sortingLayerID / sortingOrder` 分组，把同组血条合并进一个 MeshRenderer；每帧重建可见血条四边形顶点，顶点色区分半透明黑底槽与红条，排序、位置、宽度、颜色与旧版一致，Renderer 数量从「2 × 敌人数」降到「排序组数」
- **性能（1.2.0 / 1.2.1）**：缓存主相机与每个敌人的 `Health` / `SpriteRenderer`，只在数值或排序变化时写 Transform / Renderer；屏幕外敌人跳过 Bounds 计算与顶点写入，回到屏幕内自动恢复
- **为什么是「世界空间」**：游戏的界面（HUD、升级选卡、ESC 暂停菜单…）挂在 **ScreenSpaceCamera** 画布（相机 `UICam`，CanvasScaler scaleFactor=2.4）上；ScreenSpaceOverlay 画布永远在所有相机之后绘制，所以 1.0.x 不管 `sortingOrder` 调多小都压不到游戏 UI 下面。改成世界空间后：主相机把场景画完 → UI 相机再把界面画在上面，血条天然在所有 UI 之下
- **树能盖住血条（1.1.2）**：血条不再固定 `sortingOrder = 30000`，按所属敌人 `SpriteRenderer` 的 `sortingLayerID / sortingOrder` 同步排序。底槽和红条用同一个排序序号，红条靠 `z = -0.01` 离相机更近来盖住底槽；敌人被树压到低层级时（例如 LMaxMonstersAndSpawning 钻树阶段），血条也一起被树挡住，敌人恢复排序后血条同步恢复
- **显示时机**：不再按游戏状态隐藏——升级选卡、ESC 暂停等界面出现时血条照常留在下面；切回主菜单 / 场景切换后敌人列表清空，血条自动全部隐藏

## 1.4.0 / 1.3.0 / 1.2.x 改了什么

- **1.4.0**：房客端联机影子敌人血条兼容（可选反射 `LMaxLanCoop.CoopSession._enemyPuppets`，与 AI 血条共用缓存/剔除/合批逻辑；未装 LMaxLanCoop 无影响）
- **1.3.0**：血条渲染改为按排序层/排序序号分组合批的 MeshRenderer（每帧重建四边形顶点，顶点色区分底槽与红条），消除每条血条 2 个 SpriteRenderer 的渲染器开销，画面与排序规则保持不变
- **1.2.0**：缓存 `Camera.main`、敌人 `Health` / `SpriteRenderer`；只在血量、宽度、排序变化时写 Transform / Renderer 属性
- **1.2.1**：屏幕外敌人剔除，不再对远离相机的敌人算 Bounds / 写顶点；回到屏幕内自动恢复

## 1.1.2（相对 1.1.1）改了什么

- **树会盖住血条**：血条排序从写死 `30000`（fill `30001`）改为跟随敌人精灵的 `sortingLayerID / sortingOrder`，底槽与红条同序号（红条靠 `z = -0.01` 盖住底槽）。脑怪在树后被树遮住时，头顶血条不再浮在树冠上面；钻出恢复排序后血条也恢复可见。没有 `SpriteRenderer` 可跟随的敌人仍退回 `30000`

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