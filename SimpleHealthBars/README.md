# Simple Health Bars（简单血条 · 1.0.0）

在《20 Minutes Till Dawn》里给每个活着的怪物头顶画一条**红色血条**。

## 装机和验证

1. `SimpleHealthBars.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：每只怪物头顶出现一条 6px 高的红色血条（半透明黑底槽），打怪时红条按 `当前 HP / 最大 HP` 缩短；怪物死亡 / 消失后血条跟着消失；回主菜单血条全部隐藏

## 文件清单

| 文件 | 是什么 |
|---|---|
| `SimpleHealthBars.dll` | 模组本体：常驻 Overlay Canvas（sortingOrder 500）+ `HealthBarLayer`（每帧刷新）+ 血条对象池 |
| `SimpleHealthBars.cs` | 源码，命名空间 `SimpleHealthBars`，插件 GUID `com.lmaxrouter.mtd.simplehealthbars`，显示名 `Simple Health Bars` |
| `SimpleHealthBars.csproj` | 工程文件：只写 `<AssemblyName>SimpleHealthBars</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（全部取自原版运行时对象，不碰资产、不改游戏逻辑）

- **敌人清单**：`flanne.AIController` 的静态私有列表 `aiComponents`（`AIComponent.Register / UnRegister` 维护），只画 `activeInHierarchy` 且 `Health.HP > 0` 的
- **血量**：敌人 GameObject 上的 `flanne.Health`（`HP` / `maxHP`）
- **头顶位置**：敌人 `SpriteRenderer.bounds` 的顶边中点 → `Camera.main.WorldToScreenPoint` → 写到 Overlay Canvas 坐标（`屏幕像素 / canvas.scaleFactor`，底边中点对准精灵顶边 + 4px）
- **血条尺寸**：宽 = 精灵宽度 × 屏幕像素换算 × 0.8，夹在 30~140px；高 6px
- **绘制**：每帧从对象池取条复用，用不到的条隐藏；红条宽度 = 整条宽 × `HP / maxHP`
- **排序**：canvas sortingOrder 500，压过游戏世界，低于图鉴窗口（32760）和准星层（32767）

## 已知取舍

- 只做「显示」，不改任何伤害 / 血量逻辑
- 血条尺寸按敌人精灵包围盒宽度走，特别大 / 特别小的怪会夹在上限 / 下限；不做暴击闪白、伤害数字之类的花活（保持简单）