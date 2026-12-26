using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using HarmonyLib;
using flanne;
using flanne.UIExtensions;
using GunMenu = flanne.UI.GunMenu;
using MenuBase = flanne.UIExtensions.Menu;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LMaxArsenal
{
    [BepInPlugin(GUID, "LMax Arsenal", "2.1.5")]
    public class ArsenalPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.arsenal";

        internal void Awake()
        {
            new Harmony(GUID).PatchAll();
            Logger.LogMessage("[LMaxArsenal] Awake — 5 guns + 升级图鉴 armed");
        }

        internal void Update()
        {
            // 游戏构建层关闭了旧输入管理器（disableOldInputManagerSupport），必须走新 Input System
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.f1Key.wasPressedThisFrame) CodexUI.Toggle();
        }
    }

    // ============ 像素画工坊：程序化画弹体与图标 ============

    internal static class PixelArt
    {
        internal delegate Color32 Px(int x, int y, int w, int h);

        internal static Sprite Make(int w, int h, Px f, float ppu = 32f)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point
            };
            var buf = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    buf[y * w + x] = f(x, y, w, h);
            tex.SetPixels32(buf);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), ppu);
        }

        static Color32 C(byte r, byte g, byte b, byte a = 255) => new Color32(r, g, b, a);
        static Color32 Mix(Color32 a, Color32 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Color32(
                (byte)(a.r + (b.r - a.r) * t),
                (byte)(a.g + (b.g - a.g) * t),
                (byte)(a.b + (b.b - a.b) * t),
                (byte)(a.a + (b.a - a.a) * t));
        }

        // —— 火球（炼狱弹体）：径向橙黄，热核白心
        internal static Sprite FireOrb() => Make(13, 13, (x, y, w, h) =>
        {
            float d = Dist(x, y, w, h);
            if (d > 0.52f) return C(0, 0, 0, 0);
            if (d < 0.18f) return C(255, 240, 170);
            if (d < 0.34f) return C(255, 150, 40);
            if (d < 0.46f) return C(200, 70, 25);
            return C(120, 30, 20, 170);
        });

        // —— 轨道弹（贯日）：青色长条，亮芯拖尾
        internal static Sprite RailBolt() => Make(18, 6, (x, y, w, h) =>
        {
            if (y < 1 || y > 4) return C(0, 0, 0, 0);
            float tip = x / (float)w;
            Color core = Mix(C(220, 255, 255), C(60, 200, 255), tip);
            if (y == 2 || y == 3) return core;
            return Mix(C(90, 180, 255, 200), C(30, 90, 200, 60), tip);
        });

        // —— 回旋镖（轮回锯）：黄色新月
        internal static Sprite Boomerang() => Make(13, 13, (x, y, w, h) =>
        {
            float d = Dist(x, y, w, h);
            if (d > 0.50f || d < 0.30f) return C(0, 0, 0, 0);
            if (y > h * 0.55f) return C(0, 0, 0, 0);   // 下半镂空 → 月牙
            if (d < 0.37f) return C(255, 235, 120);
            return C(210, 160, 30);
        });

        // —— 毒针（万刺）：细绿飞针
        internal static Sprite Needle() => Make(14, 5, (x, y, w, h) =>
        {
            if (y != 2 && x > 2) return C(0, 0, 0, 0);
            if (x < 2) return C(190, 255, 150);        // 亮头
            return C(60, 200, 90);
        });

        // —— 集束弹（审判）：紫色圆弹＋弹带
        internal static Sprite Mirv() => Make(12, 12, (x, y, w, h) =>
        {
            float d = Dist(x, y, w, h);
            if (d > 0.48f) return C(0, 0, 0, 0);
            if (y == h / 2 || x == w / 2)
                return d > 0.38f ? C(60, 30, 90) : C(170, 110, 220); // 十字弹带
            if (d < 0.16f) return C(235, 200, 255);
            return Mix(C(150, 90, 220), C(90, 40, 150), d * 2f);
        });

        // —— 菜单图标：黑底铭牌＋弹体艺术居中放大
        internal static Sprite Icon(Sprite bulletArt, Color32 tint) => Make(24, 24, (x, y, w, h) =>
        {
            bool edge = x == 0 || y == 0 || x == w - 1 || y == h - 1;
            if (edge) return tint;
            if (x < 2 || y < 2 || x > w - 3 || y > h - 3) return C(20, 18, 26);
            // 居中 16x16 区域重画弹体（把弹体函数再调一遍会耦合，这里直接缩放贴弹体贴图）
            return C(15, 14, 20);
        });

        static float Dist(int x, int y, int w, int h)
        {
            float dx = x - (w - 1) * 0.5f, dy = y - (h - 1) * 0.5f;
            float m = Mathf.Max(w, h) * 0.5f;
            return Mathf.Sqrt(dx * dx + dy * dy) / m;
        }
    }

    // ============ 五个自造弹体行为 ============

    // 炼狱火球：命中溅射（半径内其他敌人受60%伤）
    internal class FireOrbProjectile : Projectile
    {
        protected override void OnCollisionEnter2D(Collision2D other)
        {
            var h = other.gameObject.GetComponent<Health>();
            if (h != null) Splash(transform.position, damage * 0.6f, h);
            base.OnCollisionEnter2D(other);
        }

        internal static void Splash(Vector2 at, float dmg, Health exclude)
        {
            foreach (var col in Physics2D.OverlapCircleAll(at, 1.4f))
            {
                var hh = col.GetComponent<Health>();
                if (hh == null || hh == exclude || col.GetComponent<AIComponent>() == null) continue;
                hh.HPChange(-Mathf.FloorToInt(dmg));
            }
        }
    }

    // 贯日轨道弹：命中连锁闪电（最近敌人受50%伤＋一道闪光线）
    internal class RailProjectile : Projectile
    {
        protected override void OnCollisionEnter2D(Collision2D other)
        {
            base.OnCollisionEnter2D(other);
            var ai = other.gameObject.GetComponent<AIComponent>();
            if (ai == null) return;
            var next = EnemyFinder.GetClosestEnemy(other.transform.position, ai);
            if (next == null) return;
            var nh = next.GetComponent<Health>();
            if (nh != null) nh.HPChange(-Mathf.FloorToInt(damage * 0.5f));
            LightningLine(transform.position, next.transform.position);
        }

        internal static void LightningLine(Vector3 a, Vector3 b)
        {
            var go = new GameObject("LMaxZap");
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 2; lr.SetPosition(0, a); lr.SetPosition(1, b);
            lr.startWidth = 0.09f; lr.endWidth = 0.03f;
            lr.material = new Material(Shader.Find("Sprites/Default"));
            lr.startColor = new Color(0.5f, 0.9f, 1f, 0.95f);
            lr.endColor = new Color(0.2f, 0.5f, 1f, 0.1f);
            lr.sortingOrder = 60;
            UnityEngine.Object.Destroy(go, 0.12f);
        }
    }

    // 回旋镖：0.55秒后掉头追玩家，回程加穿透，回到手上消失
    internal class BoomerangProjectile : Projectile
    {
        private bool _returning;
        private float _age;
        private float _speed = -1f;

        private void Update()
        {
            _age += Time.deltaTime;
            if (isSecondary) return;
            if (!_returning && _age > 0.55f)
            {
                _returning = true;
                piercing += 2;                       // 回程加穿透：双程收割
                if (_speed < 0f) _speed = vector.magnitude;
            }
            if (_returning && owner != null)
            {
                var to = (Vector2)(owner.transform.position) - (Vector2)transform.position;
                if (to.magnitude < 0.6f) { gameObject.SetActive(false); return; }
                vector = to.normalized * (_speed < 0f ? 10f : _speed);
                angle = Mathf.Atan2(to.y, to.x) * 57.29578f;
            }
        }
    }

    // 万刺分裂弹：0.35秒后一分为三（子弹不再分）
    internal class SplitterProjectile : Projectile
    {
        private bool _split;
        private float _age;

        private void Update()
        {
            if (isSecondary) return;
            if (_split) return;
            _age += Time.deltaTime;
            if (_age < 0.35f) return;
            _split = true;
            if (ProjectileFactory.SharedInstance == null) return;

            var recipe = new ProjectileRecipe
            {
                objectPoolTag = gameObject.name,
                damage = damage * 0.45f,
                projectileSpeed = vector.magnitude,
                size = 0.8f,
                knockback = 2f,
                bounce = 0,
                piercing = 0,
                owner = owner,
            };
            float baseA = Mathf.Atan2(vector.y, vector.x) * 57.29578f;
            for (int k = -1; k <= 1; k++)
            {
                float a = (baseA + k * 28f) * 0.01745329f;
                var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                ProjectileFactory.SharedInstance.SpawnProjectile(recipe, dir, transform.position, 1f, true);
            }
            gameObject.SetActive(false);
        }
    }

    // 审判集束弹：飞行半秒空爆——本体AOE＋六向子弹药
    internal class MirvProjectile : Projectile
    {
        private bool _burst;
        private float _age;

        private void Update()
        {
            if (isSecondary) return;
            if (_burst) return;
            _age += Time.deltaTime;
            if (_age < 0.5f) return;
            Detonate();
        }

        protected override void OnCollisionEnter2D(Collision2D other)
        {
            if (isSecondary) { base.OnCollisionEnter2D(other); return; }
            Detonate();
            base.OnCollisionEnter2D(other);
        }

        private void Detonate()
        {
            if (_burst) return;
            _burst = true;
            FireOrbProjectile.Splash(transform.position, damage * 0.8f, null);

            if (ProjectileFactory.SharedInstance != null)
            {
                var recipe = new ProjectileRecipe
                {
                    objectPoolTag = gameObject.name,
                    damage = damage * 0.4f,
                    projectileSpeed = 9f,
                    size = 0.7f,
                    knockback = 2f,
                    bounce = 0,
                    piercing = 0,
                    owner = owner,
                };
                for (int k = 0; k < 6; k++)
                {
                    float a = k * 60f * 0.01745329f;
                    var dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    ProjectileFactory.SharedInstance.SpawnProjectile(recipe, dir, transform.position, 1f, true);
                }
            }
            gameObject.SetActive(false);
        }
    }

    // ============ 枪械定义与制造 ============

    internal class GunDef
    {
        public string DonorName;
        public string DisplayName;
        public string Desc;
        public System.Type BulletType;
        public Func<Sprite> BulletArt;
        public Color32 IconTint;
        public Func<GunData, GunData> Sculpt;
    }

    internal static class Arsenal
    {
        internal static readonly List<GunDef> Defs = new List<GunDef>
        {
            new GunDef {
                DonorName = "FlameCannon", BulletType = typeof(FireOrbProjectile), BulletArt = PixelArt.FireOrb,
                DisplayName = "炼狱 · 火球霰弹炮",
                Desc = "自造火球弹体：命中即溅射，弹跳6次在怪堆里滚烧。<br>滚雪球：溅射+弹跳=命中事件密度爆炸，燃烧流成型。",
                IconTint = new Color32(255, 115, 64, 255),
                Sculpt = t => { t.damage *= 0.4f; t.numOfProjectiles = 6; t.spread *= 2.2f;
                                t.inaccuracy *= 1.5f; t.shotCooldown *= 1.4f; t.maxAmmo = Mathf.Max(4, t.maxAmmo / 2);
                                t.reloadDuration *= 1.2f; t.knockback *= 1.5f; t.bounce += 6; return t; }
            },
            new GunDef {
                DonorName = "Crossbow", BulletType = typeof(RailProjectile), BulletArt = PixelArt.RailBolt,
                DisplayName = "贯日 · 连闪轨道弩",
                Desc = "自造轨道弹体：伤害x3.5、穿透+8、命中后闪电连锁最近敌人。<br>滚雪球：每炮连锁命中事件翻倍，穿透流永动机。",
                IconTint = new Color32(77, 217, 255, 255),
                Sculpt = t => { t.damage *= 3.5f; t.numOfProjectiles = 1; t.projectileSpeed *= 3f;
                                t.piercing += 8; t.inaccuracy *= 0.05f; t.shotCooldown *= 2.2f;
                                t.spread *= 0.5f; return t; }
            },
            new GunDef {
                DonorName = "Pistol", BulletType = typeof(BoomerangProjectile), BulletArt = PixelArt.Boomerang,
                DisplayName = "轮回 · 双刃回旋锯",
                Desc = "自造回旋镖弹体：飞出0.55秒后掉头飞回，去程穿怪回程收割（回程穿透+2）。<br>滚雪球：双倍弹数词条=满场飞锯，窄道神。",
                IconTint = new Color32(255, 235, 120, 255),
                Sculpt = t => { t.damage *= 1.2f; t.numOfProjectiles = 2; t.shotCooldown *= 1.2f;
                                t.projectileSpeed *= 1.1f; t.inaccuracy *= 1.2f; t.piercing += 1; return t; }
            },
            new GunDef {
                DonorName = "SporeGun", BulletType = typeof(SplitterProjectile), BulletArt = PixelArt.Needle,
                DisplayName = "万刺 · 分裂蜂针",
                Desc = "自造分裂弹体：飞行0.35秒后一分为三，远近双射程。<br>滚雪球：射速快+中途分裂=命中事件三层喂词条引擎。",
                IconTint = new Color32(154, 255, 120, 255),
                Sculpt = t => { t.damage *= 0.5f; t.numOfProjectiles = 3; t.shotCooldown *= 0.55f;
                                t.spread *= 1.6f; t.maxAmmo = (int)(t.maxAmmo * 1.5f); return t; }
            },
            new GunDef {
                DonorName = "GrenadeLauncher", BulletType = typeof(MirvProjectile), BulletArt = PixelArt.Mirv,
                DisplayName = "审判 · 空爆集束炮",
                Desc = "自造集束弹体：飞行半秒在怪头顶空爆——本体AOE+六向子弹药。<br>滚雪球：一次开火七个爆炸事件，爆炸流词条吃满。",
                IconTint = new Color32(191, 141, 255, 255),
                Sculpt = t => { t.damage *= 1.2f; t.shotCooldown *= 0.9f;
                                t.maxAmmo = Mathf.Max(3, (int)(t.maxAmmo * 0.6f)); return t; }
            },
        };

        internal static List<GunData> Built;
        internal static bool BuiltOk;

        internal static void BuildGuns(List<GunData> templates)
        {
            Built = new List<GunData>(new GunData[Defs.Count]);
            for (int i = 0; i < Defs.Count; i++)
            {
                var def = Defs[i];
                GunData donor = templates.FirstOrDefault(g => ((UnityEngine.Object)g).name.Contains(def.DonorName))
                                ?? templates[0];

                var gun = UnityEngine.ScriptableObject.CreateInstance<GunData>();
                gun.name = "LMaxGun_" + i + "_" + def.DonorName;

                // 肉体借捐枪：枪模/音效/进化链（屏幕上的小把手）——弹体、行为、外观全是自造
                gun.model = donor.model;
                gun.gunshotSFX = donor.gunshotSFX;
                gun.reloadSFXOverride = donor.reloadSFXOverride;
                gun.isSummonGun = false;
                gun.disableManualReload = false;
                gun.gunEvolutions = donor.gunEvolutions == null
                                        ? new List<GunEvolution>()
                                        : new List<GunEvolution>(donor.gunEvolutions);

                // 数值底子抄捐枪再重刻
                gun.damage = donor.damage; gun.shotCooldown = donor.shotCooldown;
                gun.maxAmmo = donor.maxAmmo; gun.reloadDuration = donor.reloadDuration;
                gun.numOfProjectiles = donor.numOfProjectiles; gun.spread = donor.spread;
                gun.knockback = donor.knockback; gun.projectileSpeed = donor.projectileSpeed;
                gun.bounce = donor.bounce; gun.piercing = donor.piercing; gun.inaccuracy = donor.inaccuracy;
                gun = def.Sculpt(gun);

                // 自造弹体＋自绘图标（所见即所射：图标=弹体本体画）
                gun.bullet = BulletFactory.Build(def, donor);
                gun.icon = def.BulletArt();

                gun.nameStringID = new LocalizedString(def.DisplayName);
                gun.descriptionStringID = new LocalizedString(def.Desc);

                Built[i] = gun;
            }
            BuiltOk = true;
        }

        static Sprite BulletIcon(GunDef def)
        {
            var s = def.BulletArt();
            // 弹体画放大一档当图标：再画一遍大图
            return def.BulletArt();
        }
    }

    // ============ 运行时弹体工厂 ============

    internal static class BulletFactory
    {
        internal static GameObject Build(GunDef def, GunData donor)
        {
            var go = new GameObject("LMaxBullet_" + def.DonorName);
            go.SetActive(false);

            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = def.BulletArt();
            sr.sortingOrder = 20;

            var rb = go.AddComponent<Rigidbody2D>();
            var donorBullet = donor != null ? donor.bullet : null;
            var dRb = donorBullet != null ? donorBullet.GetComponent<Rigidbody2D>() : null;
            if (dRb != null)
            {
                rb.gravityScale = dRb.gravityScale;
                rb.bodyType = dRb.bodyType;
                rb.collisionDetectionMode = dRb.collisionDetectionMode;
                rb.mass = dRb.mass;
                rb.drag = dRb.drag;
                rb.angularDrag = dRb.angularDrag;
                rb.constraints = dRb.constraints;
            }
            else { rb.gravityScale = 0f; rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous; }

            var col = go.AddComponent<CircleCollider2D>();
            col.radius = 0.14f;
            if (donorBullet != null)
            {
                go.layer = donorBullet.layer;
                go.tag = donorBullet.tag;
                var dSr = donorBullet.GetComponent<SpriteRenderer>();
                if (dSr != null) { sr.sortingLayerID = dSr.sortingLayerID; sr.sortingOrder = dSr.sortingOrder; }
            }

            var move = go.AddComponent<MoveComponent2D>();
            move.Rb = rb;
            move.rotateTowardsMove = false;
            var kb = go.AddComponent<Knockback>();

            var proj = (Projectile)go.AddComponent(def.BulletType);
            AccessTools.Field(typeof(Projectile), "rb").SetValue(proj, rb);
            AccessTools.Field(typeof(Projectile), "kb").SetValue(proj, kb);
            AccessTools.Field(typeof(Projectile), "move").SetValue(proj, move);
            AccessTools.Field(typeof(Projectile), "trail").SetValue(proj, null);

            go.SetActive(false);
            return go;
        }
    }

    // ============ 菜单注入器 ============

    [HarmonyPatch]
    internal static class MenuShowInjector
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(MenuBase), "Show");

        static GunMenu _lastMenu;

        static void Prefix(object __instance)
        {
            var menu = __instance as GunMenu;
            if (menu == null || _lastMenu == menu) return;
            _lastMenu = menu;
            Inject(menu);
        }

        static void Inject(GunMenu menu)
        {
            try
            {
                var entries = (List<ButtonExtension>)AccessTools.Field(typeof(MenuBase), "entries").GetValue(menu);
                var dataUIs = (List<DataUI<GunData>>)AccessTools.Field(typeof(DataListMenu<GunData>), "dataUIs").GetValue(menu);
                if (entries == null || dataUIs == null || entries.Count == 0) return;

                var templates = dataUIs.Select(d => d.data).Where(d => d != null).ToList();
                if (templates.Count == 0) return;

                if (!Arsenal.BuiltOk) Arsenal.BuildGuns(templates);

                ButtonExtension parent = null;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (e == null || !e.gameObject.activeSelf) continue;
                    var un = e.GetComponent<Unlockable>();
                    if (un != null && un.IsLocked) continue;
                    parent = e; break;
                }
                if (parent == null) parent = entries[0];

                for (int i = 0; i < Arsenal.Built.Count; i++)
                {
                    var gun = Arsenal.Built[i];
                    var cardGo = UnityEngine.Object.Instantiate(parent.gameObject, parent.transform.parent);
                    cardGo.name = "LMaxGunCard_" + i;

                    foreach (var dui in cardGo.GetComponentsInChildren<DataUI<GunData>>(true))
                    {
                        AccessTools.Field(typeof(DataUI<GunData>), "defaultData").SetValue(dui, gun);
                        dui.Set(gun);
                    }

                    var un = cardGo.GetComponent<Unlockable>();
                    if (un != null)
                    {
                        var img = (Image)AccessTools.Field(typeof(Unlockable), "targetSprite").GetValue(un);
                        if (img != null) img.sprite = gun.icon;
                    }

                    entries.Add(cardGo.GetComponent<ButtonExtension>());
                    dataUIs.Add(cardGo.GetComponent<DataUI<GunData>>());
                }

                EnsureSaveArraySize(entries.Count);
                Debug.Log("[LMaxArsenal] injected 5 custom guns (total=" + entries.Count + ")");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxArsenal] inject failed: " + e);
            }
        }

        internal static void EnsureSaveArraySize(int totalGuns)
        {
            try
            {
                if (SaveSystem.data == null) return;
                var arr = SaveSystem.data.gunHighestClear;
                if (arr != null && arr.Length < totalGuns)
                {
                    var bigger = new int[totalGuns];
                    Array.Copy(arr, bigger, arr.Length);
                    SaveSystem.data.gunHighestClear = bigger;
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] save array resize failed: " + e); }
        }
    }

    // 装弹时先把自造弹体以小批量入池（避免原版5000预实例），原版AddObject有键查重会跳过
    [HarmonyPatch(typeof(Gun), "LoadGun")]
    internal static class LoadGunPoolGuard
    {
        static void Prefix(GunData gunToLoad)
        {
            try
            {
                if (gunToLoad == null || !gunToLoad.name.StartsWith("LMaxGun_")) return;
                if (ObjectPooler.SharedInstance == null) return;
                if (ObjectPooler.SharedInstance.pooledObjectsDictionary.ContainsKey(gunToLoad.bulletOPTag)) return;
                ObjectPooler.SharedInstance.AddObject(gunToLoad.bulletOPTag, gunToLoad.bullet, 120);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] pool guard failed: " + e); }
        }
    }

    // 存档载入后兜底地板
    [HarmonyPatch(typeof(SaveSystem), "Load")]
    internal static class SaveLoadGuard
    {
        static void Postfix() => MenuShowInjector.EnsureSaveArraySize(20);
    }

    // ============ 升级图鉴（运行时活对象直采，零资产解析） ============

    internal class CodexEntry
    {
        public Powerup Powerup;
        public string Source;   // 通用池 / 恶魔交易 / 某角色专属
    }

    internal static class CodexData
    {
        internal static PowerupPoolProfile MainProfile;   // 首次进局由 InitPowerupPool 捕获
        internal static PowerupPoolProfile DevilProfile;
        internal static bool PoolCached => MainProfile != null;

        internal static List<CodexEntry> Collect()
        {
            var list = new List<CodexEntry>();
            if (PoolCached)
            {
                foreach (var p in MainProfile.powerupPool) list.Add(new CodexEntry { Powerup = p, Source = "通用池" });
                if (DevilProfile != null)
                    foreach (var p in DevilProfile.powerupPool) list.Add(new CodexEntry { Powerup = p, Source = "恶魔交易" });
            }
            // 角色专属：从标题场景 CharacterMenu 的活条目采
            try
            {
                var cm = UnityEngine.Object.FindObjectOfType<flanne.UI.CharacterMenu>();
                if (cm != null)
                {
                    var dataUIs = (List<DataUI<CharacterData>>)AccessTools
                        .Field(typeof(DataListMenu<CharacterData>), "dataUIs").GetValue(cm);
                    if (dataUIs != null)
                    {
                        foreach (var d in dataUIs)
                        {
                            var ch = d.data;
                            if (ch == null || ch.exclusivePowerups == null) continue;
                            foreach (var p in ch.exclusivePowerups.powerupPool)
                                list.Add(new CodexEntry { Powerup = p, Source = ch.nameString + " 专属" });
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] character pool collect failed: " + e); }
            return list;
        }

        // 富文本全文（图鉴正文）
        internal static string BuildText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("<size=140%><b>升 级 图 鉴</b></size>");
            sb.AppendLine($"<size=70%>LMax Arsenal · {DateTime.Now:yyyy-MM-dd HH:mm} · 运行时实采</size>");
            if (!PoolCached)
                sb.AppendLine("<color=#f5d6c1>（通用池与恶魔池将在你本会话第一次进局后自动补全；角色专属已就位）</color>");
            sb.AppendLine();

            var entries = Collect();
            string lastSource = null;
            foreach (var e in entries)
            {
                if (e.Powerup == null) continue;
                if (e.Source != lastSource)
                {
                    lastSource = e.Source;
                    sb.AppendLine($"<color=#f5d6c1><b>◆ {e.Source}</b></color>");
                }
                string pre = e.Powerup.prereqs != null && e.Powerup.prereqs.Count > 0
                    ? "  <size=70%><color=#a8a29a>前置：" +
                      string.Join("、", e.Powerup.prereqs.Select(x => x.nameString)) + "</color></size>"
                    : "";
                sb.AppendLine($"<b>{e.Powerup.nameString}</b>{pre}");
                sb.AppendLine(e.Powerup.description);
                sb.AppendLine();
            }
            if (entries.Count == 0) sb.AppendLine("<color=#fd5161>未采集到词条（本场景无数据源）</color>");
            return sb.ToString();
        }

        // 单条目富文本（图标行右侧文本块）
        internal static string EntryText(Powerup p)
        {
            string pre = p.prereqs != null && p.prereqs.Count > 0
                ? "\n<size=70%><color=#a8a29a>前置：" +
                  string.Join("、", p.prereqs.Select(x => x.nameString)) + "</color></size>"
                : "";
            return $"<b>{p.nameString}</b>{pre}\n{p.description}";
        }

        // 纯文本文档导出（去富文本标签）
        internal static string BuildMd()
        {
            var t = BuildText()
                .Replace("<br>", "\n")
                .Replace("</br>", "\n");
            var sb = new StringBuilder();
            bool inTag = false;
            foreach (var c in t)
            {
                if (c == '<') inTag = true;
                else if (c == '>') inTag = false;
                else if (!inTag) sb.Append(c);
            }
            return sb.ToString();
        }
    }

    internal static class CodexUI
    {
        internal static GameObject CanvasGo;
        internal static RectTransform ContentRt;
        internal static ScrollRect Scroll;
        internal static TMP_FontAsset Font;
        internal static float RowW;
        internal static bool Visible;
        internal static string ExportedNote;

        // 开窗滑入：窗口从屏幕底边升到居中；easeOutBack 带一丁点过冲，落点有点「弹上来」的手感
        internal sealed class SlideIn : MonoBehaviour
        {
            public Vector2 from;
            public Vector2 to;
            public float duration = 0.28f;
            float t;
            bool played;

            void OnEnable()
            {
                t = 0f;
                played = false;
                Apply(0f);
            }

            void Update()
            {
                if (played) return;
                t += Time.unscaledDeltaTime;
                float k = Mathf.Clamp01(t / duration);
                Apply(k);
                if (k >= 1f) played = true;   // 不 disable 组件：下次窗口重新激活时 OnEnable 还要再播一遍
            }

            void Apply(float k)
            {
                const float c1 = 1.1f, c3 = c1 + 1f;
                float x = k - 1f;
                float e = 1f + c3 * x * x * x + c1 * x * x;
                ((RectTransform)transform).anchoredPosition = Vector2.LerpUnclamped(from, to, e);
            }
        }

        internal static void Toggle()
        {
            try
            {
                if (CanvasGo == null) Build();
                Visible = !Visible;
                CanvasGo.SetActive(Visible);
                if (Visible) FillRows();
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] codex toggle failed: " + e); }
        }

        static void Build()
        {
            Font = GetSceneFont();
            float sw = Screen.width, sh = Screen.height;
            float W = sw * 0.62f, H = sh * 0.88f;

            CanvasGo = new GameObject("LMaxCodexCanvas", typeof(Canvas), typeof(GraphicRaycaster));
            var cv = CanvasGo.GetComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 32760; // 压过游戏所有 UI 层
            CanvasGo.SetActive(false);
            var cvRt = CanvasGo.GetComponent<RectTransform>();
            cvRt.sizeDelta = new Vector2(sw, sh);

            // 遮罩底：全屏（顶左原点，y 向下）
            var dim = NewRect("dim", CanvasGo.transform, new Rect(0, 0, sw, sh));
            var dimImg = dim.gameObject.AddComponent<Image>();
            dimImg.color = new Color(0, 0, 0, 0.86f);

            // 窗体：屏幕居中；打开时从屏幕底边（整扇在屏外）滑上来
            var win = NewRect("window", CanvasGo.transform, new Rect((sw - W) / 2f, (sh - H) / 2f, W, H));
            var winImg = win.gameObject.AddComponent<Image>();
            winImg.color = new Color(0.09f, 0.07f, 0.05f, 0.98f);
            var slide = win.gameObject.AddComponent<SlideIn>();
            slide.to = win.anchoredPosition;
            slide.from = new Vector2(slide.to.x, -(sh + 12f));

            // 标题 + 关闭 + 导出（顶栏）
            var title = MakeText("title", win.transform, Font, 30, new Rect(12, 4, 420, 42), TextAlignmentOptions.Left);
            title.text = "<b>升级图鉴</b>  <size=60%><color=#a8a29a>F1 开关 · 滚轮翻页</color></size>";
            var closeBtn = MakeButton("close", win.transform, new Rect(W - 100, 6, 88, 36), "关闭", font: Font);
            closeBtn.onClick.AddListener(Toggle);
            var exportBtn = MakeButton("export", win.transform, new Rect(W - 212, 6, 104, 36), "导出MD", font: Font);
            exportBtn.onClick.AddListener(ExportMd);

            // 滚动区：顶 52 起、底留 12
            var scroll = NewRect("scroll", win.transform, new Rect(8, 52, W - 16, H - 64));
            var viewport = NewRect("viewport", scroll.transform, new Rect(0, 0, W - 16, H - 64));
            // 透明接收层：滚轮/拖拽只从「射线命中的 Graphic」往父级冒泡到 ScrollRect；
            // 之前这层没有 Graphic，命中落到窗体底板 winImg 上，事件到不了 ScrollRect，所以滚不动
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = new Color(0f, 0f, 0f, 0f);
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();

            // content：顶左锚，行由 FillRows 逐条铺（含图标），高度手填
            var content = NewRect("content", viewport.transform, new Rect(0, 0, W - 16, 0));
            ContentRt = content;
            RowW = W - 16 - 8;

            var sr = scroll.gameObject.AddComponent<ScrollRect>();
            sr.viewport = viewport.GetComponent<RectTransform>();
            sr.content = ContentRt;
            sr.vertical = true;
            sr.horizontal = false;
            sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            sr.scrollSensitivity = 120f; // 滚轮一格 ≈ 两行（原来的 28 一格只挪半行，太钝）
            Scroll = sr;
        }

        // 逐条目铺行：每行＝图标（Powerup.icon 直取）＋名称/前置/描述
        static void FillRows()
        {
            for (int i = ContentRt.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(ContentRt.GetChild(i).gameObject);

            float y = 8f;
            if (ExportedNote != null)
            {
                y = AddTextRow(ExportedNote, y);
                ExportedNote = null;
            }
            y = AddTextRow($"<size=140%><b>升 级 图 鉴</b></size>", y, 4f);
            y = AddTextRow($"<size=70%>LMax Arsenal · {DateTime.Now:yyyy-MM-dd HH:mm} · 运行时实采</size>", y, 8f);
            if (!CodexData.PoolCached)
                y = AddTextRow("<color=#f5d6c1>（通用池与恶魔池在你本会话第一次进局后自动补全；角色专属已就位）</color>", y, 8f);

            var entries = CodexData.Collect();
            string lastSource = null;
            foreach (var e in entries)
            {
                if (e.Powerup == null) continue;
                if (e.Source != lastSource)
                {
                    lastSource = e.Source;
                    y = AddTextRow($"<color=#f5d6c1><b>◆ {e.Source}</b></color>", y, 12f);
                }
                y = AddEntryRow(e.Powerup, y);
            }
            if (entries.Count == 0)
                y = AddTextRow("<color=#fd5161>未采集到词条（本场景无数据源）</color>", y, 8f);

            ContentRt.sizeDelta = new Vector2(ContentRt.sizeDelta.x, y + 8);
        }

        static float AddTextRow(string rich, float y, float gapAfter = 6f)
        {
            var txt = MakeText("row", ContentRt.transform, Font, 18, new Rect(4, y, RowW - 8, 10), TextAlignmentOptions.TopLeft);
            txt.text = rich;
            float h = Mathf.Max(24f, txt.preferredHeight + 6f);
            txt.rectTransform.sizeDelta = new Vector2(RowW - 8, h);
            return y + h + gapAfter;
        }

        static float AddEntryRow(Powerup p, float y)
        {
            var rowRt = NewRect("entry", ContentRt.transform, new Rect(2, y, RowW, 10));
            // 图标槽：icon 为空也留位占行，行不塌
            var iconRt = NewRect("icon", rowRt.transform, new Rect(4, 4, 38, 38));
            var img = iconRt.gameObject.AddComponent<Image>();
            img.raycastTarget = false;
            if (p.icon != null) { img.sprite = p.icon; img.preserveAspect = true; }
            else img.color = new Color(1f, 1f, 1f, 0.06f);

            float tw = RowW - 52;
            var txt = MakeText("txt", rowRt.transform, Font, 18, new Rect(50, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = FixSymbols(CodexData.EntryText(p));
            float h = Mathf.Max(50f, txt.preferredHeight + 12f);
            rowRt.sizeDelta = new Vector2(RowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);
            return y + h + 6f;
        }

        // 主字体 Lantern 是像素字体，+ % 这类运算符字形只有 8~9px 而且贴在字顶，
        // 小字号下看着缺胳膊少腿；换成全角形交给中文回退字体（Noto Sans）渲染，跟汉字同高同基线
        static string FixSymbols(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var sb = new StringBuilder(s.Length + 8);
            bool inTag = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '<') inTag = true;
                else if (c == '>') inTag = false;
                if (!inTag)
                {
                    if (c == '+') { sb.Append('＋'); continue; }
                    if (c == '%') { sb.Append('％'); continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        static void ExportMd()
        {
            try
            {
                var path = Application.dataPath + "/../LMax_升级图鉴.md";
                File.WriteAllText(path, CodexData.BuildMd(), new UTF8Encoding(false));
                ExportedNote = "<color=#9fe6a8>已导出：游戏根目录/LMax_升级图鉴.md</color>";
                if (Visible) FillRows();
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] export failed: " + e); }
        }

        static TMP_FontAsset GetSceneFont()
        {
            var t = UnityEngine.Object.FindObjectsOfType<TMP_Text>();
            return t.Length > 0 ? t[0].font : TMP_Settings.defaultFontAsset;
        }

        // 统一顶左原点语义：rect 的 (x,y)=父物体左上角、y 向下；锚点/枢轴均为顶左
        static RectTransform NewRect(string name, Transform parent, Rect rect)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0, 1);
            rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.sizeDelta = new Vector2(rect.width, rect.height);
            rt.anchoredPosition = new Vector2(rect.x, -rect.y);
            return rt;
        }

        static TMP_Text MakeText(string name, Transform parent, TMP_FontAsset font, int size, Rect rect, TextAlignmentOptions align)
        {
            var rt = NewRect(name, parent, rect);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = font;
            tmp.fontSize = size;
            tmp.alignment = align;
            tmp.color = new Color(0.92f, 0.88f, 0.82f);
            tmp.raycastTarget = false;
            tmp.overflowMode = TextOverflowModes.Overflow; // 别让行框把 + × 这类字形裁掉
            tmp.extraPadding = true;
            return tmp;
        }

        static Button MakeButton(string name, Transform parent, Rect rect, string label, TMP_FontAsset font)
        {
            var rt = NewRect(name, parent, rect);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(0.25f, 0.2f, 0.16f, 0.95f);
            var btn = rt.gameObject.AddComponent<Button>();
            var labelRt = NewRect("label", rt, new Rect(0, 0, rect.width, rect.height));
            var tmp = labelRt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = font; tmp.fontSize = 18; tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.95f, 0.9f, 0.8f); tmp.text = label;
            return btn;
        }
    }

    // 池缓存：进局时由 PowerupGenerator 捕获（资产引用跨场景存活）
    [HarmonyPatch(typeof(PowerupGenerator), "InitPowerupPool")]
    internal static class PoolCacher
    {
        static void Postfix()
        {
            try
            {
                var gen = PowerupGenerator.Instance;
                if (gen == null) return;
                var f1 = AccessTools.Field(typeof(PowerupGenerator), "profile");
                var f2 = AccessTools.Field(typeof(PowerupGenerator), "devilDealProfile");
                CodexData.MainProfile = (PowerupPoolProfile)f1.GetValue(gen);
                CodexData.DevilProfile = (PowerupPoolProfile)f2.GetValue(gen);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] pool cache failed: " + e); }
        }
    }

    // 主菜单底部按钮：TitleMainMenuState.Enter 后延迟注入（等菜单 Show 完）
    [HarmonyPatch(typeof(flanne.TitleScreen.TitleMainMenuState), "Enter")]
    internal static class TitleButtonInjector
    {
        static void Postfix(object __instance)
        {
            var plugin = UnityEngine.Object.FindObjectOfType<ArsenalPlugin>();
            if (plugin == null) return;
            plugin.StartCoroutine(DelayedInject(0.7f, __instance));
        }

        static System.Collections.IEnumerator DelayedInject(float wait, object state)
        {
            yield return new WaitForSeconds(wait);
            try
            {
                var controllerField = AccessTools.Field(typeof(flanne.TitleScreen.TitleScreenState), "owner");
                var controller = controllerField.GetValue(state) as flanne.TitleScreen.TitleScreenController;
                if (controller == null) yield break;
                var mainMenu = (MenuBase)AccessTools.Field(typeof(flanne.TitleScreen.TitleScreenController), "mainMenu").GetValue(controller);
                if (mainMenu == null) yield break;
                var entries = (List<ButtonExtension>)AccessTools.Field(typeof(MenuBase), "entries").GetValue(mainMenu);
                if (entries == null || entries.Count == 0) yield break;

                if (mainMenu.transform.Find("LMaxCodexButton") != null) yield break; // 已注入

                var src = entries[entries.Count - 1];
                var btnGo = UnityEngine.Object.Instantiate(src.gameObject, src.transform.parent);
                btnGo.name = "LMaxCodexButton";
                UnityEngine.Object.Destroy(btnGo.GetComponent<ButtonExtension>());
                // 克隆体自带的本地化组件下一帧会把标签盖回「退出」，先销毁再写字
                var localizer = btnGo.GetComponentInChildren<flanne.UI.TextLocalizerUI>(true);
                if (localizer != null) UnityEngine.Object.Destroy(localizer);
                var unlockable = btnGo.GetComponent<Unlockable>();
                if (unlockable != null) UnityEngine.Object.Destroy(unlockable);

                // 无布局组时手动下移一行，避免和真退出按钮重叠吃点击
                var rt = btnGo.GetComponent<RectTransform>();
                if (rt != null && src.transform.parent.GetComponent<LayoutGroup>() == null)
                    rt.anchoredPosition -= new Vector2(0, rt.rect.height + 12f);

                var btn = btnGo.GetComponent<Button>();
                if (btn != null)
                {
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(CodexUI.Toggle);
                }
                var tmp = btnGo.GetComponentInChildren<TMP_Text>(true);
                if (tmp != null) tmp.text = "升级图鉴";
                else
                {
                    var legacy = btnGo.GetComponentInChildren<UnityEngine.UI.Text>(true);
                    if (legacy != null) legacy.text = "升级图鉴";
                }
                Debug.Log("[LMaxArsenal] title codex button injected");
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] title button failed: " + e); }
        }
    }

    // ESC 暂停菜单底部按钮：PauseState.Enter 注入
    [HarmonyPatch(typeof(flanne.Core.PauseState), "Enter")]
    internal static class PauseButtonInjector
    {
        static void Postfix(object __instance)
        {
            try
            {
                var ownerF = AccessTools.Field(typeof(flanne.Core.GameState), "owner");
                var owner = ownerF.GetValue(__instance) as flanne.Core.GameController;
                if (owner == null) return;
                var giveup = (Button)AccessTools.Field(typeof(flanne.Core.GameController), "giveupButton").GetValue(owner);
                if (giveup == null) return;
                var pc = giveup.GetComponentInParent<Canvas>();
                if (pc == null || pc.rootCanvas == null) return;
                var proot = pc.rootCanvas.transform;
                if (proot.Find("LMaxCodexButton") != null) return;

                var btnGo = UnityEngine.Object.Instantiate(giveup.gameObject, giveup.transform.parent);
                btnGo.name = "LMaxCodexButton";
                // 销毁本地化组件再写字，否则下一帧标签被盖回「放弃」
                var localizer = btnGo.GetComponentInChildren<flanne.UI.TextLocalizerUI>(true);
                if (localizer != null) UnityEngine.Object.Destroy(localizer);

                // 放弃=面板末行，塞面板内必出框；改挂暂停屏根canvas底部居中当独立胶囊
                var btn = btnGo.GetComponent<Button>();
                if (btn != null)
                {
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(CodexUI.Toggle);
                }
                var tmp = btnGo.GetComponentInChildren<TMP_Text>(true);
                if (tmp != null) tmp.text = "升级图鉴";
                else
                {
                    var legacy = btnGo.GetComponentInChildren<UnityEngine.UI.Text>(true);
                    if (legacy != null) legacy.text = "升级图鉴";
                }

                btnGo.transform.SetParent(proot, false);
                var crt = btnGo.GetComponent<RectTransform>();
                if (crt != null)
                {
                    crt.anchorMin = new Vector2(0.5f, 0f);
                    crt.anchorMax = new Vector2(0.5f, 0f);
                    crt.pivot = new Vector2(0.5f, 0f);
                    crt.anchoredPosition = new Vector2(0f, 36f);
                }
                Debug.Log("[LMaxArsenal] pause codex button injected");
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] pause button failed: " + e); }
        }
    }

    // 退出暂停（继续 / 放弃）时撤掉胶囊按钮：挂在根 canvas 上，不会跟 pauseMenu 一起隐藏
    [HarmonyPatch(typeof(flanne.Core.PauseState), "Exit")]
    internal static class PauseButtonCleanup
    {
        static void Postfix(object __instance)
        {
            try
            {
                var ownerF = AccessTools.Field(typeof(flanne.Core.GameState), "owner");
                var owner = ownerF.GetValue(__instance) as flanne.Core.GameController;
                if (owner == null) return;
                var giveup = (Button)AccessTools.Field(typeof(flanne.Core.GameController), "giveupButton").GetValue(owner);
                if (giveup == null) return;
                var pc = giveup.GetComponentInParent<Canvas>();
                if (pc == null || pc.rootCanvas == null) return;
                var t = pc.rootCanvas.transform.Find("LMaxCodexButton");
                if (t != null)
                {
                    t.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(t.gameObject);
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxArsenal] pause cleanup failed: " + e); }
        }
    }
}
