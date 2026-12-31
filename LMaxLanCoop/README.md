# LMaxLanCoop / LMax的局域网状态同步联机

《20 Minutes Till Dawn》的 2 人合作联机模组（BepInEx 5 插件，目标框架 .NET Framework 4.6.2，版本 0.3.0）。

采用**主机权威（listen server）+ 客户端薄表现层**：主机跑完整的原版游戏逻辑与刷怪，客户端只上报输入/开火请求并播放主机同步过来的世界快照。支持局域网直连或直连 IP（UDP）。

> 当前为常规模式 MVP：只同步原版角色与原版枪械的常规战斗；不保证与其它 LMax 模组（如 `LMaxMonstersAndSpawning` 的自定义刷怪）联机兼容。单机安装本模组不会改变原版行为（所有补丁仅在联机会话激活时生效）。

## 使用方式

1. 两台电脑都安装本模组（把 `LMaxLanCoop.dll` 放进各自游戏目录的 `BepInEx/plugins/`）。
2. 两边都进入一局常规战斗。
3. 主机按 **F8** 建房（开始监听 UDP 端口，默认 `47820`）。
4. 客户端先确认 `BepInEx/config/com.lmaxrouter.mtd.lancoop.cfg` 里的 `Network.ConnectAddress` 是主机的局域网 IP（或公网直连 IP），然后按 **F9** 加入。**主机开战后再按 F9 属于中途加入**：客户端会继承主机当前对局时间、等级经验与已选词条（按主机 build 补建）。
5. 左上角会出现深色联机状态面板，显示角色、阶段、对端/延迟/快照计数以及当前快捷键提示。**F10** 随时断开。
6. 客户端与主机失联（网络抖动/主机短暂超时）时：主机继续本局并回到监听状态等待重连；客户端在 `Network.ReconnectTimeout` 秒内自动重试握手，重连成功后继续同一局。主机按 F10 或离开战斗才会真正结束会话。

不想手动改配置时，也可以用命令行参数临时覆盖（不写回配置文件）：

```
MinutesTillDawn.exe --lmaxmp-port=47820 --lmaxmp-ip=192.168.1.10
```

## 同步内容（MVP）

- **移动与朝向**：客户端 20Hz 上报自己的位置/瞄准/最大生命，主机把客户端角色做成带受击盒的代理头像；其它表现（跑步/翻滚/枪械朝向）按原版精灵与瞄准角在两端各自播放。
- **敌人与弹体**：主机 15Hz 发送所有活跃敌人和弹体的池标签、位置、旋转、缩放；客户端用对象池木偶（`NetPuppet`）做指数平滑插值，不执行本地 AI。精灵蓝图从对象池模板/实例中拷贝 `SpriteRenderer`（不再误用 `activeInHierarchy` 过滤导致全变兜底圆点）。
- **自动托管联动**：导出只读静态桥 `LMaxLanCoop.CoopTargetFeed.CollectClientEnemyTargets`（仅用 `List<Vector3>/List<float>`），`LMaxAutoGame` 通过可选反射接入，使客户端托管也能看到主机同步的敌人并正常开火；两个模组之间没有编译期依赖。
- **场景重建保护**：会话记录开局时的战斗场景句柄，死亡后重试/重开关卡导致场景重建时会立刻结束旧会话；主机缓存客户端 Hello，代理体异常丢失时可按缓存重建，修复旧代理体随场景销毁后仍显示「联机中 / 客户端代理体未就绪」的问题。
- **开火**：客户端本地开火被 `ProjectileFactory.SpawnProjectile` 前缀拦截，改为向主机发可靠开火请求；主机用对应的原版子弹池（或按枪数据临时建池）真正生成子弹，因此伤害/命中/特效全部由主机裁定。
- **伤害与死亡**：主机给客户端代理做受击判定（1 秒无敌帧、护盾优先、复制原版标签与 `AIComponent.damageToPlayer` 规则）；代理掉血通过快照写回客户端本地 `PlayerHealth` 并触发受击反馈。任一玩家死亡或通关时广播 `RunEnded`，双方一起进入结算。
- **经验与升级**：主机拾取经验球（`XPPickup`）后把经验值可靠转发给客户端，客户端走原版 `PlayerXP.GainXP` 触发自己的升级选择；任一方打开升级弹窗时暂停状态双向同步，两边都选完才恢复。
- **暂停**：只有菜单级暂停（升级弹窗、暂停菜单等）联网同步；原版 `Pause(float)` 的受击顿帧/变形定格（`Minipause`）仍是本地手感，不同步。
- **共享动态镜头**：`CoopSharedCamera` 在 `LateUpdate` 把 `CameraRig` 世界锚点移到两名玩家中点，并按间距自适应放大 `orthographicSize`（上限 `Camera.SharedCameraMaxZoom`）；两玩家分开过远时临时停用 `PixelPerfectCamera` 避免它重算尺寸；单人/断线/会话结束时恢复原版镜头。
- **中途加入与追赶**：主机 `HandleHello` 只要在 `Listening` 阶段就接受新客户端；握手后补发 `SyncState` 可靠消息，携带主机等级、经验与 `_equippedPerks` 词条名；首次加入的客户端直接补齐等级经验（只刷 HUD，不触发升级弹窗轰炸）并按资源名重放主机已选词条。
- **断线重连**：主机 6 秒收不到包或收到 `Goodbye` 时不结束本局，而是销毁客户端代理、清掉对端带来的暂停并 `ClearRemoteKeepSocket()` 回到 `Listening`；客户端失联后保留本地世界与 UDP Socket，重置可靠层并在窗口期内重发 `Hello`；重连后重建主机头像并继续同一局（已选词条不重复叠加）。
- **可靠传输**：UDP 传输层对可靠消息做递增序号 + ack/120ms 重发 + 按序去重重排，避免 ack 丢失后的重发重复触发经验、开火等事件；状态快照走带序号的分片快照，只组装最新完整帧。
- **全枪型弹体池解析**：插件在 `TitleScreen`（标题界面）扫描 `GunMenu` 已加载的全部 `GunData` 缓存全枪型弹体目录（静态引用跨场景保活），战斗场景里再合并当前已加载 `GunData` 与 `Resources.LoadAll`；主机没选客户端那把枪时也能按 tag 可靠建池，不回退到主机自己的子弹外观。

## 已知限制 / 尚未覆盖

- 仅支持 2 人；不支持观战、主机迁房或 3 人以上。
- 客户端本地世界只抑制原版 `HordeSpawner` / `BossSpawner`；若主机或客户端还装了其它自定义刷怪模组，客户端本地仍可能出现其生成的怪物（建议联机时使用干净的原版 + 本模组环境）。
- 中途加入追赶会复制主机的已选词条与等级经验，但不会复制主机枪械进化/当前枪型，客户端仍使用自己在开局选择的枪。
- 通关结算、长时间对局只做过自动化初步验证；真实双机跨设备（防火墙、局域网发现）需要手动实测。

## 配置

首次运行自动生成 `BepInEx/config/com.lmaxrouter.mtd.lancoop.cfg`：

| 节 | 键 | 默认 | 说明 |
|---|---|---|---|
| `Network` | `Port` | 47820 | UDP 监听/连接端口（主机监听、客户端连接） |
| `Network` | `ConnectAddress` | 127.0.0.1 | 客户端要连接的主机 IP 或局域网地址 |
| `Network` | `SnapshotRate` | 15 | 主机每秒发送状态快照次数（5～60） |
| `Network` | `InputRate` | 20 | 客户端每秒上传输入次数（5～60） |
| `Network` | `AutoReconnect` | true | 客户端失联后是否在同一局内自动重连 |
| `Network` | `ReconnectTimeout` | 15 | 客户端自动重连最长尝试窗口（秒，3～120） |
| `Camera` | `SharedCamera` | true | 联机时镜头跟随两名玩家中点并按距离拉远；关闭则保持原版单人镜头 |
| `Camera` | `SharedCameraPadding` | 1.8 | 共享镜头在两人外围预留的世界单位边距（0～10） |
| `Camera` | `SharedCameraMaxZoom` | 1.75 | 共享镜头相对原版 `orthographicSize` 的最大放大倍数（1～4） |
| `UI` | `ShowHud` | true | 是否显示左上角联机状态面板与按键提示 |

命令行覆盖：`--lmaxmp-port=`、`--lmaxmp-ip=`、`--lmaxmp-auto=host|client`（最后一个是隐藏的自动化测试入口，正常游玩不用管）。

## 文件结构

| 文件 | 说明 |
|---|---|
| `LanCoopPlugin.cs` | BepInEx 插件入口（主类 `LanCoopPlugin`，GUID `com.lmaxrouter.mtd.lancoop`，版本 0.3.0）、配置绑定、标题界面全枪型目录抓取、F8/F9/F10 的 IMGUI 状态面板、隐藏自动测试脚本 `AutoTestPilot` |
| `CoopSharedCamera.cs` | 共享动态镜头：`LateUpdate` 移动 `CameraRig` 锚点到两人中点、自适应缩放并协调 `PixelPerfectCamera` |
| `CoopTargetFeed.cs` | 面向其他模组的只读目标桥 `CoopTargetFeed`（静态方法，仅暴露 BCL 集合类型），供 `LMaxAutoGame` 可选反射接入 |
| `NetTransport.cs` | `UdpPeer` 传输层：非阻塞单线程 poll；可靠消息（递增 ID + ack/重发 + 按序交付去重）、快消息（输入）、分片快照组装最新完整帧 |
| `CoopSession.cs` | 联机会话核心状态机：`CoopRole None/Host/Client`、`CoopPhase Idle/Listening/Connecting/Active/Failed`；握手、中途加入 SyncState 追赶、断线自动重连、15Hz 快照发送/应用、20Hz 输入上报、开火请求、共享 XP、结算广播、全枪型弹体池解析 |
| `CoopVisuals.cs` | 精灵蓝图（只拷贝 SpriteRenderer 数据，不实例化预制体脚本）、木偶池 `PuppetPool`、平滑插值组件 `NetPuppet` |
| `CoopProxyAvatar.cs` | 主机侧客户端代理头像：本地实拍精灵克隆、`GunRoot` 随瞄准旋转、复制碰撞体/刚体与 `CoopProxyHurtbox` 受击盒 |
| `CoopPatches.cs` | Harmony 补丁与 `CoopPause` 暂停闸门（开火拦截、客户端跳过本地刷怪/计时/碰撞、死亡与通关广播、XP 转发、主机 `AIController.FixedUpdate` 替换目标选择、暂停同步等） |
| `LMaxLanCoop.csproj` | 工程文件：`AssemblyName=LMaxLanCoop`，额外引用 `UnityEngine.IMGUIModule` |
| `tools/hidden_desktop_launch.py` | Windows 隐藏桌面启动器：用于在独立不可见桌面上自动双开测试，不占用当前桌面 |

## 构建与安装

```powershell
dotnet build 'LMaxLanCoop\LMaxLanCoop.csproj' -c Release --nologo
Copy-Item 'LMaxLanCoop\bin\Release\net462\LMaxLanCoop.dll' 'E:\!GAME\20 Minutes Till Dawn v1.0.3\BepInEx\plugins' -Force
```

## 自动化双开测试（开发用）

准备两份只装 `LMaxLanCoop.dll` 的隔离游戏副本（例如 `D:\Documents\game\LMaxLanCoopTest\Host` 与 `Client`），然后用隐藏桌面启动器分别以主机/客户端身份启动：

```powershell
python 'LMaxLanCoop\tools\hidden_desktop_launch.py' 'D:\Documents\game\LMaxLanCoopTest\Host\MinutesTillDawn.exe' 'D:\Documents\game\LMaxLanCoopTest\Host' 'LMaxCoopHostDesk' '--lmaxmp-auto=host' '--lmaxmp-auto-keepalive' '--lmaxmp-port=47909'
python 'LMaxLanCoop\tools\hidden_desktop_launch.py' 'D:\Documents\game\LMaxLanCoopTest\Client\MinutesTillDawn.exe' 'D:\Documents\game\LMaxLanCoopTest\Client' 'LMaxCoopClientDesk' '--lmaxmp-auto=client' '--lmaxmp-auto-keepalive' '--lmaxmp-ip=127.0.0.1' '--lmaxmp-port=47909'
```

`AutoTestPilot` 会自动进战斗、建房/加入、两端分别走到不同位置并持续开火，`--lmaxmp-auto-keepalive` 还会把主机玩家血量拉高并自动跳过双方的升级弹窗，用来验证输入同步、代理位置/血量、开火请求与升级暂停同步。额外隐藏测试参数：客户端加 `--lmaxmp-auto-reconnect` 会在第 6 秒模拟断网 7 秒验证主机回监听+自动重连；客户端加 `--lmaxmp-auto-far` 会走到远处验证共享镜头缩放；`--lmaxmp-auto-viamenu` 会先经 `TitleScreen` 再进战斗以验证全枪型弹体目录抓取（日志输出 `gunPools=ok/total`）。日志在各自 `BepInEx/LogOutput.log` 中以 `[AutoTest]` / `[LMaxLanCoop]` 开头，约 40 秒后自动退出。

## 实现原理简述

- **主机权威**：只有主机推进世界（敌人 AI、弹体、伤害、刷怪、计时、结算）；客户端本地的 `HordeSpawner`/`GameTimer`/`PlayerHealth.CheckCollision` 在会话激活时被跳过，世界由主机快照替换。
- **主机侧 AI 目标替换**：原版 `AIController.FixedUpdate` 的私有目标字段通过反射/`FieldRefAccess` 访问，在主机激活时让每个敌人选择“主机玩家 / 客户端代理体”中更近的一个作为追击目标。
- **客户端开火拦截**：`ProjectileFactory.SpawnProjectile` 前缀把客户端本地玩家的开火转成 `FireRequest` 可靠消息；主机解析到对应池后调用原版 `SpawnProjectile` 生成子弹，因此两端看到的弹体由同一份主机快照同步。
- **快照木偶**：客户端不跑敌人/弹体脚本，只从精灵蓝图建对象池里的表现木偶，收到快照后对位置/旋转做平滑插值；池里没有对应模板时生成一个圆点兜底精灵。
- **暂停闸门**：`CoopPause` 用 `LocalPaused / PeerPaused` 合并暂停语义，`PauseController.Pause()`/`UnPause()` 补丁只在“本地发起的菜单暂停”时发可靠 `Pause` 消息；`ApplyingRemote` 防回声；原版 `Pause(float)` 的顿帧重载通过 `MiniPauseArmed/MiniPauseActive` 标记排除在联网同步之外。
- **可靠消息按序去重**：`UdpPeer` 给可靠消息编号，接收端缓存乱序包、按 `_recvNextReliableId` 连续交付，ack 丢失后的重发包只补 ack 不重复执行业务；`Hello`/`Welcome` 握手包开启新会话时重置接收序号。
