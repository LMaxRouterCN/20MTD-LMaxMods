# LMax Info Panel（LMax 的信息面板 · 1.0.1）

在《20 Minutes Till Dawn》里，**战斗 HUD 最上面那条等级条（`Level n`）的右边，实时显示当前的经验倍率：`经验倍率×n`**。

- 位置：原版 `Canvas/HUDPanel/LevelDisplay`（就是显示 `Level 1` 的那块）的右边，间距 24 画布单位；跟着 HUD 一起显示 / 隐藏（进局才出现，回主菜单 / 结算自然消失）
- 数值：`PlayerXP.xpMultiplier`（`StatMod`）的当前倍率，即 `xpMultiplier.Modify(1f)`，每帧读一次、变了才改字
  - 例：夏娜「快速学习」+40% → `经验倍率×1.4`；难度词条的 XP 削减（`ReduceXPModifier`，`AddMultiplierReduction(1 − xpReduction)`）也会乘进去
  - **符文「成长」注意**：游戏描述文字写「+4%/阶」，但原版 `GrowthRune` 预制体上 `xpMultiplierPerLevel` 的序列化值实际是 **0.02**（+2%/阶），`Init` 里就是 `AddMultiplierBonus(xpMultiplierPerLevel × level)`——所以 5 阶成长实际给 +10%（`经验倍率×1.1`，不是 1.2）。面板显示的是游戏真正生效的倍率（`GainXP` 用的同一个 `Modify`）
  - 没有任何加成时是 `经验倍率×1`
  - 格式 `0.###`（不补多余的 0；与 `LMaxLevelBoosts` 面板的倍率显示同一套格式）
- 样式：字体、字号（原版 `Label` 的 17）、颜色（`#F5D6C1`）、材质都直接取原版 `Level` 标签的 TMP 设置；中文走 TMP 自带回退字体
- 不改游戏逻辑、不改任何资产、无 Harmony 补丁；不写存档；卸掉 DLL 即完全恢复原版

## 装机和验证

1. `LMaxInfoPanel.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：屏幕最上面应该显示 `Level 1  经验倍率×1`（符文 / 难度带经验加成时是对应的数，例如带了 +10% 就是 `×1.1`）
3. 拿到经验加成（如夏娜「快速学习」）或经验削减后，数字立刻跟着变
4. `Player.log` 里有一行 `[LMaxInfoPanel] 经验倍率文本已挂到 LevelDisplay 右侧（原版标签字号=17 …）` 可核对

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxInfoPanel.dll` | 模组本体（1.0.1）：`XPMultiplierDisplay`（找 HUD 的 `LevelDisplay` → 挂一个自己的 TMP 文本 → 每帧刷新倍率）|
| `LMaxInfoPanel.cs` | 源码，命名空间 `LMaxInfoPanel`，插件 GUID `com.lmaxrouter.mtd.infopanel`，显示名 `LMax Info Panel` |
| `LMaxInfoPanel.csproj` | 工程文件：只写 `<AssemblyName>LMaxInfoPanel</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理

- **经验倍率从哪来**：`flanne.Player.PlayerXP.GainXP(amount)` 里是 `xp += xpMultiplier.Modify(amount)`；`StatMod.Modify(x) = (x + _flatBonus) × (1 + _multiplierBonus) × _multiplierReduction`。原版从不给 `xpMultiplier` 加 flat（只有 `AddMultiplierBonus` / `AddMultiplierReduction`），所以 `Modify(1f)` 就是纯倍率
- **哪些东西会改它**：`AddToXPMultiplierAction`（夏娜「快速学习」`xpMultiplier=0.4`）、`GrowthRune`（符文「成长」`xpMultiplierPerLevel × level`，字段实测 0.02）、`ReduceXPModifier`（难度词条的 XP 削减，`AddMultiplierReduction(1 − xpReduction)`）；这些都是对同一个 `StatMod` 的即时修改，读字段就实时同步，不需要挂钩任何事件
- **怎么挂进 HUD**：战斗场景 `level1` 的层级是 `Canvas / HUDPanel / LevelDisplay`（`LevelDisplay` 下面有 `Label`「Level」和 `LvlValue`「n」，`LvlValue` 上的 `SetTMPToInt` 负责把等级数字写进去，宽度固定 80）。本模组在 `LevelDisplay` 底下新建 `LMaxXPMultiplier` 节点：锚点 / 枢轴贴在 `LevelDisplay` 的右上角（锚点 (1,1)、枢轴 (0,1)、anchoredPosition `(24, 0)`），高度和 `LevelDisplay` 一样、垂直居中——所以 `LevelDisplay` 的排版变化、升级动画、HUD 整体隐藏都会自动带上它
- **显隐**：节点是 `HUDPanel` 的子物体，`HUDPanel` 的 `CanvasGroup` / 场景销毁会自然带走它；`PlayerController.Instance == null`（不在局内）时什么也不做
- **样式克隆**：创建时从 `LevelDisplay/Label` 的 `TMP_Text` 抄 `font` / `fontSharedMaterial` / `fontSize`（17）/ `color`；对齐用 `Left`（本版本 TMP 的枚举里 `Left` = 垂直居中 + 水平左对齐；1.0.0 用的 `MidlineLeft` 按字体中线对齐，看起来比 `Level n` 偏低），`overflowMode = Overflow` + `extraPadding` 防止 `×` 这类字形被行框裁掉

## 已知取舍

- 显示的是「经验获取倍率」整体系数（含全部加成 / 削减的合并结果），不逐条拆分来源
- 只认 `Canvas/HUDPanel/LevelDisplay` 这条原版层级（兜底会从原版 `TimerUI` 的父节点找 `LevelDisplay`）；如果游戏以后改了 HUD 名字，需要跟着改常量
- 文本节点固定在 `LevelDisplay` 右侧 24 单位，超长倍率（例如很多位小数）向右展开，不和 `Level` / 等级数字重叠

## Changelog

- **1.0.1**：`LMaxXPMultiplier` 与 `LevelDisplay` 的间距 `Gap` 6 → 24（往右挪开，别贴着 `Level n`）；对齐 `MidlineLeft` → `Left`（垂直居中 + 左对齐；之前按字体中线对齐，实际看着比 `Level n` 偏低、像下对齐）
- **1.0.0**：初版，在 `LevelDisplay` 右侧显示 `经验倍率×n`