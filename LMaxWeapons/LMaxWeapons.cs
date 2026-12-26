using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using flanne;
using flanne.PerkSystem;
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
    //   - 子弹外形是「尾部更长的菱形」：运行时生成的风筝形（前尖短、尾尖长）贴图，替换掉原版圆形子弹贴图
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
    // 实现方式：不落盘改游戏资产。标题界面加载后，在内存里克隆原版枪数据/模型/子弹/爆炸预制体，拼一把新枪，
    // 并往选枪菜单（GunMenu）末尾追加一个条目；进局时原版 Gun.LoadGun 会照常加载它。
    // 另外：原版 20 级会进「枪械进化」菜单（GunEvoMenuState.GenerateEvolutions 固定抽 3 个进化，空列表会越界），
    // 所以这里给新枪配了 3 个自己的进化（只改属性、gunData 为空 → 不会把枪换回原版枪），避免 20 级崩。
    [BepInPlugin(GUID, PluginName, Version)]
    public class WeaponsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.weapons";
        public const string PluginName = "LMax Weapons";
        public const string Version = "1.0.3";

        // ---------------- 枪身贴图（手绘 PNG 嵌入资源） ----------------
        const string SniperTextureResource = "LMaxWeapons.ExplosiveSniperRifle.png";   // .csproj 里 EmbeddedResource 的 LogicalName
        const float SniperPixelsPerUnit = 16f;             // 16 PPU：每像素 1/16 世界单位，和原版枪贴图（16×16 @16PPU）的单像素大小一致；32×9 → 2.0×0.5625 世界单位
        const byte GripMarkerR = 0x33, GripMarkerG = 0x33, GripMarkerB = 0x33;       // #333333 = 手握位置锚点像素
        const byte MuzzleMarkerR = 0x2D, MuzzleMarkerG = 0x2D, MuzzleMarkerB = 0x2D; // #2D2D2D = 枪口位置锚点像素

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

        // 本地化 key（运行时往 LocalizationSystem 的所有语言字典里塞文本，不动磁盘上的 csv）
        const string KeyName = "lmax_weapon_sniper_name";
        const string KeyDesc = "lmax_weapon_sniper_desc";
        const string KeyEvoSpeed = "lmax_weapon_sniper_evo_speed";
        const string KeyEvoDamage = "lmax_weapon_sniper_evo_damage";
        const string KeyEvoPierce = "lmax_weapon_sniper_evo_pierce";

        internal static GunData SniperGun;                       // 运行时拼出来的新枪（全进程唯一，跨标题场景复用）
        internal static GunData CrossbowGun;                     // 原版十字弩的数据（抄弹速用）
        internal static GunData RevolverGun;                     // 原版左轮的数据（克隆底子）
        internal static GunData GrenadeGun;                      // 原版榴弹发射器的数据（抄爆炸预制体/音效/震屏）
        internal static Sprite SniperIcon;                       // 新枪图标/枪身贴图（手绘 PNG 嵌入资源生成，32×9，pivot 在握持像素）
        internal static Vector2 SniperMuzzleOffset;              // 枪口像素相对握持像素的世界坐标偏移（未旋转的局部空间，Firepoint 用）
        internal static GameObject ExplosionPrefab;              // 克隆自原版榴弹爆炸的爆炸预制体
        internal static ExplosionShake2D ExplosionShaker;        // 爆炸震屏（原版榴弹子弹上的组件，直接借用）
        internal static SoundEffectSO ExplosionSound;            // 爆炸音效（原版榴弹的 soundFX）
        internal static bool Built;                              // 是否已经拼好整套资源
        static bool localizationPatched;                         // 本地化补丁是否已挂（只需一次）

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
            Logger.LogMessage("[LMaxWeapons] Awake — 爆炸狙击枪 armed");
        }

        // ====================================================================================
        // 一、组装新枪（只在第一次进标题界面时跑一次；资源都放 DontDestroyOnLoad 物体上跨场景保留）
        // ====================================================================================
        internal static void EnsureBuilt()
        {
            if (Built) return;
            try
            {
                GunData revolver = null, crossbow = null, grenade = null;
                foreach (var g in Resources.FindObjectsOfTypeAll<GunData>())
                {
                    if (g == null) continue;
                    if (g.name == "RevolverData") revolver = g;
                    else if (g.name == "CrossbowData") crossbow = g;
                    else if (g.name == "GrenadeLauncherData") grenade = g;
                }
                if (revolver == null || crossbow == null || grenade == null)
                {
                    Log?.LogWarning("[LMaxWeapons] 标题界面没找齐原版枪数据（RevolverData/CrossbowData/GrenadeLauncherData），下次场景加载再试");
                    return;
                }

                RevolverGun = revolver;
                CrossbowGun = crossbow;
                GrenadeGun = grenade;

                // 1) 两张运行时贴图：嵌入资源里的手绘枪身 PNG（32×9）+ 代码生成的风筝形子弹
                // （枪贴图加载时会顺带算出握持 pivot 和枪口偏移 SniperMuzzleOffset）
                SniperIcon = LoadSniperSpriteFromResource();
                Sprite bulletSprite = BuildKiteBulletSprite();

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
                    }
                }
                if (ExplosionPrefab == null)
                    Log?.LogWarning("[LMaxWeapons] 没拿到原版榴弹的爆炸预制体，命中爆炸会没有视觉效果");

                // 3) 克隆左轮模型 → 换掉动画器/贴图/开火点，做成狙击枪模型
                GameObject model = BuildSniperModel(revolver.model);

                // 4) 克隆左轮子弹 → 换子弹贴图（尾部更长的菱形）+ 挂标记组件（命中爆炸补丁靠它认人）
                GameObject bullet = BuildSniperBullet(revolver.bullet, bulletSprite);

                // 5) 本地化文本（枪名 / 描述 / 3 个进化名）
                RegisterLocalization();

                // 6) 3 个进化（20 级枪械进化菜单用；只加属性，不换枪）
                var evos = new List<GunEvolution>
                {
                    MakeEvolution(KeyEvoSpeed, "LMaxSniperEvo_Speed",
                        new StatChange { type = StatType.ProjectileSpeed, isFlatMod = false, value = 0.5f }),   // 弹速 +50%（顺带按特性抬伤害）
                    MakeEvolution(KeyEvoDamage, "LMaxSniperEvo_Damage",
                        new StatChange { type = StatType.BulletDamage, isFlatMod = false, value = 0.5f }),      // 伤害 +50%
                    MakeEvolution(KeyEvoPierce, "LMaxSniperEvo_Pierce",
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
                gun.gunEvolutions = evos;

                SniperGun = gun;
                Built = true;
                Log?.LogMessage("[LMaxWeapons] 爆炸狙击枪组装完成：damage=" + gun.damage + " speed=" + gun.projectileSpeed + " ammo=" + gun.maxAmmo + " pierce=" + gun.piercing);
            }
            catch (Exception e)
            {
                Log?.LogError("[LMaxWeapons] 组装爆炸狙击枪失败: " + e);
            }
        }

        // 从嵌入资源读取手绘枪身 PNG（Assets/ExplosiveSniperRifle.png，32×9）并生成 Sprite：
        // - 纹理用 Point 采样（像素画不发虚）
        // - 自动扫描像素找两个锚点：手握像素 #333333 作为 Sprite 的 pivot（旋转中心/挂点），
        //   枪口像素 #2D2D2D 相对手握像素的偏移存进 SniperMuzzleOffset（给 Firepoint 用）
        // - 换图时只要保留这两个颜色标记，位置会自动跟着变，不需要改代码
        static Sprite LoadSniperSpriteFromResource()
        {
            byte[] bytes = null;
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream(SniperTextureResource))
            {
                if (stream != null)
                {
                    bytes = new byte[stream.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = stream.Read(bytes, offset, bytes.Length - offset);
                        if (read <= 0) break;
                        offset += read;
                    }
                }
            }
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

        // 「尾部更长的菱形」子弹贴图：白色（颜色由 SpriteRenderer.color 上色，跟原版子弹一样吃奶油色），
        // 形状是风筝形：右端是短尖（弹头），左端是长尖（尾巴），最宽处靠前 → 尾段明显比头段长。
        static Sprite BuildKiteBulletSprite()
        {
            const int W = 128, H = 48;
            float cy = (H - 1) * 0.5f;
            float xWide = (W - 1) * 0.64f;   // 最宽处的 x：0.64 → 尾长 ≈ 81px、头长 ≈ 46px（尾巴更长）
            var px = new Color32[W * H];
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    // 顶点：尾尖(0, cy) / 上下角(xWide, 0 和 H-1) / 前尖(W-1, cy)
                    float half = x <= xWide ? cy * (x / xWide) : cy * ((W - 1 - x) / (W - 1 - xWide));
                    float d = Mathf.Abs(y - cy) - half;      // <= 0 在形状内
                    float a = Mathf.Clamp01(0.5f - d);       // 1px 抗锯齿边缘
                    px[y * W + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, false) { name = "T_ExplosiveSniperBullet", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            tex.SetPixels32(px);
            tex.Apply(false, false);
            // 64 PPU → 2 x 0.75 世界单位；原版子弹 Sprite 子节点 localScale=0.1 → 实际 0.2 x 0.075，长度和原版圆形子弹直径相同（0.2）
            var spr = Sprite.Create(tex, new Rect(0, 0, W, H), new Vector2(0.5f, 0.5f), 64f);
            spr.name = "T_ExplosiveSniperBullet";
            return spr;
        }

        // 克隆左轮模型：去掉 Animator（否则开枪动画会把贴图换回左轮帧），枪身换成手绘狙击枪贴图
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
            if (anim != null) UnityEngine.Object.Destroy(anim);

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

        // 克隆左轮子弹：换 Sprite 贴图 + 挂 SniperBulletMarker 标记
        // 同样保持 SetActive(false) 当模板，避免子弹克隆体粘在场景原点；对象池（ObjectPooler）克隆池对象时会自己 SetActive(false) 管理激活。
        static GameObject BuildSniperBullet(GameObject revolverBullet, Sprite kiteSprite)
        {
            var go = UnityEngine.Object.Instantiate(revolverBullet);
            go.name = "PF_ExplosiveSniperProjectile";   // ObjectPooler 的 tag 直接用 bullet.name，必须唯一
            UnityEngine.Object.DontDestroyOnLoad(go);

            var spriteT = go.transform.Find("Sprite");
            if (spriteT != null)
            {
                var sr = spriteT.GetComponent<SpriteRenderer>();
                if (sr != null) sr.sprite = kiteSprite;   // 颜色保持原版子弹的奶油色
            }
            go.AddComponent<SniperBulletMarker>();
            go.SetActive(false);   // 模板隐藏；池对象由 ObjectPooler 克隆并在发射时激活
            return go;
        }

        // 造一个 GunEvolution：icon 用新枪图标，nameStrID 走本地化 key，statChanges 给进化效果，effects 空数组，gunData 留空（不换枪）
        static GunEvolution MakeEvolution(string nameKey, string assetName, params StatChange[] changes)
        {
            var evo = ScriptableObject.CreateInstance<GunEvolution>();
            evo.name = assetName;
            evo.icon = SniperIcon;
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
                if (!Built || SniperGun == null) return;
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

                // 已经注入过（同一次标题场景里重复调用）就不重复加
                var defaultDataField = FindField(typeof(DataUI<GunData>), "defaultData");
                int templateIndex = -1;
                for (int i = 0; i < entries.Count; i++)
                {
                    var comp = entries[i] as Component;
                    var ui = comp != null ? comp.GetComponent<GunIconUI>() : null;
                    if (ui == null) continue;
                    var dd = defaultDataField?.GetValue(ui) as GunData;
                    if (dd == SniperGun) return;                 // 已经有我们的条目了
                    if (dd == CrossbowGun) templateIndex = i;    // 优先克隆已解锁的十字弩条目
                }
                if (templateIndex < 0) templateIndex = 0;        // 兜底克隆第一个（左轮）

                var templateComp = entries[templateIndex] as Component;
                if (templateComp == null) return;
                Transform buttons = gm.transform.Find("Buttons");
                if (buttons == null) buttons = gm.transform;

                // 克隆条目（Instantiate 会立刻跑 Awake：ButtonExtension 自己绑好 Button.onClick，GunIconUI 先拿默认数据）
                GameObject clone = UnityEngine.Object.Instantiate(templateComp.gameObject);
                clone.name = "ExplosiveSniper";
                clone.transform.SetParent(buttons, false);
                clone.transform.SetAsLastSibling();
                clone.SetActive(true);

                // 解锁价格 5000：保留克隆来的 Unlockable，改价格并把组件挂进 gunUnlocker.unlockables，
                // 之后原版 InitState 的 LoadData 会按存档数组把新槽位设成锁定（锁图标 + Unlock 5000 按钮）；
                // 点击按钮走原版 UnlockWithPoints() 真实扣 5000 点解锁，Save() 时新槽位一起写进存档持久化。
                var unlockable = clone.GetComponent<Unlockable>();
                if (unlockable != null)
                {
                    var costField = FindField(typeof(Unlockable), "unlockCost");
                    costField?.SetValue(unlockable, SniperUnlockCost);
                    var costTmpField = FindField(typeof(Unlockable), "unlockCostTMP");
                    var costTmp = costTmpField?.GetValue(unlockable) as TMP_Text;
                    if (costTmp != null) costTmp.text = "Unlock<br>" + SniperUnlockCost;   // 跟原版 Unlockable.Awake 的文本格式一致
                    RegisterGunUnlockable(tsc, unlockable);
                }
                else Log?.LogWarning("[LMaxWeapons] 克隆条目上没有 Unlockable，无法设置 5000 解锁价格");

                // 去掉克隆来的「战绩」子物体（原本显示的是十字弩的通关记录，对不上新枪）
                // 先 SetActive(false) 立即隐藏，再 Destroy 销毁（不等帧末，避免残留 15 战绩字样）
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
                        loadoutImg.sprite = SniperIcon;
                        loadoutImg.color = Color.white;
                        // 选枪格子的 RectTransform 是正方形，32×9 的枪图直接拉伸会被压成方块糊成一片；
                        // type = Simple + preserveAspect = true 即 UI 的「保持宽高比 / 适应」：在格子内等比缩放居中显示，不再拉伸变形
                        loadoutImg.type = Image.Type.Simple;
                        loadoutImg.preserveAspect = true;
                    }
                }

                // 把条目的数据换成新枪
                var gunIconUI = clone.GetComponent<GunIconUI>();
                if (gunIconUI != null)
                {
                    defaultDataField?.SetValue(gunIconUI, SniperGun);
                    gunIconUI.Set(SniperGun);
                    dataUIs.Add(gunIconUI);
                }
                var buttonExt = clone.GetComponent<ButtonExtension>();
                if (buttonExt != null) entries.Add(buttonExt);

                // 新条目下标（只用于日志；选枪菜单本身不把选枪下标写进 PlayerPrefs，无需做下标恢复）
                int newIndex = entries.Count - 1;

                Log?.LogMessage("[LMaxWeapons] 已把「爆炸狙击枪」注入选枪菜单，条目下标 " + newIndex + "，共 " + entries.Count + " 把枪");
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 注入选枪菜单失败: " + e);
            }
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

        // 每个场景加载后都把爆炸预制体注册进对象池（ObjectPooler.AddObject 遇到同名 tag 会直接 return，幂等）
        internal static void EnsureExplosionPool()
        {
            try
            {
                if (ExplosionPrefab == null) return;
                var op = ObjectPooler.SharedInstance;
                if (op == null) return;
                op.AddObject(ExplosionPrefab.name, ExplosionPrefab, 50, true);
            }
            catch (Exception e)
            {
                Log?.LogWarning("[LMaxWeapons] 注册爆炸对象池失败: " + e);
            }
        }

        // ====================================================================================
        // 三、命中爆炸：原版 Projectile.OnCollisionEnter2D 结算完直伤后，给我们的子弹补一次爆炸
        //     （复刻 ExplosiveProjectile.SpawnExplosive：拿池里的爆炸物体，设伤害=子弹当前伤害、
        //      位置=子弹当前位置、缩放=子弹大小，激活，震屏 + 音效 + ProjExplodeEvent 通知）
        // ====================================================================================
        internal static void SpawnExplosion(Projectile proj)
        {
            if (proj == null || ExplosionPrefab == null) return;
            var op = ObjectPooler.SharedInstance;
            if (op == null) return;
            op.AddObject(ExplosionPrefab.name, ExplosionPrefab, 50, true);   // 幂等；兼容对象池随场景重建
            var go = op.GetPooledObject(ExplosionPrefab.name);
            if (go == null) return;

            var harmful = go.GetComponent<Harmful>();
            if (harmful != null) harmful.damageAmount = Mathf.FloorToInt(proj.damage);

            float s = proj.transform.localScale.x;
            if (s <= 0f) s = 1f;
            go.transform.position = proj.transform.position;
            go.transform.localScale = new Vector3(s, s, 1f);
            go.SetActive(true);

            if (ExplosionShaker != null) ExplosionShaker.Shake();
            if (ExplosionSound != null) ExplosionSound.Play(null);
            if (!proj.isSecondary) NotificationExtensions.PostNotification(proj, ExplosiveProjectile.ProjExplodeEvent);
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

    // 补丁 3：Gun.LoadGun 加载新枪时，临时激活隐藏的模型模板。
    // 原因：新枪模板平时 SetActive(false) 藏起来（否则克隆体会粘在场景原点显示）；
    // 但 LoadGun 内部是 Instantiate(model) 后立刻 GetComponentsInChildren<Shooter>()（默认不含未激活对象），
    // 模板不激活会导致克隆体也是 inactive、Shooter 列表为空 → 开不了枪。
    // 所以前置激活模板（Instantiate 出来的克隆体因此 active），后置立刻把模板藏回 inactive；克隆体已经独立留在玩家手上。
    // 参数名 gunToLoad 必须和原版 Gun.LoadGun(GunData gunToLoad) 一致。
    internal static class GunLoadTemplatePatch
    {
        public static void Prefix(GunData gunToLoad)
        {
            try
            {
                if (gunToLoad == null || !ReferenceEquals(gunToLoad, WeaponsPlugin.SniperGun)) return;
                if (WeaponsPlugin.SniperGun != null && WeaponsPlugin.SniperGun.model != null)
                    WeaponsPlugin.SniperGun.model.SetActive(true);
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
                if (gunToLoad == null || !ReferenceEquals(gunToLoad, WeaponsPlugin.SniperGun)) return;
                if (WeaponsPlugin.SniperGun != null && WeaponsPlugin.SniperGun.model != null)
                    WeaponsPlugin.SniperGun.model.SetActive(false);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxWeapons] GunLoadTemplatePatch.Postfix failed: " + e);
            }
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
}
