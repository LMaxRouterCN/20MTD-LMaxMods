# LMax 的优化和修复（LMax Optimizations and Fixes）

《20 Minutes Till Dawn》模组 · 插件 GUID：`com.lmaxrouter.mtd.optimizationsandfixes` · 版本 1.0.1

## 功能：虚无状态附魔光效

当虚无符文触发、玩家进入**虚无状态**（`Ammo.infiniteAmmo` 变为 `true`，也就是无限子弹期间）时：

- 给**武器精灵**和**准星**盖上一层紫黑色、带斜向闪光条带的动态滤镜，效果类似 Minecraft 的附魔光效。
- **进入**时不会硬切：一条横贯全屏的发光不规则波浪线从屏幕顶部向下扫过，线以上逐步变成滤镜效果。
- **退出**时同样不会硬切：同方向再从顶部往下扫一次，线以上逐步撤掉滤镜、恢复原图。
- 过渡时长默认 0.6 秒，可在 `BepInEx/config/LMaxOptimizationsAndFixes.cfg` 的 `[Glint] TransitionDuration` 调整。

### 怎么实现的

| 模块 | 职责 |
|---|---|
| `EtherealGlintMath` | 纯计算层：闪光着色公式、波浪线边界、逐像素覆盖判定。启动时一次性预计算 512×512 原始光效 LUT、256×512 亮度/光效调色板、噪声行列缓存和噪声缩放索引表，运行时只查表；与预览 GIF 的 Python 模拟参数一致 |
| `SpritePixelCache` | 按 `sprite.textureRect` 把原版不可读贴图通过 GPU Blit + ReadPixels 拷成 CPU 像素缓存，并预先算好每个像素的亮度 |
| `OverlaySurface` | 一块 `RawImage` + 按 32px 分桶复用的 `Texture2D`，逐像素写入后一次性上传；纹理引用和 `uvRect` 没变时不重复赋值，避免每帧触发 Canvas 重建 |
| `WaveSweepGraphic` | 自绘 48–192 段带状 UI 网格（每 12px 一段）+ 4×256 发光渐变纹理，不依赖图片资源或自定义 Shader |
| `EtherealGlintLayers` | 把叠加层对齐到枪精灵 / 准星的屏幕像素矩形，管理画布层级与波浪线 Overlay 画布；缓存存活的波浪线宿主画布，不再每帧全场景扫描 Canvas |
| `EtherealGlintWatcher` | 常驻 `DontDestroyOnLoad`，订阅 `Ammo.infiniteAmmo.ToggleEvent`，状态机驱动 `Idle → Entering → Active → Exiting` |

几个关键选择：

- **不 Harmony 改原版逻辑、不加载自定义 Shader**：只监听 `BoolToggle.ToggleEvent`，所以虚无符文结束的 `UnFlip()` 以及其它任何切换 `infiniteAmmo` 的来源都会自动同步。
- **枪的定位是屏幕空间反算**：正交相机 `ScreenToWorldPoint` 反算每个屏幕像素的世界坐标，再把「屏幕 → 世界」的线性变换与每帧缓存的 `worldToLocal` 矩阵相乘，逐像素只做直线增量 → `sprite.bounds` 归一化 UV → 采样源贴图。枪的旋转（`PointAtMouse` 朝左翻转）、缩放、换枪、LMaxWeapons 代码生成的贴图都能自动对齐。
- **逐像素覆盖与波浪线共用同一条边界函数 `BoundaryTopDown`**：线扫到哪，滤镜就变到哪，不会出现线和滤镜错位。
- **层级**：枪叠加层放在游戏主 Canvas 第一个子节点（盖住枪，但在 HUD、暂停菜单、升级图鉴之下）；准星叠加层与波浪线共用同一块顶层 `ScreenSpaceOverlay` 画布——优先借挂比本模组 30000 更高的常驻 Overlay 画布（例如 LMaxCodex 画在最顶层的准星补绘层 32767，否则准星会被它的 `cursorGhost` 盖住并显示成原版红圈），找不到时才回退到本模组自建的 `sortingOrder = 30000` 画布；同画布里波浪线排在最上层。
- **状态机抗抖动**：如果进入过渡还没走完虚无就结束，会等进入铺满后再接退出；退出途中再次虚无同理。全程用 `Time.unscaledDeltaTime`，暂停菜单里过渡仍能走完。
- **性能**：每帧只处理枪和准星屏幕上实际占据的像素。单把枪时走快速路径：按屏幕行把旋转矩形裁剪成有效像素区间，跳过四角空白；整个逐像素循环内联查表、直接写像素缓冲，不再逐像素调用 Unity `Transform` / `RectTransformUtility` / `Mathf` 或方法调用。多把枪走通用裁剪路径。过渡期间只有约 0.6 秒需要全屏的波浪线网格刷新。

### 已知边界

- 枪贴图若被图集打包且发生旋转（`packingRotation != None`），当前 `textureRect` 采样不处理旋转；原版和现有模组的枪贴图未遇到这种情况。
- 仅对 `SpriteRenderer` 列表（`Gun.gunSprites`）里的枪本体生效；枪口焰等不包含在该列表内的独立粒子/特效不会被染色。

## 更新日志

### 1.0.1
- 性能优化：解决开启虚无附魔光效后发卡的问题。
  - 波浪线宿主画布缓存存活状态，不再每帧 `Resources.FindObjectsOfTypeAll<Canvas>()` 全量扫描分配数组。
  - 光效公式预计算成查找表和调色板（启动时约 0.1 秒一次性完成），运行时逐像素只查表；`OverlaySurface` 纹理/`uvRect` 未变化时不重复赋值，避免每帧触发 Canvas 重建。
  - 枪与准星渲染不再逐像素调用 Unity 的坐标换算接口；单把枪使用按行裁剪的快速路径，逐像素循环全部内联计算并直接写像素缓冲。
  - 实测 1080p、M.A.D.M.A.N. 光效持续期间单帧光效渲染耗时约 1.6 ms（枪约 1.4 ms、准星约 0.15 ms、纹理提交约 0.02 ms）。

### 1.0.0
- 新增：虚无状态（`Ammo.infiniteAmmo`）下武器与准星的紫黑附魔光效。
- 新增：进入 / 退出的发光不规则波浪线由上至下扫过过渡，时长可配置。