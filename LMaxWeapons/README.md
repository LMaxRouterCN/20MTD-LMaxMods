# LMax Weapons（LMax 的武器 · 1.1.26）

给《20 Minutes Till Dawn》新增两把武器：**爆炸狙击枪 / Explosive Sniper Rifle** 和 **M.A.D.M.A.N.**。不改磁盘资产，所有枪数据 / 模型 / 子弹 / 爆炸都在标题界面运行时克隆原版资源拼出来。

## 武器一：爆炸狙击枪 / Explosive Sniper Rifle

| 项目 | 数值 / 行为 |
|---|---|
| 基础伤害 | 40 |
| 武器特性 | **子弹飞得越快，伤害越高**：最终伤害 ×（当前弹速 ÷ 基础弹速），线性正比；基础弹速 = 原版十字弩的 `projectileSpeed`（40） |
| 穿透 | 原生自带 2（走原版 `StatType.Piercing`，吃穿透升级） |
| 命中爆炸 | 每次命中带 `Health` 的目标都会炸一次（穿透继续往前飞）；1.1.15 起爆炸模板 `PF_ExplosiveSniperExplosion` 为纯 Trigger + `SniperExplosionDamage`：固定伤害 = 该发子弹当前伤害（`FloorToInt(proj.damage)`），沿用原版 `HPChange(-damage)` + `HarmfulOnContact.HitNotification` 结算，并对每个被炸到的 Health 目标补发一次 `Projectile.ImpactEvent`（保持灼烧/冰冻/诅咒/神罚/雷击/龙之烙印/斩杀等命中触发词条）；不再有实心碰撞，不推刚体，玩家被炸到时掉 1 心并显式径向击退（`ExplosionPlayerKnockbackSpeed`） |
| 弹匣 | 5 发，换弹 1.5 秒（走原版换弹流程，可正常看到换弹条） |
| 射速 | 2.0 发/秒（`shotCooldown = 0.5s`） |
| 弹速 | 初始同原版十字弩（运行时抄 `CrossbowData.projectileSpeed`，不写死） |
| 散布 / 不精准 | 0 / 0（指哪打哪） |
| 子弹外形 | 「尖头朝前的三角形」：128×128 贴图 @64 PPU、Sprite 子节点 scale 0.1 → 实际占地 **0.2×0.2 世界单位**（同原版圆形子弹直径）；等腰三角形，平底在尾、尖头朝前（右侧）。1.1.23 起重建成子物体 `Trail` 动态拖尾：挂在三角形平底后方、起始宽度 = 贴图实际宽度、`time=0.1s`（长度 = 当前弹速 × 0.1s）、奶油色、`sortingOrder` 沿用原版 0、与子弹同 layer；1.1.25 起已移除临时 3 倍试看缩放，恢复正式大小 |
| 枪身贴图 | 手绘 PNG `Assets/ExplosiveSniperRifle.png`（32×9，嵌入 DLL，16 PPU = 每像素 1/16 世界单位，和原版 16×16 @16PPU 枪贴图的像素大小一致 → 2.0×0.5625 世界单位）：`#333333` 像素 = 手握位置 → 作为 Sprite pivot / 枪根挂点；`#2D2D2D` 像素 = 枪口 → 相对手握像素的偏移（当前 1.5, 0.1875）给 `Firepoint`；选枪格子、战斗/死亡结算左上角装备栏、进化选择界面全部走统一 `ApplyWeaponIconFit`（`Simple` + `preserveAspect = true`）保持宽高比适应居中显示 |
| 解锁价格 | 5000 点（走原版 `Unlockable` 解锁流程，点击 Unlock 按钮真实扣 5000 点并写入存档） |

## 武器二：M.A.D.M.A.N.

| 项目 | 数值（1.1.17） |
|---|---|
| 解锁价格 | 5000 灵魂 |
| 基础伤害 | 50（走 `recipe.damage`：BulletDamage × ShootEvent 修正） |
| 伤害结算 | `Health.TakeDamage(DamageType.Bullet, damage)`：吃 TweakBulletDamage（致命弹丸 / 龙之烙印 / 灵魂之力等）、TweakDamageEvent（玻璃之书等全伤害修正），触发 TookDamageEvent（斩杀）与 BulletDamageKill；仍发 `HarmfulOnContact.HitNotification`，未发 `Projectile.ImpactEvent` |
| 伤害曲线 | 按命中目标距开火位置的真实距离结算，按实际最大半径归一化：最大半径前 10% 为无伤区（1.1.16 起区内不产生爆炸节点；区外爆炸范围扫进区内时仍有爆炸特效但 0 伤害、不击退）；10% 处开始 0% → 200% 线性，最外圈 200%（基础伤害 50 → 最外圈单次爆炸 100）；同一目标被几个爆炸重叠命中就各结算几次 |
| 单点爆炸范围 | 距离曲线 50% → 100%（与伤害共用 10%～100% 进度）× 子弹大小倍率（`recipe.size`，1.1.26 起仅设 0.05 下限，不设上限）；每圈点位数量按缩放后的实际爆炸半径重算，保证圆周不漏缝 |
| 弹匣 | 1 发 |
| 射击间隔 | 2.0 秒（射速 0.5 发/秒，`shotCooldown = 2.0s`；FireRate 同时缩短它和圈间隔） |
| 换弹时间 | 5.0 秒 |
| 波存活时间 | 固定 ≈1.82 秒（= 基准射程 9.0928 ÷ 基准波速 5）；弹速不再改变存活时间 |
| 最大半径 | 当前波速 × 固定存活时间 = `stats[ProjectileSpeed].Modify(5)` × 存活时间；基准弹速 5 时为 9.0928，弹速每 +1% 射程同步 +1% |
| 爆炸波扩散速度 | `recipe.projectileSpeed`（基准 5 世界单位 / 秒 × 弹速倍率） |
| 爆炸圈间隔 | `FireRate.ModifyInverse(0.2)` 秒（基准 0.2 秒；攻速越高圈越密），下限 `MadmanMinExplosionInterval = 0.05` 秒；整圈点位同时引爆，每圈播一次原版爆炸音效 |
| 节点数量 | 先按覆盖圆周所需最少点数精确计算并向上取整（宁可重叠不漏缝）；每 +1 扩散使基础点数 +1%（`MadmanSpreadNodeBonusPerPoint = 0.01`），负扩散不减少 |
| 每发弹丸数量 | 每多 1 发弹丸多生成 1 道波；第 i 道波延后 `(i - 1) × 0.3 秒 × (实际圈间隔 / 0.2)` 发射（基准 0.3 秒，同样吃 FireRate 缩放），同一开火点出发，各波独立结算伤害并各自每圈播一次音效 |
| 原版爆炸碰撞半径 | 1.0 世界单位（`PF_GrenadeExplosion` 的 `CircleCollider2D.radius`） |
| 模型 / 贴图 / 图标 | 基于原版榴弹发射器模型（保留 `Shooter` / 枪口火光），枪身换成 `Assets/MADMAN.png`（409×321 普通梗图，嵌入 DLL，Bilinear 采样）：pivot 固定在图片正中间 = 手握位置，贴图中心对齐枪根；`GunSprite` 上的 `Animator` 保留组件但清空 `runtimeAnimatorController` 并禁用（防止开火动画换回榴弹发射器帧；同时保证 `Gun.LoadGun` 仍能靠 Animator 把枪身收进 `gunSprites`）；世界宽度固定 2.0（高度按宽高比 ≈1.57），`Firepoint` 摆在图片右边缘中点；选枪格子、战斗/死亡结算左上角装备栏、进化选择界面同狙击枪用 `ApplyWeaponIconFit`（`Simple` + `preserveAspect = true`）保持宽高比适应 |
| 开火音效 | 左键开火时播放 `Assets/MadmanGunshot.wav`（22050Hz / 16bit / 单声道 PCM，≈3.98 秒，嵌入 DLL）：运行时解析 WAV 生成 AudioClip，克隆原版榴弹发射器枪声的 `SoundEffectSO`（沿用其音量 / pitch 配置）只替换 clips，赋给 `gun.gunshotSFX` |
| 换弹音效 | 换弹期间播放 `Assets/MadmanReload.wav`（22050Hz / 16bit / 单声道 PCM，≈4.34 秒，嵌入 DLL）：赋给 `gun.reloadSFXOverride` 替换原版换弹开始声（音量 / pitch 进换弹前从玩家 `reloadStartSFX` 同步）；正常换弹完成（`Ammo.Reload` 已调用）时不截断、让整段音效自然播完；中途被打断（开火 / 禁用打断，未走到 `Ammo.Reload`）时`ReloadState.Exit` 立即 Stop |
| 进化 | 高爆载荷（伤害 +50%）、速装机构（换弹 +50%）、扩容弹仓（弹匣 +1） |

### 机制

1. 每次开火释放 `numProjectiles` 道从玩家位置向外匀速扩散的隐形爆炸波（1.1.11 起波数 = 每发弹丸数量，默认 1 道；1.1.12 起多道波**不完全重叠**：第 i 道波延后 `(i - 1) × 波间隔` 开始扩散，基准波间隔 `MadmanWaveLaunchStagger = 0.3s`（= 1.5 × 基准圈间隔 0.2s），实际波间隔 = 实际圈间隔 × (0.3 / 0.2)，与圈间隔同比例吃 FireRate 缩放；延迟期间波冻结在同一开火点，暂停也冻结；各波独立结算伤害、各自每圈播音效）。`Shooter.Shoot` 被 prefix 拦截并手动补发 `TweakProjectileRecipe`，`onShoot` 照常扣弹；伤害 / 弹速 / 子弹大小取 `ProjectileRecipe` 快照（已含 `Gun.ShootEvent` 修改，如爆头增益）。
2. 波前**整圈同步引爆**：每隔 `cycleInterval = 0.2 ÷ 攻速倍率`（最低 0.05 秒；整圈共用计时器），按当前半径重新均分一圈点位，同帧全部引爆原版爆炸特效 `PF_GrenadeExplosion`（`ExplosionFX_0` + 0.3s 生命周期，留在原地播完）。1.1.16 起节点中心在 10% 无伤区内（`radius ≤ 10% × maxRadius`）的整圈直接不引爆（不生成爆炸、不播音效；r=0 起点也天然跳过）。
3. 点位数量随半径增长：按相邻点位中点的弦长 ≤ 当前爆炸的实际碰撞直径推导 `N_base = ceil(π / (2·asin(Re × scale / (2r))))`（`r ≤ Re×scale/2` 时为 1），再按扩散加成 `N = max(N_base, ceil(N_base × (1 + max(0, spread) × 0.01)))`；负扩散不减少，仍以覆盖圆周的最少点数为下限。每圈角度均匀分布（第 i 个角 = `2πi / N`）。
4. 伤害曲线按**命中目标距 origin（开火时玩家位置）的真实距离**结算（`MadmanExplosionDamage` 组件，挂在 M.A.D.M.A.N. 专用爆炸模板 `PF_MadmanExplosion` 上，随对象池克隆）：`distance ≤ 0.1R → 0`（直接 return），之后按 `t = (distance - 0.1R) / 0.9R` 线性提升到 200%（`floor(baseDamage × 2 × t)`），超过最大半径 R 的目标封顶 200%；R = 当前波速 × 固定存活时间，所以弹速提升会把伤害曲线和 10% 无伤区一起按空间同比拉伸。命中调用 `Health.TakeDamage(DamageType.Bullet, damage)`（1.1.11），每个爆炸独立结算，敌人重叠吃几个爆炸就扣几次伤害。模板已 `DestroyImmediate` 移除原版 `HarmfulOnContact` 和 `TriggerOnHitEffects`，所有 `Collider2D.isTrigger = true`，独立对象池 tag `PF_MadmanExplosion`。**自伤规则（1.1.5，1.1.14 改 Trigger + 显式击退）**：爆炸保留 `HarmfulToPlayer` tag，`PlayerHealth.CheckCollision` 前置补丁按玩家当前位置距 origin 的真实距离套同一条伤害曲线：0 伤害跳过扣血且不击退；>0 伤害先由 `PlayerHurtByExplosionPatch` 调用 `TryKnockbackPlayer` 给玩家 Dynamic `Rigidbody2D.velocity` 赋一次径向初速度（常量 `ExplosionPlayerKnockbackSpeed = 30`，可调手感），再放行原版扣血（1 心/次，带无敌帧、闪避与防护判定；无敌帧内仍在有伤区被推，和以前实心碰撞一致）。1.1.14 起爆炸碰撞体全是 Trigger：不参与物理 solver、不推任何刚体、爆炸之间不会互相触发回调，也删掉了 1.1.13 的 `IgnoreCollision` 同步；原版 `TriggerOnHitEffects` 一并移除，不再因碰撞误发 `Projectile.ImpactEvent`。1.1.16 起无伤区内节点不引爆；无伤区外第一圈节点中心在 10% 外（基准 r=1.0 > 0.909），其爆炸范围仍会扫进无伤区，该区域照常显示爆炸特效但按目标距离判 0 伤害、不击退。
5. 单个爆炸节点的最终范围（`localScale`）= 距离曲线 `50% → 100%`（`MadmanExplosionScaleAtRadius`，10% 进度处 50%，最外圈 100%）× 子弹大小倍率（`recipe.size`，1.1.26 起仅设 0.05 下限、不设上限，`MadmanNodeScaleAtRadius`）。1.1.16 起无伤区内节点不爆炸，r=0 起点和其它内圈节点一起自然跳过（不再需要 1.1.6 的单独 r=0 特判）。
6. 伤害取开火快照 `recipe.damage`（已含 BulletDamage 与 ShootEvent 修正），交给波的每个爆炸作为 `baseDamage`；命中时再经过 `TakeDamage(DamageType.Bullet, ...)` 的 TweakBulletDamage / TweakDamageEvent 修正。
7. 波存活满固定寿命（约 1.82 秒）时，在最外圈整圈补一轮满额（200%）爆炸后销毁；如果某个普通圈到点时距离波结束已不足半个圈间隔，就跳过由最外圈统一补。**每圈（含收尾最外圈）只播一次原版爆炸音效** `ExplosionSound.Play(null)`，多波错开后各波各自按自己的圈播放；仍不逐次震屏。
8. 爆炸对象池 80：整圈同步引爆时，基准情况下当前圈最多 29 个 + 上一圈（0.3s 生命周期内）约 27 个，峰值约 56；弹速/扩散/多波/投射物大小会改变实际峰值，池本身支持不够自动扩容。
9. 选枪菜单里在爆炸狙击枪之后追加第 13 个枪格（克隆十字弩条目），同样禁用 `*Victories` 文本、`preserveAspect=true`。

## 选枪菜单

- 标题界面加载后，克隆原版十字弩的选枪条目追加到 `GunMenu/Buttons` 末尾：第 12 格「爆炸狙击枪」、第 13 格「M.A.D.M.A.N.」（注入逻辑已泛化为 `InjectOneWeapon`，各自幂等扫描 `GunIconUI`）。
- 解锁价格 5000：保留克隆来的 `Unlockable`，反射改 `unlockCost = 5000` 和 `unlockCostTMP.text = "Unlock<br>5000"`，并追加到 `TitleScreenController.gunUnlocker.unlockables` 数组末尾；之后原版 `LoadData` 会把新槽位按存档设为锁定（锁图标 + Unlock 5000），点击按钮走原版 `UnlockWithPoints()` 扣 5000 点解锁，`Save()` 时新槽位一起写入 `gamedata.json` 持久化。
- 去掉克隆来的十字弩战绩星星子物体（先 `SetActive(false)` 再销毁，不残留「15 ✦」）；销毁克隆条目 `LoadoutItem` 上的十字弩 `Animator`（`AC_CrossbowUI` 会逐帧把格子图标改回十字弩 `T_Crossbow_SS_0`），保证格子显示新枪图标。
- 存档 `gunHighestClear` 长度为 20，下标 11 不会越界；原版选枪菜单本身不持久化「上次选中的枪」（重启游戏后回到默认选中项），新条目跟随原版行为。
- 20 级枪械进化菜单固定抽 3 个进化，所以给两把枪各配了 3 个只改属性、不换枪的进化：
  - **爆炸狙击枪**：极速膛线（弹速 +50%，伤害随之提高）/ 高爆装药（伤害 +50%）/ 贯穿弹芯（穿透 +2）。
  - **M.A.D.M.A.N.**：高爆载荷（伤害 +50%）/ 速装机构（换弹速率 +50%）/ 扩容弹仓（弹匣 +1）。
- 本地化文本在运行时写入 `LocalizationSystem` 的语言字典（简体 / 繁体中文用中文，其余语言用英文），不写磁盘 CSV；切换语言时原版会重建字典，本模组挂了 `UpdateDictionaries` 后置补丁自动补种回去。

## 实现方式（原理）

- **组装**：标题场景加载后（`WeaponInstaller.OnSceneLoaded`，`scene.buildIndex == 0`）从 `Resources.FindObjectsOfTypeAll<GunData>()` 找到 `RevolverData` / `CrossbowData` / `GrenadeLauncherData`：
  - `Instantiate(RevolverData)` 当枪数据底子，改所有数值、名称本地化 key、图标、模型、子弹、进化列表；
  - 模型克隆左轮 `PF_Revolver`，清空 `Animator` 的 `runtimeAnimatorController` 并禁用组件（防止开火动画把贴图切回左轮帧；保留组件本身否则 `Gun.LoadGun` 收集不到 `gunSprites`）；`GunSprite` 换成手绘 PNG 生成的 Sprite，因为 Sprite 的 pivot 已设在「手握」像素（`#333333`）上，`GunSprite.localPosition` 归零即可让握持点对齐枪根；加载贴图时扫描全部像素算出手握 / 枪口（`#2D2D2D`）位置，`Firepoint` 放在 `SniperMuzzleOffset`（枪口相对手握像素的偏移）上；换图只要保留两个色点，锚点会自动跟着变；模板本体保持 `SetActive(false)` 隐藏；
  - 子弹克隆左轮 `PF_RevolverProjectile`，`Sprite` 子节点换成风筝形贴图，挂空标记组件 `SniperBulletMarker`；改名 `PF_ExplosiveSniperProjectile`（对象池按名字当 tag，必须唯一）；模板同样保持 `SetActive(false)`；
  - 爆炸克隆榴弹 `PF_GrenadeExplosion` 并改名 `PF_ExplosiveSniperExplosion`，克隆后立即 `SetActive(false)`；拿榴弹子弹 `ExplosiveProjectile` 上的 `cameraShaker` / `soundFX`；再克隆一份给 M.A.D.M.A.N.（`PF_MadmanExplosion`，移除 `HarmfulOnContact`、挂 `MadmanExplosionDamage`）；每个场景加载后幂等注册进 `ObjectPooler`（`Action` 80 个，`dontDestroy = true`）。
  - 三个模板都隐藏是为了不让它们作为活动物体留在 `DontDestroyOnLoad` 场景原点（之前会导致标题界面屏幕中央出现枪贴图、战斗中枪贴图粘在地上）。
  - **M.A.D.M.A.N. 组装**：克隆 `GrenadeLauncherData` 当枪数据底子；模型走 `BuildMadmanModel`：克隆原版榴弹发射器、清空 `GunSprite` 上 `Animator` 的 `runtimeAnimatorController` 并禁用组件（保留组件供 `Gun.LoadGun` 收集 `gunSprites`）、`GunSprite.sprite` 换成 `MadmanIcon`（`Assets/MADMAN.png` 生成的 Sprite，pivot 正中间）并把 `GunSprite.localPosition` 归零、`Firepoint` 挪到图片右边缘中点（半宽 1.0），改名 `PF_MADMAN` 当隐藏模板（保留 `Shooter` / `PF_MuzzleFlash`，枪口火光是原版的）；开火音效 `gun.gunshotSFX` 由 `LoadMadmanGunshotSFX` 用嵌入 `Assets/MadmanGunshot.wav` 解析出 AudioClip、克隆原版榴弹枪声的 `SoundEffectSO` 替换 clips 生成（`LoadWavClipFromBytes` 支持 PCM 8/16/24/32bit 与 float32；开火 / 换弹共用 `LoadWavSoundEffect`）；换弹音效 `gun.reloadSFXOverride` 由 `LoadMadmanReloadSFX` 用嵌入 `Assets/MadmanReload.wav` 生成，补丁 7（`MadmanReloadSoundPatch`：`ReloadState.Enter` 前缀标记换弹开始并同步玩家 `reloadStartSFX` 音量配置、`SoundEffectSO.Play` 后置抓住 `MadmanReloadSFX` 播放出来的 AudioSource、`Ammo.Reload` 后置打「正常完成」标记、`ReloadState.Exit` 前缀按标记决定：正常完成放完整段音效 / 中途打断立即 Stop）；子弹用一个空 GameObject `PF_MADMANProjectile` 占位满足 `Gun.LoadGun` 的对象池注册（实际被拦截不生成）；射程从原版 `FlameCannon` 的 `GunData.projectileSpeed` × `MoveComponent2D` 指数减速公式反推实际射程（`v0/drag × (1 - e^(-drag·ttl))` ≈ 4.5464）后 ×2；爆炸碰撞半径从 `PF_GrenadeExplosion` 的 `CircleCollider2D.radius` 读取（1.0）。
- **Harmony 补丁 1（弹速增伤）**：`Gun.GetProjectileRecipe` postfix —— 只对 `gunData` 是本模组的枪生效，`recipe.damage *= recipe.projectileSpeed / data.projectileSpeed`。原版 `GetProjectileRecipe` 里 `recipe.projectileSpeed = stats[ProjectileSpeed].Modify(gunData.projectileSpeed)`，所以所有弹速加成 / 削减都会实时反映到伤害倍率；没有弹速加成时倍率正好 ×1。
- **Harmony 补丁 2（命中爆炸）**：`Projectile.OnCollisionEnter2D` postfix —— 只对带 `SniperBulletMarker` 的子弹、且撞到带 `Health` 的目标时触发 `SpawnExplosion`；复刻原版 `ExplosiveProjectile.SpawnExplosive`：从池里取爆炸物、把 `Harmful.damageAmount` 设为 `FloorToInt(proj.damage)`、放到子弹位置、缩放 = 子弹大小、激活、震屏 + 音效 + `ExplosiveProjectile.ProjExplodeEvent` 通知（`isSecondary` 时不发）。
- **Harmony 补丁 3（模型模板临时激活）**：`Gun.LoadGun` prefix / postfix —— 只对新枪生效：前置把隐藏模板 `SetActive(true)`，让 `Instantiate` 出来的枪模型是激活状态、`GetComponentsInChildren<Shooter>()` 能收集到开火组件；后置立刻把模板 `SetActive(false)` 藏回原位。参数名 `gunToLoad` 必须与原版一致。
- **Harmony 补丁 4（本地化补种）**：`LocalizationSystem.UpdateDictionaries` postfix —— 切语言重建字典后重新写入自定义词条。
- **Harmony 补丁 5（M.A.D.M.A.N. 开火拦截，1.1.11 重构）**：`Shooter.Shoot` prefix（参数 `recipe, numProjectiles, spread`）—— 当前枪是 `MadmanGun` 且属于玩家当前枪时，先手动 `PostNotification(TweakProjectileRecipe, recipe)`，再调用 `SpawnMadmanWaves(pc, recipe, numProjectiles, spread)`（按 `recipe.damage / projectileSpeed / size` 与 `stats[FireRate]`、`numProjectiles`、`spread` 生成 1～N 道 `MadmanWave`）、用反射激活 `Shooter.muzzleFlashObject`、手动调用 `shooter.onShoot?.Invoke()` 走 `Gun.OnShooterShoot` 扣弹，然后返回 `false` 跳过原版 `Shooter.Shoot`，不生成普通子弹。`MadmanWave` 支持 `startDelay` 延迟启动（多波错开发射；Update 里先扣除延迟再扩散，剩余帧时间补偿，暂停冻结）；按公式均布点位并复用对象池里的 `PF_MadmanExplosion`（M.A.D.M.A.N. 专用模板：已移除 `HarmfulOnContact`，只挂 `MadmanExplosionDamage`）。`SpawnMadmanExplosionAt` 配置 origin/maxRadius/baseDamage 后激活，命中时 `Health.TakeDamage(DamageType.Bullet, damage)` 按目标距 origin 的距离结算；爆炸狙击枪的 `SpawnExplosionAt` 走 `PF_ExplosiveSniperExplosion` 的 Trigger + `SniperExplosionDamage` 固定伤害（1.1.15 起；0 伤害时关闭碰撞体，只播特效不产生 Trigger 回调）。

## 装机和验证

1. `LMaxWeapons.dll` → 游戏目录 `BepInEx/plugins/`（和仓库其它模组一起装即可），重启游戏。
2. 标题 → 开始游戏 → 选角色 → 选枪界面第 12 格是爆炸狙击枪，第 13 格是 M.A.D.M.A.N.；两格都显示锁图标 + 红点「Unlock 5000」（没有十字弩的「15 ✦」战绩），各自点 Unlock 扣 5000 点解锁。爆炸狙击枪描述：伤害 40 / 射速 2.0 / 每发弹丸 01 / 弹匣 05 / 换弹 1.5；M.A.D.M.A.N. 描述：伤害 50 / 射速 0.5 / 每发弹丸 01 / 弹匣 01 / 换弹 5.0，附带「整圈同步引爆、每圈一次音效、最大射程前 10% 无伤区（区内不产生爆炸节点）、之后线性到最外圈 200%」说明；选枪格子里的 M.A.D.M.A.N. 图标保持原图宽高比适应格子、不拉伸。
3. 进局：标题界面 / 模式选择界面不再有贴图残留；战斗中只在角色手上有一把自绘 PNG 狙击枪（握持像素钉在角色手部、枪口朝准星、不会粘在出身点地面）；左上角弹药 005/005、开火 5 发后自动换弹（头顶出现换弹条，1.5 秒后回满 005/005）。
4. 子弹是奶油色风筝形（尾长头短）；命中敌人时出现榴弹同款爆炸（原版 `ExplosionFX` 帧动画 + 震屏 + 榴弹爆炸音效），穿透 2 能连续命中最多 3 个目标、无 bounce。
5. 选 M.A.D.M.A.N. 进局：手上是用户提供的梗图贴图（图片正中心钉在握持点、不会粘在出身点地面），左键开火听到新的自定义开火音效（`Assets/MadmanGunshot.wav`，原版枪声已被替换）/ 图片右边缘的枪口火光，弹匣变成 001/001，随后 5 秒换弹条；玩家脚下不再出现爆炸（1.1.6 取消起点点位），间隔 `0.2s ÷ 攻速倍率`（最低 0.05s）后开始沿波前**整圈同时**爆一圈原版爆炸（角度均匀、从内向外一圈圈同心扩散，每圈只响一次爆炸音效，特效留在原地播完）。节点爆炸范围 = 距离曲线 50%～100% × 子弹大小倍率；敌人按自己离你的真实距离吃伤害：最大半径前 10% 为无伤区（1.1.16 起区内节点不爆炸，区外爆炸扫进区内时只有特效、严格 0 伤害且不击退），10%～100% 从 0% 线性升到 200%（最外圈满额 100 基础伤害，随 BulletDamage / 爆头等修正同步增长，并吃致命弹丸 / 龙之烙印 / 灵魂之力 / 斩杀）；敌人站在几个爆炸重叠处就按该距离的伤害吃几次。波固定存活约 1.82 秒，最大半径 = 5 × 弹速倍率 × 1.82；弹速越高波跑得越快、射得更远，扩散越高每圈点位越多，每发弹丸多 1 就多 1 道延后 `0.3 秒 ÷ 攻速倍率` 发射的波；存活到时在最外圈补一圈满范围、200% 伤害后结束。
6. 加载日志应有：`[LMaxWeapons] 枪贴图加载完成：32x9 握持像素(7,6) 枪口像素(31,3) 局部枪口偏移=(1.500, 0.188)`、`[LMaxWeapons] M.A.D.M.A.N. 枪贴图加载完成：409x321 PPU=204.50 世界尺寸=2.00x1.6 握持点=正中间(0.5,0.5)`、`[LMaxWeapons] 原版火炮射程=4.5464 → M.A.D.M.A.N. 基准最大半径(弹速倍率1)=9.0928，爆炸基础碰撞半径=1.000`、`[LMaxWeapons] M.A.D.M.A.N. 固定波存活时间=1.8185 秒…`、`[LMaxWeapons] 爆炸狙击枪组装完成：damage=40 speed=40 ammo=5 pierce=2`、`[LMaxWeapons] M.A.D.M.A.N. 组装完成：damage=50 ammo=1 reload=5 baseWaveSpeed=5 baseInterval=0.2 baseLifetime=1.819 baseRange=9.093` 和 `已把「爆炸狙击枪」注入选枪菜单…` / `已把「M.A.D.M.A.N.」注入选枪菜单…`（共 13 把枪）；无 Harmony / 注入报错。

## 文件清单

| 文件 | 是什么 |
|---|---|
| `LMaxWeapons.dll` | 模组本体（1.1.26） |
| `LMaxWeapons.cs` | 源码，命名空间 `LMaxWeapons`，插件 GUID `com.lmaxrouter.mtd.weapons`，显示名 `LMax Weapons` |
| `LMaxWeapons.csproj` | 工程文件：只写 `<AssemblyName>LMaxWeapons</AssemblyName>` 和枪身 PNG 的嵌入资源项；公共引用都在仓库根 `Directory.Build.props`（1.0.2 起额外引用了 `UnityEngine.ImageConversionModule` 给 `Texture2D.LoadImage` 用） |
| `Assets/ExplosiveSniperRifle.png` | 手绘枪身贴图（32×9 RGBA），以 `LMaxWeapons.ExplosiveSniperRifle.png` 这个逻辑名嵌入 DLL，运行时 `LoadImage` 加载 |
| `Assets/MADMAN.png` | M.A.D.M.A.N. 武器贴图（409×321 PNG 梗图），以 `LMaxWeapons.MADMAN.png` 这个逻辑名嵌入 DLL，运行时 `LoadImage` 加载（pivot 正中间、Bilinear、世界宽 2.0） |
| `Assets/MadmanGunshot.wav` | M.A.D.M.A.N. 开火音效（22050Hz / 16bit / 单声道 PCM WAV），以 `LMaxWeapons.MadmanGunshot.wav` 这个逻辑名嵌入 DLL，运行时解析生成 `AudioClip`（`gun.gunshotSFX`） |
| `Assets/MadmanReload.wav` | M.A.D.M.A.N. 换弹音效（22050Hz / 16bit / 单声道 PCM WAV，≈4.34 秒），以 `LMaxWeapons.MadmanReload.wav` 这个逻辑名嵌入 DLL，运行时解析生成 `AudioClip`（`gun.reloadSFXOverride`） |

## 性能优化说明（1.1.14 / 1.1.15 / 1.1.16）

两把枪的爆炸从原版「实心碰撞体 + Kinematic Rigidbody2D」改成「纯 Trigger + 自管范围伤害」，属于性能向优化（结构上减少物理开销；**没有做过帧率 / 耗时基准测试，暂无量化数据**）。

- **原版做法的问题**：`PF_GrenadeExplosion` 是实心 `CircleCollider2D` + Kinematic `Rigidbody2D`（`useFullKinematicContacts`），带 `HarmfulOnContact` 和 `TriggerOnHitEffects`：
  - 实心碰撞会进 Box2D 接触生成 / solver：M.A.D.M.A.N. 一圈几十个爆炸同时存在，还会和 Dynamic 玩家刚体互相推挤；
  - 爆炸之间也会产生碰撞回调；`TriggerOnHitEffects` 在每次碰撞时无条件向 `PlayerController` 发 `Projectile.ImpactEvent`（撞玩家、撞别的爆炸也算）；
  - 1.1.13 为了 10% 无伤区不被推开，还被迫每个物理帧给每个爆炸同步 `Physics2D.IgnoreCollision`；
  - 1.1.16 之前，无伤区内的圈虽然对任何目标都只能造成 0 伤害，仍会按「整圈爆炸范围是否全部落入无伤区」的旧判据生成一部分无效爆炸对象。
- **现在的做法**：
  - 1.1.14（M.A.D.M.A.N.）/ 1.1.15（爆炸狙击枪）：`MakeTriggerExplosionTemplate` 把两个爆炸模板的 `Harmful` / `TriggerOnHitEffects` 全部 `DestroyImmediate` 移除、所有 `Collider2D.isTrigger = true`；命中只走 `ExplosionDamageBase.OnTriggerEnter2D` → 目标 `Health` 结算，不参与物理 solver、不推刚体、爆炸之间不产生回调；玩家有伤区击退改为一次显式 `Rigidbody2D.velocity` 赋值（`ExplosionPlayerKnockbackSpeed = 30`），不再依赖碰撞推力，也不需要 `IgnoreCollision` 同步。
  - 爆炸狙击枪的命中词条事件（`Projectile.ImpactEvent`）改由 `SniperExplosionDamage` 对每个真正吃到伤害的 `Health` 目标显式发一次，不再对玩家 / 其他爆炸乱发；M.A.D.M.A.N. 保持不发 `ImpactEvent`。
  - 1.1.16：M.A.D.M.A.N. 无伤区内（`radius ≤ 10% maxRadius`）的节点整圈不引爆，直接省掉无伤区里的无效爆炸对象与音效；无伤区外的爆炸范围扫进无伤区时仍有特效，但按距离曲线判 0 伤害、不击退。

## 已知取舍 / 注意

- 依赖克隆原版资源：`RevolverData` / `CrossbowData` / `GrenadeLauncherData` 的名字或结构如果因游戏更新改变，需要跟着改 `EnsureBuilt` / `BuildSniperModel` 里的常量。
- 爆炸狙击枪清空了模型 `Animator` 的 `runtimeAnimatorController` 并禁用组件（没有原版开火后坐动画，保留 `PF_MuzzleFlash` 枪口火光，枪声借用十字弩；保留 Animator 组件供 `Gun.LoadGun` 收集 `gunSprites`）；M.A.D.M.A.N. 也清空并禁用了 `GunSprite` 的 `Animator`（防止开火动画把贴图换回榴弹发射器帧；保留 `Shooter` / `PF_MuzzleFlash` 枪口火光），开火音效 1.1.8 起是 `Assets/MadmanGunshot.wav`（嵌入 DLL，不再是原版枪声；`SoundEffectSO` 沿用原版榴弹枪声的音量 / pitch 配置），枪身与选枪图标都是 `Assets/MADMAN.png`（pivot 正中间 = 手握位置，战斗内世界宽度固定 2.0 单位，高度按原图宽高比；改大小改 `MadmanSpriteWorldWidth` 即可）。
- M.A.D.M.A.N. 数值（基础伤害 50、射击间隔 2.0s = 射速 0.5 发/秒、换弹 5.0s、基准波速 5 单位/秒、基准圈间隔 0.2s、圈间隔下限 0.05s、固定波存活时间 ≈1.82s、前 10% 无伤区（区内不产生爆炸节点）、最外圈 200%、扩散每点 +1% 节点、解锁价 5000、3 个进化内容）与狙击枪一样都是 `WeaponsPlugin` 顶部常量，可按手感直接改常量重编；武器描述会按这些常量/基准寿命自动拼接。
- M.A.D.M.A.N. 每圈（含收尾最外圈；1.1.16 起无伤区内的圈不引爆、不播音效，r=0 起点自然跳过）只调用一次 `ExplosionSound.Play(null)`，不会因为一圈有 29 个爆炸就叠 29 次音效；不逐次震屏；1.1.12 起多波错开发射，各波各自每圈播一次。基准波间隔 `0.3s` 可在 `MadmanWaveLaunchStagger` 调。原版 `SoundEffectSO` 对同名音效有最多 10 个同时播放的限流，如果实测觉得音效太密 / 尾声被吞，可调大 `MadmanExplosionInterval` 或后续换更短的音效。
- 1.1.11 起 M.A.D.M.A.N. 仍**不**发 `Projectile.ImpactEvent`（元素附魔 / OnHitTrigger 等命中触发词条不会从爆炸触发），只发 `HarmfulOnContact.HitNotification`；伤害已走 `TakeDamage(DamageType.Bullet)`。径向圈距 = 波速 × 圈间隔，随弹速增加不会被自动压回，内圈可能出现径向空带（只保证每圈圆周被节点完全覆盖）。
- 选枪菜单现在 13 格（原版 11 + 新 2）：若原版网格布局为固定 6 列会排成三行（6+6+1），`Buttons` 容器按拉伸锚点留白，正常不溢出；实机请顺手看一眼第 13 格位置。
- 枪身贴图是嵌入 DLL 的手绘 PNG（`Assets/ExplosiveSniperRifle.png`，Point 采样），不修改游戏目录里的任何资产；子弹贴图仍是运行时 `Texture2D` 生成，退出即消失。
- 手绘 PNG 里的两个纯红像素（坐标 28,3 和 29,3）目前原样保留显示，没有特殊用途；如果只是画图时的标记色，改图重编即可。
- 手绘 32×9 贴图在选枪格子里用 `preserveAspect = true` 等比适应正方形格子（会按宽度撑满、上下留空居中）；战斗左上角 Loadout 图标原样不拉伸。
- 爆炸命中只对触发到的带 `Health` 的目标结算（原版 `Projectile.OnCollisionEnter2D` 也是只认 `Health`，撞墙 / 障碍物不炸）；1.1.15 起两种爆炸的碰撞体都是 Trigger。
- 进化是专门配的 3 个属性进化（避免 20 级进化菜单强制抽 3 个时越界），不换枪。
- 弹药 / 伤害等数值都写了常量在 `WeaponsPlugin` 顶部，想调手感直接改常量重编。

## Changelog

- **1.1.26**：配合 `LMaxOptimizationsAndFixes` 的子弹大小对数递减曲线（不设上限），移除 M.A.D.M.A.N. 自己的 5 倍子弹大小上限：`MadmanNodeScaleAtRadius` / `SpawnMadmanWaves` / `MadmanWave.Init` 三处 clamp 改为只保留 `MadmanMinProjectileSize = 0.05` 下限；中英文武器描述同步改为「下限 0.05 倍，不设上限」。版本号升到 1.1.26。
- **1.1.25**：用户确认三角形子弹 + 拖尾效果后，移除临时 3 倍试看缩放（`TrialBulletVisualScale`），恢复正式尺寸：`Sprite` 子节点保持原版 `localScale=(0.1, 0.1, 1)` → 实际占地 0.2×0.2 世界单位，拖尾起始宽度自动回到 0.2（与三角形底边等宽）。版本号升到 1.1.25。
- **1.1.24**：修复重建的三角形子弹拖尾在游戏里看不见。
  - 根因：1.1.23 把 Trail 的 `sortingOrder` 设成 `-1`，被场景背景/地面层盖住；另外 Trail 子物体用了默认 layer 0，没跟子弹的 Bullet 层对齐；顺带发现 3 倍试看缩放把 `Sprite` 子节点的 Z 也乘成了 3。
  - 修复：`sortingOrder` 改回沿用原版尾迹的 0；`trailGo.layer = go.layer`；试看缩放只改 X/Y、Z 保持 1。版本号升到 1.1.24。
- **1.1.23**：给三角形子弹重建动态拖尾（按用户反馈「没有拖尾」）。
  - 不用原版根节点 `TrailRenderer`（它从子弹中心起、宽 0.1856，会和三角形错位），改为在 `BuildSniperBullet()` 里创建子物体 `Trail`：位置在三角形平底（尾部）正后方，`startWidth` = 贴图实际宽度（3 倍试看时 0.6，正式 1x 时 0.2），`endWidth = 0`；沿用原版 `time=0.1s`、`minVertexDistance=0.1`、奶油色 `colorGradient`、`Default-Line` 材质、`View` 对齐；`sortingOrder=-1` 垫在子弹贴图后面。长度仍然随速度缩放（= 当前弹速 × 0.1s）。版本号升到 1.1.23。
- **1.1.22**：修复 1.1.21 三角形子弹在游戏里显示成一条横线的问题。
  - 根因：`BuildTriangleBulletSprite()` 的半宽公式 `(W - 1 - x) / (W - 1)` 是 int 整数除法，x > 0 时恒为 0，只有最左一列有高度，三角形退化成一条线。
  - 修复：除数显式转 float：`(W - 1 - x) / (float)(W - 1)`，恢复正常等腰三角形；版本号升到 1.1.22。
- **1.1.21**：按用户要求把爆炸狙击枪子弹从菱形改成三角形（尖头朝前）。
  - 复用原有的 128×128 画布、64 PPU、Sprite 子节点 scale 0.1 流程：半宽公式改成单段线性收尖（平底在尾 x=0 占满 128px 高，尖头在 x=127），占地仍为 0.2×0.2（同原版 `T_Circle`）；函数改名 `BuildKiteBulletSprite()` → `BuildTriangleBulletSprite()`；`TrailRenderer` 仍保持移除；临时 3 倍试看缩放保留。版本号升到 1.1.21。
- **1.1.20**：移除爆炸狙击枪子弹的三角形尾迹，改成纯风筝形子弹。
  - 根因：克隆自左轮子弹的根节点自带 `TrailRenderer`（`time = 0.1s`、`startWidth = 0.1856`、高速下拖出很长的尖三角形），之前的 1.1.19 只把贴图加宽到 0.2×0.2，但尾迹仍在，视觉上还是「三角形底边拼一个大菱形」。
  - 修复：`BuildSniperBullet()` 用 `DestroyImmediate` 移除所有 `TrailRenderer`，子弹只显示纯风筝贴图本身；保留 128×128 画布（0.2×0.2 占地，同原版 `T_Circle`）。当前 `TrialBulletVisualScale = 3f` 是给用户临时看轮廓的 3 倍缩放，正式值改回 1f 即可。版本号升到 1.1.20。
- **1.1.19**：爆炸狙击枪子弹贴图画布从 128×48 改为 128×128（实际占地 0.2×0.2，同原版 `T_Circle`），修复宽度只有 0.075 世界单位、被尾迹盖掉大半的问题。
- **1.1.18**：修复爆炸狙击枪在死亡结算页面左上角装备栏里的图标被拉成方块糊成一块。
  - 根因：原版 `LoadoutInitializer.Start` 直接把 `Loadout.GunSelection.icon` 赋给左上角装备栏的 `gunIcon` Image，没有设 `preserveAspect`（原版 16×16 正方形枪图标看不出来）；本模组爆炸狙击枪贴图是 32×9 长条、M.A.D.M.A.N. 是 409×321 横图，被压进正方形槽位拉伸变形。
  - 修复：抽出统一方法 `WeaponsPlugin.ApplyWeaponIconFit(Image image, Sprite icon = null)`（`type = Image.Type.Simple` + `preserveAspect = true`，即 UI 的「保持宽高比 / 适应」）。三处图标入口全部复用它：`InjectOneWeapon` 选枪格子、`LoadoutIconFitPatch`（Harmony 后置 `LoadoutInitializer.Start` 给 `gunIcon` 套用）、`GunEvoIconFitPatch`（Harmony 后置 `GunEvoUI.SetProperties` 给进化图标套用）；全局补丁对所有枪生效，以后新增武器不用再单独写适配代码。版本号升到 1.1.18。
- **1.1.17**：修复新枪枪身精灵不在 `Gun.gunSprites` 里（虚无符文附魔光效只染准星不染枪身，`SetVisible` 也管不到新枪）。
  - 根因：`BuildSniperModel` / `BuildMadmanModel` 之前直接 `Destroy` 模型上的 `Animator`；原版 `Gun.LoadGun` 只遍历 `gunAnimators`（`Animator` 列表）再收集其子物体里的 `SpriteRenderer`，没有 Animator 时 `gunSprites` 为空。
  - 修复：两处都改为保留 `Animator` 组件，只把 `runtimeAnimatorController = null` 并 `anim.enabled = false`——开火动画仍不会把贴图换回原版帧，同时 `Gun.LoadGun` 能正常把枪身 `SpriteRenderer` 收进 `gunSprites`（`LMaxOptimizationsAndFixes` 的虚无附魔光效与 `Gun.SetVisible` 都恢复生效）；版本号升到 1.1.17。
- **1.1.16**：M.A.D.M.A.N. 无伤区内节点不爆炸。
  - `MadmanWave.EmitRing` 的跳过判据从「`radius + scaledExplosionRadius <= noDamageRadius`（整圈爆炸最大触及范围都在无伤区内才跳过）」改为「`radius <= noDamageRadius`（节点中心在 10% 无伤区内就整圈不引爆）」；不再需要单独的 r=0 起点特判，1.1.6 的起点取消逻辑与旧的整圈范围跳过补丁一起废弃。
  - 保留「0 伤害爆炸有特效无伤无击退」：无伤区外爆炸范围扫进无伤区时爆炸特效照常播；`MadmanExplosionDamage.ComputeDamage` 对无伤区内敌人返回 0（不发受击事件 / 不发 ImpactEvent），`PlayerHurtByExplosionPatch.WouldHarmAt` 对无伤区内玩家返回 false（不扣血、不显式击退）。
  - 武器描述（中英文）同步补充「最大半径前 10% 无伤区内不产生爆炸节点；区外爆炸波及区内时仍有特效但 0 伤害、不击退」；版本号升到 1.1.16。
- **1.1.15**：爆炸狙击枪的爆炸同样改成 Trigger 判定 + 显式玩家击退。
  - 抽出公共基类 `ExplosionDamageBase`：统一处理 `OnTriggerEnter2D` 命中（取目标 `Health` → 子类 `ComputeDamage` → 子类 `ApplyDamage`，`OnCollisionEnter2D` 仅作非 Trigger 兜底）和玩家有伤区显式径向击退 `TryKnockbackPlayer`；`MadmanExplosionDamage` 与新增的 `SniperExplosionDamage` 都继承它。
  - `EnsureBuilt` 里新增 `MakeTriggerExplosionTemplate`：`ExplosionPrefab`（爆炸狙击枪模板）克隆后同样移除 `HarmfulOnContact` / `TriggerOnHitEffects`、所有 `Collider2D.isTrigger = true`，再挂 `SniperExplosionDamage`；`MadmanExplosionPrefab` 从它再克隆并去掉 `SniperExplosionDamage`、换挂 `MadmanExplosionDamage`。
  - 爆炸狙击枪爆炸伤害保持原管线：`SniperExplosionDamage.Configure(FloorToInt(proj.damage))` 后按固定伤害 `Health.HPChange(-damage)` + `HarmfulOnContact.HitNotification` 结算；并对每个吃伤害的 `Health` 目标显式补发一次 `Projectile.ImpactEvent`（替代原来实心碰撞时由 `TriggerOnHitEffects` 触发的命中时词条，不再对玩家/其它爆炸误发）。
  - `SpawnExplosionAt` 改为配置 `SniperExplosionDamage`（0 伤害仍关闭碰撞体只播特效）；玩家受击补丁从 `PlayerHurtByMadmanPatch` 泛化为 `PlayerHurtByExplosionPatch`，统一认 `ExplosionDamageBase`，两种爆炸都按原版扣 1 心并显式击退；击退常量 `MadmanPlayerKnockbackSpeed` 更名为 `ExplosionPlayerKnockbackSpeed`（值仍为 30）。
  - 版本号升到 1.1.15。
- **1.1.14**：M.A.D.M.A.N. 爆炸改 Trigger 判定 + 显式玩家击退（去掉物理碰撞击退）。
  - `MadmanExplosionPrefab` 克隆后所有 `Collider2D.isTrigger = true`，并移除原版 `TriggerOnHitEffects`；不再参与物理 solver / 不推刚体 / 爆炸之间无碰撞回调，也不再因爆炸碰撞乱发 `Projectile.ImpactEvent`；爆炸狙击枪的 `ExplosionPrefab` 保持不变。
  - 删除 1.1.13 的 `Physics2D.IgnoreCollision` 同步及 `FixedUpdate`/OnEnable/OnDisable 相关字段，`MadmanExplosionDamage` 只保留距离伤害曲线 + `TryKnockbackPlayer`。
  - 新增常量 `MadmanPlayerKnockbackSpeed = 30f`；`PlayerHurtByMadmanPatch` 在有伤区先 `TryKnockbackPlayer` 给玩家 `Rigidbody2D.velocity` 赋径向击退初速度，再按原版扣 1 心；0 伤害区既不扣血也不击退（Trigger 不会物理推人）。
  - 敌人原本就是 Kinematic 刚体且原版爆炸不带 `Knockback` 组件，本来也不推敌人，本次不给敌人加击退；版本号升到 1.1.14。
- **1.1.13**：修复 M.A.D.M.A.N. 10% 无伤区仍被击退（已被 1.1.14 的 Trigger 方案取代）。
  - 根因：无伤区此前只通过 `PlayerHurtByMadmanPatch` 屏蔽了 `PlayerHealth` 扣血；爆炸预制体的 `Rigidbody2D` 是 Kinematic + 实心 `CircleCollider2D`，玩家 `PlayerTransform` 是 Dynamic `Rigidbody2D` + `BoxCollider2D`，第一圈爆炸范围扫到玩家时物理引擎会把玩家硬推开（与伤害无关）。
  - `MadmanExplosionDamage` 新增玩家碰撞体静态缓存与 `Physics2D.IgnoreCollision` 同步：`OnEnable`（激活瞬间）+ `FixedUpdate`（每物理帧）按玩家当前位置套伤害曲线，`WouldHarmAtRaw == false`（10% 无伤区）时忽略本爆炸与玩家碰撞体的碰撞，`true` 时有伤区恢复碰撞；玩家 0.3 秒内跨过 10% 边界也会正确切换；池对象失活时清理绑定状态，下次激活重新同步。只忽略与玩家的碰撞对，敌人碰撞与伤害不受影响。
  - 武器描述（中英文）与 README 补充「无伤区不掉血也不被击退，出无伤区照常扣 1 心并保留原版击退」；版本号升到 1.1.13。
- **1.1.12**：多波错开发射。
  - 新增常量 `MadmanWaveLaunchStagger = 0.3f`（基准攻速下相邻两道波的发射延迟，= 1.5 × 基准圈间隔 0.2s）；实际波间隔 `waveGap = interval × (0.3 / 0.2)`，和圈间隔同比例受 `stats[FireRate]` 缩放并继承圈间隔下限。
  - `SpawnMadmanWaves` 给第 i 道波传入 `startDelay = i × waveGap`（第 1 道 0 延迟立即出发），所有波仍在同一开火点 origin、同一发快照参数；原先「多波完全重叠、只有第一波播音效」的 `playSound` 逻辑删除，改为各波 `MadmanWave` 各自延迟启动、各自每圈播音效。
  - `MadmanWave` 用 `startDelay` 字段替代 `playSound`：Update 里先扣延迟，延迟结束当帧把剩余 `dt` 继续用于扩散，保证低帧率下延迟仍准确；暂停时延迟和波一起冻结。
  - 武器描述与 README 同步补充多波延迟公式；版本号升到 1.1.12。
- **1.1.11**：M.A.D.M.A.N. 属性映射重构 + 固定波存活时间 + 武器描述写全。
  - 伤害命中由 `Health.HPChange(-damage)` 改为 `Health.TakeDamage(DamageType.Bullet, damage)`：吃 TweakBulletDamage（致命弹丸 / 龙之烙印 / 灵魂之力等）与 TweakDamageEvent，触发 TookDamageEvent（斩杀）与 BulletDamageKill；保留 `HarmfulOnContact.HitNotification`，仍未发 `Projectile.ImpactEvent`。
  - `Shooter.Shoot` 拦截 prefix 改为接收 `ProjectileRecipe recipe, int numProjectiles, float spread`，手动补发 `TweakProjectileRecipe`（对齐原版事件顺序）；伤害 / 弹速 / 子弹大小直接取 recipe 快照，吃到 `Gun.ShootEvent`（如爆头增益）。
  - 取消固定最大射程：波存活时间固定 `MadmanBaseLifetime = MadmanBaseRange / MadmanWaveSpeed`（≈1.82s），最大半径 = 当前波速 × 存活时间（`recipe.projectileSpeed` 同时提高波速与射程）；伤害曲线、10% 无伤区、爆炸范围曲线都按实际最大半径归一化。
  - 节点爆炸范围 = 距离曲线 50%～100% × `recipe.size`（clamp 0.05～5，同原版 `Projectile.size` 上限）。
  - 圈间隔 = `stats[FireRate].ModifyInverse(0.2)`，下限 `MadmanMinExplosionInterval = 0.05s`；每圈节点数 = 圆周覆盖最少点数再按扩散加成 `ceil(base × (1 + max(0, spread) × 0.01))`（负扩散不减少）；每发弹丸数 = 波数（多波完全重叠、独立结算伤害，每圈音效只由第一波播一次）；整圈爆炸都落在 10% 无伤区内的圈直接跳过。
  - 武器描述（中英文）改为按常量/基准寿命动态拼接，写全波存活时间、最大半径、伤害曲线、节点范围、圈间隔、节点数扩散公式、多波规则与弹药/换弹；版本号升到 1.1.11。
- **1.1.10**：修正 M.A.D.M.A.N. 换弹音效的停播时机。
  - 1.1.9 在 `ReloadState.Exit` 一律 Stop，导致换弹提速后正常换弹完成时音效被提前截断；改为区分正常完成和中途打断。
  - 新增补丁 8：`Ammo.Reload` 后置 `OnAmmoReloaded()` —— 正常换弹完成时 `ReloadCR` 会先调用 `ammo.Reload()`，此时置 `madmanReloadCompleted = true`。
  - `OnMadmanReloadStateEnter()`（替代原 `SyncMadmanReloadSFXConfig()`）：进换弹时置 `madmanReloadActive / madmanReloadCompleted`，清掉上次残留音效，同步玩家 `reloadStartSFX` 的音量 / pitch 配置；`OnMadmanReloadStateExit()`：正常完成时不动音效、让整段 AudioClip 自然播完（`SoundEffectSO.Play` 自带的定时销毁负责收尾），中途打断（未经过 `Ammo.Reload`）时立即 `StopMadmanReloadSound()`；版本号升到 1.1.10。
- **1.1.9**：M.A.D.M.A.N. 换弹音效替换。
  - 新增 `Assets/MadmanReload.wav`（用户提供的 22050Hz / 16bit / 单声道 PCM WAV，≈4.34 秒），csproj 加 `EmbeddedResource`（LogicalName `LMaxWeapons.MadmanReload.wav`）。
  - 抽出通用 `LoadWavSoundEffect()`（开火 / 换弹共用：读嵌入资源 → `LoadWavClipFromBytes` → 克隆模板 `SoundEffectSO` 替换 clips），`LoadMadmanGunshotSFX` 改为调用它，新增 `LoadMadmanReloadSFX`。
  - `BuildMadmanGun` 里 `gun.reloadSFXOverride` 从 `null` 改为 `MadmanReloadSFX`（失败退回 null，即原版 `reloadStartSFX`）。
  - 新增补丁 7 `MadmanReloadSoundPatch`：`ReloadState.Enter` 前缀 `SyncMadmanReloadSFXConfig()`（把音量 / pitch / semitones 同步成玩家 `reloadStartSFX` 的配置）、`SoundEffectSO.Play` 后置 `PlayPostfix`（`__instance == MadmanReloadSFX` 时记下返回的 AudioSource）、`ReloadState.Exit` 前缀 `StopMadmanReloadSound()`（换弹完成 / 开火打断 / 禁用打断都立即 Stop + 销毁该 AudioSource）；版本号升到 1.1.9。
- **1.1.8**：M.A.D.M.A.N. 开火音效替换。
  - 新增 `Assets/MadmanGunshot.wav`（用户提供的 22050Hz / 16bit / 单声道 PCM WAV），csproj 加 `EmbeddedResource`（LogicalName `LMaxWeapons.MadmanGunshot.wav`）。
  - 新增 `LoadWavClipFromBytes()`（同步解析 RIFF/WAVE，支持 PCM 8/16/24/32bit 与 float32）和 `LoadMadmanGunshotSFX()`（解析 WAV → `AudioClip.Create` + `SetData`，克隆原版榴弹发射器 `gunshotSFX` 的 `SoundEffectSO` 替换 `clips`、改名 `LMaxMadmanGunshot`）；`BuildMadmanGun` 里 `gun.gunshotSFX` 从原版榴弹枪声改为该新音效（失败时退回原版）；版本号升到 1.1.8。
- **1.1.7**：M.A.D.M.A.N. 数值与贴图更新。
  - 攻速（射速）改为 0.5 发/秒：`MadmanShotCooldown` 0.5 → 2.0（`shotCooldown = 2.0s`）；换弹时间 `MadmanReloadDuration` 3.0 → 5.0 秒。
  - 新增 `Assets/MADMAN.png`（409×321 用户提供的梗图），csproj 加 `EmbeddedResource`（LogicalName `LMaxWeapons.MADMAN.png`）；新增 `LoadMadmanSpriteFromResource()`：`LoadImage` → Bilinear 采样 → `Sprite.Create`，pivot `(0.5, 0.5)`（手握位置 = 图片正中间），PPU = 宽像素 / `MadmanSpriteWorldWidth`（2.0，同爆炸狙击枪宽度 → 世界尺寸 2.0×1.57 左右）。
  - 新增 `BuildMadmanModel()`：克隆原版榴弹发射器后清空 `Animator` 的 `runtimeAnimatorController` 并禁用组件（1.1.17 起保留组件供 `Gun.LoadGun` 收集 `gunSprites`）、把 `GunSprite.sprite` 换成 `MadmanIcon` 且 `GunSprite.localPosition` 归零、`Firepoint` 挪到图片右边缘中点（半宽 1.0）；`BuildMadmanGun` 改用它，图标/进化图标都走 MadmanIcon；选枪界面照旧由 `InjectOneWeapon` 统一设 `Simple + preserveAspect` 保持宽高比适应。
  - 新增 `ReadEmbeddedResourceBytes()` 复用嵌入资源读取（`LoadSniperSpriteFromResource` 同步改用）；版本号升到 1.1.7。
- **1.1.6**：取消玩家脚下起点（r=0）爆炸点位。
  - `MadmanWave.Init` 不再调用 `SpawnMadmanExplosionAt(origin, ...)`，也不再播起点那一次 `PlayExplosionSound()`；波从第一个 `cycleInterval` 圈（0.2s 后 r≈1.0）开始引爆。
  - 其余圈的点位数量、爆炸范围 50%→100%、伤害曲线、对玩家的 0 伤区/有伤区自伤判定、音效节奏均未改动；版本号升到 1.1.6。
- **1.1.5**：自伤改为按 M.A.D.M.A.N. 伤害曲线判定（替换 1.1.4 的一刀切 Untagged 方案）。
  - 新增 **Harmony 补丁 6（`PlayerHurtByMadmanPatch`）**：`PlayerHealth.CheckCollision` prefix —— 对带 `MadmanExplosionDamage` 的爆炸按玩家所在位置距 origin 的真实距离调用 `MadmanDamageAtDistance`：结果 0（前 10% 无伤区）返回 `false` 跳过原版 `HarmfulToPlayer` 扣血；结果 >0 放行原版逻辑（玩家掉 1 心，带无敌帧/闪避/防护判定）。其它带 `HarmfulToPlayer` tag 的物体不受影响。
  - `MadmanExplosionDamage` 新增 `WouldHarmAt(Vector3 worldPos)` 给补丁复用同一条曲线；专用爆炸模板保留原版 `HarmfulToPlayer` tag，移除 1.1.4 的 `Untagged` 改动；版本号升到 1.1.5。
- **1.1.4**：修复 M.A.D.M.A.N. 会炸死玩家自己的问题（已由 1.1.5 取代）。
  - 根因：原版爆炸预制体 `PF_GrenadeExplosion` 的 GameObject tag 是 `HarmfulToPlayer`，玩家 `PlayerHealth` 与带该 tag 的碰撞体接触就会掉 1 血（原版手雷的自伤机制，拿到爆炸免疫强化才会移除该弱点）；M.A.D.M.A.N. 的爆炸波从玩家脚下起爆，玩家移动时碰到环上的爆炸就会自伤致死。
  - 修复：`EnsureBuilt` 创建 M.A.D.M.A.N. 专用模板 `PF_MadmanExplosion` 时把根对象 `tag` 设为 `Untagged`（对象池克隆继承该 tag），玩家碰撞检测直接忽略；敌方仍按 `MadmanExplosionDamage` 的径向曲线吃伤害；版本号升到 1.1.4。
- **1.1.3**：真正修复 M.A.D.M.A.N. 伤害曲线没生效的问题。
  - 根因：Unity 物理回调对 `enabled = false` 的 MonoBehaviour 仍会触发，1.1.2 只把原版 `HarmfulOnContact.enabled` 设为 `false`，它仍在每次碰撞里固定扣 50 血（实测同一棵树每次按距离伤害前都先掉 50，把曲线尤其是内圈无伤区完全盖住）。
  - 修复：`EnsureBuilt` 里额外克隆一份 M.A.D.M.A.N. 专用爆炸模板 `PF_MadmanExplosion`，用 `DestroyImmediate` 从模板上移除 `HarmfulOnContact` 后再 `AddComponent<MadmanExplosionDamage>()`；`EnsureExplosionPool` 把两份模板注册为两个独立对象池 tag；`GetPooledExplosionAt(position, scale, prefab)` 改为按模板取池；`SpawnMadmanExplosionAt` 走专用池、不再操作 `HarmfulOnContact`；`SpawnExplosionAt` 走狙击枪池；`MadmanExplosionDamage.TryHit` 显式检查 `enabled` 并去掉诊断日志；`MadmanExplosionDamage` 命中 0 伤害直接返回、只发 `HarmfulOnContact.HitNotification` 通知。
  - 狙击枪模板 `PF_ExplosiveSniperExplosion` 保持原版 `HarmfulOnContact` 固定伤害；`SpawnExplosionAt` 对 0 伤害改为关闭碰撞体（而非禁组件）确保不触发任何回调；版本号升到 1.1.3。
- **1.1.2**：M.A.D.M.A.N. 爆炸范围与伤害曲线修正。
  - 单个爆炸节点的范围随射程进度线性 50% → 100%（`MadmanMinExplosionScale = 0.5f`、`MadmanMaxExplosionScale = 1f`，与伤害共用 `MadmanProgressAtRadius`：前 10% 射程为 50%，最外圈 100%）；`EmitRing` / `SpawnOuterRing` / 起点爆炸都传入对应 `scale`，并把 `CalcPointCount` 的爆炸半径改成 `explosionRadius × scale`，保证内圈小爆炸仍覆盖圆周不漏缝。
  - 修复「伤害曲线没生效」：不再按波圈中心半径预先写死 `HarmfulOnContact.damageAmount`，新增 `MadmanExplosionDamage`（挂到爆炸模板，随对象池克隆）；M.A.D.M.A.N. 的爆炸（`SpawnMadmanExplosionAt`）关闭原版 `HarmfulOnContact`，命中时按目标到 origin 的真实距离调用 `MadmanDamageAtDistance` 结算：前 10% 最大射程严格 0 伤害、10% 起 0% → 200% 线性、重叠几个爆炸各结算一次；保留原版 `onHarm` 与 `HarmfulOnContact.HitNotification` 事件；爆炸狙击枪仍走原版固定伤害。
  - 抽出 `GetPooledExplosionAt` 公共取池逻辑（位置/缩放设置与伤害组件配置分离，保证组件在 `SetActive(true)` 前配置完成）；本地化描述同步补充单点范围 50%～100%；版本号升到 1.1.2。
- **1.1.1**：M.A.D.M.A.N. 手感修正。
  - 波前点位改为**整圈同步引爆**：`MadmanWave` 移除每点位独立计时 `PointSlot` 和新点位立即引爆逻辑，改为整圈共用一个 `ringTimer`；每隔 `MadmanExplosionInterval`（0.2s）在 `EmitRing` 里按当前半径重新计算 `CalcPointCount` 并同帧、等角、同伤害地生成整圈爆炸，视觉从螺旋变为一圈圈向外扩散的同心圆环。
  - 伤害曲线：新增 `MadmanNoDamageRadiusFraction = 0.1f`；`DamageAtRadius` 在 `radius ≤ 10% × maxRadius` 返回 0，之后按 `(radius - 0.1R) / 0.9R` 线性映射到 0% → 200%（最外圈仍是 200%）。
  - 音效：新增 `PlayExplosionSound()`；起点 r=0、每个整圈、收尾最外圈各调用一次 `ExplosionSound.Play(null)`（每圈一次），仍不逐次震屏；狙击枪逻辑不变。
  - 本地化 M.A.D.M.A.N. 描述同步更新（整圈同步引爆、每圈响一次、前 10% 无伤害）；版本号升到 1.1.1。
- **1.1.0**：新增第二把武器「M.A.D.M.A.N.」。
  - `Version` 升到 `1.1.0`；选枪注入泛化为 `InjectOneWeapon`，克隆十字弩条目按顺序注入爆炸狙击枪（第 12 格）与 M.A.D.M.A.N.（第 13 格）。
  - `BuildMadmanGun`：克隆 `GrenadeLauncherData`，弹匣 1、换弹 3.0s、基础伤害 50、射击间隔 0.5s；`ComputeFlameCannonRange` 用 `FlameCannon` 的弹速 + `MoveComponent2D.drag` + `TimeToLive.lifetime` 指数衰减公式反推原版火炮实际射程（≈4.5464）再 ×2 作为爆炸波最大半径；从 `PF_GrenadeExplosion` 读取爆炸碰撞半径 1.0。
  - 新增 `Shooter.Shoot` prefix 拦截实际子弹生成，改为 `SpawnMadmanWave` 生成隐形扩散波 `MadmanWave`：波前均布点位循环引爆对象池里的原版爆炸（`PF_GrenadeExplosion`），点位数量按覆盖波周长公式向上取整随半径增加；伤害随半径线性 0→200%，独立爆炸独立结算；波到达最大半径时最外圈补一整圈满额爆炸后销毁；0 伤害爆炸禁用 `HarmfulOnContact` 只播特效。
  - `SpawnExplosion` 拆出 `SpawnExplosionAt` 公共池化爆炸生成；爆炸池 50 → 80；`GunLoadTemplatePatch` 泛化支持 `MadmanGun` 模型模板；`Gun.LoadGun` 仍自动收集 `Shooter`，开火时反射激活 `muzzleFlashObject`。
  - M.A.D.M.A.N. 本地化文本（中英文名字 / 描述 / 3 个进化）写入 `SeedLocalizationKeys`。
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