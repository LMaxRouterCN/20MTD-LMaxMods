using System.Collections.Generic;
using flanne;
using UnityEngine;

namespace LMaxLanCoop
{
    // 远端玩家的表现与（主机侧的）受击体。
    // 主机侧：代理体拥有自己的血量/护盾，接收敌人碰撞与弹体伤害，死亡时通知会话结束对局。
    // 客户端侧：仅用于展示主机玩家，不带碰撞与血量。
    internal sealed class CoopProxyAvatar : MonoBehaviour
    {
        private sealed class VisualTemplate
        {
            public List<SpriteBlueprint> Body = new List<SpriteBlueprint>();
            public List<SpriteBlueprint> Shadow = new List<SpriteBlueprint>();
            public List<SpriteBlueprint> Gun = new List<SpriteBlueprint>();
            public Vector2 ColliderSize = new Vector2(0.5f, 0.5f);
            public Vector2 ColliderOffset = Vector2.zero;
            public Rigidbody2D BodyRigidbody;
            public int BodyLayer = 0;
        }

        private VisualTemplate _visual;
        private List<SpriteRenderer> _bodyRenderers = new List<SpriteRenderer>();
        private List<SpriteRenderer> _gunRenderers = new List<SpriteRenderer>();
        private Transform _gunRoot;
        // 0.4.0：远端角色/枪各自用对方的 CharacterData/GunData 生成带 Animator 的视觉，
        // 不再直接照搬本地玩家模板（否则看别人永远和自己同角色同枪、枪口特效常亮、人物无动画）。
        private readonly List<Animator> _bodyAnimators = new List<Animator>();
        private readonly List<Animator> _gunAnimators = new List<Animator>();
        private GameObject _pendingGunVisual;
        private int _pendingGunFrame;
        private int _bodyAnimState = -1;
        private float _nextShootTriggerAt;
        private float _smoothedSpeed;
        private Vector3 _lastAnimPos;
        private bool _hasLastAnimPos;

        // 主机权威血量（客户端侧不使用）
        public int Hp;
        public int MaxHp = 3;
        public int Shp;
        public int MaxShp = 3;
        // 0.4.0：存活 / 倒地（可救） / 离线尸体（不可救，等待重连恢复）
        public CoopLifeState LifeState = CoopLifeState.Alive;
        public float ReviveProgress;
        public bool IsAlive => LifeState == CoopLifeState.Alive && Hp > 0;
        public bool IsHostSide { get; private set; }
        private Collider2D _hurtboxCollider;

        // 记录所有可染色渲染器原始颜色，用于离线时变灰、重连时恢复
        private readonly List<SpriteRenderer> _tintedRenderers = new List<SpriteRenderer>();
        private readonly List<Color> _originalColors = new List<Color>();
        private bool _offlineVisual;
        // 0.4.3：倒地视觉变灰（与离线半透明灰区分，优先级：离线 > 倒地 > 原色）
        private bool _downedVisual;

        private Vector3 _targetPos;
        private float _targetFacing;
        private Vector2 _targetAim = Vector2.right;
        private float _invincibleUntil;
        private bool _poseInitialized;
        private float _lastInputTime;

        // 主机侧最近一次向客户端同步的血量/护盾，供快照直接读取。
        public int LastHp { get; private set; }
        public int LastMaxHp { get; private set; }
        public int LastShp { get; private set; }

        public static CoopProxyAvatar Create(PlayerController localPlayer, Vector3 position, bool hostSide, string name, string charName = null, string gunName = null)
        {
            GameObject root = new GameObject(name);
            root.transform.position = position;
            CoopProxyAvatar avatar = root.AddComponent<CoopProxyAvatar>();
            avatar.IsHostSide = hostSide;
            avatar.BuildVisual(localPlayer, hostSide, charName, gunName);
            avatar.SetPositionImmediate(position);
            return avatar;
        }

        private void BuildVisual(PlayerController localPlayer, bool hostSide, string charName, string gunName)
        {
            _visual = new VisualTemplate();
            if (localPlayer != null)
            {
                Transform playerRoot = localPlayer.transform;
                if (localPlayer.playerSprite != null)
                {
                    _visual.Body.Add(CoopVisuals.CaptureOne(playerRoot, localPlayer.playerSprite));
                }
                // 阴影按名字找；没有也不影响。
                SpriteRenderer shadow = FindRendererByName(playerRoot, "CharacterShadow");
                if (shadow != null) _visual.Shadow.Add(CoopVisuals.CaptureOne(playerRoot, shadow));

                Transform gunObj = localPlayer.gun != null ? localPlayer.gun.gunObj?.transform : null;
                if (gunObj != null)
                {
                    // 以 gunObj 为参考系捕获，得到枪自身的局部布局；代理展示时由 GunRoot 朝瞄准方向旋转。
                    _visual.Gun = CoopVisuals.CaptureBlueprints(gunObj, sr => sr.enabled);
                }
                else if (localPlayer.gun != null && localPlayer.gun.gunSprites != null)
                {
                    for (int i = 0; i < localPlayer.gun.gunSprites.Count; i++)
                    {
                        SpriteRenderer gsr = localPlayer.gun.gunSprites[i];
                        if (gsr != null) _visual.Gun.Add(CoopVisuals.CaptureOne(playerRoot, gsr));
                    }
                }

                if (localPlayer.playerSprite != null)
                {
                    _visual.BodyLayer = localPlayer.playerSprite.gameObject.layer;
                    BoxCollider2D bc = localPlayer.playerSprite.GetComponent<BoxCollider2D>();
                    if (bc != null)
                    {
                        _visual.ColliderSize = bc.size;
                        _visual.ColliderOffset = bc.offset;
                    }
                    _visual.BodyRigidbody = localPlayer.playerSprite.GetComponent<Rigidbody2D>();
                    if (hostSide && localPlayer.playerHealth != null)
                    {
                        MaxHp = Mathf.Clamp(localPlayer.playerHealth.maxHP, 1, 20);
                        Hp = MaxHp;
                        MaxShp = Mathf.Clamp(localPlayer.playerHealth.maxSHP, 0, 20);
                        Shp = 0;
                    }
                }
            }

            // 角色：优先按对方角色名找 CharacterData，动态创建 SpriteRenderer + Animator；找不到再退回本地静态蓝图。
            bool bodyBuiltAnimated = false;
            if (charName != null)
            {
                CharacterData cd = CoopSession.FindCharacterAsset(charName);
                if (cd != null && cd.animController != null && _visual.Body.Count > 0)
                {
                    SpriteBlueprint bp = _visual.Body[0];
                    GameObject bodyGo = new GameObject("BodyAnim");
                    bodyGo.layer = bp.Layer;
                    bodyGo.transform.SetParent(transform, false);
                    bodyGo.transform.localPosition = bp.LocalPosition;
                    bodyGo.transform.localRotation = bp.LocalRotation;
                    bodyGo.transform.localScale = bp.LocalScale;
                    SpriteRenderer sr = bodyGo.AddComponent<SpriteRenderer>();
                    sr.sprite = bp.Sprite;
                    sr.color = bp.Color;
                    sr.sortingLayerID = bp.SortingLayerId;
                    sr.sortingOrder = bp.SortingOrder;
                    if (bp.Material != null) sr.sharedMaterial = bp.Material;
                    sr.enabled = true;
                    Animator anim = bodyGo.AddComponent<Animator>();
                    anim.runtimeAnimatorController = cd.animController;
                    anim.applyRootMotion = false;
                    anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    _bodyRenderers.Add(sr);
                    _bodyAnimators.Add(anim);
                    bodyBuiltAnimated = true;
                }
            }
            if (!bodyBuiltAnimated)
            {
                _bodyRenderers = CoopVisuals.CreateRenderers(transform, _visual.Body, "Body");
            }
            if (_visual.Shadow.Count > 0)
            {
                List<SpriteRenderer> shadowRenderers = CoopVisuals.CreateRenderers(transform, _visual.Shadow, "Shadow");
                RegisterTinted(shadowRenderers);
            }

            // 枪单独挂在一个会随瞄准方向旋转的根节点下。
            GameObject gunGo = new GameObject("GunRoot");
            gunGo.transform.SetParent(transform, false);
            _gunRoot = gunGo.transform;
            bool gunBuiltAnimated = false;
            if (gunName != null)
            {
                GunData gd = CoopSession.FindGunAsset(gunName);
                if (gd != null && gd.model != null)
                {
                    gunBuiltAnimated = BuildAnimatedGun(gd.model);
                }
            }
            if (!gunBuiltAnimated)
            {
                _gunRenderers = CoopVisuals.CreateRenderers(_gunRoot, _visual.Gun, "Gun");
            }
            RegisterTinted(_bodyRenderers);
            RegisterTinted(_gunRenderers);
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 代理外观 char=" + (charName ?? "?") + " bodyAnim=" + bodyBuiltAnimated + " bodyAnims=" + _bodyAnimators.Count
                + " gun=" + (gunName ?? "?") + " gunModel=" + gunBuiltAnimated + " gunAnims=" + _gunAnimators.Count + " gunRenderers=" + _gunRenderers.Count);

            if (hostSide)
            {
                BuildHurtbox();
            }
        }

        // 克隆真实枪械模型并去掉所有逻辑脚本（Shooter 等），保留 SpriteRenderer 与 Animator；
        // 初始保持 inactive，下一帧脚本销毁后再启用，避免 Shooter.Start 访问全局对象。
        private bool BuildAnimatedGun(GameObject model)
        {
            GameObject holder = new GameObject("NetGunTemplateHolder");
            holder.SetActive(false);
            GameObject clone = null;
            try
            {
                clone = Instantiate(model, holder.transform, false);
                if (clone == null) { Destroy(holder); return false; }
                clone.name = "GunModel";
                MonoBehaviour[] scripts = clone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < scripts.Length; i++)
                {
                    if (scripts[i] == null) continue;
                    scripts[i].enabled = false;
                    Destroy(scripts[i]);
                }
                Collider2D[] cols = clone.GetComponentsInChildren<Collider2D>(true);
                for (int i = 0; i < cols.Length; i++) { if (cols[i] != null) { cols[i].enabled = false; Destroy(cols[i]); } }
                Rigidbody2D[] rbs = clone.GetComponentsInChildren<Rigidbody2D>(true);
                for (int i = 0; i < rbs.Length; i++) { if (rbs[i] != null) { rbs[i].simulated = false; Destroy(rbs[i]); } }
                AudioSource[] audios = clone.GetComponentsInChildren<AudioSource>(true);
                for (int i = 0; i < audios.Length; i++) { if (audios[i] != null) { audios[i].Stop(); audios[i].enabled = false; Destroy(audios[i]); } }
                List<SpriteRenderer> renderers = new List<SpriteRenderer>(clone.GetComponentsInChildren<SpriteRenderer>(true));
                if (renderers.Count == 0)
                {
                    Destroy(clone);
                    Destroy(holder);
                    return false;
                }
                clone.SetActive(false);
                clone.transform.SetParent(_gunRoot, false);
                clone.transform.localPosition = Vector3.zero;
                Destroy(holder);
                _gunRenderers = renderers;
                _gunAnimators.Clear();
                Animator[] anims = clone.GetComponentsInChildren<Animator>(true);
                for (int i = 0; i < anims.Length; i++)
                {
                    if (anims[i] != null && anims[i].runtimeAnimatorController != null) _gunAnimators.Add(anims[i]);
                }
                _pendingGunVisual = clone;
                _pendingGunFrame = Time.frameCount + 1;
                return true;
            }
            catch (System.Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 克隆枪械模型失败: " + ex.Message);
                if (clone != null) Destroy(clone);
                Destroy(holder);
                return false;
            }
        }

        private static SpriteRenderer FindRendererByName(Transform root, string name)
        {
            SpriteRenderer[] all = root.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].gameObject.name == name) return all[i];
            }
            return null;
        }

        private void BuildHurtbox()
        {
            GameObject hb = new GameObject("Hurtbox");
            hb.transform.SetParent(transform, false);
            hb.layer = _visual.BodyLayer;
            hb.tag = "Player";
            BoxCollider2D bc = hb.AddComponent<BoxCollider2D>();
            bc.size = _visual.ColliderSize;
            bc.offset = _visual.ColliderOffset;
            bc.isTrigger = false;
            Rigidbody2D rb = hb.AddComponent<Rigidbody2D>();
            Rigidbody2D src = _visual.BodyRigidbody;
            if (src != null)
            {
                rb.bodyType = src.bodyType;
                rb.gravityScale = src.gravityScale;
                rb.constraints = src.constraints;
                rb.useFullKinematicContacts = src.useFullKinematicContacts;
                rb.mass = src.mass;
                rb.drag = src.drag;
                rb.angularDrag = src.angularDrag;
                rb.freezeRotation = true;
                rb.simulated = true;
                rb.interpolation = RigidbodyInterpolation2D.Interpolate;
            }
            else
            {
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.useFullKinematicContacts = true;
                rb.freezeRotation = true;
            }
            hb.AddComponent<CoopProxyHurtbox>();
            _hurtboxCollider = bc;
        }

        private void RegisterTinted(List<SpriteRenderer> list)
        {
            if (list == null) return;
            for (int i = 0; i < list.Count; i++)
            {
                SpriteRenderer sr = list[i];
                if (sr == null) continue;
                _tintedRenderers.Add(sr);
                _originalColors.Add(sr.color);
            }
        }

        /// <summary>离线时把代理体变灰，且禁止受击和移动；重连恢复时还原。</summary>
        public void SetOfflineVisual(bool offline)
        {
            if (_offlineVisual == offline) return;
            _offlineVisual = offline;
            RefreshTintVisuals();
            if (_hurtboxCollider != null)
            {
                _hurtboxCollider.enabled = !offline && LifeState == CoopLifeState.Alive;
            }
            _bodyAnimState = -1; // 强制下一帧刷新一次动画状态（离线变灰/复活恢复）
        }

        /// <summary>0.4.3：倒地时把代理体身体与枪染灰；复活/重连时恢复原色。</summary>
        public void SetDownedVisual(bool downed)
        {
            if (_downedVisual == downed) return;
            _downedVisual = downed;
            RefreshTintVisuals();
            _bodyAnimState = -1;
        }

        // 按当前状态（离线 / 倒地 / 正常）统一刷新全部原始渲染器颜色，避免两个布尔互相覆盖
        private void RefreshTintVisuals()
        {
            for (int i = 0; i < _tintedRenderers.Count; i++)
            {
                SpriteRenderer sr = _tintedRenderers[i];
                if (sr == null) continue;
                Color c = _originalColors[i];
                Color outColor = c;
                if (_offlineVisual)
                {
                    outColor = new Color(c.r * 0.45f, c.g * 0.45f, c.b * 0.45f, c.a * 0.65f);
                }
                else if (_downedVisual)
                {
                    float lum = c.r * 0.299f + c.g * 0.587f + c.b * 0.114f;
                    float g = Mathf.Clamp01(lum * 0.72f);
                    outColor = new Color(g, g, g, c.a);
                }
                sr.color = outColor;
            }
        }

        /// <summary>主机侧：队友救援成功后恢复 1 点血并回到存活状态。</summary>
        public void ReviveHostSide(int hp)
        {
            LifeState = CoopLifeState.Alive;
            Hp = Mathf.Clamp(hp, 1, Mathf.Max(1, MaxHp));
            Shp = 0;
            ReviveProgress = 0f;
            _invincibleUntil = Time.time + 1.5f;
            if (_hurtboxCollider != null) _hurtboxCollider.enabled = true;
            SetOfflineVisual(false);
            SetDownedVisual(false);
        }

        /// <summary>主机侧：变为倒地状态（血量为 0，等待救援）。</summary>
        public void SetHostDowned()
        {
            LifeState = CoopLifeState.Downed;
            Hp = 0;
            ReviveProgress = 0f;
            if (_hurtboxCollider != null) _hurtboxCollider.enabled = false;
            // 0.4.3：倒地的代理体同样变灰（与原版玩家本地倒地视觉一致）
            SetDownedVisual(true);
        }

        public void SetPositionImmediate(Vector3 pos)
        {
            _targetPos = pos;
            transform.position = pos;
            _poseInitialized = true;
            _hasLastAnimPos = false;
            _smoothedSpeed = 0f;
        }

        // 客户端输入到达时调用（主机侧）
        public void ApplyPeerInput(Vector3 pos, float facingX, Vector2 aim, int reportedMaxHp, int reportedMaxShp)
        {
            _lastInputTime = Time.unscaledTime;

            if (IsHostSide)
            {
                // 倒地/离线期间不接受位置与朝向更改，尸体留在原地
                if (LifeState == CoopLifeState.Alive)
                {
                    _targetPos = pos;
                    _targetFacing = facingX;
                    if (aim.sqrMagnitude > 0.0001f) _targetAim = aim.normalized;
                }
                int newMax = Mathf.Clamp(reportedMaxHp, 1, 20);
                if (newMax != MaxHp)
                {
                    int delta = newMax - MaxHp;
                    MaxHp = newMax;
                    if (delta > 0 && LifeState == CoopLifeState.Alive) Hp = Mathf.Clamp(Hp + delta, 0, MaxHp); // 与原版 maxHP 提升时同步加血一致
                    else Hp = Mathf.Clamp(Hp, 0, MaxHp);
                }
                MaxShp = Mathf.Clamp(reportedMaxShp, 0, 20 - MaxHp);
                Shp = Mathf.Clamp(Shp, 0, MaxShp);
            }
            else
            {
                // 客户端展示主机/其他玩家用
                if (LifeState == CoopLifeState.Alive)
                {
                    _targetPos = pos;
                    _targetFacing = facingX;
                    if (aim.sqrMagnitude > 0.0001f) _targetAim = aim.normalized;
                }
            }
        }

        // 快照里主机玩家姿态（客户端侧显示主机头像）
        public void ApplyRemotePose(Vector3 pos, float facingX, Vector2 aim, bool snap)
        {
            if (LifeState != CoopLifeState.Alive) return;
            _targetPos = pos;
            _targetFacing = facingX;
            if (aim.sqrMagnitude > 0.0001f) _targetAim = aim.normalized;
            if (snap || !_poseInitialized)
            {
                transform.position = pos;
                _poseInitialized = true;
            }
        }

        public void InitHostHealth(int hp, int maxHp, int maxShp, int shp)
        {
            MaxHp = Mathf.Clamp(maxHp, 1, 20);
            Hp = Mathf.Clamp(hp, 1, MaxHp);
            MaxShp = Mathf.Clamp(maxShp, 0, 20 - MaxHp);
            Shp = Mathf.Clamp(shp, 0, MaxShp);
            LifeState = CoopLifeState.Alive;
            ReviveProgress = 0f;
            _invincibleUntil = 0f;
            SetOfflineVisual(false);
            SetDownedVisual(false);
        }

        // 远端开火：由主机 HandleFire 或客户端快照 Firing 触发，驱动克隆枪的 Attack 动画（含枪口特效）。
        // 节流避免高射速时每帧重置动画。
        public void TriggerShoot()
        {
            if (_gunAnimators.Count == 0) return;
            float now = Time.unscaledTime;
            if (now < _nextShootTriggerAt) return;
            _nextShootTriggerAt = now + 0.06f;
            for (int i = 0; i < _gunAnimators.Count; i++)
            {
                Animator a = _gunAnimators[i];
                if (a == null || a.runtimeAnimatorController == null) continue;
                if (!HasAnimParam(a, "Attack")) continue;
                try { a.SetTrigger("Attack"); } catch { }
            }
        }

        private static bool HasAnimParam(Animator a, string param)
        {
            if (a == null) return false;
            AnimatorControllerParameter[] ps = a.parameters;
            for (int i = 0; i < ps.Length; i++)
            {
                if (ps[i].name == param) return true;
            }
            return false;
        }

        // 远端角色动画：按插值后的移动速度在 Idle / Run 之间切原版触发器；倒地/离线尸体保持 Idle。
        private void UpdateBodyAnimation()
        {
            if (_bodyAnimators.Count == 0) return;
            bool moving = !_offlineVisual && !_downedVisual && LifeState == CoopLifeState.Alive && _smoothedSpeed > 0.35f;
            int want = moving ? 1 : 0;
            if (want == _bodyAnimState) return;
            _bodyAnimState = want;
            for (int i = 0; i < _bodyAnimators.Count; i++)
            {
                Animator a = _bodyAnimators[i];
                if (a == null || a.runtimeAnimatorController == null) continue;
                try
                {
                    if (HasAnimParam(a, "Idle")) a.ResetTrigger("Idle");
                    if (HasAnimParam(a, "Walk")) a.ResetTrigger("Walk");
                    if (HasAnimParam(a, "Run")) a.ResetTrigger("Run");
                    if (want == 1)
                    {
                        if (HasAnimParam(a, "Run")) a.SetTrigger("Run");
                        else if (HasAnimParam(a, "Walk")) a.SetTrigger("Walk");
                    }
                    else if (HasAnimParam(a, "Idle"))
                    {
                        a.SetTrigger("Idle");
                    }
                }
                catch { }
            }
        }

        private void Update()
        {
            if (_pendingGunVisual != null && Time.frameCount >= _pendingGunFrame)
            {
                GameObject gv = _pendingGunVisual;
                _pendingGunVisual = null;
                if (gv != null) gv.SetActive(true);
            }
            if (!_poseInitialized) return;
            Vector3 cur = transform.position;
            float distSqr = (cur - _targetPos).sqrMagnitude;
            if (distSqr > 64f)
            {
                // 相距太远（传送/瞬移）直接吸附，避免长距离拖尾。
                transform.position = _targetPos;
            }
            else
            {
                float t = 1f - Mathf.Exp(-22f * Time.deltaTime);
                transform.position = Vector3.Lerp(cur, _targetPos, t);
            }
            float dt = Time.deltaTime;
            if (dt > 0.0001f)
            {
                Vector3 posNow = transform.position;
                if (_hasLastAnimPos)
                {
                    float sp = Vector3.Distance(posNow, _lastAnimPos) / dt;
                    _smoothedSpeed = Mathf.Lerp(_smoothedSpeed, sp, 1f - Mathf.Exp(-12f * dt));
                }
                _lastAnimPos = posNow;
                _hasLastAnimPos = true;
            }
            ApplyVisualPose(_targetFacing, _targetAim);
            UpdateBodyAnimation();
        }

        private void ApplyVisualPose(float facingX, Vector2 aim)
        {
            bool flip = facingX < 0f;
            for (int i = 0; i < _bodyRenderers.Count; i++)
            {
                SpriteRenderer sr = _bodyRenderers[i];
                if (sr == null) continue;
                // 以当前 flipX 为基准翻转；蓝图里原本的 flipX 一般是 false。
                sr.flipX = flip;
            }
            if (_gunRoot != null)
            {
                float angle = Mathf.Atan2(aim.y, aim.x) * Mathf.Rad2Deg;
                _gunRoot.position = transform.position;
                _gunRoot.rotation = Quaternion.Euler(0f, 0f, angle);
                bool gunFlipY = angle > 90f || angle < -90f;
                _gunRoot.localScale = new Vector3(1f, gunFlipY ? -1f : 1f, 1f);
            }
        }

        public void HostTakeHit(int damage)
        {
            if (!IsHostSide || LifeState != CoopLifeState.Alive) return;
            if (Time.time < _invincibleUntil) return;
            if (damage <= 0) damage = 1;
            for (int i = 0; i < damage; i++)
            {
                if (Shp > 0) Shp--;
                else Hp--;
                if (Hp <= 0) break;
            }
            Hp = Mathf.Max(0, Hp);
            _invincibleUntil = Time.time + 1f;
            CoopSession session = CoopSession.Instance;
            if (session != null) session.OnHostProxyHurt(this);
            if (Hp <= 0)
            {
                // 0.4.0：血量归零不再直接结束对局，而是转为倒地等待队友救援
                SetHostDowned();
                if (session != null) session.OnHostProxyDowned(this);
            }
        }

        public void MarkSnapshotHealth()
        {
            LastHp = Hp;
            LastMaxHp = MaxHp;
            LastShp = Shp;
        }

        public void DestroySelf()
        {
            if (this != null && gameObject != null) Destroy(gameObject);
        }
    }

    // 主机侧代理受击盒：逻辑对齐原版 PlayerHealth.CheckCollision（按标签过滤 + AIComponent.damageToPlayer）。
    internal sealed class CoopProxyHurtbox : MonoBehaviour
    {
        private CoopProxyAvatar _avatar;
        private static readonly string[] Vulnerable = { "Enemy", "HarmfulToPlayer", "EProjectile" };

        private void Awake()
        {
            _avatar = GetComponentInParent<CoopProxyAvatar>();
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            Handle(other);
        }

        private void OnCollisionEnter2D(Collision2D collision)
        {
            Handle(collision.collider);
        }

        private void Handle(Collider2D other)
        {
            if (_avatar == null || other == null) return;
            Transform root = other.transform.root;
            if (root == transform.root) return; // 忽略自身
            string tag = other.gameObject.tag;
            bool vulnerable = false;
            for (int i = 0; i < Vulnerable.Length; i++)
            {
                if (!string.IsNullOrEmpty(tag) && tag.Contains(Vulnerable[i])) { vulnerable = true; break; }
            }
            if (!vulnerable) return;
            AIComponent ai = other.GetComponent<AIComponent>();
            if (ai == null) ai = other.GetComponentInParent<AIComponent>();
            int dmg = ai != null ? ai.damageToPlayer : 1;

            // 0.4.3：房客没有本地敌人，怪物近身命中时由主机把击退方向/力度发给对应房客；
            // 只对近身接触（Enemy）生效，敌方弹体（EProjectile）不触发。原版敌人预制体本身没有 Knockback 组件，
            // 因此读不到 knockbackForce 时使用可配置的 EnemyKnockbackForce 兜底，保证房客有受击位移。
            bool isProjectile = !string.IsNullOrEmpty(tag)
                && (tag.Contains("Projectile") || tag.Contains("EProjectile"));
            if (!isProjectile && _avatar.IsAlive)
            {
                CoopSession sess = CoopSession.Instance;
                if (sess != null && sess.IsHostActive)
                {
                    Vector2 dir = Vector2.zero;
                    float force = 0f;
                    MoveComponent2D emc = other.GetComponentInParent<MoveComponent2D>();
                    if (emc != null) dir = emc.vectorLastFrame;
                    if (dir.sqrMagnitude < 0.0001f)
                    {
                        dir = (Vector2)_avatar.transform.position - (Vector2)other.transform.position;
                    }
                    Knockback kb = other.GetComponentInParent<Knockback>();
                    if (kb != null && kb.knockbackForce > 0f) force = kb.knockbackForce;
                    if (force <= 0f) force = LanCoopPlugin.EnemyKnockbackForce;
                    if (dir.sqrMagnitude > 0.0001f && force > 0f)
                    {
                        sess.SendKnockbackToMember(_avatar, dir.normalized, force);
                    }
                }
            }

            _avatar.HostTakeHit(dmg);
        }
    }
}
