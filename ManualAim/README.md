# Manual Aim（手动瞄准 · 1.1.0）

在《20 Minutes Till Dawn》里，**按住 Shift（左 / 右 Shift 都算）时，子弹散布 ×0.4（−60%）、移速 ×0.8（−20%）；松开立即还原**。拿来换一点精准度，代价是跑得慢一点。

- 散布消的是原版 `StatType.Spread`（`Gun.spread = stats[Spread].Modify(gunData.spread)` 读的那个）；移速消的是 `StatType.MoveSpeed`（`PlayerController.finalMoveSpeed` 读的那个）
- 按 ESC 暂停时保持现状（暂停里不动属性），点「继续」后按当时的 Shift 状态结算
- 进入战斗后：和原版一样在屏幕底部操作指引里多出一条「Shift (Hold)- 手动瞄准」

## 装机和验证

1. `ManualAim.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：按住 Shift 时子弹明显更聚、角色走得慢一点；松开恢复原样
3. 屏幕底部操作指引出现 `Shift (Hold)- 手动瞄准`（在原版三条右边，整排仍居中；暂停 / 离开战斗时跟着一起隐藏）
4. `Player.log` 里按住 / 松开各有一行 `[ManualAim] 手动瞄准按住：散布×0.4、移速×0.8` / `[ManualAim] 手动瞄准松开：还原` 可核对

## 文件清单

| 文件 | 是什么 |
|---|---|
| `ManualAim.dll` | 模组本体（1.1.0）：`ManualAimWatcher`（每帧读 Shift 状态切换两条属性的倍率）+ `HudHint`（底部操作指引注入）|
| `ManualAim.cs` | 源码，命名空间 `ManualAim`，插件 GUID `com.lmaxrouter.mtd.manualaim`，显示名 `Manual Aim` |
| `ManualAim.csproj` | 工程文件：只写 `<AssemblyName>ManualAim</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（只动原版属性修正器，不碰资产、不改游戏逻辑）

- **按键**：`UnityEngine.InputSystem.Keyboard.current` 的 `leftShiftKey.isPressed || rightShiftKey.isPressed`（用 Input System 而不是 `UnityEngine.Input`，和游戏本身同一套输入后端）
- **怎么乘 / 除**：原版 `StatMod.Modify(x) = (x + flatBonus) × (1 + _multiplierBonus) × _multiplierReduction`；`_multiplierBonus` 是私有字段（反射读总倍率），公开方法 `AddMultiplierBonus(delta)`。要「当前总倍率 × ratio」就传 `delta = (1 + bonus) × (ratio - 1)`——按住乘 0.4 / 0.8，松开乘倒数 1/0.4、1/0.8，精确可逆
- **和其它强化词条的关系**：和 `LMaxLevelBoosts` 同一套手法，在「当前总倍率」上乘 / 除，之后新拿的百分比词条仍按原版线性叠加，不会被本模组再乘一遍
- **不会和原版开火减速打架**：原版开火时的减速走 `PlayerController.moveSpeedMultiplier`（和 `MoveSpeed` 属性是相乘关系），两边互不干扰

### 底部操作指引怎么挂上去的

- 原版每条指引是 `Canvas/ControlsDisplay/KBMControls` 下的一格（`HorizontalLayoutGroup` 排版），比如 `AutoAimControls`：`Keybind`「Space」+ `HoldPrompt`「(Toggle)」+ `Dash`「-」+ `Action`「自动射击」
- 找到 `(Toggle)` 那一格，**整格克隆**到同一容器末尾（容器自己的布局组会把整排重新居中，暂停 / 切手柄隐藏也跟原版一致）
- 拆掉克隆体上会自动改字的组件：`KeybindDisplay`（每帧按动作刷新按键名）和 `TextLocalizerUI`（按语言刷新词条），再把三段字换成 `Shift` / `(Hold)` / `手动瞄准`
- 原版两侧文字右对齐，`(Toggle)` 换成更短的 `(Hold)` 后左端会右缩：按两者的实际字形宽度差把按键名右移补回，空隙和原版一致

## 已知取舍

- 只盯左右 Shift；改键位不影响本模组（它直接读物理键）
- 不写存档；卸掉 DLL 即完全恢复原版

## Changelog

- **1.1.0**：散布倍率 0.6 → **0.4**（−40% → −60%）；移速仍为 ×0.8
- **1.0.0**：首版，按住 Shift 散布 ×0.6、移速 ×0.8；底部操作指引新增一条