# LMaxTestMap / LMax的测试地图

《20 Minutes Till Dawn》的独立测试场景模组：提供一个清空原版刷怪表的森林地图、暂停时可用的一键测试面板，以及可带 / 不带 AI 的怪物召唤列表。  
本模组不硬依赖 `LMaxMonstersAndSpawning`，只通过地图名 `LMaxTestMap` 做软关联：如果装了 `LMaxMonstersAndSpawning`，它会只驱动莎布（`ShubNiggurath`）的半血逃逸游走与撞自爆虫系统，不启动行走的树 / 罗戈格 / 死神 / 犹格 / 哈斯塔排期。

## 入口

1. **鼠标入口**：标题界面依次进入「开始游戏 → 选角色 → 选枪 → 选模式」，把鼠标移到屏幕右下角热区，右下角出现「进入测试地图」按钮，点击即可。
2. **键盘入口**：在选模式页面依次按 `1 → 3 → 3 → 2 → 3`（小键盘同样可用；按错会重置序列，按到 1 会当作新序列开头）。
3. 进入后沿用当前选择的角色和枪械；地图底图来自 `Endless_Forest`，原版刷怪表、Boss 表和刷怪时段全部清空，对局时间从 00:00 开始，计时上限设为 99999 秒防止误触发结算。

## 测试面板

进入测试地图后，左侧始终显示「展开测试面板」按钮：

- 游戏中直接点击：自动暂停当前对局，收起面板时自动恢复。
- 按 `ESC` 进入原版暂停后点击：在原版暂停界面上展开面板；收起面板后仍停留在原版暂停菜单，由玩家点「继续」恢复。
- 面板层级压在 `LMaxLevelBoosts` 的 ESC 暂停信息框之上（sortingOrder 32756），仍低于 `LMaxCodex` 的图鉴（32760）。
- 玩家死亡进入结算界面时，左侧按钮和面板会自动隐藏。

面板内容：

- **对局时间**：`-1分`、`+1分`、`+10分`、`跳到30分`、`跳到40分`、`时间清零`。
- **作弊开关**：`无敌`（切换 `PlayerHealth.isInvincible`）、`秒换弹`（给 `ReloadRate` 加 / 扣 999 倍率，等价把换弹时长压到约 1/1000）。
- **自选升级**：面板顶栏右侧「自选升级」按钮打开覆盖两栏的滚动选择浮层，4 列按钮列出当前已加载的全部升级词条（实测 167 项：通用池、角色专属、恶魔交易、夏娜光环碎片以及模组追加的升级都会自动出现，不写死名单）。点击某一项直接获得（走原版 `PlayerPerks.Equip(Powerup)`，和正常升级三选一 / 宝箱 / 恶魔交易同一条路径，并同步消耗普通池次数与 `takenPowerups` 前置记录）；同一项可重复点击，按钮显示 `×次数`，顶部状态显示总项数、已选次数与最近选择。每次打开浮层都会重新扫描目录，运行期动态加入池的条目会自动补齐；「返回测试面板」或关闭测试面板都会收起浮层，重开测试地图后已选次数清零，但升级本身仍按原版“只影响本局”。
- **属性调整**：攻速、移速、子弹伤害、弹速、换弹速度、子弹大小（倍率档位，每格分别 +25% / +25% / +25% / +25% / +50% / +10%）、弹丸数量与最大弹药（整数档位，每格 +1），每行带 `-`、`+`、`归零`；只影响本局，重开自动复原。
- **召唤怪物**：`带 AI [开/关]`、`清空召唤物`、场上召唤物计数；按 3 列按钮列出扫描到的敌怪预制体（带中文显示名 + 代码内注册名）。
  - 带 AI：保留原版移动、攻击和特殊技。
  - 不带 AI：`AIComponent.frozen = true`，停掉 AI 协程，清空移动向量和刚体速度，作为原地木桩。
  - 召唤位置以玩家为中心按黄金角散布；普通怪默认半径 2.4，Boss 默认半径 5。

### 莎布测试流程

1. 点「跳到30分」。
2. 保持 `带 AI [开]`，召唤「莎布 `ShubNiggurath`」和「自爆虫 `Boomer`」。
3. 把莎布血量打到 50% 以下；`LMaxMonstersAndSpawning` 的 `ShubEscapeSystem` 会锁存 `ShubEscapeController`，让莎布沿原版行走动作在画面内随机远离游走（默认安全距离 5.5、最大移速 7）。身边 3 格内出现 `Boomer` / `BigBoomer` 时，莎布播放完整蓄力动画与音效并发动半距离冲锋（初速为原版 20 的一半，约 4.9 世界单位），只有冲锋途中真正撞到自爆虫才把它以速度 18 踹向玩家。

## 配置

首次运行自动生成 `BepInEx/config/com.lmaxrouter.mtd.testmap.cfg`，目前可调：

| 节 | 键 | 默认 | 说明 |
|---|---|---|---|
| `UI` | `EntryHotZoneWidth` | 320 | 选模式页面右下角悬停热区宽度（参考分辨率 1920×1080 像素） |
| `UI` | `EntryHotZoneHeight` | 180 | 悬停热区高度 |
| `UI` | `PanelWidth` | 1180 | 测试面板宽度 |
| `UI` | `PanelHeight` | 900 | 测试面板高度 |
| `Summon` | `SummonRadius` | 2.4 | 普通怪召唤距离（世界单位） |
| `Summon` | `BossSummonRadius` | 5 | Boss / 高血量特殊怪召唤距离 |

## 文件

| 文件 | 说明 |
|---|---|
| `TestMapPlugin.cs` | BepInEx 插件入口（主类 `TestMapPlugin`，GUID `com.lmaxrouter.mtd.testmap`，版本 1.1.0）和配置绑定 |
| `TestMapFactory.cs` | 运行时复制 `Endless_Forest` 地图数据创建 `LMaxTestMap`，清空刷怪表并标记为无尽地图 |
| `TestMonsterCatalog.cs` | 从已加载 `MapData`、森林刷怪器字段和常驻敌怪预制体中扫描怪物模板，排序并给出中文显示名 |
| `TestUpgradeCatalog.cs` | 自选升级目录：从已加载的 `PowerupPoolProfile` / `CharacterData` / `PowerupGenerator` 运行期池（含动态 AddToPool）/ 已加载 `Powerup` 资产汇总去重，按中文名排序；集合变化时递增版本供 UI 重建 |
| `TestMapSession.cs` | 标题入口、热键序列、战斗场景启动、作弊 / 属性 / 自选升级 / 时间 / 召唤逻辑、面板自动暂停与死亡清理 |
| `TestMapSession.Ui.cs` | 标题入口按钮、左侧按钮、测试面板布局、顶栏自选升级入口与 4 列滚动升级浮层、召唤列表滚轮滚动（固定 84 像素步进） |
| `UiKit.cs` | 直角 UGUI / TMP 小工具：画布、按钮、文字、边框 |

## 构建与安装

```powershell
dotnet build 'LMaxTestMap\LMaxTestMap.csproj' -c Release --nologo
Copy-Item 'LMaxTestMap\bin\Release\net462\LMaxTestMap.dll' 'E:\!GAME\20 Minutes Till Dawn v1.0.3\BepInEx\plugins' -Force
```

## 与 `LMaxMonstersAndSpawning` 的软适配

`LMaxMonstersAndSpawning` 中：

- `SpawningSettings.cs` 增加 `TestMapName = "LMaxTestMap"`、`IsTestMap()`、`IsTestMapRun(timer)`；`IsEndlessForestMap()` 显式排除测试地图。
- `EndlessForestDirector.cs` 在测试地图中只调用 `_shubSystem.Tick(now, player)`，不驱动树系统 / Boss 排期。
- `BrainTreeSpawnDirector.cs` 在测试地图中直接返回，不生成树后脑怪。

因此测试地图可以单独启用；未安装 `LMaxMonstersAndSpawning` 时，测试地图的面板、召唤和作弊功能照常工作，只是莎布半血逃逸游走系统不存在。