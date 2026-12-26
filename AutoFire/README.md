# Auto Fire（自动开火 · 1.1.0）

在《20 Minutes Till Dawn》里，**按一下 Ctrl（左 / 右 Ctrl 都算）＝ 持续按住鼠标左键（一直开火），再按一下 Ctrl ＝ 松开（停火）**——对游戏来说和真的按住左键一模一样：开火节奏、停顿、自动换弹、开火时减速全都走原版「Fire」动作同一条路径。

- 进入战斗后：和原版一样在屏幕底部操作指引里多出一条「Ctrl (Toggle)- 自动开火」（提示词是 `(Toggle)`，因为它是开关不是按住）
- 按 ESC 暂停时 Ctrl 不响应；离开战斗（回主菜单 / 结算）时开关自动归零、模拟按住松开
- 开关只在本局内有效，每次进战斗从 OFF 开始

## 装机和验证

1. `AutoFire.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：按一下 Ctrl 开始一直开火（手可以离开鼠标左键），再按一下 Ctrl 停火；按住 Ctrl + WASD 可以边走边打
3. 屏幕底部操作指引出现 `Ctrl (Toggle)- 自动开火`（在原版三条右边，整排仍居中；暂停 / 离开战斗时跟着一起隐藏）
4. `Player.log` 里每次切开关有一行 `[AutoFire] Ctrl 切换：自动开火 ON（持续按住左键）` / `[AutoFire] Ctrl 切换：自动开火 OFF`；进战斗时有一行 `[AutoFire] 已建虚拟键盘 …` 和 `[AutoFire] Fire 动作绑定模拟键：已有=False …` 可核对

## 文件清单

| 文件 | 是什么 |
|---|---|
| `AutoFire.dll` | 模组本体（1.1.0）：`AutoFireWatcher`（Ctrl 按下沿翻转开关，驱动虚拟键盘按住 / 松开模拟键）+ `HudHint`（底部操作指引注入）|
| `AutoFire.cs` | 源码，命名空间 `AutoFire`，插件 GUID `com.lmaxrouter.mtd.autofire`，显示名 `Auto Fire` |
| `AutoFire.csproj` | 工程文件：只写 `<AssemblyName>AutoFire</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（不改游戏逻辑、不改脚本、无 Harmony 补丁）

- 原版开火读的是 Input System 输入动作 **`Fire`**：`IdleState` 订阅 `Fire.performed` → `ShootingState`，`ShootingState` 订阅 `Fire.canceled` → 回 `IdleState`，`ReloadState` 订阅 `Fire.started`；按住左键时 `Fire` 的读值持续为 1
- 「持续按住左键」= 让 `Fire` 一直保持按下状态。做法是给 Input System 加一块**虚拟键盘**（`InputSystem.AddDevice<Keyboard>("LMaxAutoFireKeyboard")`，不和真实键盘抢 `Keyboard.current`：建完若被抢就 `MakeCurrent()` 让真实键盘当回 current），
  只给 `Fire` 动作补一条专属于它的绑定 `<Keyboard>/scrollLock`（ScrollLock 平常没人按，不会和游戏按键冲突）
- 开关 ON：`InputSystem.QueueStateEvent(虚拟键盘, new KeyboardState(Key.ScrollLock))` → 虚拟键盘「按住 ScrollLock」且状态一直保持 → `Fire` 读值一直为 1；OFF：发一个空的 `KeyboardState()` → 全松开 → `Fire.canceled` → 停火
- Ctrl 用 `Keyboard.current.leftCtrlKey / rightCtrlKey` 的 `wasPressedThisFrame` 做按下沿翻转（左右 Ctrl 都算，同一帧两个都按只算一次）
- 每次进战斗（新的 `PlayerController`）：检查并补上 `Fire` 的模拟键绑定（已存在不重复加），开关归 OFF、松开模拟键
- 之前 1.0.0 的「按住 Ctrl」是把 `<Keyboard>/leftCtrl` / `rightCtrl` 直接绑到 `Fire` 上，1.1.0 改成开关后不再这么做（绑定只存在于运行时内存，重启游戏即清）

### 底部操作指引怎么挂上去的

- 原版每条指引是 `Canvas/ControlsDisplay/KBMControls` 下的一格（`HorizontalLayoutGroup` 排版），比如 `AutoAimControls`：`Keybind`「Space」+ `HoldPrompt`「(Toggle)」+ `Dash`「-」+ `Action`「自动射击」
- 找到 `(Toggle)` 那一格，**整格克隆**到同一容器末尾（容器自己的布局组会把整排重新居中，暂停 / 切手柄隐藏也跟原版一致）
- 拆掉克隆体上会自动改字的组件：`KeybindDisplay`（每帧按动作刷新按键名）和 `TextLocalizerUI`（按语言刷新词条），再把字换成 `Ctrl` / `(Toggle)` / `自动开火`（提示词和原版一样长，位置不用调）
- 节点名 `LMaxHint_AutoFire`，和 ManualAim 的 `LMaxHint_ManualAim` 各用各的，互不覆盖

## 已知取舍

- 模拟键用的是 ScrollLock：万一真实键盘按了 ScrollLock 也会被当成开火（正常游戏不会去按它）；虚拟键盘设备只在第一次进战斗时建一块
- 不写存档；卸掉 DLL 即完全恢复原版

## Changelog

- **1.1.0**：Ctrl 从「按住」改成**开关**（按一下持续按住左键、再按一下松开）；改用虚拟键盘 + `<Keyboard>/scrollLock` 模拟按住，不再把 Ctrl 绑到 `Fire`；底部指引提示词改为 `(Toggle)`
- **1.0.0**：首版，Fire 动作加左右 Ctrl 绑定（按住 Ctrl = 按住左键）；底部操作指引新增一条