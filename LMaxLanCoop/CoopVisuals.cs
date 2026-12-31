using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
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
        private static readonly Dictionary<string, GameObject> s_poolTemplates = new Dictionary<string, GameObject>();
        private static readonly HashSet<string> s_loggedCloneTags = new HashSet<string>();

        // 资产名标准化：去掉 Unity 克隆后缀，便于 "PF_TreeMonster(Clone)" 与 "PF_TreeMonster" 互相匹配。
        public static string NormalizeAssetName(string assetName)
        {
            if (string.IsNullOrEmpty(assetName)) return string.Empty;
            string n = assetName;
            int idx = n.IndexOf(" (Clone)", StringComparison.Ordinal);
            if (idx >= 0) n = n.Substring(0, idx);
            idx = n.IndexOf("(Clone)", StringComparison.Ordinal);
            if (idx >= 0) n = n.Substring(0, idx);
            return n.Trim();
        }

        // 0.4.6：判断渲染器从自身到 root（不含 root）之间的 GameObject 是否都处于激活状态。
        // 不能直接用 activeInHierarchy：对象池模板/池中实例的根节点本身就是 inactive 的；
        // 也不能只看 sr.gameObject.activeSelf：会把挂在 root 自身上的主渲染器误当成隐藏（静态树就是这种结构）。
        // 这里只排除 root 以下被显式禁用的子物体（例如树上默认关闭的 VisibleInFog 眼睛、隐藏特效子节点）。
        private static bool IsActiveBelowRoot(Transform t, Transform root)
        {
            while (t != null && t != root)
            {
                if (!t.gameObject.activeSelf) return false;
                t = t.parent;
            }
            return true;
        }

        public static List<SpriteBlueprint> CaptureBlueprints(Transform root, Func<SpriteRenderer, bool> filter = null)
        {
            var list = new List<SpriteBlueprint>();
            if (root == null) return list;
            var renderers = root.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                SpriteRenderer sr = renderers[i];
                if (sr == null || sr.sprite == null) continue;
                // 0.4.6：跳过默认禁用的子物体渲染器，防止把树上关闭的 VisibleInFog 眼睛复制成常亮精灵。
                if (!IsActiveBelowRoot(sr.transform, root)) continue;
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
            // 客户端连接较早时个别怪物池可能还没注册，或静态树这类不在对象池的场景敌人：
            // 按标准化后的名字在已加载对象/预制体里找同名模板兜底。
            if (bps == null || bps.Count == 0)
            {
                GameObject tpl = FindPoolTemplate(poolTag);
                if (tpl != null) bps = CaptureBlueprints(tpl.transform, sr => sr.enabled);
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
            s_poolTemplates.Clear();
            s_loggedMissing.Clear();
            s_loggedCloneTags.Clear();
            s_fallbackSprite = null;
        }

        // 查找某个 poolTag 对应的原始模板（池内模板优先，其次同名的已加载预制体/场景对象）。
        public static GameObject FindPoolTemplate(string poolTag)
        {
            if (string.IsNullOrEmpty(poolTag)) return null;
            if (s_poolTemplates.TryGetValue(poolTag, out GameObject cached) && cached != null) return cached;
            GameObject found = null;
            ObjectPooler op = ObjectPooler.SharedInstance;
            if (op != null && op.itemDictionary != null
                && op.itemDictionary.TryGetValue(poolTag, out ObjectPoolItem item)
                && item != null && item.objectToPool != null)
            {
                found = item.objectToPool;
            }
            if (found == null && op != null && op.pooledObjectsDictionary != null
                && op.pooledObjectsDictionary.TryGetValue(poolTag, out List<GameObject> pooled))
            {
                for (int i = 0; i < pooled.Count; i++)
                {
                    if (pooled[i] != null) { found = pooled[i]; break; }
                }
            }
            if (found == null)
            {
                string want = NormalizeAssetName(poolTag);
                GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (int i = 0; i < all.Length; i++)
                {
                    GameObject go = all[i];
                    if (go == null) continue;
                    if (NormalizeAssetName(go.name) != want) continue;
                    if (go.GetComponentInChildren<SpriteRenderer>(true) == null) continue;
                    found = go;
                    break;
                }
            }
            if (found != null) s_poolTemplates[poolTag] = found;
            return found;
        }

        // 0.4.9：删除 HideFogRevealVisuals。原版模板里的 FogRevealRed/Blue 子物体位于第 8 层 FogOfWar，
        // 由场景里的 FogOfWarCamera 单独渲染进迷雾遮罩纹理，主相机（cullingMask 不含第 8 层）不会直接画出红/蓝圆盘；
        // 它们的作用是让火焰、燃烧敌人、火焰波等单位在黑暗迷雾中撑开一圈圆形可见/照明区域。
        // 0.4.5 误判为多余圆盘而隐藏，导致房客视角里着火的怪物缺少主机的圆形光照叠加；现改为原样保留以对齐主机。

        // 0.4.3：敌人与弹体共用“克隆模板并剥掉全部游戏逻辑脚本/碰撞/刚体”的安全视觉克隆实现。
        // 克隆先在 inactive 容器里剥脚本再挂到父节点，避免 Awake/OnEnable 把一次性木偶注册进游戏世界。
        // 0.5.0（协议 v8）：敌人木偶改为保留模板自己的 Health + 受击碰撞体（触发器化 + 冻结的 Dynamic 刚体）作为“影子受击体”，
        // 让任何房客本地模组逻辑（自定义武器/爆炸/技能）都能像打真怪一样命中木偶，再经统一 Health 伤害意图通道上报主机权威结算；
        // 弹体克隆仍走 keepShadowHurtbox=false，保持纯视觉零碰撞。
        private static bool TryCloneStrippedTemplate(string poolTag, Transform parent, bool keepShadowHurtbox, out GameObject clone, out List<SpriteRenderer> renderers, out List<Animator> animators, out bool hasShadowHurtbox)
        {
            clone = null;
            renderers = null;
            animators = null;
            hasShadowHurtbox = false;
            if (string.IsNullOrEmpty(poolTag)) return false;
            GameObject tpl = FindPoolTemplate(poolTag);
            if (tpl == null) return false;
            GameObject holder = new GameObject("NetTemplateHolder");
            holder.SetActive(false);
            try
            {
                clone = UnityEngine.Object.Instantiate(tpl, holder.transform, false);
                if (clone == null) { UnityEngine.Object.Destroy(holder); return false; }
                clone.name = "Visual";
                int keptHealthCount = 0;
                int keptColliderCount = 0;
                int keptMoveCount = 0;
                // 0.7.1：为影子敌人保留一个“惰性 AIComponent 身份壳”，并注册进原版 AIController.aiComponents。
                // 任何读取该列表的模组（SimpleHealthBars 血条、EnemyFinder 索敌、自动瞄准等）都会自然看到影子敌人，
                // 不再需要针对联机模组做特判。优先选与 Health 同物体的 AIComponent，便于按原版方式 GetComponent<Health>()。
                AIComponent keptAI = null;
                MoveComponent2D firstKeptMove = null;
                if (keepShadowHurtbox)
                {
                    AIComponent[] templateAIs = clone.GetComponentsInChildren<AIComponent>(true);
                    for (int i = 0; i < templateAIs.Length; i++)
                    {
                        AIComponent ai = templateAIs[i];
                        if (ai != null && ai.GetComponent<Health>() != null)
                        {
                            keptAI = ai;
                            break;
                        }
                    }
                    if (keptAI == null)
                    {
                        AIComponent rootAI = clone.GetComponent<AIComponent>();
                        keptAI = rootAI != null ? rootAI : (templateAIs.Length > 0 ? templateAIs[0] : null);
                    }
                }
                // 立即停用并销毁所有 MonoBehaviour（Animator 不是 MonoBehaviour，会保留）
                // 0.5.0：敌人影子受击体保留 Health 组件（数量通常 1 个，挂在模板根节点碰撞体同一物体上）
                // 0.6.0：同时保留与 Health 同物体的 MoveComponent2D（停用，不注册 MoveSystem2D），
                // 这样本地击退逻辑的 GetComponent<MoveComponent2D>() 能拿到目标，再经 Harmony setter 前缀把击退意图发给主机。
                MonoBehaviour[] scripts = clone.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < scripts.Length; i++)
                {
                    if (scripts[i] == null) continue;
                    if (keepShadowHurtbox && scripts[i] is Health)
                    {
                        keptHealthCount++;
                        continue;
                    }
                    if (keepShadowHurtbox && scripts[i] is MoveComponent2D && scripts[i].gameObject.GetComponent<Health>() != null)
                    {
                        // 克隆体此时处于 inactive 层级，停用组件不会触发 OnDisable/OnEnable，也不会注册到 MoveSystem2D；
                        // 只作为可被本地脚本读取的击退目标壳，实际位移仍由主机权威模拟、快照驱动木偶。
                        scripts[i].enabled = false;
                        if (firstKeptMove == null) firstKeptMove = scripts[i] as MoveComponent2D;
                        keptMoveCount++;
                        continue;
                    }
                    if (keepShadowHurtbox && ReferenceEquals(scripts[i], keptAI))
                    {
                        // 0.7.1：保留的 AIComponent 身份壳先不销毁，待 MoveComponent2D 引用与惰性字段配置完成后再决定启用
                        continue;
                    }
                    scripts[i].enabled = false;
                    UnityEngine.Object.Destroy(scripts[i]);
                }
                // 0.6.0：确保保留的 MoveComponent2D 指向克隆体自己的刚体（克隆重映射在个别预制体上可能为空）
                if (keepShadowHurtbox && keptMoveCount > 0)
                {
                    MoveComponent2D[] keptMoves = clone.GetComponentsInChildren<MoveComponent2D>(true);
                    for (int i = 0; i < keptMoves.Length; i++)
                    {
                        MoveComponent2D mc = keptMoves[i];
                        if (mc == null) continue;
                        if (mc.Rb == null) mc.Rb = mc.GetComponent<Rigidbody2D>();
                    }
                }
                // 0.7.1：配置惰性 AI 身份壳；没有可用 MoveComponent2D 时不能保留（AIController.FixedUpdate 会访问 moveComponent），销毁退回
                if (keptAI != null)
                {
                    MoveComponent2D shellMove = keptAI.GetComponent<MoveComponent2D>();
                    if (shellMove == null) shellMove = firstKeptMove;
                    if (shellMove != null)
                    {
                        ConfigureShadowAI(keptAI, shellMove);
                    }
                    else
                    {
                        keptAI.enabled = false;
                        UnityEngine.Object.Destroy(keptAI);
                        keptAI = null;
                    }
                }
                // 0.5.0：影子受击体只保留与 Health 同物体的模板碰撞体（如 Shoggoth 子物体激光等不带 Health 的攻击碰撞体仍然剥掉），
                // 并全部改为 Trigger，避免房客本地角色/物件被木偶实体碰撞挡住；层与 tag 沿用模板原值（Enemy / EnemyChampion）。
                Collider2D[] cols = clone.GetComponentsInChildren<Collider2D>(true);
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] == null) continue;
                    if (keepShadowHurtbox && cols[i].gameObject.GetComponent<Health>() != null)
                    {
                        cols[i].isTrigger = true;
                        cols[i].enabled = true;
                        keptColliderCount++;
                        continue;
                    }
                    cols[i].enabled = false;
                    UnityEngine.Object.Destroy(cols[i]);
                }
                Rigidbody2D[] rbs = clone.GetComponentsInChildren<Rigidbody2D>(true);
                for (int i = 0; i < rbs.Length; i++)
                {
                    if (rbs[i] == null) continue;
                    // 0.5.0：影子受击体保留刚体并改成冻结的 Dynamic——Dynamic 才能与任意类型碰撞体（包括同样 Trigger 的爆炸/技能判定）稳定触发回调；
                    // 冻结全部位移/旋转 + 零重力，不会改变木偶位置，也不会被物理推走。
                    if (keepShadowHurtbox && rbs[i].gameObject.GetComponent<Health>() != null && rbs[i].gameObject.GetComponent<Collider2D>() != null)
                    {
                        rbs[i].bodyType = RigidbodyType2D.Dynamic;
                        rbs[i].simulated = true;
                        rbs[i].gravityScale = 0f;
                        rbs[i].constraints = RigidbodyConstraints2D.FreezeAll;
                        rbs[i].velocity = Vector2.zero;
                        rbs[i].angularVelocity = 0f;
                        continue;
                    }
                    rbs[i].simulated = false;
                    UnityEngine.Object.Destroy(rbs[i]);
                }
                AudioSource[] audios = clone.GetComponentsInChildren<AudioSource>(true);
                for (int i = 0; i < audios.Length; i++)
                {
                    if (audios[i] == null) continue;
                    audios[i].Stop();
                    audios[i].enabled = false;
                    UnityEngine.Object.Destroy(audios[i]);
                }
                // 0.5.0：清掉模板 Health 序列化里指向已被剥离脚本的回调（死亡弹窗/闪白/音效等），
                // 激活时 OnEnable 仅把影子 HP 重置为模板 maxHP，不产生任何房客本地死亡/受击副作用。
                if (keepShadowHurtbox && keptHealthCount > 0)
                {
                    Health[] keptHealths = clone.GetComponentsInChildren<Health>(true);
                    for (int i = 0; i < keptHealths.Length; i++) ClearShadowHealthCallbacks(keptHealths[i]);
                }
                hasShadowHurtbox = keepShadowHurtbox && keptHealthCount > 0 && keptColliderCount > 0;
                if (keepShadowHurtbox && keptHealthCount > 0 && keptColliderCount == 0)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 敌怪模板缺少与 Health 同物体的碰撞体，退回旧索敌碰撞体（不参与影子伤害上报） tag=" + poolTag);
                }
                if (keepShadowHurtbox && keptHealthCount > 0 && keptMoveCount == 0)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 敌怪模板缺少与 Health 同物体的 MoveComponent2D，击退意图无法生效 tag=" + poolTag);
                }
                // 0.4.9：保留 FogRevealRed/Blue（第 8 层 FogOfWar），让克隆的火焰波/燃烧特效/敌人在房客迷雾遮罩里产生与主机一致的圆形光照揭示
                // 必须在仍在 inactive 容器里时先 SetActive(false)，再挂到 active 的木偶根节点，
                // 否则重挂瞬间 clone 会激活并触发即将销毁脚本的 Awake/OnEnable。
                clone.SetActive(false);
                clone.transform.SetParent(parent, false);
                clone.transform.localPosition = Vector3.zero;
                clone.transform.localRotation = Quaternion.identity;
                clone.transform.localScale = Vector3.one;
                UnityEngine.Object.Destroy(holder);
                // 0.4.6：这里不能用 sr.gameObject.activeSelf 判断，因为 clone 此时已 SetActive(false)，
                // 挂在 clone 根节点自身的 SpriteRenderer（静态树）会被误判为不可见，导致 renderers=0 克隆失败并退回蓝图。
                // 0.4.9：FogReveal 子物体保留在克隆体上用于迷雾揭示，但下面按 FogOfWar 层过滤，不计入木偶外观渲染器与索敌半径估算。
                List<SpriteRenderer> visibleRenderers = new List<SpriteRenderer>();
                SpriteRenderer[] rawRenderers = clone.GetComponentsInChildren<SpriteRenderer>(true);
                int fogLayer = LayerMask.NameToLayer("FogOfWar");
                for (int i = 0; i < rawRenderers.Length; i++)
                {
                    SpriteRenderer sr = rawRenderers[i];
                    if (sr == null) continue;
                    // 0.4.9：FogReveal 等迷雾遮罩精灵保留在场（保证迷雾光照与主机一致），但不计入木偶外观渲染器与索敌半径估算
                    if (fogLayer >= 0 && sr.gameObject.layer == fogLayer) continue;
                    if (IsActiveBelowRoot(sr.transform, clone.transform)) visibleRenderers.Add(sr);
                }
                renderers = visibleRenderers;
                animators = new List<Animator>();
                Animator[] anims = clone.GetComponentsInChildren<Animator>(true);
                for (int i = 0; i < anims.Length; i++)
                {
                    if (anims[i] != null && anims[i].runtimeAnimatorController != null) animators.Add(anims[i]);
                }
                if (renderers.Count == 0)
                {
                    UnityEngine.Object.Destroy(clone);
                    clone = null;
                    renderers = null;
                    animators = null;
                    hasShadowHurtbox = false;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 克隆视觉模板失败(" + poolTag + "): " + ex.Message);
                if (clone != null) UnityEngine.Object.Destroy(clone);
                UnityEngine.Object.Destroy(holder);
                clone = null;
                renderers = null;
                animators = null;
                hasShadowHurtbox = false;
                return false;
            }
        }

        // 0.6.0：房客影子 Health 的静默写值工具（只写字段/私有 setter，不触发任何事件）；
        // 用于快照镜像主机敌人的 HP/maxHP，以及木偶视觉激活时抵消 Health.OnEnable 把 HP 重置回 maxHP。
        private static PropertyInfo s_shadowHealthHpProperty;
        private static MethodInfo s_shadowHealthHpSetMethod;
        private static FieldInfo s_shadowHealthMaxHpField;
        private static bool s_shadowHealthReflectionSearched;

        internal static bool SetShadowHealthHp(Health h, int hp)
        {
            if (h == null) return false;
            EnsureShadowHealthReflection();
            if (s_shadowHealthHpSetMethod == null) return false;
            try
            {
                s_shadowHealthHpSetMethod.Invoke(h, new object[] { hp });
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static void SetShadowHealthMaxHp(Health h, int maxHp)
        {
            if (h == null || maxHp <= 0) return;
            EnsureShadowHealthReflection();
            if (s_shadowHealthMaxHpField == null) return;
            try
            {
                if (h.maxHP != maxHp) s_shadowHealthMaxHpField.SetValue(h, maxHp);
            }
            catch { }
        }

        internal static void SetShadowHealthValues(Health h, int hp, int maxHp)
        {
            if (h == null) return;
            SetShadowHealthMaxHp(h, maxHp);
            SetShadowHealthHp(h, hp);
        }

        private static void EnsureShadowHealthReflection()
        {
            if (s_shadowHealthReflectionSearched) return;
            s_shadowHealthReflectionSearched = true;
            s_shadowHealthHpProperty = typeof(Health).GetProperty("HP", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (s_shadowHealthHpProperty != null) s_shadowHealthHpSetMethod = s_shadowHealthHpProperty.GetSetMethod(true);
            s_shadowHealthMaxHpField = typeof(Health).GetField("_maxHP", BindingFlags.Instance | BindingFlags.NonPublic);
        }

        // 0.7.1：把模板 AIComponent 配置成惰性身份壳。
        // AIController.FixedUpdate 仍会遍历 aiComponents，因此所有会驱动移动/转向/特殊技的字段都必须归零或关闭：
        // - maxMoveSpeed / acceleration = 0：GetClosestAI 直接返回 null，且速度点积永远不小于 0，不会写 vector；
        // - specialRangeSqr = -1、specialTimer = 0：不会进入 specialSO.Use 分支；
        // - dontLookAtPlayer = true、rotateTowardsPlayer = false、ignoreFlock = true：不改木偶朝向、不做群体分离；
        // - moveComponent 指向已停用的 MoveComponent2D：冻结分支写 zero 时被现有 setter 前缀忽略，也不会推动木偶。
        // AIComponent.Start 会按原版逻辑把它注册到 AIController.aiComponents，OnDestroy 注销，生命周期与原生敌人一致。
        private static void ConfigureShadowAI(AIComponent ai, MoveComponent2D move)
        {
            if (ai == null) return;
            ai.moveComponent = move;
            ai.baseMaxMoveSpeed = 0f;
            ai.maxMoveSpeed = 0f;
            ai.baseAcceleration = 0f;
            ai.acceleration = 0f;
            ai.ignoreFlock = true;
            ai.rotateTowardsPlayer = false;
            ai.dontLookAtPlayer = true;
            ai.specialRangeSqr = -1f;
            ai.specialCooldown = 0f;
            ai.specialTimer = 0f;
            ai.frozen = false;
            ai.enabled = true;
        }

        // 0.5.0：清空影子 Health 的 UnityEvent 监听，避免模板克隆里残留的、指向已被剥离脚本的回调在激活/受击时触发。
        private static void ClearShadowHealthCallbacks(Health h)
        {
            if (h == null) return;
            if (h.onHealthChange != null) h.onHealthChange.RemoveAllListeners();
            if (h.onMaxHealthChange != null) h.onMaxHealthChange.RemoveAllListeners();
            if (h.onHurt != null) h.onHurt.RemoveAllListeners();
            if (h.onHeal != null) h.onHeal.RemoveAllListeners();
            if (h.onDeath != null) h.onDeath.RemoveAllListeners();
            if (h.onDamagePrevented != null) h.onDamagePrevented.RemoveAllListeners();
        }

        // 敌人木偶：克隆完整视觉层级并保留 Animator（去掉所有游戏逻辑脚本/碰撞/刚体），
        // 这样客户端能看到行走/攻击/蓄力等原版动画。
        // 0.5.0：同时保留模板的 Health + 受击碰撞体作为影子受击体（hasShadowHurtbox 表示是否成功保留）。
        public static bool TryCreateEnemyClone(string poolTag, Transform parent, out List<SpriteRenderer> renderers, out List<Animator> animators, out GameObject visualRoot, out bool hasShadowHurtbox)
        {
            hasShadowHurtbox = false;
            if (!TryCloneStrippedTemplate(poolTag, parent, true, out visualRoot, out renderers, out animators, out hasShadowHurtbox))
            {
                renderers = null;
                animators = null;
                visualRoot = null;
                hasShadowHurtbox = false;
                return false;
            }
            if (s_loggedCloneTags.Add(poolTag))
            {
                GameObject tpl = FindPoolTemplate(poolTag);
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端敌人木偶使用模板克隆 tag=" + poolTag + " renderers=" + renderers.Count + " animators=" + animators.Count + " shadowHurtbox=" + hasShadowHurtbox
                    + " shadowMove=" + (visualRoot != null && visualRoot.GetComponentInChildren<MoveComponent2D>(true) != null)
                    + " shadowAI=" + (visualRoot != null && visualRoot.GetComponentInChildren<AIComponent>(true) != null)
                    + " template=" + (tpl != null ? tpl.name : "?"));
            }
            return true;
        }

        // 0.4.3：弹体木偶同样克隆模板，保留 SpriteRenderer + TrailRenderer（及子节点粒子/动画器），
        // 修复房客子弹没有拖尾的问题；池复用/瞬移时由 NetPuppet 统一 Clear TrailRenderer 防止拉出长线。
        public static bool TryCreateBulletClone(string poolTag, Transform parent, out List<SpriteRenderer> renderers, out List<TrailRenderer> trails, out GameObject visualRoot)
        {
            List<Animator> ignoredAnimators;
            bool ignoredShadowHurtbox;
            if (!TryCloneStrippedTemplate(poolTag, parent, false, out visualRoot, out renderers, out ignoredAnimators, out ignoredShadowHurtbox))
            {
                renderers = null;
                trails = null;
                visualRoot = null;
                return false;
            }
            trails = new List<TrailRenderer>(visualRoot.GetComponentsInChildren<TrailRenderer>(true));
            if (s_loggedCloneTags.Add("bullet:" + poolTag))
            {
                GameObject tpl = FindPoolTemplate(poolTag);
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端弹体木偶使用模板克隆 tag=" + poolTag + " renderers=" + renderers.Count + " trails=" + trails.Count + " template=" + (tpl != null ? tpl.name : "?"));
            }
            return true;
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
        // 0.5.0：敌人木偶对应的主机敌方 netId（影子受击体上的 Health 被本地模组逻辑命中时，靠它把伤害意图送回主机）；
        // 0 表示尚未绑定或已回收，弹体/回放木偶始终为 0。
        public int EnemyNetId;
        // 0.6.0：影子受击体的主机状态镜像（Health 引用、已同步 HP/maxHP、最近伤害类型、冻结状态、死亡通知防重）
        public Health ShadowHealth;
        public int ShadowKnownHp = -1;
        public int ShadowKnownMaxHp;
        public byte ShadowLastDamageType;
        public bool ShadowFrozen;
        // 0.7.0：主机真实敌人当前是否处于燃烧/诅咒状态（快照 motionFlags 的 bit2/bit3 镜像，供客户端 IsBurning/IsCursed 合并判断）
        public bool ShadowBurningFromHost;
        public bool ShadowCursedFromHost;
        public bool ShadowDeathNotified;
        // 0.7.1：影子敌人的惰性 AIComponent 身份壳（已注册进 AIController.aiComponents，供血条/索敌等原版查询使用）
        public AIComponent ShadowAI;
        private Quaternion _targetRot;
        private Vector3 _targetScale;
        private bool _initialized;
        private float _baseRadius = 0.3f;
        // 0.4.0：克隆敌人视觉后保留的动画器与状态同步
        private List<Animator> _animators;
        private int _lastAnimStateHash;
        private GameObject _pendingVisual;
        private int _pendingVisualFrame;
        private GameObject _visualRoot;
        private bool _visualActivatedOnce;

        // 记录根节点缩放为 1 时精灵的包围半径（由 PuppetPool 创建渲染器后计算一次）。
        public void SetBaseRadius(float radius)
        {
            _baseRadius = Mathf.Clamp(radius, 0.08f, 8f);
        }

        // 0.4.3：弹体克隆视觉里的 TrailRenderer 列表；对象池复用/瞬移时必须 Clear，避免从旧位置拉出一条长拖尾
        private List<TrailRenderer> _trails;
        // 0.4.5：拖尾重置挂起标志。Clear() 若在激活/瞬移同一帧立刻恢复渲染，渲染器仍可能保留旧顶点把新旧位置连成一条超长拖尾；
        // 因此改为 ClearTrails 时先停发并清一次，等本帧位置写入完毕后在 LateUpdate 再清一次并恢复发射。
        private bool _trailResetPending;

        public void SetTrails(List<TrailRenderer> trails)
        {
            _trails = trails;
            ClearTrails();
        }

        public void ClearTrails()
        {
            if (_trails == null || _trails.Count == 0) return;
            for (int i = 0; i < _trails.Count; i++)
            {
                TrailRenderer tr = _trails[i];
                if (tr == null) continue;
                tr.emitting = false;
                tr.Clear();
            }
            _trailResetPending = true;
        }

        // 0.4.5：在 LateUpdate（渲染器采样顶点之前）完成拖尾的最终清空并恢复发射，确保新生命从当前坐标重新起笔
        private void LateUpdate()
        {
            if (!_trailResetPending) return;
            _trailResetPending = false;
            if (_trails == null || _trails.Count == 0) return;
            for (int i = 0; i < _trails.Count; i++)
            {
                TrailRenderer tr = _trails[i];
                if (tr == null) continue;
                tr.Clear();
                tr.emitting = true;
            }
        }

        // 0.4.4：克隆弹体没有 Projectile 脚本，原版 Projectile.SetSize 在主机上按弹体大小写入 trail.widthMultiplier 的那一步会丢失；
        // 模板里残留的是预制体默认宽度，结果房客画面上的拖尾又细又长（像一根白色发丝）。
        // 快照里的 sx/sy 就是主机弹体的 lossyScale（即 size），这里用同样的 size 还原主机上的 widthMultiplier。
        private void ApplyTrailWidth()
        {
            if (_trails == null || _trails.Count == 0) return;
            float size = Mathf.Max(0.01f, Mathf.Max(Mathf.Abs(_targetScale.x), Mathf.Abs(_targetScale.y)));
            for (int i = 0; i < _trails.Count; i++)
            {
                TrailRenderer tr = _trails[i];
                if (tr != null) tr.widthMultiplier = size;
            }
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

        public void SetAnimators(List<Animator> animators)
        {
            _animators = animators;
            _lastAnimStateHash = 0;
        }

        // 0.6.0：冻结状态镜像——主机快照里 AIComponent.frozen 为真时冻结木偶所有动画器速度；
        // 解除冻结时恢复速度 1，并允许下一次快照重新对齐动画状态。
        // 0.7.1：同步写入惰性 AIComponent 壳的 frozen（它已在 AIController.aiComponents 中），避免客户端 FixedUpdate 误入错误分支。
        public void SetFrozen(bool frozen)
        {
            if (ShadowAI != null)
            {
                try { ShadowAI.frozen = frozen; }
                catch { }
            }
            if (_animators == null || _animators.Count == 0) return;
            for (int i = 0; i < _animators.Count; i++)
            {
                Animator a = _animators[i];
                if (a == null) continue;
                try { a.speed = frozen ? 0f : 1f; }
                catch { }
            }
        }

        // 0.6.0：池回收时重置影子状态，避免上一只敌人的 HP/冻结/死亡标记泄漏到下一只敌人。
        // 0.7.0：一并清掉主机燃烧/诅咒镜像标记。
        public void ResetShadowStateForReuse()
        {
            EnemyNetId = 0;
            ShadowKnownHp = -1;
            ShadowKnownMaxHp = 0;
            ShadowLastDamageType = 0;
            ShadowFrozen = false;
            ShadowBurningFromHost = false;
            ShadowCursedFromHost = false;
            ShadowDeathNotified = false;
            // 0.7.1：视觉根节点回收时会被停用（让惰性 AIComponent 的 activeSelf 变 false，避免原版 GetClosestAIPos 锁定池中旧位置）；
            // 复用时重新启用视觉并清空上一只敌人的动画状态记忆，确保新敌人按快照重新对齐 Animator。
            _lastAnimStateHash = 0;
            SetFrozen(false);
        }

        // 0.6.0：视觉根节点启用时 Health.OnEnable 会把 HP 重置为 maxHP，这里立即把快照刚写入的影子 HP 恢复回来。
        private void RestoreShadowHealthAfterActivation()
        {
            if (ShadowHealth == null || ShadowKnownHp < 0) return;
            CoopVisuals.SetShadowHealthValues(ShadowHealth, ShadowKnownHp, ShadowKnownMaxHp);
        }

        // 克隆出来的视觉根节点要在脚本真正销毁后的下一帧再启用（Destroy 延迟到帧末）
        public void BeginVisualActivation(GameObject visual)
        {
            _visualRoot = visual;
            _pendingVisual = visual;
            _pendingVisualFrame = Time.frameCount + 1;
        }

        // 0.7.1：对象池复用视觉根节点的启用/停用。
        // 停用视觉根节点（而不是只停用木偶父物体）可让保留的 AIComponent.gameObject.activeSelf 变 false：
        // 原版 AIController.GetClosestAIPos 只检查 activeSelf，否则池中旧影子敌人会留在瞄准候选里。
        // 原生 AIComponent 仍留在 aiComponents 列表里，血条与索敌按 activeInHierarchy 自然过滤，复用时无需重复注册。
        public void DeactivateVisualForPool()
        {
            if (_pendingVisual == _visualRoot) _pendingVisual = null;
            if (_visualRoot != null && _visualRoot.activeSelf) _visualRoot.SetActive(false);
        }

        public void PrepareReusedVisualForPool()
        {
            if (_visualRoot == null) return;
            if (_visualActivatedOnce)
            {
                if (!_visualRoot.activeSelf) _visualRoot.SetActive(true);
                RestoreShadowHealthAfterActivation();
            }
            else
            {
                // 首次激活前就被回收复用：仍按原版剥离脚本的“下一帧启用”规则，等 Destroy 帧末真正生效后再激活
                BeginVisualActivation(_visualRoot);
            }
        }

        // 主机快照驱动动画：状态哈希变化/首次时按主机归一化时间对齐播放，同状态让 Animator 自然循环。
        public void SetAnimState(int stateHash, float normalizedTime, bool immediate)
        {
            if (_animators == null || _animators.Count == 0 || stateHash == 0) return;
            if (!immediate && stateHash == _lastAnimStateHash) return;
            _lastAnimStateHash = stateHash;
            float nt = normalizedTime - Mathf.Floor(normalizedTime);
            for (int i = 0; i < _animators.Count; i++)
            {
                Animator a = _animators[i];
                if (a == null || !a.enabled || a.runtimeAnimatorController == null) continue;
                try
                {
                    if (!a.HasState(0, stateHash)) continue;
                    a.Play(stateHash, 0, nt);
                }
                catch { }
            }
        }

        // 位置外推状态（0.4.2）：快照位置 + 主机速度 + 外推上限；纠正量单独衰减，避免把“预测前进”误当成需要追赶的偏差。
        private Vector3 _snapPos;
        private Vector3 _snapVelocity;
        private float _snapTime;
        private bool _allowExtrapolation;
        private float _maxExtrapolateSeconds;
        private Vector3 _correctionOffset;

        // 兼容旧调用：不传速度时等价于“不预测，只平滑追到快照位置”。
        public void SetState(Vector3 pos, float rotationZ, float scaleX, float scaleY, bool snap)
        {
            SetState(pos, rotationZ, scaleX, scaleY, snap, Vector3.zero, false, 0f);
        }

        // 0.4.2：带主机速度的状态写入。allowExtrapolation 为 false（冻结/特殊蓄力等关键状态）时只做位置纠正，不外推。
        public void SetState(Vector3 pos, float rotationZ, float scaleX, float scaleY, bool snap, Vector3 velocity, bool allowExtrapolation, float maxExtrapolateSeconds)
        {
            _targetRot = Quaternion.Euler(0f, 0f, rotationZ);
            _targetScale = new Vector3(scaleX, scaleY, 1f);
            // 0.4.4：每次新状态都按主机弹体大小重写拖尾宽度，首帧激活前就已生效，避免模板默认宽度拉出细长白线
            ApplyTrailWidth();
            _snapPos = pos;
            _snapVelocity = new Vector3(velocity.x, velocity.y, 0f);
            _maxExtrapolateSeconds = Mathf.Max(0f, maxExtrapolateSeconds);
            _allowExtrapolation = allowExtrapolation && _snapVelocity.sqrMagnitude > 0.0001f && _maxExtrapolateSeconds > 0f;
            _snapTime = Time.time;
            if (!_initialized || snap)
            {
                _initialized = true;
                _correctionOffset = Vector3.zero;
                ClearTrails();
                transform.position = _snapPos;
                transform.rotation = _targetRot;
                transform.localScale = _targetScale;
            }
            else
            {
                // 新快照到达：保留“当前画面位置 vs 新快照位置”的差值，随后指数衰减，避免预测线硬跳。
                // 差值过大说明发生了传送/池对象复用（或严重丢包），截断避免木偶横穿屏幕。
                _correctionOffset = transform.position - _snapPos;
                if (_correctionOffset.sqrMagnitude > 36f) _correctionOffset = Vector3.ClampMagnitude(_correctionOffset, 6f);
            }
        }

        private void Update()
        {
            if (_pendingVisual != null && Time.frameCount >= _pendingVisualFrame)
            {
                GameObject v = _pendingVisual;
                _pendingVisual = null;
                if (v != null)
                {
                    v.SetActive(true);
                    _visualActivatedOnce = true;
                    // 0.6.0：激活瞬间 Health.OnEnable 刚把 HP 重置为 maxHP，立刻恢复快照镜像值
                    RestoreShadowHealthAfterActivation();
                }
            }
            if (!_initialized) return;
            float dt = Time.deltaTime;
            // 预测位置 = 最近快照位置 + 速度 × 已流逝时间（时长受外推上限限制，超时停在末尾等下一帧快照纠正）。
            float age = Mathf.Max(0f, Time.time - _snapTime);
            float lead = _allowExtrapolation ? Mathf.Min(age, _maxExtrapolateSeconds) : 0f;
            Vector3 predicted = _snapPos + _snapVelocity * lead;
            if (_correctionOffset.sqrMagnitude > 0.000001f)
            {
                float ck = IsBullet ? 30f : 16f;
                _correctionOffset = Vector3.Lerp(_correctionOffset, Vector3.zero, 1f - Mathf.Exp(-ck * dt));
                if (_correctionOffset.sqrMagnitude < 0.000001f) _correctionOffset = Vector3.zero;
            }
            transform.position = predicted + _correctionOffset;
            // 旋转/缩放仍用指数平滑，帧率无关；弹体比怪物更紧一些。
            float k = IsBullet ? 35f : 20f;
            float t = 1f - Mathf.Exp(-k * dt);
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
                // 0.7.1：复用前重新启用视觉根节点（回收时已停用，避免池中影子敌人留在原版瞄准候选/血条中）
                reused.PrepareReusedVisualForPool();
                // 0.4.3：池回收再激活时清空拖尾历史，避免与旧轨迹连成一条线
                reused.ClearTrails();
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
            float baseRadius = _isBullet ? 0.08f : 0.25f;
            bool pickupTag = poolTag != null && poolTag.StartsWith("@pickup", StringComparison.Ordinal);
            bool usedAnimatedClone = false;
            bool hasShadowHurtbox = false;
            if (!_isBullet && !pickupTag)
            {
                // 敌人：优先克隆完整视觉层级（保留 Animator；0.5.0 起同时保留 Health + 受击碰撞体作影子受击体），静态图兜底留给弹体和拾取物
                List<SpriteRenderer> cloneRenderers;
                List<Animator> cloneAnimators;
                GameObject visualRoot;
                if (CoopVisuals.TryCreateEnemyClone(poolTag, go.transform, out cloneRenderers, out cloneAnimators, out visualRoot, out hasShadowHurtbox))
                {
                    usedAnimatedClone = true;
                    puppet.SetAnimators(cloneAnimators);
                    // 0.6.0：记住影子 Health 引用，后续快照 HP 镜像与死亡事件回放都直接写它
                    // 0.7.1：记住保留的惰性 AIComponent 身份壳，冻结状态变化时同步给 AIController 的遍历逻辑
                    if (visualRoot != null)
                    {
                        Health shadowHealth = visualRoot.GetComponent<Health>();
                        if (shadowHealth == null) shadowHealth = visualRoot.GetComponentInChildren<Health>(true);
                        puppet.ShadowHealth = shadowHealth;
                        AIComponent shadowAI = visualRoot.GetComponent<AIComponent>();
                        if (shadowAI == null) shadowAI = visualRoot.GetComponentInChildren<AIComponent>(true);
                        puppet.ShadowAI = shadowAI;
                    }
                    puppet.BeginVisualActivation(visualRoot);
                    for (int i = 0; i < cloneRenderers.Count; i++)
                    {
                        SpriteRenderer sr = cloneRenderers[i];
                        if (sr == null || sr.sprite == null) continue;
                        // 视觉根节点此刻还在等下一帧启用，bounds 为 0，用精灵原始尺寸 × 局部缩放估算半径
                        Vector3 ls = sr.transform.lossyScale;
                        Bounds sb = sr.sprite.bounds;
                        float extent = Mathf.Max(sb.extents.x * Mathf.Abs(ls.x), sb.extents.y * Mathf.Abs(ls.y));
                        if (extent > baseRadius) baseRadius = extent;
                    }
                }
            }
            else if (_isBullet)
            {
                // 0.4.3：弹体优先克隆模板视觉（保留 SpriteRenderer + TrailRenderer），修复房客子弹没有拖尾
                List<SpriteRenderer> cloneRenderers;
                List<TrailRenderer> cloneTrails;
                GameObject visualRoot;
                if (CoopVisuals.TryCreateBulletClone(poolTag, go.transform, out cloneRenderers, out cloneTrails, out visualRoot))
                {
                    usedAnimatedClone = true;
                    puppet.SetTrails(cloneTrails);
                    puppet.BeginVisualActivation(visualRoot);
                    for (int i = 0; i < cloneRenderers.Count; i++)
                    {
                        SpriteRenderer sr = cloneRenderers[i];
                        if (sr == null || sr.sprite == null) continue;
                        Vector3 ls = sr.transform.lossyScale;
                        Bounds sb = sr.sprite.bounds;
                        float extent = Mathf.Max(sb.extents.x * Mathf.Abs(ls.x), sb.extents.y * Mathf.Abs(ls.y));
                        if (extent > baseRadius) baseRadius = extent;
                    }
                }
            }
            if (!usedAnimatedClone)
            {
                List<SpriteBlueprint> bps;
                if (pickupTag)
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
                SpriteRenderer[] srs = go.GetComponentsInChildren<SpriteRenderer>(true);
                for (int i = 0; i < srs.Length; i++)
                {
                    SpriteRenderer sr = srs[i];
                    if (sr == null || sr.sprite == null) continue;
                    Bounds b = sr.bounds;
                    float extent = Mathf.Max(b.extents.x, b.extents.y);
                    if (extent > baseRadius) baseRadius = extent;
                }
            }
            puppet.SetBaseRadius(baseRadius);
            // 0.4.4：给敌方木偶挂一个只供本地技能索敌用的触发器碰撞体（Enemy 层、无刚体、不参与物理阻挡）。
            // 原版 SporeFlower/TentacleSummon 等技能用 Physics2D.OverlapCircle 在 Enemy 层找目标；房客本地没有真实怪物，
            // 木偶又剥掉了全部碰撞体，导致房客的孢子花一直找不到目标、技能等于没效果。有了这个触发器，本地技能就能按原版逻辑出手。
            // 0.5.0：成功保留模板影子受击体时不再额外挂这个圆形近似碰撞体（避免同一个木偶被物理查询命中两次 / 近似半径过大），
            // 模板自带的真实碰撞体 + Health 同时承担索敌与伤害上报；只有模板缺失受击体或退回蓝图时才保留旧兜底圆。
            if (!_isBullet && !pickupTag)
            {
                try
                {
                    int enemyLayer = LayerMask.NameToLayer("Enemy");
                    if (enemyLayer >= 0) go.layer = enemyLayer;
                    if (!hasShadowHurtbox)
                    {
                        CircleCollider2D scout = go.AddComponent<CircleCollider2D>();
                        scout.isTrigger = true;
                        scout.radius = Mathf.Max(0.05f, baseRadius);
                    }
                }
                catch { }
            }
            return puppet;
        }

        public void Release(NetPuppet puppet)
        {
            if (puppet == null) return;
            // 0.5.0：回收时清掉敌方 netId 绑定，防止池复用前/后残留映射把伤害发到错误的敌人
            // 0.6.0：同时清掉影子 HP/冻结/死亡标记并恢复动画速度，再由 ResetShadowStateForReuse 统一复位
            puppet.ResetShadowStateForReuse();
            // 回收前清空拖尾，防止下一次激活时从旧位置拉线
            puppet.ClearTrails();
            // 0.7.1：停用视觉根节点，使惰性 AIComponent 的 activeSelf=false（原版 GetClosestAIPos 只看 activeSelf）
            puppet.DeactivateVisualForPool();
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
