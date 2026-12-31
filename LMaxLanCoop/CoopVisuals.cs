using System;
using System.Collections.Generic;
using flanne;
using flanne.Pickups;
using UnityEngine;

namespace LMaxLanCoop
{
    // 精灵蓝图：只保存渲染所需数据，绝不实例化带脚本的原预制体，避免触发 Awake/AI 逻辑。
    internal sealed class SpriteBlueprint
    {
        public Sprite Sprite;
        public Color Color;
        public int SortingLayerId;
        public int SortingOrder;
        public Material Material;
        public Vector3 LocalPosition;
        public Quaternion LocalRotation;
        public Vector3 LocalScale;
        public bool FlipX;
        public bool FlipY;
        public bool Enabled;
        public int Layer;
    }

    internal static class CoopVisuals
    {
        private static readonly Dictionary<string, List<SpriteBlueprint>> s_poolBlueprints = new Dictionary<string, List<SpriteBlueprint>>();
        private static readonly HashSet<string> s_loggedMissing = new HashSet<string>();

        public static List<SpriteBlueprint> CaptureBlueprints(Transform root, Func<SpriteRenderer, bool> filter = null)
        {
            var list = new List<SpriteBlueprint>();
            if (root == null) return list;
            var renderers = root.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                SpriteRenderer sr = renderers[i];
                if (sr == null || sr.sprite == null) continue;
                if (filter != null && !filter(sr)) continue;
                list.Add(CaptureOne(root, sr));
            }
            return list;
        }

        public static SpriteBlueprint CaptureOne(Transform root, SpriteRenderer sr)
        {
            // 以 root 为参考系保存局部变换，这样新根节点放在任意位置时相对布局保持一致。
            Vector3 worldPos = sr.transform.position;
            Quaternion worldRot = sr.transform.rotation;
            Vector3 localPos = root.InverseTransformPoint(worldPos);
            Quaternion localRot = Quaternion.Inverse(root.rotation) * worldRot;
            Vector3 rootScale = root.lossyScale;
            Vector3 childScale = sr.transform.lossyScale;
            Vector3 localScale = new Vector3(
                Mathf.Abs(rootScale.x) > 0.0001f ? childScale.x / rootScale.x : childScale.x,
                Mathf.Abs(rootScale.y) > 0.0001f ? childScale.y / rootScale.y : childScale.y,
                Mathf.Abs(rootScale.z) > 0.0001f ? childScale.z / rootScale.z : childScale.z);
            // Unity 局部旋转下的反向缩放处理从简，MVP 只展示精灵朝向与大小。
            if (sr.transform.lossyScale.x < 0 != rootScale.x < 0) localScale.x = -localScale.x;
            if (sr.transform.lossyScale.y < 0 != rootScale.y < 0) localScale.y = -localScale.y;
            return new SpriteBlueprint
            {
                Sprite = sr.sprite,
                Color = sr.color,
                SortingLayerId = sr.sortingLayerID,
                SortingOrder = sr.sortingOrder,
                Material = sr.sharedMaterial,
                LocalPosition = localPos,
                LocalRotation = localRot,
                LocalScale = localScale,
                FlipX = sr.flipX,
                FlipY = sr.flipY,
                Enabled = sr.enabled,
                Layer = sr.gameObject.layer,
            };
        }

        public static List<SpriteRenderer> CreateRenderers(Transform parent, List<SpriteBlueprint> blueprints, string namePrefix = "v")
        {
            var result = new List<SpriteRenderer>(blueprints.Count);
            for (int i = 0; i < blueprints.Count; i++)
            {
                SpriteBlueprint bp = blueprints[i];
                GameObject go = new GameObject(namePrefix + i);
                go.layer = bp.Layer;
                go.transform.SetParent(parent, false);
                go.transform.localPosition = bp.LocalPosition;
                go.transform.localRotation = bp.LocalRotation;
                go.transform.localScale = bp.LocalScale;
                SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = bp.Sprite;
                sr.color = bp.Color;
                sr.sortingLayerID = bp.SortingLayerId;
                sr.sortingOrder = bp.SortingOrder;
                if (bp.Material != null) sr.sharedMaterial = bp.Material;
                sr.flipX = bp.FlipX;
                sr.flipY = bp.FlipY;
                sr.enabled = bp.Enabled;
                result.Add(sr);
            }
            return result;
        }

        public static List<SpriteBlueprint> GetPoolBlueprints(string poolTag)
        {
            if (string.IsNullOrEmpty(poolTag)) return null;
            if (s_poolBlueprints.TryGetValue(poolTag, out List<SpriteBlueprint> cached)) return cached;
            ObjectPooler op = ObjectPooler.SharedInstance;
            List<SpriteBlueprint> bps = null;
            if (op != null && op.itemDictionary != null
                && op.itemDictionary.TryGetValue(poolTag, out ObjectPoolItem item)
                && item != null && item.objectToPool != null)
            {
                // 不要用 activeInHierarchy 过滤：item.objectToPool 是预制体模板（不在场景层级中），
                // 对象池里的实例在池中也是 inactive 的，用 activeInHierarchy 会把所有精灵都过滤掉，
                // 导致客户端只剩兜底圆点。这里改为只检查 SpriteRenderer.enabled。
                bps = CaptureBlueprints(item.objectToPool.transform, sr => sr.enabled);
            }
            // 池里已有实例时再兜底尝试一次（某些池可能没有走 itemDictionary，但实例已生成）。
            if ((bps == null || bps.Count == 0) && op != null && op.pooledObjectsDictionary != null
                && op.pooledObjectsDictionary.TryGetValue(poolTag, out List<GameObject> pooled))
            {
                for (int i = 0; i < pooled.Count && (bps == null || bps.Count == 0); i++)
                {
                    if (pooled[i] != null) bps = CaptureBlueprints(pooled[i].transform, sr => sr.enabled);
                }
            }
            // 客户端连接较早时个别怪物池可能还没注册，直接按 tag 在已加载对象/预制体里找同名模板兜底。
            if (bps == null || bps.Count == 0)
            {
                GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (int i = 0; i < all.Length && (bps == null || bps.Count == 0); i++)
                {
                    GameObject go = all[i];
                    if (go != null && go.name == poolTag) bps = CaptureBlueprints(go.transform, sr => sr.enabled);
                }
            }
            if (bps == null || bps.Count == 0)
            {
                if (s_loggedMissing.Add(poolTag))
                {
                    LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] 客户端找不到对象池精灵模板，先用兜底圆点显示: " + poolTag);
                }
                return null;
            }
            s_poolBlueprints[poolTag] = bps;
            return bps;
        }

        public static void ClearPoolBlueprintCache()
        {
            s_poolBlueprints.Clear();
            s_loggedMissing.Clear();
            s_fallbackSprite = null;
        }

        public static void RegisterPoolBlueprints(string tag, List<SpriteBlueprint> bps)
        {
            if (!string.IsNullOrEmpty(tag) && bps != null && bps.Count > 0)
            {
                s_poolBlueprints[tag] = bps;
            }
        }

        public static readonly string[] PickupPuppetTags = { "@pickup0", "@pickup1", "@pickup2" };

        /// <summary>
        /// 0.4.0：获取地面拾取物（0=经验、1=回血、2=护盾）的精灵蓝图。
        /// 客户端不刷原版拾取物，需要从对象池模板或场景现有拾取物里抓取外观后再显示主机同步的拾取物木偶。
        /// </summary>
        public static List<SpriteBlueprint> GetPickupBlueprints(byte kind)
        {
            if (kind > 2) kind = 0;
            string tag = PickupPuppetTags[kind];
            if (s_poolBlueprints.TryGetValue(tag, out List<SpriteBlueprint> cached)) return cached;
            List<SpriteBlueprint> found = null;
            try
            {
                ObjectPooler op = ObjectPooler.SharedInstance;
                if (op != null && op.itemDictionary != null)
                {
                    foreach (var kv in op.itemDictionary)
                    {
                        ObjectPoolItem item = kv.Value;
                        if (item == null || item.objectToPool == null) continue;
                        if (PickupKindOf(item.objectToPool) == kind)
                        {
                            found = CaptureBlueprints(item.objectToPool.transform, sr => sr.enabled);
                            if (found.Count > 0) break;
                        }
                    }
                }
                if (found == null || found.Count == 0)
                {
                    Pickup[] pickups = Resources.FindObjectsOfTypeAll<Pickup>();
                    for (int i = 0; i < pickups.Length; i++)
                    {
                        Pickup p = pickups[i];
                        if (p != null && PickupKindOf(p.gameObject) == kind)
                        {
                            found = CaptureBlueprints(p.transform, sr => sr.enabled);
                            if (found.Count > 0) break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 捕获拾取物蓝图失败: " + ex.Message);
            }
            if (found != null && found.Count > 0)
            {
                s_poolBlueprints[tag] = found;
                return found;
            }
            return null;
        }

        private static int PickupKindOf(GameObject go)
        {
            if (go == null) return -1;
            if (go.GetComponent<XPPickup>() != null) return 0;
            if (go.GetComponent<HPPickup>() != null) return 1;
            if (go.GetComponent<SHPPickup>() != null) return 2;
            return -1;
        }

        private static Sprite s_fallbackSprite;

        public static List<SpriteBlueprint> CreateFallbackBlueprints(Color color, float size)
        {
            if (s_fallbackSprite == null)
            {
                // 运行时生成一个小圆点精灵，用于客户端缺少某弹体池时的兜底显示。
                const int n = 16;
                Texture2D tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        float dx = (x + 0.5f) / n * 2f - 1f;
                        float dy = (y + 0.5f) / n * 2f - 1f;
                        tex.SetPixel(x, y, dx * dx + dy * dy <= 1f ? new Color(1, 1, 1, 1) : new Color(1, 1, 1, 0));
                    }
                }
                tex.Apply();
                s_fallbackSprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), n);
            }
            return new List<SpriteBlueprint>
            {
                new SpriteBlueprint
                {
                    Sprite = s_fallbackSprite,
                    Color = color,
                    SortingLayerId = 0,
                    SortingOrder = 10,
                    Material = null,
                    LocalPosition = Vector3.zero,
                    LocalRotation = Quaternion.identity,
                    LocalScale = new Vector3(size, size, 1f),
                    FlipX = false,
                    FlipY = false,
                    Enabled = true,
                    Layer = 0,
                }
            };
        }
    }

    // 客户端世界实体（敌人/弹体/投射物）的纯表现木偶：无脚本、无碰撞，只按快照做插值移动。
    internal sealed class NetPuppet : MonoBehaviour
    {
        public string PoolTag;
        public bool IsBullet;
        private Vector3 _targetPos;
        private Quaternion _targetRot;
        private Vector3 _targetScale;
        private bool _initialized;
        private float _baseRadius = 0.3f;

        // 记录根节点缩放为 1 时精灵的包围半径（由 PuppetPool 创建渲染器后计算一次）。
        public void SetBaseRadius(float radius)
        {
            _baseRadius = Mathf.Clamp(radius, 0.08f, 8f);
        }

        // 给自动托管目标桥使用的近似世界半径（按当前根节点缩放换算）。
        public float TargetRadius
        {
            get
            {
                Vector3 s = transform.lossyScale;
                float m = Mathf.Max(0.01f, Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y)));
                return _baseRadius * m;
            }
        }

        public void SetState(Vector3 pos, float rotationZ, float scaleX, float scaleY, bool snap)
        {
            _targetPos = pos;
            _targetRot = Quaternion.Euler(0f, 0f, rotationZ);
            _targetScale = new Vector3(scaleX, scaleY, 1f);
            if (!_initialized || snap)
            {
                _initialized = true;
                transform.position = _targetPos;
                transform.rotation = _targetRot;
                transform.localScale = _targetScale;
            }
        }

        private void Update()
        {
            if (!_initialized) return;
            // 指数平滑，帧率无关；弹体比怪物更紧一些。
            float k = IsBullet ? 35f : 20f;
            float t = 1f - Mathf.Exp(-k * Time.deltaTime);
            transform.position = Vector3.Lerp(transform.position, _targetPos, t);
            transform.rotation = Quaternion.Slerp(transform.rotation, _targetRot, t);
            transform.localScale = Vector3.Lerp(transform.localScale, _targetScale, t);
        }
    }

    // 木偶对象池：按 poolTag 复用，缺少蓝图时使用兜底圆点。
    internal sealed class PuppetPool
    {
        private readonly Dictionary<string, Stack<NetPuppet>> _free = new Dictionary<string, Stack<NetPuppet>>();
        private readonly bool _isBullet;

        public PuppetPool(bool isBullet)
        {
            _isBullet = isBullet;
        }

        public NetPuppet Acquire(string poolTag)
        {
            if (_free.TryGetValue(poolTag, out Stack<NetPuppet> stack) && stack.Count > 0)
            {
                NetPuppet reused = stack.Pop();
                reused.gameObject.SetActive(true);
                return reused;
            }
            return Create(poolTag);
        }

        private NetPuppet Create(string poolTag)
        {
            GameObject go = new GameObject((_isBullet ? "NetBullet_" : "NetEnemy_") + poolTag);
            NetPuppet puppet = go.AddComponent<NetPuppet>();
            puppet.PoolTag = poolTag;
            puppet.IsBullet = _isBullet;
            List<SpriteBlueprint> bps;
            if (poolTag != null && poolTag.StartsWith("@pickup", StringComparison.Ordinal))
            {
                byte kind = 0;
                if (poolTag.Length > 7) byte.TryParse(poolTag.Substring(7, 1), out kind);
                bps = CoopVisuals.GetPickupBlueprints(kind);
            }
            else
            {
                bps = CoopVisuals.GetPoolBlueprints(poolTag);
            }
            if (bps == null || bps.Count == 0)
            {
                Color fallbackColor = _isBullet ? new Color(1f, 0.9f, 0.3f, 1f) : new Color(1f, 0.3f, 0.3f, 1f);
                float fallbackSize = _isBullet ? 0.15f : 0.6f;
                if (poolTag == CoopVisuals.PickupPuppetTags[0]) { fallbackColor = new Color(0.4f, 0.9f, 1f, 1f); fallbackSize = 0.35f; }
                else if (poolTag == CoopVisuals.PickupPuppetTags[1]) { fallbackColor = new Color(1f, 0.35f, 0.4f, 1f); fallbackSize = 0.4f; }
                else if (poolTag == CoopVisuals.PickupPuppetTags[2]) { fallbackColor = new Color(0.45f, 0.65f, 1f, 1f); fallbackSize = 0.4f; }
                bps = CoopVisuals.CreateFallbackBlueprints(fallbackColor, fallbackSize);
            }
            CoopVisuals.CreateRenderers(go.transform, bps);
            // 计算木偶的近似包围半径：此时根节点在原点且缩放为 1，直接读精灵世界包围盒即可。
            float baseRadius = _isBullet ? 0.08f : 0.25f;
            SpriteRenderer[] srs = go.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < srs.Length; i++)
            {
                SpriteRenderer sr = srs[i];
                if (sr == null || sr.sprite == null) continue;
                Bounds b = sr.bounds;
                float extent = Mathf.Max(b.extents.x, b.extents.y);
                if (extent > baseRadius) baseRadius = extent;
            }
            puppet.SetBaseRadius(baseRadius);
            return puppet;
        }

        public void Release(NetPuppet puppet)
        {
            if (puppet == null) return;
            puppet.gameObject.SetActive(false);
            string tag = puppet.PoolTag ?? string.Empty;
            if (!_free.TryGetValue(tag, out Stack<NetPuppet> stack))
            {
                stack = new Stack<NetPuppet>();
                _free[tag] = stack;
            }
            if (stack.Count >= 128)
            {
                UnityEngine.Object.Destroy(puppet.gameObject);
                return;
            }
            stack.Push(puppet);
        }

        public void DestroyAll()
        {
            foreach (var kv in _free)
            {
                while (kv.Value.Count > 0) UnityEngine.Object.Destroy(kv.Value.Pop().gameObject);
            }
            _free.Clear();
        }
    }
}
