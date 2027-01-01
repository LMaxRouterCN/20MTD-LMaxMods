# LMaxAutoGame / LMax的自动游戏模组

《20 Minutes Till Dawn》的自动托管模组（BepInEx 5 插件，目标框架 .NET Framework 4.6.2，版本 1.2.0）。

进入战斗后由模组直接驱动原版玩家状态机：自动走位、避开敌弹与障碍压力、瞄准带提前量并自动开火/换弹、自动确认升级选项；屏幕中间偏下显示「正在托管中」。**不注入虚拟键鼠**，托管期间保持系统鼠标指针可见且不锁定（关闭托管后恢复原版战斗内隐藏鼠标的行为）。

## 使用方式

1. 把 `LMaxAutoGame.dll` 放进游戏目录的 `BepInEx/plugins/`。
2. 进入任意战斗，默认自动开启托管（可在配置中改 `General.DefaultEnabled`）。
3. 局内按 **Ctrl + Alt + Space** 切换托管开/关：
   - 开启时显示「正在托管中」提示，并暂时接管移动、瞄准与开火；
   - 关闭时立刻把移动权交还玩家并停止自动开火，同时恢复开启托管前记录的原版自动瞄准（`autoAim`）状态。
4. 托管开启期间原版空格「自动瞄准」切换会被拦截，避免和 Ctrl+Alt+Space 冲突或误改原版 autoAim。

> 升级弹窗出现时会自动确认当前默认选项（直接调用原版 `PowerupMenu.OnConfirmClicked()`，不移动系统鼠标）；可在配置中把 `General.AutoSelectUpgrade` 设为 false 改回手动选择。ESC 暂停菜单仍由玩家手动处理。

## 行为概览

- **走位（1.2.0 共享求解器）**：走位逻辑抽到仓库共享源码 `Shared/BotSteeringCore.cs`，与联机模组的「人机」共用同一套纯函数求解器（无 Unity 组件/场景依赖，输出归一化移动方向）。在原有敌方弹幕弹道预测、敌人位置预测、绕最近敌人切向走位、出生点缰绳、安全时捡经验球的基础上，新增：
  - **理想射程带**：按最近敌人体表距离维持 `PreferredRange`（带 `RangeHysteresis` 滞回），能打到的前提下尽量远离敌人；最近敌人超出 `FireRange` 时不空放，改为接近。
  - **敌人稀疏方向**：对 `EnemyDensityRadius` 内敌人求加权远离向量并归一化（强度随最近敌人接近密度圈边界平滑衰减，避免在边界抖动），被多方向围住时优先往怪少的一侧挪。
  - **障碍物绕行**：把带 `Passive` 标签的被动 AI（如行走的树）纳入障碍表，径向推开并在朝障碍物方向移动时叠加切向绕开；不再把被动 AI 当成忽略项或敌人。
  - **爆炸/范围预警**：节流扫描 `HarmfulToPlayer` 标签、带该标签的 `Harmful` 组件、`EnemyAreaProjectile` 的落点预警，检测半径内直接远离；敌方弹幕按碰撞半径闪避。
  - 仅当联机兼容壳未启用（`activeAiCount == 0`）时才走旧的 `CoopTargetFeed` 反射桥，避免 0.7.1 影子 `AIComponent` 壳导致敌人/树重复收集。
- **撤退滞回**：最近敌人贴到 `RetreatStartDistance` 内时停止射击、利用原版 `IdleState` 满移速后撤；拉开到 `ResumeFireDistance` 以上恢复边打边走；连续后撤超过 `MaxRetreatTime` 仍被贴住时允许还击，防止被高速 Boss 贴死。
- **瞄准与开火**：选最近敌人，按自身武器弹速与目标速度计算提前量；通过原版 `IdleState ↔ ShootingState` 切换开火与停火，弹匣打空后交给原版 `ReloadState` 自动换弹，不在开火状态外残留 `gun.isShooting` 幽灵开火。
- **自动选升级**：升级菜单弹出后等待原版生成选项并显示面板，直接触发 `PowerupMenu.OnConfirmClicked()` 确认当前默认选项，不注入鼠标/键盘；在联机暂停同步下两端各自确认自己的升级。
- **联机客户端适配**：通过反射可选接入 `LMaxLanCoop.CoopTargetFeed`（未安装联机模组时零影响），把客户端同步到的敌人木偶作为走位/瞄准/开火目标，使联机客户端上的托管也能正常战斗。
- **鼠标自由**：托管开启时保持 `Cursor.visible = true` 且 `Cursor.lockState = None`，玩家切到另一个窗口/桌面时系统鼠标仍可见可用；关闭托管后在战斗场景内恢复原版隐藏鼠标。
- **提示**：IMGUI 直角底框 + 描边 + 右下阴影文字，字号按屏幕高度比例自适应；颜色、位置、文本、字号都可在配置中改。

## 配置

首次运行自动生成 `BepInEx/config/com.lmaxrouter.mtd.autogame.cfg`，所有数值加载时做范围钳制。

| 节 | 键 | 默认 | 说明 |
|---|---|---|---|
| `General` | `DefaultEnabled` | true | 进入新一局战斗时默认开启托管 |
| `General` | `AutoSelectUpgrade` | true | 托管时自动确认升级菜单默认选项（直接调用原版确认逻辑，不移动系统鼠标） |
| `Overlay` | `ShowOverlay` | true | 是否显示「正在托管中」提示 |
| `Overlay` | `Text` | 正在托管中 | 提示文字 |
| `Overlay` | `VerticalPosition` | 0.58 | 提示中心纵向位置（0=顶部，0.5=正中，1=底部） |
| `Overlay` | `FontScale` | 0.030 | 字号相对屏幕高度比例（1080p 约 32px） |
| `Overlay` | `TextColor` / `BackgroundColor` / `BorderColor` / `BackgroundAlpha` | `#E8F5E9` / `#0C1711` / `#7FB88A` / 0.55 | 提示配色 |
| `Movement` | `RetreatStartDistance` / `ResumeFireDistance` | 2.2 / 3.2 | 停止射击后撤与恢复射击的体表距离滞回 |
| `Movement` | `MaxRetreatTime` | 1.2 | 连续后撤超过该秒数仍拉不开时照常还击 |
| `Movement` | `EnemyAvoidPadding` / `EnemyAvoidStrength` / `EnemyPredictionTime` | 3.2 / 2.4 / 0.2 | 敌人排斥与预测参数 |
| `Movement` | `PreferredRange` / `RangeHysteresis` / `StandoffStrength` / `ApproachStrength` | 4.2 / 0.9 / 1.4 / 0.9 | 理想射程带（体表距离）、滞回区间、后撤与接近权重 |
| `Movement` | `EnemyDensityRadius` / `EnemyDensityStrength` | 7 / 1.1 | 敌人密度感知半径与朝稀疏方向移动的权重（边界平滑衰减） |
| `Movement` | `OrbitDistance` / `OrbitStrength` / `OrbitDirection` | 4.2 / 0.65 / 1 | 绕最近敌人的切向走位参数（方向 1=逆时针，-1=顺时针） |
| `Movement` | `ProjectileAvoidRadius` / `ProjectileClearance` / `ProjectileAvoidStrength` | 4.5 / 1.0 / 3.0 | 敌方弹幕检测半径、安全横向距离与闪避权重 |
| `Movement` | `ObstacleClearance` / `ObstacleAvoidPadding` / `ObstacleAvoidStrength` | 0.25 / 1.4 / 3.5 | 树木/被动障碍的最小间距、绕行距离带与规避权重 |
| `Movement` | `HazardClearance` / `HazardAvoidStrength` / `HazardScanInterval` | 0.35 / 4.0 / 0.06 | 爆炸/范围伤害危险区安全边距、规避权重与扫描间隔 |
| `Movement` | `TurnSharpness` / `StopDeceleration` | 12 / 10 | 转向平滑锐度与无意图时回零速度 |
| `Movement` | `LeashRadius` / `LeashReturnRange` / `LeashStrength` | 12 / 3 / 2.0 | 出生点缰绳：最大离开距离、满力度回拉范围与权重 |
| `Movement` | `PickupSeekRadius` / `PickupWeight` / `PickupMaxDanger` / `PickupScanInterval` | 8 / 0.8 / 0.25 / 0.35 | 安全时主动捡经验球的相关参数 |
| `Combat` | `FireRange` | 8.5 | 最近敌人体表距离不超过该值时才射击，超出时只接近不空放 |
| `Combat` | `StopFireWhenRetreating` | true | 后撤时停火换取原版满移速 |
| `Combat` | `EnableTargetLead` / `LeadFactor` / `MaxLeadTime` / `ProjectileSpeedFallback` | true / 0.9 / 0.35 / 25 | 提前量开关、比例、最大飞行时间与弹速兜底值 |
| `Debug` | `VerboseLog` | false | 输出走位/瞄准细节日志 |

## 文件结构

| 文件 | 说明 |
|---|---|
| `AutoGamePlugin.cs` | BepInEx 插件入口（主类 `AutoGamePlugin`，GUID `com.lmaxrouter.mtd.autogame`，版本 1.2.0）；Harmony 仅补一处：`ShootingCursor.OnAutoAimToggle` 前缀拦截 |
| `AutoGameSettings.cs` | 全部可调参数绑定、自播种与范围钳制（纯数据） |
| `AutoGameSteering.cs` | 共享求解器适配层：把 `AutoGameSettings` 填入 `BotSteeringParams` 并调用 `LMaxBotCore.BotSteering.Solve` |
| `AutoGameBot.cs` | 托管主控制器：场景/状态绑定、敌人/障碍/危险区/弹幕感知、联机目标桥、走位、瞄准写入、开火状态机切换、自动选升级、热键开关与输入释放 |
| `..\Shared\BotSteeringCore.cs` | 仓库共享源码（通过 csproj 链接编译）：`LMaxAutoGame` 与 `LMaxLanCoop` 人机共用的纯函数走位求解器 |
| `AutoGameHud.cs` | IMGUI「正在托管中」提示 |
| `LMaxAutoGame.csproj` | 工程文件（`AssemblyName=LMaxAutoGame`，额外引用 `UnityEngine.IMGUIModule`） |

## 构建与安装

```powershell
dotnet build 'LMaxAutoGame\LMaxAutoGame.csproj' -c Release --nologo
Copy-Item 'LMaxAutoGame\bin\Release\net462\LMaxAutoGame.dll' 'E:\!GAME\20 Minutes Till Dawn v1.0.3\BepInEx\plugins' -Force
```

## 已知限制

- 自动选升级固定确认当前菜单默认选项（不按流派/优先级挑选）；需要手动选时把 `General.AutoSelectUpgrade` 设为 false。
- ESC 暂停菜单、枪械进化菜单仍需手动操作。
- 直接驱动原版输入状态（`PlayerController.moveVec` 与 `ShootingCursor.cursorPosition`），未注入真实键鼠事件；因此不会触发任何外部按键监听类模组或工具。
