# Auto Fire（自动开火 · 1.1.1）

在《20 Minutes Till Dawn》里，**按一下 Ctrl（左 / 右 Ctrl 都算）＝ 持续按住鼠标左键（一直开火），再按一下 Ctrl ＝ 松开（停火）**——对游戏来说和真的按住左键一模一样：开火节奏、停顿、自动换弹、开火时减速全都走原版「Fire」动作同一条路径。开着自动开火照样可以正常用 WASD 移动、按其它键，互不干扰。

- 进入战斗后：和原版一样在屏幕底部操作指引里多出一条「Ctrl (Toggle)- 自动开火」（提示词是 `(Toggle)`，因为它是开关不是按住）
- 按 ESC 暂停时 Ctrl 不响应；离开战斗（回主菜单 / 结算）时开关自动归零、模拟按住立刻松开
- 开关只在本局内有效，每次进战斗从 OFF 开始

## 装机和验证

1. `AutoFire.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：按一下 Ctrl 开始一直开火（手可以离开鼠标左键），再按一下 Ctrl 停火；开着自动开火时按 WASD 移动、跳、捡东西，开火都不能断
3. 屏幕底部操作指引出现 `Ctrl (Toggle)- 自动开火`（在原版三条右边，整排仍居中；暂停 / 离开战斗时跟着一起隐藏）
4. `Player.log` 里每次切开关有一行 `[AutoFire] Ctrl 切换：自动开火 ON（持续按住左键）` / `[AutoFire] Ctrl 切换：自动开火 OFF`；进战斗时有一行 `[AutoFire] Fire 动作绑定模拟键：已有=False …` 可核对

## 文件清单

| 文件 | 是什么 |
|---|---|
| `AutoFire.dll` | 模组本体（1.1.1）：`AutoFireWatcher`（Ctrl 按下沿翻转开关，开关 ON 期间每帧把「真实键盘按住的键 + ScrollLock」合并后推给真实键盘）+ `HudHint`（底部操作指引注入）|
| `AutoFire.cs` | 源码，命名空间 `AutoFire`，插件 GUID `com.lmaxrouter.mtd.autofire`，显示名 `Auto Fire` |
| `AutoFire.csproj` | 工程文件：只写 `<AssemblyName>AutoFire</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（不改游戏逻辑、不改脚本、无 Harmony 补丁）

- 原版开火读的是 Input System 输入动作 **`Fire`**：`IdleState` 订阅 `Fire.performed` → `ShootingState`，`ShootingState` 订阅 `Fire.canceled` → 回 `IdleState`，`ReloadState` 订阅 `Fire.started`；按住左键时 `Fire` 的读值持续为 1
- 进战斗时给 `Fire` 动作补一条绑定 `<Keyboard>/scrollLock`（ScrollLock 平常没人按，不会和游戏按键冲突；已存在不重复加）
- 开关 ON 期间，**每帧**把「`Keyboard.current` 上当前按着的真实按键 + 强制加上 ScrollLock」合并成一份 `KeyboardState`，用 `InputSystem.QueueStateEvent` 推给真实键盘设备：
  - 真实键盘本来就是 `PlayerInput` 的配对设备，`Fire` 的绑定控件一直包含它的 `scrollLock`，推一次 ScrollLock = 按住左键 → `Fire=1`、`performed`；
  - 真实键盘每来一次新按键事件（按 / 松 WASD 等）都会把整份键盘状态覆盖掉（那一帧没有 ScrollLock，`Fire` 会被清 0）；下一帧合并推送把 ScrollLock 和当前按着的键一起补回去，开火立刻续上，移动键（Move 动作读的 W/A/S/D）也照常生效
- 开关 OFF / 离开局内时推一份「只有真实按键、剥掉 ScrollLock」的状态，立刻松手停火
- Ctrl 用 `Keyboard.current.leftCtrlKey / rightCtrlKey` 的 `wasPressedThisFrame` 做按下沿翻转（左右 Ctrl 都算，同一帧两个都按只算一次）

### 为什么不用虚拟键盘（1.1.0 的坑）

1.1.0 用 `InputSystem.AddDevice<Keyboard>()` 加了一块虚拟键盘来“按住”ScrollLock。实测 `PlayerInput` 会把**最后使用的设备**配对成自己的设备：虚拟键盘一被推状态就被配对（`playerInput.devices` 换成虚拟键盘），真实键盘一按键又切回真实键盘，`Fire` 的绑定控件随之被重解析回真实键盘（`<Keyboard>/scrollLock` 只解析到配对键盘的控件），虚拟键盘直接出局——表现就是“开着自动开火时一按移动键开火就没了/乱套”。1.1.1 改为直接推真实键盘，配对设备始终是真实键盘，不存在被顶掉的问题。

### 底部操作指引怎么挂上去的

- 原版每条指引是 `Canvas/ControlsDisplay/KBMControls` 下的一格（`HorizontalLayoutGroup` 排版），比如 `AutoAimControls`：`Keybind`「Space」+ `HoldPrompt`「(Toggle)」+ `Dash`「-」+ `Action`「自动射击」
- 找到 `(Toggle)` 那一格，**整格克隆**到同一容器末尾（容器自己的布局组会把整排重新居中，暂停 / 切手柄隐藏也跟原版一致）
- 拆掉克隆体上会自动改字的组件：`KeybindDisplay`（每帧按动作刷新按键名）和 `TextLocalizerUI`（按语言刷新词条），再把字换成 `Ctrl` / `(Toggle)` / `自动开火`（提示词和原版一样长，位置不用调）
- 节点名 `LMaxHint_AutoFire`，和 ManualAim 的 `LMaxHint_ManualAim` 各用各的，互不覆盖

## 已知取舍

- 模拟键用的是 ScrollLock：万一真实键盘去按 ScrollLock 也会被当成开火（正常游戏不会去按它）；自动开火 ON 时每次按 / 松其它键的那 1 帧 `Fire` 会被真实事件清一下再被下一帧补上（实测移动、开火都正常）
- 只覆盖键盘鼠标玩家：如果切手柄用，`PlayerInput` 会把配对设备换成手柄，自动开火会失效
- 不写存档；卸掉 DLL 即完全恢复原版

## Changelog

- **1.1.1**：修「开着自动开火时一按真实键盘（WASD 等）开火就断」——避开 `PlayerInput` 的配对设备切换，改用真实键盘合并推送（真实按键 + ScrollLock）；不再创建虚拟键盘
- **1.1.0**：Ctrl 从「按住」改成**开关**（按一下持续按住左键、再按一下松开）；用虚拟键盘 + `<Keyboard>/scrollLock` 模拟按住；底部指引提示词改为 `(Toggle)`
- **1.0.0**：首版，Fire 动作加左右 Ctrl 绑定（按住 Ctrl = 按住左键）；底部操作指引新增一条