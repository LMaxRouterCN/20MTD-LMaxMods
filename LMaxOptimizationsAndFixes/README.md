# LMax 的优化和修复（LMax Optimizations and Fixes）

《20 Minutes Till Dawn》模组 · 插件 GUID：`com.lmaxrouter.mtd.optimizationsandfixes` · 版本 1.1.2

## 功能一：虚无状态附魔光效

当虚无符文触发、玩家进入**虚无状态**（`Ammo.infiniteAmmo` 变为 `true`，也就是无限子弹期间）时：

- 给**武器精灵**和**准星**盖上一层紫黑色、带斜向闪光条带的动态滤镜，效果类似 Minecraft 的附魔光效。
- **进入**时不会硬切：一个不规则的发光圆环从**人物中心**向外扩散，扫过整个武器后淡出消散；同时准星上另有一个**独立的小圆环**从准星中心扩散，覆盖准星后消散。环扫过的地方逐步变成滤镜效果。
- **退出**时同样不会硬切：人物环和准星环各自再从中心扩散一次，环扫过的地方逐步撤掉滤镜、恢复原图。
- 过渡时长默认 0.6 秒，可在 `BepInEx/config/com.lmaxrouter.mtd.optimizationsandfixes.cfg` 的 `[Glint] TransitionDuration` 调整。

### 怎么实现的

| 模块 | 职责 |
|---|---|
| `EtherealGlintMath` | 纯计算层：闪光着色公式、环形波浪形状、逐像素覆盖判定。启动时一次性预计算 512×512 原始光效 LUT、256×512 亮度/光效调色板、噪声行列缓存和噪声缩放索引表，运行时只查表；与预览 GIF 的 Python 模拟参数一致 |
| `SpritePixelCache` | 按 `sprite.textureRect` 把原版不可读贴图通过 GPU Blit + ReadPixels 拷成 CPU 像素缓存，并预先算好每个像素的亮度 |
| `OverlaySurface` | 一块 `RawImage` + 按 32px 分桶复用的 `Texture2D`，逐像素写入后一次性上传；纹理引用和 `uvRect` 没变时不重复赋值，避免每帧触发 Canvas 重建 |
| `WaveRingGraphic` | 自绘环形 UI 网格：人物环和准星环各自按 12px 弧长分段（48–144 段），环半径由同一套环形波浪公式生成，贴 4×256 发光渐变纹理，不依赖图片资源或自定义 Shader |
| `EtherealGlintLayers` | 把叠加层对齐到枪精灵 / 准星的屏幕像素矩形；计算人物环（圆心=人物屏幕中心，目标半径=到武器最远角点的距离）和准星环（圆心=准星中心，目标半径=准星外接圆）参数；管理画布层级与环形波浪 Overlay 画布 |
| `EtherealGlintWatcher` | 常驻 `DontDestroyOnLoad`，订阅 `Ammo.infiniteAmmo.ToggleEvent`，状态机驱动 `Idle → Entering → Active → Exiting` |

几个关键选择：

- **不 Harmony 改原版逻辑、不加载自定义 Shader**：只监听 `BoolToggle.ToggleEvent`，所以虚无符文结束的 `UnFlip()` 以及其它任何切换 `infiniteAmmo` 的来源都会自动同步。
- **枪的定位是屏幕空间反算**：正交相机 `ScreenToWorldPoint` 反算每个屏幕像素的世界坐标，再把「屏幕 → 世界」的线性变换与每帧缓存的 `worldToLocal` 矩阵相乘，逐像素只做直线增量 → `sprite.bounds` 归一化 UV → 采样源贴图。枪的旋转（`PointAtMouse` 朝左翻转）、缩放、换枪、LMaxWeapons 代码生成的贴图都能自动对齐。
- **逐像素覆盖与圆环共用同一套半径公式 `RingBaseRadius` / `RingRadius`**：环扩散到哪，滤镜边界就到哪，不会出现光环和滤镜错位。覆盖阶段留了波浪内凹余量，保证环扫完时整个目标都被盖住、不会漏边；之后光环继续微扩并淡出消散。
- **进入/退出方向相反**：进入时环内变滤镜、环外保持原样；退出时环内恢复原图、环外保持滤镜，最后整个目标恢复。
- **层级**：枪叠加层放在游戏主 Canvas 第一个子节点（盖住枪，但在 HUD、暂停菜单、升级图鉴之下）；准星叠加层与环形波浪共用同一块顶层 `ScreenSpaceOverlay` 画布——优先借挂比本模组 30000 更高的常驻 Overlay 画布（例如 LMaxCodex 画在最顶层的准星补绘层 32767，否则准星会被它的 `cursorGhost` 盖住并显示成原版红圈），找不到时才回退到本模组自建的 `sortingOrder = 30000` 画布；同画布里环形波浪排在最上层。
- **状态机抗抖动**：如果进入过渡还没走完虚无就结束，会等进入铺满后再接退出；退出途中再次虚无同理。全程用 `Time.unscaledDeltaTime`，暂停菜单里过渡仍能走完。
- **性能**：每帧只处理枪和准星屏幕上实际占据的像素。单把枪时走快速路径：按屏幕行把旋转矩形裁剪成有效像素区间，跳过四角空白；整个逐像素循环内联查表、直接写像素缓冲，不再逐像素调用 Unity `Transform` / `RectTransformUtility` / `Mathf` 或方法调用。多把枪走通用裁剪路径。环形波浪网格只在过渡的约 0.6 秒内刷新。

### 已知边界

- 枪贴图若被图集打包且发生旋转（`packingRotation != None`），当前 `textureRect` 采样不处理旋转；原版和现有模组的枪贴图未遇到这种情况。
- 仅对 `SpriteRenderer` 列表（`Gun.gunSprites`）里的枪本体生效；枪口焰等不包含在该列表内的独立粒子/特效不会被染色。

## 功能二：升级选择慢动作渐变

选择升级（三选一或 20 级枪械进化）时，原版会瞬间把时间倍率切到 0 直接定格。现在改成：

- **弹出升级界面时**：周围世界的时间倍率按 smoothstep 曲线从当前值平滑降到 0（默认 1.2 秒），期间敌人、弹幕、计时器都以减速状态继续运行，降完后才真正进入原版暂停并弹出升级界面。若菜单显示得比渐停早、玩家抢在渐停结束前就点选，会先自动把渐停收尾成真正暂停再走提前收尾，避免状态错位。
- **选完升级后**：原版在菜单收起后会硬等 1 秒才 `UnPause`/回战斗状态，这段时间世界完全定格，就是「选完卡一下」的来源。现在改为只等 `ResumeDelay` 让菜单收起动画开始播放，就解除暂停并把时间倍率从 0 按 smoothstep 曲线平滑恢复到正常值（默认 1.8 秒），三选一和 20 级枪械进化都走这套提前收尾。
- **不影响其它暂停**：ESC 暂停菜单、宝箱、恶魔交易、夏娜光环等其它 `PauseController.Pause()` 调用完全走原版瞬间暂停；过渡途中如果被其它暂停打断，会立刻放弃慢动作过渡并把时间控制权交还原版。
- **可配置**：在 `BepInEx/config/com.lmaxrouter.mtd.optimizationsandfixes.cfg` 的 `[LevelUpSlowMotion]` 中调整：
  - `SlowDownDuration`：进入升级时的渐停时长（秒，默认 `1.2`，填 `0` 恢复原版直接暂停）
  - `ResumeDuration`：选完升级后的渐恢复时长（秒，默认 `1.8`，填 `0` 恢复原版直接恢复）
  - `ResumeDelay`：选完升级后等待菜单收起动画的延迟（秒，默认 `0.2`；原版这里硬等 1 秒）

### 怎么实现的

| 模块 | 职责 |
|---|---|
| `LevelUpDilationMath` | 纯计算层：只做进度到时间倍率的 smoothstep 缓动插值，不碰 Unity 场景 |
| `LevelUpTimeDilationDriver` | 常驻 `DontDestroyOnLoad` 组件：阶段状态机 `Idle → SlowingDown → PausedBySelection → Resuming`；每帧用 `Time.unscaledDeltaTime` 推进进度并写 `Time.timeScale`，渐停完成后再调原版 `Pause()` 让 `isPaused` 与所有原版检查一致 |
| `LevelUpTimeDilationPatches` | Harmony 挂点：`PowerupMenuState.Enter` / `GunEvoMenuState.Enter` 前缀打选择标记，`PauseController.Pause()` 前缀拦截升级暂停，`PauseController.UnPause()` 后置接住恢复过程（原版瞬间设回 1 的倍率改为驱动从 0 平滑抬升），`PowerupMenuState.OnConfirm` / `GunEvoMenuState.OnEvoClicked` 后置提前结束原版选完后的 1 秒硬暂停并开始渐恢复 |

## 更新日志

### 1.1.2
- 慢动作再拉长：`SlowDownDuration` 0.8 → 1.2 秒，`ResumeDuration` 1.0 → 1.8 秒。
- 提前点选保护：如果玩家在菜单刚弹出、渐停还没走完时就点了升级/进化，会先把渐停立即收尾成原版暂停，再走提前收尾，避免因渐停时长变长导致状态错位。
- 内部抽出 `EnterNativeSelectionPause()`，统一渐停完成时和抢点时的「定格 + 原版 Pause」逻辑。

### 1.1.1
- 修复：选完升级后「恢复没生效、还是卡一下」——原版 `PowerupMenuState.EndLevelUpAnimationCR` 在菜单收起后硬等 1 秒才 `UnPause`，这 1 秒里世界完全定格；现在在 `OnConfirm` 后置直接停掉这段尾部等待，只等 `ResumeDelay`（默认 0.2 秒）就让菜单收起并开始渐恢复。20 级枪械进化同样在进化装备后提前回战斗状态，不再等剩余 1 秒。
- 调整默认慢动作时长：`SlowDownDuration` 0.35 → 0.8 秒，`ResumeDuration` 0.5 → 1.0 秒，新增 `ResumeDelay` 默认 0.2 秒。
- 实机验证：
  - 三选一：点击「选择」后 0.25 秒即 `UnPause + ChangeState<CombatState>`，倍率在接下来 1.0 秒内从 0 平滑升到 1；不再出现原版 1 秒死停。
  - 枪械进化：点击进化卡片后 0.3 秒完成装备并 `ChangeState<CombatState>`，倍率同样 1.0 秒平滑升到 1。
  - 渐停阶段 `Time.timeScale` 在 0.8 秒内从 `1.000 → 0.980 → 0.908 → 0.819 → 0.683 → 0.593 → 0.376 → 0.205 → 0.058 → 0.000` 平滑下降后 `isPaused` 才变为 `true`。

### 1.1.0
- 新增：选择升级（三选一 / 枪械进化）时慢动作渐停、选完后慢动作渐恢复；时长可配置，填 0 可关闭。
- 实机验证：进入升级时 `Time.timeScale` 在 0.35 秒内按 `1.000 → 0.944 → 0.741 → 0.607 → 0.324 → 0.144 → 0.007 → 0.000` 平滑下降，`PauseController.isPaused` 在降到 0 的那一刻变为 `true`；选完后 `paused=false`，倍率在 0.5 秒内按 `0.003 → 0.074 → 0.260 → 0.402 → 0.649 → 0.826 → 0.926 → 0.987 → 1.000` 平滑恢复。

### 1.0.2
- 过渡效果改为环形波浪：一个独立的不规则发光圆环从人物中心向外扩散，覆盖整个武器后淡出消散；准星上另有自己的小圆环从准星中心扩散覆盖准星后消散。进入时环内变滤镜、退出时环内还原。
- 环的扩散半径由「人物中心到武器最远角点」/「准星外接圆」动态计算，覆盖阶段带波浪内凹余量，保证目标和滤镜边界严格重合。
- 去掉原本横贯全屏的波浪线和 `BoundaryTopDown` 逐屏坐标逻辑，改为环形的 `RingBaseRadius` / `RingRadius` / `RingCoverage`。

### 1.0.1
- 性能优化：解决开启虚无附魔光效后发卡的问题。
  - 波浪线宿主画布缓存存活状态，不再每帧 `Resources.FindObjectsOfTypeAll<Canvas>()` 全量扫描分配数组。
  - 光效公式预计算成查找表和调色板（启动时约 0.1 秒一次性完成），运行时逐像素只查表；`OverlaySurface` 纹理/`uvRect` 未变化时不重复赋值，避免每帧触发 Canvas 重建。
  - 枪与准星渲染不再逐像素调用 Unity 的坐标换算接口；单把枪使用按行裁剪的快速路径，逐像素循环全部内联计算并直接写像素缓冲。
  - 实测 1080p、M.A.D.M.A.N. 光效持续期间单帧光效渲染耗时约 1.6 ms（枪约 1.4 ms、准星约 0.15 ms、纹理提交约 0.02 ms）。

### 1.0.0
- 新增：虚无状态（`Ammo.infiniteAmmo`）下武器与准星的紫黑附魔光效。
- 新增：进入 / 退出的发光不规则波浪线由上至下扫过过渡，时长可配置。