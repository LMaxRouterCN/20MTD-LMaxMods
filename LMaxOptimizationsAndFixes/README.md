# LMax 的优化和修复（LMax Optimizations and Fixes）

《20 Minutes Till Dawn》模组 · 插件 GUID：`com.lmaxrouter.mtd.optimizationsandfixes` · 版本 1.0.0

## 功能：虚无状态附魔光效

当虚无符文触发、玩家进入**虚无状态**（`Ammo.infiniteAmmo` 变为 `true`，也就是无限子弹期间）时：

- 给**武器精灵**和**准星**盖上一层紫黑色、带斜向闪光条带的动态滤镜，效果类似 Minecraft 的附魔光效。
- **进入**时不会硬切：一条横贯全屏的发光不规则波浪线从屏幕顶部向下扫过，线以上逐步变成滤镜效果。
- **退出**时同样不会硬切：同方向再从顶部往下扫一次，线以上逐步撤掉滤镜、恢复原图。
- 过渡时长默认 0.6 秒，可在 `BepInEx/config/LMaxOptimizationsAndFixes.cfg` 的 `[Glint] TransitionDuration` 调整。

### 怎么实现的

| 模块 | 职责 |
|---|---|
| `EtherealGlintMath` | 纯函数层：闪光着色公式、波浪线边界、逐像素覆盖判定。与预览 GIF 的 Python 模拟参数一致 |
| `SpritePixelCache` | 按 `sprite.textureRect` 把原版不可读贴图通过 GPU Blit + ReadPixels 拷成 CPU 像素缓存 |
| `OverlaySurface` | 一块 `RawImage` + 按 32px 分桶复用的 `Texture2D`，逐像素写入后一次性上传 |
| `WaveSweepGraphic` | 自绘 48–192 段带状 UI 网格（每 12px 一段）+ 4×256 发光渐变纹理，不依赖图片资源或自定义 Shader |
| `EtherealGlintLayers` | 把叠加层对齐到枪精灵 / 准星的屏幕像素矩形，管理画布层级与波浪线 Overlay 画布 |
| `EtherealGlintWatcher` | 常驻 `DontDestroyOnLoad`，订阅 `Ammo.infiniteAmmo.ToggleEvent`，状态机驱动 `Idle → Entering → Active → Exiting` |

几个关键选择：

- **不 Harmony 改原版逻辑、不加载自定义 Shader**：只监听 `BoolToggle.ToggleEvent`，所以虚无符文结束的 `UnFlip()` 以及其它任何切换 `infiniteAmmo` 的来源都会自动同步。
- **枪的定位是屏幕空间反算**：正交相机 `ScreenToWorldPoint` 反算每个屏幕像素的世界坐标 → `SpriteRenderer.InverseTransformPoint` → `sprite.bounds` 归一化 UV → 采样源贴图。枪的旋转（`PointAtMouse` 朝左翻转）、缩放、换枪、LMaxWeapons 代码生成的贴图都能自动对齐。
- **逐像素覆盖与波浪线共用同一条边界函数 `BoundaryTopDown`**：线扫到哪，滤镜就变到哪，不会出现线和滤镜错位。
- **层级**：枪叠加层放在游戏主 Canvas 第一个子节点（盖住枪，但在 HUD、暂停菜单、升级图鉴之下）；准星叠加层与波浪线共用同一块顶层 `ScreenSpaceOverlay` 画布——优先借挂比本模组 30000 更高的常驻 Overlay 画布（例如 LMaxCodex 画在最顶层的准星补绘层 32767，否则准星会被它的 `cursorGhost` 盖住并显示成原版红圈），找不到时才回退到本模组自建的 `sortingOrder = 30000` 画布；同画布里波浪线排在最上层。
- **状态机抗抖动**：如果进入过渡还没走完虚无就结束，会等进入铺满后再接退出；退出途中再次虚无同理。全程用 `Time.unscaledDeltaTime`，暂停菜单里过渡仍能走完。
- **性能**：每帧只处理枪和准星屏幕上实际占据的像素；枪的包围盒先做屏幕裁剪，透明像素直接跳过；噪声网格只在首次使用时生成一次；过渡期间只有 0.6 秒需要全屏的波浪线网格刷新。

### 已知边界

- 枪贴图若被图集打包且发生旋转（`packingRotation != None`），当前 `textureRect` 采样不处理旋转；原版和现有模组的枪贴图未遇到这种情况。
- 仅对 `SpriteRenderer` 列表（`Gun.gunSprites`）里的枪本体生效；枪口焰等不包含在该列表内的独立粒子/特效不会被染色。

## 更新日志

### 1.0.0
- 新增：虚无状态（`Ammo.infiniteAmmo`）下武器与准星的紫黑附魔光效。
- 新增：进入 / 退出的发光不规则波浪线由上至下扫过过渡，时长可配置。