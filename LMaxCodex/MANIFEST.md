# LMax Codex（1.5.0）· 升级图鉴

原 LMax Arsenal 改名而来，**只保留升级图鉴**；5 把自制枪、枪池注入、存档守卫已全部删除。

1.3.0 起图鉴改为**横向翻页**（顶栏「◀ 上一页 / 下一页 ▶」按钮，或键盘 ← →，带横向滑动动画）。1.5.0 起共**四页**：第 1 页是全部词条（仅通用池 + 恶魔交易）；**第 2 页「本局技能」**在局内实时列出本局人物已获得的技能（`PlayerPerks._equippedPerks`，按获得顺序）；**第 3 页「角色专属」**列出所有角色的**特性描述**（`CharacterData.description`，如夏娜「每次升级，有一次机会可以重置可选择的技能。」）＋该角色的**专属词条**（`exclusivePowerups`，角色专属统一在此页列出，第 1 页不再重复）；**第 4 页「武器进化路线」**列出全部武器（原版 11 把 + 模组追加枪，如 LMaxWeapons 的爆炸狙击枪、M.A.D.M.A.N.）的基础数值/描述与各自的进化分支（图标 + 进化名 + 进化效果）。第 1、2、3 页每行右侧同样显示**选择次数**和**叠层 + 计数**。

1.1.1 起，图鉴每行右边多了两列（**局内实时，给无尽模式长局看的**）：**选择次数**（这一局选了几次）和**叠层 + 计数**（只给业力/圣恩这类带计数器的可叠层词条，显示本局叠层数和距下次触发的进度，比如 `叠层 2  433/500`）。不在局内时两列都显示 `—`。

## 装机（一分钟）

1. `LMaxCodex.dll` → 游戏目录 `BepInEx/plugins/`
2. **删掉旧的 `LMaxArsenal.dll`**（同一功能旧版，留着会双份注入按钮）
3. 进游戏验证：主菜单「升级图鉴」按钮 → 开窗从屏幕底部滑上来 → 窗内滚轮翻页 → 关闭；ESC 暂停屏底部「升级图鉴」胶囊，退出暂停后消失

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxCodex.dll` | 模组本体 1.5.0：主菜单按钮 + ESC 暂停屏胶囊按钮 + F1 开关 + 滑入动画 + 滚动 + 逐行图标 + 字号/图标加大 + 全角符号 + 顶部署名行 + 右侧「选择次数 / 叠层·计数」两列（本局实时）+ 四页横向翻页（第 2 页「本局技能」、第 3 页「角色专属」、第 4 页「武器进化路线」）+ 常驻准星补绘层（独立 Canvas 置顶，图鉴/ESC 暂停菜单下都可见）+ 翻页/重铺后渲染前补刷裁剪（`ClipRefresher`）+ 页面缓存/隐藏预热/技能页增量追加（打开图鉴、翻页不再重建整页） |
| `LMaxCodex.cs` | 源码，命名空间 `LMaxCodex`，插件 GUID `com.lmaxrouter.mtd.codex`，显示名 `LMax Codex` |
| `LMaxCodex.csproj` | 工程文件：只写 `<AssemblyName>LMaxCodex</AssemblyName>`；`net462`、游戏目录 `MTDGameDir`（默认 `E:\!GAME\20 Minutes Till Dawn v1.0.3`）和全部引用都在仓库根 `Directory.Build.props` |
| `upgrade-codex.md` | 离线图鉴终稿：167 词条 / 13 角色 / 11 原型枪 / 24 符文 / 26 解锁链 |
| `LMaxArsenal-2.1.1-package.dll` | 旧版存档留档，不装 |

## 重建

仓库根 `20MTD-LMaxMods\` 下：`dotnet build LMaxMods.sln -c Debug`（或只编本包 `dotnet build LMaxCodex\LMaxCodex.csproj`）→ `LMaxCodex\bin\Debug\net462\LMaxCodex.dll`（0 警告 0 错误）

## 1.5.0（相对 1.4.4）改了什么

- **新增第 4 页「武器进化路线」**：从标题场景 `flanne.UI.GunMenu.dataUIs` 按选枪菜单顺序缓存全部 `GunData`（`CodexData.AllWeapons`，含 LMaxWeapons 注入的爆炸狙击枪与 M.A.D.M.A.N.；拿不到菜单时退回扫描已加载 `GunData` 资产排序兜底），在 `GunSelectState.Enter` 后置（`WeaponCachePatch`）和标题菜单就绪时刷新。每把基础武器一行（42×42 图标 + 名称 + 伤害/间隔/弹匣/装填/弹丸/穿透/弹速摘要 + 游戏内描述），下方缩进 26px 铺它的全部 `gunEvolutions`（30×30 图标 + 进化名 + `evo.description`，含自动拼接的数值变化），2px 竖线把分支连成树；没有进化的武器显示「（暂无进化路线）」。当前共 13 把武器 / 39 条进化路线
- **第 1 页删掉「角色专属」分组**：`CodexData.Collect()` 只收通用池 + 恶魔交易（角色专属统一在第 3 页），第 1 页提示同步更新
- **性能：按页缓存 + 数据版本失效**：`CodexPage` 首次构建后保留整套 TMP 文本/图标，`PoolVersion` / `CharactersVersion` / `WeaponsVersion` 只有在数据引用真正变化时才递增（`SetPools` / `SameReferences` 比较）；`EnsurePage` 命中缓存直接复用，不再每次开图鉴都销毁重建全部页面
- **常驻 Canvas**：`LMaxCodexCanvas` 改为 `DontDestroyOnLoad`，跨标题/战斗场景复用同一套已预热页面，不再在进局后首次打开时整套重建
- **右侧动态两列与静态行解耦**：`AddEntryRow` 创建行时只建文本引用并登记 `CodexRowView`（缓存 key/阈值），由 `UpdatePageRowStats` 统一刷新：`CodexRun.Sync()` 一次、`CountNoSync` 取次数、只有存在「已选过且带计数器」的词条时才用 `CodexStats.BuildLiveMap` 建一次 key→活拷贝字典（原每行 `FindEquippedLive` 反射扫描是 O(N²)）；值没变不赋 text
- **第 2 页「本局技能」同局增量追加**：新开一局（`CodexRun.Generation` 递增）或换角色才整页重铺；同局每拿一个技能由 `PickCounterPatch` Postfix 触发 `PrewarmPageHidden(1)` 只从 `ContentY` 往后追加新行、原地改标题里的技能数量；0 技能提示行拿到第一个技能后隐藏
- **隐藏预热**：`BeginHiddenWork` 把 Canvas 短暂激活但 `CanvasGroup.alpha=0` + 不可交互 + 不挡射线，铺完立刻关闭；标题主菜单注入按钮后 `OnTitleMenuReady` 逐帧调用 `PrewarmAllRoutine` 预热 4 页，进局池就绪、选人、选枪、开局、拿技能时各自隐藏预热对应页，把首次构建开销挪到玩家看菜单/选枪时，按 F1 或点「升级图鉴」只做版本比较 + 刷新文字
- 修正第 4 页进化行误把 `GunEvolution.gunData`（原版数据里它指向所属基础武器，不是进化后的新枪体）显示成「→ 枪体名」造成「暴击之威 → 左轮手枪」的误解，已去掉该后缀

## 1.4.4（相对 1.4.3）改了什么

- **真正修掉「准星还是显示在升级图鉴下面」**：实测抓数据发现，游戏的真准星 `Canvas/ShootingCursor/CursorImage` 挂在 ScreenSpaceCamera 画布上（相机 `UICam`，CanvasScaler 的 scaleFactor=2.4，画布矩形 800x450 对到 1920x1080），那个画布 RectTransform 的缩放是 0。1.4.0 起 `CursorGhost` 用 `rect.size * |lossyScale|` 得到 0×0 的幽灵，又直接抄 `t.position` 世界坐标 (-2.5,-4.5)，所以副本既零尺寸又不在准星位置，等于没有——图鉴一开（32760）就把游戏自己的准星盖住了
- 现在 `CursorGhost.LateUpdate` 改走**屏幕像素投影**：把真准星的 pivot 和三条边的角点用 `t.TransformPoint` → `RectTransformUtility.WorldToScreenPoint(canvas.worldCamera, ...)` 换算成屏幕像素，取 pivot 的屏幕点、两条边在屏幕上的像素长度和倾角，再用 `ScreenPointToWorldPointInRectangle` 落进常驻准星层（Overlay，无 CanvasScaler，1 单位 = 1 像素，世界坐标即屏幕像素）。实测幽灵尺寸 38.4×38.4 像素、位置与鼠标完全重合，图鉴打开时红圈准星清楚画在窗口之上
- 精灵/颜色/preserveAspect/type/fillAmount 照抄逻辑不变；真准星隐藏（非战斗场景）时副本跟着隐藏

## 1.4.3（相对 1.4.2）改了什么

- **修 ESC 暂停菜单下看不见准星（准星被暂停菜单盖住）**：之前准星副本是挂在图鉴窗口的 `CanvasGo` 底下的，图鉴一关（按 ESC 开暂停菜单时图鉴本来就是关着的）整个 Canvas 失活，副本跟着消失，只剩游戏自己的准星——而它在游戏 UI 里排在暂停菜单下面
- 现在准星层独立出来：`CodexUI.EnsureCursorLayer()` 在插件 `Awake` 里建一个常驻（`DontDestroyOnLoad`）的 Overlay Canvas `LMaxCodexCursorLayer`，`sortingOrder = 32767`（最高，压过 ESC 暂停菜单和图鉴的 32760），把 `CursorGhost` 挪到这块 Canvas 上；`Build()` 里不再往图鉴 Canvas 下挂准星
- `CursorGhost` 抄准星位置/旋转/尺寸/精灵的逻辑没动：依旧只抄不接管，原准星隐藏（非局内）时副本跟着隐藏

## 1.4.2（相对 1.4.1）改了什么

- **真正修掉翻页时新页文字先露到图鉴框外再滑进来**（1.4.1 的单层裁剪没修好）：实测逐帧抓图发现，新页刚 `FillPage` 建出来的 TMP 文字头 1~2 帧整段画在窗体右侧外面，之后才被裁掉。根因是 uGUI 的帧更新顺序：`CanvasUpdateRegistry.PerformUpdate` 先跑 `ClipperRegistry.Cull()`（`RectMask2D` 在这里把裁剪矩形 `SetClipRect` 下发给各 CanvasRenderer），**之后**才跑 Graphic/TMP 的重建（`Graphic.Rebuild → TMP.UpdateMaterial → canvasRenderer.SetMaterial`），新文字的裁剪刚好被同帧的材质重建冲掉，本帧渲染就没了裁剪
- 修复：`CodexUI.ClipRefresher`（挂在 `CanvasGo` 上，用 `Canvas.willRenderCanvases`——它排在 uGUI 更新和 TMP 自己的重建之后、真正渲染之前）在 `SwitchTo`（翻页）、`RefreshAll`（开窗）、`ExportMd` 重铺后的 `ClipKickFrames = 6` 帧里，每帧调用 `CodexUI.ForceClipNow()`：对一个页面 Graphic 调 `RectMask2D.AddClippable` 把 `m_ForceClip` 立起来，再同步 `PerformClipping()` 强制把所有裁剪重刷一遍，保证这一帧渲染时裁剪已生效
- 实测（真实 0.22s 翻页速度逐帧抓图）：第 0 帧起文字就被严格裁在窗体左右边缘，不再外露

## 1.4.1（相对 1.4.0）改了什么

- **修翻页时文字露到图鉴框外**：原来 `pagesClip` 和每页 `viewport` 各挂了一个 `RectMask2D`（嵌套裁剪），文字被内层 viewport 的 mask 认领并跟着页一起移动，外层 `pagesClip` 的 mask 裁不到它们，所以翻页时相邻页的文字会先出现在窗体左右两侧再滑进来。现在只在最外层 `pagesClip` 保留唯一一个 `RectMask2D`，页内 viewport 不再挂 mask（静止时外层裁剪区和原来 viewport 区域完全重合，垂直滚动裁剪效果不变）

## 1.4.0（相对 1.3.0）改了什么

- **局内准星补绘（`CodexUI.CursorGhost`）**：游戏自己的准星是 `ShootingCursor.cursorTransform`，在游戏自己的 Canvas 上，排序低于图鉴 Canvas（32760）会被盖住看不见。现在在 `CanvasGo` 最上层（最后一个子物体）放一个 `Image` 副本 `cursorGhost`，`LateUpdate` 每帧抄真准星的 pivot / 世界尺寸（`rect.size * lossyScale` 抵消两边 CanvasScaler 差异）/ 旋转 / 世界坐标，以及 `Image` 的 sprite、color、preserveAspect、type、fillAmount；真准星不存在或隐藏（`activeInHierarchy == false`）时副本跟着隐藏。只抄不接管，不影响游戏自己的瞄准逻辑
- 主菜单/非战斗场景没有 `ShootingCursor.Instance`，副本保持隐藏

## 1.3.0（相对 1.2.0）改了什么

- **第 3 页「角色专属」**：`CodexData.CacheCharacters()` 从标题场景 `CharacterMenu` 的 `dataUIs` 缓存全部 `CharacterData`（`AllCharacters`），并在 `Collect()` 与 `CharacterSelectState.Enter` Postfix（`CharacterCachePatch`）里刷新；局内无 `CharacterMenu` 时用缓存
- 第 3 页按角色逐个显示：`◆ 角色名　特性：<description>`（如夏娜「每次升级，有一次机会可以重置可选择的技能。」，`%`/`+` 同样走 `FixSymbols` 全角化）→ 该角色 `exclusivePowerups.powerupPool` 的专属词条逐行铺开（`AddEntryRow`，与第 1 页同一套行渲染，右侧同样显示本局选择次数 + 叠层/计数；不在局内显示 `—`）；没有专属词条的角色显示「（无专属词条）」
- 翻页数变 3 页：页码 `1 / 3`，`Pages = new CodexPage[3]`，第 1 页图例提示补上「角色专属」；第 1、2 页逻辑不变（第 2 页「本局技能」保留）

## 1.2.0（相对 1.1.1）改了什么

- **双页横向翻页**：窗体内容区改成裁剪容器 `pagesClip`（RectMask2D），里面横向并排两页各自独立的 ScrollRect（`page0` / `page1`）；顶栏中间加「◀ 上一页 / 1 / 2 / 下一页 ▶」按钮，键盘 ← → 也能翻；翻页时两页整体横向滑动（easeOutCubic，0.22s，`PageSlide` 组件）；每页各自独立垂直滚动
- **第 2 页「本局技能」**：局内实时读取 `PlayerPerks._equippedPerks` 的已装备拷贝（`CodexStats.EquippedList()`，按获得顺序），顶部显示「本局角色：<角色名>　已获得 N 个技能」，下面逐行铺开（图标 + 名称/前置/描述），每行右侧同样显示「选择次数」和可叠层技能的「叠层 + 计数（实时）」；不在局内时显示提示文字
- 第 1 页图例行补了「右侧翻页可看『本局技能』」的说明；顶栏标题提示改为「F1 开关 · 滚轮滚动 · ← → 翻页」
- 关窗时若翻页动画未播完会先掐掉，避免下次开窗重播

## 1.1.1（相对 1.1.0）改了什么

- **「选择次数」从累计改成本局**：`CodexRun.Count(key)`（`PlayerPerks.Equip(Powerup)` 前缀计数，`PlayerPerks.Start` 新开一局时清零，`PlayerPerks` 实例换了也会自动对齐清零）——给无尽模式这种一局选很多次的长局在局内随时看
- **删掉跨局落盘**：1.1.0 的 `CodexStats.LifetimeCount` / `AddLifetime` / `life` 字典 / `LMax_选择次数.txt` 读写整段移除（本局数据不需要存盘，游戏根目录不会再多出文件）
- 不在局内（主菜单、标题界面）：两列都显示 `—`
- `Player.log` 的选词条日志简化为 `[LMaxCodex] picked <key> 本局xN`
- 图例文字同步：右侧两列（局内实时）选择次数＝这一局选了几次 ｜ 叠层＝可叠层词条本局叠层数 + 距下次触发的计数

## 1.1.0 改了什么

- **行右侧加「选择次数」列**：`PickCounterPatch` 挂在 `PlayerPerks.Equip(Powerup)` 前缀——升级三选一、宝箱、恶魔交易、夏娜光环、三连发（`TripleNextPowerup`）最后都走这里，每选一次 +1（1.0 版本曾落盘做跨局累计，1.1.1 已改为只统计本局）
- **再右边加「叠层 + 计数」列**：`CodexStats.FindCounter` 看词条 `effects` / `stackedEffects` 里有没有带计数器的触发器——`OnKillTrigger`（业力 10 杀/层、圣恩 500 杀/层、嗜血等）、`OnShootTrigger`、`OnThunderTrigger`；没有就不显示这列
  - 局内（`PlayerController.Instance != null`）：显示本局叠层数（`PlayerPerks.Start` 时清零）＋ 实时计数，如 `叠层 2  433/500`
  - 实时计数取的是 `_equippedPerks` 里那份已装备拷贝的触发器私有字段 `_killCounter` / `_shotCounter` / `_thunderCounter`（`Equip` 时深拷贝，计数器只记在拷贝上，池里资产永远是 0；多层同类型触发器按同一事件同步计数）
  - 不在局内：显示 `叠层 —`
- 图鉴标题下加了一行小字图例说明这两列

## 1.0.0（相对 2.1.6）改了什么

- **删掉 5 把自制枪**：PixelArt、5 个弹幕类、GunDef、Arsenal、BulletFactory、MenuShowInjector（枪池注入）、LoadGunPoolGuard、SaveLoadGuard 整段移除
- **改名**：dll `LMaxArsenal.dll` → `LMaxCodex.dll`；命名空间/类/GUID/日志 tag 同步改为 `LMaxCodex` / `CodexPlugin` / `com.lmaxrouter.mtd.codex` / `[LMaxCodex]`；图鉴顶部署名行改为 `LMax Codex · 日期 · 运行时实采`
- 2.1.6 及以前的修复全部保留：窗口居中、F1 输入通道、开窗滑入动画、滚动修复（viewport 透明 Image + sensitivity 120）、退出暂停撤钮（`PauseState.Exit` Postfix 销毁按钮）、字号 18 / 图标 38 / 顶栏 30 / 按钮 18、`+` `%` 换全角走中文回退字体、文本 `overflowMode=Overflow` + `extraPadding`

## 已知（与本包无关）

- 如果 plugins 里还留着旧的第三方 `BetterUI.dll`（2022 年版），局内每帧会刷 `MissingFieldException: Field 'flanne.Core.GameController.optionsBackButton' not found`——那是它自己的 `PlayerControllerUpdatePostPatch` 适配旧版游戏留下的，本包不引用该字段。不想要这条报错就把 `BetterUI.dll` 移出 plugins。