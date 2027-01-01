# LMax 的优化和修复（LMax Optimizations and Fixes）

《20 Minutes Till Dawn》模组 · 插件 GUID：`com.lmaxrouter.mtd.optimizationsandfixes` · 版本 1.6.2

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

## 功能三：选枪/选人界面描述溢出修复

原版选枪界面的武器描述文本框和人物选择界面的人物描述文本框都是固定高度（`overflow = Overflow`），长描述会直接画到框外。现在两套界面共用同一套处理：

- **默认只显示固定区域**：选枪界面显示原来的 480×40，超出部分被矩形遮罩裁掉，不会溢到武器/人物列表或其它界面上；人物选择界面收起高度同样按 40 算，保证原本能显示两行的人物描述完整可见。
- **鼠标悬停或按住 Ctrl 时显示深绿外扩边框**：描述范围外圈画一圈压暗过的深绿色（`#243D31`，只比面板底色亮一点点）边框；普通收起状态不显示边框。边框整体向视口外侧扩出 2 个画布单位（边框内沿在文字区域外 0.5 单位），不会压住左侧第一个字。
- **鼠标移到描述区域上，或按住 Ctrl**：视口顶部保持固定，向下展开到 3 倍高度（40 → 120），并铺上原面板同色 `#272030` 的矩形背景，盖住下方被遮住的武器/人物图标，保证文字可读；两者是「或」的关系，鼠标悬停和按住 Ctrl 都会展开并显示边框。
- **展开后仍显示不全**：描述右侧出现细长的纵向滚动条（4 个画布单位宽，轨道深绿、滑块灰绿），内容给滚动条让出 9 个画布单位宽度并按新宽度重新量高度；支持鼠标滚轮（一格 24 个画布单位）和拖动滚动条。按住 Ctrl 时滚轮不需要把鼠标放在描述框上，在选枪/选人界面任意位置滚动都能滚描述。
- **鼠标移出描述区域（且没按住 Ctrl）**：收回到 480×40，并重置回顶部、隐藏滚动条和边框。
- **左下角操作提示**：描述区域左下角固定显示深绿色小字「按住 Ctrl 展开，按 Alt 开关单独窗口」；底部铺一条同面板底色 `#272030` 的不透明提示条，盖住滚到这一带的正文，内容高度也额外预留提示条高度，滚到底时最后一行停在提示条上方。
- **按 Alt 查看大窗口**：在画布顶层弹出居中大窗口（半透明遮罩 + 深绿面板 `#16241E` + 深绿边框），用比原描述大一号的字体（原 9 → 默认 10）完整显示当前描述；再按一次 Alt 关闭。大窗口打开期间底层描述框保持收起并拦截界面点击，离开当前界面时自动关闭。
- **可配置**：在 `BepInEx/config/com.lmaxrouter.mtd.optimizationsandfixes.cfg` 的 `[GunDescriptionOverflow]` 中调整（段落名沿用旧名以兼容已有配置，同时作用于选枪与选人两个界面）：
  - `HoverHeightMultiplier`：悬停或按住 Ctrl 时展开到的总高度倍数（默认 `3`，即 40 → 120；填 `1` 关闭展开）
  - `ScrollWheelStep`：滚轮一格滚动的画布单位数（默认 `24`；悬停滚轮与 Ctrl+滚轮共用）
  - `LargeWindowFontSizeBonus`：Alt 大窗口字体比原描述字号大多少号（默认 `1`，即 9 → 10）

### 怎么实现的

| 模块 | 职责 |
|---|---|
| `DescriptionOverflowLayoutMath` | 纯常量/计算：滚动条几何、给滚动条让出的宽度、内容底部余量、是否溢出、取整后的内容高度、边框/大窗口几何与颜色、滚轮原始值与 UI 值到「格数」的归一化 |
| `DescriptionUiBuilder` | 纯 UI 积木：给任意 RectTransform 内部四边画边框，支持整圈向外扩 `outset`（描述视口与 Alt 大窗口共用，不拦截射线）；创建描述框左下角的提示条 `HintFooter` / `HintText`，复用原描述 TMP 字体、7 号深绿色小字 |
| `DescriptionOverflowViewport` | 挂在视口上的组件：处理 `IPointerEnterHandler` / `IPointerExitHandler` / `IScrollHandler`，轮询键盘的 Ctrl / Alt 状态，维护展开、边框显隐与滚轮状态，切换视口高度、内容宽高、ScrollRect 启停和滚动条显隐，并重置滚动位置；通过绑定 `<Mouse>/scroll` 的 `InputAction` 捕获 Ctrl+滚轮 |
| `DescriptionLargeWindow` | 挂在 Canvas 顶层的大窗口组件：全屏半透明遮罩 + 居中深绿面板 + 深绿边框 + 文本区；首次打开时克隆原描述 TMP 继承字体/材质/行距，字号加 `LargeWindowFontSizeBonus`，按文本实测高度自适应面板高度 |
| `DescriptionOverflowFactory` | 首次 `SetProperties` 后搭建 UI：创建 `DescriptionViewport`（面板同色 Image + 子节点 `ContentClip` 上的 `RectMask2D` + `ScrollRect` + `HintFooter` 提示条 + 默认隐藏的 `DescriptionBorder` 子节点），把原 `Description` TMP 原样移入 `ContentClip` 作为 content，创建右侧 `Scrollbar` 和 Canvas 顶层的 `DescriptionLargeWindow`，保留原 TMP 组件与 `descriptionTMP` 引用不动；按描述组件具体类型缓存 `descriptionTMP` 字段 |
| `DescriptionOverflowPatches` | Harmony 挂点：同时挂 `GunDescription.SetProperties(GunData)` 与 `CharacterDescription.SetProperties(CharacterData)` 后置，每次换枪/换人刷新内容高度和滚动条状态 |

关键点：

- **不替换原 TMP、不改描述生成逻辑**：只调整 `Description` 的父级和 RectTransform，`GunDescription.descriptionTMP` / `CharacterDescription.descriptionTMP` 仍指向同一对象，所以 `LMaxOptimizationsAndFixes` 生成的描述文本和以后新增的武器/人物都会自动生效。
- **选枪与选人共用同一套实现**：`GunMenu` 与 `CharacterMenu` 都继承 `flanne.UIExtensions.Panel`，组件直接用父级 `Panel.interactable` 判断当前菜单是否活跃；`EnsureInstalled` 接收通用的 `Component`，按具体类型缓存 `descriptionTMP` 字段，不再为人物页复制一套代码。
- **不改父级 `VerticalLayoutGroup`**：视口用左上 pivot，竖直布局计算 `anchoredPosition.y = -(pos + height * (1 - pivot.y))`，pivot.y = 1 时 `y = -pos`；展开/收起只改变高度，NameTMP / Stats 的位置保持在原处。视口顶边按原 TMP 的真实高度与 pivot 反推，人物描述从 17 扩成 40 时只向下延伸、不会整体上移。
- **高度测量不依赖布局重建**：用 `TMP_Text.GetPreferredValues(text, width, 0)` 在指定宽度下直接量换行后的高度，向上取整并留 1 单位底部余量；展开时若给滚动条让位，再按窄 9 单位重算一次换行高度。
- **边框显隐独立于展开状态**：边框是默认隐藏的独立子节点 `DescriptionBorder`，只有「所属菜单可交互 + 未打开大窗口 + 鼠标悬停或按住 Ctrl」成立时才显示；普通收起状态隐藏，悬停 / Ctrl 切换时不需要重新排版。
- **收起与展开状态**：收起时 `ScrollRect` 关闭，内容保持顶部对齐；展开且溢出时才启用 `ScrollRect` 并绑定右侧滚动条，避免无滚动条时内容被误滚动。
- **滚轮单一入口**：`ScrollRect.scrollSensitivity` 固定为 0，指针悬停在描述框上时由视口的 `IScrollHandler` 自己滚、按住 Ctrl 时由全局 `InputAction` 记录格数后在 `Update` 里统一滚，两条路径互斥，不会同一格滚两遍。Input System 不同平台的原始滚动值量级不同（±120 / ±20 / ±1），`RawScrollToNotches` / `UiScrollToNotches` 按量级分段换算成格数。
- **只在各自的界面生效**：Ctrl / Alt / Ctrl+滚轮 都先检查父级 `Panel.interactable`，标题界面或另一个菜单隐藏时不会误触发；离开当前界面会关闭大窗口、收起视口并隐藏边框。
- **Alt 大窗口**：建在根 Canvas 的最后一个子节点，带全屏半透明遮罩（`raycastTarget = true`，拦截底层界面的点击/悬停）；面板宽度 `min(640, 画布宽 - 48)`，高度按 `TMP.GetPreferredValues` 实测自适应并夹在 `160..400` 之间，居中显示。克隆的是原描述 TMP，所以字体、材质、富文本标签和以后新增内容都会自动一致。

## 功能四：原版性能优化与静态爆炸 Trigger 化（1.2.0）

这一版针对原版（不含 LMaxWeapons 自己的武器逻辑）做了系统性的运行期减负，所有补丁都独立 try/catch 安装，某一组失败只跳过该组并记录日志，不影响其它组和原版流程。代码拆在 `PerformanceOptimizations.cs` 和 `ExplosionTriggerOptimizations.cs`，配置项在 `BepInEx/config/com.lmaxrouter.mtd.optimizationsandfixes.cfg` 的 `[Performance]` 段落。

### 配置项

| 配置键 | 默认值 | 说明 |
|---|---:|---|
| `FlockNeighborRefreshFrames` | `4` | `AIController.GetClosestAI` 群聚邻居查询的错峰周期（帧）；按 `AIComponent.GetInstanceID() % 帧数` 分摊到不同帧，每次查询仍走原版物理检测，只是每个怪最多每 N 帧刷新一次邻居结果 |
| `ExplosionPlayerKnockbackSpeed` | `30` | 原版静态爆炸转为 Trigger 后，替代原先实心碰撞推挤玩家的手写径向速度；填 `0` 完全不推玩家 |
| `OverlapBufferSize` | `64` | `BurnOnWalk` / `ThunderGenerator` 的 `OverlapCircleNonAlloc` 复用缓冲初始大小；超过缓冲上限时自动退回 `OverlapCircleAll`，不会漏目标 |
| `SoundPoolInitialSize` | `16` | 音效池预创建的 `AudioSource` 数量；不够时随用随加，不会因为预建数量限制并发 |
| `SoundMaxConcurrentPerEffect` | `32` | 同一音效同时最多播放多少路（原版为 10，1.6.2 起可配置，范围 1~128）；达到上限时抢占该音效最早一路并复用它的池化 `AudioSource` 继续播新声音，避免攻速过快时开火音效断断续续（`Gunfire_SFX` 单段约 0.615 秒，攻速翻几倍后同时发声很容易超过原来的 10 路） |
| `ProjectileSweptCollision` | `true` | 高速弹体扫掠防穿透开关（1.5.0）；关闭后所有移动体恢复原版单步 `MovePosition`，不安装 `MoveSystem2D.FixedUpdate` 替换 |
| `ProjectileSweepSkin` | `0.01` | 扫掠夹到接触点后向目标内嵌入的皮肤厚度（世界单位，代码钳制在 `0.0001`~`0.1`）；保证 `OnCollisionEnter2D` 稳定触发 |

### 原版性能优化内容

| 模块 | 改了什么 | 为什么 |
|---|---|---|
| `EnemyAndAIPatches` | `EnemyFinder.GetClosestEnemy` 直接遍历 `AIController.aiComponents` 找最近敌人；`GetRandomEnemy` 改成单次遍历蓄水池采样；`AIController.FixedUpdate` 维护固定帧计数，`GetClosestAI` 按实例 ID 错峰缓存最近邻居，`ignoreFlock` 或 `maxMoveSpeed <= 0` / 非 Enemy 层直接返回 null；`ThunderOverTime.GetNewTarget` 直接遍历注册表挑合法敌人 | 原版每帧每个 AI 都做一次 `AIController.SharedInstance.enemies` 列表拷贝和全量距离计算，群聚时是 O(N²) 且持续产生 GC；另外顺手修掉原版 `ThunderOverTime.GetNewTarget` 最后从「未过滤数组」取随机元素的越界/选错目标 bug |
| `SoundEffectRuntime` / `SoundEffectPoolDriver` / `SoundEffectPatches` | 完全接管 `SoundEffectSO.Play`：按 `so.name` 统计同时播放数（1.6.2 起上限由 `SoundMaxConcurrentPerEffect` 控制，默认 32；原版 10；达到上限时抢占最早一路继续播新声音），从常驻源池借 `AudioSource` 播放，到点且确实播完后再回收禁用而不是每次 `new GameObject` + `Destroy`；外部传入的 `AudioSource` 仍按原版 `Destroy(go, 时长)` 处理；音量、SFXVolume、半音和音高随机与原版一致 | 原版每次播放都新建 GameObject / AudioSource、再 `Destroy`，并用 `async Task.Delay` 异步减计数，高频射击/爆炸时 GC 和对象创建开销很大；1.6.2 修复高攻速下超过 10 路并发时直接丢弃新开火音效导致的断断续续 |
| `FastModifierNotify` / `DamageNotificationPatches` | `IntExtensions.NotifyModifiers(int,...)` 与 `FloatExtensions.NotifyModifiers(float,...)` 先查 `NotificationCenter._table` 有没有监听者，没有就直接返回原值；有监听者时从可复用 `List<ValueModifier>` 池取 buffer，按 `sortOrder` 排序后应用。`Health.TakeDamage` 逐行复刻原版流程，用静态缓存的 `Tweak{Type}Damage` / `Kill{Type}` 事件名和 `<HP>k__BackingField` 直接写血，不再每次插值字符串和分配 List/通知对象 | 原版这两条路径在每次伤害、每次属性计算时都会分配列表和字符串；事件触发顺序与原版保持一致 |
| `ObjectPoolPatches` | `ObjectPooler.GetPooledObject` 一次取列表和游标，环扫全部 `count` 个槽位；扩容路径与原版一致。`ObjectPoolItemToPooledObject` 前缀挂载静态爆炸 Trigger 化 | 原版从 `pos + 1` 扫到 `pos + count - 1`，会漏掉游标当前指向的槽位；这里顺便修正并减少重复字典查询 |
| `MoveSystemPatches` | `MoveSystem2D.Register` 去重；`MoveComponent2D` 失活时从移动表移除，重新激活时由挂在同一物体上的 `MoveComponentActivationWatcher` 补回；原版 `Start` 登记路径保留 | 原版每物理帧遍历所有注册过的 `MoveComponent2D`（包括对象池里失活的子弹）再判断 `activeSelf`；由于原版没有 `OnEnable`，不能简单在失活时删除，否则池化复用后子弹不会再移动，所以用启停观察器保证复用正常 |
| `MiscGcPatches` | `PersistentHarmBasedOnGunDamage.DealDamage` 复用 `List<Health>` 快照；`SporeFlower.Attack` / `SpraySpores` 复用碰撞缓冲并保持原版数量上限；`BurnOnWalk.Update` 用 `OverlapCircleNonAlloc` 复用缓冲；`ThunderGenerator.GenerateAt` 伤害值提到循环外计算一次并用复用缓冲；`DamagePopupSpawner.OnDamageTaken` 按伤害数字 0..1023 惰性缓存字符串；`PlayerController.UpdateAnimation` 用 `Animator.StringToHash` 预缓存参数哈希 | 原版这些小系统每个怪/每次受击都会 new 数组或做字符串拼接/哈希，属于零散但持续的 GC 来源 |

### 原版静态爆炸 Trigger 化

目标是把原版那些「靠实心碰撞推挤 + `OnCollisionEnter2D`」的静态爆炸体改成无物理求解的 Trigger，击退和触发效果改由桥组件手写，逻辑对齐原版组件：

- **转换流程**：在 `ObjectPooler` 把模板塞进对象池前，`ExplosionTriggerConverter.CreateConvertedTemplateIfNeeded` 检查模板是否为候选静态爆炸：排除投射物（带 `MoveComponent2D`）、AI、玩家、召唤物、敌方区域弹幕、持续伤害区、碰撞通知组件、带 Dynamic 刚体的对象、Enemy 层或 tag 含 Enemy 的对象；必须有启用的非 Trigger 碰撞体；必须含 `HarmfulOnContact` / `FreezeOrHarm` / `Knockback` / `BurnOnCollision` / `TriggerOnHitEffects` 之一；必须有 `TimeToLive` 或 `Knockback`。符合条件的克隆一份作模板，全部 `Collider2D.isTrigger = true`，`Rigidbody2D` 改为 Kinematic 并打开 `useFullKinematicContacts`，挂上桥梁组件，后续对象池实例化都继承这份克隆。
- **桥组件**：`KnockbackTriggerBridge` 复刻 `Knockback` 的免疫检查、`Passive` 排除、自身移动方向优先和径向速度赋值；`BurnTriggerBridge` 复刻 `BurnOnCollision` 的 `tag.Contains(hitTag)`；`FreezeTriggerBridge` 复刻 `FreezeOrHarm` 的「未冻先冻、已冻改打 `DamageType.None`」；`HitEffectsTriggerBridge` 发送原版 `Projectile.ImpactEvent`；`OriginalExplosionPlayerKnockbackBridge` 替代原版实心碰撞对玩家 Dynamic 刚体的推挤，按配置速度给玩家一次径向初速度。`HarmfulOnContact` 本身已有 `OnTriggerEnter2D`，保留原样直接生效。
- **范围**：`PF_GrenadeExplosion`、`PF_BombExplosion`、`PF_OverloadExplosion`、`PF_FireExplosion`、`PF_FireExplosionSmall`、`PF_SporeExplosion`、`BigBoomerExplosion`、`PF_Shatter`、`Shockwave`、`PF_LunaBlackHoleDamage`、`WildMagicFireSpreader`、`FreezeOrHarm`、`Knockback*` 系列等符合筛选的模板会在第一次进对象池（场景预配置或运行时 `AddObject`）时自动转换；带 `MoveComponent2D` 的飞行物/火焰波/子弹和敌方攻击体不会被误转。
- **实机验证**：进入战斗场景时日志确认转换了 `PF_FireExplosion` 和 `PF_FireExplosionSmall`（其余武器相关爆炸在对应武器运行时加入对象池时才转换）；左轮池化子弹在重玩多次后仍能正常发射和移动；M.A.D.M.A.N. 对局可正常进入并运行。

### 兼容性说明

- `ObjectPooler.GetPooledObject` 修正了原版漏扫游标槽位的问题，所以同池里可能更早复用原本要等到下一轮才检查到的对象；对象池语义不变，只是不再跳过当前槽位。
- 错峰群聚查询默认每 4 帧刷新一次邻居缓存，`FlockNeighborRefreshFrames = 1` 可恢复每帧刷新（仍保留无物理查询的 `ignoreFlock` 提前返回）。
- 原版静态爆炸改成 Trigger 后，玩家被爆炸推挤不再走 Unity 物理求解，统一由 `ExplosionPlayerKnockbackSpeed` 控制；不想被原版爆炸推开时把它设为 `0`。
- 所有性能日志走 BepInEx 日志源（`LMax Optimizations and Fixes`），默认配置下也会写入 `LogOutput.log`；启动失败或某个子组补丁安装失败会明确写出「跳过该优化」的告警。

## 功能五：描述修正与子弹大小曲线描述（1.4.0）

本模组不改变原版玩法行为。描述修正从 `LMaxBalance` 挪入本模组（`DescriptionCatalog.cs` / `DescriptionPatches.cs`），负责把审计过的不一致描述改成由共享常量源 `Shared/LMaxTuning.cs` 的 `LMaxShared.Tuning` 拼装生成（覆盖 Powerup / GunEvolution / CharacterData / RuneData / GunData），并修掉原版用 `Mathf.FloorToInt` 显示负百分比少 1% 的问题。两个模组各自把 `Shared/LMaxTuning.cs` 源码链接编译进自己的 DLL，**DLL 之间没有程序集引用**。

子弹大小对数递减曲线本身会改变原版行为，玩法补丁在 `LMaxBalance` 的 `ProjectileSizeCurve.cs`（纯公式 `LMaxShared.ProjectileSizeCurveMath` 放在共享常量源里，参数 `Tuning.ProjectileSizeCurveB` 默认 0.6，不设上限）。本模组只负责把升级选择界面里「子弹大小 +X%」描述按同一条曲线修正为**当前玩家原始 `ProjectileSize` 倍率下的实际边际增益**：

- 初始状态选大口径子弹（原始 +40%）：`f(1.4)/f(1)-1≈+29.7%` → 显示 `+30%`；
- 已有一层（原始 x=1.4）再选一层：`f(1.8)/f(1.4)-1≈+20.1%` → 显示 `+20%`；
- 主菜单/图鉴没有玩家时按基础 `x=1` 显示静态等效增益；颜色沿用原版正向 `#f5d6c1` / 负向 `#fd5161`，四舍五入到整数百分比。
- 代码在 `ProjectileSizeDescriptionCorrection.cs`，`DescriptionPatches` 在替换完 `DescriptionCatalog` 文本后统一调用它；Powerup / GunEvolution 的 getter 后置统一设 `Priority.Last`。

## 功能六：高速弹体扫掠防穿透（1.5.0）

**问题**：子弹飞得太快时会直接穿过敌人，不造成伤害甚至不触发命中特效/爆炸。根因是原版所有飞行物都由 `MoveSystem2D.FixedUpdate` 每物理帧对 Kinematic `Rigidbody2D` 调用一次 `MovePosition` 做离散位移；Kinematic 刚体不参与 Unity 连续碰撞检测（CCD），单帧位移超过目标碰撞体沿运动方向的窗口时，终点不在目标内部，Unity 就不会产生 `OnCollisionEnter2D`。50Hz 物理步下，半径 0.45 的小怪碰撞窗口约 1.15 世界单位，阈值约 57.5 弹速（左轮基础 40，弹速每点 +25%，点两次就到 60）；Boss 窗口约 2.25，阈值约 112.5。

**方案**：不降弹速、不改刚体类型、不手动复制命中逻辑。新增 `SweptMotionSystem.cs`，在 `MoveSystem2D.FixedUpdate` 每次 `MovePosition` 前对「非 AI 的实心移动体」用 `Rigidbody2D.Cast` 按它自己的真实碰撞体形状扫掠，找到最早接触点后把目标夹到「接触点 + 极薄 skin」处，让 Unity 物理步照常产生原版的 `OnCollisionEnter2D` —— 伤害、穿透递减、弹射、`ImpactEvent`、`ProjectileExplodePatch` 爆炸等全部保持原逻辑。

**接触帧处理（1.5.0 实现时必须知道的细节）**：两个 Kinematic 刚体之间启用 `useFullKinematicContacts` 时，`MovePosition` 把子弹嵌入接触点后的碰撞事件要到**下一次物理步**才派发。如果下一帧立刻继续按原速位移，事件执行时 `transform.position` 已经跑出去一大段：高速+爆炸狙时子弹会先跳出 20 单位再触发回调，`SpawnExplosion` 在回调里读到的坐标就是子弹飞出去的位置，爆炸会炸在远处而不是命中点（实测 1000 弹速时爆炸生成在 23.9，目标只吃到直伤 10）。因此扫掠真正夹到接触点时会给该移动体打一个「下一物理步原地停留」标记：停留那一步不调用 `MovePosition`，让 Unity 在正确接触坐标上派发 `OnCollisionEnter2D`；非穿透弹随即失活，穿透弹从下一帧继续穿行，弹射弹也从真实接触点改向。停留只有 1 个物理步（50Hz 下 20ms），拖拽衰减、`vectorLastFrame` 更新与朝向旋转仍照常执行；对象失活回池时同步清理标记，避免复用首帧误停留。

**兼容范围**：
- 自动覆盖所有满足「走 `MoveSystem2D`、同物体无 `AIComponent`、刚体非 Static、子层级至少有一个启用且非 Trigger 的 `Collider2D`」的移动体：全部原版 `Projectile` 及其子类（`ExplosiveProjectile`、`SpawnOnDisableProjectile`、LMaxWeapons 爆炸狙等，`sharedassets0` 里 33 个 Projectile 归属 prefab + `sharedassets1` 的 4 个中带实心碰撞体的部分）、追猎武器/召唤飞弹/冰锥（`PF_Crow` / `PF_DeerFriend` / `PF_MagicSword` / `SpiritSummon` / `PF_Icicle`）、敌方弹体（`EyeMonsterProjectile` / `PF_CultistProjectile`）等。
- 不覆盖（保持原版路径）：敌人/Boss 带 `AIComponent` 的行走移动；纯 Trigger 或无碰撞体的飞行物（例如根节点无任何 `Collider2D` 的 `PF_FrostMoth`）；Static 刚体。
- 物理层过滤按当前 `Physics2D.GetIgnoreLayerCollision` 逐层实时生成并按物理帧戳缓存，不把 Trigger、拾取物、界面层扫进来；不会把不同层的对象错误挡停。
- 若第三方模组也 Harmony patch `MoveSystem2D.FixedUpdate`，可能与本模组的替换前缀冲突（本仓库其余模组均未 patch 该方法，游戏内现有模组清单已核查）。

**实机验证**（LMaxTestMap，临时探针插件已经移除）：
- 左轮 1000 弹速单目标伤害 10；1000 弹速穿透 2 串排三目标各掉 10；60 弹速中速对照伤害 10；向上 1000 弹速伤害 10；`bounce=1` 弹速 150 命中后弹出且以真实接触点为起点改向（探针 `bouncedBack` 字段因地图附近有树会朝树弹、条件写死为回弹，属探针断言问题，实际伤害与弹射均正常）；出生点与目标重叠 1000 弹速伤害 10。
- 爆炸狙击枪 1000 弹速单目标：直伤 10 + 爆炸 10 共 20（HP 24→4），爆炸对象生成在接触点 `(3.9,0)`，不再跑到池位 23.9；直接调用 `SpawnExplosionAt` 的 Trigger 爆炸链路由 4 HP 继续击杀验证正常。
- `Release` 构建 0 警告 0 错误；`com.lmaxrouter.mtd.optimizationsandfixes.cfg` 已自动写入 `ProjectileSweptCollision = true` 与 `ProjectileSweepSkin = 0.01`。

## 功能七：每实例独立窗口控制与自由拖拽缩放（1.6.0）

**问题**：原版窗口模式/分辨率只存在 `HKCU\Software\flanne\MinutesTillDawn` 的 `PlayerPrefs` 里，同一台电脑上的多个游戏副本共享同一份状态。之前用「启动前改注册表 + 顺序启动」只能做到启动瞬间不同，任何一个实例打开设置页或改全屏/分辨率都会把其它实例带偏；而且原版窗口化是 `WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX` 的固定大小窗口，不能拖边缘改大小。

**方案**：把窗口控制并入本模组（不新建独立插件、不改联机模组），配置写在各游戏副本自己的 `BepInEx/config/com.lmaxrouter.mtd.optimizationsandfixes.cfg` 里：

- `[Window]` 配置（每个副本独立自播种）：
  - `Fullscreen`：本实例是否全屏（`true` 默认，保持原版全屏；`false` = 窗口化并按 `Width` / `Height` 打开）
  - `Width`：窗口化初始客户区宽度（默认 `1280`，实际使用时夹在 `MinWidth..7680`）
  - `Height`：窗口化初始客户区高度（默认 `720`，实际使用时夹在 `MinHeight..4320`）
  - `Resizable`：窗口化时是否允许鼠标拖拽窗口边缘/四角自由改大小并显示最大化按钮（默认 `true`）
  - `MinWidth` / `MinHeight`：自由拖拽时的最小客户区尺寸（默认 `640` / `360`，钳制范围 `320..3840` / `180..2160`）
  - `RememberSize`：拖拽结束或退出时是否把实际客户区大小写回本实例 cfg 的 `Width` / `Height`（默认 `true`；全屏或最大化时不覆盖）
- 多开示例：主实例保持默认全屏；把测试副本 A 的 cfg 设为 `Fullscreen = false`、`Width = 960`、`Height = 540`，副本 B 设为 `Fullscreen = false`、`Width = 1040`、`Height = 585`，直接同时启动即可各自打开成自己的窗口尺寸，不需要再改共享注册表，也不再需要 `启动窗口化.bat` 的注册表 priming。
- 自由拖拽：窗口化且 `Resizable = true` 时，通过 Win32 给 Unity 主窗口补上 `WS_THICKFRAME | WS_MAXIMIZEBOX`（`SetWindowLongPtr` + `SetWindowPos(...SWP_FRAMECHANGED)`），窗口边缘/四角拖拽、标题栏双击最大化/最小化按钮都可用；同时用 `SetWindowLongPtr(GWLP_WNDPROC)` 子类化窗口过程，在 `WM_GETMINMAXINFO` 里把最小拖拽外框限制为「`MinWidth/MinHeight` 客户区 + 当前边框厚度」，在 `WM_EXITSIZEMOVE` 鼠标拖拽结束时立刻把真实客户区大小写回本实例 cfg。Unity 会自动跟随窗口尺寸重排画面。**窗口过程子类只存在于“窗口化 + Resizable”期间**：收到 `WM_CLOSE` / `WM_DESTROY`、`OnApplicationQuit` / `OnDestroy` 以及切到全屏之前都会先把 `GWLP_WNDPROC` 恢复成原版窗口过程，避免 Unity 销毁窗口时回调已失效的托管委托。
- 原版设置页仍然可用且互不干扰：
  - 打开选项页触发 `OptionsSetter.Refresh` 时，前缀先快照共享 `PlayerPrefs` 的 `Fullscreen` / `ResolutionIndex`，临时换成本实例配置让原版刷新全屏文字、分辨率按钮状态等 UI，后缀立刻还原共享值；窗口化分支的 `SetResolution` 被前缀跳过，所以打开选项页不会把玩家拖好的窗口打回原版预设大小，也不会让本实例被别的实例的共享注册表状态切走。
  - 点击设置页的「全屏」按钮会切换本实例窗口并写回本实例 cfg 的 `Fullscreen`；点击「分辨率」按钮会在原版四个预设间循环，把结果写回本实例 cfg 的 `Width` / `Height` 并立即应用（同时保留可拖拽样式）；两个按钮造成的共享 `PlayerPrefs` 改动都会在后缀还原。
  - 打开选项页时分辨率文字更新为当前真实客户区尺寸（例如自由拖拽后的 `1164x661`），不再固定显示原版预设值。
- 手动改 cfg 后需重启对应实例生效；在设置页里改全屏/分辨率或拖拽窗口会即时生效并自动写回 cfg。

### 怎么实现的

| 模块 | 职责 |
|---|---|
| `WindowControlRuntime`（`WindowControl.cs`） | 配置读取与范围钳制、启动应用、设置页同步、Win32 句柄解析/样式维护/最小尺寸子类/拖拽结束保存、退出时恢复原窗口过程并兜底保存 |
| `WindowControlPatches` | Harmony 挂点：`OptionsSetter.Refresh` 前后缀（临时注入本实例状态 + 还原共享 PlayerPrefs + 保持当前窗口大小）、`OptionsSetter.SetResolution` 前缀（只跳过 Refresh 内部的预设分辨率切换）、`OnClickFullscreen` / `OnClickResolution` 前后缀（写回本实例 cfg、立即应用、还原共享 PlayerPrefs） |
| `WindowControlDriver` | 挂在常驻根对象上的组件，只在 `OnApplicationQuit` 恢复窗口过程并兜底调用一次尺寸保存、`OnDestroy` 做最终清理；不逐帧轮询 |
| `Native`（内嵌于 `WindowControlRuntime`） | 纯 Win32 P/Invoke 声明：`Get/SetWindowLongPtr`、`SetWindowPos`、`EnumThreadWindows`、`GetWindowRect/GetClientRect`、`IsZoomed`、`CallWindowProc`、`MINMAXINFO` 结构等 |

关键点：
- **每实例配置是唯一权威**：启动时 `ApplyInitialConfig()` 在插件 `Awake` 就按本实例 cfg 应用窗口；标题页/选项页 `Refresh` 只做 UI 同步和兜底，不再读共享注册表来决定本实例窗口模式。
- **Unity 分辨率提交会重置窗口样式**：`Screen.SetResolution(..., false)` 后 Unity 会用固定窗口样式重建外框，所以应用窗口化后会在当前帧立即尝试补样式，并在接下来两帧用一次性协程再补两次（`EnsureResizableAfterFrameCR`，事件驱动的生命周期等待，不是定时轮询）。
- **最小尺寸顺序**：`WM_GETMINMAXINFO` 必须先调用原窗口过程（DefWindowProc 会把 `ptMinTrackSize` 填成默认的 128x128），返回后再覆盖 `ptMinTrackSize`，否则会被默认值盖掉；边框厚度在普通窗口状态下用 `GetWindowRect - GetClientRect` 实时计算并缓存，最大化/全屏时用最近缓存。
- **不把自动尺寸写歪**：`RememberSize` 在全屏、最大化、`Screen.fullScreen` 或窗口句柄不可用时跳过；`Width/Height` 只在真实客户区尺寸变化时才写文件。
- **不污染共享 PlayerPrefs**：`Refresh` 与两个点击按钮的共享 `Fullscreen` / `ResolutionIndex` 都会在后缀恢复原值；其它选项（音量、震动、自动换弹、描边）仍走原版共享逻辑，不受影响。
- **退出时必须摘掉窗口过程子类**：1.6.0 点叉退出时 Unity 先销毁窗口，`DestroyWindow` 还会把 `WM_DESTROY / WM_NCDESTROY` 发给我们的托管 `WndProc`，此时 Mono/Unity 退出流程已回收托管代码，`CallWindowProcW` 回调到失效地址导致进程以 `0xc0000005`（BEX64）崩溃。1.6.1 在 `WM_CLOSE` 和 `WM_DESTROY` 进入时先保存原过程、把 `GWLP_WNDPROC` 换回原版，再用原过程处理当前消息；`OnApplicationQuit` / `OnDestroy` 再各兜底一次，并保证从窗口化切全屏前就摘掉子类（全屏窗口不再挂托管窗口过程）。恢复前会核对当前窗口过程是否仍指向我们的委托，不会误伤其它子类。

**实机验证**（Release 构建 0 警告 0 错误，隐藏桌面双开 + 临时探针插件测试后已移除）：
- 共享注册表 `Fullscreen=1` 不动，Host cfg `Fullscreen=false 960x540` 与 Client cfg `Fullscreen=false 1040x585` 同时启动：两窗口分别得到客户区 `960x540` 与 `1040x585`，样式均为 `0x14CF0000`（含 `WS_THICKFRAME | WS_MAXIMIZEBOX`）。
- 程序化模拟拖拽到外框 `1180x700`（客户区 `1164x661`）：窗口内容完整重排为 16:9 标题画面，样式保持可拖拽；`WM_GETMINMAXINFO` 返回最小外框 `656x399`（= 640+16、360+39）；发送 `WM_EXITSIZEMOVE` 后 Host cfg 立即写回 `Width = 1164 / Height = 661`，重启后直接以 `1164x661` 打开；最大化/还原正常且还原后样式与尺寸保持。
- Client cfg `Fullscreen=true` 启动：实际窗口 `1920x1080` 全屏（`style=0x94000000`，无窗口边框），证明全屏也由本实例 cfg 独立决定。
- 临时探针测试设置页：拖到 `1164x661` 后调用 `Refresh()`（共享 PlayerPrefs 故意设为 `Fullscreen=1 / ResolutionIndex=3`）→ 窗口保持 `1164x661` 窗口化、可拖拽样式保持、共享值仍为 `1 / 3`、全屏文字显示「关」、分辨率文字显示 `1164x661`；`OnClickResolution()` → 切到 `1200x675` 且 cfg 写回 `Width/Height`、共享 `ResolutionIndex` 不变；`OnClickFullscreen()` → 切到 `1920x1080` 全屏且 cfg `Fullscreen=true`、共享 `Fullscreen` 仍为 `1`；再次点击 → 回到窗口化 `1200x675`、可拖拽样式恢复、共享值仍为 `1`。
- 仅 Windows 生效（原版游戏本身也是 Windows 平台）；非 Windows 平台或 Wine 下 `user32.dll` 不可用时会捕获异常并记录日志，窗口控制跳过，其余功能不受影响。
- 1.6.1 退出回归：窗口化实例发送 `WM_CLOSE` 模拟点叉，进程正常退出且 Windows Application 日志无新的 `1000` 崩溃事件；设置页探针走完“拖拽 → 刷新 → 切分辨率 → 切全屏 → 切回窗口化 → `Application.Quit()`”正常退出无崩溃；窗口化实例先切全屏（此时样式已恢复 `WS_POPUP` 无边框、子类已卸载）再发 `WM_CLOSE` 也正常退出无崩溃。

## 更新日志

### 1.6.2
- 修复：攻速过快时开火音效断断续续。根因是 `Gunfire_SFX` 单段时长约 `0.615s`，旧音效池沿用原版每个音效最多同时 10 路的上限，攻速提高后并发超过 10 路的新射击被 `SoundEffectSO.Play` 直接返回 `null` 丢弃，听起来就是一阵一阵断音。
- 修改 `PerformanceOptimizations.cs`：
  - 并发上限改为可配置（`SoundMaxConcurrentPerEffect`，默认 `32`，范围 1~128）。
  - 新增 `TryStealOldestPooledVoice`：达到上限时抢占该音效最早开始的一路池化声音，停止旧音并复用它的 `AudioSource` 立即播放新声音，不再丢弃新开火音效；外部传入 `AudioSource` 的调用仍保持原版不抢占语义。
  - 回收池化音源前额外检查 `AudioSource.isPlaying`（最多兜底等 1 秒），避免音频调度晚一两帧时提前截掉尾音；新增 `DecrementPlaying` 统一维护并发计数。
- 修改 `LMaxOptimizationsAndFixes.cs`：版本号 1.6.2；新增 `[Performance] SoundMaxConcurrentPerEffect` 配置及运行时属性 `PerfSoundMaxConcurrentPerEffect`，`SoundEffectRuntime.Configure` 传入上限。
- 实机验证：同一帧连续触发 40 次 `Gunfire_SFX.Play()`，40/40 均成功返回且该音效并发计数稳定封顶在 32（触发了抢占复用），等待片刻后计数与活动 voice 正常归零；Release 构建 0 警告 0 错误，临时探针已移除。

### 1.6.1
- 修复：窗口化（`Resizable = true`）实例点右上角叉关闭游戏时进程崩溃（Windows 事件 `0xc0000005` / BEX64，`Player.log` 崩溃堆栈为 `NtUserDestroyWindow → CallWindowProcW → UnityPlayer`）。
- 修改 `WindowControl.cs`：
  - 新增 `RemoveWindowSubclass()`：先核对当前 `GWLP_WNDPROC` 仍是本模组委托，再恢复保存的原版窗口过程并清空缓存。
  - `WindowProcImpl` 在收到 `WM_CLOSE` 或 `WM_DESTROY` 时先摘掉子类，再用原窗口过程转发当前消息，确保 Unity 销毁窗口期间不再回调托管窗口过程；新增 `Native.WM_DESTROY` / `Native.WM_CLOSE` 常量。
  - `OnApplicationQuit()` 开头无条件调用 `RemoveWindowSubclass()`（即使处于全屏/窗口配置已改也先保证摘钩）；新增 `Shutdown()` 供组件销毁兜底。
  - `ApplyFullscreen()`、`EnsureResizableStyle()` 的非可拖拽/全屏分支、`OptionsSetter.Refresh` 的全屏分支都会调用 `RemoveWindowSubclass()`，避免从窗口化切到全屏后还残留托管窗口过程。
  - `WindowControlDriver` 新增 `OnDestroy()` 调用 `WindowControlRuntime.Shutdown()`。
- 修改 `LMaxOptimizationsAndFixes.cs`：版本号 1.6.1；顶部注释补充 1.6.1 修复说明。
- 实机验证：窗口化点叉关闭、设置页全流程 + `Application.Quit()`、窗口化切全屏后点叉关闭三条退出路径均正常退出且无崩溃事件；Release 构建 0 警告 0 错误，临时探针已移除。

### 1.6.0
- 新增 `WindowControl.cs`：每实例独立窗口控制并入 `LMaxOptimizationsAndFixes`（不新建独立插件）：`[Window]` 配置 `Fullscreen` / `Width` / `Height` / `Resizable` / `MinWidth` / `MinHeight` / `RememberSize`；窗口化时 Win32 补 `WS_THICKFRAME | WS_MAXIMIZEBOX` 支持自由拖拽缩放与最大化，`WM_GETMINMAXINFO` 限制最小客户区尺寸，`WM_EXITSIZEMOVE` / 退出时写回实际窗口大小；Harmony 挂 `OptionsSetter.Refresh` / `SetResolution` / `OnClickFullscreen` / `OnClickResolution` 让原版设置页与本实例 cfg 同步并还原共享 `PlayerPrefs`，不与其它实例互相干扰。
- 修改 `LMaxOptimizationsAndFixes.cs`：版本号 1.6.0；新增 `[Window]` 七个配置项并在 `Awake` 绑定/初始化 `WindowControlRuntime`、安装 `WindowControlPatches`、尽早应用本实例窗口配置；启动日志加入窗口控制说明。
- 实机验证：见上方「功能七」；Release 构建 0 警告 0 错误，双开独立尺寸 / 拖拽 / 最小尺寸 / 最大化还原 / 配置写回 / 全屏切换 / 设置页同步全部通过，临时探针 DLL 已移除。

### 1.5.0
- 新增 `SweptMotionSystem.cs`：高速弹体扫掠防穿透（`Rigidbody2D.Cast` 按真实碰撞体形状夹到接触点，保留原版 `OnCollisionEnter2D` 全部后续逻辑）；接触点后原地停留 1 物理步，保证 `OnCollisionEnter2D` 回调里的 `transform.position` 是真实接触坐标（修复高速爆炸狙爆炸生成在子弹飞出去位置、目标吃不到爆炸伤害的问题）。
- 修改 `PerformanceOptimizations.cs`：`PerformancePatches.Install` 末尾独立 try/catch 安装 `SweptMotionPatches`；`MoveSystemPatches.MoveStartPostfix` 调用 `SweptMotionSystem.TryRegister`；`MoveOnDisablePostfix` 清理停留标记。
- 修改 `LMaxOptimizationsAndFixes.cs`：版本号 1.5.0；新配置 `[Performance] ProjectileSweptCollision`（默认 true）、`ProjectileSweepSkin`（默认 0.01，钳制 0.0001~0.1）；启动日志加入高速弹体扫掠防穿透状态。
- 兼容性：覆盖所有非 AI、非 Static、带实心 Collider2D 的 `MoveComponent2D` 飞行物；AI 行走、纯 Trigger/无碰撞体、Static 刚体保持原版；详见上方「功能六」。

### 1.4.0
- 按职责边界重构模组拆分（不新增跨模组 DLL 引用）：
  - 会改变原版行为的子弹大小对数曲线（`Gun.GetProjectileRecipe` 后置 + `Projectile.size` 超过 5 倍绕过上限）连同参数 `Tuning.ProjectileSizeCurveB` 挪到 `LMaxBalance`；不再使用 BepInEx `[ProjectileSizeCurve] CurveB` 配置。
  - 原 `LMaxBalance` 的描述修正 `DescriptionCatalog.cs` / `DescriptionPatches.cs` 挪入本模组，改为 `DescriptionPatches.Install(harmony)` 手动安装；`Powerup` / `GunEvolution` 描述替换后接着走 `ProjectileSizeDescriptionCorrection`。
  - 新增 `ProjectileSizeDescriptionCorrection.cs`：只读共享常量源里的曲线公式与当前玩家 `ProjectileSize` 原始倍率，修正升级界面「子弹大小 +X%」显示，不改任何玩法数值。
  - 新增仓库根 `Shared/LMaxTuning.cs`：`Tuning` 常量 + `ProjectileSizeCurveMath` 纯公式，通过 csproj `<Compile Include>` 源码级同时编译进两个 DLL，两个模组互不引用程序集。

### 1.3.0
- 新增子弹大小对数递减曲线 `f(x)=ln(1+b*x)/ln(1+b)`（默认 `b=0.6`，不设上限）；`Gun.GetProjectileRecipe` 后置改写 `recipe.size`；`Projectile.size` 超过 5 倍时绕过原版 `Clamp(0,5)` 上限；`Powerup.description` / `GunEvolution.description` 后置按当前玩家原始倍率修正「子弹大小 +X%」为实际边际增益。（1.4.0 起玩法部分挪到 `LMaxBalance`，描述部分留在本模组。）
- 新增配置 `[ProjectileSizeCurve] CurveB`（默认 `0.6`，0 = 关闭曲线）。（1.4.0 起改为共享常量 `Tuning.ProjectileSizeCurveB`。）
- 同步修改 `LMaxWeapons`：M.A.D.M.A.N. 移除自己的 5 倍子弹大小上限（保留 0.05 下限），武器描述同步改为「下限 0.05 倍，不设上限」。

### 1.2.0
- 新增 `PerformanceOptimizations.cs`：敌人查询与 AI 群聚错峰缓存、音效池（`SoundEffectSO` 播放替代）、伤害/属性通知零分配快速路径（`Health.TakeDamage`、`IntExtensions` / `FloatExtensions.NotifyModifiers`）、`ObjectPooler` 槽位索引修正、`MoveSystem2D` 活跃注册表（`MoveComponentActivationWatcher` 适配对象池复用）、零散 GC 优化（`PersistentHarmBasedOnGunDamage` / `SporeFlower` / `BurnOnWalk` / `ThunderGenerator` / `DamagePopupSpawner` / `PlayerController.UpdateAnimation`）。
- 新增 `ExplosionTriggerOptimizations.cs`：原版静态爆炸预制体自动转为 Trigger + 手写桥组件（击退、燃烧、冻结/伤害、命中特效、玩家击退），不做单预制体试点，覆盖场景对象池和运行时 `AddObject` 两条路径。
- 新增配置 `[Performance]`：`FlockNeighborRefreshFrames`（默认 4）、`ExplosionPlayerKnockbackSpeed`（默认 30）、`OverlapBufferSize`（默认 64）、`SoundPoolInitialSize`（默认 16）。
- 修复：`ObjectPooler.GetPooledObject` 原版循环漏检当前游标槽位；`ThunderOverTime.GetNewTarget` 原版最后从过滤前数组取随机元素导致可能选到非法目标。
- 日志：所有性能补丁日志接入 BepInEx 日志源，安装失败按子组单独告警不拖垮其它优化。
- 构建：`dotnet build LMaxOptimizationsAndFixes\LMaxOptimizationsAndFixes.csproj -c Debug` 0 警告 0 错误；实机进入战斗、M.A.D.M.A.N. 与左轮手枪运行验证通过。

### 1.1.9
- 新增：描述区域左下角固定显示深绿色小字提示「按住 Ctrl 展开，按 Alt 开关单独窗口」，选枪与选人页面共用；提示条带同面板底色不透明底条，内容底部预留提示条高度，滚到底时最后一行停在提示条上方，不会和提示文字叠在一起。
- 实机验证：人物页（阳菜）与选枪页（M.A.D.M.A.N.）收起 / 展开状态下提示文字均完整显示在左下角，不遮挡上方正文；收起时两行人物描述仍完整显示。
- 构建：`dotnet build LMaxOptimizationsAndFixes\LMaxOptimizationsAndFixes.csproj -c Debug` 0 警告 0 错误。

### 1.1.8
- 修复：描述区域的深绿外扩边框在鼠标悬停时也显示，仅普通收起状态不显示（鼠标悬停描述区域或按住 Ctrl 均显示边框），选枪与选人页面同步生效。
- 构建：`dotnet build LMaxOptimizationsAndFixes\LMaxOptimizationsAndFixes.csproj -c Debug` 0 警告 0 错误。

### 1.1.7
- 调整：描述范围的深绿外扩边框改为默认隐藏，只在按住 Ctrl 时显示；鼠标悬停展开时完全不显示边框（仍会正常展开到 3 倍并显示滚动条）。
- 新增：人物选择界面（`CharacterDescription`）复用选枪描述的全套处理：480×40 裁切视口、悬停 / Ctrl 向下展开 3 倍、Ctrl+滚轮与悬停滚轮滚动、Alt 大窗口、Ctrl 时深绿外扩边框；人物页收起高度按 40 算，保证原版两行描述完整可见，视口顶边按原 TMP 高度与 pivot 反推，不向上偏移。
- 重构：`GunDescriptionOverflowFix.cs` 重命名为 `DescriptionOverflowFix.cs`，内部类从 `GunDescriptionOverflow*` / `GunDescriptionLargeWindow` / `GunDescriptionUiBuilder` 泛化为 `DescriptionOverflow*` / `DescriptionLargeWindow` / `DescriptionUiBuilder`；工厂统一接收 `Component`，按组件具体类型缓存 `descriptionTMP` 字段，Harmony 同时挂选枪与选人 `SetProperties` 后置；用继承自 `flanne.UIExtensions.Panel` 的菜单 `interactable` 统一判断当前界面是否活跃。
- 兼容：配置段落名保留 `[GunDescriptionOverflow]`，内部字段名为 `DescriptionHoverHeightMultiplier` / `DescriptionScrollWheelStep` / `DescriptionLargeWindowFontSizeBonus`，旧 cfg 可直接沿用。
- 实机验证：人物页选阳菜（55 字两行）——收起 480×40 无边框且两行完整显示；悬停 480×120 无边框、文字正常；按住 Ctrl 出现深绿边框；松开 Ctrl 收回 480×40 且边框消失；Alt 大窗口正常显示。选枪页 M.A.D.M.A.N. 长描述同样确认收起 / 悬停无边框、Ctrl 才显示边框、悬停滚动条正常。
- 构建：`dotnet build LMaxOptimizationsAndFixes\LMaxOptimizationsAndFixes.csproj -c Debug` 0 警告 0 错误。

### 1.1.6
- 调整：描述范围边框再压暗一档，从 `#315C46` 改为 `#243D31`。
- 调整：Alt 大窗口面板底色从紫色 `#272030` 改为深绿 `#16241E`；描述滚动条轨道改为深绿（`ScrollbarTrackColor`），滑块改为灰绿（`ScrollbarHandleColor`）。
- 构建：`dotnet build LMaxOptimizationsAndFixes\LMaxOptimizationsAndFixes.csproj -c Debug` 0 警告 0 错误。

### 1.1.5
- 调整：描述范围边框颜色从浅紫改为比背景亮一点点的深绿（`#315C46`）；Alt 大窗口边框共用同一颜色。
- 修复：描述范围边框整体向视口外侧扩出 2 个画布单位（边框内沿在文字区域外 0.5 单位），不再压住左侧第一个字。
- 结构调整：把 `RectMask2D` 从 `DescriptionViewport` 根节点移到其子节点 `ContentClip`（铺满视口），原 `Description` TMP 移入 `ContentClip`，`ScrollRect.viewport` 指向 `ContentClip`；视口根节点保留背景/命中/边框，外扩边框不会被裁切。
- 构建：`dotnet build LMaxOptimizationsAndFixes\LMaxOptimizationsAndFixes.csproj -c Debug` 0 警告 0 错误。

### 1.1.4
- 新增：描述范围外圈画一圈浅紫色亮边框（收起 / 展开状态都显示）。
- 新增：按住 Ctrl 与鼠标悬停一样把描述范围向下展开 3 倍；按住 Ctrl 滚动滚轮可在选枪界面任意位置滚动描述（悬停滚轮仍然可用）。
- 新增：按 Alt 在画布顶层弹出大窗口，用比原描述大一号的字体（默认 9 → 10，可配置 `LargeWindowFontSizeBonus`）完整显示当前描述，再按一下 Alt 关闭；大窗口带半透明遮罩和亮色边框，打开时底层描述框收起，离开选枪界面自动关闭。
- 修正：`ScrollRect` 不再自行处理滚轮（灵敏度固定为 0），悬停与 Ctrl+滚轮统一由视口组件按「格数 × `ScrollWheelStep`」滚动；补充 `RawScrollToNotches` / `UiScrollToNotches` 兼容不同平台的原始滚动值量级。
- 实机验证（M.A.D.M.A.N. 598 字长描述）：
  - 收起：视口 480×40、4 条边框子节点存在；悬停：视口 480×120、内容宽 471 高 145，悬停滚轮一格（`scrollDelta = -6`）内容向下滚 24 单位。
  - 移出后按住 Ctrl：视口从 480×40 展开到 480×120；合成原始滚轮事件（`raw = -120`）经全局 `InputAction` 滚动 24 单位；松开 Ctrl 收回 480×40。
  - 第一次按 Alt：`DescriptionLargeWindow` 激活，面板 640×168 居中、字号 10、文本区 596×132、4 条边框 + 0.55 黑色遮罩，598 字完整显示；松开后再按 Alt 窗口关闭。
  - 构建：`dotnet build LMaxOptimizationsAndFixes\LMaxOptimizationsAndFixes.csproj -c Debug` 0 警告 0 错误。

### 1.1.3
- 新增：选枪界面武器描述默认限制在 480×40 内裁切显示；鼠标移入时顶部固定、向下展开到 3 倍高度（120）；仍溢出时右侧显示滚动条（支持滚轮和拖动）；移出收回并重置回顶部。
- 视口背景使用与选枪面板一致的 `#272030` 色块，展开时遮住下方被覆盖的武器图标，避免文字与图标重叠。
- 实机验证（M.A.D.M.A.N. 598 字长描述）：收起时视口 480×40、内容高 145 被裁切；悬停后视口 480×120、内容宽 471、高 145，滚动条显示（滑块占比 0.83），滚轮一格内容向下滚 24 单位；移出后视口回 480×40、内容回顶部、滚动条隐藏；NameTMP / Stats 坐标全程未动。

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