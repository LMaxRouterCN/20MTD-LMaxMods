using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.AISpecials;
using TMPro;
using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.4.1 池化特效回放：把主机/其他玩家触发过的对象池特效，以“纯视觉克隆”的方式在本地重放。
    /// 只保留渲染相关的动画脚本（SpriteFX / SpriteFXRealtime / WorldTextPopup / TMP 文本），
    /// 去掉所有伤害、碰撞、物理、音效与业务脚本，避免回放影响本机权威状态或造成回音循环。
    /// 0.4.5：新增实例标识（originId+fxId）、附着目标（enemy netId）与停止通知，用于持续跟随目标的特效（如挂敌人的 BurnFX）。
    /// </summary>
    internal static class CoopFx
    {
        private static CoopFxReplayManager _manager;

        public static void Play(uint originId, int fxId, byte attachKind, int attachNetId, Vector2 attachOffset,
            string tag, string prefabName, Vector3 position, float rotZ, Vector2 scale,
            float life, byte flags, string text, Color32 color)
        {
            CoopFxReplayManager mgr = EnsureManager();
            if (mgr == null) return;
            mgr.Play(originId, fxId, attachKind, attachNetId, attachOffset, tag, prefabName, position, rotZ, scale, life, flags, text, color);
        }

        // 0.4.5：源端对象被停用/回收时通知对端结束对应特效，避免附着在敌人身上的火焰等持续特效残留
        public static void Stop(uint originId, int fxId)
        {
            if (_manager != null) _manager.Stop(originId, fxId);
        }

        public static void ResetAll()
        {
            if (_manager != null) _manager.ResetAll();
        }

        private static CoopFxReplayManager EnsureManager()
        {
            if (_manager != null) return _manager;
            GameObject go = new GameObject("LMaxLanCoopFxReplay");
            Object.DontDestroyOnLoad(go);
            _manager = go.AddComponent<CoopFxReplayManager>();
            return _manager;
        }
    }

    internal sealed class CoopFxReplayManager : MonoBehaviour
    {
        private sealed class ActiveFx
        {
            public long Key;
            public string Tag;
            public GameObject Go;
            public float ExpireAt;
            public float StartedAt;
            // 0.4.5：附着目标（1=敌方 netId）与相对目标的固定世界偏移；0 表示静态特效
            public byte AttachKind;
            public int AttachNetId;
            public Vector3 AttachOffset;
            public bool SeenTarget;
        }

        private Transform _holder;
        private readonly Dictionary<string, GameObject> _templates = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, Stack<GameObject>> _pools = new Dictionary<string, Stack<GameObject>>();
        private readonly List<ActiveFx> _active = new List<ActiveFx>();
        private readonly Dictionary<long, ActiveFx> _activeByKey = new Dictionary<long, ActiveFx>();
        private readonly HashSet<string> _missingLogged = new HashSet<string>();

        // 可安全在纯视觉回放里保留的脚本类名（其余 MonoBehaviour 包括 TMP_Text 都按白名单处理）
        private static readonly HashSet<string> s_visualScriptNames = new HashSet<string>
        {
            "SpriteFX",
            "SpriteFXRealtime",
            "WorldTextPopup",
        };

        private void Awake()
        {
            EnsureHolder();
        }

        private void EnsureHolder()
        {
            if (_holder != null) return;
            GameObject h = new GameObject("FxReplayHolder");
            h.transform.SetParent(transform, false);
            h.SetActive(true);
            _holder = h.transform;
        }

        // 进入新一局 Battle 时清空上一局克隆出来的模板与池实例（原场景模板已卸载，不能留着旧引用）
        public void ResetAll()
        {
            for (int i = 0; i < _active.Count; i++)
            {
                if (_active[i] != null && _active[i].Go != null) Destroy(_active[i].Go);
            }
            _active.Clear();
            _activeByKey.Clear();
            foreach (var kv in _pools)
            {
                if (kv.Value == null) continue;
                foreach (GameObject go in kv.Value)
                {
                    if (go != null) Destroy(go);
                }
            }
            _pools.Clear();
            foreach (var kv in _templates)
            {
                if (kv.Value != null) Destroy(kv.Value);
            }
            _templates.Clear();
            _missingLogged.Clear();
            if (_holder != null) Destroy(_holder.gameObject);
            _holder = null;
            EnsureHolder();
        }

        public void Play(uint originId, int fxId, byte attachKind, int attachNetId, Vector2 attachOffset,
            string tag, string prefabName, Vector3 position, float rotZ, Vector2 scale,
            float life, byte flags, string text, Color32 color)
        {
            if (string.IsNullOrEmpty(tag)) return;
            // 同一个源实例的新事件先结束旧回放，避免复用实例 id 时残留一条旧特效
            long key = MakeKey(originId, fxId);
            StopInternal(key);

            GameObject go = Acquire(tag, prefabName);
            if (go == null) return;

            Transform tr = go.transform;
            tr.position = new Vector3(position.x, position.y, 0f);
            tr.rotation = Quaternion.Euler(0f, 0f, rotZ);
            tr.localScale = new Vector3(scale.x, scale.y, 1f);

            if (!string.IsNullOrEmpty(text))
            {
                TMP_Text[] tmps = go.GetComponentsInChildren<TMP_Text>(true);
                for (int i = 0; i < tmps.Length; i++)
                {
                    if (tmps[i] == null) continue;
                    tmps[i].text = text;
                    tmps[i].color = color;
                }
            }
            if (flags != 0)
            {
                bool fx = (flags & 1) != 0;
                bool fy = (flags & 2) != 0;
                SpriteRenderer[] srs = go.GetComponentsInChildren<SpriteRenderer>(true);
                for (int i = 0; i < srs.Length; i++)
                {
                    if (srs[i] == null || !srs[i].gameObject.activeSelf) continue;
                    srs[i].flipX = fx;
                    srs[i].flipY = fy;
                }
            }

            go.SetActive(true);
            // 粒子系统统一 Restart 播放，兼容池化克隆被复用时残留的停止状态
            ParticleSystem[] pss = go.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < pss.Length; i++)
            {
                if (pss[i] == null) continue;
                try { pss[i].Play(true); } catch { }
            }

            ActiveFx entry = new ActiveFx();
            entry.Key = key;
            entry.Tag = tag;
            entry.Go = go;
            entry.AttachKind = attachKind;
            entry.AttachNetId = attachNetId;
            entry.AttachOffset = new Vector3(attachOffset.x, attachOffset.y, 0f);
            entry.StartedAt = Time.time;
            entry.ExpireAt = Time.time + Mathf.Clamp(life > 0f ? life : 2f, 0.15f, 10f);
            _active.Add(entry);
            _activeByKey[key] = entry;
        }

        public void Stop(uint originId, int fxId)
        {
            StopInternal(MakeKey(originId, fxId));
        }

        private static long MakeKey(uint originId, int fxId)
        {
            return ((long)originId << 32) | (uint)fxId;
        }

        private void StopInternal(long key)
        {
            ActiveFx e;
            if (!_activeByKey.TryGetValue(key, out e)) return;
            _activeByKey.Remove(key);
            _active.Remove(e);
            if (e == null) return;
            DeactivateAndPool(e.Go, e.Tag);
        }

        private void DeactivateAndPool(GameObject go, string tag)
        {
            if (go == null) return;
            if (go.activeSelf) go.SetActive(false);
            Stack<GameObject> stack;
            if (tag != null && _pools.TryGetValue(tag, out stack) && stack != null) stack.Push(go);
            else Destroy(go);
        }

        private GameObject Acquire(string tag, string prefabName)
        {
            EnsureHolder();
            Stack<GameObject> stack;
            if (_pools.TryGetValue(tag, out stack) && stack != null)
            {
                while (stack.Count > 0)
                {
                    GameObject pooled = stack.Pop();
                    if (pooled != null) return pooled;
                }
            }
            GameObject tpl = GetOrCreateTemplate(tag, prefabName);
            if (tpl == null) return null;
            GameObject inst = Instantiate(tpl, _holder, false);
            inst.name = "FxReplay_" + tag;
            inst.SetActive(false);
            return inst;
        }

        private GameObject GetOrCreateTemplate(string tag, string prefabName)
        {
            GameObject cached;
            if (_templates.TryGetValue(tag, out cached) && cached != null) return cached;

            GameObject src = FindSourceTemplate(tag, prefabName);
            if (src == null)
            {
                if (_missingLogged.Add(tag))
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 特效回放找不到模板 tag=" + tag + " prefab=" + prefabName);
                return null;
            }

            GameObject tpl = Instantiate(src, _holder, false);
            tpl.name = "FxTpl_" + tag;
            tpl.SetActive(false);
            StripToVisualOnly(tpl);
            _templates[tag] = tpl;
            _pools[tag] = new Stack<GameObject>();
            return tpl;
        }

        private GameObject FindSourceTemplate(string tag, string prefabName)
        {
            ObjectPooler op = ObjectPooler.SharedInstance;
            if (op != null && op.itemDictionary != null)
            {
                ObjectPoolItem item;
                if (op.itemDictionary.TryGetValue(tag, out item) && item != null && item.objectToPool != null)
                    return item.objectToPool;
            }

            string wantPrefab = NormalizeName(prefabName);
            string wantTag = NormalizeName(tag);

            // 0.8.1：范围落点弹体（EnemyAreaProjectile）的指示圈 / 爆炸预制体不在 ObjectPooler 里，
            // 但挂在已加载的 EnemyAreaProjectile 或 AIRandomAreaProjectileSpecial 资产字段上；按名字匹配取回模板。
            GameObject areaTemplate = FindAreaProjectileTemplate(wantPrefab, wantTag);
            if (areaTemplate != null) return areaTemplate;

            GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (int i = 0; i < all.Length; i++)
            {
                GameObject go = all[i];
                if (go == null) continue;
                if (go.name.StartsWith("FxReplay_") || go.name.StartsWith("FxTpl_")) continue;
                string n = NormalizeName(go.name);
                if (n != wantPrefab && n != wantTag) continue;
                bool visual = go.GetComponentInChildren<SpriteRenderer>(true) != null
                    || go.GetComponentInChildren<ParticleSystem>(true) != null
                    || go.GetComponentInChildren<TMP_Text>(true) != null;
                if (!visual) continue;
                return go;
            }
            return null;
        }

        // 0.8.1：从已加载的范围弹体组件 / 范围弹体技能资产上取指示圈与爆炸预制体引用，
        // 供纯视觉回放按预制体名匹配（不硬编码任何具体 Boss 的预制体名）。
        private static readonly FieldInfo AreaIndicatorPrefabField =
            typeof(EnemyAreaProjectile).GetField("indicatorPrefab", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo AreaDamagePrefabField =
            typeof(EnemyAreaProjectile).GetField("damagePrefab", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo AreaSpecialProjectileField =
            typeof(AIRandomAreaProjectileSpecial).GetField("projectilePrefab", BindingFlags.Instance | BindingFlags.NonPublic);

        private static GameObject FindAreaProjectileTemplate(string wantPrefab, string wantTag)
        {
            try
            {
                EnemyAreaProjectile[] loaded = Resources.FindObjectsOfTypeAll<EnemyAreaProjectile>();
                for (int i = 0; i < loaded.Length; i++)
                {
                    GameObject hit = MatchAreaProjectileTemplate(loaded[i], wantPrefab, wantTag);
                    if (hit != null) return hit;
                }
                AIRandomAreaProjectileSpecial[] specials = Resources.FindObjectsOfTypeAll<AIRandomAreaProjectileSpecial>();
                for (int i = 0; i < specials.Length; i++)
                {
                    AIRandomAreaProjectileSpecial special = specials[i];
                    if (special == null || AreaSpecialProjectileField == null) continue;
                    EnemyAreaProjectile proj = AreaSpecialProjectileField.GetValue(special) as EnemyAreaProjectile;
                    GameObject hit = MatchAreaProjectileTemplate(proj, wantPrefab, wantTag);
                    if (hit != null) return hit;
                }
            }
            catch (System.Exception)
            {
                // 资产扫描失败时回退到下方按 GameObject 名字扫描的通用路径
            }
            return null;
        }

        private static GameObject MatchAreaProjectileTemplate(EnemyAreaProjectile projectile, string wantPrefab, string wantTag)
        {
            if (projectile == null) return null;
            GameObject indicator = AreaIndicatorPrefabField != null ? AreaIndicatorPrefabField.GetValue(projectile) as GameObject : null;
            if (MatchesNormalizedName(indicator != null ? indicator.name : null, wantPrefab, wantTag)) return indicator;
            GameObject damage = AreaDamagePrefabField != null ? AreaDamagePrefabField.GetValue(projectile) as GameObject : null;
            if (MatchesNormalizedName(damage != null ? damage.name : null, wantPrefab, wantTag)) return damage;
            return null;
        }

        private static bool MatchesNormalizedName(string candidate, string wantPrefab, string wantTag)
        {
            string n = NormalizeName(candidate);
            if (string.IsNullOrEmpty(n)) return false;
            return (!string.IsNullOrEmpty(wantPrefab) && n == wantPrefab)
                || (!string.IsNullOrEmpty(wantTag) && n == wantTag);
        }

        private static string NormalizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            name = name.Trim();
            int idx = name.IndexOf(" (", System.StringComparison.Ordinal);
            if (idx > 0) name = name.Substring(0, idx);
            if (name.EndsWith("(Clone)", System.StringComparison.Ordinal))
                name = name.Substring(0, name.Length - "(Clone)".Length).Trim();
            return name;
        }

        // 纯视觉净化：保留 SpriteRenderer / Animator / ParticleSystem / TMP 文本与三种纯视觉动画脚本；
        // 其余 MonoBehaviour、碰撞体、刚体、音频全部移除，确保回放不会对本地实体造成伤害或再次触发游戏逻辑。
        private static void StripToVisualOnly(GameObject root)
        {
            MonoBehaviour[] scripts = root.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < scripts.Length; i++)
            {
                MonoBehaviour mb = scripts[i];
                if (mb == null) continue;
                string tn = mb.GetType().Name;
                bool keep = (mb is TMP_Text) || s_visualScriptNames.Contains(tn);
                if (keep) continue;
                mb.enabled = false;
                Destroy(mb);
            }
            Collider2D[] cols = root.GetComponentsInChildren<Collider2D>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null) continue;
                cols[i].enabled = false;
                Destroy(cols[i]);
            }
            Rigidbody2D[] rbs = root.GetComponentsInChildren<Rigidbody2D>(true);
            for (int i = 0; i < rbs.Length; i++)
            {
                if (rbs[i] == null) continue;
                rbs[i].simulated = false;
                Destroy(rbs[i]);
            }
            AudioSource[] audios = root.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audios.Length; i++)
            {
                if (audios[i] == null) continue;
                audios[i].enabled = false;
                Destroy(audios[i]);
            }
            // 0.4.9：不再隐藏 FogRevealRed/Blue 等子物体。它们位于第 8 层 FogOfWar，由 FogOfWarCamera 渲染进迷雾遮罩，
            // 是原版给燃烧敌人/火焰波叠加的“圆形照明/揭示”区域（主机上着火的怪物会发光的来源）。
            // 0.4.5 曾误当成要清理的残影隐藏，导致房客回放的特效失去这层圆形光照，与主机表现不一致。
        }

        private void Update()
        {
            if (_active.Count == 0) return;
            float now = Time.time;
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                ActiveFx e = _active[i];
                if (e == null)
                {
                    _active.RemoveAt(i);
                    continue;
                }
                if (e.Go == null || !e.Go.activeSelf || now >= e.ExpireAt)
                {
                    StopInternal(e.Key);
                    continue;
                }
                if (e.AttachKind == 1)
                {
                    // 0.4.5：附着在敌方单位上的持续特效（如 BurnFX）每帧跟随目标木偶；目标消失则立刻结束，不留原地残火
                    Vector3 targetPos;
                    if (CoopSession.TryResolveFxAttachPosition(e.AttachKind, e.AttachNetId, out targetPos))
                    {
                        e.Go.transform.position = targetPos + e.AttachOffset;
                        e.SeenTarget = true;
                    }
                    else if (e.SeenTarget || now - e.StartedAt > 0.5f)
                    {
                        StopInternal(e.Key);
                    }
                }
            }
        }
    }
}
