# LMaxLanCoop / LMax的局域网状态同步联机

《20 Minutes Till Dawn》的合作联机模组（BepInEx 5 插件，目标框架 .NET Framework 4.6.2，版本 0.8.6，联机协议 v12）。

采用**主机权威（listen server）+ 客户端薄表现层**：主机跑完整的原版游戏逻辑与刷怪，客户端只上报输入/开火请求并播放主机同步过来的世界快照。支持同一局域网自动发现房间，也支持直连 IP（UDP）。人数不设上限，实际能开多少人由主机性能决定。

> 联机兼容说明：联机时只同步原版角色、原版枪械与房主世界里的怪物。`LMaxMonstersAndSpawning` 的自定义无尽怪物只绑定森林地图（`PF_EndlessForestMap`）：选择“无限模式 + 森林”时可随房主世界正常出现；选择“无尽 + 神庙/南瓜地”时地图由标准图合成，只跑原版无尽循环，不会触发自定义无尽怪物。单机安装本模组不会改变原版玩法行为（所有 Harmony 补丁只在联机会话激活时生效）；0.8.4 起单人既不执行联机目录扫描，也不长期持有联机资源强引用；标题页仍保留“多人游戏”入口与第 1 页的单人/多人分区外观（进入联机的必要 UI，属于有意的界面改造）。

## 使用方式（0.4.1 多人游戏大厅）

1. 两边电脑都安装本模组（把 `LMaxLanCoop.dll` 放进各自游戏目录的 `BepInEx/plugins/`），并确认 Windows 防火墙允许游戏使用 UDP 端口（默认游戏端口 `47820`、房间发现端口 `47821`）。
2. 进入游戏，选完角色和枪后，原版的三模式选择框会被一个更大的线框框住并标注“单人游戏”，右边多出一个“多人游戏”按钮。
3. 点“多人游戏”（再点一次可取消，点任意单人模式也会取消），再点原版“开始游戏”进入多人模式选择页；选模式 → 开始 → 选地图 → 开始，进入 **多人游戏大厅**。房主的大厅会自动创建并出现在其他玩家的房间列表里；其他人也要先进到自己的大厅，右侧“局域网中的房间”就会列出该房间，**双击房间**即可加入。
4. 大厅布局：
   - 左上大标题“多人游戏大厅”，右上绿色 `IP:端口` 为当前大厅地址。
   - 左侧顶部只读显示“模式 / 地图”；下方是玩家列表：`[主]` 标记房主，依次是玩家名、改名按钮（只有自己那行有）、头像、人物、武器、准备框。0.8.0 起人机行显示 `[人机] 人机N`，房主视角在人机行准备框左侧有“移除”按钮；房主大厅在玩家列表末尾多一个“添加人机”按钮（最多 `Bot.MaxCount` 个，默认 3）。
   - 准备框默认已准备（√），点击可取消/恢复。改名按钮打开“修改玩家名”弹窗，输入后点“确定”。
   - 右侧“局域网中的房间”列出扫描到的房间：房主名、头像、人物·武器、模式、地图、人数，双击加入。
   - 右下“开始游戏”只给房主：至少 2 人且全员准备后按钮变亮可点；左下“返回”回到地图选择页。
   - 大厅里可随时在右侧找其他房间，双击加入会成为新房客。
5. 对局规则：
   - 地图与模式听房主的；房客本地不刷怪，看到的怪物全部按房主世界同步。0.8.3 起普通怪的刷怪区由主机按“房主 + 每个存活房客”的位置分别结算，房客跑远后身边仍有普通怪；Boss 与模组 Boss/环境排期依然只跟房主位置。
   - 地上的经验/红心/蓝心全场只有一份，谁先碰到归谁；每个人的经验、等级、血量、武器、人物互相独立。
   - 玩家血量归零不会立刻结束对局，而是原地变成尸体、不可移动；存活的队友站到尸体上会增长救援条，满了之后以 1 点血复活，**掉 5 级并清空已选升级**。
   - 房主点击“退出/离开战斗”会立即结束整局，所有房客一起收到对局结束。
   - 房客主动退出或离开战斗会留下没有救援条的尸体；房客掉线则保留离线尸体并等待重连，超时未回到主机侧会变成离线灰尸体。
   - 房客断线/主动退出后，用同一个 `playerId` 重连或重新加入，会在原地以退出前的状态（等级、经验、血量、武器、已选词条）复活。
6. 战斗内左下角显示紧凑联机状态面板（角色、阶段、人数、快照计数等），不再遮挡左上角心/弹药 HUD；中央和尸体头顶显示倒地/救援条（“救援中 X%”抬高并加高避免裁切）；**F10** 手动退出：房主退出立即结束整局，房客退出变成无救援条尸体。
7. 0.4.3 体验修复：
   - 战斗名牌只给存活玩家显示；倒地玩家使用救援条显示，避免名字和“X 倒地”重叠。
   - 队友出屏时在屏幕边缘对应方向显示圆形裁剪头像 + 玩家名（出屏越界自动贴边，倒地变灰），回到屏内即隐藏。
   - 房客子弹木偶保留原版拖尾；房客拾取经验/红心不再瞬间结算，先飞向拾取者再结算（耗时 `PickupFlyDuration`）。
   - 倒地期间禁止开枪、角色/枪械染灰，并隐藏守护/护盾/被动特效；被救起或复活后原样恢复。房客在暂停菜单点“放弃”会直接走离开流程回选枪界面，不再播放死亡动画后透明。
   - 房客击退怪物：开火请求携带原枪械击退参数由主机权威结算；怪物击中房客时主机上报击退方向，客户端本地以衰减冲量表现（`EnemyKnockbackForce` / `KnockbackDamping`）。
   - 房客角色技能桥：伤害场（`HarmfulOnContact`）、召唤/技能弹体（`Projectile` 及召唤物走 `ProjectileFactory`）、召唤武器碰撞（`WeaponSummon`，如卡坦娜魔剑、瑞文乌鸦）会由房客上报、主机对真实敌人权威结算伤害与击退。
8. 0.4.4 修复（房客表现第二波）：
   - **拖尾异常**：`NetPuppet`（木偶）同步主机弹体缩放时同步设置各 `TrailRenderer.widthMultiplier`，修复房客视角孢子枪等带拖尾弹体被拉成横跨半屏的细白线。
   - **原地残留“一团火”**：`ClassifyFxTag` 不再把挂有 `AreaProjectile` 或对象池标签含 `Projectile` 的对象误判为静态特效（如 `PF_SporeFlowerProjectile` 被当成 FX 在发射点原地回放 2 秒），这类对象只走弹体/实体木偶同步。
   - **第一局的升级第二局还在**：新增 `ClearCachedBuild()`，主机发 `StartBattle` 开局时清空房客侧“放弃/离线前构筑缓存”；同一局中途掉线重连仍走 `HandleWelcome inBattle=1` 恢复缓存，不受影响。
   - **房客本地技能无效果**：`PuppetPool.Create` 为敌方木偶根节点补一个位于 `Enemy` 层的触发器 `CircleCollider2D`（不参与物理阻挡，只供本地技能做 `Physics2D` 查询），修复依赖 `OverlapCircle` 找敌人的召唤物/技能（如魔法水枪被动孢子花）在房客本地永远找不到目标的问题；本地技能命中后照常经 `SkillField` 上报主机对真实敌人结算。
   - **出屏头像过大 / 压字**：`CoopEdgeMarkersUi` 头像 54→40px、圆形裁剪 48→36px、名字字号 13→12，整体标记缩到 76×58；边距 X=48、Y=68，避免底部标记名字压到原版操作提示条。
9. 0.4.5 修复（协议 v7）：
   - **拖尾仍异常（细长线）**：`NetPuppet.ClearTrails` 改为停发 + 当帧 `LateUpdate` 再清一次并恢复发射；此前池复用/瞬移时同一帧 `TrailRenderer.Clear()` 后立刻渲染，旧顶点会被再带出来，新生命第一段时间拖出横跨数格的细长线。
   - **原地留一团火 / 迷雾圆盘**：`FxEvent` 追加实例 id、附着目标（`attachKind=1` 敌方 netId + 偏移），主机识别挂在敌人下的持续特效（如 `PF_BurnFX`）并广播；房客回放时逐帧跟随敌方木偶，主机侧源对象停用/回收时发可靠 `FxStop(26)` 立刻结束（不再默认 2 秒原地熄灭或敌人死后残留）。克隆与特效回放统一隐藏 `FogRevealRed/Blue` 等迷雾圆盘子物体。
   - **房客露娜黑洞等吸引技能无效**：`SkillField` 包尾部追加 Vacuum 吸引场列表（中心/半径/强度/收尾眩晕半径）；主机按原版 `Vacuum.Update` 同公式（`vector += 指向中心 * strength * dt`）逐帧拉拽范围内真实敌人，并在吸引场结束/消失时按 `PF_BlackHoleStun` 碰撞半径把范围内敌人移动向量清零。
10. 0.4.6 修复：
   - **房客画面的树长出两只白眼**：原版 `PF_TreeMonster` 根节点自身就是主渲染器，下面挂着一个默认禁用的 `VisibleInFog` 子物体（`BrainMonster_Em` 精灵，画出来就是两只眼睛）。`TryCloneStrippedTemplate` 之前用 `sr.gameObject.activeSelf` 统计可见渲染器，而 clone 此时已 `SetActive(false)`，把挂在根节点上的主渲染器也误判成隐藏，导致静态树克隆失败并退回精灵蓝图；`CaptureBlueprints` 又只检查 `sr.enabled`，把默认禁用的 `VisibleInFog` 眼睛一起复制成常亮 `v1`。现在统一用 `IsActiveBelowRoot` 按 root 以下的 activeSelf 判断：树走完整视觉克隆，主渲染器正确计入，禁用的眼睛子物体不会被复制（原版树本来不显示眼睛，只有启用了该子物体的敌人如脑怪才保留雾中可见眼睛）。
11. 0.4.7 非暂停升级 / ESC（`CoopBattleMenu.cs`）：
   - **选升级和 ESC 都不再暂停游戏**：联机战斗中不再切原版 `PowerupMenuState` / `PauseState`，也不调用 `PauseController.Pause/UnPause`，世界、怪物、队友继续走；只通过原版 `disableMove` / `disableAction` 锁住本地玩家的移动和操作，把 `ShootingCursor.autoAim` 压成 `false` 让鼠标自由点 UI，并隐藏弹药操作提示、压低通音频（`SetLowPassFilter`）。
   - **升级暂存队列**：升级时不再立刻弹选择框，只入队并立即播原版升级瞬间音画反馈（`levelUpSFX` + 角色升级演出，见 0.8.6）并把这次升级入队；屏幕中下方显示“选择n个升级(F)”（`n` 为待选数量，中文字体带阴影）。按 **F** 或 **ESC** 才唤出原版升级界面；每次只选一个，确认后播完原版收尾动画即收起并解锁本地玩家，若队列还有剩余则提示重新出现，必须再次按 F/ESC 才开下一次。20 级枪械进化按同一队列与不暂停流程走原版 `GunEvoMenu`（枪械进化动画沿旧流程随面板打开播放）。
   - **升级特效保持原版**：升级瞬间立即播原版 `PlayLevelUpAnimationCR` 前半段（第一次闪白、人物 `levelupAnimator`、迷雾圈 0.7 秒放大到 2 倍）；按 F/ESC 打开选择界面时播第二次闪白、`powerupMenuSFX`、等 0.1 秒后候选生成与面板 Show。升级演出 0.7 秒后自动把雾圈收回 1 倍并触发 `End`，避免等待按 F 期间常驻双倍视野；确认/取消后仅隐藏面板并做原版 1 秒收尾，不重复触发动画或雾圈 tween。20 级枪械进化仍按原版 `PlayGunEvoAnimationCR` / `EndGunEvoAnimationCR`（仅去掉暂停/恢复调用）。选择界面未选时再按 ESC 会收起面板但不消耗队列。
   - **暂停覆盖层**：无待选升级时按 ESC 打开原版暂停菜单（继续/选项/协同/放弃）与升级列表，但同样不暂停世界、只锁自己；选项与协同子菜单按 ESC 只返回暂停层，不会同一次 ESC 把暂停层也关掉；放弃沿用既有联机放弃流程。
   - **安全收尾**：离开 `CombatState`（如原版强制暂停的开箱/恶魔交易/结算）、本地倒地或被全局暂停（`PauseController` 非顿帧）冻结时自动收起覆盖层并保留待选队列；复活清空升级惩罚同时清空本地待选队列；新一局开始/重连进战斗时重置本地菜单队列。本地受击的 `Minipause`（`Pause(float)` 顿帧，`CoopPause.MiniPauseActive`）不会被误判成全局暂停而收起面板。

12. 0.4.8 修复（大厅返回选枪重叠）：
    - **根因**：原版 `Panel/Menu.Hide()` 只是启动约 0.35 秒的 LeanTween 淡出/滑出（`LogoPanel`/`MainMenuButtons`/`EmberpathBanner` 从 alpha 1 渐隐到 0，`LeavesPanel` 的叶片逐个渐隐），并不会立即隐藏；从大厅点“返回”切到选枪界面的同一帧，`selectPanel.Show()` 让选枪背景立即可见，旧界面层却仍在淡出/滑出，于是产生交叉重叠。战后重玩直接回房时底层 `TitleScreen` 停在 `TitleMainMenuState`，主菜单层还会在背后完整显示；若点击时机撞上主菜单 0.3 秒入场协程，甚至会重新 Show 出来。
    - **修复**：新增 `HideInstant/HidePanelInstant/HideMenuInstant`，对原版旧层先取消相关 LeanTween，再对每个 `UITweener` 调 `SetOff()` 当场落到隐藏终态（`ScaleTween` 额外直接写入隐藏缩放值）；`ReturnToGunSelectScreen` 改用这套瞬时隐藏，并同步收起主菜单眼睛动画。另在大厅打开且底层处于 `TitleMainMenuState` 时（战后重玩直接回房/自动测试直接建房），立即停掉 `WaitToShowMenuCR` 并收起原版主菜单各层，保证大厅关闭瞬间底层已是干净空台，不再有任何旧层残影。

13. 0.4.9 修复（房客燃烧敌人缺少圆形光照）：
    - **根因**：原版 `PF_BurnFX`（以及 `PF_FireWave` 等）带 `FogRevealRed` / `FogRevealBlue` 子物体，位于第 8 层 `FogOfWar`，由场景里的 `FogOfWarCamera` 单独渲染进迷雾遮罩纹理（主相机 cullingMask 不含第 8 层，不会直接看见红/蓝圆盘）；它让着火的敌人/火焰波在黑暗迷雾中撑开一圈圆形可见区域，主机视角里就是怪物身上的圆形光照叠加。0.4.5 曾误把它当成残影，在克隆模板与特效回放里调用 `HideFogRevealVisuals` 隐藏，导致房客回放的燃烧特效失去这层光照。
    - **修复**：删除 `HideFogRevealVisuals`，特效回放（`CoopFx.StripToVisualOnly`）与木偶克隆（`CoopVisuals.TryCloneStrippedTemplate`）都原样保留 `FogRevealRed/Blue`；木偶统计外观渲染器与索敌半径时跳过第 8 层迷雾遮罩精灵，避免影响其他逻辑。`PF_Thunder` 等默认 inactive 的 `FogCircleRed` 保持模板原状态。

14. 0.5.0 修复（协议 v8，兼容 `LMaxWeapons` 等绕过 `ProjectileFactory` 的本地武器/技能）：
    - **根因**：此前房客敌方木偶在克隆时剥离了全部碰撞体与 `Health`，只有 `ProjectileFactory` 路径的普通开火会被转发给主机；像 `LMaxWeapons` 的 M.A.D.M.A.N. 这种拦截 `Shooter.Shoot` 后直接 `new GameObject` 生成爆炸、再调用 `Health.TakeDamage/HPChange` 的本地逻辑，在房客端根本找不到可命中的 `Health`，主机侧也收不到任何伤害意图，表现为零伤害。
    - **非特判方案（影子受击体 + 统一伤害意图通道）**：客户端敌人木偶升级为保留模板自带的 `Health` + 与 `Health` 同物体的受击碰撞体（碰撞体改 Trigger，刚体改冻结的 Dynamic 以免阻挡角色又保证触发回调），清空模板 `Health` 上指向被剥离脚本的 UnityEvent 回调；其他子物体碰撞体/脚本仍照旧剥离。新增 `ShadowDamage(27)` 可靠消息：房客本地任何模组武器/爆炸/技能命中木偶时，都会自然走到 `Health.TakeDamage` / `Health.HPChange` / `Health.AutoKill`，由 Harmony 前缀统一拦截，按原版公式套用房客自己的词条/Buff 修正算出最终数值，按“目标 netId + 语义 + 伤害类型”合并后按 `ShadowDamageSendInterval` 节流发回主机；主机在自己的真实敌人 `Health` 上按原版事件顺序精确扣血并触发死亡/击杀/受击通知（木偶自身不扣血、不死亡）。不再需要按枪名或技能名特判，普通枪权威弹道仍走原 `ProjectileFactory` 开火请求路径（实测普通枪不会产生重复伤害）。
    - **技能桥收束**：旧 `SkillField` 的 `HarmfulOnContact` 伤害场上报已停用，避免与影子通道重复计数；`SkillField` 包保留原布局但只继续上报 `Vacuum` 吸引场（主机权威吸引/结束眩晕）；`WeaponSummon` 的 `SkillHit` 与技能池化 `Projectile` 的转发桥保留。本地技能池化 `Projectile` 在登记转发时立即关闭碰撞体，防止转发前那一帧同时命中影子受击体造成双倍伤害。
    - **实测**：全 15 模组标准模式双开，房客 M.A.D.M.A.N. 命中主机真实敌人并经 `ShadowDamage` 精确扣血/击杀（主机日志 `applied ... hp=24->0`）；房客普通爆炸狙击枪仍走原开火请求 `spawned=19 matched=19` 且无重复伤害；无异常/警告。

15. 0.6.0 扩展（协议 v9，补齐影子敌人状态镜像、事件反馈与冻结/击退意图）：
    - **敌人生命/冻结状态镜像**：主机快照的敌人段在 `motionFlags`（新增 bit1 = `AIComponent.frozen`）后追加 `HP` / `maxHP` / 最近一次伤害类型；房客把影子木偶的 `Health` 静默镜像为主机权威值，不再让木偶只剩满血占位。木偶视觉根节点第一次启用时 `Health.OnEnable` 会把 HP 重置成 maxHP，`NetPuppet` 会在激活后立刻恢复快照刚写入的值。
    - **命中/死亡事件反馈**：房客快照看到影子 Health 掉血/回血时按原版顺序补发 `TookDamageEvent` / `onHealthChange` / `onHurt` / `onHeal`；主机新增对真实敌人 `Health.TakeDamage` / `HPChange` / `AutoKill` 的 Harmony 跟踪 Postfix（以及影子伤害通道的显式调用），在 HP 从正数跌到 0 时用可靠 `EnemyDeath(30)` 广播 `netId + 死法 + 伤害类型 + 数值`；房客在对应木偶 Health 上补发 `onDeath`、`Health.<Type>DamageKill`、`Health.DeathEvent` 等通知并做死亡防重。依赖真实血量受伤/死亡事件触发的本地被动（如 `OnHPBelowPercentTrigger`、`OnKillTrigger`、`SummonOnEnemyDeath`、`ReloadRateUpOnKill` 等）因此能按原版语义在房客侧工作。
    - **冻结同步**：房客端 `FreezeSystem.Freeze` 对影子木偶的调用被 Harmony 前缀接管（不再在本地空转），按房客自身 `durationMod` 算出持续时间后经 `ShadowStatus(28)` 发给主机；主机对真实敌人调用 `FreezeSystem.Freeze` 并把目标持续时间校正为客户端请求值（已冻结时只延长不缩短）。主机 `ai.frozen` 经快照 bit1 回到房客，冻结木偶动画器并让 `FreezeSystem.IsFrozen` 对影子木偶返回镜像状态，使 `DamageBoostAgainstFrozen` 等判断与主机一致。
    - **击退同步**：敌人克隆额外保留与 `Health` 同物体的 `MoveComponent2D`（停用、不注册 `MoveSystem2D`），本地原版 `Knockback`/Trigger 桥等脚本写入 `vector` 时被 `MoveComponent2D.set_vector` 前缀捕获，经 `ShadowKnockback(29)` 发给主机；主机校验 `knockbackImmune` 后写入真实敌人 `MoveComponent2D.vector`，由原版 `MoveSystem2D` 权威推动，房客木偶仍只按快照移动。
    - **实测**：全 15 模组双开，M.A.D.M.A.N. 伤害/击杀路径正常且主机 `EnemyDeath` 广播被房客正确回放；快照镜像可见主机子弹/燃烧扣血（`lastType=Burn`）；独立探针验证房客 `Freeze` 约 0.12 秒内镜像到主机冻结并在 1.58 秒解冻、无 `knockbackImmune` 的木偶击退请求被主机施加（日志 `host applied Freeze ...` / `host applied Knockback ...`），启动无异常。

16. 0.7.0 扩展（协议 v10，补齐燃烧/诅咒状态镜像、冻结本地通知与房客血条显示）：
    - **燃烧/诅咒状态镜像**：`ShadowStatus(28)` 原 `kind` 字段扩展为 `1=Freeze / 2=Burn / 3=Curse`（载荷仍为 `kind + netId + duration`）。房客端 `BurnSystem.Burn` Postfix 在本地原版燃烧照常启动后上报燃烧持续时间（与 `burnDurationMultiplier.Modify(baseBurnDuration) + 0.1` 同公式）；`CurseSystem.Curse` 仅在 `_cursedTargets` 真正新增目标时上报诅咒持续时间（`CurseSystem.duration`）。主机只记录镜像到期时间，不重复跑伤害（伤害仍由房客现地协程经影子伤害通道结算），主机侧 `IsBurning` / `IsCursed` Harmony 前缀把它与主机真实状态合并，原版/第三方读取状态判断一致。主机侧真实或镜像的燃烧/诅咒状态通过快照 `motionFlags` 的 bit2 / bit3 回到房客，房客 `IsBurning` / `IsCursed` 前缀再与本地状态合并。原版没有敌人“易伤”状态（只有玩家侧 `Vulnerability`），因此无对应镜像项。
    - **冻结本地通知修复**：0.6.0 的 `FreezeSystem.Freeze` 前缀直接跳过原方法，漏掉了客户端本地 `InflictFreezeEvent`；0.7.0 按原版“仅新冻结触发一次”的语义在客户端补发该通知（`_clientShadowFreezeLocalUntil` 跟踪本地冻结到期），`BurnOnFreeze`、`DamageOnFreeze`、`OnFreezeTrigger`、`ElementalShieldRune`、`ElementalBarrageRune` 等词条恢复在房客端触发。
    - **房客血条显示（0.7.1 改为无特判）**：0.7.0 曾由 `SimpleHealthBars` 1.4.0 通过可选反射读取 `LMaxLanCoop.CoopSession._enemyPuppets` 来补房客血条；0.7.1 起该反射特判已删除，改为由联机模组给影子木偶保留惰性 `AIComponent` 身份壳并注册进原版 `AIController.aiComponents`，`SimpleHealthBars` 1.4.1 只读原版列表即可自然画出影子敌人血条。
    - **实测**：双开探针验证房客冻结时 `inflictEvents=1`；燃烧/诅咒分别出现 `intercept Burn/Curse`、主机 `host applied Burn/Curse` 日志、单帧后快照镜像回到房客（`burn mirror=True` / `curse mirror=True`）；`SimpleHealthBars` 侧 `puppetCaches=46 withHealth=45 withSr=45`，影子木偶全部绑定成功；启动无异常。

17. 0.7.1 修正（无特判血条兼容）：
    - **影子敌人惰性 `AIComponent` 壳**：客户端克隆敌人模板时不再销毁全部 `AIComponent`，而是选一个（优先与 `Health` 同物体）保留为惰性身份壳：`moveComponent` 指向已停用的 `MoveComponent2D`，移动速度/加速度归零，`ignoreFlock=true`、不转向不面向玩家、`specialRangeSqr=-1`、`specialTimer=0`、`frozen` 跟随快照冻结镜像。视觉根节点激活时由原版 `AIComponent.Start` 注册进 `AIController.aiComponents`，销毁时原版 `OnDestroy` 注销（新增 `OnDestroy` 前缀补丁，`AIController.SharedInstance` 已销毁时跳过注销，避免场景切换空引用）。
    - **对象池生命周期**：木偶回收时停用视觉根节点（`activeSelf=false`）并重置动画状态记忆，复用时重新启用；原版 `AIController.GetClosestAIPos` 只检查 `activeSelf`，停用后不会锁定池中旧位置；`AIController.FixedUpdate`、`EnemyFinder` 与血条模组按 `activeInHierarchy` 自然过滤。
    - **消除模组特判**：`SimpleHealthBars` 1.4.1 删除 1.4.0 的联机反射读取，继续只读原版 `AIController.aiComponents`，不感知任何其它模组；房客端血条自然显示影子敌人。
    - **实测**：全 15 模组双开，房客探针 `shadowAI=True registered=True enabled=True activeInHierarchy=True hasHealthOnAI=True move=True maxSpeed=0 specialRangeSqr=-1 specialTimer=0`；`SimpleHealthBars` 缓存 `activePuppets=44 puppetCaches=44 withHealth=44 withSr=44 ownerOnPuppet=44`；`aiList total=83 activeSelfTrue=44 activeInHierarchy=44 inactiveButActiveSelf=0`；冻结本地通知、燃烧/诅咒镜像与击退镜像回归全部通过，双端无异常日志。

18. 0.8.0 扩展（协议 v11：大厅人机 + 共享走位智能）：
    - **大厅添加/移除人机**：`CoopLobbyUi` 在房主大厅左侧玩家列表末尾追加“添加人机”按钮（人机行左侧“移除”）；`CoopSession.AddBotToLobby()` 以 `IsBot=true, EndPoint=null` 的成员身份加入大厅（房间人数、准备状态、开始条件、房间广告与结算回大厅均把其视为在线成员）。人机默认继承房主大厅选择的角色与枪，名字取未占用的最小 `人机N`，`PlayerId` 使用高位标记 `0x80000000` 避开真人 ID；跨结算回大厅保留且始终已准备，不抢经验球。
    - **协议 v11**：仅在大厅状态成员条目追加 `IsBot` 字节；`LobbyPlayerView.IsBot` 让房客大厅也能显示 `[人机] 人机N`。战斗玩家快照、弹体快照、名牌/倒地救援条/出屏头像标记复用既有的“非房主成员”路径，因此房客能自然看到人机并与其协作，无需新增战斗消息。
    - **人机战斗驱动**：主机战斗世界就绪时 `SpawnHostBotsForBattle` 为每个 `IsBot` 创建 `CoopProxyAvatar` 与 `HostBotController`，每帧 `UpdateHostBots` 采集统一世界（敌人/被动障碍/危险区/弹幕）后调用 `Shared/BotSteeringCore.cs` 求解走位，并按 `GunData` 的弹匣/换弹/散射/多重弹规则调用 `ProjectileFactory.SpawnProjectile` 生成主机权威弹体；开火通过代理体 `TriggerShoot`/`NetFiringUntil` 驱动枪械表现。
    - **走位智能（与 LMaxAutoGame 1.2.0 共用求解器）**：理想射程带滞回（能打到的前提下远离敌人）、朝敌人稀疏方向移动、绕最近敌人切向绕行、树木/被动障碍径向推开 + 切向绕开、敌方弹幕弹道闪避、`HarmfulToPlayer`/`Harmful`/`EnemyAreaProjectile` 落点等爆炸范围预警规避、安全时回缰绳；人机对倒地队友附近敌人数量/其他救援者做风险评估。
    - **救援与防送死**：人机搜到最近倒地队友（含房主与其他真人/人机）后主动前往；高血量（`RescueCommitHp` 默认 2）、附近怪少（`<= RescueRiskEnemyCount` 默认 3）、有其他存活友军接应或已开始施救时坚决靠近并站定；只有 1 血且被多怪围且无人接应时转入 cautious 模式，以倒地队友为锚点在 `CautiousLeashRadius`（默认 5.5）内周旋清怪，等风险下降再救。
    - **配置 `[Bot]` 节（自播种、全部可在配置文件中改）**：`MaxCount`、`MaxHp`、`MaxShp`、`MoveSpeed`、`PreferredRange`、`FireRange`、`RangeHysteresis`、`StandoffStrength`、`ApproachStrength`、`EnemyAvoidPadding`、`EnemyAvoidStrength`、`EnemyPredictionTime`、`OrbitDistance`、`OrbitStrength`、`EnemyDensityRadius`、`EnemyDensityStrength`、`ProjectileAvoidRadius`、`ProjectileClearance`、`ProjectileAvoidStrength`、`ObstacleClearance`、`ObstacleAvoidPadding`、`ObstacleAvoidStrength`、`HazardClearance`、`HazardAvoidStrength`、`HazardScanInterval`、`LeashReturnRange`、`LeashStrength`、`RescueAttractStrength`、`RescueHoldRadius`、`RescueRiskRadius`、`RescueRiskEnemyCount`、`RescueSearchRadius`、`RescueCommitHp`、`CautiousLeashRadius`、`FollowLeashRadius`、`RescueEnemyAvoidScale`、`RescueEnemyHardPadding`、`TurnSharpness`、`StopDeceleration`、`DamageMultiplier`、`VerboseLog`。
    - **实测（0.8.0 双开）**：房主点击真实“添加人机”按钮后房间人数 2→3、房客大厅出现 `[人机] 人机1` 且无添加/移除按钮；进入战斗后人机从出生点持续移动并开火（`shots` 随时间增长），房客场景出现 `NetProxy_人机1` 并同步移动；强制房主倒地后人机在约 3 秒内完成救援（`主机玩家被队友救起`），随后继续战斗，双端无异常。

19. 0.8.1 修复（协议 v11 不变）：
    - **房客端不再本地模拟无尽怪物模组**：新增公开只读桥 `CoopWorldAuthority.IsClientDriven()`（仅“房客且处于 Battle 场景”为真）；`LMaxMonstersAndSpawning 2.0.2` 通过可选反射接入并跳过本地无尽导演 / 树后脑怪导演。此前房客端本地 36 棵原版场景树被联机准备阶段禁用后，怪物模组的树系统会把它们全部判成“已砍死”，提前在房客本地排出一只只存在于房客端的罗戈格；其红圈只出现在房客窗口，本地伤害又会被主机快照覆盖，因此看起来像“罗戈格打房客没伤害”。`EndlessTreeSystem.TriggerWalkingEvent` 同时加自保护：没有任何存活静态树被转化时不再预约罗戈格。
    - **范围攻击视觉同步**：原版 `EnemyAreaProjectile`（罗戈格孢子落点等）直接 `Instantiate`、不入对象池；新增 Harmony 补丁在主机 `TargetPos` 时把落点指示圈广播给房客，落点到达时发 `FxStop` 结束指示圈并广播孢子爆炸视觉回放；`CoopFx` 支持从已加载的 `EnemyAreaProjectile` / `AIRandomAreaProjectileSpecial` 资产解析指示圈与爆炸模板，全部为纯视觉克隆，不参与伤害判定。
    - **实测（0.8.1 双开，无尽森林）**：房客端 `EndlessTreeSystem init=False slots=0 kills=0 pending=-1`，83 秒内本地罗戈格 / 脑怪 / 行走树 AI 均为 0；主机在代理脚下生成 `RhogogSporeExplosion` 后代理血量 4→3；真实 `EnemyAreaProjectile.TargetPos` 广播后房客日志 `SAW indicator replay` 与 `SAW explosion replay`，无模板缺失日志。

20. 0.8.2 重构（协议 v11 不变：世界角色事件化与环境模拟作用域）：
    - **单一世界角色来源**：联机模组维护 `LocalAuthority`（单机/房主，本地权威）与 `RemoteReplica`（房客副本战斗世界）两种世界角色，并在 `LanCoopPlugin` 提供一次性事件注册入口 `RegisterWorldRoleListener(Action<bool>)`（注册时立刻回调当前角色）。独立模组无需引用联机程序集，只需在组合根注册一次，不再每帧查询或反射轮询。
    - **副本标记绑定 Battle 场景实例**：房客在收到 `StartBattle` / 战斗 `Welcome` 开始加载 Battle 前切到 `RemoteReplica`，覆盖加载、战斗、结算与断线重连等待阶段；只有房客自己的 Battle 场景卸载时才恢复 `LocalAuthority`（`sceneUnloaded` 按场景句柄匹配）。会话在标题/大厅阶段结束会撤销加载意图；若房客已在 Battle 内断开（F10/重连超时）但仍停留在旧场景，世界继续保持副本，避免把已被联机准备清空过的本地场景重新当成权威世界运行。`CoopWorldAuthority.IsClientDriven()` 保留为只读查询，改为读取 `CoopSession.IsLocalWorldReplica`。
    - **配合端**：`LMaxMonstersAndSpawning 2.0.3` 通过 BepInEx `Chainloader.PluginInfos` 按 GUID 找到联机插件并反射调用 `RegisterWorldRoleListener` 一次；收到 `RemoteReplica` 时整体关闭本模组的“环境模拟作用域”子节点，各导演内部不再包含联机判断。
    - **实测（0.8.2 双开，scope 流程）**：房客战斗内 `replicaStatic=True sessionReplica=True requested=True directorActive=False brainActive=False treeActive=False`，`EndlessTreeSystem init=False slots=0 kills=0 pending=-1`，常驻预热组件仍激活且模板 `BrainMonster/PF_Rhogog/PF_WalkingTree` 均可用，快照木偶正常（47→65 个，`BrainMonster` 等模板克隆成功，无模板缺失日志）；战斗内模拟断线（仍留在 Battle 场景）后副本标记保持 `True`、作用域仍关闭；加载 `TitleScreen` 触发 Battle 场景卸载后恢复 `LocalAuthority`，`replicaStatic=False sessionReplica=False directorActive=True brainActive=True treeActive=True`。主机端全程保持本地权威：`replicaStatic=False directorActive=True`，`EndlessTreeSystem init=True slots=36 kills=0`，脑怪正常生成（5→8 只），对象池条目数与房客一致（42）。

21. 0.8.3 扩展（协议 v11 不变：房客也带普通怪刷怪区）：
    - **需求与根因**：原版 `HordeSpawner` 只围绕地图绑定的房主 `playerTransform` 刷普通怪；房客跑远后虽然仍能看到主机快照里的敌人，但那些怪都在房主区域，房客周围没有新怪可打。
    - **方案（房主侧多锚点刷怪区）**：新增 `CoopSpawnZones.cs`，仅在主机战斗中且场上存在至少一个存活真人房客代理时接管 `HordeSpawner.Update`；按原版节拍推进每个 `SpawnSession`，依次为房主和每个已进入战斗且存活的真人房客（不含人机、倒地/离线房客）各结算一份原版 `numPerSpawn × spawnRateMultiplier`。复用原版私有 `HordeSpawner.Spawn`，通过临时把 `playerTransform` 指向目标锚点让原版自己随机落点，调用后立即还原。每个锚点有独立在场上限：统计该锚点周围 `spawnRadius × SpawnZoneCountRadiusMultiplier` 范围内的同标签活跃怪物，达到 `SpawnSession.maximum` 就跳过该锚点；玩家远离时各自维持原版单人密度，靠近时共享同一片区域计数。只有房主一人在战斗（无存活房客）时交回原版 `Update`，单人/空房行为不变。
    - **不改的部分**：`BossSpawner`、`LMaxMonstersAndSpawning` 的 `EndlessBossDirector` / `EndlessForestDirector` / `BrainTreeSpawnDirector` / `EndlessTreeSystem` 等 Boss 与环境排期仍以房主位置为锚点；注入 `HordeSpawner` 的普通怪（缺失怪补齐）自然随普通刷怪区一起在各玩家周围出现。房客本地仍然禁用一切刷怪入口。
    - **实测（0.8.3 双开，标准森林）**：房客把本地角色传送到约 300 单位外后，主机端 `nearHost` 保持在 12~14、`nearClient` 从 0 增长到 4（18 秒内），`enemiesTotal` 52→100；房客端本地木偶 `nearSelf` 持续为 3~5（`puppetsTotal` 46→66），`nearHostStart` 为 12~17，两端检查 `host_far_client_has_spawns ok=True` / `client_far_has_puppets_around_self ok=True`，无异常日志。

22. 0.8.4 单人隔离（协议 v11 不变：联机目录懒抓取与释放、补丁热路径早退）：
    - **根因**：0.4.0～0.8.3 期间 `LanCoopPlugin.Update` 只要当前场景是 `TitleScreen` 就每秒执行一次 `CoopSession.CaptureGunCatalog()`（`Resources.FindObjectsOfTypeAll<GunData/CharacterData>`），并把 `GunData`/`CharacterData`/子弹 prefab 存入静态 `List/Dictionary` 强引用；单人玩家从不联机也会触发扫描并长期保活这些资源。另外若干 Harmony 补丁在单人下虽然结果为空转，仍会进入 helper（其中 `CurseSystem.Curse` Prefix 还会反射读取 `_cursedTargets`，`Health` HostTrack 每次伤害都做旧 HP 记录与差值计算）。
    - **目录懒抓取**：删除 `LanCoopPlugin.Update` 的每秒扫描与 `_nextGunCatalogScanAt`；改为只在多人流程入口 `CoopSession.EnterLobbyAsHost` / `CoopSession.JoinRoom` 抓取一次（此时仍在标题页，全量角色/枪械资源在场，房主代理/人机/房客技能解析不受影响）。新增 `CoopSession.ReleaseGunCatalog()`，在会话彻底结束回 Idle 的 `StopSessionInternal` 与 `OnDestroy` 里清空静态目录，联机后再打单人也不会继续持有这些资源；下次再进多人流程重新抓取。
    - **补丁热路径早退**：`ProjectileFactory.SpawnProjectile` Prefix/Postfix、`ObjectPooler.GetPooledObject`、`Health.TakeDamage/HPChange/AutoKill` 的影子拦截（仅 `IsClientActive`）与主机 HostTrack（仅 `IsHostActive`，单人不再算差值）、`FreezeSystem.Freeze/IsFrozen`、`MoveComponent2D.set_vector` 击退、`BurnSystem.Burn`、`CurseSystem.Curse`（仅 `IsClientActive` 才做反射读列表）、`BurnSystem.IsBurning/IsCursed` 镜像、`EnemyAreaProjectile.TargetPos/OnTargetReached` 都增加角色/阶段前置门控；`PauseController.Pause(float)` 的 `MiniPauseArmed` 只在联机会话激活时置位（Postfix 仍恒清零）。`CoopSession.IsClientCurseTargetLocal` 自身也加角色/阶段早退，防止误用。
    - **单人路径结论**：补丁仍全局注册（Harmony 注册本身无法按局切换），但单人每次进入只做一两个静态 bool 判断后立即返回原版；联机会话、代理、刷怪区、HUD、世界角色场景回调在单人都不生效；`AIComponent.OnDestroy` 守卫保留（避免原版切场景 NRE）。标题页第 1 页的多人入口与分区外观仍是刻意保留的 UI 改造，若需要“单人完全看不出变化”需要另行调整入口形态。
    - **实测（0.8.4）**：纯单人启动停留在标题页 9 秒，日志中 `captured gun bullet catalog` 出现 0 次，仅加载 `0.8.4` 与 `harmony patches applied`，无异常；双开自动测试（Host/Client 各带 `--lmaxmp-auto`）两端各抓取 1 次（`captured gun bullet catalog size=31`），顺利建房/进大厅/开始战斗，客户端 `puppets` 36→55、`spawned=72 matched=72`，两端无 `Exception/ERROR` 日志。

23. 0.8.5 修复（协议 v12：联机拾取范围跟随玩家真实 `PickupRange`）：
    - **根因**：主机 `UpdateHostPickups` 以前用固定半径 `Gameplay.PickupRadius`（默认 1.3）判断玩家位置与拾取物中心的距离；原版玩家子对象 `PickupRange`（Tag=`Pickupper`）的 `CircleCollider2D` 基础半径其实是 **2.0**，并由 `StatModTransformScale` 监听 `StatsHolder[StatType.PickupRange]` 随升级/Buff/符石缩放；原版触发条件还是玩家 `Pickupper` 与拾取物自身碰撞体（经验球半径约 0.139）重叠。因此联机拾取范围比原版基础值小了约 35%，且升级「拾取范围」完全无效。
    - **修复**：新增 `CoopPickupRange.cs` 统一解析真实碰撞体——缓存本机玩家的 `Pickupper` 碰撞体引用，实时读取 `CircleCollider2D.radius × 世界缩放`（自动跟随所有修改 `StatType.PickupRange` 的升级/Buff/符石），同时读取每个拾取物自身触发器碰撞体的世界半径；主机判定改为“玩家真实半径 + 拾取物碰撞半径”，不再按枪名/升级名特判，也不再需要每帧重新查找组件。
    - **协议 v12**：`BattleJoin` 与 `Input` 包尾部各追加一个 `float`（房客当前真实拾取范围世界半径）；主机存入 `LobbyMember.PickupRadius`，战斗每帧用各玩家自己的半径判定，谁在各自可达范围内且离拾取物最近就归谁；人机没有属性升级，使用原版基础半径；只有无法读取碰撞体时 `Gameplay.PickupRadius` 才作为兜底（默认值同步改为 2.0）。
    - **实测（0.8.5 双开）**：主机 `hostRadius=2.000`、房客上报 `2.000`；在房客代理 2.05 距离生成经验球被房客拾取（旧 1.3 半径够不到，验证了叠加拾取物 0.139 碰撞半径），2.30 距离不被拾取；房客侧把 `PickupRange.localScale` 放大到 1.5 模拟升级后，主机侧 `PickupRadius` 实时变为 `3.000`；双端无异常，临时探针已移除。

24. 0.8.6 修复（协议 v12 不变：升级瞬间播回原版人物升级特效）：
    - **根因**：0.4.7 把原版 `PowerupMenuState.PlayLevelUpAnimationCR` 整套搬进了按 F/ESC 打开面板的 `OpenUpgradeChoiceRoutine`，而升级瞬间 `HandleLevelUp` 只入队并播 `levelUpSFX`；于是原版升级瞬间的第一次闪白、人物 `levelupAnimator`（`LevelupFX` 光柱，`TimeToLive` 0.1 秒）、迷雾圈 0.7 秒放大到 2 倍都要等玩家按 F/ESC 才出现，表现为“升级时没有那个人物的升级特效”。
    - **修复**：把“升级瞬间的角色演出”从面板打开协程拆出，独立成 `StartLevelUpPresentation / LevelUpPresentationRoutine`，由 `HandleLevelUp` 在升级瞬间启动：`levelUpSFX` 后立即播第一次闪白、激活人物 `LevelupFX` 的 `Start`、把 `playerFogRevealer` 0.7 秒 easeOutBack 放大到 2 倍；0.6 秒释放“可显示面板”闸门，0.7 秒自动触发 `End` 并把雾圈 0.5 秒缩回 1 倍（避免等待按 F 期间常驻双倍视野）。按 F/ESC 时若还在开场 0.6 秒内会先等演出播完，再由 `OpenUpgradeChoiceRoutine` 按原版顺序播第二次闪白、`powerupMenuSFX`、等 0.1 秒显示面板；关闭面板不再重复播 End/雾圈 tween，避免覆盖面板打开期间新触发的下一轮升级演出或连升冲突。升级演出用独立协程令牌，不随开/关面板取消；连续升级会先取消上一轮雾圈 tween 再重新开始；离开 `CombatState`、重开、打断与对象销毁时统一收尾并把被本轮改过的雾圈恢复 1 倍。
    - **实测（0.8.6 双开，Host/Client 均触发升级）**：升级同一帧两端 `levelupAnimator.gameObject.activeSelf=true` 并进入 `Start` 状态（`TimeToLive` 0.1 秒后隐藏），`playerFogRevealer` 缩放从 1.000 扩到约 2.000 再自动收回 1.000，屏幕下方即时出现“选择1个升级(F)”；升级瞬间面板保持关闭（`panel=False`），按 F 后约 0.1 秒面板打开；开场 0.6 秒内按 F 会等角色演出结束后再开面板；面板打开期间再次升级能正常播新特效且不打断面板；双端无异常日志，临时探针已移除。

不想手动改配置时，也可以用命令行参数临时覆盖（不写回配置文件）：

```
MinutesTillDawn.exe --lmaxmp-port=47820 --lmaxmp-discport=47821
```

## 同步内容

- **大厅与房间发现**：UDP 广播房间发现（协议 v2，带房主实例 ID 去重，同一台电脑回环/局域网双回复合并成一条），局域网房间列表实时刷新；也可在配置里指定 `ConnectAddress` 直连。
- **移动与朝向**：客户端 20Hz 上报自己的位置/瞄准/最大生命，主机把每个客户端角色做成带受击盒的代理头像；跑步/翻滚/枪械朝向按原版精灵在两端各自播放。
- **敌人与弹体**：主机 15Hz 发送所有活跃敌人和弹体的池标签、位置、旋转、缩放、**速度和可外推标志**；客户端用对象池木偶（`NetPuppet`）在两帧快照间按速度做短外推（默认怪物 120ms、弹体 220ms，冻结/特殊蓄力的怪物不外推），新快照到达后对位置误差做指数平滑纠正；池里没有对应模板时生成一个圆点兜底精灵。房客本地不刷怪，客户端跳过原版 `HordeSpawner` / `BossSpawner` / 计时；0.8.3 起普通怪 `HordeSpawner` 由主机按“房主 + 每个存活房客”各一个独立刷怪区结算（每个区域独立统计附近在场数量与上限），Boss 仍只跟房主位置。
- **开火**：客户端本地开火被 `ProjectileFactory.SpawnProjectile` 前缀拦截，改为向主机发可靠开火请求；主机用对应的原版子弹池（或按枪数据临时建池）真正生成子弹，伤害/命中/特效全部由主机裁定。全枪型弹体池目录在标题界面预扫描，客户端任意枪都能解析。
- **延迟优化（0.4.2 / 协议 v5）**：①客户端开火时，除原版本地的 Attack 动画、枪口闪光和枪声外，立即生成一条纯视觉预测弹道（幽灵弹）；开火请求携带 `(发起玩家 pid, shotId)`，主机权威弹体随快照回传同一组标识，本机快照按此接管预测木偶并平滑纠正，不会出现“幽灵弹 + 权威弹”双影，也不会误接管其他房客的弹体（其他玩家的弹体只按普通快照木偶显示）；主机未回匹配弹体时预测弹道在 `LocalFirePredictionTimeoutMs` 后回收。②怪物和弹体在快照间按主机速度外推显示位置，减少 15Hz 快照插值带来的画面延迟；伤害、命中与击杀判定始终只在主机执行，客户端预测不参与任何碰撞/伤害计算。
- **特效同步（0.4.1）**：`ObjectPooler.GetPooledObject` 后置补丁观察新激活的池对象，筛掉怪物/弹体/拾取物等玩法对象后，把位置、缩放、旋转、TMP 文本（伤害数字/闪避）、翻转与存活时间打包为 `FxEvent` 发给其他玩家；接收端用纯视觉克隆池回放（剥离碰撞、物理、音频和业务脚本，只保留渲染/粒子/`SpriteFX`/`WorldTextPopup`）。主机广播给所有房客，房客本地触发的特效也上报主机回放并转发给其他房客。
- **伤害与倒地救援**：主机给客户端代理做受击判定（无敌帧、护盾优先、复制原版标签与 `AIComponent.damageToPlayer` 规则）；代理掉血通过快照写回客户端本地 `PlayerHealth`。血量归零转倒地，队友站到尸体上按 `ReviveSeconds` 充满救援条后复活为 1 血、掉 `DropLevelsOnRevive` 级并清空升级（`CoopUpgradeReset`）。
- **拾取物归属**：主机统一扫描场上原版 `XPPickup` / `HPPickup` / `SHPPickup`，按“存活玩家中谁离得最近”结算给唯一一人，再对房客发 `PickupAward` 可靠消息，保证一份掉落只有一个人吃到。0.4.3 起拾取物被认领后先在本地平滑飞向拾取者，到达后才发奖励并隐藏，保留原版吸附动画。0.8.5（协议 v12）起判定距离改为每个玩家自己真实的 `PickupRange` 碰撞体世界半径（`BattleJoin`/`Input` 上报，随升级/Buff/符石实时更新）加拾取物自身碰撞半径，不再使用固定半径。
- **技能桥与影子受击体（0.4.3 / 协议 v6，0.4.5 / v7，0.5.0 / v8，0.6.0 / v9，0.7.0 / v10）**：新增可靠消息 `Knockback(23)`、`SkillField(24)`、`SkillHit(25)`、`FxStop(26)`、`ShadowDamage(27)`、`ShadowStatus(28)`、`ShadowKnockback(29)`、`EnemyDeath(30)`。0.5.0 起房客敌方木偶保留模板 `Health` + 受击碰撞体（影子受击体）：本地模组武器/爆炸/技能走 `Health.TakeDamage` / `HPChange` / `AutoKill` 时统一拦截，按原版公式（含房客自身词条/Buff）算好数值后合并经 `ShadowDamage` 可靠发给主机，主机按原版语义在真实敌人 `Health` 上精确结算（不按枪名/技能名特判）；0.6.0 起快照追加敌人 `HP/maxHP/最近伤害类型/冻结标记`，房客影子 `Health` 镜像主机权威血量并补发受伤/治疗/死亡事件，`FreezeSystem.Freeze` 与影子木偶 `MoveComponent2D.vector` 写入分别转为 `ShadowStatus`/`ShadowKnockback` 意图由主机权威施加；0.7.0 起 `ShadowStatus` 扩展燃烧/诅咒状态镜像、快照 `motionFlags` bit2/bit3 回传主机侧燃烧/诅咒状态、冻结前缀恢复本地 `InflictFreezeEvent`；`SkillField` 只继续上报 `Vacuum` 吸引场（伤害场已由影子通道统一接管），房客本地生成的技能 `Projectile` 与召唤物走 `ProjectileFactory` 的弹体按主机的弹体池生成并同步（登记转发时立即关闭本地碰撞体防双计），`WeaponSummon` 召唤武器（魔剑、乌鸦等）由房客检测贴近木偶后上报 `SkillHit`，主机按 netId/位置找真实敌人结算伤害与击退。
- **每人独立成长**：每个房客的等级、经验、血量、武器、人物由自己的客户端维护，主机只同步对应代理体的血量/位置与拾取结果；0.4.7 起选升级/ESC 只锁本地玩家、不暂停世界，待选升级暂存在本地队列（提示“选择n个升级(F)”，按 F/ESC 打开原版界面一次选一个），20 级枪械进化同样暂存并延后选择。
- **各自镜头**：0.4.0 起已停用 `CoopSharedCamera` 共享动态镜头，每个玩家各自跟随自己的本地角色视角；`CoopSharedCamera.cs` 仅保留历史实现。
- **断线重连与房客退出**：房客失联后主机保留其离线尸体等待重连（`PeerTimeout` 秒超时后变灰尸体记录）；房客主动退出/离开战斗立即留下无救援条尸体；同 `playerId` 回来时按保存的上局记录原地恢复状态并重建代理体。
- **房主退出结束**：房主 F10 或手动离开战斗/退出，立即向所有房客广播 `RunEnded` + `RoomClosed`，整局直接结束，不等待房客。
- **可靠传输**：UDP 传输层支持多远端；可靠消息做递增序号 + ack/重发 + 按序去重重排，避免 ack 丢失后的重发重复触发经验、开火等事件；状态快照走带序号的分片快照，只组装最新完整帧。

## 已知限制 / 尚未覆盖

- 多人游戏大厅 UI 与对局规则参考原版 `TitleScreen` 美术（字体、按钮、配色、面板框），不同分辨率下按原版 800×450 参考画布自适应。
- 合成无尽地图（无尽 + 神庙/南瓜乐园）只运行原版无尽循环，不触发 `LMaxMonstersAndSpawning` 的自定义无尽刷怪（该模组只认森林底图）。
- 复活时的掉级与清空升级覆盖 `_equippedPerks` 词条；枪械进化/玩家根组件类升级是否完全清除仍待实测确认。
- 房客技能/模组伤害桥 0.7.0 覆盖 `Health.TakeDamage` / `HPChange` / `AutoKill` 三条生命值入口（含 LMaxWeapons 的 M.A.D.M.A.N. 等绕过 `ProjectileFactory` 的本地逻辑），`SkillField` 仅保留 Vacuum 吸引场，`SkillHit` 与技能池化 `Projectile` 转发桥保留；0.6.0 已补上敌人 HP 快照镜像、受击/击杀事件反馈、冻结状态与击退意图同步；0.7.0 已补上燃烧/诅咒状态镜像（主机侧状态只镜像，伤害仍由施加方本地协程结算）和 `SimpleHealthBars` 房客端血条显示（0.7.1 改为无特判的惰性 AIComponent 壳方案）。**尚未覆盖**：击退只捕获对影子 `MoveComponent2D.vector` 的写入，直接改刚体或依赖实体 `OnCollisionEnter2D` 的模组不在覆盖范围；既非 `Projectile` 也非 `WeaponSummon` 的独立召唤物尚未做完整同步；燃烧/诅咒的持续伤害时序由施加方本地协程驱动，施加方中途断线时已发出的剩余跳数不会在主机继续结算（主机镜像状态按已上报持续时间自然到期）。
- 影子受击体依赖敌人模板根节点自带 `Health` 与同物体碰撞体；若第三方模组怪物模板缺少其一，会退回旧索敌碰撞体并输出警告（该模板不参与影子伤害上报）。击退同步还要求模板带与 `Health` 同物体的 `MoveComponent2D`，缺失时克隆会输出警告。
- “房客倒地时隐藏守护/护盾特效”采用递归压制本地玩家根下除身体/枪械/相机/迷雾/拾取范围外的渲染器（不销毁脚本，复活/起身原样恢复）；若后续新增的特殊特效不在玩家根层级内（以独立根对象形式挂在世界），需要额外纳入隐藏名单。
- 真实跨设备双机（不同电脑、防火墙、局域网发现）与多人（3 人以上）仍需手动实测；目前自动化只验证了单机双开的完整流程。
- 中途加入/重连恢复到“退出前状态”依赖主机侧保存的成员记录（`HasSavedRecord`）；主机重启或房间重建后记录不再保留。

## 配置

首次运行自动生成 `BepInEx/config/com.lmaxrouter.mtd.lancoop.cfg`：

| 节 | 键 | 默认 | 说明 |
|---|---|---|---|
| `Network` | `Port` | 47820 | UDP 游戏监听/连接端口（房主监听，客户端通过房间发现自动得到端口） |
| `Network` | `ConnectAddress` | 127.0.0.1 | 未使用房间发现时的手动连接地址（调试用） |
| `Network` | `DiscoveryPort` | 47821 | 局域网房间发现 UDP 广播端口 |
| `Network` | `SnapshotRate` | 15 | 主机每秒发送状态快照次数（5～60） |
| `Network` | `InputRate` | 20 | 客户端每秒上传输入次数（5～60） |
| `Network` | `PeerTimeout` | 5 | 主机判定成员掉线/转离线尸体的超时秒数（1～60） |
| `Network` | `AutoReconnect` | true | 房客掉线后是否在同一局内自动重连 |
| `Network` | `ReconnectTimeout` | 15 | 客户端自动重连最长尝试窗口（秒，3～120） |
| `Latency` | `ExtrapolationEnabled` | true | 是否启用快照速度外推（关闭后客户端只平滑追到快照位置） |
| `Latency` | `EnemyExtrapolationMs` | 120 | 怪物位置最多外推毫秒数（0～400；0=不外推，冻结/特殊蓄力中始终不外推） |
| `Latency` | `BulletExtrapolationMs` | 220 | 弹体位置最多外推毫秒数（0～400；0=不外推） |
| `Latency` | `LocalFirePrediction` | true | 客户端开火时是否立即显示本地预测弹道（纯视觉，不改伤害判定） |
| `Latency` | `LocalFirePredictionTimeoutMs` | 500 | 预测弹道等待主机权威弹体接管的最长毫秒数（100～2000，超时回收） |
| `Gameplay` | `ReviveSeconds` | 3 | 队友站尸体上充满救援条所需秒数（0.5～30） |
| `Gameplay` | `ReviveRadius` | 1.4 | 救援判定的最大距离（0.3～10） |
| `Gameplay` | `PickupRadius` | 2.0 | 无法读取玩家真实 `PickupRange` 碰撞体时的兜底拾取半径（0.3～10；正常对局按每个玩家自己的真实拾取范围判定） |
| `Gameplay` | `PickupScanInterval` | 0.25 | 主机扫描场上拾取物的间隔秒数（0.05～2） |
| `Gameplay` | `PickupFlyDuration` | 0.3 | 拾取物被认领后飞向拾取者的动画时长（秒，0.05～1） |
| `Gameplay` | `DropLevelsOnRevive` | 5 | 被救起时掉落的等级数（0～99） |
| `Gameplay` | `EnemyKnockbackForce` | 5 | 怪物击中房客时给房客的击退初速度（0.1～30；仅在原版命中无击退来源时兜底） |
| `Gameplay` | `KnockbackDamping` | 16 | 房客本地击退速度的指数衰减系数（1～60） |
| `Gameplay` | `SkillFieldSendInterval` | 0.1 | 房客上报 `SkillField`（仅 Vacuum 吸引场）的间隔秒数（0.03～1） |
| `Gameplay` | `ShadowDamageSendInterval` | 0.05 | 房客影子受击体拦截到的伤害/冻结/燃烧/诅咒/击退意图合并后发往主机的节流间隔秒数（0.01～0.5） |
| `Gameplay` | `ClientSpawnZones` | true | 房客也拥有和房主一样的普通怪刷怪区（主机按每个存活房客位置分别运行原版 `HordeSpawner` 普通怪刷怪；Boss 与模组环境/Boss 排期仍跟房主） |
| `Gameplay` | `SpawnZoneCountRadiusMultiplier` | 2 | 每个玩家刷怪区统计在场怪物数量的半径 = 原版 `HordeSpawner.spawnRadius` × 该倍率（1～6）；玩家间距超过两倍该半径时各自独立计算上限 |
| `Camera` | `SharedCamera` | false | 已停用：0.4.0 起每个玩家始终使用自己的原版镜头，配置项仅为兼容旧文件保留 |
| `Camera` | `SharedCameraPadding` | 1.8 | 共享镜头历史实现的世界单位边距（已停用） |
| `Camera` | `SharedCameraMaxZoom` | 1.75 | 共享镜头历史实现的最大放大倍数（已停用） |
| `UI` | `ShowHud` | true | 是否显示战斗内联机状态面板与救援条 |

命令行覆盖：`--lmaxmp-port=`、`--lmaxmp-discport=`、`--lmaxmp-ip=`，以及下面“自动化测试”里的隐藏测试参数（正常游玩不用管）。

## 文件结构

| 文件 | 说明 |
|---|---|
| `LanCoopPlugin.cs` | BepInEx 插件入口（主类 `LanCoopPlugin`，GUID `com.lmaxrouter.mtd.lancoop`，版本 0.8.6）、配置绑定、世界角色事件注册入口 `RegisterWorldRoleListener(Action<bool>)`、战斗内左下紧凑 IMGUI 状态面板/救援条/存活玩家名牌/屏幕中下方“选择n个升级(F)”提示、隐藏自动测试脚本 `AutoTestPilot`（0.8.4 起标题页不再常驻扫描全枪目录，改由 `CoopSession` 在多人流程入口抓取/会话结束释放） |
| `CoopLobbyUi.cs` | 基于原版 `TitleScreen` 的整套多人 UI：第 1 页“单人游戏”线框 + “多人游戏”按钮、第 2 页多人模式选择、第 3 页多人地图选择、多人游戏大厅（玩家列表/改名/准备/房间列表/开始游戏）、改名弹窗 |
| `LobbyDiscovery.cs` | UDP 局域网房间发现服务 `LobbyDiscoveryService`：主机应答查询广播，客户端收房间列表并合并回环/局域网重复回复 |
| `CoopBattleMap.cs` | 模式 × 地图合成：标准/快速/无尽 × 森林/神庙/南瓜乐园的 `MapData` 与刷怪表替换 |
| `CoopSession.cs` | 联机会话状态机（入口/大厅/加载/战斗/结束）、协议编码、房间与成员模型、远端管理与重连/重放记录；0.8.2 起维护 Battle 场景实例级世界角色 `IsLocalWorldReplica`（`RemoteReplica` 覆盖房客加载/战斗/结算/断线等待，场景卸载恢复 `LocalAuthority`）并通过 `sceneLoaded`/`sceneUnloaded` 驱动角色切换事件；0.8.4 起联机角色/枪械/弹体目录只在 `EnterLobbyAsHost`/`JoinRoom` 抓取，`StopSessionInternal`/`OnDestroy` 释放 |
| `CoopSession.Battle.cs` | 战斗逻辑：代理体管理、快照发送/应用、倒地救援、拾取物归属与飞行结算、房主退出结束、房客退出/重连 |
| `CoopSession.Skills.cs` | 0.4.3 房客技能桥（技能弹体/WeaponSummon 命中、0.4.5 起 Vacuum 吸引场）、倒地视觉与禁枪状态同步、放弃对局处理、队友出屏标记数据收集；0.5.0 起停用旧 HarmfulOnContact 伤害场上报，登记转发的本地技能弹体立即关闭碰撞体防双计 |
| `CoopSession.ShadowDamage.cs` | 0.5.0（协议 v8）影子受击体统一伤害意图通道：拦截客户端 `Health.TakeDamage/HPChange/AutoKill`、按原版公式套用房客词条修正、按目标/类型合并节流发送 `ShadowDamage(27)`、主机侧精确复刻原版扣血与死亡/受击通知 |
| `CoopSession.ShadowState.cs` | 0.6.0（协议 v9）影子敌人状态镜像与反馈：快照写入/读取敌人 HP/maxHP/最近伤害类型/冻结标记、房客影子 Health 受伤/治疗/死亡事件补发、主机真实敌人受击/死亡 Harmony 跟踪与 `EnemyDeath(30)` 广播、`FreezeSystem` 冻结与 `MoveComponent2D` 击退意图发送及主机权威应用；0.7.0（协议 v10）扩展燃烧/诅咒意图与状态镜像（`motionFlags` bit2/bit3）、主机侧 `IsBurning/IsCursed` 镜像合并、冻结本地 `InflictFreezeEvent` 补发 |
| `CoopSession.Fx.cs` | 0.4.1 特效事件捕获、分类、收发与转发（`FxEvent`，协议 v4 引入，v7 追加实例/附着信息与 `FxStop`）；0.4.4 起 `ClassifyFxTag` 排除挂有 `AreaProjectile` 或标签含 `Projectile` 的对象；0.4.5 起附着型持续特效跟随敌方木偶并在源对象停用时发 `FxStop`；0.8.1 起广播原版 `EnemyAreaProjectile` 的落点指示圈与孢子爆炸纯视觉回放 |
| `CoopSpawnZones.cs` | 0.8.3 房客普通怪刷怪区：主机侧收集房主 + 存活真人房客代理锚点，替换 `HordeSpawner.Update` 按原版节拍为每个锚点独立结算刷怪与会场数量上限，Boss/环境排期仍跟房主 |
| `CoopFx.cs` | 0.4.1 纯视觉特效回放池：模板查找、剥离玩法脚本、文本/翻转还原、粒子重启与生命周期回收；0.4.5 起隐藏 `FogRevealRed/Blue` 圆盘子物体，并支持按 `originId+fxId` 停止与逐帧跟随敌方附着目标；0.8.1 起支持从已加载的 `EnemyAreaProjectile` / `AIRandomAreaProjectileSpecial` 资产解析指示圈与爆炸模板 |
| `CoopAreaFx.cs` | 0.8.1 范围落点弹体同步：`EnemyAreaProjectile.TargetPos` / `OnTargetReached` Harmony 补丁 + 主机侧标记组件 `CoopAreaProjectileSync`，把指示圈与爆炸视觉经 `FxEvent`/`FxStop` 广播给房客 |
| `CoopWorldAuthority.cs` | 0.8.1 引入、0.8.2 改写的跨模组只读运行态桥 `CoopWorldAuthority.IsClientDriven()`：读取 `CoopSession.IsLocalWorldReplica`（房客副本 Battle 世界加载/战斗/结算/重连等待期间为真，Battle 场景卸载后为假）；供外部模组查询，环境模拟开关走 `LanCoopPlugin.RegisterWorldRoleListener` 事件 |
| `CoopSession.Prediction.cs` | 0.4.2 延迟优化：主机速度采样（组件速度 + 快照位置差兜底）、弹体 shotId 绑定、客户端预测弹道池与 (pid, shotId) 接管/超时回收；0.4.3 加入敌人击退速度读取 |
| `CoopEdgeMarkersUi.cs` | 0.4.3 队友出屏边缘标记：ScreenSpaceOverlay Canvas + 运行时圆盘 Sprite 的圆形裁剪头像 + 名字 |
| `CoopDownedVisual.cs` | 0.4.3 本地玩家倒地视觉：身体/枪械染灰，递归压制守护/护盾/被动特效渲染器，复活/起身原样恢复 |
| `CoopLocalKnockback.cs` | 0.4.3 房客本地被怪物击退的衰减冲量位移组件 |
| `CoopModels.cs` | 协议数据模型（成员视图、快照、拾取物、存档记录等；0.8.5 起成员含房客上报的真实 `PickupRadius` 与 `PendingPickupRadius`） |
| `CoopPickupRange.cs` | 0.8.5（协议 v12）原版拾取范围解析：缓存玩家 `Pickupper` 碰撞体引用，读取其真实世界半径/基础半径，并读取拾取物自身碰撞体世界半径 |
| `CoopUpgradeReset.cs` | 复活掉级与清空升级的实现（移除已选词条并恢复等级/经验） |
| `CoopProxyAvatar.cs` | 主机侧客户端代理头像：本地实拍精灵克隆、`GunRoot` 随瞄准旋转、碰撞体/刚体与受击盒 |
| `CoopVisuals.cs` | 精灵蓝图（只拷贝 SpriteRenderer 数据）、木偶池 `PuppetPool`（0.4.4 起为敌方木偶补 `Enemy` 层触发器 `CircleCollider2D` 供本地技能查询；0.5.0 起敌人克隆保留模板 `Health` + 受击碰撞体作影子受击体，成功时不再附加旧近似圆；0.6.0 起保留停用的 `MoveComponent2D` 供击退拦截，并缓存影子 Health 与镜像 HP/冻结/死亡标记）、带速度外推、纠正衰减与 `TrailRenderer` 宽度同步的 `NetPuppet`；0.4.5 起克隆体隐藏 `FogReveal*` 子物体并在 `LateUpdate` 二次清拖尾；0.4.6 起用 `IsActiveBelowRoot` 排除 root 以下默认禁用的子渲染器，并修复根节点自带渲染器的模板克隆被误判为空而退回蓝图 |
| `CoopBattleMenu.cs` | 0.4.7 非暂停菜单管家：待选升级队列、屏幕中下方“选择n个升级(F)”提示逻辑、按 F/ESC 复用原版升级/枪械进化面板及动画音效、自由鼠标与本地玩家锁、不暂停暂停覆盖层、安全收尾与队列重置；0.8.6 起升级瞬间的角色演出（闪白/LevelupFX/迷雾圈扩散）独立于面板打开流程在升级瞬间立即播放 |
| `CoopPatches.cs` | Harmony 补丁与暂停闸门（开火拦截、跳过客户端本地刷怪/计时、死亡/通关广播、拾取与救援钩子、暂停同步、0.4.7 升级与 ESC 接管、菜单期间拦截本地开火、0.5.0 影子 `Health.TakeDamage/HPChange/AutoKill` 拦截、0.6.0 主机受击/死亡跟踪与 `FreezeSystem`/`MoveComponent2D.set_vector` 影子状态补丁、0.7.0 `BurnSystem`/`CurseSystem` 状态上报与 `IsBurning`/`IsCursed` 镜像合并补丁等） |
| `CoopSharedCamera.cs` | 多人共享动态镜头 |
| `CoopTargetFeed.cs` | 面向其他模组的只读目标桥 `CoopTargetFeed`，供 `LMaxAutoGame` 可选反射接入 |
| `NetTransport.cs` | `UdpPeer` 传输层：非阻塞单线程 poll；可靠消息（递增 ID + ack/重发 + 按序交付去重）、快消息（输入）、分片快照组装最新完整帧、多远端；协议 v12 消息枚举含 `ShadowDamage(27)`、`ShadowStatus(28)`、`ShadowKnockback(29)`、`EnemyDeath(30)` |
| `tools/hidden_desktop_launch.py` | Windows 隐藏桌面启动器：用于在独立不可见桌面上自动双开测试，不占用当前桌面 |

## 构建与安装

```powershell
dotnet build 'LMaxLanCoop\LMaxLanCoop.csproj' -c Release --nologo
Copy-Item 'LMaxLanCoop\bin\Release\net462\LMaxLanCoop.dll' 'E:\!GAME\20 Minutes Till Dawn v1.0.3\BepInEx\plugins' -Force
```

## 自动化双开测试（开发用）

准备两份只装 `LMaxLanCoop.dll` 的隔离游戏副本（例如 `D:\Documents\game\LMaxLanCoopTest\Host` 与 `Client`），然后用隐藏桌面启动器分别以主机/客户端身份启动：

```powershell
python 'LMaxLanCoop\tools\hidden_desktop_launch.py' 'D:\Documents\game\LMaxLanCoopTest\Host\MinutesTillDawn.exe' 'D:\Documents\game\LMaxLanCoopTest\Host' 'lmaxmp_lobby_h' '--lmaxmp-auto=host' '--lmaxmp-discport=47831' '--lmaxmp-port=47830' '--lmaxmp-autostart-delay=10'
python 'LMaxLanCoop\tools\hidden_desktop_launch.py' 'D:\Documents\game\LMaxLanCoopTest\Client\MinutesTillDawn.exe' 'D:\Documents\game\LMaxLanCoopTest\Client' 'lmaxmp_lobby_c' '--lmaxmp-auto=client' '--lmaxmp-discport=47831' '--lmaxmp-port=47830'
```

`AutoTestPilot` 会自动建房/进大厅/扫描并双击加入/准备/由房主开始进入战斗，两端自动游戏托管并持续开火；日志在各自 `BepInEx/LogOutput.log` 中以 `[AutoTest]` / `[LMaxLanCoop]` 开头。隐藏测试参数：`--lmaxmp-auto=host|client`、`--lmaxmp-auto-ui=page1|page2|page3`（只看 UI 页）、`--lmaxmp-autostart-delay=<秒>`（房主凑齐 2 人后延迟开始留时间截大厅图）、`--lmaxmp-autorename=1`（房主大厅凑齐 2 人后打开改名弹窗供截图）、`--lmaxmp-discport=`、`--lmaxmp-port=`、`--lmaxmp-ip=`、`--lmaxmp-auto-lobby-mode/map=`。截图可配合 `capture_desktop.py <桌面名> <前缀>` 在不打扰当前桌面的前提下验证界面。

## 实现原理简述

- **主机权威**：只有主机推进世界（敌人 AI、弹体、伤害、刷怪、计时、结算、拾取归属）；客户端本地的 `HordeSpawner`/`GameTimer`/`PlayerHealth.CheckCollision` 在会话激活时被跳过，世界由主机快照替换。0.8.3 起主机普通怪刷怪按每个存活玩家（房主 + 真人房客）划分独立刷怪区，Boss 仍只围绕房主。房客自己的成长（等级/经验/血量/武器/人物）在本地维护，死亡事件由本地通知主机转倒地。
- **房间发现协议 v2**：客户端向广播端口发查询，房主向来源回复房间信息（房主名/头像/人物/武器/模式/地图/人数/是否在战斗中/房主实例 ID）；客户端以实例 ID 为键合并同一房主经回环与局域网地址的双份回复，并优先保留局域网地址。
- **大厅 UI 注入**：在 `TitleScreen` 的原版 `ConfirmModePanel` 上克隆/改造出第 2、3 页，并挂大厅根节点；用 Harmony 前缀拦截 `ModeSelectState.OnClickPlay`，多人按钮被选中时改走第 2 页；克隆按钮剥离原版本地化脚本避免文字被覆盖，克隆面板重置缩放/动画避免变形。
- **快照木偶**：客户端不跑敌人/弹体脚本，只从精灵蓝图建对象池里的表现木偶，收到快照后按“最近快照位置 + 主机速度 × 经过时间（设上限）”外推位置，并用纠正偏移的指数衰减吸收新快照的误差，避免把预测前进量当成需要追赶的插值偏差；池里没有对应模板时生成一个圆点兜底精灵。
- **预测弹道**：客户端 `TrySendClientFire` 发送开火请求后立刻用同一个子弹池模板在本机生成一条不参与玩法的 `NetPuppet`（外推上限设为等待超时），主机 `HandleFire` 生成权威弹体时记录 `(发起玩家 pid, shotId)`，快照里每个弹体附带这组绑定；本机客户端只接管 pid 等于自己的匹配弹体（复用自己的预测木偶，`SetState` 以 `snap=false` 做平滑纠正），其他房客的弹体走普通木偶路径。
- **暂停闸门**：`CoopPause` 用 `LocalPaused / PeerPaused` 合并暂停语义；原版 `Pause(float)` 的顿帧重载通过标记排除在联网同步之外。
