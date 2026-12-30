using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Logging;
using flanne;
using flanne.Core;
using flanne.PerkSystem;
using flanne.Player;
using flanne.TitleScreen;
using flanne.UI;
using flanne.UIExtensions;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace LMaxWeapons
{
    // LMax 的武器 / LMax Weapons
    // 1.0.0 新增武器「爆炸狙击枪 / Explosive Sniper Rifle」：
    //   - 武器特性：子弹飞行速度越快，伤害越高（伤害 × 当前弹速 ÷ 基础弹速，线性正比；基础弹速 = 原版十字弩的 GunData.projectileSpeed）
    //   - 原生自带穿透 2（GunData.piercing = 2，走原版 StatType.Piercing 属性管线，吃穿透类升级加成）
    //   - 命中敌人时爆炸（复用原版榴弹发射器的爆炸预制体/爆炸伤害/音效/震屏，每次命中敌人都炸一次，穿透继续往前飞）
    //   - 弹匣 5 发（maxAmmo = 5，走原版 StatType.MaxAmmo 管线）
    //   - 子弹飞行速度初始值和原版十字弩一样（运行时直接抄 CrossbowData.projectileSpeed，不写死）
    //   - 子弹外形是「尖头朝前的三角形」：运行时生成的 128×128 等腰三角形（平底在尾、尖头在右），实际占地 0.2×0.2 同原版圆形子弹，替换掉原版圆形子弹贴图
    // 1.0.1 修复与补充：
    //   - 解锁价格 5000：保留克隆条目的 Unlockable 并追加进原版 gunUnlocker.unlockables（真实扣点解锁 + 存档持久化）
    //   - 武器描述里写明伤害计算公式
    //   - 模型/子弹/爆炸模板统一 SetActive(false) 藏起来（Gun.LoadGun 时由补丁临时激活），消除屏幕中央/战斗地面粘住贴图
    //   - 选枪界面图标：销毁克隆条目 LoadoutItem 上的十字弩 Animator（AC_CrossbowUI 会把图标换回十字弩），并彻底隐藏战绩子物体
    // 1.0.2 枪身贴图换成手绘 PNG（作为嵌入资源打进 DLL：Assets/ExplosiveSniperRifle.png，32×9）：
    //   - 运行时直接从嵌入资源读 PNG 生成 Texture2D/Sprite，不再用代码逐像素拼 16×16 图标
    //   - 贴图里用颜色标了两个锚点，代码启动时自动扫描像素定位（换图/挪锚点不用改代码）：
    //       #333333 = 手握位置 → 作为 Sprite 的 pivot，枪身挂在枪根原点
    //       #2D2D2D = 枪口     → 决定 Firepoint 的局部坐标（枪口火光 / 子弹出生点对齐枪口像素）
    //   - 像素密度和原版枪贴图一致（16×16 @16PPU → 本贴图也走 16 PPU）：32×9 贴图 → 2.0×0.5625 世界单位
    // 1.0.3：选枪界面图标保持宽高比适应格子；战斗内枪身像素大小与同原版（PPU 32 → 16）；更新手绘贴图
    // 1.1.0：新增第二把武器「M.A.D.M.A.N.」：
    //   - 弹匣 1 发、换弹 3 秒、射速 0.5 秒/发；一次开火只在玩家当前位置生成一个向外扩散的隐形爆炸波
    //   - 波前环形分布爆炸点位，每个点位按周期循环触发原版榴弹爆炸（PF_GrenadeExplosion）直到波到达最大半径消失
    //   - 点位数量随波半径增长：按「爆炸碰撞半径能否完全覆盖波前圆周」精确计算并向上取整（宁可重叠，不能漏缝）
    //   - 最大半径 = 原版火炮（FlameCannon）实际射程的 2 倍（运行时从火炮 GunData / 子弹 TimeToLive / MoveComponent2D.drag 算）
    //   - 爆炸伤害随离玩家半径线性增长：r=0 时为 0，最外圈为武器当前伤害的 200%；每个爆炸独立结算，重叠几次就吃几次伤害
    //   - 模型/图标复用原版榴弹发射器外观，进化给 3 个只改属性、不换枪的选项
    // 1.1.1：M.A.D.M.A.N. 手感修正：
//   - 爆炸波前改为「整圈同步引爆」：每隔固定间隔，按当前半径重新均分一圈点位并同帧全部引爆（原来是各点位独立计时 + 新增点位立即引爆，会呈螺旋状）
//   - 每圈（含起点和收尾最外圈）只播一次原版爆炸音效，不再每个爆炸各播一次
//   - 伤害曲线：最大射程前 10% 无伤害，10% 处开始按距离线性递增，最外圈 200%
// 1.1.2：M.A.D.M.A.N. 调整：
//   - 单个爆炸节点的范围随距离线性 50% → 100%（与伤害共用 10%～100% 射程进度；点位覆盖公式改用缩放后的实际爆炸半径，小爆炸也不漏缝）
//   - 伤害曲线改到「命中目标距玩家开火位置的真实距离」上结算（0%～10% 射程严格 0 伤害，10%～100% 从 0% 线性到 200%）：
//     原来伤害按波圈中心半径预先写死在 HarmfulOnContact.damageAmount 上，爆炸碰撞体半径 1.0 会把内圈目标也波及，看起来曲线没生效；
//     现在每个爆炸带 MadmanExplosionDamage，命中时按目标到 origin 的距离套曲线，重叠几个爆炸仍各结算一次
// 1.1.3：修复 M.A.D.M.A.N. 伤害曲线被原版固定 50 伤害遮盖的问题：
//     Unity 的物理回调（OnCollisionEnter2D / OnTriggerEnter2D）即使 MonoBehaviour 被 enabled=false 也照样触发，
//     之前只把原版 HarmfulOnContact 禁用，它仍会每次碰撞额外扣 50 血（还带受击事件），把径向伤害曲线盖住；
//     现在给 M.A.D.M.A.N. 单独克隆一份爆炸模板并直接移除 HarmfulOnContact（独立对象池），狙击枪模板保持原样，
//     两种伤害模式不再共用同一批池对象，也不靠 enabled 开关屏蔽物理回调
// 1.1.4：修复 M.A.D.M.A.N. 会炸死玩家自己的问题（1.1.5 已改为按伤害曲线判定，见下）：
//     原版 PF_GrenadeExplosion 的 tag 是 HarmfulToPlayer，玩家 PlayerHealth 碰到带这个 tag 的碰撞体就会掉 1 血（原版手雷自伤就靠它）；
//     之前 M.A.D.M.A.N. 的波从玩家脚下起爆，玩家移动时碰到环上的爆炸就会自伤致死
// 1.1.5：按用户要求恢复「该无伤就无伤，该有伤就照常掉血」：
//     不再一刀切把 M.A.D.M.A.N. 爆炸改成 Untagged（那样有伤害的爆炸也炸不到玩家了）；
//     保留原版 HarmfulToPlayer tag，挂 PlayerHealth.CheckCollision 前置补丁：对带 MadmanExplosionDamage 的爆炸，
//     先按玩家距 origin 的真实距离套同一条伤害曲线，算出 0 伤害（前 10% 射程）就跳过原版扣血；
//     算出 >0 伤害就放行原版 PlayerHealth 扣血（和原版手雷自伤一样：1 颗心、带无敌帧/闪避/防护判定）
// 1.1.6：取消玩家脚下起点（r=0）的那个爆炸点位：Init 不再生成中心爆炸也不播那次起爆音效，波改为第一圈（0.2s 后 r≈1.0）才开始引爆；
//     其余圈的点位、爆炸范围、伤害曲线、对玩家的自伤判定等全部不变。
// 1.1.7：M.A.D.M.A.N. 手感与外观调整：
//   - 攻速（射速）0.5 发/秒 → shotCooldown 2.0 秒；换弹时间 3 秒 → 5 秒
//   - 武器贴图换成用户提供的 PNG（Assets/MADMAN.png，409×321，作为嵌入资源打进 DLL 生成 Sprite）：
//     手握位置 = 图片正中间 → Sprite pivot (0.5, 0.5)，GunSprite 放回枪根原点，贴图中心对齐握持点；
//     世界宽度固定 2.0（同爆炸狙击枪宽度），高度按原图宽高比；删掉 GunSprite 的 Animator 防止开火动画换回榴弹发射器帧；
//     Firepoint 摆到图片右边缘中点
//   - 所有武器图标槽（选枪格子 / 战斗与死亡结算左上角装备栏 / 进化选择界面）统一走 ApplyWeaponIconFit（Simple + preserveAspect，保持宽高比适应）
// 1.1.8：M.A.D.M.A.N. 开火音效（左键按下时由 Gun.Update 播放的 gunData.gunshotSFX）换成用户提供的 WAV：
//   - Assets/MadmanGunshot.wav（22050Hz / 16bit / 单声道 PCM）作为嵌入资源打进 DLL
//   - 运行时自解析 WAV → AudioClip.Create + SetData，再克隆原版榴弹发射器枪声的 SoundEffectSO 改 clips/名字
//     （音量、音高随机范围沿用原版枪声配置），赋给 MadmanGun.gunshotSFX；原来借用原版榴弹发射器的枪声
// 1.1.9：M.A.D.M.A.N. 换弹音效换成用户提供的 WAV（Assets/MadmanReload.wav，22050Hz / 16bit / 单声道，≈4.34 秒）：
//   - 赋给 MadmanGun.reloadSFXOverride：ReloadState.Enter 会播放它（替换原版 reloadStartSFX 的换弹开始声）
//   - 音量 / pitch / semitones 在进入换弹前从玩家原版 reloadStartSFX 同步，听感和原版换弹声一致
//   - Harmony 后置 SoundEffectSO.Play 抓取该音效播放出来的 AudioSource；Harmony 前缀 ReloadState.Exit
//     （换弹完成切回 Idle/Shooting、开火打断、被禁用打断都会走 Exit）时立即 Stop + 销毁它，
//     实现「一边换弹一边放，换弹完成 / 被打断就同步停掉」
// 1.1.10：修正 M.A.D.M.A.N. 换弹音效的停播时机：
//   - 之前 ReloadState.Exit 一律 Stop，换弹提速后（换弹时间短于 4.34 秒的音频）正常完成时音效会被截断
//   - 现在挂钩 Ammo.Reload 后置打标记：正常换弹完成（ReloadCR 里会先调 ammo.Reload() 再切状态）→ Exit 时不平息，
//     让 AudioClip 自然把整段播完（SoundEffectSO.Play 自己会按 clip.length 定时销毁临时 AudioSource）
//   - 中途被打断（开火 / 禁用打断，Exit 时还没走到 ammo.Reload()）→ Exit 时立即 Stop + 销毁，同步打断音效
// 1.1.11：M.A.D.M.A.N. 数值映射重构（对齐原版子弹 / 武器属性管线，并把所有映射写进武器描述）：
//   - 伤害结算改走 Health.TakeDamage(DamageType.Bullet, ...)：吃致命弹丸 / 龙之烙印 / 灵魂之力等 TweakBulletDamage 修正，
//     以及 TweakDamageEvent（玻璃之书等全伤害修正），并触发 TookDamageEvent（斩杀）与 BulletDamageKill
//   - 开火拦截 Prefix 接收 Shooter.Shoot 的 ProjectileRecipe 快照（并在拦截时手动补发 TweakProjectileRecipe，对齐原版顺序）：
//     伤害 / 弹速 / 子弹大小都直接取 recipe（已经过 Gun.ShootEvent 修正，如爆头类增益）
//   - 最大射程不再写死：波存活时间固定为「基准射程 ÷ 基准波速」（约 1.82 秒），最大半径 = 当前弹速 × 存活时间；
//     弹速（ProjectileSize 以外的 ProjectileSpeed）同时增益扩散速度与射程；伤害曲线、10% 无伤区、爆炸范围曲线
//     全部按实际最大半径归一化（站定点伤害占比随弹速上升而下降，天然防止纯数值膨胀）
//   - 单个节点爆炸范围 = 距离曲线（50%～100%）× 子弹大小倍率（recipe.size，0.05～5，上限同原版 Projectile.size）
//   - 圈间隔 = 0.2 秒 ÷ 攻速倍率（FireRate；下限 0.05 秒防止一圈接一圈刷爆对象池）；Gun.shotCooldown 本身也吃 FireRate
//   - 每圈节点数 = 覆盖圆周所需最少点数（精确公式向上取整）为下限，再按扩散增加：每 +1 点扩散 +1% 基础点数（负扩散不减少）
//   - 每发弹丸数量 = 波的数量：多波完全重叠、各自独立结算伤害；每圈音效只由第一波播一次，避免多波叠响
//   - 整圈爆炸都落在 10% 无伤区内的圈直接跳过（对任何目标都只能是 0 伤害，不空放特效 / 音效；1.1.16 起改为节点中心在无伤区内就整圈跳过）
//   - 子弹命中触发的 Projectile.ImpactEvent 命中链仍未接（保持 1.1.10 行为，只发 HarmfulOnContact.HitNotification）
// 1.1.12：多波不再完全重叠，改为依次错开发射：
//   - 第 i 道波延后 (i - 1) × 波间隔 发射；基准波间隔 MadmanWaveLaunchStagger = 0.3 秒（= 1.5 × 圈间隔 0.2 秒），
//     实际间隔 = 实际圈间隔 × (0.3 / 0.2)，和圈间隔一样吃 FireRate 缩放（攻速越快，后续波来得越快），下限跟随圈间隔下限
//   - 多道波仍从同一个开火点（origin）出发，各自独立存活 / 结算伤害 / 每圈播音效；延迟期间波冻结在起点（暂停也冻结）
// 1.1.13：修复 M.A.D.M.A.N. 10% 无伤区仍被击退：
//   - 根因：10% 无伤区只屏蔽了 PlayerHealth 的扣血；爆炸预制体自带 Kinematic Rigidbody2D + 实心 CircleCollider2D，
//     玩家 PlayerTransform 是 Dynamic Rigidbody2D + BoxCollider2D，爆炸碰撞圈扫到玩家时物理引擎会把玩家硬推开，与伤害无关
//   - 修复：MadmanExplosionDamage 在激活期间（OnEnable + FixedUpdate）按玩家当前位置套同一条伤害曲线，
//     玩家处于 0 伤害区时对该玩家碰撞体调用 Physics2D.IgnoreCollision 忽略这个爆炸的碰撞（无伤害、无击退、无碰撞回调）；
//     玩家位于有伤区时恢复碰撞（照常扣 1 心 + 原版物理击退）；只忽略和玩家的碰撞对，敌人不受影响
//   - 注：第一圈节点中心在 10% 外（基准 r=1.0 > 0.909），只是爆炸圈范围会扫进无伤区；无伤区按目标位置判定，不是节点不爆炸
//     （1.1.16 起改为无伤区内的节点不爆炸，见 1.1.16 说明）
// 1.1.14：M.A.D.M.A.N. 爆炸改为 Trigger 判定 + 显式玩家击退，去掉物理碰撞击退：
//   - MadmanExplosionPrefab 上所有 Collider2D.isTrigger = true，并移除克隆来的 TriggerOnHitEffects（不再因爆炸互相/撞人乱发 Projectile.ImpactEvent）
//   - 删掉 1.1.13 的 Physics2D.IgnoreCollision 同步（那是给实心碰撞体擦屁股的）；Trigger 本身不会推人，无伤区自然不会击退玩家
//   - 玩家在有伤区被炸时由 PlayerHurtByMadmanPatch 调用 TryKnockbackPlayer 给玩家动态 Rigidbody2D 赋一次径向击退速度
//     （常量 MadmanPlayerKnockbackSpeed，替代原版实心碰撞把玩家 Dynamic 刚体推开的效果；原版爆炸不带 Knockback 组件，本来也不推敌人）
// 1.1.15：爆炸狙击枪的爆炸也改成 Trigger 判定 + 显式玩家击退（与 M.A.D.M.A.N. 共用同一套框架）：
//   - ExplosionPrefab 模板同样：移除 HarmfulOnContact / TriggerOnHitEffects、所有 Collider2D.isTrigger = true，另挂 SniperExplosionDamage
//   - 抽出公共基类 ExplosionDamageBase（Trigger 命中、按目标结算伤害、玩家有伤时 TryKnockbackPlayer 显式径向击退，常量 ExplosionPlayerKnockbackSpeed）
//   - 爆炸狙击枪爆炸保持原有伤害管线：固定伤害 HPChange(-damage) + HitNotification；并按目标补发一次 Projectile.ImpactEvent
//     （原来靠 TriggerOnHitEffects 在实心碰撞时触发，Trigger 化后该组件不会再有回调，改为命中每个 Health 目标时显式发一次，保持词条联动不变）
//   - 玩家受击补丁统一改认基类 ExplosionDamageBase，两种爆炸都按原版规则扣 1 心并显式击退
// 1.1.16：M.A.D.M.A.N. 无伤区内的节点直接不爆炸：
//   - EmitRing 判据从「整圈爆炸最大触及范围都在无伤区内才跳过」改为「节点中心半径 radius ≤ 10% maxRadius 就整圈不引爆」；
//     r=0 起点和所有落在 10% 无伤区内的内圈自然被跳过，不再需要单独的 r0 特判 / 整圈范围跳过补丁；
//   - 无伤区外的爆炸范围仍可能扫进无伤区：爆炸特效照常播，但落在无伤区内的敌人 / 玩家仍按距离伤害曲线判 0 伤害、
//     不发受击事件、不击退（「0 伤害爆炸有特效无伤无击退」逻辑保留，靠 MadmanExplosionDamage / WouldHarmAt 生效）。
//   - 武器描述（中英文）同步补充「最大半径前 10% 无伤区内不会产生爆炸节点」。
// 1.1.17：修复新枪的枪身精灵不在 Gun.gunSprites 里（虚无符文附魔光效只上准星不上枪、SetVisible 也管不到）：
//   - 根因：BuildSniperModel / BuildMadmanModel 之前直接 Destroy 模型上的 Animator；原版 Gun.LoadGun 只遍历
//     gunAnimators（Animator 列表）再收集其子物体里的 SpriteRenderer，没有 Animator 时 gunSprites 为空；
//   - 修复：保留 Animator 组件本身，只把 runtimeAnimatorController 置空并禁用组件（动画不会再把贴图换回原版帧，
//     同时 Gun.LoadGun 能正常把枪身 SpriteRenderer 收进 gunSprites）。
// 1.1.18：修复爆炸狙击枪在结算 / 死亡页面左上角装备栏的图标被拉成方块糊成一块：
//   - 根因：原版 LoadoutInitializer.Start 把 gunSelection.icon 直接赋给左上角 gunIcon Image，没有设 preserveAspect；
//     原版枪图标都是 16×16 正方形看不出来，爆炸狙击枪贴图是 32×9 长条、M.A.D.M.A.N. 是 409×321，被压进正方形槽位拉伸成一团；
//   - 修复：抽出统一的 ApplyWeaponIconFit(Image, Sprite)：type=Simple + preserveAspect=true（保持宽高比 / 适应），
//     选枪菜单格子、战斗/结算 LoadoutInitializer.gunIcon、枪械进化选择界面 GunEvoUI.icon 三处全部走它；
//     两处原版 UI 用 Harmony 后置全局补丁（LoadoutIconFitPatch / GunEvoIconFitPatch）覆盖，以后新增武器不用再单独写适配。
// 1.1.19：爆炸狙击枪子弹贴图画布从 128×48 改为 128×128（占地 0.2×0.2，同原版 T_Circle），修复宽度只有 0.075 被尾迹盖住的问题。
// 1.1.20：找到真正的「倒三角」来源——克隆自左轮子弹根节点自带的 TrailRenderer 尾迹；
//   BuildSniperBullet 里用 DestroyImmediate 移除所有 TrailRenderer，子弹只显示纯风筝形贴图本身；
//   同时保留用户临时试看的 3 倍视觉缩放（BuildSniperBullet 里的 TrialBulletVisualScale，正式值应为 1f）。
// 1.1.21：按用户要求把爆炸狙击枪子弹从菱形改成三角形（尖头朝前，平底在尾）：
//   BuildTriangleBulletSprite() 复用原来的 128×128 画布、64 PPU 流程，半宽公式从风筝形两段斜线改成单段线性收尖；
//   仍保留用户临时试看的 3 倍视觉缩放（TrialBulletVisualScale）。
// 1.1.22：修复 1.1.21 三角形退化成一条横线的问题：
//   半宽公式 (W - 1 - x) / (W - 1) 是两个 int 相除，x > 0 时整数除法结果恒为 0，只有最左一列有高度；
//   把除数显式转成 float：((W - 1 - x) / (float)(W - 1))，恢复正常的等腰三角形。
// 1.1.23：按用户要求给三角形子弹恢复动态拖尾：
//   原版根节点 TrailRenderer 从子弹中心起、宽 0.1856，和三角形贴图错位，1.1.20 曾整个移除；
//   现在在 BuildSniperBullet 里重建为子物体 Trail：挂在三角形平底（尾部）后方、起宽 = 贴图实际宽度（随 3 倍试看缩放同步）、
//   沿用原版 time=0.1s / 奶油色 / Default-Line 材质 / View 对齐，拖尾长度仍 = 当前弹速 × 0.1s；sortingOrder=-1 垫在贴图后面。
// 1.1.24：修复重建的拖尾在游戏里看不见：
//   1) Trail 的 sortingOrder 之前写成 -1，被场景背景/地面层盖住；改回沿用原版尾迹的 sortingOrder（0）；
//   2) Trail 子物体层改回和子弹相同的 layer（Bullet）；
//   3) 顺手修复 3 倍试看缩放把 Sprite 子节点的 Z 也乘成 3 的问题，现在只缩放 X/Y、保持 Z=1。
// 1.1.25：用户确认三角形 + 动态拖尾效果后，移除临时 3 倍试看缩放，恢复正式大小（Sprite 子节点 scale 0.1 → 占地 0.2×0.2，
//   拖尾起宽随贴图实际宽度自动回到 0.2，从三角形平底开始拖出）。
// 1.1.26：配合 LMaxOptimizationsAndFixes 的子弹大小对数递减曲线，移除 M.A.D.M.A.N. 自己残留的 5 倍子弹大小上限
//   （只保留 0.05 下限；节点范围、波初始化和描述同步更新）。
// 实现方式：不落盘改游戏资产。标题界面加载后，在内存里克隆原版枪数据/模型/子弹/爆炸预制体，拼一把新枪，
    // 并往选枪菜单（GunMenu）末尾追加一个条目；进局时原版 Gun.LoadGun 会照常加载它。
    // 另外：原版 20 级会进「枪械进化」菜单（GunEvoMenuState.GenerateEvolutions 固定抽 3 个进化，空列表会越界），
    // 所以这里给新枪配了 3 个自己的进化（只改属性、gunData 为空 → 不会把枪换回原版枪），避免 20 级崩。
    [BepInPlugin(GUID, PluginName, Version)]
    public class WeaponsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.weapons";
        public const string PluginName = "LMax Weapons";
        public const string Version = "1.1.26";

        // ---------------- 枪身贴图（手绘 PNG 嵌入资源） ----------------
        const string SniperTextureResource = "LMaxWeapons.ExplosiveSniperRifle.png";   // .csproj 里 EmbeddedResource 的 LogicalName
        const float SniperPixelsPerUnit = 16f;             // 16 PPU：每像素 1/16 世界单位，和原版枪贴图（16×16 @16PPU）的单像素大小一致；32×9 → 2.0×0.5625 世界单位
        const byte GripMarkerR = 0x33, GripMarkerG = 0x33, GripMarkerB = 0x33;       // #333333 = 手握位置锚点像素
        const byte MuzzleMarkerR = 0x2D, MuzzleMarkerG = 0x2D, MuzzleMarkerB = 0x2D; // #2D2D2D = 枪口位置锚点像素

        // ---------------- M.A.D.M.A.N. 贴图（用户提供的 409×321 PNG 嵌入资源，不是像素画、没有锚点像素） ----------------
        const string MadmanTextureResource = "LMaxWeapons.MADMAN.png";   // .csproj 里 EmbeddedResource 的 LogicalName
        const float MadmanSpriteWorldWidth = 2.0f;                       // 战斗内贴图固定世界宽度（同爆炸狙击枪的 2.0 世界单位），高度按原图宽高比（409×321 → 2.0×1.57）

        // ---------------- M.A.D.M.A.N. 开火音效（用户提供的 WAV 嵌入资源） ----------------
        const string MadmanGunshotResource = "LMaxWeapons.MadmanGunshot.wav";   // .csproj 里 EmbeddedResource 的 LogicalName
        const string MadmanReloadResource = "LMaxWeapons.MadmanReload.wav";     // 换弹音效（Assets/MadmanReload.wav）的嵌入资源名

        // ---------------- 爆炸狙击枪数值（想调手感改这里就行） ----------------
        internal const int SniperUnlockCost = 5000;       // 解锁价格（点数，走原版 Unlockable 解锁流程，会真实扣点并持久化）
        internal const float SniperDamage = 40f;           // 基础单发伤害（弹速倍率在命中前还会乘上去）
        internal const float SniperShotCooldown = 0.5f;    // 射击间隔（秒）
        internal const int SniperMaxAmmo = 5;              // 弹匣容量：5 发
        internal const float SniperReloadDuration = 1.5f;  // 换弹时间（秒）
        internal const int SniperNumOfProjectiles = 1;     // 一次射 1 颗
        internal const float SniperSpread = 0f;            // 散布
        internal const float SniperKnockback = 4f;         // 击退
        internal const int SniperBounce = 0;               // 不反弹
        internal const int SniperPiercing = 2;             // 原生自带穿透 2
        internal const float SniperInaccuracy = 0f;        // 不精准度（0 = 指哪打哪）
        internal const float SniperSpeedFallback = 40f;    // 万一读不到十字弩数据时的兜底弹速（原版十字弩实际就是 40）

        // ---------------- M.A.D.M.A.N. 数值（想调手感改这里就行） ----------------
        internal const int MadmanUnlockCost = 5000;          // 解锁价格（点数，走原版 Unlockable 解锁流程）
        internal const float MadmanDamage = 50f;             // 基础伤害：最外圈爆炸伤害 = 基础伤害 × 200%，最大射程前 10% 无伤害，中间线性递增
        internal const float MadmanShotCooldown = 2.0f;      // 射击间隔（秒）：2 秒/发 = 射速 0.5 发/秒（弹匣只有 1 发所以主要是限制升级弹匣后的连发）
        internal const int MadmanMaxAmmo = 1;                // 弹匣容量：1 发
        internal const float MadmanReloadDuration = 5.0f;    // 换弹时间（秒）：比爆炸狙击枪/原版枪更长
        internal const float MadmanWaveSpeed = 5.0f;         // 基准波速（世界单位/秒），同时作为 gunData.projectileSpeed 底值；实际波速 = 该值 × 弹速倍率（ProjectileSpeed）
        internal const float MadmanExplosionInterval = 0.2f; // 基准圈间隔（秒）：实际圈间隔 = 该值 ÷ 攻速倍率（FireRate），下限见 MadmanMinExplosionInterval
        internal const float MadmanMinExplosionInterval = 0.05f; // 圈间隔下限（秒）：攻速再高也不会低于它，避免每帧整圈爆炸刷爆对象池
        internal const float MadmanWaveLaunchStagger = 0.3f; // 基准攻速下相邻两道波的发射延迟（秒）= 1.5 × 基准圈间隔 0.2 秒；实际延迟按圈间隔同比例吃 FireRate 缩放
        internal const float ExplosionPlayerKnockbackSpeed = 30f; // 玩家在有伤区被爆炸（M.A.D.M.A.N. / 爆炸狙击枪）命中时的径向击退初速度（世界单位/秒）；替代原版实心碰撞给玩家 Dynamic 刚体的推力，想调手感改这里
        internal const float MadmanSpreadNodeBonusPerPoint = 0.01f; // 扩散 → 节点数：每 +1 点扩散使基础节点数 +1%（负扩散不减少，仍以圆周覆盖点数为下限）
        internal const float MadmanMinProjectileSize = 0.05f;   // 子弹大小倍率下限（防止 0 倍缩放导致爆炸不可见 / 无碰撞）
        // 1.1.26：移除原版 5 倍子弹大小上限（子弹大小递减曲线位于 LMaxOptimizationsAndFixes，这里不再二次截断）
        // internal const float MadmanMaxProjectileSize = 5f;    // 旧上限，已废弃
        internal const float MadmanNoDamageRadiusFraction = 0.1f; // 最大半径前 10% 为无伤区：区内不产生爆炸节点，区外爆炸波及区内目标也判 0 伤害（从 10% 处开始 0% → 200% 线性）
        internal const float MadmanMinExplosionScale = 0.5f;   // 单个爆炸节点基础范围倍率 50%（内圈，还要再乘子弹大小倍率）
        internal const float MadmanMaxExplosionScale = 1f;     // 单个爆炸节点基础范围倍率 100%（最外圈，还要再乘子弹大小倍率）
        internal const float MadmanOuterDamageMultiplier = 2f; // 最外圈伤害倍率：200%
        internal const float MadmanRangeFallback = 9.1f;     // 弹速倍率 1 时的基准最大半径兜底（已按 2 × 火炮实际射程 ≈ 9.09 算好）
        internal const int ExplosionPoolSize = 80;           // 爆炸对象池初始数量（M.A.D.M.A.N. 波前同时活跃的爆炸较多，留足余量，池仍可自动扩容）

        // 本地化 key（运行时往 LocalizationSystem 的所有语言字典里塞文本，不动磁盘上的 csv）
        const string KeyName = "lmax_weapon_sniper_name";
        const string KeyDesc = "lmax_weapon_sniper_desc";
        const string KeyEvoSpeed = "lmax_weapon_sniper_evo_speed";
        const string KeyEvoDamage = "lmax_weapon_sniper_evo_damage";
        const string KeyEvoPierce = "lmax_weapon_sniper_evo_pierce";
        const string KeyMadmanName = "lmax_weapon_madman_name";
        const string KeyMadmanDesc = "lmax_weapon_madman_desc";
        const string KeyMadmanEvoDamage = "lmax_weapon_madman_evo_damage";
        const string KeyMadmanEvoReload = "lmax_weapon_madman_evo_reload";
        const string KeyMadmanEvoAmmo = "lmax_weapon_madman_evo_ammo";

        internal static GunData SniperGun;                       // 运行时拼出来的新枪（全进程唯一，跨标题场景复用）
        internal static GunData CrossbowGun;                     // 原版十字弩的数据（抄弹速用）
        internal static GunData RevolverGun;                     // 原版左轮的数据（克隆底子）
        internal static GunData GrenadeGun;                      // 原版榴弹发射器的数据（抄爆炸预制体/音效/震屏 + 克隆 M.A.D.M.A.N. 模型/图标）
        internal static GunData FlameCannonGun;                  // 原版火炮的数据（算 M.A.D.M.A.N. 射程用）
        internal static Sprite SniperIcon;                       // 新枪图标/枪身贴图（手绘 PNG 嵌入资源生成，32×9，pivot 在握持像素）
        internal static Vector2 SniperMuzzleOffset;              // 枪口像素相对握持像素的世界坐标偏移（未旋转的局部空间，Firepoint 用）
        internal static GunData MadmanGun;                       // 第二把新枪 M.A.D.M.A.N.（全进程唯一）
        internal static Sprite MadmanIcon;                       // M.A.D.M.A.N. 的枪身贴图/选枪图标（嵌入资源 Assets/MADMAN.png 生成，pivot 在图片正中间 = 手握位置）
        internal static float MadmanBaseRange = MadmanRangeFallback; // 弹速倍率 1 时的基准最大半径（= 原版火炮射程 × 2）
        internal static float MadmanBaseLifetime = MadmanRangeFallback / MadmanWaveSpeed; // 固定波存活时间（秒）= 基准射程 ÷ 基准波速；弹速提升只拉长最大半径，不改变它
        internal static float ExplosionRadius = 1f;              // 爆炸基础碰撞半径（从原版爆炸预制体的 CircleCollider2D 读出，实际范围还要乘节点缩放）
        internal static GameObject ExplosionPrefab;              // 克隆自原版榴弹爆炸的爆炸预制体（爆炸狙击枪用；1.1.15 起移除 HarmfulOnContact / TriggerOnHitEffects、碰撞体全改 Trigger，挂 SniperExplosionDamage 固定伤害）
        internal static GameObject MadmanExplosionPrefab;        // M.A.D.M.A.N. 专用爆炸模板（从 ExplosionPrefab 再克隆：去掉 SniperExplosionDamage、换挂 MadmanExplosionDamage 径向伤害组件，独立对象池）
        internal static ExplosionShake2D ExplosionShaker;        // 爆炸震屏（原版榴弹子弹上的组件，直接借用）
        internal static SoundEffectSO ExplosionSound;            // 爆炸音效（原版榴弹的 soundFX）
        internal static SoundEffectSO MadmanGunshotSFX;          // M.A.D.M.A.N. 开火音效（嵌入 WAV 生成的 AudioClip 包进 SoundEffectSO）
        internal static SoundEffectSO MadmanReloadSFX;           // M.A.D.M.A.N. 换弹音效（嵌入 WAV 生成，赋给 gun.reloadSFXOverride）
        static AudioSource madmanReloadSource;                   // 当前这次换弹正在播的换弹音效 AudioSource（ReloadState.Exit 时 Stop 用）
        static bool madmanReloadActive;                          // 当前是否正在 M.A.D.M.A.N. 的 ReloadState 里（Enter 前缀置 true，Exit 前缀清 false）
        static bool madmanReloadCompleted;                       // 本次换弹是否走到了 Ammo.Reload()（正常完成），用来区分正常完成和中途打断
        internal static bool Built;                              // 是否已经拼好整套资源
        static bool localizationPatched;                         // 本地化补丁是否已挂（只需一次）
        static FieldInfo shooterMuzzleFlashField;                // Shooter.muzzleFlashObject 私有字段缓存：拦截射击时手动亮枪口火光

        internal static WeaponsPlugin Instance;
        internal static ManualLogSource Log => Instance != null ? Instance.Logger : null;

        void Awake()
        {
            Instance = this;

            // Harmony 补丁：
            // 1) Gun.GetProjectileRecipe 后置：新枪的伤害 ×（当前弹速 / 基础弹速）
            // 2) Projectile.OnCollisionEnter2D 后置：新枪的子弹命中敌人后爆一次
            // 3) Gun.LoadGun 前置/后置：加载新枪模型时临时把隐藏模板激活，加载完再藏回去（保证克隆体拿到 Shooter 等组件）
            try
            {
                var harmony = new Harmony(GUID);
                var recipeMethod = AccessTools.Method(typeof(Gun), "GetProjectileRecipe");
                if (recipeMethod != null)
                    harmony.Patch(recipeMethod, postfix: new HarmonyMethod(typeof(GunSpeedDamagePatch), nameof(GunSpeedDamagePatch.Postfix)));
                else
                    Logger.LogError("[LMaxWeapons] 找不到 Gun.GetProjectileRecipe，弹速增伤补丁没打上");

                var hitMethod = AccessTools.Method(typeof(Projectile), "OnCollisionEnter2D", new[] { typeof(Collision2D) });
                if (hitMethod != null)
                    harmony.Patch(hitMethod, postfix: new HarmonyMethod(typeof(ProjectileExplodePatch), nameof(ProjectileExplodePatch.Postfix)));
                else
                    Logger.LogError("[LMaxWeapons] 找不到 Projectile.OnCollisionEnter2D，命中爆炸补丁没打上");

                var loadGunMethod = AccessTools.Method(typeof(Gun), "LoadGun");
                if (loadGunMethod != null)
                {
                    harmony.Patch(loadGunMethod,
                        prefix: new HarmonyMethod(typeof(GunLoadTemplatePatch), nameof(GunLoadTemplatePatch.Prefix)),
                        postfix: new HarmonyMethod(typeof(GunLoadTemplatePatch), nameof(GunLoadTemplatePatch.Postfix)));
                }
                else Logger.LogWarning("[LMaxWeapons] 找不到 Gun.LoadGun，新枪模型可能加载不出来");

                // 3) Shooter.Shoot 前置：M.A.D.M.A.N. 开火时不发射普通子弹，而是生成一圈从玩家向外扩散的爆炸波
                //    （手动调用 shooter.onShoot 保证原版扣弹药 / OnShoot 事件链照常走）
                var shooterMethod = AccessTools.Method(typeof(Shooter), "Shoot");
                if (shooterMethod != null)
                    harmony.Patch(shooterMethod, prefix: new HarmonyMethod(typeof(MadmanShooterPatch), nameof(MadmanShooterPatch.Prefix)));
                else
                    Logger.LogError("[LMaxWeapons] 找不到 Shooter.Shoot，M.A.D.M.A.N. 爆炸波补丁没打上");

                // 4) PlayerHealth.CheckCollision 前置：本模组的爆炸（M.A.D.M.A.N. 按曲线判 0 伤害区；爆炸狙击枪固定有伤）
                //    0 伤害跳过原版 HarmfulToPlayer 扣血；>0 伤害先显式径向击退，再放行原版扣血（1 心/次，带无敌帧与闪避）
                var playerCheckMethod = AccessTools.Method(typeof(PlayerHealth), "CheckCollision", new[] { typeof(GameObject) });
                if (playerCheckMethod != null)
                    harmony.Patch(playerCheckMethod, prefix: new HarmonyMethod(typeof(PlayerHurtByExplosionPatch), nameof(PlayerHurtByExplosionPatch.Prefix)));
                else
                    Logger.LogWarning("[LMaxWeapons] 找不到 PlayerHealth.CheckCollision，本模组爆炸对玩家的受击/击退判定没打上");

                // 5) ReloadState.Exit 前缀 + SoundEffectSO.Play 后置：M.A.D.M.A.N. 换弹音效（1.1.9）
                //    - Play 后置：抓住 MadmanReloadSFX 播放出来的 AudioSource（原版 ReloadState.Enter 调 reloadSFXOverride.Play()）
                //    - Exit 前缀：换弹完成切回 Idle/Shooting、开火打断、被禁用打断都会走 Exit，立刻停掉换弹音效
                var reloadExitMethod = AccessTools.Method(typeof(ReloadState), "Exit");
                if (reloadExitMethod != null)
                    harmony.Patch(reloadExitMethod, prefix: new HarmonyMethod(typeof(MadmanReloadSoundPatch), nameof(MadmanReloadSoundPatch.ExitPrefix)));
                else
                    Logger.LogWarning("[LMaxWeapons] 找不到 ReloadState.Exit，M.A.D.M.A.N. 换弹音效可能无法随换弹结束/打断停止");

                var sfxPlayMethod = AccessTools.Method(typeof(SoundEffectSO), "Play");
                if (sfxPlayMethod != null)
                    harmony.Patch(sfxPlayMethod, postfix: new HarmonyMethod(typeof(MadmanReloadSoundPatch), nameof(MadmanReloadSoundPatch.PlayPostfix)));
                else
                    Logger.LogWarning("[LMaxWeapons] 找不到 SoundEffectSO.Play，M.A.D.M.A.N. 换弹音效可能无法随换弹结束/打断停止");

                var reloadEnterMethod = AccessTools.Method(typeof(ReloadState), "Enter");
                if (reloadEnterMethod != null)
                    harmony.Patch(reloadEnterMethod, prefix: new HarmonyMethod(typeof(MadmanReloadSoundPatch), nameof(MadmanReloadSoundPatch.EnterPrefix)));
                else
                    Logger.LogWarning("[LMaxWeapons] 找不到 ReloadState.Enter，M.A.D.M.A.N. 换弹音效音量配置可能和原版不一致");

                // 6) Ammo.Reload 后置（1.1.10）：正常换弹完成时 ReloadCR 会先调 ammo.Reload() 再切状态走 ReloadState.Exit，
                //    这里打上「本次换弹正常完成」标记，Exit 时就不截断音效，让它自然播完整段；没有这个标记的 Exit 视为中途打断
                var ammoReloadMethod = AccessTools.Method(typeof(Ammo), "Reload");
                if (ammoReloadMethod != null)
                    harmony.Patch(ammoReloadMethod, postfix: new HarmonyMethod(typeof(MadmanReloadSoundPatch), nameof(MadmanReloadSoundPatch.AmmoReloadPostfix)));
                else
                    Logger.LogWarning("[LMaxWeapons] 找不到 Ammo.Reload，M.A.D.M.A.N. 换弹音效可能无法区分正常完成和中途打断");

                // 7) 原版 UI 的武器图标自适应：结算 / 死亡页左上角装备栏（LoadoutInitializer.gunIcon）与枪械进化选择（GunEvoUI.icon）
                //    都直接赋 gun/evolution 的 icon 且没开 preserveAspect；非正方形贴图会被压成方块，这里统一套 ApplyWeaponIconFit
                var loadoutInitMethod = AccessTools.Method(typeof(LoadoutInitializer), "Start");
                if (loadoutInitMethod != null)
                    harmony.Patch(loadoutInitMethod, postfix: new HarmonyMethod(typeof(LoadoutIconFitPatch), nameof(LoadoutIconFitPatch.Postfix)));
                else Logger.LogWarning("[LMaxWeapons] 找不到 LoadoutInitializer.Start，结算页左上角武器图标可能被拉伸");

                var gunEvoSetMethod = AccessTools.Method(typeof(GunEvoUI), "SetProperties");
                if (gunEvoSetMethod != null)
                    harmony.Patch(gunEvoSetMethod, postfix: new HarmonyMethod(typeof(GunEvoIconFitPatch), nameof(GunEvoIconFitPatch.Postfix)));
                else Logger.LogWarning("[LMaxWeapons] 找不到 GunEvoUI.SetProperties，枪械进化选择界面的武器图标可能被拉伸");

                // 切换语言时原版会重建本地化字典，挂个后置补丁把自定义文本补种回去
                if (!localizationPatched)
                {
                    var locMethod = AccessTools.Method(typeof(LocalizationSystem), "UpdateDictionaries");
                    if (locMethod != null)
                    {
                        harmony.Patch(locMethod, postfix: new HarmonyMethod(typeof(LocalizationSeedPatch), nameof(LocalizationSeedPatch.Postfix)));
                        localizationPatched = true;
                    }
                    else Logger.LogWarning("[LMaxWeapons] 找不到 LocalizationSystem.UpdateDictionaries，切语言后自定义文本可能丢失");
                }
            }
            catch (Exception e)
            {
                Logger.LogError("[LMaxWeapons] Harmony 打补丁失败: " + e);
            }

            // 常驻监听器：场景加载后往选枪菜单里塞条目 / 注册爆炸对象池
            var go = new GameObject("LMaxWeapons");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<WeaponInstaller>();
            Logger.LogMessage("[LMaxWeapons] Awake — 爆炸狙击枪 + M.A.D.M.A.N. armed");
        }

        // 通用：把任意装武器图标的 UI Image 设为「保持宽高比 / 适应」显示。
        // 原版枪图标是 16×16 正方形，所有图标槽也都是正方形，所以原版直接拉伸没问题；
        // 本模组的爆炸狙击枪是 32×9 长条、M.A.D.M.A.N. 是 409×321 横图，不设 preserveAspect 会被压扁成糊块。
        // 以后新增武器仍然沿用同一套入口（选枪菜单 InjectOneWeapon + LoadoutInitializer.gunIcon / GunEvoUI.icon 全局补丁），
        // 只要武器图标走这里的 ApplyWeaponIconFit，就不用再一处一处单独改。
        internal static void ApplyWeaponIconFit(Image image, Sprite icon = null)
        {
            if (image == null) return;
            if (icon != null) image.sprite = icon;
            image.type = Image.Type.Simple;   // Simple 模式才由 preserveAspect 控制等比缩放适应
            image.preserveAspect = true;      // 在图标槽内等比缩放居中，不拉伸变形
        }

        // ====================================================================================
        // 一、组装新枪（只在第一次进标题界面时跑一次；资源都放 DontDestroyOnLoad 物体上跨场景保留）
        // ====================================================================================
        internal static void EnsureBuilt()
        {
            if (Built) return;
            try
            {
                GunData revolver = null, crossbow = null, grenade = null, flame = null;
                foreach (var g in Resources.FindObjectsOfTypeAll<GunData>())
                {
                    if (g == null) continue;
                    if (g.name == "RevolverData") revolver = g;
                    else if (g.name == "CrossbowData") crossbow = g;
                    else if (g.name == "GrenadeLauncherData") grenade = g;
                    else if (g.name == "FlameCannon") flame = g;
                }
                if (revolver == null || crossbow == null || grenade == null)
                {
                    Log?.LogWarning("[LMaxWeapons] 标题界面没找齐原版枪数据（RevolverData/CrossbowData/GrenadeLauncherData），下次场景加载再试");
                    return;
                }

                RevolverGun = revolver;
                CrossbowGun = crossbow;
                GrenadeGun = grenade;
                FlameCannonGun = flame;

                // 1) 运行时贴图：嵌入资源里的手绘狙击枪身 PNG（32×9）+ M.A.D.M.A.N. 贴图（409×321）+ 代码生成的三角形子弹
                // （狙击枪贴图加载时会顺带算出握持 pivot 和枪口偏移 SniperMuzzleOffset；M.A.D.M.A.N. 贴图 pivot 固定在图片正中间）
                SniperIcon = LoadSniperSpriteFromResource();
                MadmanIcon = LoadMadmanSpriteFromResource();
                Sprite bulletSprite = BuildTriangleBulletSprite();

                // 2) 从榴弹发射器的子弹上拿到原版爆炸三件套（爆炸预制体 / 震屏 / 音效）
                var grenadeEP = grenade.bullet != null ? grenade.bullet.GetComponent<ExplosiveProjectile>() : null;
                if (grenadeEP != null)
                {
                    var epType = typeof(ExplosiveProjectile);
                    var expField = epType.GetField("explosionPrefab", BindingFlags.Instance | BindingFlags.NonPublic);
                    var shakeField = epType.GetField("cameraShaker", BindingFlags.Instance | BindingFlags.NonPublic);
                    var sndField = epType.GetField("soundFX", BindingFlags.Instance | BindingFlags.NonPublic);
                    var expSrc = expField != null ? expField.GetValue(grenadeEP) as GameObject : null;
                    ExplosionShaker = shakeField != null ? shakeField.GetValue(grenadeEP) as ExplosionShake2D : null;
                    ExplosionSound = sndField != null ? sndField.GetValue(grenadeEP) as SoundEffectSO : null;
                    if (expSrc != null)
                    {
                        // 克隆一份爆炸预制体并改名——ObjectPooler 是按名字当 tag 的，不能和原版榴弹的爆炸撞名
                        // 注意这只是模板：立刻 SetActive(false) 藏起来，避免模板本身留在场景原点显示/生效；
                        // 对象池会用 Instantiate 克隆出自己的池对象，命中时再激活池对象。
                        ExplosionPrefab = UnityEngine.Object.Instantiate(expSrc);
                        ExplosionPrefab.name = "PF_ExplosiveSniperExplosion";
                        ExplosionPrefab.SetActive(false);
                        UnityEngine.Object.DontDestroyOnLoad(ExplosionPrefab);

                        // 1.1.15：爆炸狙击枪 / M.A.D.M.A.N. 的爆炸模板统一 Trigger 化（见 MakeTriggerExplosionTemplate）：
                        //   - 移除原版 HarmfulOnContact（Unity 对 enabled=false 的组件仍会派发物理回调，禁用挡不住它的固定伤害）
                        //   - 移除 TriggerOnHitEffects（只监听 OnCollisionEnter2D，Trigger 化后不会触发；命中事件改由伤害组件按目标显式补发）
                        //   - 所有 Collider2D.isTrigger = true：不参与物理 solver、不推任何刚体、爆炸之间不会互相触发碰撞回调
                        // 爆炸狙击枪模板挂固定伤害组件 SniperExplosionDamage（伤害值每次从对象池取出激活前 Configure）。
                        MakeTriggerExplosionTemplate(ExplosionPrefab);
                        ExplosionPrefab.AddComponent<SniperExplosionDamage>();

                        // M.A.D.M.A.N. 专用模板：从爆炸狙击枪模板再克隆，去掉 SniperExplosionDamage，
                        // 换挂 MadmanExplosionDamage（按目标距 origin 的真实距离套曲线）；独立对象池 tag，两者互不共用池对象。
                        MadmanExplosionPrefab = UnityEngine.Object.Instantiate(ExplosionPrefab);
                        MadmanExplosionPrefab.name = "PF_MadmanExplosion";
                        MadmanExplosionPrefab.SetActive(false);
                        var sniperComp = MadmanExplosionPrefab.GetComponent<SniperExplosionDamage>();
                        if (sniperComp != null) UnityEngine.Object.DestroyImmediate(sniperComp);
                        // 保留原版爆炸的 HarmfulToPlayer tag：有伤害的爆炸仍要能按原版规则炸伤玩家；
                        // 玩家受击与击退判定放在 PlayerHurtByExplosionPatch（统一认基类 ExplosionDamageBase）。
                        MadmanExplosionPrefab.AddComponent<MadmanExplosionDamage>();
                        UnityEngine.Object.DontDestroyOnLoad(MadmanExplosionPrefab);
                    }
                }
                if (ExplosionPrefab == null)
                    Log?.LogWarning("[LMaxWeapons] 没拿到原版榴弹的爆炸预制体，命中爆炸会没有视觉效果");

                // 2.5) 读原版爆炸碰撞半径（CircleCollider2D.radius，原版榴弹爆炸是 1.0）和原版火炮实际射程：
                //      M.A.D.M.A.N. 波前点位数量用 ExplosionRadius（乘以节点缩放）算；
                //      弹速倍率 1 时的基准最大半径 = 火炮射程 × 2，固定波存活时间 = 基准最大半径 ÷ 基准波速。
                ExplosionRadius = 1f;
                if (ExplosionPrefab != null)
                {
                    var expCol = ExplosionPrefab.GetComponentInChildren<CircleCollider2D>(true);
                    if (expCol != null && expCol.radius > 0f)
                    {
                        ExplosionRadius = expCol.radius;
                    }
                }
                float flameRange = ComputeFlameCannonRange(flame);
                if (flameRange > 0f)
                {
                    MadmanBaseRange = flameRange * 2f;
                    Log?.LogMessage("[LMaxWeapons] 原版火炮射程=" + flameRange.ToString("F4") + " → M.A.D.M.A.N. 基准最大半径(弹速倍率1)=" + MadmanBaseRange.ToString("F4")
                        + "，爆炸基础碰撞半径=" + ExplosionRadius.ToString("F2"));
                }
                else
                {
                    MadmanBaseRange = MadmanRangeFallback;
                    Log?.LogWarning("[LMaxWeapons] 没算出原版火炮射程（缺少 FlameCannon 数据），M.A.D.M.A.N. 基准最大半径退回兜底值 " + MadmanRangeFallback);
                }
                MadmanBaseLifetime = MadmanBaseRange / MadmanWaveSpeed;
                Log?.LogMessage("[LMaxWeapons] M.A.D.M.A.N. 固定波存活时间=" + MadmanBaseLifetime.ToString("F4") + " 秒（基准波速=" + MadmanWaveSpeed.ToString("F2")
                    + "；弹速只拉长最大半径）");

                // 3) 克隆左轮模型 → 换掉动画器/贴图/开火点，做成狙击枪模型
                GameObject model = BuildSniperModel(revolver.model);

                // 4) 克隆左轮子弹 → 换子弹贴图（尖头朝前的三角形）+ 挂标记组件（命中爆炸补丁靠它认人）
                GameObject bullet = BuildSniperBullet(revolver.bullet, bulletSprite);

                // 5) 本地化文本（两把枪的枪名 / 描述 / 进化名）
                RegisterLocalization();

                // 6) 爆炸狙击枪的 3 个进化（20 级枪械进化菜单用；只加属性，不换枪）
                var sniperEvos = new List<GunEvolution>
                {
                    MakeEvolution(KeyEvoSpeed, "LMaxSniperEvo_Speed", SniperIcon,
                        new StatChange { type = StatType.ProjectileSpeed, isFlatMod = false, value = 0.5f }),   // 弹速 +50%（顺带按特性抬伤害）
                    MakeEvolution(KeyEvoDamage, "LMaxSniperEvo_Damage", SniperIcon,
                        new StatChange { type = StatType.BulletDamage, isFlatMod = false, value = 0.5f }),      // 伤害 +50%
                    MakeEvolution(KeyEvoPierce, "LMaxSniperEvo_Pierce", SniperIcon,
                        new StatChange { type = StatType.Piercing, isFlatMod = true, flatValue = 2 }),          // 穿透 +2
                };

                // 7) 克隆左轮 GunData 当底子，把所有字段改成爆炸狙击枪的
                var gun = UnityEngine.Object.Instantiate(revolver);
                gun.name = "ExplosiveSniperRifleData";
                gun.nameStringID = new LocalizedString { key = KeyName };
                gun.descriptionStringID = new LocalizedString { key = KeyDesc };
                gun.icon = SniperIcon;
                gun.model = model;
                gun.bullet = bullet;
                gun.damage = SniperDamage;
                gun.shotCooldown = SniperShotCooldown;
                gun.maxAmmo = SniperMaxAmmo;
                gun.reloadDuration = SniperReloadDuration;
                gun.numOfProjectiles = SniperNumOfProjectiles;
                gun.spread = SniperSpread;
                gun.knockback = SniperKnockback;
                gun.projectileSpeed = crossbow.projectileSpeed > 0f ? crossbow.projectileSpeed : SniperSpeedFallback;   // 弹速 = 原版十字弩
                gun.bounce = SniperBounce;
                gun.piercing = SniperPiercing;
                gun.inaccuracy = SniperInaccuracy;
                gun.isSummonGun = false;
                gun.disableManualReload = false;
                gun.gunshotSFX = crossbow.gunshotSFX != null ? crossbow.gunshotSFX : revolver.gunshotSFX;   // 枪声借用十字弩的
                gun.reloadSFXOverride = null;
                gun.gunEvolutions = sniperEvos;

                SniperGun = gun;
                Log?.LogMessage("[LMaxWeapons] 爆炸狙击枪组装完成：damage=" + gun.damage + " speed=" + gun.projectileSpeed + " ammo=" + gun.maxAmmo + " pierce=" + gun.piercing);

                // 8) 组装第二把武器 M.A.D.M.A.N.
                BuildMadmanGun(grenade);

                Built = true;
                Log?.LogMessage("[LMaxWeapons] M.A.D.M.A.N. 组装完成：damage=" + MadmanGun.damage + " ammo=" + MadmanGun.maxAmmo
                    + " reload=" + MadmanGun.reloadDuration + " baseWaveSpeed=" + MadmanWaveSpeed + " baseInterval=" + MadmanExplosionInterval
                    + " baseLifetime=" + MadmanBaseLifetime.ToString("F3") + " baseRange=" + MadmanBaseRange.ToString("F3"));
            }
            catch (Exception e)
            {
                Log?.LogError("[LMaxWeapons] 组装新武器失败: " + e);
            }
        }

        // 计算原版火炮（FlameCannon）子弹的实际飞行距离：
        //   弹速 = GunData.projectileSpeed（原版 15）
        //   存活时间 = 子弹预制体上 TimeToLive.lifetime（原版 0.8 秒）
        //   减速 = MoveComponent2D.drag（MoveSystem2D 每物理帧按 v *= exp(-drag * dt) 衰减；原版 3.0）
        // 有阻力时总路程 = v0 / drag × (1 - e^(-drag × t))（原版 ≈ 4.546 世界单位），而不是简单的 v0×t。
        // 读不到就返回 0，由调用方退回 MadmanRangeFallback。
        static float ComputeFlameCannonRange(GunData flame)
        {
            try
            {
                if (flame == null || flame.bullet == null) return 0f;
                float speed = flame.projectileSpeed;
                var ttl = flame.bullet.GetComponent<TimeToLive>();
                float lifetime = 0f;
                if (ttl != null)
                {
                    var lifetimeField = FindField(typeof(TimeToLive), "lifetime");
                    if (lifetimeField != null) lifetime = (float)lifetimeField.GetValue(ttl);
                }
                float drag = 0f;
                var move = flame.bullet.GetComponent<MoveComponent2D>();
                if (move != null) drag = move.drag;
                if (speed <= 0f || lifetime <= 0f) return 0f;
                if (drag > 0.0001f)
                    return speed / drag * (1f - Mathf.Exp(-drag * lifetime));
                return speed * lifetime;
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 计算原版火炮射程失败: " + e);
                return 0f;
            }
        }

        // 组装 M.A.D.M.A.N.：克隆榴弹发射器 GunData 当底子，模型基于原版榴弹发射器（保留 Shooter / 枪口火光，枪身贴图换成 MadmanIcon），
        // 子弹用一个空壳占位对象（Gun.LoadGun 会按 bullet.name 注册对象池，不能为 null；实际开火被 Shooter 补丁拦截，不会生成这颗子弹）。
        static void BuildMadmanGun(GunData grenade)
        {
            // 兜底：万一嵌入贴图没加载成功（正常不会发生），退回原版榴弹发射器图标（必须在建模型之前，模型里要用 MadmanIcon）
            if (MadmanIcon == null) MadmanIcon = grenade.icon != null ? grenade.icon : SniperIcon;

            // 枪模型模板：克隆原版榴弹发射器并换上 MadmanIcon 贴图（隐藏模板，Gun.LoadGun 时由 GunLoadTemplatePatch 临时激活）
            GameObject madmanModel = BuildMadmanModel(grenade.model);

            // 占位子弹：只为满足 Gun.LoadGun 里 ObjectPooler.AddObject(gunData.bulletOPTag, gunData.bullet, 5000)；
            // 用空 GameObject 比克隆一颗带脚本/拖尾的子弹更轻，池里 5000 个空对象只是占位。
            var dummyBullet = new GameObject("PF_MADMANProjectile");
            UnityEngine.Object.DontDestroyOnLoad(dummyBullet);
            dummyBullet.SetActive(false);

            // 3 个进化（20 级枪械进化菜单固定抽 3 个；只改属性，gunData 留空不换枪）
            var madmanEvos = new List<GunEvolution>
            {
                MakeEvolution(KeyMadmanEvoDamage, "LMaxMadmanEvo_Damage", MadmanIcon,
                    new StatChange { type = StatType.BulletDamage, isFlatMod = false, value = 0.5f }),   // 伤害 +50%
                MakeEvolution(KeyMadmanEvoReload, "LMaxMadmanEvo_Reload", MadmanIcon,
                    new StatChange { type = StatType.ReloadRate, isFlatMod = false, value = 0.5f }),      // 装填速度 +50%（换弹时间 ÷ 1.5）
                MakeEvolution(KeyMadmanEvoAmmo, "LMaxMadmanEvo_Ammo", MadmanIcon,
                    new StatChange { type = StatType.MaxAmmo, isFlatMod = true, flatValue = 1 }),         // 弹匣 +1
            };

            // 克隆榴弹发射器 GunData 当底子，改成 M.A.D.M.A.N. 的字段
            var gun = UnityEngine.Object.Instantiate(grenade);
            gun.name = "MADMANGunData";
            gun.nameStringID = new LocalizedString { key = KeyMadmanName };
            gun.descriptionStringID = new LocalizedString { key = KeyMadmanDesc };
            gun.icon = MadmanIcon;
            gun.model = madmanModel;
            gun.bullet = dummyBullet;
            gun.damage = MadmanDamage;
            gun.shotCooldown = MadmanShotCooldown;
            gun.maxAmmo = MadmanMaxAmmo;
            gun.reloadDuration = MadmanReloadDuration;
            gun.numOfProjectiles = 1;
            gun.spread = 0f;
            gun.knockback = 0f;
            gun.projectileSpeed = MadmanWaveSpeed;   // 基准波速；Gun.GetProjectileRecipe 会按 stats[ProjectileSpeed].Modify(该值) 生成这发的实际波速
            gun.bounce = 0;
            gun.piercing = 0;
            gun.inaccuracy = 0f;
            gun.isSummonGun = false;
            gun.disableManualReload = false;
            // 开火音效（左键按下时 Gun.Update 播放的 gunData.gunshotSFX）：1.1.8 起换成嵌入 WAV 生成的自定义音效；
            // 万一加载失败（返回 null）就退回原版榴弹发射器枪声
            MadmanGunshotSFX = LoadMadmanGunshotSFX(grenade.gunshotSFX);
            gun.gunshotSFX = MadmanGunshotSFX != null ? MadmanGunshotSFX : grenade.gunshotSFX;
            // 换弹音效（换弹期间持续播放的嵌入 WAV）：赋给 reloadSFXOverride 后 ReloadState.Enter 会播放它；
            // 音量 / pitch 进换弹前由 MadmanReloadSoundPatch.EnterPrefix 从玩家原版 reloadStartSFX 同步；
            // 播放出来的 AudioSource 由 MadmanReloadSoundPatch.PlayPostfix 抓住，ReloadState.Exit 前缀里停掉
            MadmanReloadSFX = LoadMadmanReloadSFX(grenade.gunshotSFX);
            gun.reloadSFXOverride = MadmanReloadSFX;   // 加载失败时为 null → 退回原版 reloadStartSFX
            gun.gunEvolutions = madmanEvos;

            MadmanGun = gun;
        }

        // 从当前程序集的嵌入资源里读出完整字节；资源不存在时返回 null
        static byte[] ReadEmbeddedResourceBytes(string resourceName)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream(resourceName))
            {
                if (stream == null) return null;
                var bytes = new byte[stream.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read <= 0) break;
                    offset += read;
                }
                return bytes;
            }
        }

        // 从嵌入资源读取 M.A.D.M.A.N. 的武器贴图（Assets/MADMAN.png，409×321 普通图片，不是像素画）并生成 Sprite：
        // - Bilinear 采样（普通截图/梗图放大缩小不发硬）
        // - pivot 固定在图片正中间 (0.5, 0.5)：用户指定手握位置 = 图片最中间
        // - 世界显示宽度固定 MadmanSpriteWorldWidth（2.0，同爆炸狙击枪），高度按原图宽高比；PPU = 宽像素 / 目标世界宽度
        static Sprite LoadMadmanSpriteFromResource()
        {
            byte[] bytes = ReadEmbeddedResourceBytes(MadmanTextureResource);
            if (bytes == null)
            {
                Log?.LogError("[LMaxWeapons] 找不到嵌入贴图资源 " + MadmanTextureResource + "，M.A.D.M.A.N. 枪身贴图无法加载");
                return null;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            tex.name = "T_MADMAN";
            if (!tex.LoadImage(bytes, false))
            {
                Log?.LogError("[LMaxWeapons] 嵌入贴图 " + MadmanTextureResource + " 不是有效 PNG");
                UnityEngine.Object.Destroy(tex);
                return null;
            }
            tex.filterMode = FilterMode.Bilinear;   // 普通截图/梗图：双线性采样
            tex.wrapMode = TextureWrapMode.Clamp;

            int w = tex.width, h = tex.height;
            float ppu = Mathf.Max(1f, w) / Mathf.Max(0.01f, MadmanSpriteWorldWidth);   // 世界宽度固定 2.0，高度按宽高比
            var spr = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), ppu);   // pivot 正中间 = 手握位置
            spr.name = "T_MADMAN";
            Log?.LogMessage("[LMaxWeapons] M.A.D.M.A.N. 枪贴图加载完成：" + w + "x" + h
                + " PPU=" + ppu.ToString("F2")
                + " 世界尺寸=" + (w / ppu).ToString("F2") + "x" + (h / ppu).ToString("F1")
                + " 握持点=正中间(0.5,0.5)");
            return spr;
        }

        // 从嵌入 WAV 生成 SoundEffectSO（开火 / 换弹音效通用流程）：
        // - 读取嵌入资源 → LoadWavClipFromBytes 解析成 AudioClip
        // - SoundEffectSO 优先通过 Instantiate 克隆模板：音量（volume）、音高随机范围（pitch/semitones）、
        //   播放顺序（playOrder）等配置沿用模板，只把 clips 换成新 AudioClip、名字改成唯一名（避免和原版音效共用限流计数）
        // - 模板为 null 时退回默认 volume=(0.5, 0.5)、pitch=(1, 1)
        // 加载失败返回 null，由调用方退回原版音效。
        static SoundEffectSO LoadWavSoundEffect(string resourceName, string clipName, string sfxName, SoundEffectSO template, string label)
        {
            try
            {
                byte[] bytes = ReadEmbeddedResourceBytes(resourceName);
                if (bytes == null)
                {
                    Log?.LogError("[LMaxWeapons] 找不到嵌入音效资源 " + resourceName + "，" + label + "无法加载");
                    return null;
                }
                AudioClip clip = LoadWavClipFromBytes(clipName, bytes);
                if (clip == null)
                {
                    Log?.LogError("[LMaxWeapons] 嵌入音效 " + resourceName + " 解析失败（不是受支持的 PCM/float WAV）");
                    return null;
                }

                SoundEffectSO sfx;
                if (template != null)
                {
                    sfx = UnityEngine.Object.Instantiate(template);   // 复制音量 / pitch / semitones / playOrder 等模板配置
                }
                else
                {
                    sfx = ScriptableObject.CreateInstance<SoundEffectSO>();
                    sfx.volume = new Vector2(0.5f, 0.5f);
                    sfx.pitch = new Vector2(1f, 1f);
                }
                sfx.name = sfxName;
                sfx.clips = new[] { clip };
                Log?.LogMessage("[LMaxWeapons] " + label + "加载完成：" + clip.name + " " + clip.frequency + "Hz "
                    + clip.channels + "ch 时长=" + clip.length.ToString("F2") + "s volume=" + sfx.volume + " pitch=" + sfx.pitch);
                return sfx;
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 加载" + label + "失败: " + e);
                return null;
            }
        }

        // M.A.D.M.A.N. 开火音效：Assets/MadmanGunshot.wav，SoundEffectSO 配置沿用原版榴弹发射器枪声模板
        static SoundEffectSO LoadMadmanGunshotSFX(SoundEffectSO template)
        {
            return LoadWavSoundEffect(MadmanGunshotResource, "LMaxMadmanGunshot", "LMaxMadmanGunshot", template, "M.A.D.M.A.N. 开火音效");
        }

        // M.A.D.M.A.N. 换弹音效：Assets/MadmanReload.wav，模板配置先用原版枪声兜底，
        // 真正进入换弹前 OnMadmanReloadStateEnter 会再从玩家原版 reloadStartSFX 同步一次 volume / pitch
        static SoundEffectSO LoadMadmanReloadSFX(SoundEffectSO template)
        {
            return LoadWavSoundEffect(MadmanReloadResource, "LMaxMadmanReload", "LMaxMadmanReload", template, "M.A.D.M.A.N. 换弹音效");
        }

        // ReloadState.Enter 前缀调用：
        // - 当前枪是 M.A.D.M.A.N. 时才处理：标记「换弹中 / 尚未正常完成」
        // - 上一次换弹正常完成后可能还在收尾的音效（换弹提速后 clip 比换弹时间长）先停掉，避免和新一次换弹叠音
        // - 把 MadmanReloadSFX 的音量 / 音高配置同步成玩家原版 reloadStartSFX 的配置，
        //   保证换弹音效的音量和原版换弹开始声一致（原版 ReloadState.Enter 紧接着就会调 reloadSFXOverride.Play() 播放它）
        internal static void OnMadmanReloadStateEnter()
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null || pc.gun == null || MadmanGun == null || !ReferenceEquals(pc.gun.gunData, MadmanGun)) return;
                madmanReloadActive = true;
                madmanReloadCompleted = false;
                StopMadmanReloadSound();   // 清掉上一次残留的换弹音效
                if (MadmanReloadSFX != null && pc.reloadStartSFX != null)
                {
                    MadmanReloadSFX.volume = pc.reloadStartSFX.volume;
                    MadmanReloadSFX.pitch = pc.reloadStartSFX.pitch;
                    MadmanReloadSFX.useSemitones = pc.reloadStartSFX.useSemitones;
                    MadmanReloadSFX.semitones = pc.reloadStartSFX.semitones;
                }
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 进入 M.A.D.M.A.N. 换弹状态处理失败: " + e);
            }
        }

        // Ammo.Reload 后置调用：正常换弹完成时 ReloadCR 会先执行 ammo.Reload()，此时给本次换弹打上「正常完成」标记；
        // 中途被打断（开火 / 禁用）不会走 ammo.Reload()，标记保持 false
        internal static void OnAmmoReloaded()
        {
            if (madmanReloadActive) madmanReloadCompleted = true;
        }

        // SoundEffectSO.Play 后置调用：记下 MadmanReloadSFX 这次播放出来的 AudioSource，供 ReloadState.Exit 判断是否要 Stop。
        // 如果上一次换弹的音效源还没清掉，先停掉并销毁，避免叠音。
        internal static void SetMadmanReloadSource(AudioSource source)
        {
            if (source == null) return;
            if (madmanReloadSource != null && !ReferenceEquals(madmanReloadSource, source))
            {
                madmanReloadSource.Stop();
                UnityEngine.Object.Destroy(madmanReloadSource.gameObject);
            }
            madmanReloadSource = source;
        }

        // ReloadState.Exit 前缀调用：区分「正常换弹完成」和「中途被打断」：
        // - 正常完成（Exit 前已经过 Ammo.Reload 打过标记）：不打断音效，让它把整段 AudioClip 自然播完
        //   （SoundEffectSO.Play 自己会按 clip.length / pitch 定时销毁它建的临时 AudioSource；这里保留引用，下次换弹进入时再清）
        // - 中途被打断（开火 / 被禁用打断，没走到 Ammo.Reload）：立即停掉换弹音效并销毁那个 "Sound" AudioSource 物体
        internal static void OnMadmanReloadStateExit()
        {
            try
            {
                if (!madmanReloadActive) return;
                bool completedNormally = madmanReloadCompleted;
                madmanReloadActive = false;
                madmanReloadCompleted = false;
                if (!completedNormally) StopMadmanReloadSound();
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 离开 M.A.D.M.A.N. 换弹状态处理失败: " + e);
            }
        }

        // 立即停掉当前换弹音效并销毁它的临时 AudioSource 物体（SoundEffectSO.Play 建的 "Sound" 物体）
        internal static void StopMadmanReloadSound()
        {
            if (madmanReloadSource != null)
            {
                madmanReloadSource.Stop();
                UnityEngine.Object.Destroy(madmanReloadSource.gameObject);
            }
            madmanReloadSource = null;
        }

        // 解析 WAV 字节（RIFF/WAVE）生成 AudioClip（同步纯数据解析，不依赖 UnityWebRequest / 磁盘文件）：
        // - 支持 PCM 8/16/24/32 bit 与 IEEE float 32 bit；WAVE_FORMAT_EXTENSIBLE 取子格式前 2 字节再判断
        // - 按 fmt 块的声道数 / 采样率转换成交错 float 数组交给 AudioClip.Create + SetData
        // 解析失败返回 null。
        static AudioClip LoadWavClipFromBytes(string clipName, byte[] bytes)
        {
            if (bytes == null || bytes.Length < 44) return null;
            if (bytes[0] != 'R' || bytes[1] != 'I' || bytes[2] != 'F' || bytes[3] != 'F'
                || bytes[8] != 'W' || bytes[9] != 'A' || bytes[10] != 'V' || bytes[11] != 'E') return null;

            int formatTag = 0, channels = 0, sampleRate = 0, bitsPerSample = 0;
            int dataOffset = -1, dataLength = 0;
            int pos = 12;
            while (pos + 8 <= bytes.Length)
            {
                string chunkId = Encoding.ASCII.GetString(bytes, pos, 4);
                int chunkSize = BitConverter.ToInt32(bytes, pos + 4);
                int body = pos + 8;
                if (chunkSize < 0 || body > bytes.Length) break;
                if (chunkId == "fmt " && chunkSize >= 16 && body + 16 <= bytes.Length)
                {
                    formatTag = BitConverter.ToInt16(bytes, body);
                    channels = BitConverter.ToInt16(bytes, body + 2);
                    sampleRate = BitConverter.ToInt32(bytes, body + 4);
                    bitsPerSample = BitConverter.ToInt16(bytes, body + 14);
                    // WAVE_FORMAT_EXTENSIBLE (0xFFFE)：真实格式在 SubFormat GUID 的前 2 字节（body + 24）
                    if (formatTag == 0xFFFE && chunkSize >= 40 && body + 26 <= bytes.Length)
                        formatTag = BitConverter.ToInt16(bytes, body + 24);
                }
                else if (chunkId == "data")
                {
                    dataOffset = body;
                    dataLength = Math.Min(chunkSize, bytes.Length - body);
                    break;   // data 块之后不需要再找
                }
                pos = body + chunkSize + (chunkSize & 1);   // RIFF 块按 2 字节对齐
            }

            if (dataOffset < 0 || dataLength <= 0 || channels <= 0 || sampleRate <= 0 || bitsPerSample <= 0) return null;
            bool isFloat = formatTag == 3;
            if (formatTag != 1 && !isFloat) return null;
            if (isFloat && bitsPerSample != 32) return null;
            int bytesPerSample = bitsPerSample / 8;
            if (bytesPerSample <= 0) return null;
            int frameSize = bytesPerSample * channels;
            int frameCount = dataLength / frameSize;
            if (frameCount <= 0) return null;

            var samples = new float[frameCount * channels];
            int read = dataOffset;
            for (int i = 0; i < samples.Length; i++)
            {
                if (isFloat)
                {
                    samples[i] = BitConverter.ToSingle(bytes, read);
                }
                else if (bitsPerSample == 8)
                {
                    samples[i] = (bytes[read] - 128) / 128f;   // 8bit PCM 是无符号
                }
                else if (bitsPerSample == 16)
                {
                    samples[i] = BitConverter.ToInt16(bytes, read) / 32768f;
                }
                else if (bitsPerSample == 24)
                {
                    int v = bytes[read] | (bytes[read + 1] << 8) | (bytes[read + 2] << 16);
                    if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);   // 24bit 符号扩展到 32bit
                    samples[i] = v / 8388608f;
                }
                else if (bitsPerSample == 32)
                {
                    samples[i] = BitConverter.ToInt32(bytes, read) / 2147483648f;
                }
                else return null;
                read += bytesPerSample;
            }

            var clip = AudioClip.Create(clipName, frameCount, channels, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        // 从嵌入资源读取手绘枪身 PNG（Assets/ExplosiveSniperRifle.png，32×9）并生成 Sprite：
        // - 纹理用 Point 采样（像素画不发虚）
        // - 自动扫描像素找两个锚点：手握像素 #333333 作为 Sprite 的 pivot（旋转中心/挂点），
        //   枪口像素 #2D2D2D 相对手握像素的偏移存进 SniperMuzzleOffset（给 Firepoint 用）
        // - 换图时只要保留这两个颜色标记，位置会自动跟着变，不需要改代码
        static Sprite LoadSniperSpriteFromResource()
        {
            byte[] bytes = ReadEmbeddedResourceBytes(SniperTextureResource);
            if (bytes == null)
            {
                Log?.LogError("[LMaxWeapons] 找不到嵌入贴图资源 " + SniperTextureResource + "，枪身贴图无法加载");
                return null;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            tex.name = "T_ExplosiveSniperRifle";
            if (!tex.LoadImage(bytes, false))
            {
                Log?.LogError("[LMaxWeapons] 嵌入贴图 " + SniperTextureResource + " 不是有效 PNG");
                UnityEngine.Object.Destroy(tex);
                return null;
            }
            tex.filterMode = FilterMode.Point;   // 像素画：最近邻采样，避免放大发虚
            tex.wrapMode = TextureWrapMode.Clamp;

            int w = tex.width, h = tex.height;
            var px = tex.GetPixels32();          // 注意：GetPixels32 第 0 行在底部（y 从下往上）
            double gripSumX = 0, gripSumY = 0, muzzleSumX = 0, muzzleSumY = 0;
            int gripCount = 0, muzzleCount = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    Color32 c = px[y * w + x];
                    if (c.a == 0) continue;
                    if (c.r == GripMarkerR && c.g == GripMarkerG && c.b == GripMarkerB)
                    {
                        gripSumX += x + 0.5; gripSumY += y + 0.5; gripCount++;
                    }
                    else if (c.r == MuzzleMarkerR && c.g == MuzzleMarkerG && c.b == MuzzleMarkerB)
                    {
                        muzzleSumX += x + 0.5; muzzleSumY += y + 0.5; muzzleCount++;
                    }
                }
            }

            float gripX, gripY, muzzleX, muzzleY;
            if (gripCount > 0)
            {
                gripX = (float)(gripSumX / gripCount);
                gripY = (float)(gripSumY / gripCount);
            }
            else
            {
                gripX = w * 0.25f; gripY = h * 0.25f;
                Log?.LogWarning("[LMaxWeapons] 枪贴图里没找到手握锚点 #333333，退回默认握持点");
            }
            if (muzzleCount > 0)
            {
                muzzleX = (float)(muzzleSumX / muzzleCount);
                muzzleY = (float)(muzzleSumY / muzzleCount);
            }
            else
            {
                muzzleX = w - 0.5f; muzzleY = gripY;
                Log?.LogWarning("[LMaxWeapons] 枪贴图里没找到枪口锚点 #2D2D2D，退回默认枪口位置");
            }

            // Sprite.Create 的 pivot 是 0..1 归一化坐标（左下角为 0,0），用像素中心计算
            var pivot = new Vector2(gripX / w, gripY / h);
            // 枪口相对握持像素的世界偏移（未旋转的局部空间，y 轴向上和 Unity 一致）
            SniperMuzzleOffset = new Vector2((muzzleX - gripX) / SniperPixelsPerUnit, (muzzleY - gripY) / SniperPixelsPerUnit);

            var spr = Sprite.Create(tex, new Rect(0, 0, w, h), pivot, SniperPixelsPerUnit);
            spr.name = "T_ExplosiveSniperRifle";
            // 日志里的像素坐标按“左上角为原点”打印，方便对着图核对
            Log?.LogMessage("[LMaxWeapons] 枪贴图加载完成：" + w + "x" + h
                + " 握持像素(" + (int)gripX + "," + (h - 1 - (int)gripY) + ")"
                + " 枪口像素(" + (int)muzzleX + "," + (h - 1 - (int)muzzleY) + ")"
                + " 局部枪口偏移=" + SniperMuzzleOffset.ToString("F3"));
            return spr;
        }

        // 「尖头朝前的三角形」子弹贴图：白色（颜色由 SpriteRenderer.color 上色，跟原版子弹一样吃奶油色），
        // 等腰三角形：平底在左（尾部，x=0，占满 128px 高），尖头在右（弹头，x=W-1），半宽从左到右线性收到 0。
        // 画布与占地沿用 128×128 @64 PPU、Sprite 子节点 scale 0.1 → 实际 0.2×0.2 世界单位，和原版圆形子弹 T_Circle 一致；
        // TrailRenderer 已在 1.1.20 的 BuildSniperBullet 里移除，所以这里只需要管纯三角形轮廓本身。
        static Sprite BuildTriangleBulletSprite()
        {
            const int W = 128, H = 128;
            float cy = (H - 1) * 0.5f;
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    // 顶点：尾底上下角 (0, 0 / H-1) / 前尖 (W-1, cy)
                    // 注意：必须把除数转成 float，否则 (W - 1 - x) / (W - 1) 是整数除法，x>0 时全是 0，三角形会退化成一条线（1.1.21 的 bug）
                    float half = cy * ((W - 1 - x) / (float)(W - 1));
                    float d = Mathf.Abs(y - cy) - half;      // <= 0 在形状内
                    float a = Mathf.Clamp01(0.5f - d);       // 1px 抗锯齿边缘
                    px[y * W + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false) { name = "T_ExplosiveSniperBullet", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            tex.SetPixels32(px);
            tex.Apply(false, false);
            // 64 PPU → 2 x 2 世界单位（同原版圆形子弹 200px@100PPU 的 2 x 2）；原版子弹 Sprite 子节点 localScale=0.1 → 实际 0.2 x 0.2，和原版子弹占地一致
            var spr = Sprite.Create(tex, new Rect(0, 0, W, H), new Vector2(0.5f, 0.5f), 64f);
            spr.name = "T_ExplosiveSniperBullet";
            return spr;
        }

        // 克隆左轮模型：清空 Animator 的控制器并禁用组件，枪身换成手绘狙击枪贴图
        // （不能直接 Destroy Animator：原版 Gun.LoadGun 靠遍历 gunObj 下的 Animator 收集 gunSprites，
        //   删掉后 gunSprites 为空，SetVisible 和依赖 gunSprites 的光效等会看不到这把枪的精灵）
        // 手绘贴图的 Sprite pivot 已经设在“手握”像素（#333333）上，所以 GunSprite 放回枪根局部原点即可，
        // 枪根旋转时握持点就钉在角色手部；Firepoint 用“枪口像素（#2D2D2D）相对握持像素的偏移”来摆。
        // 返回的是「模板」：保持 SetActive(false) 藏起来，避免这个克隆体直接留在场景原点显示（标题界面屏幕中间 / 战斗地面粘住）。
        // 进战斗时 Gun.LoadGun 会 Instantiate 它；GunLoadTemplatePatch 负责加载期间临时激活模板、加载后立刻藏回去。
        static GameObject BuildSniperModel(GameObject revolverModel)
        {
            var go = UnityEngine.Object.Instantiate(revolverModel);
            go.name = "PF_ExplosiveSniperRifle";
            UnityEngine.Object.DontDestroyOnLoad(go);

            var anim = go.GetComponentInChildren<Animator>(true);
            if (anim != null)
            {
                // 保留 Animator 组件本身（供 Gun.LoadGun 收集 gunSprites），只清空动画控制器防止开枪动画把贴图换回左轮帧
                anim.runtimeAnimatorController = null;
                anim.enabled = false;
            }

            var gunSprite = go.transform.Find("GunSprite");
            if (gunSprite != null)
            {
                var sr = gunSprite.GetComponent<SpriteRenderer>();
                if (sr != null)
                {
                    sr.sprite = SniperIcon;
                    sr.color = Color.white;
                }
                gunSprite.localPosition = Vector3.zero;   // pivot 在手握像素上，放原点即握持点对齐枪根
            }
            var firepoint = go.transform.Find("Firepoint");
            if (firepoint != null)
                firepoint.localPosition = new Vector3(SniperMuzzleOffset.x, SniperMuzzleOffset.y, 0f);   // 对齐手绘贴图的枪口像素
            go.SetActive(false);   // 模板隐藏；Gun.LoadGun 加载时由补丁临时激活
            return go;
        }

        // 克隆原版榴弹发射器模型做 M.A.D.M.A.N. 的枪模型（保留 Shooter / 枪口火光，枪身换成 MadmanIcon 贴图）：
        // - 清空 GunSprite 上 Animator 的控制器并禁用组件（否则开枪动画会把贴图换回榴弹发射器帧）；
        //   保留 Animator 组件本身，Gun.LoadGun 才能把枪身 SpriteRenderer 收进 gunSprites
        // - MadmanIcon 的 Sprite pivot 在图片正中间（用户指定手握位置），GunSprite 放回枪根局部原点即可让贴图中心对齐握持点，
        //   同时消掉原版 GunSprite 的 (0.25, 0, 0) 偏移
        // - Firepoint 摆到图片右边缘中点（贴图半宽），枪口火光贴在图片右侧
        // 返回的是隐藏模板（SetActive(false)），GunLoadTemplatePatch 在 Gun.LoadGun 期间临时激活它
        static GameObject BuildMadmanModel(GameObject grenadeModel)
        {
            var go = UnityEngine.Object.Instantiate(grenadeModel);
            go.name = "PF_MADMAN";
            UnityEngine.Object.DontDestroyOnLoad(go);

            var anim = go.GetComponentInChildren<Animator>(true);
            if (anim != null)
            {
                // 保留 Animator 组件本身（供 Gun.LoadGun 收集 gunSprites），只清空动画控制器防止开枪动画把贴图换回榴弹发射器帧
                anim.runtimeAnimatorController = null;
                anim.enabled = false;
            }

            var gunSprite = go.transform.Find("GunSprite");
            if (gunSprite != null)
            {
                var sr = gunSprite.GetComponent<SpriteRenderer>();
                if (sr != null)
                {
                    if (MadmanIcon != null) sr.sprite = MadmanIcon;
                    sr.color = Color.white;
                }
                gunSprite.localPosition = Vector3.zero;   // pivot 在图片正中间（手握位置），放原点即握持点对齐枪根
            }
            else Log?.LogWarning("[LMaxWeapons] 原版榴弹发射器模型上找不到 GunSprite，M.A.D.M.A.N. 新贴图没换上");

            var firepoint = go.transform.Find("Firepoint");
            if (firepoint != null)
            {
                float halfWidth = MadmanIcon != null ? MadmanIcon.bounds.extents.x : 0.25f;
                firepoint.localPosition = new Vector3(halfWidth, 0f, 0f);   // 图片右边缘中点（枪口方向）
            }
            go.SetActive(false);   // 模板隐藏；Gun.LoadGun 加载时由补丁临时激活
            return go;
        }

        // 克隆左轮子弹：换 Sprite 贴图 + 重建贴合三角形的动态拖尾 + 挂 SniperBulletMarker 标记
        // 同样保持 SetActive(false) 当模板，避免子弹克隆体粘在场景原点；对象池（ObjectPooler）克隆池对象时会自己 SetActive(false) 管理激活。
        // 1.1.20：左轮根节点自带 TrailRenderer（起宽 0.1856、time 0.1s，从子弹中心向后拖）会和三角形错位，先移除。
        // 1.1.23：按用户要求恢复拖尾，但改成专用子物体 Trail：
        //   - 挂在三角形平底（尾部）正后方，不再从子弹中心冒出来压住三角形；
        //   - 起始宽度 = 贴图实际宽度（正式大小 0.2，与三角形底边等宽）；
        //   - 其余参数沿用原版：time=0.1s（拖尾长度 = 当前弹速 × 0.1s，速度越快拖得越长）、起点宽度线性收到 0、
        //     奶油色、Default-Line 材质、View 对齐；sortingOrder=-1 垫在子弹贴图下面。
        static GameObject BuildSniperBullet(GameObject revolverBullet, Sprite bulletSprite)
        {
            var go = UnityEngine.Object.Instantiate(revolverBullet);
            go.name = "PF_ExplosiveSniperProjectile";   // ObjectPooler 的 tag 直接用 bullet.name，必须唯一
            UnityEngine.Object.DontDestroyOnLoad(go);

            // 先备份原版尾迹的配置（材质 / 颜色 / 时长 / 采样距离 / 对齐 / SortingLayer），再移除原版组件
            var sourceTrail = go.GetComponentInChildren<TrailRenderer>(true);
            float trailTime = 0.1f, trailMinVertexDist = 0.1f, trailWidthMultiplier = 1f;
            LineTextureMode trailTextureMode = LineTextureMode.Stretch;
            LineAlignment trailAlignment = LineAlignment.View;
            int trailSortingLayerID = 0;
            int trailSortingOrder = 0;   // 1.1.24：沿用原版尾迹的 sortingOrder（0），之前自设 -1 被场景背景层盖住了
            Material trailMaterial = null;
            Gradient trailGradient = null;
            if (sourceTrail != null)
            {
                trailTime = sourceTrail.time;
                trailMinVertexDist = sourceTrail.minVertexDistance;
                trailWidthMultiplier = sourceTrail.widthMultiplier;
                trailTextureMode = sourceTrail.textureMode;
                trailAlignment = sourceTrail.alignment;
                trailSortingLayerID = sourceTrail.sortingLayerID;
                trailSortingOrder = sourceTrail.sortingOrder;
                trailMaterial = sourceTrail.sharedMaterial;
                trailGradient = sourceTrail.colorGradient;
            }
            foreach (var trail in go.GetComponentsInChildren<TrailRenderer>(true))
                UnityEngine.Object.DestroyImmediate(trail);

            var spriteT = go.transform.Find("Sprite");
            if (spriteT != null)
            {
                var sr = spriteT.GetComponent<SpriteRenderer>();
                if (sr != null) sr.sprite = bulletSprite;   // 颜色保持原版子弹的奶油色
                // 1.1.25：临时 3 倍试看缩放已移除，Sprite 子节点保持原版 localScale=(0.1, 0.1, 1) → 实际 0.2×0.2 世界单位

                // 动态拖尾：挂在三角形平底（贴图左端）上，起始宽度与贴图实际宽度一致，随后线性收到 0
                var trailGo = new GameObject("Trail");
                trailGo.layer = go.layer;   // 和子弹同层（Bullet），避免受 Culling Mask / 层相关逻辑影响
                trailGo.transform.SetParent(go.transform, false);
                trailGo.transform.localPosition = new Vector3(bulletSprite.bounds.min.x * spriteT.localScale.x, 0f, 0f);
                var tr = trailGo.AddComponent<TrailRenderer>();
                tr.time = trailTime;
                tr.startWidth = bulletSprite.bounds.size.y * spriteT.localScale.y;
                tr.endWidth = 0f;
                tr.widthMultiplier = trailWidthMultiplier;
                tr.minVertexDistance = trailMinVertexDist;
                tr.textureMode = trailTextureMode;
                tr.alignment = trailAlignment;
                tr.autodestruct = false;
                if (trailMaterial != null) tr.sharedMaterial = trailMaterial;
                if (trailGradient != null) tr.colorGradient = trailGradient;
                tr.sortingLayerID = trailSortingLayerID;
                tr.sortingOrder = trailSortingOrder;   // 与原版尾迹同级（0），不再用 -1 藏到背景后面
            }
            go.AddComponent<SniperBulletMarker>();
            go.SetActive(false);   // 模板隐藏；池对象由 ObjectPooler 克隆并在发射时激活
            return go;
        }

        // 造一个 GunEvolution：icon 用传入的武器图标，nameStrID 走本地化 key，statChanges 给进化效果，effects 空数组，gunData 留空（不换枪）
        static GunEvolution MakeEvolution(string nameKey, string assetName, Sprite icon, params StatChange[] changes)
        {
            var evo = ScriptableObject.CreateInstance<GunEvolution>();
            evo.name = assetName;
            evo.icon = icon;
            var t = typeof(GunEvolution);
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
            t.GetField("nameStrID", F).SetValue(evo, new LocalizedString { key = nameKey });
            t.GetField("desStrID", F).SetValue(evo, new LocalizedString { key = nameKey + "_desc" });
            t.GetField("gunData", F).SetValue(evo, null);
            t.GetField("statChanges", F).SetValue(evo, changes);
            t.GetField("effects", F).SetValue(evo, new PerkEffect[0]);   // 必须是空数组而不是 null：Apply 里会取 effects.Length
            return evo;
        }

        // 往 LocalizationSystem 所有语言的字典里塞文本（简体/繁体用中文，其余语言用英文），不动磁盘。
        // 注意：游戏切换语言时 LocalizationSystem.UpdateDictionaries() 会整份重建所有语言的字典，把这里塞的 key 冲掉；
        // 所以别处还挂了 UpdateDictionaries 的后置补丁（LocalizationSeedPatch），字典重建后立刻重新塞一遍。
        static void RegisterLocalization()
        {
            try
            {
                // 先触发一次初始化（isInit 为 false 时 Init 会重建字典，必须赶在塞文本之前）
                LocalizationSystem.GetLocalizedValue(KeyName);
                SeedLocalizationKeys();
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 注册本地化文本失败: " + e);
            }
        }

        // 真正把自定义词条写进所有语言的字典；可重复调用（字典被重建后由补丁再次调用）
        internal static void SeedLocalizationKeys()
        {
            try
            {
                foreach (var f in typeof(LocalizationSystem).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!f.Name.StartsWith("localized", StringComparison.Ordinal)) continue;
                    var dict = f.GetValue(null) as IDictionary;
                    if (dict == null) continue;
                    bool chinese = f.Name == "localizedCH" || f.Name == "localizedTC";
                    dict[KeyName] = chinese ? "爆炸狙击枪" : "Explosive Sniper Rifle";
                    dict[KeyDesc] = chinese
                        ? "子弹飞得越快，伤害越高：伤害 = 基础伤害 ×（当前弹速 ÷ 基础弹速，基础弹速等于十字弩弹速）。命中敌人时爆炸。自带穿透 2，弹匣 5 发。"
                        : "The faster the bullet flies, the more damage it deals: Damage = Base Damage × (Current Speed ÷ Base Speed; Base Speed equals the Crossbow's). Explodes on hit. Innately pierces 2. 5-round magazine.";
                    dict[KeyEvoSpeed] = chinese ? "极速膛线" : "Hyper Rifling";
                    dict[KeyEvoSpeed + "_desc"] = chinese
                        ? "弹速 +50%（子弹飞得更快，伤害也随之提高）"
                        : "Projectile speed +50% (faster bullets also deal more damage).";
                    dict[KeyEvoDamage] = chinese ? "高爆装药" : "High-Explosive Charge";
                    dict[KeyEvoDamage + "_desc"] = chinese ? "伤害 +50%" : "Damage +50%.";
                    dict[KeyEvoPierce] = chinese ? "贯穿弹芯" : "Piercing Core";
                    dict[KeyEvoPierce + "_desc"] = chinese ? "穿透 +2" : "Piercing +2.";

                    // M.A.D.M.A.N. 的文本（名字保持缩写原样，中英文一致）
                    // 1.1.11：描述按当前常量/运行时基准寿命拼接，写全所有属性映射与数值公式，改常量后描述自动同步
                    float descLifetime = MadmanBaseLifetime > 0.01f ? MadmanBaseLifetime : MadmanRangeFallback / MadmanWaveSpeed;
                    string descLife = descLifetime.ToString("F2");
                    string descBaseSpeed = MadmanWaveSpeed.ToString("F1");
                    string descBaseInterval = MadmanExplosionInterval.ToString("F2");
                    string descMinInterval = MadmanMinExplosionInterval.ToString("F2");
                    string descWaveStagger = MadmanWaveLaunchStagger.ToString("F2");
                    string descReload = MadmanReloadDuration.ToString("F1");
                    string descNoDmgPct = (MadmanNoDamageRadiusFraction * 100f).ToString("F0");
                    string descOuterPct = (MadmanOuterDamageMultiplier * 100f).ToString("F0");
                    string descMinScalePct = (MadmanMinExplosionScale * 100f).ToString("F0");
                    string descMaxScalePct = (MadmanMaxExplosionScale * 100f).ToString("F0");
                    string descMinSize = MadmanMinProjectileSize.ToString("F2");
                    string descSpreadPct = (MadmanSpreadNodeBonusPerPoint * 100f).ToString("F0");
                    string descZh = "每次开火从自身向外释放一圈隐形爆炸波：波存活时间固定 " + descLife + " 秒，最大半径 = " + descBaseSpeed + " × 弹速倍率 × " + descLife + " 秒（弹速同时提高扩散速度与射程）。"
                        + "每 " + descBaseInterval + " 秒 ÷ 攻速倍率（最低 " + descMinInterval + " 秒）引爆波前整圈点位，每圈一次音效，结束时在最外圈再补一圈。"
                        + "伤害按子弹伤害结算：基础伤害 = 武器伤害 × 子弹伤害倍率（含开火时的子弹伤害修正），再乘距离曲线——最大半径前 " + descNoDmgPct + "% 为无伤区（区内不产生爆炸节点；区外爆炸波及区内时仍有爆炸特效但 0 伤害、不击退），" + descNoDmgPct + "%～100% 从 0% 线性升到 " + descOuterPct + "%；每个爆炸独立结算，重叠几次吃几次。命中走原版子弹伤害管线，继续吃子弹伤害类词条（致命弹丸、龙之烙印、灵魂之力等）并触发斩杀。玩家自己处于前 " + descNoDmgPct + "% 无伤区内时既不掉血也不被击退，走出无伤区后照常按原版规则被炸掉 1 心并被击退。"
                        + "单点爆炸范围 = 基础范围 × 距离进度 " + descMinScalePct + "%～" + descMaxScalePct + "% × 子弹大小倍率（下限 " + descMinSize + " 倍，不设上限）。"
                        + "每圈点位数先按覆盖圆周所需最少点数向上取整（宁可重叠不漏缝），每 +1 扩散再使基础点位数 +" + descSpreadPct + "%（负扩散不减少）。"
                        + "每发弹丸数量 = 波的数量：第 i 道波延后 (i - 1) × " + descWaveStagger + " 秒 ÷ 攻速倍率发射（从同一开火点出发，基准间隔 " + descWaveStagger + " 秒，与圈间隔同比例受攻速缩放），各波独立结算伤害并各自每圈播一次音效。弹匣 " + MadmanMaxAmmo + " 发，换弹 " + descReload + " 秒。";
                    string descEn = "Each shot releases an invisible expanding explosion wave from you. The wave's lifetime is fixed at " + descLife + " s; max radius = " + descBaseSpeed + " x Projectile Speed multiplier x " + descLife + " s (projectile speed boosts both expansion speed and range). "
                        + "A ring detonates every " + descBaseInterval + " s / Fire Rate multiplier (minimum " + descMinInterval + " s), with one explosion sound per ring and a final outer ring when the wave ends. "
                        + "Damage is dealt as Bullet damage: base damage = weapon damage x Bullet Damage multiplier (including shot-time damage modifiers), multiplied by the distance curve - the first " + descNoDmgPct + "% of max radius is a no-damage zone (no explosion nodes detonate inside it; blasts from outside that reach into it still show their explosion effects but deal 0 damage and no knockback), scaling linearly from 0% at " + descNoDmgPct + "% to " + descOuterPct + "% at 100%; each blast settles independently, so overlapping blasts each deal damage. Hits use the vanilla Bullet damage pipeline, so Bullet-damage perk modifiers (Death Rounds, Dragon Bond, Soul Powered, etc.) still apply and damage-taken triggers such as Assassin's execute can fire. While you stand inside the first " + descNoDmgPct + "% zone, blasts neither hurt nor knock you back; once outside it, explosions hurt you for 1 HP with vanilla knockback as usual. "
                        + "Node blast scale = base blast range x " + descMinScalePct + "%-" + descMaxScalePct + "% distance progress x projectile size multiplier (minimum " + descMinSize + "x, no upper limit). "
                        + "Each ring's node count starts from the minimum needed to cover the circle (rounded up, no gaps), and each +1 Spread adds +" + descSpreadPct + "% to that base count (negative Spread never reduces it). "
                        + "Each extra projectile adds one wave: wave i launches (i - 1) x " + descWaveStagger + " s / Fire Rate multiplier after the first (from the same firing point; base delay " + descWaveStagger + " s, scaled by Fire Rate just like the ring interval), and each wave settles damage independently with its own sound per ring. " + MadmanMaxAmmo + "-round magazine, " + descReload + " s reload.";
                    dict[KeyMadmanName] = "M.A.D.M.A.N.";
                    dict[KeyMadmanDesc] = chinese ? descZh : descEn;
                    dict[KeyMadmanEvoDamage] = chinese ? "高爆载荷" : "High-Yield Load";
                    dict[KeyMadmanEvoDamage + "_desc"] = chinese ? "伤害 +50%" : "Damage +50%.";
                    dict[KeyMadmanEvoReload] = chinese ? "速装机构" : "Rapid Loader";
                    dict[KeyMadmanEvoReload + "_desc"] = chinese ? "装填速度 +50%" : "Reload rate +50%.";
                    dict[KeyMadmanEvoAmmo] = chinese ? "扩容弹仓" : "Extended Chamber";
                    dict[KeyMadmanEvoAmmo + "_desc"] = chinese ? "弹匣 +1" : "Max ammo +1.";
                }
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 写入本地化文本失败: " + e);
            }
        }

        // ====================================================================================
        // 二、把新枪塞进选枪菜单（GunMenu：克隆一个已解锁的十字弩条目追加到 Buttons 末尾）
        // ====================================================================================
        internal static void InjectIntoGunMenu()
        {
            try
            {
                if (!Built || SniperGun == null || MadmanGun == null) return;
                TitleScreenController tsc = null;
                foreach (var t in Resources.FindObjectsOfTypeAll<TitleScreenController>())
                {
                    if (t != null && t.gameObject.scene.IsValid()) { tsc = t; break; }
                }
                if (tsc == null) return;
                var gm = tsc.gunMenu;
                if (gm == null) return;

                // 反射拿 Menu.entries（List<ButtonExtension>）和 DataListMenu<GunData>.dataUIs（List<DataUI<GunData>>）
                var entriesField = FindField(typeof(flanne.UIExtensions.Menu), "entries");
                var dataUIsField = FindField(typeof(GunMenu), "dataUIs");
                if (entriesField == null || dataUIsField == null) { Log?.LogWarning("[LMaxWeapons] 找不到 GunMenu 的 entries/dataUIs 字段"); return; }
                var entries = entriesField.GetValue(gm) as IList;
                var dataUIs = dataUIsField.GetValue(gm) as IList;
                if (entries == null || dataUIs == null) return;

                var defaultDataField = FindField(typeof(DataUI<GunData>), "defaultData");

                // 找原版十字弩条目作为克隆模板（已解锁、外观干净），找不到就退回第一个条目
                int templateIndex = -1;
                for (int i = 0; i < entries.Count; i++)
                {
                    var comp = entries[i] as Component;
                    var ui = comp != null ? comp.GetComponent<GunIconUI>() : null;
                    if (ui == null) continue;
                    var dd = defaultDataField?.GetValue(ui) as GunData;
                    if (dd == CrossbowGun) { templateIndex = i; break; }
                }
                if (templateIndex < 0) templateIndex = 0;
                var templateComp = entries[templateIndex] as Component;
                if (templateComp == null) return;
                Transform buttons = gm.transform.Find("Buttons");
                if (buttons == null) buttons = gm.transform;

                // 两把自定义枪都追加到选枪菜单末尾：先爆炸狙击枪，再 M.A.D.M.A.N.
                // （顺序固定，保证 gunUnlocker.unlockables 的下标与旧存档里的爆炸狙击枪槽位对齐）
                InjectOneWeapon(tsc, buttons, templateComp, SniperGun, SniperIcon, SniperUnlockCost, "ExplosiveSniper", defaultDataField, entries, dataUIs);
                InjectOneWeapon(tsc, buttons, templateComp, MadmanGun, MadmanIcon, MadmanUnlockCost, "MADMAN", defaultDataField, entries, dataUIs);
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 注入选枪菜单失败: " + e);
            }
        }

        // 往选枪菜单追加一把自定义枪（幂等：已存在同 GunData 的条目就直接跳过）
        static void InjectOneWeapon(TitleScreenController tsc, Transform buttons, Component templateComp, GunData gun, Sprite icon,
            int unlockCost, string cloneName, FieldInfo defaultDataField, IList entries, IList dataUIs)
        {
            if (gun == null || templateComp == null) return;

            // 已经注入过（同一次标题场景里重复调用 / 另一把枪注入后）就不重复加
            for (int i = 0; i < entries.Count; i++)
            {
                var comp = entries[i] as Component;
                var ui = comp != null ? comp.GetComponent<GunIconUI>() : null;
                if (ui == null) continue;
                var dd = defaultDataField?.GetValue(ui) as GunData;
                if (ReferenceEquals(dd, gun)) return;
            }

            // 克隆条目（Instantiate 会立刻跑 Awake：ButtonExtension 自己绑好 Button.onClick，GunIconUI 先拿默认数据）
            GameObject clone = UnityEngine.Object.Instantiate(templateComp.gameObject);
            clone.name = cloneName;
            clone.transform.SetParent(buttons, false);
            clone.transform.SetAsLastSibling();
            clone.SetActive(true);

            // 解锁价格：保留克隆来的 Unlockable，改价格并把组件挂进 gunUnlocker.unlockables，
            // 之后原版 InitState 的 LoadData 会按存档数组把新槽位设成锁定（锁图标 + Unlock 按钮）；
            // 点击按钮走原版 UnlockWithPoints() 真实扣点解锁，Save() 时新槽位一起写进存档持久化。
            var unlockable = clone.GetComponent<Unlockable>();
            if (unlockable != null)
            {
                var costField = FindField(typeof(Unlockable), "unlockCost");
                costField?.SetValue(unlockable, unlockCost);
                var costTmpField = FindField(typeof(Unlockable), "unlockCostTMP");
                var costTmp = costTmpField?.GetValue(unlockable) as TMP_Text;
                if (costTmp != null) costTmp.text = "Unlock<br>" + unlockCost;   // 跟原版 Unlockable.Awake 的文本格式一致
                RegisterGunUnlockable(tsc, unlockable);
            }
            else Log?.LogWarning("[LMaxWeapons] 克隆条目上没有 Unlockable，无法设置解锁价格");

            // 去掉克隆来的「战绩」子物体（原本显示的是十字弩的通关记录，对不上新枪）
            // 先 SetActive(false) 立即隐藏，再 Destroy 销毁（不等帧末，避免残留战绩字样）
            for (int i = clone.transform.childCount - 1; i >= 0; i--)
            {
                var ch = clone.transform.GetChild(i);
                if (ch.name.EndsWith("Victories", StringComparison.Ordinal))
                {
                    ch.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(ch.gameObject);
                }
            }

            // 换菜单图标：LoadoutItem 的 Image 就是选枪界面格子里显示的那张枪图。
            // 注意 LoadoutItem 上带着十字弩的 AC_CrossbowUI 动画器，运行后会逐帧把 Image.sprite 覆写成
            // T_Crossbow_SS_0（十字弩图标）；克隆体不需要这个动画器，先禁用再销毁它，图标才能保持新枪贴图。
            var loadoutItem = clone.transform.Find("LoadoutItem");
            if (loadoutItem != null)
            {
                var iconAnim = loadoutItem.GetComponent<Animator>();
                if (iconAnim != null)
                {
                    iconAnim.enabled = false;
                    UnityEngine.Object.Destroy(iconAnim);
                }
                var loadoutImg = loadoutItem.GetComponent<Image>();
                if (loadoutImg != null)
                {
                    if (icon != null) loadoutImg.sprite = icon;
                    loadoutImg.color = Color.white;
                    // 选枪格子的 RectTransform 是正方形，非正方形枪图直接拉伸会被压变形糊成一片；
                    // 统一走 ApplyWeaponIconFit（Simple + preserveAspect = true，保持宽高比 / 适应）
                    WeaponsPlugin.ApplyWeaponIconFit(loadoutImg, icon);
                    loadoutImg.color = Color.white;
                }
            }

            // 把条目的数据换成新枪
            var gunIconUI = clone.GetComponent<GunIconUI>();
            if (gunIconUI != null)
            {
                defaultDataField?.SetValue(gunIconUI, gun);
                gunIconUI.Set(gun);
                dataUIs.Add(gunIconUI);
            }
            var buttonExt = clone.GetComponent<ButtonExtension>();
            if (buttonExt != null) entries.Add(buttonExt);

            // 日志里用英文资源名/枪名，方便和 README 对；条目下标只用于日志
            Log?.LogMessage("[LMaxWeapons] 已把「" + gun.nameString + "」注入选枪菜单，条目下标 " + (entries.Count - 1) + "，共 " + entries.Count + " 把枪");
        }

        // 把新枪的 Unlockable 追加到 TitleScreenController.gunUnlocker.unlockables 数组末尾：
        // - InitState.Enter 里 gunUnlocker.LoadData(SaveSystem.data.gunUnlocks) 会把存档数组按新长度扩容，
        //   新槽位默认 false → 自动调用 Lock()，显示锁图标 + Unlock 5000 按钮；
        // - 点击按钮走原版 Unlockable.UnlockWithPoints()，扣 5000 点并调用 Unlock()；
        // - 原版 Save() 会通过 get_unlockData() 把新槽位一起写进 gamedata.json，重启后保持已解锁。
        internal static void RegisterGunUnlockable(TitleScreenController tsc, Unlockable unlockable)
        {
            try
            {
                if (tsc == null || tsc.gunUnlocker == null || unlockable == null) return;
                var field = FindField(typeof(UnlockablesManager), "unlockables");
                if (field == null) { Log?.LogWarning("[LMaxWeapons] 找不到 UnlockablesManager.unlockables"); return; }
                var oldArr = field.GetValue(tsc.gunUnlocker) as Unlockable[];
                if (oldArr != null)
                {
                    for (int i = 0; i < oldArr.Length; i++)
                        if (ReferenceEquals(oldArr[i], unlockable)) return;   // 防重复追加
                }
                int len = oldArr != null ? oldArr.Length : 0;
                var arr = new Unlockable[len + 1];
                if (oldArr != null) Array.Copy(oldArr, arr, len);
                arr[len] = unlockable;
                field.SetValue(tsc.gunUnlocker, arr);
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 注册枪械解锁项失败: " + e);
            }
        }

        // 1.1.15：把克隆来的原版爆炸模板改成「纯 Trigger 范围检测」模板（爆炸狙击枪 / M.A.D.M.A.N. 共用）：
        //   - DestroyImmediate 移除全部 Harmful（HarmfulOnContact）——物理回调对 enabled=false 的组件仍会触发，禁组件挡不住固定伤害；
        //     伤害统一由挂上去的伤害组件（SniperExplosionDamage / MadmanExplosionDamage）在 Trigger 回调里结算；
        //   - DestroyImmediate 移除 TriggerOnHitEffects——它只监听 OnCollisionEnter2D，Template Trigger 化后本来也不会触发；
        //     爆炸狙击枪需要的 Projectile.ImpactEvent 改由 SniperExplosionDamage 对每个命中的 Health 目标显式补发一次；
        //   - 所有 Collider2D.isTrigger = true——不参与物理 solver、不推任何刚体、爆炸之间不会互相触发碰撞回调；
        //     玩家的击退改由 PlayerHurtByExplosionPatch -> ExplosionDamageBase.TryKnockbackPlayer 显式赋 Rigidbody2D.velocity。
        static void MakeTriggerExplosionTemplate(GameObject root)
        {
            if (root == null) return;
            foreach (var harmful in root.GetComponentsInChildren<Harmful>(true))
                UnityEngine.Object.DestroyImmediate(harmful);
            foreach (var hitFx in root.GetComponentsInChildren<TriggerOnHitEffects>(true))
                UnityEngine.Object.DestroyImmediate(hitFx);
            foreach (var col in root.GetComponentsInChildren<Collider2D>(true))
                col.isTrigger = true;
        }

        // 每个场景加载后都把两份爆炸模板注册进对象池（ObjectPooler.AddObject 遇到同名 tag 会直接 return，幂等）：
        //   - ExplosionPrefab       → 爆炸狙击枪（Trigger 模板 + SniperExplosionDamage 固定伤害）
        //   - MadmanExplosionPrefab → M.A.D.M.A.N.（Trigger 模板 + MadmanExplosionDamage 径向伤害曲线）
        internal static void EnsureExplosionPool()
        {
            try
            {
                var op = ObjectPooler.SharedInstance;
                if (op == null) return;
                if (ExplosionPrefab != null)
                    op.AddObject(ExplosionPrefab.name, ExplosionPrefab, ExplosionPoolSize, true);
                if (MadmanExplosionPrefab != null)
                    op.AddObject(MadmanExplosionPrefab.name, MadmanExplosionPrefab, ExplosionPoolSize, true);
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 注册爆炸对象池失败: " + e);
            }
        }

        // 从指定模板的对象池取出一个「尚未激活」的爆炸对象，摆好世界坐标和缩放，交给调用方配置伤害组件后再 SetActive(true)。
        // 这样伤害组件一定在碰撞回调发生前配置好，避免激活瞬间就被物理碰撞用旧配置结算。
        static GameObject GetPooledExplosionAt(Vector3 position, float scale, GameObject prefab)
        {
            if (prefab == null) return null;
            var op = ObjectPooler.SharedInstance;
            if (op == null) return null;
            op.AddObject(prefab.name, prefab, ExplosionPoolSize, true);   // 幂等；兼容对象池随场景重建
            var go = op.GetPooledObject(prefab.name);
            if (go == null) return null;

            if (scale <= 0f) scale = 1f;
            go.transform.position = position;
            go.transform.localScale = new Vector3(scale, scale, 1f);
            return go;
        }

        // 从对象池取一个狙击枪用爆炸对象，摆到指定世界坐标并激活（Trigger 固定伤害模式，给爆炸狙击枪用）：
        // 模板已无 HarmfulOnContact，伤害由 SniperExplosionDamage 在 OnTriggerEnter2D 时按本次 Configure 的固定伤害结算。
        // damageAmount <= 0 时把碰撞体关掉（只播爆炸特效，不产生任何 Trigger 回调）；每次激活都按本次状态恢复 collider.enabled。
        // 返回激活的爆炸对象；资源缺失或池不可用时返回 null。
        internal static GameObject SpawnExplosionAt(Vector3 position, int damageAmount, float scale = 1f)
        {
            var go = GetPooledExplosionAt(position, scale, ExplosionPrefab);
            if (go == null) return null;

            var sniper = go.GetComponent<SniperExplosionDamage>();
            if (sniper == null) sniper = go.AddComponent<SniperExplosionDamage>();   // 兜底：模板缺组件时也能工作
            sniper.Configure(Mathf.Max(0, damageAmount));
            sniper.enabled = true;

            // 0 伤害爆炸不触发任何 Trigger 回调（HPChange(0) / 受击事件 / ImpactEvent 都不发）
            foreach (var col in go.GetComponentsInChildren<Collider2D>(true))
                col.enabled = damageAmount > 0;

            go.SetActive(true);
            return go;
        }

        // M.A.D.M.A.N. 的爆炸（径向伤害模式，走 MadmanExplosionPrefab 独立对象池）：
        // 1.1.14：模板上彻底移除了原版 HarmfulOnContact 和 TriggerOnHitEffects，所有 Collider2D 都是 Trigger（不推刚体、无物理 solver 开销），
        // 只剩 MadmanExplosionDamage 按「目标距 origin 的真实距离」套伤害曲线并用
        // Health.TakeDamage(DamageType.Bullet, ...) 结算；
        // 同一个目标被 N 个爆炸同时命中就各结算 N 次（4 个爆炸重叠 = 吃 4 次）。
        // scale 就是单个爆炸节点的最终范围倍率（距离曲线 50%～100% × 子弹大小倍率），会同时缩放视觉和 Collider2D.radius。
        internal static GameObject SpawnMadmanExplosionAt(Vector3 position, Vector2 origin, float maxRadius, float baseDamage, float scale)
        {
            var go = GetPooledExplosionAt(position, scale, MadmanExplosionPrefab);
            if (go == null) return null;

            var radial = go.GetComponent<MadmanExplosionDamage>();
            if (radial == null) radial = go.AddComponent<MadmanExplosionDamage>();   // 兜底：模板缺组件时也能工作
            radial.Configure(origin, maxRadius, baseDamage);
            radial.enabled = true;

            // 池对象若碰上极端情况被禁用过碰撞体，这里恢复（M.A.D.M.A.N. 每次激活都是有伤害爆炸）
            foreach (var col in go.GetComponentsInChildren<Collider2D>(true))
                col.enabled = true;

            go.SetActive(true);
            return go;
        }

        // 最大射程进度（0～1）：
        //   radius ≤ 10% × maxRadius → 0（无伤区）
        //   10% 处 ～ maxRadius → 线性 0 → 1
        // 伤害曲线和单点爆炸范围曲线共用这个进度，保证「也改成线性递增」的节奏一致。
        internal static float MadmanProgressAtRadius(float radius, float maxRadius)
        {
            maxRadius = Mathf.Max(0.0001f, maxRadius);
            float noDamageRadius = maxRadius * MadmanNoDamageRadiusFraction;
            if (radius <= noDamageRadius) return 0f;
            return Mathf.Clamp01((radius - noDamageRadius) / Mathf.Max(0.0001f, maxRadius - noDamageRadius));
        }

        // 单个爆炸节点的范围倍率：随进度线性 50% → 100%（最内 10% 射程为 50%，最外圈 100%）
        internal static float MadmanExplosionScaleAtRadius(float radius, float maxRadius)
        {
            return Mathf.Lerp(MadmanMinExplosionScale, MadmanMaxExplosionScale, MadmanProgressAtRadius(radius, maxRadius));
        }

        // 单个爆炸节点的最终范围倍率 = 距离曲线倍率（50%～100%）× 子弹大小倍率（1.1.26 起仅设 0.05 下限，不设上限）
        internal static float MadmanNodeScaleAtRadius(float radius, float maxRadius, float projectileSize)
        {
            float size = Mathf.Max(MadmanMinProjectileSize, projectileSize);
            return MadmanExplosionScaleAtRadius(radius, maxRadius) * size;
        }

        // 每圈节点数：先取「爆炸圆完全覆盖该圈圆周」的最少点数（宁可重叠不漏缝），再叠加扩散加成：
        //   扩大后点数 = ceil(基础点数 × (1 + max(0, 扩散) × MadmanSpreadNodeBonusPerPoint))
        // 负扩散（瞄准等）不减少点数，下限始终是圆周覆盖所需的基础点数。
        internal static int MadmanPointCount(float radius, float scaledExplosionRadius, float spread)
        {
            int baseCount = MadmanWave.CalcPointCount(radius, scaledExplosionRadius);
            if (spread <= 0f) return baseCount;
            float raw = baseCount * (1f + spread * MadmanSpreadNodeBonusPerPoint);
            return Mathf.Max(baseCount, Mathf.CeilToInt(raw - 1e-4f));   // -1e-4 抵消浮点误差，恰好整数时不多加 1
        }

        // 命中伤害：distance = 被命中目标离 origin（开火时玩家位置）的真实距离。
        //   distance ≤ 10% × maxRadius → 0（连受击事件都不发）
        //   10% 处 ～ maxRadius → 0% 线性升到 200% × baseDamage
        // 最外圈，甚至被最外圈爆炸余波扫到的外面一点目标（distance > maxRadius）封顶按 200% 算。
        internal static int MadmanDamageAtDistance(float distance, float maxRadius, float baseDamage)
        {
            float t = MadmanProgressAtRadius(distance, maxRadius);
            if (t <= 0f) return 0;
            return Mathf.FloorToInt(Mathf.Max(0f, baseDamage) * MadmanOuterDamageMultiplier * t);
        }

        // ====================================================================================
        // 三、命中爆炸：原版 Projectile.OnCollisionEnter2D 结算完直伤后，给爆炸狙击枪的子弹补一次爆炸
        //     （复刻 ExplosiveProjectile.SpawnExplosive：拿池里的爆炸物体，设伤害=子弹当前伤害、
        //      位置=子弹当前位置、缩放=子弹大小，激活，震屏 + 音效 + ProjExplodeEvent 通知）
        // ====================================================================================
        internal static void SpawnExplosion(Projectile proj)
        {
            if (proj == null || ExplosionPrefab == null) return;
            float s = proj.transform.localScale.x;
            if (s <= 0f) s = 1f;
            var go = SpawnExplosionAt(proj.transform.position, Mathf.FloorToInt(proj.damage), s);
            if (go == null) return;

            if (ExplosionShaker != null) ExplosionShaker.Shake();
            if (ExplosionSound != null) ExplosionSound.Play(null);
            if (!proj.isSecondary) NotificationExtensions.PostNotification(proj, ExplosiveProjectile.ProjExplodeEvent);
        }

        // 每圈播一次原版爆炸音效（M.A.D.M.A.N. 的每个整圈 / 收尾最外圈都走这里；爆炸狙击枪仍走 SpawnExplosion 内原逻辑）
        internal static void PlayExplosionSound()
        {
            if (ExplosionSound != null) ExplosionSound.Play(null);
        }

        // 在玩家当前位置释放 M.A.D.M.A.N. 爆炸波（一发可对应多道完全重叠的波，由 numProjectiles 决定）：
        // - 波存活时间固定 = MadmanBaseLifetime（基准射程 ÷ 基准波速），最大半径 = 当前波速 × 存活时间
        //   → 弹速（recipe.projectileSpeed）同时提高扩散速度与最大半径；伤害曲线 / 10% 无伤区 / 爆炸范围曲线都按实际最大半径归一化
        // - 伤害基数 = 开火快照 recipe.damage（已含 BulletDamage 与 Gun.ShootEvent 修正，如爆头增益）
        // - 子弹大小 = recipe.size（ProjectileSize，仅下限 0.05，不设上限）乘到每个节点爆炸范围上
        // - 圈间隔 = 0.2 秒 ÷ 攻速倍率（FireRate），下限 MadmanMinExplosionInterval；射速也仍缩短 shotCooldown
        // - 扩散 = Shooter.Shoot 传入的 spread：每 +1 点让基础节点数 +1%，负扩散不减少
        // - 每发弹丸数 = 波数：第 i 道波延后 (i - 1) × 波间隔 发射（1.1.12），同一开火点出发、各自独立结算伤害和每圈音效；
        //   基准波间隔常量 MadmanWaveLaunchStagger = 0.3 秒，按「实际圈间隔 / 基准圈间隔」同比例随 FireRate 缩放
        // - 波本身不可见，波前整圈点位由 MadmanWave 同步引爆原版爆炸特效；每圈只播一次原版爆炸音效，不逐次震屏
        internal static void SpawnMadmanWaves(PlayerController pc, ProjectileRecipe recipe, int numProjectiles, float spread)
        {
            if (pc == null || pc.gun == null) return;
            if (recipe == null) recipe = pc.gun.GetProjectileRecipe();   // 兜底：正常不会发生（Prefix 一定拿得到）

            float lifetime = MadmanBaseLifetime > 0.01f ? MadmanBaseLifetime : MadmanRangeFallback / MadmanWaveSpeed;
            float waveSpeed = recipe.projectileSpeed > 0.01f ? recipe.projectileSpeed : MadmanWaveSpeed;
            float projectileSize = Mathf.Max(MadmanMinProjectileSize, recipe.size > 0f ? recipe.size : 1f);
            float interval = MadmanExplosionInterval;
            if (pc.gun.stats != null)
                interval = pc.gun.stats[StatType.FireRate].ModifyInverse(MadmanExplosionInterval);
            interval = Mathf.Max(MadmanMinExplosionInterval, interval);
            // 波间隔 = 基准 0.3 秒 × (实际圈间隔 / 基准圈间隔) → 与圈间隔同比例受 FireRate 缩放，也继承圈间隔下限
            float waveGap = interval * (MadmanWaveLaunchStagger / MadmanExplosionInterval);
            float baseDamage = Mathf.Max(0f, recipe.damage);
            float baseExplosionRadius = ExplosionRadius > 0f ? ExplosionRadius : 1f;
            int waveCount = Mathf.Max(1, numProjectiles);
            Vector2 origin = pc.transform.position;

            for (int i = 0; i < waveCount; i++)
            {
                var waveGo = new GameObject(waveCount > 1 ? "MadmanWave_" + (i + 1) : "MadmanWave");
                waveGo.transform.position = origin;
                var wave = waveGo.AddComponent<MadmanWave>();
                // startDelay：第 1 道立即出发，第 i 道延后 (i - 1) × waveGap 秒开始扩散（延迟期间留在原点，暂停也冻结）
                wave.Init(origin, lifetime, waveSpeed, interval, baseExplosionRadius,
                    baseDamage, projectileSize, spread, i * waveGap);
            }
        }

        // 亮一下枪口火光（复刻原版 Shooter.Shoot 里的 muzzleFlashObject.SetActive(true)）。
        // Shooter.muzzleFlashObject 是私有序列化字段，反射拿到后激活；找不到就算了。
        internal static void TriggerMuzzleFlash(Shooter shooter)
        {
            if (shooter == null) return;
            if (shooterMuzzleFlashField == null)
                shooterMuzzleFlashField = FindField(typeof(Shooter), "muzzleFlashObject");
            var flash = shooterMuzzleFlashField?.GetValue(shooter) as GameObject;
            if (flash != null) flash.SetActive(true);
        }

        static FieldInfo FindField(Type type, string name)
        {
            while (type != null)
            {
                var f = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) return f;
                type = type.BaseType;
            }
            return null;
        }
    }

    // 场景加载监听：标题场景 → 组装并注入选枪菜单；任何场景 → 确保爆炸对象池已注册
    public class WeaponInstaller : MonoBehaviour
    {
        void Awake()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            try
            {
                if (scene.buildIndex == 0)   // level0 = 标题界面场景
                {
                    WeaponsPlugin.EnsureBuilt();
                    WeaponsPlugin.InjectIntoGunMenu();
                }
                WeaponsPlugin.EnsureExplosionPool();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] OnSceneLoaded failed: " + e);
            }
        }
    }

    // 挂在爆炸狙击枪子弹上的标记组件：命中爆炸补丁靠 GetComponent<SniperBulletMarker>() 认出「这是我们的子弹」
    public sealed class SniperBulletMarker : MonoBehaviour
    {
    }

    // 补丁 1：爆炸狙击枪的武器特性——子弹飞行速度越快，伤害越高。
    // 在 Gun.GetProjectileRecipe 之后把 recipe.damage 乘以 (当前弹速 / 基础弹速)：
    //   基础弹速 = GunData.projectileSpeed（出生时抄的原版十字弩弹速，即 40）
    //   当前弹速 = recipe.projectileSpeed（已经过 StatType.ProjectileSpeed 各种升级修正后的结果）
    // 所以不拿任何弹速加成时倍率正好 ×1；弹速翻倍 → 伤害翻倍；被减速也会相应变低。
    internal static class GunSpeedDamagePatch
    {
        public static void Postfix(Gun __instance, ProjectileRecipe __result)
        {
            try
            {
                if (__instance == null || __result == null) return;
                var data = __instance.gunData;
                if (!ReferenceEquals(data, WeaponsPlugin.SniperGun) || data == null) return;
                float baseSpeed = data.projectileSpeed;
                if (baseSpeed <= 0f || __result.projectileSpeed <= 0f) return;
                __result.damage *= __result.projectileSpeed / baseSpeed;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] GunSpeedDamagePatch failed: " + e);
            }
        }
    }

    // 补丁 2：爆炸狙击枪的子弹命中敌人后爆炸。
    // 原版 Projectile.OnCollisionEnter2D 先对 Health 结算直伤/事件/穿透计数，结束后我们在这里补一次爆炸。
    // 只在撞到带 Health 的目标（敌人）时炸；每次命中都炸（穿透 2 → 最多穿过 3 个目标，每个都炸一次）。
    internal static class ProjectileExplodePatch
    {
        // 注意参数名必须和原版一致（原版签名是 OnCollisionEnter2D(Collision2D other)），Harmony 按参数名注入
        public static void Postfix(Projectile __instance, Collision2D other)
        {
            try
            {
                if (__instance == null || other == null) return;
                if (__instance.GetComponent<SniperBulletMarker>() == null) return;   // 不是我们的子弹
                if (other.gameObject.GetComponent<Health>() == null) return;         // 只对敌人爆炸
                WeaponsPlugin.SpawnExplosion(__instance);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] ProjectileExplodePatch failed: " + e);
            }
        }
    }

    // 补丁 3：Gun.LoadGun 加载本模组的枪时，临时激活隐藏的模型模板。
    // 原因：新枪模型模板平时 SetActive(false) 藏起来（否则克隆体会粘在场景原点显示）；
    // 但 LoadGun 内部是 Instantiate(model) 后立刻 GetComponentsInChildren<Shooter>()（默认不含未激活对象），
    // 模板不激活会导致克隆体也是 inactive、Shooter 列表为空 → 开不了枪。
    // 所以前置激活模板（Instantiate 出来的克隆体因此 active），后置立刻把模板藏回 inactive；克隆体已经独立留在玩家手上。
    // 参数名 gunToLoad 必须和原版 Gun.LoadGun(GunData gunToLoad) 一致。
    internal static class GunLoadTemplatePatch
    {
        static bool IsOurGun(GunData gunToLoad)
        {
            return gunToLoad != null
                && (ReferenceEquals(gunToLoad, WeaponsPlugin.SniperGun) || ReferenceEquals(gunToLoad, WeaponsPlugin.MadmanGun));
        }

        public static void Prefix(GunData gunToLoad)
        {
            try
            {
                if (!IsOurGun(gunToLoad) || gunToLoad.model == null) return;
                gunToLoad.model.SetActive(true);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] GunLoadTemplatePatch.Prefix failed: " + e);
            }
        }

        public static void Postfix(GunData gunToLoad)
        {
            try
            {
                if (!IsOurGun(gunToLoad) || gunToLoad.model == null) return;
                gunToLoad.model.SetActive(false);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] GunLoadTemplatePatch.Postfix failed: " + e);
            }
        }
    }

    // 补丁 8（1.1.18）：战斗 / 死亡结算页面左上角装备栏里的武器图标。
    // 原版 LoadoutInitializer.Start 把 Loadout.GunSelection.icon 赋给私有 Image gunIcon 后就不管了，
    // 而且 prefab 里该 Image 的 preserveAspect 是关的：原版 16×16 正方形枪图标没问题，本模组的 32×9 长条贴图会被压成方块糊成一块。
    // 后置拿到同一个 gunIcon，套统一 ApplyWeaponIconFit（Simple + preserveAspect=true），以后新增武器无需改动这里。
    internal static class LoadoutIconFitPatch
    {
        static readonly AccessTools.FieldRef<LoadoutInitializer, Image> GunIconRef =
            AccessTools.FieldRefAccess<LoadoutInitializer, Image>("gunIcon");

        public static void Postfix(LoadoutInitializer __instance)
        {
            try { WeaponsPlugin.ApplyWeaponIconFit(GunIconRef(__instance)); }
            catch (Exception e) { Debug.LogWarning("[LMaxWeapons] LoadoutIconFitPatch failed: " + e); }
        }
    }

    // 补丁 9（1.1.18）：20 级枪械进化选择界面的进化图标同理。
    // 原版 GunEvoUI.SetProperties 直接 icon.sprite = data.icon，而本模组的 3 个进化图标复用武器长条贴图，
    // 在正方形槽位里同样会被拉伸；后置统一套 ApplyWeaponIconFit，以后新增武器的进化图标自动适配。
    internal static class GunEvoIconFitPatch
    {
        static readonly AccessTools.FieldRef<GunEvoUI, Image> IconRef =
            AccessTools.FieldRefAccess<GunEvoUI, Image>("icon");

        public static void Postfix(GunEvoUI __instance)
        {
            try { WeaponsPlugin.ApplyWeaponIconFit(IconRef(__instance)); }
            catch (Exception e) { Debug.LogWarning("[LMaxWeapons] GunEvoIconFitPatch failed: " + e); }
        }
    }

    // 补丁 4：切换语言时原版 LocalizationSystem.UpdateDictionaries() 会整份替换所有语言的字典，
    // 把本模组塞进去的自定义文本冲掉；这里在它跑完后立刻补种回去（只在资源已组装后生效，幂等）。
    internal static class LocalizationSeedPatch
    {
        public static void Postfix()
        {
            try
            {
                if (!WeaponsPlugin.Built) return;
                WeaponsPlugin.SeedLocalizationKeys();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] LocalizationSeedPatch failed: " + e);
            }
        }
    }

    // 补丁 5（1.1.11 重构）：M.A.D.M.A.N. 开火拦截。
    // 原版 Gun.Update 每次开火会调用 GetProjectileRecipe() → PostNotification(ShootEvent, recipe) → Shooter.Shoot(recipe, dir, numOfProjectiles, spread, inaccuracy)。
    // 这里前置拦截 Shooter.Shoot：
    //   - 手动补发 TweakProjectileRecipe（原版在 Shooter.Shoot 第一行发，跳过原方法时补上，保持事件链完整）
    //   - 用 recipe 快照（已含 ShootEvent 对伤害 / 弹速 / 子弹大小的修改）生成 numProjectiles 道 MadmanWave；
    //     每道波存活时间固定、最大半径 = 当前弹速 × 固定存活时间、节点范围吃 recipe.size、圈间隔吃 FireRate、
    //     节点数吃 spread，全部映射见 SpawnMadmanWaves
    //   - 手动点亮枪口火光并调用 shooter.onShoot.Invoke()，让原版 Gun.OnShooterShoot → OnShoot → Ammo.UseAmmo 扣弹链路照常运行
    //   - 直接返回 false 跳过原版 Shooter.Shoot（不生成原版 Projectile，也不发 BulletShotEvent）
    internal static class MadmanShooterPatch
    {
        // 参数名必须与原版 Shooter.Shoot(ProjectileRecipe recipe, Vector2 pointDirection, int numProjectiles, float spread, float inaccuracy) 一致
        public static bool Prefix(Shooter __instance, ProjectileRecipe recipe, int numProjectiles, float spread)
        {
            if (__instance == null) return true;
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null || pc.gun == null || !ReferenceEquals(pc.gun.gunData, WeaponsPlugin.MadmanGun)) return true;

                // 只拦截玩家当前这把枪上的 Shooter，避免误伤其它 Gun / 召唤物上的射击组件
                var ownerGun = __instance.GetComponentInParent<Gun>();
                if (ownerGun != null && !ReferenceEquals(ownerGun, pc.gun)) return true;

                // 对齐原版 Shooter.Shoot 顺序：先让监听者把 recipe 改完，再拿这发快照生成波
                if (recipe != null) __instance.PostNotification(Shooter.TweakProjectileRecipe, recipe);
                WeaponsPlugin.SpawnMadmanWaves(pc, recipe, numProjectiles, spread);
                WeaponsPlugin.TriggerMuzzleFlash(__instance);
                __instance.onShoot?.Invoke();   // 扣弹药 + 触发 Gun.OnShoot
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] MadmanShooterPatch failed: " + e);
            }
            return false;   // 是本模组的 M.A.D.M.A.N. 就跳过原版子弹生成（即使上面出错也不能再生成一颗原版弹）
        }
    }

    // 补丁 7（1.1.9，1.1.10 修正停播时机）：M.A.D.M.A.N. 换弹音效生命周期 —— 完全跟着 ReloadState 走：
    //   - Enter 前缀：当前枪是 M.A.D.M.A.N. 时，标记换弹开始、清掉上次残留音效，并把 MadmanReloadSFX 的音量 / pitch
    //     配置同步成玩家原版 reloadStartSFX 的配置（随后原版 Enter 会调 reloadSFXOverride.Play()，播的就是 MadmanReloadSFX）
    //   - Play 后置：当被播放的 SoundEffectSO 是 MadmanReloadSFX 时，记下它返回的 AudioSource
    //   - Ammo.Reload 后置：打上「本次换弹正常完成」标记（ReloadCR 正常结束前会先调 ammo.Reload()）
    //   - Exit 前缀：正常完成 → 不打断，让 AudioClip 自然播完整段；中途被打断（开火 / 禁用，未经过 ammo.Reload）→ 立即 Stop
    internal static class MadmanReloadSoundPatch
    {
        public static void EnterPrefix()
        {
            WeaponsPlugin.OnMadmanReloadStateEnter();
        }

        public static void PlayPostfix(SoundEffectSO __instance, AudioSource __result)
        {
            if (__instance == null || __result == null) return;
            if (ReferenceEquals(__instance, WeaponsPlugin.MadmanReloadSFX))
                WeaponsPlugin.SetMadmanReloadSource(__result);
        }

        public static void AmmoReloadPostfix()
        {
            WeaponsPlugin.OnAmmoReloaded();
        }

        public static void ExitPrefix()
        {
            WeaponsPlugin.OnMadmanReloadStateExit();
        }
    }

    // 补丁 6：本模组爆炸（M.A.D.M.A.N. / 爆炸狙击枪）对玩家的受击与击退判定（1.1.5；1.1.14 显式击退；1.1.15 统一认基类）。
    // 玩家受击不走 Health.HPChange，而是 PlayerHealth.CheckCollision(GameObject other) 读碰撞体 tag：
    // 只要 tag 含 vulnerableTags 里的 "HarmfulToPlayer" 就扣 1 心（带 1s 无敌帧 / 闪避 / 防护判定，原版手雷自伤即此路径）。
    // 本模组保留爆炸的 HarmfulToPlayer tag，但在 CheckCollision 前置：
    //   - 撞上来的是本模组爆炸（挂 ExplosionDamageBase 子类：MadmanExplosionDamage / SniperExplosionDamage）→
    //     M.A.D.M.A.N. 按玩家当前所在位置距 origin 的真实距离套伤害曲线，前 10% 射程算出 0 伤害；
    //     爆炸狙击枪是固定伤害，>0 即有伤；
    //   - 算出来是 0 伤害 → 返回 false 跳过原版扣血，真无伤，也不击退；
    //   - 算出来 > 0 伤害 → 先调 TryKnockbackPlayer 给玩家动态刚体一次显式径向击退（1.1.14 起替代原版实心碰撞推力），
    //     再放行原版 CheckCollision，玩家照常掉 1 心（和原版手雷自伤一样；前缀在无敌/闪避/防护判定之前，
    //     所以即使处于无敌帧，有伤区的爆炸照样会推玩家，和原先实心碰撞体一直推着玩家一致）。
    // 其它带 HarmfulToPlayer tag 的物体（原版手雷、敌人爆炸物等）不满足条件直接放行，不受影响。
    internal static class PlayerHurtByExplosionPatch
    {
        public static bool Prefix(PlayerHealth __instance, GameObject other)
        {
            if (__instance == null || other == null) return true;
            try
            {
                var explosion = other.GetComponentInParent<ExplosionDamageBase>();
                if (explosion == null) return true;   // 不是本模组的爆炸，走原版逻辑
                bool wouldHarm = explosion.WouldHarmAt(__instance.transform.position);
                if (wouldHarm) explosion.TryKnockbackPlayer(__instance);   // 有伤区才击退；无伤区既不扣血也不推人
                return wouldHarm;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] PlayerHurtByExplosionPatch failed: " + e);
                return true;   // 补丁异常时退回原版行为（宁可让有伤爆炸照常生效）
            }
        }
    }

    // 本模组所有爆炸伤害组件的公共基类（1.1.15 抽出，爆炸狙击枪 / M.A.D.M.A.N. 共用）：
    //   - 模板（ExplosionPrefab / MadmanExplosionPrefab）已移除原版 HarmfulOnContact 和 TriggerOnHitEffects，所有 Collider2D 都是 Trigger；
    //   - 统一处理 OnTriggerEnter2D 命中（OnCollisionEnter2D 留作非 Trigger 兜底）：取目标 Health → 子类算伤害 → 子类结算；
    //   - 统一处理玩家在有伤区被炸时的显式击退（TryKnockbackPlayer），不再依赖实心碰撞把玩家 Dynamic 刚体硬推开；
    //   - 子类只负责「伤害怎么算」（ComputeDamage）和「伤害怎么结算 / 发什么事件」（ApplyDamage），调度与物理回调全在基类。
    public abstract class ExplosionDamageBase : MonoBehaviour
    {
        protected Vector2 origin;       // 径向判断 / 击退方向退路用的参考点（M.A.D.M.A.N. = 开火点；爆炸狙击枪 = 爆炸中心）
        protected bool configured;

        // 给玩家受击判定用（PlayerHurtByExplosionPatch 调用）：按世界坐标 worldPos 算伤害，
        // 返回 true 表示该位置处于有伤区（>0 伤害，放行原版 PlayerHealth 扣血并显式击退），
        // false 表示 0 伤害（屏蔽扣血与击退）。
        public bool WouldHarmAt(Vector3 worldPos)
        {
            if (!enabled || !configured) return false;
            return ComputeDamage(worldPos) > 0;
        }

        // 1.1.14：玩家在有伤区被爆炸命中时的显式击退（1.1.15 起两种爆炸共用）。
        // 原版玩家 PlayerTransform 刚体是 Dynamic（linearDrag=100，MovePlayer 每帧会把物理位移吸收进根节点位置），
        // 所以直接覆盖 velocity 为「从爆炸中心指向玩家」的径向初速度即可模拟原先实心碰撞的推开效果；
        // 力度由常量 ExplosionPlayerKnockbackSpeed 控制（原版物理推力没有显式常量，这是可调的手感值）。
        public void TryKnockbackPlayer(PlayerHealth playerHealth)
        {
            if (!enabled || !configured || playerHealth == null) return;
            var rb = playerHealth.GetComponent<Rigidbody2D>();
            if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic) return;

            Vector2 playerPos = playerHealth.transform.position;
            Vector2 dir = playerPos - (Vector2)transform.position;
            if (dir.sqrMagnitude < 1e-8f)
            {
                // 玩家正好站在爆炸中心：退而求其次用「参考点（开火点/爆炸中心）→ 玩家」方向，再不行朝上，避免零向量
                dir = playerPos - origin;
                if (dir.sqrMagnitude < 1e-8f) dir = Vector2.up;
            }
            rb.velocity = dir.normalized * WeaponsPlugin.ExplosionPlayerKnockbackSpeed;
        }

        void OnTriggerEnter2D(Collider2D other)
        {
            TryHit(other != null ? other.gameObject : null);
        }

        // 兜底：万一以后有非 Trigger 碰撞体挂了本组件，仍能结算伤害（当前模板全部是 Trigger，不会走这里）
        void OnCollisionEnter2D(Collision2D other)
        {
            TryHit(other != null ? other.gameObject : null);
        }

        // 命中一个带 Health 的目标：按目标位置算伤害，0 伤害直接跳过（不触发受击事件 / 不发 ImpactEvent）
        void TryHit(GameObject target)
        {
            // Unity 对 enabled=false 的 MonoBehaviour 也会派发物理回调，这里显式尊重 enabled 开关
            if (!enabled || !configured || target == null) return;
            var health = target.GetComponent<Health>();
            if (health == null) return;

            int damage = ComputeDamage(health.transform.position);
            if (damage <= 0) return;
            ApplyDamage(health, damage);
        }

        // 子类实现：按世界坐标 worldPos 计算这一下爆炸对目标的伤害（≤0 表示无伤，不发任何事件）
        protected abstract int ComputeDamage(Vector3 worldPos);

        // 子类实现：把算好的伤害结算到 target 的 Health 上，并按需补发通知 / 命中事件
        protected abstract void ApplyDamage(Health health, int damage);
    }

    // 爆炸狙击枪的爆炸伤害组件（挂在 ExplosionPrefab 模板上，所有 Collider2D 都是 Trigger，独立对象池克隆出来的每个爆炸都带）：
    //   - 固定伤害 = Configure 传入的本次子弹当前伤害（ProjectileExplodePatch -> SpawnExplosion -> SpawnExplosionAt 时取整传入）；
    //   - 伤害管线保持原版 HarmfulOnContact 行为：Health.HPChange(-damage) + HarmfulOnContact.HitNotification（不改成 TakeDamage(Bullet)，
    //     避免改变爆炸狙击枪原有的伤害结算与其他系统联动）；
    //   - 原版模板上的 TriggerOnHitEffects 只监听 OnCollisionEnter2D，Trigger 化后不会再触发；为了保持「爆炸命中也会触发命中时词条」
    //     （灼烧 / 冰冻 / 诅咒 / 神罚 / 雷击 / 龙之烙印 / 斩杀等 OnHitTrigger），这里每命中一个 Health 目标显式补发一次 Projectile.ImpactEvent；
    //     不再像以前实心碰撞那样对玩家 / 其它爆炸也乱发。
    public sealed class SniperExplosionDamage : ExplosionDamageBase
    {
        int damage;

        // 每次从对象池取出来激活前调用；必须在 SetActive(true) 前完成配置
        public void Configure(int damageAmount)
        {
            damage = Mathf.Max(0, damageAmount);
            origin = transform.position;
            configured = true;
        }

        protected override int ComputeDamage(Vector3 worldPos)
        {
            return damage;
        }

        protected override void ApplyDamage(Health health, int appliedDamage)
        {
            // 原版 HarmfulOnContact.Harm 的固定伤害路径（HPChange 负数扣血）
            health.HPChange(-appliedDamage);
            // 对齐原版 HarmfulOnContact 的附加通知（HitNotification），保留原版监听
            NotificationExtensions.PostNotification(this, HarmfulOnContact.HitNotification, health.gameObject);
            // 补发原本由 TriggerOnHitEffects 在实心碰撞时发出的命中事件（只对真正吃到伤害的 Health 目标发一次）
            var pc = PlayerController.Instance;
            if (pc != null)
                NotificationExtensions.PostNotification(pc.gameObject, Projectile.ImpactEvent, health.gameObject);
        }
    }

    // M.A.D.M.A.N. 的爆炸伤害组件（挂在 MadmanExplosionPrefab 模板上，所有 Collider2D 都是 Trigger，独立对象池克隆出来的每个爆炸都带）：
    //   - 只负责 M.A.D.M.A.N. 的径向伤害曲线；爆炸狙击枪走 ExplosionPrefab 的 SniperExplosionDamage 固定伤害，两者互不共用对象池。
    //   - 命中目标时按「目标离 origin（开火时玩家位置）的真实距离」套伤害曲线：
    //       distance ≤ 10% × maxRadius → 0 伤害（连受击事件都不发）；
    //       distance 10% ～ 100% × maxRadius → 0% → 200% × baseDamage 线性。
    //     这样内圈 10% 范围里无论被多少个爆炸的 Trigger 圈盖住都是真 0 伤害，曲线按目标所在半径生效；
    //     同一目标被 N 个爆炸同时命中就各结算一次（4 个爆炸重叠 = 吃 4 次）。
    //   - 1.1.14 起 Collider2D 全是 Trigger：不参与物理 solver、不推任何刚体、爆炸之间也不会互相触发碰撞回调；
    //     玩家在有伤区的击退改由基类 TryKnockbackPlayer 显式设置玩家 Rigidbody2D.velocity（原版爆炸不带 Knockback 组件，本来也不推敌人）。
    //   - 伤害基线 baseDamage 由开火快照 recipe.damage 传入，已包含 BulletDamage 与 ShootEvent（如爆头）修正。
    //   - 1.1.11 起命中走 Health.TakeDamage(DamageType.Bullet, damage)：吃 TweakBulletDamage（致命弹丸 / 龙之烙印 / 灵魂之力等）、
    //     TweakDamageEvent（玻璃之书等全伤害修正），并触发 TookDamageEvent（斩杀）与 BulletDamageKill；同时保留 HitNotification。
    public sealed class MadmanExplosionDamage : ExplosionDamageBase
    {
        float maxRadius;
        float baseDamage;

        // 每次从对象池取出来激活前调用；必须在 SetActive(true) 前完成配置
        public void Configure(Vector2 origin, float maxRadius, float baseDamage)
        {
            this.origin = origin;
            this.maxRadius = Mathf.Max(0.01f, maxRadius);
            this.baseDamage = Mathf.Max(0f, baseDamage);
            configured = true;
        }

        protected override int ComputeDamage(Vector3 worldPos)
        {
            float distance = Vector2.Distance(origin, (Vector2)worldPos);
            return WeaponsPlugin.MadmanDamageAtDistance(distance, maxRadius, baseDamage);
        }

        protected override void ApplyDamage(Health health, int damage)
        {
            // 1.1.11：走原版子弹伤害管线（TweakBulletDamage → TweakDamageEvent → 扣血 / 击杀事件 / TookDamageEvent）
            health.TakeDamage(DamageType.Bullet, damage);

            // 对齐原版 HarmfulOnContact 的附加通知（HitNotification），保留原版升级/特效监听；
            // M.A.D.M.A.N. 的模板已移除 HarmfulOnContact，所以发送者用本组件自身。
            // 注意：M.A.D.M.A.N. 的 Projectile.ImpactEvent 命中触发链仍未发（保持 1.1.10 行为）。
            NotificationExtensions.PostNotification(this, HarmfulOnContact.HitNotification, health.gameObject);
        }
    }

    // M.A.D.M.A.N. 的爆炸波控制器（1.1.11 起固定存活时间）：
    //   - 波是不可见的，从玩家开火时的位置（origin）以 expandSpeed 向四周匀速扩散，存活固定 lifetime 秒（约 1.82 秒）；
    //     最大半径 = expandSpeed × lifetime（弹速提升会同时拉长最大半径，并让伤害 / 无伤区 / 爆炸范围曲线按新的最大半径归一化）。
    //   - 每隔 cycleInterval 引爆一整「圈」：按当前半径重新计算节点数，同帧全部生成原版爆炸特效；
    //     同一圈的爆炸同时出现、伤害相同、角度均匀分布（不再每个点位各自计时，避免螺旋状扩散）。
    //   - 每圈基础节点数 N(r) 按「爆炸圆能否完全覆盖半径为 r 的圆周」精确计算：
    //       相邻点位圆心角 = 2π/N，相邻两点间弧的中点离最近点位的弦长 = 2r·sin(π/(2N))，
    //       要求这个距离 ≤ 爆炸半径 Re（宁重叠不漏缝）→ N ≥ π / (2·asin(Re / (2r)))，向上取整；
    //       当 r ≤ Re/2 时一个爆炸就能罩住整个圆周，N = 1。再按扩散加成：每 +1 扩散 +1%，负扩散不减少。
    //   - 每个爆炸的伤害不按波圈中心半径预先写死，而是交给 MadmanExplosionDamage 在命中时按目标距 origin 的真实距离套曲线：
    //     最大半径前 10% 为 0，10% 处开始 0% → 200% 线性，最外圈 200%；重叠几个爆炸就各自结算一次（TakeDamage(Bullet)）。
    //   - 单个爆炸的范围（localScale）= 距离曲线 50% → 100% × 子弹大小倍率（projectileSize）；
    //     点位数量用「缩放后的实际爆炸半径」计算，保证内圈小爆炸也能覆盖圆周、不漏缝。
    //   - 节点中心在 10% 无伤区内（radius ≤ 10% maxRadius）的圈直接跳过，不引爆（不空放特效 / 音效）；r=0 起点也天然被跳过。
//     无伤区外的爆炸范围扫进无伤区时照常引爆（特效照常），但区内目标由伤害曲线 / 玩家补丁判 0 伤害、不击退。
    //   - 每圈（收尾最外圈除外；无伤区内的圈不引爆）只播放一次原版爆炸音效；多波错开发射后各波各自按自己的圈播音效。
    //   - 波存活到 lifetime 时，沿最外圈补一圈满伤害（200%）爆炸然后销毁波对象。
    public sealed class MadmanWave : MonoBehaviour
    {
        Vector2 origin;
        float maxRadius;
        float lifetime;          // 固定存活时间（秒）：弹速只改 expandSpeed 和 maxRadius，不改它
        float expandSpeed;
        float cycleInterval;
        float explosionRadius;
        float baseDamage;
        float projectileSize;    // 子弹大小倍率（ProjectileSize，已 clamp）
        float spread;            // 原始扩散值（正数加节点，负数不减少）
        float startDelay;        // 1.1.12：开火后延迟多少秒才开始扩散（多波依次错开发射；期间冻结在原点）
        float age;               // 波已经扩散了多久
        float ringTimer;         // 距离下一次整圈引爆还剩多少秒（整圈共用一个计时器，保证同步）
        bool initialized;

        // 初始化：记录参数，波从第一个 cycleInterval 圈开始计时；之后每一圈在 EmitRing 里按无伤区规则决定是否引爆
        // （1.1.16 起节点中心在无伤区内就不爆炸，不再需要单独的 r=0 起点取消逻辑）。
        // startDelay > 0 时波先原地等待（带剩余帧时间补偿，低帧率下延迟也准确）。
        public void Init(Vector2 origin, float lifetime, float expandSpeed, float cycleInterval, float explosionRadius,
            float baseDamage, float projectileSize, float spread, float startDelay)
        {
            this.origin = origin;
            this.lifetime = Mathf.Max(0.01f, lifetime);
            this.expandSpeed = Mathf.Max(0.01f, expandSpeed);
            this.maxRadius = this.lifetime * this.expandSpeed;
            this.cycleInterval = Mathf.Max(0.01f, cycleInterval);
            this.explosionRadius = Mathf.Max(0.01f, explosionRadius);
            this.baseDamage = Mathf.Max(0f, baseDamage);
            this.projectileSize = Mathf.Max(WeaponsPlugin.MadmanMinProjectileSize, projectileSize);
            this.spread = spread;
            this.startDelay = Mathf.Max(0f, startDelay);
            this.age = 0f;
            this.ringTimer = this.cycleInterval;
            initialized = true;
        }

        void Update()
        {
            if (!initialized) return;
            if (PauseController.isPaused) return;   // 暂停（ESC 菜单）时波冻结，和游戏时间一致
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            // 1.1.12：多波错开发射。延迟还没走完就原地等待；本帧剩余时间继续用于波扩散，保证延迟精确到秒
            if (startDelay > 0f)
            {
                if (startDelay > dt)
                {
                    startDelay -= dt;
                    return;
                }
                dt -= startDelay;
                startDelay = 0f;
                if (dt <= 0f) return;
            }

            float duration = lifetime;   // 1.1.11：存活时间固定，不再用 maxRadius / expandSpeed 反算
            age += dt;
            ringTimer -= dt;

            // 存活时间到：沿最外圈补一圈满伤害爆炸 + 一次音效，然后波消失
            if (age >= duration)
            {
                SpawnOuterRing();
                Destroy(gameObject);
                return;
            }

            // 每隔 cycleInterval 引整圈一次：整圈点位共用这个计时器，所以永远同帧一起爆
            int guard = 0;
            while (ringTimer <= 0f && guard < 8)
            {
                // ringTimer 已扣成非正数，age + ringTimer 正好是这一圈到点那一刻的波龄（低帧率补圈时半径也准确）
                float ringAge = Mathf.Max(0f, age + ringTimer);
                // 如果这一圈离波消失（最外圈）只剩不到半个圈间隔，就跳过它，由 SpawnOuterRing 统一在最大半径补满额圈，
                // 避免最外圈和前一普通圈相隔只有几毫秒、视觉叠成两层且音效连响两次
                if (duration - ringAge >= cycleInterval * 0.5f)
                    EmitRing(Mathf.Min(maxRadius, ringAge * expandSpeed));
                ringTimer += cycleInterval;
                guard++;
            }
        }

        // 在指定半径引爆一整圈：按当前节点范围重算一圈所需点位数（含扩散加成），角度均匀分布，同帧全部生成；每圈只播一次音效。
        // 节点最终范围 = 距离曲线 50% → 100% × 子弹大小倍率，所以覆盖圆周的点位数必须用「缩放后的实际爆炸半径」，否则内圈小爆炸会漏缝。
        void EmitRing(float radius)
        {
            // 1.1.16：无伤区（最大半径前 10%）内的节点不爆炸：整圈节点中心到 origin 的距离都等于 radius，
            // 只要 radius ≤ 10% 无伤半径就整圈跳过（不生成爆炸、不播音效）。
            // 不再使用「整圈爆炸最大触及范围都在无伤区内才跳过」的旧补丁，也不再需要单独的 r=0 起点特判（r=0 自然满足该条件）。
            float noDamageRadius = maxRadius * WeaponsPlugin.MadmanNoDamageRadiusFraction;
            if (radius <= noDamageRadius) return;

            float scale = WeaponsPlugin.MadmanNodeScaleAtRadius(radius, maxRadius, projectileSize);
            float scaledExplosionRadius = explosionRadius * scale;
            // 无伤区外的爆炸照常引爆：爆炸范围可能扫进无伤区（特效照常播），但落在无伤区里的目标由伤害曲线判 0 伤害、不击退。

            int count = WeaponsPlugin.MadmanPointCount(radius, scaledExplosionRadius, spread);
            float step = Mathf.PI * 2f / Mathf.Max(1, count);
            for (int i = 0; i < count; i++)
            {
                float angle = i * step;
                Vector2 pos = origin + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                // 伤害由每个爆炸上的 MadmanExplosionDamage 在命中时按目标距 origin 的距离结算（不再这里预先算）
                WeaponsPlugin.SpawnMadmanExplosionAt(pos, origin, maxRadius, baseDamage, scale);
            }
            WeaponsPlugin.PlayExplosionSound();
        }

        // 按覆盖圆周所需的最少爆炸点数，向上取整（宁可重叠，不能漏缝）
        internal static int CalcPointCount(float radius, float explosionRadius)
        {
            if (radius <= 0.0001f || explosionRadius <= 0f) return 1;
            // 当半径 ≤ 爆炸半径的一半时，一个爆炸圆就能覆盖整个波前圆周
            float ratio = explosionRadius / (2f * radius);
            if (ratio >= 1f) return 1;
            float halfArc = Mathf.Asin(ratio);   // 单个点位覆盖的半圆心角 = 2·asin(Re/(2r))，总覆盖角 = 4·asin(...)
            float raw = Mathf.PI / (2f * halfArc);
            // +1e-4 抵消浮点误差：数学上恰好整除时也宁可多 1 个点，不漏缝
            return Mathf.Max(1, Mathf.CeilToInt(raw + 1e-4f));
        }

        // 波存活时间到时的最外圈：距离曲线 100% × 子弹大小倍率、满伤害（200%）覆盖一圈，只播一次音效
        void SpawnOuterRing()
        {
            float scale = WeaponsPlugin.MadmanNodeScaleAtRadius(maxRadius, maxRadius, projectileSize);   // 距离曲线最外圈固定 100%，再乘子弹大小
            int count = WeaponsPlugin.MadmanPointCount(maxRadius, explosionRadius * scale, spread);
            float step = Mathf.PI * 2f / Mathf.Max(1, count);
            for (int i = 0; i < count; i++)
            {
                float angle = i * step;
                Vector2 pos = origin + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * maxRadius;
                WeaponsPlugin.SpawnMadmanExplosionAt(pos, origin, maxRadius, baseDamage, scale);
            }
            WeaponsPlugin.PlayExplosionSound();
        }
    }
}
