# LMax Weapons（LMax 的武器 · 1.0.3）

给《20 Minutes Till Dawn》新增一把武器：**爆炸狙击枪 / Explosive Sniper Rifle**。不改磁盘资产，所有枪数据 / 模型 / 子弹 / 爆炸都在标题界面运行时克隆原版资源拼出来。

## 武器特性

| 项目 | 数值 / 行为 |
|---|---|
| 基础伤害 | 40 |
| 武器特性 | **子弹飞得越快，伤害越高**：最终伤害 ×（当前弹速 ÷ 基础弹速），线性正比；基础弹速 = 原版十字弩的 `projectileSpeed`（40） |
| 穿透 | 原生自带 2（走原版 `StatType.Piercing`，吃穿透升级） |
| 命中爆炸 | 每次命中带 `Health` 的目标都会炸一次（穿透继续往前飞）；复用原版榴弹发射器的爆炸预制体 / 爆炸伤害 / 震屏 / 音效，爆炸伤害 = 该发子弹当前伤害（`FloorToInt(proj.damage)`） |
| 弹匣 | 5 发，换弹 1.5 秒（走原版换弹流程，可正常看到换弹条） |
| 射速 | 2.0 发/秒（`shotCooldown = 0.5s`） |
| 弹速 | 初始同原版十字弩（运行时抄 `CrossbowData.projectileSpeed`，不写死） |
| 散布 / 不精准 | 0 / 0（指哪打哪） |
| 子弹外形 | 「尾部更长的菱形」（风筝形）：128×48 贴图，最宽处靠前 64%，尾段约 81px、头段约 46px；长度与原版圆形子弹直径一致（0.2 世界单位） |
| 枪身贴图 | 手绘 PNG `Assets/ExplosiveSniperRifle.png`（32×9，嵌入 DLL，16 PPU = 每像素 1/16 世界单位，和原版 16×16 @16PPU 枪贴图的像素大小一致 → 2.0×0.5625 世界单位）：`#333333` 像素 = 手握位置 → 作为 Sprite pivot / 枪根挂点；`#2D2D2D` 像素 = 枪口 → 相对手握像素的偏移（当前 1.5, 0.1875）给 `Firepoint`；选枪格子用 `type = Simple` + `preserveAspect = true` 保持宽高比适应居中显示 |
| 解锁价格 | 5000 点（走原版 `Unlockable` 解锁流程，点击 Unlock 按钮真实扣 5000 点并写入存档） |

## 选枪菜单

- 标题界面加载后，克隆原版十字弩的选枪条目追加到 `GunMenu/Buttons` 末尾（第 12 格，下标 11），显示名「爆炸狙击枪」。
- 解锁价格 5000：保留克隆来的 `Unlockable`，反射改 `unlockCost = 5000` 和 `unlockCostTMP.text = "Unlock<br>5000"`，并追加到 `TitleScreenController.gunUnlocker.unlockables` 数组末尾；之后原版 `LoadData` 会把新槽位按存档设为锁定（锁图标 + Unlock 5000），点击按钮走原版 `UnlockWithPoints()` 扣 5000 点解锁，`Save()` 时新槽位一起写入 `gamedata.json` 持久化。
- 去掉克隆来的十字弩战绩星星子物体（先 `SetActive(false)` 再销毁，不残留「15 ✦」）；销毁克隆条目 `LoadoutItem` 上的十字弩 `Animator`（`AC_CrossbowUI` 会逐帧把格子图标改回十字弩 `T_Crossbow_SS_0`），保证格子显示新枪图标。
- 存档 `gunHighestClear` 长度为 20，下标 11 不会越界；原版选枪菜单本身不持久化「上次选中的枪」（重启游戏后回到默认选中项），新条目跟随原版行为。
- 20 级枪械进化菜单固定抽 3 个进化，所以给它配了 3 个只改属性、不换枪的进化：
  - **极速膛线**：弹速 +50%（子弹飞得更快，伤害也随之提高）
  - **高爆装药**：伤害 +50%
  - **贯穿弹芯**：穿透 +2
- 本地化文本在运行时写入 `LocalizationSystem` 的语言字典（简体 / 繁体中文用中文，其余语言用英文），不写磁盘 CSV；切换语言时原版会重建字典，本模组挂了 `UpdateDictionaries` 后置补丁自动补种回去。

## 实现方式（原理）

- **组装**：标题场景加载后（`WeaponInstaller.OnSceneLoaded`，`scene.buildIndex == 0`）从 `Resources.FindObjectsOfTypeAll<GunData>()` 找到 `RevolverData` / `CrossbowData` / `GrenadeLauncherData`：
  - `Instantiate(RevolverData)` 当枪数据底子，改所有数值、名称本地化 key、图标、模型、子弹、进化列表；
  - 模型克隆左轮 `PF_Revolver`，删掉 `Animator`（否则开火动画会把贴图切回左轮帧）；`GunSprite` 换成手绘 PNG 生成的 Sprite，因为 Sprite 的 pivot 已设在「手握」像素（`#333333`）上，`GunSprite.localPosition` 归零即可让握持点对齐枪根；加载贴图时扫描全部像素算出手握 / 枪口（`#2D2D2D`）位置，`Firepoint` 放在 `SniperMuzzleOffset`（枪口相对手握像素的偏移）上；换图只要保留两个色点，锚点会自动跟着变；模板本体保持 `SetActive(false)` 隐藏；
  - 子弹克隆左轮 `PF_RevolverProjectile`，`Sprite` 子节点换成风筝形贴图，挂空标记组件 `SniperBulletMarker`；改名 `PF_ExplosiveSniperProjectile`（对象池按名字当 tag，必须唯一）；模板同样保持 `SetActive(false)`；
  - 爆炸克隆榴弹 `PF_GrenadeExplosion` 并改名 `PF_ExplosiveSniperExplosion`，克隆后立即 `SetActive(false)`；拿榴弹子弹 `ExplosiveProjectile` 上的 `cameraShaker` / `soundFX`；每个场景加载后幂等注册进 `ObjectPooler`（`Action` 50 个，`dontDestroy = true`）。
  - 三个模板都隐藏是为了不让它们作为活动物体留在 `DontDestroyOnLoad` 场景原点（之前会导致标题界面屏幕中央出现枪贴图、战斗中枪贴图粘在地上）。
- **Harmony 补丁 1（弹速增伤）**：`Gun.GetProjectileRecipe` postfix —— 只对 `gunData` 是本模组的枪生效，`recipe.damage *= recipe.projectileSpeed / data.projectileSpeed`。原版 `GetProjectileRecipe` 里 `recipe.projectileSpeed = stats[ProjectileSpeed].Modify(gunData.projectileSpeed)`，所以所有弹速加成 / 削减都会实时反映到伤害倍率；没有弹速加成时倍率正好 ×1。
- **Harmony 补丁 2（命中爆炸）**：`Projectile.OnCollisionEnter2D` postfix —— 只对带 `SniperBulletMarker` 的子弹、且撞到带 `Health` 的目标时触发 `SpawnExplosion`；复刻原版 `ExplosiveProjectile.SpawnExplosive`：从池里取爆炸物、把 `Harmful.damageAmount` 设为 `FloorToInt(proj.damage)`、放到子弹位置、缩放 = 子弹大小、激活、震屏 + 音效 + `ExplosiveProjectile.ProjExplodeEvent` 通知（`isSecondary` 时不发）。
- **Harmony 补丁 3（模型模板临时激活）**：`Gun.LoadGun` prefix / postfix —— 只对新枪生效：前置把隐藏模板 `SetActive(true)`，让 `Instantiate` 出来的枪模型是激活状态、`GetComponentsInChildren<Shooter>()` 能收集到开火组件；后置立刻把模板 `SetActive(false)` 藏回原位。参数名 `gunToLoad` 必须与原版一致。
- **Harmony 补丁 4（本地化补种）**：`LocalizationSystem.UpdateDictionaries` postfix —— 切语言重建字典后重新写入自定义词条。

## 装机和验证

1. `LMaxWeapons.dll` → 游戏目录 `BepInEx/plugins/`（和仓库其它模组一起装即可），重启游戏。
2. 标题 → 开始游戏 → 选角色 → 选枪界面最右下角（第 12 格）显示锁图标 + 红点「Unlock 5000」（没有十字弩的「15 ✦」战绩）；点 Unlock 按钮扣 5000 点解锁，解锁后格子显示新枪图标；悬停左侧描述：伤害 40 / 射速 2.0 / 每发弹丸 01 / 弹匣 05 / 换弹 1.5，描述「子弹飞得越快，伤害越高：伤害 = 基础伤害 ×（当前弹速 ÷ 基础弹速，基础弹速等于十字弩弹速）。命中敌人时爆炸。自带穿透 2，弹匣 5 发。」
3. 进局：标题界面 / 模式选择界面不再有贴图残留；战斗中只在角色手上有一把自绘 PNG 狙击枪（握持像素钉在角色手部、枪口朝准星、不会粘在出身点地面）；左上角弹药 005/005、开火 5 发后自动换弹（头顶出现换弹条，1.5 秒后回满 005/005）。
4. 子弹是奶油色风筝形（尾长头短）；命中敌人时出现榴弹同款爆炸（原版 `ExplosionFX` 帧动画 + 震屏 + 榴弹爆炸音效），穿透 2 能连续命中最多 3 个目标、无 bounce。
5. 加载日志应有：`[LMaxWeapons] 枪贴图加载完成：32x9 握持像素(7,6) 枪口像素(31,3) 局部枪口偏移=(1.500, 0.188)`、`[LMaxWeapons] 爆炸狙击枪组装完成：damage=40 speed=40 ammo=5 pierce=2` 和 `已把「爆炸狙击枪」注入选枪菜单，条目下标 11，共 12 把枪`；无 Harmony / 注入报错。

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxWeapons.dll` | 模组本体（1.0.3） |
| `LMaxWeapons.cs` | 源码，命名空间 `LMaxWeapons`，插件 GUID `com.lmaxrouter.mtd.weapons`，显示名 `LMax Weapons` |
| `LMaxWeapons.csproj` | 工程文件：只写 `<AssemblyName>LMaxWeapons</AssemblyName>` 和枪身 PNG 的嵌入资源项；公共引用都在仓库根 `Directory.Build.props`（1.0.2 起额外引用了 `UnityEngine.ImageConversionModule` 给 `Texture2D.LoadImage` 用） |
| `Assets/ExplosiveSniperRifle.png` | 手绘枪身贴图（32×9 RGBA），以 `LMaxWeapons.ExplosiveSniperRifle.png` 这个逻辑名嵌入 DLL，运行时 `LoadImage` 加载 |

## 已知取舍 / 注意

- 依赖克隆原版资源：`RevolverData` / `CrossbowData` / `GrenadeLauncherData` 的名字或结构如果因游戏更新改变，需要跟着改 `EnsureBuilt` / `BuildSniperModel` 里的常量。
- 枪模型删掉了 `Animator`，所以没有原版开火后坐动画（保留 `PF_MuzzleFlash` 枪口火光）；枪声借用十字弩。
- 枪身贴图是嵌入 DLL 的手绘 PNG（`Assets/ExplosiveSniperRifle.png`，Point 采样），不修改游戏目录里的任何资产；子弹贴图仍是运行时 `Texture2D` 生成，退出即消失。
- 手绘 PNG 里的两个纯红像素（坐标 28,3 和 29,3）目前原样保留显示，没有特殊用途；如果只是画图时的标记色，改图重编即可。
- 手绘 32×9 贴图在选枪格子里用 `preserveAspect = true` 等比适应正方形格子（会按宽度撑满、上下留空居中）；战斗左上角 Loadout 图标原样不拉伸。
- 爆炸只对撞到带 `Health` 的目标触发（和原版 `Projectile.OnCollisionEnter2D` 判定一致）；撞墙 / 障碍物不炸。
- 进化是专门配的 3 个属性进化（避免 20 级进化菜单强制抽 3 个时越界），不换枪。
- 弹药 / 伤害等数值都写了常量在 `WeaponsPlugin` 顶部，想调手感直接改常量重编。

## Changelog

- **1.0.3**：新一版手绘贴图 + 显示修正。
  - 更新 `Assets/ExplosiveSniperRifle.png` 为新一版手绘 PNG（仍为 32×9，手握 `(7,6)` / 枪口 `(31,3)` 锚点不变）。
  - 选枪界面 `LoadoutItem` 的 `Image` 改为 `type = Image.Type.Simple` 且 `preserveAspect = true`，修正 32×9 贴图被拉伸成正方形糊成一块的问题。
  - `SniperPixelsPerUnit` 由 32 改为 16，让战斗中枪身每像素大小与原版枪贴图（16×16 @16PPU）一致；`Firepoint` 偏移由锚点按新 PPU 自动换算为 `(1.5, 0.1875)`。
- **1.0.2**：枪身贴图换成手绘 PNG。
  - 新增 `Assets/ExplosiveSniperRifle.png`（32×9）并嵌入 DLL；删除旧的 16×16 ASCII 像素画 `IconRows` / `BuildIconSprite`。
  - 新增 `LoadSniperSpriteFromResource()`：`LoadImage` 读 PNG → 扫描 `#333333`（手握）和 `#2D2D2D`（枪口）锚点 → 用握持像素做 Sprite pivot、枪口相对偏移写入 `SniperMuzzleOffset` 给 `Firepoint`；找不到锚点会打 Warning 并退回默认位置。
  - `Directory.Build.props` 增加 `UnityEngine.ImageConversionModule` 引用。
- **1.0.1**：修复与补充。
  - 解锁价格设为 5000 点：保留原版 `Unlockable` 并追加进 `gunUnlocker.unlockables`，真实扣点、解锁、存档持久化；去掉锁图标 / Unlock 按钮强制隐藏。
  - 武器描述加入伤害计算公式（中英文）。
  - 模型 / 子弹 / 爆炸模板统一 `SetActive(false)`，新增 `Gun.LoadGun` prefix/postfix 在加载期间临时激活模型模板，修复标题界面屏幕中央和战斗中地面粘住枪贴图。
  - 选枪条目销毁 `LoadoutItem` 上的 `AC_CrossbowUI` 动画器，修正新枪图标被换回十字弩的问题；战绩子物体立即隐藏再销毁。
- **1.0.0**：初版，新增武器「爆炸狙击枪」。
  - 修复：选枪条目注入时机早于原版解锁加载，克隆源当时还是锁定外观 → 改为先调用 `Unlockable.Unlock()` 再销毁组件并兜底隐藏 `LockSprite` / `UnlockButton`，不再显示「Unlock 3150」和锁图标。
  - 补齐 3 个进化的描述本地化 key，并给 `LocalizationSystem.UpdateDictionaries` 挂补种补丁，切语言不丢文本。