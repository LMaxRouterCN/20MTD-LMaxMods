# LMax的怪物和出怪 / LMax Monsters & Spawning

《20 Minutes Till Dawn》BepInEx 5 插件（.NET Framework 4.6.2，本仓库 `LMaxMods.sln` 的子项目）。

只在 **森林·无尽（`Endless_Forest`）** 生效，把其他地图的普通怪、特殊 Boss 与森林隐藏事件重新编排成一套完整的长线无尽流程；普通森林 / 南瓜田 / 神殿等其他地图保持原版行为。

## 功能总览

### 1. 树后脑怪（原有功能，继续保留）

- 开局计时 5 分钟后，每 4 秒从玩家附近的一棵**静止树**后面钻出 1 只原版 `BrainMonster`，同时最多 50 只（均为可配置基础值）。
- 2.1.0 起树后脑怪的**单次数量 / 刷怪频率 / 同时在场上限**也随游戏时间线性增长（与普通怪刷怪表共用 `TimeScaling` 配置，默认每分钟 +5%，20:00 时约 2 倍；见第 5 节）。
- 钻树表现：生成点藏在树背面 → 全部 `SpriteRenderer` 压在树下面 → 关闭碰撞、冻结 AI、临时 `Untagged` → 沿二次贝塞尔曲线从树后绕到树侧边 → 恢复排序 / 标签 / 碰撞并解冻。全程约 0.8 秒。
- 血量 / 伤害 / 速度沿用本局 `HordeSpawner` 的无尽倍率；死亡、对象池与掉落全部走原版。
- 行走的树不参与这套定时出怪，它们只在出现时一次性钻出固定数量的脑怪。

### 2. 补齐原版不在无尽循环里的 6 种普通怪

- 来源：**南瓜田**（`PF_PumpkinMonster` / `PF_GhostMonster` / `PF_EyeBat` / `PF_WitchMonster`）与 **神殿**（`PF_SquidMonster` / `PF_Cultist`）。
- 用 Harmony Prefix 在 `HordeSpawner.LoadSpawners` 中把源地图对应时段克隆后追加进刷怪表，**不修改原 `MapData` 资产**。
- 开局 0–20 分钟：沿源地图原时段（`startTime` / `duration` / `spawnCooldown`）混入；普通怪密度不减少（原无尽刷怪表原样保留）。
- 20 分钟后每轮 10 分钟循环：按 `endlessLoopTime / source.timeLimit`（1200 秒 → 600 秒，即 **0.5 倍**）整体压缩 `startTime` / `duration` / `spawnCooldown`；`maximum` / `numPerSpawn` / HP 的基础值不变，运行时再叠加 2.1.0 的随时间线性成长。
- 对象池预热：默认先给每种怪建 64 只的池，避免原版 `AddObject(..., 1000)` 首次同帧克隆上千对象造成卡顿；后续不够由原版 `shouldExpand` 按需扩容。

### 3. 修格斯数量

- 只改无尽循环的 `BossSpawner.LoadSpawners` 列表：保留前 2 只修格斯（`(0,10)` 与 `(15,-10)`），原版第 3 只过滤掉；开局 15:00 那只保持 1 只不变。

### 4. 树无限刷新、行走的树与罗戈格

- 无尽森林地图由 4 块 `Tile` × 9 棵树位 = **36 棵树**组成（修正旧 README 写的 32）。
- **树无限刷新（方案 A）**：树位不主动定时刷新，只在 `WorldScroller` 把失去树的 Tile 搬到玩家前方（玩家跨 Tile 边界）时补种；玩家原地不动或小幅转圈不会刷新。场上静止树 + 行走的树合计最多 36 棵。
- **12 棵树事件**：累计砍死 12 棵 `PF_TreeMonster` 后，累计数归零，当前所有活着的静止树立即变成 `PF_WalkingTree`（不触发击杀 / 不计入 5000 击杀）；剩余空位之后补种。
- **行走的树**：每棵出现时从树里依次钻出 15 只脑怪（全局错峰队列，默认每 0.12 秒 1 只，固定数量不随时间成长）；只要场上有任意活着的行走的树，Tile 轮转补种出来的新树也直接生成为行走的树并同样释放 15 只脑怪。
- **恢复普通树**：行走的树全部死亡后退出「行走阶段」；之后再轮转补种的树恢复为普通静止树，重新累计砍满 12 棵可再次触发整个事件。
- **击杀罗戈格终止拉锯**：罗戈格被击败时，场上所有还活着的行走的树立即原地变成普通静止树（保留当时位置），并退出行走阶段；之后轮转补种只出普通树，避免「打死一棵又补一棵」的无限拉锯。
- **罗戈格**：第 12 棵树死亡起等待 60 秒，再向上对齐到下一个整分钟边界（`ceil((now + 60) / 60) * 60`）在玩家右侧 20 格出现；**同场最多 1 只**。若它提前处于预约状态或场上已有罗戈格，处理规则：
  - 到点时场上已有罗戈格：保持预约，等旧罗戈格死后下一帧立刻接上；
  - 新事件排队而旧罗戈格还活着：预约仍在，旧的死亡奖励照发，不丢奖励。
- **孢子花奖励**：每击杀 1 只罗戈格，给玩家挂 1 个 `SporeFlower`（可叠加）；模板若尚未加载会排队，加载后统一下发。2.0.4 起发放时会把模板上误指向自身 `Firepoint` 的 `Orbital.center` 改回玩家，并按轨道半径把多朵花均匀排在玩家周围，花会绕着玩家转、不再被落在原地飘出屏幕。

### 5. 刷怪随时间线性成长（2.1.0）

- **范围**：森林·无尽的所有普通怪 `SpawnSession`（原版开局 / 无尽循环刷怪表 + 补入的 6 种普通怪）以及树后脑怪导演；特殊 Boss（死神 / 犹格 / 哈斯塔 / 罗戈格 / 莎布）和行走的树一次吐出的固定 15 只脑怪不参与。普通地图、快速模式、测试地图不生效。
- **公式**（时间取 `GameTimer.timer`，暂停 / 升级慢动作按原版计时规则同步暂停或变慢）：
  - 线性倍率 `mul(time) = 1 + (elapsedSeconds / 60) × 每分钟增长率`，默认三项均为 `0.05`，即每分钟 +5%、20:00 时 2 倍、40:00 时 3 倍，一直线性增长不封顶（可在配置里分别设为 0~1，0 关闭对应项）。
  - 刷怪量：`numPerSpawn = max(基础值, roundHalfUp(基础值 × 数量倍率))`
  - 刷怪上限：`maximum = max(基础值, roundHalfUp(基础值 × 上限倍率))`
  - 刷怪速度：`实际间隔 = 基础 spawnCooldown / 速度倍率`（间隔为 0 的原版特殊时段保持 0）
  - 树后脑怪同样套用三项：基础单次 1 只、间隔 4 秒、上限 50 只，按全局游戏时间线性缩放（间隔保底 0.02 秒）；每次按当前数量一次最多生成对应只数，但不超过当前上限。
- **实现**：`SpawnTimeScaling.cs` 只负责纯计算与 `SpawnSession` 基础值登记；`HordeSpawner.LoadSpawners` 前缀把原版基础表和注入表都克隆一份并登记基础值（不改 `MapData` 原版资产）；`HordeSpawner.Update` 的时间缩放前缀排在 `LMaxLanCoop` 的 `HordeSpawner.Update` 前缀之前（`Priority.First` + `HarmonyBefore("com.lmaxrouter.mtd.lancoop")`），每次只刷新当前活跃 `SpawnSession` 的三个字段后放行，因此单机原版 Update 和联机多刷怪区 Update 直接读同一份缩放结果，无需联机模组配合修改；每个联机玩家刷怪锚点共享同一倍率，各自仍按自己的 `maximum` 上限结算。
- **实测（2.1.0 + LMaxLanCoop 双开，无尽森林，20:00 时间点）**：开局 3 个活跃时段（BrainMonster / 南瓜怪 / 鱿鱼怪基础 `n=4 max=20 cd=3.000`）在 1200 秒时全部变为 `n=8 max=40 cd=1.500`，原版资产未被改写；树后脑怪单次从 1 只变为 2 只、间隔从 4 秒缩到 2 秒（同倍率下在场上限计算为 100）；`WalkingTreeBrainCount=15` 正常读入。

### 6. 死神（击杀里程碑）

- 每累计击杀 **5000** 个敌方单位刷 1 只，累计不因循环重置，跨多个阈值可连续多帧各刷 1 只。
- 计入击杀：所有 tag 为 `Enemy` 或 `EnemyChampion` 的死亡（小怪、精英、召唤物、行走的树、全部 Boss、罗戈格）；静止树（`EnemyPassive`）不计。
- 哈斯塔清场用 `AutoKill` 造成的击杀正常计入，所以一次清场跨过 5000 阈值会当场招来死神。
- 死神登场位置为玩家上方 10 格；生成规格 = 基础 HP 35000 × 当前 `BossSpawner.healthMultiplier`，伤害 = `BossSpawner.enemyDamage`，特殊冷却 = 模板基础值 / `cooldownRate`。
- **登场直接伤害**：对玩家造成随机 1–2 点伤害；先判断玩家无敌，再消耗「信仰守护（`isProtected`）」的一次吸收挡掉，否则直接调用原版 `PlayerHealth.TakeDamage(int)`（先扣护盾 SHP 再扣 HP，不走闪避骰）。

### 7. 犹格

- 开局独立随机一次 **10–20 分钟** 间隔，到点出现；每刷完一只立刻重新独立随机 10–20 分钟并循环。
- 登场位置：玩家右侧 16 格（对应原版 `PF_Yog` 源位置 `(16,0,0)`）。
- 每次登场额外携带 **5 只 `BigBoomer`**，与犹格同方向、在出生点附近簇拥出现；HP 基准为原版无尽循环的 20000 × 当前 `HordeSpawner.healthMultiplier`，伤害与速度同样吃当前 `HordeSpawner` 倍率。

### 8. 哈斯塔

- **27:00 固定首次出现**；27 分钟前完全不刷（提前到 10 级也不刷、不追溯）。
- 27:00 之后：玩家每升到 **10 的倍数等级**（10、20、30…）刷 1 只，并**重置 27 分钟计时**；升级触发的哈斯塔只清空非 Boss 敌人，不做 Boss 转换。
- **27 分钟到点事件**：
  1. 清空场上所有非 Boss 敌人（tag `Enemy`，含召唤物、脑怪、行走的树；另补杀钻树期间临时 `Untagged` 的 `BrainMonster`；静止树 `EnemyPassive` 不清）；
  2. 把当时场上所有 `EnemyChampion` 且不是罗戈格、不是已有哈斯塔的 Boss 变成哈斯塔：静默停用旧 Boss（不触发死亡、不算击杀），在旧 Boss 位置生成哈斯塔，按当前哈斯塔血上限（30000 × `BossSpawner.healthMultiplier`）继承旧 Boss 的当前血量百分比；
  3. 在玩家上方 10 格生成固定的那一只满血哈斯塔；
  4. 计时暂停，直到场上没有任何哈斯塔（任意来源，后续升级刷出的也算）才从当前时间重新计 27 分钟；
  5. 事件之后才刷出的新 Boss 不追溯转换；罗戈格不参与转换。
- 每次哈斯塔登场（定时 / 升级）都清空小怪；清场击杀可能当场跨过 5000 刷死神；若罗戈格延迟预约恰好到点，可能同时面对哈斯塔 + 死神 + 罗戈格（设计允许，不加防重叠保护）。

### 9. 莎布·尼古拉丝（30:00 后半血逃逸）

- 30:00 后扫描任意活着的 `ShubNiggurath`；只要出现一次 `HP <= 50%`（默认阈值）就永久挂上逃逸控制器，之后回血也不退出，跨循环复用的新莎布重新判断。
- 逃逸状态：不冻结 AI，也不直接改刚体位置。只把这只莎布的 `AIComponent.maxMoveSpeed` 压到极小、清空 `specialRangeSqr` / `specialTimer` 并关闭朝玩家翻面，让原版 `AIController` 不再追玩家或冲撞（对象仍保留在 `AIController.enemies` 中，其它武器索敌不受影响）。每帧在 `FixedUpdate` 里按加速度平滑转向，把 `MoveComponent2D.vector` 调向「随机游走目标点 + 远离玩家斥力 + 屏幕边界回拉」的期望速度，仍由原版 `MoveSystem2D` 负责拖拽、移动与碰撞，击退和玩家冻结效果都照常生效；对象禁用 / 回池时恢复原版 AI 字段。
- 游走方式：在相机可视范围（按 `Camera.main` 视口换算，往内收 `Shub.RoamViewMargin`，默认 1.1）内随机挑选目标点，目标点必须离玩家至少 `EscapeDistance + 0.35`、离当前位置有一定距离，且直线路径与玩家的最短距离不低于安全距离的 85%（不会挑到玩家正对面的点导致直穿玩家），到达 / 2–4.2 秒超时 / 玩家贴近目标点时换点；玩家进入 `Shub.EscapeDistance`（默认 5.5；屏幕半高约 7.2 世界单位，既保持明显距离又留出上下绕行通道）后平滑叠加反向斥力与朝目标一侧的切向分量，越近加速越急并逐渐放弃原目标方向，让它从玩家侧面绕过去；正常游走约 0.65–0.85 倍速、逃命时接近 `Shub.RoamSpeed`（默认 7）。动画只保留原版 Animator 自然播放 `A_ShubWalk` 行走循环（不再每帧强制重播），朝向按实际移动方向左右翻转，不再固定盯着玩家。
- **正常 AI 动画修复（`ShubDanglingTriggerFix` / `SpecialWindupSlideFix`，位于 `MonsterAnimationFixes.cs`）**：
  - 两者由 Harmony Postfix 注入 `AIController.Register`，在敌人 `AIComponent.Start` 注册时按 `specialSO` 类型全局挂载，普通森林 / 无尽森林 / 测试地图一视同仁，不再依赖只在无尽模式运行的扫描器。
  - **莎布（`AIRunAtSpecial` → `ShubDanglingTriggerFix`）**：不改变原版 AI / 移动 / 冷却，也不影响半血逃逸逻辑。根因：原版 `AIRunAtSpecial` 在冷却到点时直接 `SetTrigger("Windup")`，若此时莎布还停留在 `A_MonsterWindup` 状态，这次触发器不会被消费而是残留下来；`Special` 播完按 `exitTime` 回 `Walk` 的瞬间，残留的 `Windup` 立刻把它再次送进非循环的蓄力动画并停在末帧，同时原版冲刺向量还在推它，于是表现为「保持蓄力结束姿势在地上滑动」。修复只在 Animator 当前状态（或正在过渡的目标）为 `A_MonsterSpecial` 时 `ResetTrigger("Windup")`，正常 `Walk -> Windup -> Special` 蓄力过程不受干扰，冲刺结束后能持续播放 `A_ShubWalk` 行走循环。
  - **罗戈格（`AIRandomAreaProjectileSpecial` → `SpecialWindupSlideFix`）**：不改变原版 AI / 移动 / 冷却。根因同源：原版 `AIController` 在进入 `specialRangeSqr` 或 `specialTimer > 0` 时只停止加速、不清零 `MoveComponent2D.vector`，且 `ShootCR` 的 `SetTrigger("Windup")` 在玩家移动造成相位漂移时会落在上一轮 Windup/Special 期间残留，`Special` 结束回 `Walk` 的瞬间又把它拖回 `Windup`，同时 `specialTimer` 已归零、AI 会在 `Windup` 状态下继续加速，表现为一直蹲着蓄力姿势在地上滑。修复包含两点：进入 `A_MonsterWindup`（含过渡到 Windup）那一帧把 AI 移动向量清零一次，刹掉 `Walk` 带过来的残余速度（之后玩家碰撞/击退写入的速度仍按原版 `drag` 生效）；并在 `A_MonsterSpecial` 期间 `ResetTrigger("Windup")`，让 `Special` 结束干净回到 `Walk` 继续追击。
- 身边 `Shub.BoomerKickRadius`（默认 3）内出现 `Boomer` 或 `BigBoomer` 时，锁定最近目标并发动完整踹击：先播放原版 `Windup` 完整蓄力动画与 `windupSFX`（时长取原版 `ShubCharge.windupTime`，0.75 秒，期间平滑刹停并跟踪目标方向），到点后播放 `Special` 动画与 `runningSFX`，以原版 `AIRunAtSpecial.runSpeed`（20）的 `Shub.BoomerKickChargeFactor` 倍（默认 0.5，即 10）作为初速冲锋；沿用原版 `MoveSystem2D` 的 `drag` 与 `specialCooldown - windupTime` 时长，积分距离正好是战斗冲锋的一半（约 4.9 世界单位）。只有冲锋途中莎布与自爆虫的圆形碰撞体真正重叠时，才把被撞到的那只以 `Shub.BoomerKickSpeed`（默认 18）踹向玩家；不在冲锋阶段提前踹，也不按靠近直接触发。

### 10. 与 `LMaxTestMap` 的软适配

- 不硬依赖 `LMaxTestMap`；只通过 `SelectedMap.MapData.name == "LMaxTestMap"` 识别测试地图。
- `SpawningSettings.cs` 新增 `TestMapName = "LMaxTestMap"`、`IsTestMap()`、`IsTestMapRun(timer)`；`IsEndlessForestMap()` 显式排除测试地图，避免把测试地图当成原版无尽森林注入补怪 / 修格斯数量。
- `EndlessForestDirector.cs` 在测试地图中只调用 `_shubSystem.Tick(now, player)`，不启动树系统 / 罗戈格 / 死神 / 犹格 / 哈斯塔排期。
- `BrainTreeSpawnDirector.cs` 在测试地图中直接返回，不生成树后脑怪。
- 因此在测试地图里召唤 `ShubNiggurath`、把时间跳到 30:00 并把血量打到 50% 以下即可单独验证上面的莎布逃逸游走与撞自爆虫逻辑。

### 11. 与 `LMaxLanCoop` 的软适配（2.0.3：世界角色事件 + 环境模拟作用域）

- **结构**：插件常驻根 `LMax的怪物和出怪` 分成两层：
  - 常驻根：`EndlessForestTemplatePrewarm`（资产预热）+ `WorldSimulationScope`（世界角色监听与作用域开关）。
  - 子节点 `LMax环境模拟作用域（仅本地权威运行）`：`EndlessForestDirector`、`BrainTreeSpawnDirector`、`EndlessTreeSystem`、`EndlessBossDirector`、`ShubEscapeSystem`；只有单机/房主本地权威时激活。
- **事件接入**：`WorldSimulationScope` 在 `Start` 通过 BepInEx `Chainloader.PluginInfos` 按 GUID `com.lmaxrouter.mtd.lancoop` 找到联机插件，反射调用一次 `RegisterWorldRoleListener(Action<bool>)`；未安装联机模组时保持默认本地权威。收到 `RemoteReplica` 时对模拟作用域子节点 `SetActive(false)`，`Update`/协程自然停止并触发各导演 `OnDisable` 收尾（等价于原 0.8.1 的“跳过导演”，但不再在各导演内部写联机判断）；收到 `LocalAuthority` 时重新激活，回到主菜单或单人新局可直接使用。
- **资产预热拆分**：`EndlessForestTemplatePrewarm` 始终运行，继续在主菜单克隆模板，并在每次进入 Battle 拿到新的 `ObjectPooler` 后补齐缺失普通怪对象池（原 `EndlessSpawnPatches.PrewarmMissingMonsterPools` 移入这里），不随模拟作用域关闭而停止，保证房客端的脑怪 / 行走树 / 罗戈格木偶与特效有模板可用。
- **原版边界**：`HordeSpawner.LoadSpawners` 注入缺失怪时段、`BossSpawner.LoadSpawners` 限制循环修格斯数量的两个 Harmony Prefix 开头统一检查 `WorldSimulationScope.IsReplicaWorld`，房客副本世界不改本地刷怪表；`EndlessTreeSystem.TriggerWalkingEvent` 的“没有存活静态树被转化就不预约罗戈格”自保护保留。
- **实测（2.0.3 + LMaxLanCoop 0.8.2 双开，无尽森林 scope 流程）**：房客战斗内模拟作用域整体不激活（`directorActive=False brainActive=False treeActive=False`），`EndlessTreeSystem init=False slots=0 kills=0 pending=-1`，模板 `BrainMonster/PF_Rhogog/PF_WalkingTree` 与对象池条目仍正常（42）；主机端保持本地权威，`EndlessTreeSystem init=True slots=36 kills=0`、脑怪正常生成（5→8 只）；罗戈格落点指示圈 / 爆炸视觉继续由 `LMaxLanCoop 0.8.1+` 广播，代理受击盒在主机权威结算伤害。

## 配置

首次运行会在 `BepInEx\config\com.lmaxrouter.mtd.spawning.cfg` 自播种（BepInEx 按插件 GUID 命名配置文件；改完重进游戏生效）：

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `Spawning.StartTimeMinutes` | `5` | 树后脑怪开局第几分钟开始 |
| `Spawning.SpawnIntervalSeconds` | `4` | 树后脑怪基础间隔（秒，运行时按 `TimeScaling.SpeedGrowthPerMinute` 缩短） |
| `Spawning.MaxAlive` | `50` | 树后脑怪基础同时在场上限（运行时按 `TimeScaling.CapGrowthPerMinute` 放大） |
| `Spawning.EmergeDurationSeconds` | `0.8` | 单只脑怪钻树动画时长（秒） |
| `EndlessForest.TreeKillThreshold` | `12` | 累计砍死多少棵静止树触发事件 |
| `EndlessForest.WalkingTreeBrainCount` | `15` | 每棵行走的树钻出的脑怪数（固定数量，不随时间成长） |
| `EndlessForest.WalkingTreeBrainReleaseIntervalSeconds` | `0.12` | 行走树钻脑怪的全局错峰间隔（秒） |
| `EndlessForest.RhogogDelaySeconds` | `60` | 第 12 棵树死后等待时间（再对齐整分钟） |
| `EndlessForest.ShoggothPerLoop` | `2` | 无尽每轮循环修格斯数量（原版 3） |
| `EndlessForest.MissingMonsterPoolPrewarm` | `64` | 补入的 6 种普通怪对象池预热数量 |
| `TimeScaling.AmountGrowthPerMinute` | `0.05` | 刷怪量线性成长速率（倍率 = 1 + 已过分钟数 × 该值，默认每分钟 +5% / 20:00 2 倍；0 关闭；范围 0~1） |
| `TimeScaling.SpeedGrowthPerMinute` | `0.05` | 刷怪速度线性成长速率（频率倍率，实际间隔 = 基础间隔 / 倍率；默认每分钟 +5%；0 关闭；范围 0~1） |
| `TimeScaling.CapGrowthPerMinute` | `0.05` | 刷怪上限线性成长速率（同时在场上限倍率；默认每分钟 +5%；0 关闭；范围 0~1） |
| `Bosses.ReaperKillInterval` | `5000` | 每累计击杀多少敌方单位刷 1 只死神 |
| `Bosses.YogIntervalMinMinutes` | `10` | 犹格随机间隔下限（分钟） |
| `Bosses.YogIntervalMaxMinutes` | `20` | 犹格随机间隔上限（分钟） |
| `Bosses.YogEscortCount` | `5` | 犹格每次携带的巨型自爆虫数量 |
| `Bosses.HasturFirstSpawnMinutes` | `27` | 哈斯塔首次固定出现时间（分钟） |
| `Bosses.HasturTimerMinutes` | `27` | 哈斯塔循环计时（分钟） |
| `Bosses.HasturLevelStep` | `10` | 哈斯塔升级触发间隔等级 |
| `Shub.HalfHealthThreshold` | `0.5` | 莎布触发逃逸的血量比例阈值 |
| `Shub.EscapeDistance` | `5.5` | 莎布与玩家的安全距离（近于此距离会加速反向游走） |
| `Shub.RoamSpeed` | `7` | 莎布远离游走的最大移速 |
| `Shub.RoamViewMargin` | `1.1` | 游走目标点与屏幕边缘的世界单位留边 |
| `Shub.BoomerKickRadius` | `3` | 莎布发动踹虫冲锋的索敌半径 |
| `Shub.BoomerKickSpeed` | `18` | 冲锋撞到后把自爆虫踹向玩家的速度 |
| `Shub.BoomerKickChargeFactor` | `0.5` | 踹虫冲锋初速相对原版战斗冲锋的比例（同拖拽/时长下等于冲锋距离比例，0.5 即距离减半） |

## 文件结构

| 文件 | 职责 |
|---|---|
| `LMaxMonstersAndSpawning.cs` | 插件入口（主类 `MonstersAndSpawningPlugin`，显示名「LMax的怪物和出怪」，GUID `com.lmaxrouter.mtd.spawning`，版本 2.1.0）+ BepInEx 配置绑定 + Harmony 安装 + 图鉴来源注册 |
| `SpawningSettings.cs` | 全部可调数值的运行时静态表（由配置写入）+ `EndlessRunContext` 森林·无尽判定（2.0.3 起不再包含联机探测，世界角色由 `WorldSimulationScope` 统一处理） |
| `BrainPrefabCatalog.cs` | 从已加载地图资产找到 `BrainMonster` 预制体并生成常驻模板 |
| `SpawnTimeScaling.cs` | 2.1.0 新增：刷怪量 / 刷怪速度 / 刷怪上限随时间线性成长的计算层；把基础值登记在 `ConditionalWeakTable<SpawnSession>` 上，并提供只改活跃 `SpawnSession` 克隆体字段的 `ApplyToActiveSessions` |
| `BrainTreeSpawnDirector.cs` | 树后脑怪的计时、选树、钻树动画与状态还原；2.1.0 起单次数量 / 间隔 / 在场上限按 `SpawnTimeScaling` 随游戏时间线性成长；提供指定树锚点入口给行走的树释放脑怪 |
| `EndlessForestCatalog.cs` | 核心预制体模板（6 种缺失怪 + BigBoomer + Reaper/Yog/Hastur + Rhogog/WalkingTree）与南瓜田 / 神殿刷怪表快照；源地图资产只在主菜单阶段可靠，所以常驻的 `EndlessForestTemplatePrewarm` 会在主菜单预热 |
| `EndlessSpawnPatches.cs` | Harmony Prefix：`HordeSpawner.LoadSpawners` 克隆全部刷怪时段并登记基础值后注入缺失怪时段、`HordeSpawner.Update` 在 `LMaxLanCoop` 之前应用时间缩放、`BossSpawner.LoadSpawners` 把循环修格斯限制为 2；2.0.3 起仅在本地权威世界生效（`WorldSimulationScope.IsReplicaWorld` 为假） |
| `EndlessForestDirector.cs` | 总导演：新局检测与统一重置、非暂停时按序驱动各子系统；2.0.3 起挂在“环境模拟作用域”子节点内，联机判断与模板预热已移出，`OnDisable` 时收尾本局状态 |
| `EndlessForestTemplatePrewarm.cs` | 2.0.3 新增，常驻根资产预热：主菜单模板克隆 + 每次进入 Battle 为新 `ObjectPooler` 补齐缺失普通怪对象池（表现层准备，单机/房主/房客都运行） |
| `WorldSimulationScope.cs` | 2.0.3 新增：按 BepInEx 插件 GUID 找到联机插件并注册世界角色监听事件，收到 `RemoteReplica` 时整体关闭/本地权威时开启环境模拟作用域子节点；提供只读 `IsReplicaWorld` 给原版边界补丁使用 |
| `EndlessTreeSystem.cs` | 树槽位、Tile 轮转补种、12 棵树事件、行走的树与脑怪队列、罗戈格排期、击杀罗戈格后行走树原地恢复普通树、孢子花奖励（2.0.4 修正 Orbital 圆心并均匀排布） |
| `EndlessBossDirector.cs` | 击杀计数与死神、犹格排期与随从、哈斯塔排期 / 清场 / Boss 转换 / 全灭复计 |
| `ShubEscapeSystem.cs` | 莎布半血逃逸扫描器与远离游走 / 完整蓄力冲锋踹自爆虫控制器 |
| `MonsterAnimationFixes.cs` | Harmony Postfix `AIController.Register` 全局挂载：`ShubDanglingTriggerFix`（莎布残留 Windup 触发器）与 `SpecialWindupSlideFix`（罗戈格蓄力/特殊姿势滑行） |
| `CodexBridge.cs` | 可选 `LMaxCodex.MonsterCodexApi` 反射桥接，找不到图鉴模组时静默跳过 |

## 实现要点（给以后维护的人）

1. **预制体来源**：原版地图 / 敌人都打包在 `sharedassets0.assets`，没有走 `Resources` 目录，不能 `Resources.Load`。主菜单持有全部 `MapData` 资产，`Resources.FindObjectsOfTypeAll<MapData>()` 能拿到地图刷怪表、Boss 表和 `mapPrefab`，进而拿到 `ForestMapRhogogSpawner` 里的 `Rhogog` / `PF_WalkingTree`；预热阶段立刻 `Instantiate` 成 `DontDestroyOnLoad` 隐藏模板，避免进游戏后源地图资产被卸载。
2. **对象池**：每局场景都会重建 `ObjectPooler`；缺失怪先预热 64 只，原版 `AddObject(..., 1000)` 遇已存在 key 自动跳过。死神 / 犹格 / 哈斯塔 / 罗戈格 / 行走树用各自原版预制体名建池（初始 2 只、`shouldExpand=true`）。池对象首次激活时 `AIComponent.Awake` 会重置速度、`Health.OnEnable` 会重置 HP，所以倍率 / 血量 / 冷却必须在 `SetActive(true)` 后再写一次。
3. **Boss 规格**：特殊 Boss 的基准 HP 取自源地图 `BossSpawn.maxHP`（`PF_Reaper=35000`、`PF_Yog=10000`、`PF_HasturBoss=30000`；预制体自身 Health 更小，不能直接用）。`specialCooldown` 每次生成按「模板基础值 / `BossSpawner.cooldownRate`」重算，避免池复用叠加除算。
4. **哈斯塔血量继承**：反射设置 `Health.HP` 私有属性并触发一次 `onHealthChange`，不经过 `TakeDamage`，因此不会触发击杀 / 受击事件；旧 Boss 用 `SetActive(false)` 静默回收。
5. **树的槽位与补种**：`WorldScroller.tiles` 是私有 `List<Transform>`，反射读取（兜底按 `Tile` 子物体名扫描）。每块 Tile 下 `GetComponentsInChildren<Health>(true)` 过滤 `PF_TreeMonster*` 建槽；槽位存相对 Tile 的位置 / 旋转 / 缩放。Tile 位置变化才补种；原静态树对象留作补种复用（关开一次让 `Health.OnEnable` 重置），对象丢失时用场景第一棵树克隆的常驻模板补种。
6. **脑怪队列与暂停**：`GameTimer.timer` 用 `Time.deltaTime` 累加，升级慢动作会让计时变慢、暂停会停下；导演在 `PauseController.isPaused || Time.timeScale <= 0` 时整体跳过 Tick，因此所有排期（罗戈格、犹格、哈斯塔、莎布逃逸游走）都随游戏时间走，不会在菜单背后偷跑。
7. **图鉴联动**：`CodexBridge.AddSpawnSource` 给所有相关条目追加动态「模组来源」文本（含当前配置数值）；`LMaxCodex` 的 `MonsterCodex.cs` 静态介绍同步写入完整机制。
8. **时间缩放与联机顺序**：联机模组的 `CoopSpawnZones` 只改 `HordeSpawner.Update` 的调度（多玩家锚点），仍然直接读取 `SpawnSession.numPerSpawn / maximum / spawnCooldown`。本模组把缩放做成 `HordeSpawner.Update` 的前置字段刷新，并用 `Priority.First` + `HarmonyBefore("com.lmaxrouter.mtd.lancoop")` 保证排在联机前缀之前，因此两条 Update 分支自动共用同一份缩放值，不需要在联机模组里写任何怪物特判。

## 更新日志

### 2.1.0
- 新增：森林·无尽普通怪刷怪表与树后脑怪的三项指标随时间线性成长——刷怪量（`numPerSpawn`）、刷怪速度（`spawnCooldown` 按频率倍率缩短）、刷怪上限（`maximum`）都按 `1 + 已过分钟数 × 增长率` 线性放大，默认每分钟 +5%（20:00 为 2 倍），三项独立可配置（0~1，默认 0.05）。
- 新增 `SpawnTimeScaling.cs`：纯计算层 + `ConditionalWeakTable<SpawnSession>` 基础值登记 + `ApplyToActiveSessions`；`HordeSpawner.LoadSpawners` 改为把原版基础表和补入怪表全部克隆并登记基础值，不修改 `MapData` 原版资产；`HordeSpawner.Update` 新增优先级最高的前置前缀，位于 `LMaxLanCoop` 多刷怪区前缀之前，单机原版与联机多锚点共用缩放后的字段。
- 修改 `BrainTreeSpawnDirector.cs`：树后脑怪按 `SpawnTimeScaling` 计算单次数量、间隔（保底 0.02 秒）和同时在场上限，支持一次生成多只并受当前上限约束；`ResetRun`/`PruneSpawned` 逻辑不变。
- 修改 `SpawningSettings.cs` 与 `LMaxMonstersAndSpawning.cs`：新增 `[TimeScaling] AmountGrowthPerMinute / SpeedGrowthPerMinute / CapGrowthPerMinute` 配置（默认 0.05，钳制 0~1）；`WalkingTreeBrainCount` 默认值从 5 改成 15；版本号 2.1.0；同步图鉴来源文本。
- 修改 `EndlessTreeSystem.cs`：只更新注释（默认 15 只），核心队列逻辑不变。
- 实测（双开无尽森林 + LMaxLanCoop 多刷怪区接管下，把计时拨到 20:00）：活跃的 BrainMonster / 南瓜怪 / 鱿鱼怪时段从 `n=4 max=20 cd=3.000` 全部变为 `n=8 max=40 cd=1.500`；树后脑怪单次从 1 变 2、间隔从 4 秒缩到 2 秒；`WalkingTreeBrainCount=15` 正常读入。Release 构建 0 警告 0 错误。

### 2.0.4
- 修复：击杀罗戈格奖励的孢子花不跟玩家、越漂越远并飘出屏幕。根因是原版 `PF_SporeFlower` 模板上的 `Orbital.center` 序列化指向了自身子物体 `Firepoint`，`Orbital` 把它当成固定世界圆心转动；现在发放时在激活前把同种花的 `center` 统一改回玩家，并按 `Orbital.radius` 均匀排在玩家周围（多朵叠加也保持等角间距）。
- 修改 `EndlessTreeSystem.cs`：新增 `AttachSporeFlower` / `ArrangeSporeFlowers`，替换原直接 `Instantiate` 后激活的发放方式。
- 修改 `LMaxMonstersAndSpawning.cs`：版本号 2.0.4。
- 实机验证：真实走 `TryGrantPendingSporeFlowers` 发放 1 朵和 2 朵孢子花，`Orbital.center` 均为玩家、两朵均匀分布；玩家移动 8.73 格过程中两朵与玩家距离始终为 `1.500`（临时探针已移除）。

## 构建 / 安装

```powershell
Set-Location D:\Documents\game\20MTD-LMaxMods
dotnet build LMaxMonstersAndSpawning\LMaxMonstersAndSpawning.csproj -c Release --nologo
Copy-Item .\LMaxMonstersAndSpawning\bin\Release\net462\LMaxMonstersAndSpawning.dll 'E:\!GAME\20 Minutes Till Dawn v1.0.3\BepInEx\plugins\' -Force
```

## 许可证

MPL-2.0（跟随仓库根 `LICENSE`）。
