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

        // 主机权威血量（客户端侧不使用）
        public int Hp;
        public int MaxHp = 3;
        public int Shp;
        public int MaxShp = 3;
        public bool IsAlive => Hp > 0;
        public bool IsHostSide { get; private set; }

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

        public static CoopProxyAvatar Create(PlayerController localPlayer, Vector3 position, bool hostSide, string name)
        {
            GameObject root = new GameObject(name);
            root.transform.position = position;
            CoopProxyAvatar avatar = root.AddComponent<CoopProxyAvatar>();
            avatar.IsHostSide = hostSide;
            avatar.BuildVisual(localPlayer, hostSide);
            avatar.SetPositionImmediate(position);
            return avatar;
        }

        private void BuildVisual(PlayerController localPlayer, bool hostSide)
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

            _bodyRenderers = CoopVisuals.CreateRenderers(transform, _visual.Body, "Body");
            if (_visual.Shadow.Count > 0) CoopVisuals.CreateRenderers(transform, _visual.Shadow, "Shadow");

            // 枪单独挂在一个会随瞄准方向旋转的根节点下。
            GameObject gunGo = new GameObject("GunRoot");
            gunGo.transform.SetParent(transform, false);
            _gunRoot = gunGo.transform;
            _gunRenderers = CoopVisuals.CreateRenderers(_gunRoot, _visual.Gun, "Gun");

            if (hostSide)
            {
                BuildHurtbox();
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
        }

        public void SetPositionImmediate(Vector3 pos)
        {
            _targetPos = pos;
            transform.position = pos;
            _poseInitialized = true;
        }

        // 客户端输入到达时调用（主机侧）
        public void ApplyPeerInput(Vector3 pos, float facingX, Vector2 aim, int reportedMaxHp, int reportedMaxShp)
        {
            _targetPos = pos;
            _targetFacing = facingX;
            if (aim.sqrMagnitude > 0.0001f) _targetAim = aim.normalized;
            _lastInputTime = Time.unscaledTime;

            if (IsHostSide)
            {
                int newMax = Mathf.Clamp(reportedMaxHp, 1, 20);
                if (newMax != MaxHp)
                {
                    int delta = newMax - MaxHp;
                    MaxHp = newMax;
                    if (delta > 0) Hp = Mathf.Clamp(Hp + delta, 0, MaxHp); // 与原版 maxHP 提升时同步加血一致
                    else Hp = Mathf.Clamp(Hp, 0, MaxHp);
                }
                MaxShp = Mathf.Clamp(reportedMaxShp, 0, 20 - MaxHp);
                Shp = Mathf.Clamp(Shp, 0, MaxShp);
            }
        }

        // 快照里主机玩家姿态（客户端侧显示主机头像）
        public void ApplyRemotePose(Vector3 pos, float facingX, Vector2 aim, bool snap)
        {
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
            _invincibleUntil = 0f;
        }

        private void Update()
        {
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
            ApplyVisualPose(_targetFacing, _targetAim);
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
            if (!IsHostSide || !IsAlive) return;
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
            if (session != null) session.OnHostProxyHurt();
            if (Hp <= 0 && session != null) session.OnHostProxyDied();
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
            int dmg = ai != null ? ai.damageToPlayer : 1;
            _avatar.HostTakeHit(dmg);
        }
    }
}
