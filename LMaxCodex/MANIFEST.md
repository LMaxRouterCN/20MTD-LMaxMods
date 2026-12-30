# LMax Codex（1.6.0）· 升级图鉴 + 怪物图鉴

原 LMax Arsenal 改名而来，**只保留图鉴（升级图鉴 + 怪物图鉴）**；5 把自制枪、枪池注入、存档守卫已全部删除。

1.3.0 起图鉴改为**横向翻页**（顶栏「◀ 上一页 / 下一页 ▶」按钮，或键盘 ← →，带横向滑动动画）。1.5.0 起共**四页**，1.6.0 增至**五页**：第 1 页是全部词条（仅通用池 + 恶魔交易）；**第 2 页「本局技能」**在局内实时列出本局人物已获得的技能（`PlayerPerks._equippedPerks`，按获得顺序）；**第 3 页「角色专属」**列出所有角色的**特性描述**（`CharacterData.description`，如夏娜「每次升级，有一次机会可以重置可选择的技能。」）＋该角色的**专属词条**（`exclusivePowerups`，角色专属统一在此页列出，第 1 页不再重复）；**第 4 页「武器进化路线」**列出全部武器（原版 11 把 + 模组追加枪，如 LMaxWeapons 的爆炸狙击枪、M.A.D.M.A.N.）的基础数值/描述与各自的进化分支（图标 + 进化名 + 进化效果）；**第 5 页「怪物图鉴」**列出原版全部 25 种单位（普通/精英/Boss/召唤物/隐藏事件，含森林之树），并自动发现模组通过入口协议注册/新增的单位，每行 = 精灵图标 + 代码内注册名 + 自取中文名 + 运行时数值 + 出没摘要 + 手写介绍。主菜单与 ESC 暂停屏都有并列的「升级图鉴」「怪物图鉴」两个入口，后者直达第 5 页。第 1、2、3 页每行右侧同样显示**选择次数**和**叠层 + 计数**。

1.1.1 起，图鉴每行右边多了两列（**局内实时，给无尽模式长局看的**）：**选择次数**（这一局选了几次）和**叠层 + 计数**（只给业力/圣恩这类带计数器的可叠层词条，显示本局叠层数和距下次触发的进度，比如 `叠层 2  433/500`）。不在局内时两列都显示 `—`。

## 装机（一分钟）

1. `LMaxCodex.dll` → 游戏目录 `BepInEx/plugins/`
2. **删掉旧的 `LMaxArsenal.dll`**（同一功能旧版，留着会双份注入按钮）
3. 进游戏验证：主菜单「升级图鉴」→ 开窗第 1 页；主菜单「怪物图鉴」→ 开窗第 5 页；ESC 暂停屏底部左右并排的「升级图鉴」「怪物图鉴」两颗胶囊，退出暂停后都消失
4. 怪物图鉴图标已嵌入 `LMaxCodex.dll`（`LMaxCodex.MonsterIcons.*.png`），不需要额外复制图片文件

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxCodex.dll` | 模组本体 1.6.0：主菜单/暂停屏各两个并列图鉴入口（升级图鉴 + 怪物图鉴）+ F1 开关 + 滑入动画 + 滚动 + 逐行图标 + 字号/图标加大 + 全角符号 + 顶部署名行 + 右侧「选择次数 / 叠层·计数」两列（本局实时）+ 五页横向翻页（第 2 页「本局技能」、第 3 页「角色专属」、第 4 页「武器进化路线」、第 5 页「怪物图鉴」）+ 常驻准星补绘层（独立 Canvas 置顶，图鉴/ESC 暂停菜单下都可见）+ 翻页/重铺后渲染前补刷裁剪（`ClipRefresher`）+ 页面缓存/隐藏预热/技能页增量追加（打开图鉴、翻页不再重建整页）+ 本轮 UI 增强（全图鉴字号大一号、双击条目详情弹窗、双击图标图像弹窗、滚轮按固定距离平滑滚动、平滑开合动画、弹窗高度自适应） |
| `LMaxCodex.cs` | 源码，命名空间 `LMaxCodex`，插件 GUID `com.lmaxrouter.mtd.codex`，显示名 `LMax Codex` |
| `MonsterCodex.cs` | 怪物图鉴数据聚合：25 条原版词条（注册名/中文名/分组/手写介绍）+ 运行时动态发现（扫描 `AIComponent` 且同一物体带 `Health`，按 `CleanName` 去重，同名优先 prefab 资产，自动排除无 `Health` 的 Boss 场地占位体 `EnemyBL/BR/TL/TR`；未登记 key 自动生成条目）+ 运行时从 `Health` / `MapData`（`SpawnSession` + `BossSpawn`）读取数值、出没地图、刷新时间、实战生命范围、清场/封锁场地标记 + 模组入口协议注册的元数据覆盖与额外出处来源 |
| `MonsterCodexApi.cs` | 模组入口协议 `LMaxCodex.MonsterCodexApi`（`public static`，参数全为 `string`，其他模组用反射调用即可，不产生硬引用）：`RegisterMonster(key, name, description, group)`、`AddSpawnSource(key, source)`、`Refresh()`、`ProtocolVersion = "1"` |
| `MonsterIcons/*.png` | 从原版 Sprite 离线抽取的 25 张怪物图标（含 `PF_TreeMonster.png` 森林之树），编译时嵌入 DLL |
| `LMaxCodex.csproj` | 工程文件：`<AssemblyName>LMaxCodex</AssemblyName>` + 嵌入 `MonsterIcons\\*.png`；`net462`、游戏目录 `MTDGameDir`（默认 `E:\!GAME\20 Minutes Till Dawn v1.0.3`）和全部引用都在仓库根 `Directory.Build.props` |
| `upgrade-codex.md` | 离线图鉴终稿：167 词条 / 13 角色 / 11 原型枪 / 24 符文 / 26 解锁链 |
| `LMaxArsenal-2.1.1-package.dll` | 旧版存档留档，不装 |

## 重建

仓库根 `20MTD-LMaxMods\` 下：`dotnet build LMaxMods.sln -c Debug`（或只编本包 `dotnet build LMaxCodex\LMaxCodex.csproj`）→ `LMaxCodex\bin\Debug\net462\LMaxCodex.dll`（0 警告 0 错误）

## 1.6.0 动态怪物发现 + 模组入口协议（追加）

- **第 5 页从静态白名单升级为「运行时动态发现 + 元数据覆盖 + 模组入口协议」**：
  - 发现层不再依赖 `KnownKeys` 白名单；`CodexMonsters.Cache` 扫描全部 `Resources.FindObjectsOfTypeAll<AIComponent>()`，只保留同一 GameObject 上带 `Health` 的单位（过滤条件 1），按 `CleanName` 去重，同名候选优先 `!activeInHierarchy` 的 prefab 资产。原版 `EnemyBL / EnemyBR / EnemyTL / EnemyTR`（Boss 场地四角占位体，有 `AIComponent` 无 `Health`）被自动过滤。
  - 不设黑名单（过滤条件 2 不做），`PF_TreeMonster`（森林之树）进入图鉴：新增静态词条（Name=`森林之树`，Group=`隐藏事件`，SpawnHint=`场景：森林10 / 森林20 / 森林·无尽的森林地图中成片分布（不占出怪表）；仅森林10 / 森林20 砍倒任意一棵会触发隐藏事件（森林·无尽砍树不会触发）`，Desc 写明静止/不伤害玩家/靠近只播放闪烁动画/生命 45000/仅森林10、森林20 砍倒后罗戈格出现且其余树木变为行走的树/森林·无尽砍树只会消失），并嵌入离线抽取的 `PF_TreeMonster.png`（sprite `T_TreeMonster_0`，70×92）。1.6.x 更正：`ForestMapRhogogSpawner` 只挂在 `PF_ForestMap` 根上，`PF_EndlessForestMap` 没有该组件，所以无尽森林里砍树不会变成行走的树，也不会出罗戈格。
  - 合并顺序：静态 `Defs` → `MetadataOverrides`（协议 `RegisterMonster`）→ 动态发现但未登记 key 的自动生成条目（Name 空、Group「其他」、无 Desc，UI 只显示注册名并用 prefab 上 `GetComponentInChildren<SpriteRenderer>(true).sprite` 作为 `RuntimeIcon` 兜底，无图则灰色占位）。
  - 排序：普通敌人 0 → 精英敌人 1 → Boss 2 → 召唤物 3 → 隐藏事件 4 → 其他/自定义 5；同分组按分组名、静态 Defs 顺序、自动条目按 key 排序。原版当前 25 条（24 + 森林之树），加上模组自动发现/注册的条目。
  - 日志：`[LMaxCodex] monster codex cached: N entries, prefabs=..., maps=...`。
- **模组入口协议 `LMaxCodex.MonsterCodexApi`**（`MonsterCodexApi.cs`，namespace `LMaxCodex`，全名 `LMaxCodex.MonsterCodexApi, LMaxCodex`，`ProtocolVersion = "1"`）：
  - `RegisterMonster(string key, string name, string description, string group)`：覆盖/新增元数据；空字段不覆盖已有值；同 key 重复调用按非空字段后写生效；刷新缓存。
  - `AddSpawnSource(string key, string source)`：给「出没」行追加模组来源文本（自动去重）；原版 `MapData` 无该怪或该怪有 `SpawnHint` 时也会显示；刷新缓存。
  - `Refresh()`：仅标记缓存失效，下次打开/预热第 5 页重新扫描。
  - `BuildSpawnLine` 已消费额外来源：`SpawnHint` 条目在末尾追加 ` ｜ 模组来源：...`；原版 `MapData` 命中条目在实战生命/标记后追加；`any == false` 但有额外来源时返回 `出没：<模组来源>`。
- **`LMaxMonstersAndSpawning` 软对接**：新增 `CodexBridge.cs`（纯反射查找 `LMaxCodex.MonsterCodexApi, LMaxCodex`，找不到静默跳过，不硬依赖 `LMaxCodex.dll`）；插件 `Awake` 读取配置后调用 `AddSpawnSource("BrainMonster", ...)`，来源文本按当前 `StartTimeMinutes / SpawnIntervalSeconds / MaxAlive` 生成，例如「LMax的怪物和出怪：森林·无尽开局 5 分钟后，每 3 秒从玩家附近的树后钻出（最多同时 10 只）」。
- **第 5 页 UI 文案/兜底同步**：表头改为「原版 + 模组敌对单位（自动发现）」；帮助小字补充自动扫描条件、未登记中文名只显示注册名、出没＝原版 MapData + 模组入口协议追加来源；计数行分组列表补「其他」；`AddMonsterRow` 兼容空 `Name`（不出现尾随 ` · `）并用 `m.RuntimeIcon` 兜底图标；双击详情弹窗标题同样兼容。

## 1.6.0（相对 1.5.0）改了什么

- **新增第 5 页「怪物图鉴」**：`MonsterCodex.cs` 的 `CodexMonsters` 在标题菜单就绪时（`OnTitleMenuReady` → `CodexMonsters.Cache(force:true)`）一次性扫描 `Resources.FindObjectsOfTypeAll<AIComponent>()` 与 `<MapData>()`，聚合 24 种敌对单位：
  - 名称：代码内注册名（prefab 根 GameObject 名）+ 自取中文名，全部 24 条手写介绍含机制与关键数值；
  - 数值：`Health.maxHP`（仅召唤物/隐藏单位用）、`AIComponent.baseMaxMoveSpeed` / `baseAcceleration` / `specialRangeSqr`（换算触发距离）/ `specialCooldown`；
  - 出没：`MapData.spawnSessions` / `endlessSpawnSessions` / `bossSpawns` / `endlessBossSpawn` 的波次与 HP 范围、刷新时间，Boss 的 `killAllOnSpawn`（登场清场）与 `dontSpawnArena`（封锁场地）标记；
  - 图标：24 张原版 Sprite 由 UnityPy 离线抽取为 `MonsterIcons/*.png` 嵌入 DLL，运行时按 `LMaxCodex.MonsterIcons.<注册名>.png` 读入并缓存为 `Sprite`（Point 过滤保持像素风）；Boomer / PF_YogsBoomer / PF_WalkingTree / Rhogog 的主 SpriteRenderer 由 Animator 驱动或为空，因此离线取图避免运行时缺图。
  - 召唤物/隐藏事件：PF_YogsBoomer（犹格喷出）、PF_SpawnedBug（孵化者一次 6 只）、PF_TentacleEnemy（哈斯塔 3 根一批）、PF_WalkingTree（仅森林10 / 森林20 砍树触发）与 Rhogog（仅森林10 / 森林20 的森林隐藏 Boss，击败解锁孢子枪）单独写了 `SpawnHint`。
- **主菜单 / ESC 暂停屏新增并列入口**：主菜单在「升级图鉴」下再注入「怪物图鉴」；暂停屏把原来的单胶囊改成底部左右并排的「升级图鉴」「怪物图鉴」两颗胶囊（位置按原版「放弃」按钮宽度算，不写死像素）。点击「升级图鉴」固定开第 1 页，点击「怪物图鉴」固定开第 5 页（`CodexUI.OpenUpgradeCodex` / `OpenMonsterCodex`），不会记住上次停留页导致两个入口串页；F1 仍是开关并保留上次页码。
- **页面与预热扩展**：`Pages` 4 → 5，`PageLabel` 初始 `1 / 5`，顶栏标题改为「LMax 图鉴」；`EnsurePage(4)` 按 `CodexData.MonstersVersion` 缓存，`PrewarmAllRoutine` 自动多预热一页。
- **主菜单新增按钮悬停高亮修复**：`CloneMenuButton` 之前销毁了克隆按钮上的 `ButtonExtension`，而原版按钮的悬停/选中变色动画由它的 UnityEvent 驱动，所以新增的「升级图鉴」「怪物图鉴」既不闪红也不变白。现在保留 `ButtonExtension`，只重置它的 `onClick` 持久事件并销毁 `Unlockable`，点击回调仍只保留图鉴打开入口（不会误触发原「退出」）。
- **标题预热改为分帧增量构建**：原先 `PrewarmAllRoutine` 每帧同步铺一整页，标题界面刚出现两个按钮时连续 3 帧各阻塞 166–182ms（合计约 0.6 秒掉帧）。现在拆成 `PrewarmPlan`：每页由 `PlanCodexPage` / `PlanExclusivePage` / `PlanWeaponsPage` / `PlanMonstersPage` 把原有 `Add*Row` 调用排成一行一步的队列，调度器每帧只执行一行（`yield return null`），页与页之间空一帧；期间 Canvas 保持「激活 + 全透明 + 屏蔽输入」以免 TMP `preferredHeight` 算错行高，且不逐行开关 Canvas。用户中途打开图鉴时 `StopPrewarmForOpen` 停掉调度器并清掉未铺完的半页，当前页走原来的同步 `EnsurePage` 立刻补齐；关掉图鉴后再由 `KickPrewarm` 继续剩余页面。选人/选枪/进局池缓存触发的静态页预热也统一走这条增量调度器（本局技能页仍走原同步增量追加）。
- **新增文件**：`MonsterCodex.cs`、`MonsterIcons/`（24 张 PNG）；`LMaxCodex.csproj` 增加 `EmbeddedResource` 项。
- **原版可用数据核对**：标题界面即可拿到全部 5 张 `MapData` 和全部 24 个怪物 prefab 的 `AIComponent` / `Health`；普通怪 prefab 的 `Health.maxHP` 只是占位值，实战血量以 `SpawnSession.HP` / `BossSpawn.maxHP` 为准，所以图鉴常规怪显示「实战生命」范围、召唤物/隐藏单位才显示 prefab 基础生命。原版没有怪物中文名、介绍文案和怪物图鉴记录系统，这部分均为手写。
- **图鉴 UI 增强（字号 / 弹窗 / 滚轮 / 平滑动画）**：
  - 所有图鉴字号统一大一号：顶栏标题 31（原 30）、按钮/页码/正文 19（原 18/17）、进化与行附属信息 18（原 17/16）；弹窗标题 27、详情正文 27、图像标题 23。顶栏提示缩短为「F1 开关 · 滚轮 · ← → 翻页」，避免在 31 号字下与「上一页」按钮重叠。
  - **双击条目打开独立详情弹窗**：每行根加透明 `Image`（raycastTarget）+ `CodexRowClick`/`CodexRowHover`（悬停淡入高亮）；左键双击打开 `codexPopup`：全屏半透明遮罩（点击遮罩或右上角「关闭」关闭）+ 居中直角暖棕金边面板 + 标题栏 + `ScrollRect`/`RectMask2D` 大字正文（`enableWordWrapping=true` 正常折行）；面板宽 1500px（80% 屏宽）、最大高 950px（88% 屏高）；详情高度按内容 `prefH + 110` 自适应、短条目最小 340px（clamp 最大 950px，超长时封顶并在内部平滑滚动）；图像窗也使用同一放大后的最大面板。
  - **双击图标打开图像弹窗**：条目图标 `raycastTarget=true` + `CodexIconClick`（优先级高于行，不冒泡打开详情）；`PopupImage` 在最大面板内等比放大居中（Point 过滤保持像素风清晰），标题栏显示「注册名 · 中文名」，同样支持关闭按钮/遮罩点击。
  - **弹窗开合与 ESC/F1**：`PopupAnim` 0.18s easeOutCubic 淡入 + 0.94→1 缩放，0.12s 淡出 + 0.96 缩放；`PopupShowing` 时 ESC 关闭弹窗（屏蔽翻页），F1 先关弹窗再开关图鉴，`Toggle` 开/关都 `ClosePopup(true)` 兜底复位。
  - **滚轮按固定距离平滑滚动**：`CodexSmoothScroll` 每次 `OnScroll` 事件直接按方向走一格（新 Input System 单格 delta 约 0.1，不再按 0.5 阈值累计，避免滚好几下才动一次），不再做条目顶部吸附（已删掉 `SnapRows` / `CollectStops`）；页面每格固定 120px（约 4~5 行 19 号字），详情弹窗每格固定 96px（约三行大字），`unscaledDeltaTime` + easeOutCubic 0.12~0.30s 平滑；拖拽 `IBeginDragHandler` 可取消滚动动画，`ScrollRect.velocity` 始终清零。
  - 实机验证：第 1~5 页字体放大正常；第 3 页双击「黛蒙德：狂怒」打开紧凑自适应详情窗；第 3 页/第 5 页双击图标打开像素放大图像窗（BrainMonster 图标清晰）；详情长文折行（5 行）；点击遮罩/关闭按钮正常；拖拽滚动正常；gcu 单次滚轮事件直接触发一次 120px 固定距离平滑滚动。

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