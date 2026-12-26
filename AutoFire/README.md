# Auto Fire（自动开火 · 1.0.0）

在《20 Minutes Till Dawn》里，**按住 Ctrl（左 / 右 Ctrl 都算）就等于按住鼠标左键开火；松开 Ctrl 就停火**——走的是原版「Fire」动作同一条输入路径，所以开火节奏、停顿、自动换弹、开火时减速全和按住左键一模一样。

- 进入战斗后：和原版一样在屏幕底部操作指引里多出一条「Ctrl (Hold)- 自动开火」
- 绑定是加在内存里的输入动作上，每次进战斗（新的 `PlayerController`）都会检查并补上，重启游戏不用手动配置

## 装机和验证

1. `AutoFire.dll` → 游戏目录 `BepInEx/plugins/`
2. 进一局：按住 Ctrl 应该和按住左键一样连续开火，松开停火；按住 Ctrl + WASD 可以边走边打
3. 屏幕底部操作指引出现 `Ctrl (Hold)- 自动开火`（在原版三条右边，整排仍居中；暂停 / 离开战斗时跟着一起隐藏）
4. `Player.log` 里进战斗时有一行 `[AutoFire] Fire 动作加 Ctrl 绑定：left 已有=False right 已有=False 绑定总数=5 actionEnabled=True` 可核对

## 文件清单

| 文件 | 是什么 |
|---|---|
| `AutoFire.dll` | 模组本体（1.0.0）：`AutoFireWatcher`（进战斗给 `Fire` 动作加 Ctrl 绑定）+ `HudHint`（底部操作指引注入）|
| `AutoFire.cs` | 源码，命名空间 `AutoFire`，插件 GUID `com.lmaxrouter.mtd.autofire`，显示名 `Auto Fire` |
| `AutoFire.csproj` | 工程文件：只写 `<AssemblyName>AutoFire</AssemblyName>`；公共引用都在仓库根 `Directory.Build.props` |

## 原理（不改游戏逻辑、不改脚本）

- 原版开火读的是 Input System 输入动作 **`Fire`**：`IdleState` 订阅 `Fire.performed` → `ShootingState`，`ShootingState` 订阅 `Fire.canceled` → 回 `IdleState`，`ReloadState` 订阅 `Fire.started`；按住左键时 `Fire` 的读值持续为 1
- 所以只要拿 `PlayerController.playerInput.actions` → `FindAction("Fire")`，对它 **`AddBinding("<Keyboard>/leftCtrl")` / `AddBinding("<Keyboard>/rightCtrl")`**，按住 Ctrl 等价于按住左键，不用 Harmony 打任何补丁
- 绑定前先遍历 `fire.bindings` 查 Ctrl 是否已存在（同一份 actions 资产被复用时不会重复添加）
- 没有 Harmony 补丁：`Awake` 建 `DontDestroyOnLoad` 物体挂 `AutoFireWatcher`，`Update` 里 `PlayerController.Instance` 换了实例（新的一局）就检查一次绑定

### 底部操作指引怎么挂上去的

- 原版每条指引是 `Canvas/ControlsDisplay/KBMControls` 下的一格（`HorizontalLayoutGroup` 排版），比如 `AutoAimControls`：`Keybind`「Space」+ `HoldPrompt`「(Toggle)」+ `Dash`「-」+ `Action`「自动射击」
- 找到 `(Toggle)` 那一格，**整格克隆**到同一容器末尾（容器自己的布局组会把整排重新居中，暂停 / 切手柄隐藏也跟原版一致）
- 拆掉克隆体上会自动改字的组件：`KeybindDisplay`（每帧按动作刷新按键名）和 `TextLocalizerUI`（按语言刷新词条），再把三段字换成 `Ctrl` / `(Hold)` / `自动开火`
- 原版两侧文字右对齐，`(Toggle)` 换成更短的 `(Hold)` 后左端会右缩：按两者的实际字形宽度差把按键名右移补回，空隙和原版一致
- 节点名 `LMaxHint_AutoFire`，和 ManualAim 的 `LMaxHint_ManualAim` 各用各的，互不覆盖

## 已知取舍

- 直接给 `Fire` 加的绑定不会写回游戏的按键设置界面（只在本局运行时生效；改键位界面里看不到 Ctrl 这一条）
- 不写存档；卸掉 DLL 即完全恢复原版

## Changelog

- **1.0.0**：首版，Fire 动作加左右 Ctrl 绑定；底部操作指引新增一条