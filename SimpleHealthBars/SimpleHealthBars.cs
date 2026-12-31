using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using flanne;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace SimpleHealthBars
{
    // 简单血条 / Simple Health Bars
    // 原版没有敌人血条；本模组在每个活着的敌人头顶画一条红色血条（半透明黑底槽 + 红条，红条长度 = 当前 HP / 最大 HP）。
    // 数据全部取自原版运行时对象，不碰任何资产、不改游戏逻辑：
    //   · 敌人清单：AIController 的静态私有列表 aiComponents（Awake 里建表，AIComponent.Register/UnRegister 维护，活着的 AI 都在这）
    //   · 血量：敌人 GameObject 上的 flanne.Health（HP / maxHP，碰撞受击检测也是这么拿的）
    //   · 头顶位置：敌人 SpriteRenderer.bounds 的顶边，直接摆在世界坐标里
    // 1.1.0 起血条画在**世界空间**（不再用 Overlay Canvas）：
    //   游戏的界面（HUD、升级选卡、ESC 暂停菜单…）挂在 ScreenSpaceCamera 画布（相机 UICam）上，
    //   而 ScreenSpaceOverlay 画布永远在所有相机之后绘制——所以 1.0.x 不管 sortingOrder 调多小，
    //   Overlay 血条都压在游戏 UI 上面。改成世界空间后，它由主相机在场景里绘制，
    //   天然排在所有 UI 之下（升级选卡时血条留在选卡面板下面，不再需要隐藏血条），又靠 sortingOrder 排在本局精灵之上。
    // 1.3.0 起不再给每条血条建 2 个 SpriteRenderer，而是按 sortingLayerID / sortingOrder 分组，
    //   把同组所有血条合并进一个 MeshRenderer（每帧重建四边形顶点，顶点色区分黑底槽与红条），
    //   排序层/序号、树遮挡规则、位置、宽度、颜色与旧版完全一致，但 Renderer 数量从 2×敌人数 降到 排序组数。
    // 1.4.0：联机房客端兼容——LMaxLanCoop 房客侧敌人是快照驱动、没有 AIComponent 的影子木偶，
    //   原版 aiComponents 列表里没有它们，导致房客看不到敌人血条。这里通过可选反射读取 LMaxLanCoop.CoopSession
    //   的 _enemyPuppets（不引入编译期依赖，LMaxLanCoop 不存在时完全无影响），让影子木偶与其影子 Health 也走同一套血条绘制。
    [BepInPlugin(GUID, PluginName, Version)]
    public class SimpleHealthBarsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.simplehealthbars";
        public const string PluginName = "Simple Health Bars";
        public const string Version = "1.4.0";
        // 1.2.0：性能优化（行为/画面不变）——
        //   · 缓存 Camera.main；
        //   · 每条血条缓存绑定的敌人、Health、SpriteRenderer，不再每帧重复 GetComponent；
        //   · 只在数值变化时写 Transform/SpriteRenderer 属性（血量、宽度、排序不变就不写）。
        // 1.2.1：屏幕外敌人剔除，不再对远离相机的敌人算 Bounds / 写 Transform；回到屏幕内时自动恢复。
        // 1.3.0：血条渲染改为按排序层/排序序号分组合批的 MeshRenderer，消除每条血条 2 个 SpriteRenderer 的渲染器开销。

        internal void Awake()
        {
            // 常驻承载物体：跨场景存活，场景切走/切回来组件还在，列表自然随对象销毁清空
            var go = new GameObject("LMaxSimpleHealthBars");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<HealthBarLayer>();
            Logger.LogMessage("[SimpleHealthBars] Awake — 简单血条 armed");
        }
    }

    // 血条图层：按排序层/排序序号分组合批的 MeshRenderer，每帧重建可见血条四边形
    internal sealed class HealthBarLayer : MonoBehaviour
    {
        const float BarHeightPx = 6f;     // 血条高度（屏幕像素，按主相机换算成世界单位）
        const float WidthRatio = 0.8f;    // 血条宽度 = 敌人精灵宽 × 该比例
        const float MinWidthPx = 30f;     // 血条宽度下限（屏幕像素）
        const float MaxWidthPx = 140f;    // 血条宽度上限（屏幕像素）
        const float HeadGapPx = 4f;       // 血条底边离精灵顶边的间距（屏幕像素）
        // 1.1.2：世界空间绘制顺序不再写死 30000，改为让每条血条跟随所属敌人 SpriteRenderer 的
        // sortingLayerID / sortingOrder，和敌人在同一个渲染层级里：
        //   · 树把敌人挡在后面时（例如 LMax的怪物和出怪 钻树阶段把脑怪压到树 order - 1），
        //     血条也落在同一层级，会被树的 SpriteRenderer 一起盖住，不会浮在树冠上；
        //   · 敌人绕出来恢复原排序后，血条下一帧自动跟着回到原本可见的层级。
        // 仍由主相机绘制，所以排在升级选卡 / ESC 菜单 / HUD 等 UI 之下这点不变。
        const int FallbackSortingOrder = 30000;   // 敌人没有 SpriteRenderer 可跟随时退回的排序

        // 与旧版 SpriteRenderer.color 完全相同的颜色（黑底槽半透明、红条不透明）
        static readonly Color BgColor = new Color(0f, 0f, 0f, 0.72f);
        static readonly Color FillColor = new Color(0.92f, 0.13f, 0.16f, 1f);
        // 旧版红条在根节点基础上 localPosition.z = -0.01，保持相同的层内遮挡
        const float FillZOffset = -0.01f;

        static readonly FieldInfo AiComponentsField = AccessTools.Field(typeof(AIController), "aiComponents");
        // 1.4.0：可选反射对接 LMaxLanCoop（房客端影子敌人列表）；解析不到时保持 null，不影响原版敌人血条
        static FieldInfo s_coopSessionInstanceField;
        static FieldInfo s_coopEnemyPuppetsField;
        static PropertyInfo s_coopRoleProperty;
        float nextCoopResolveAt;

        Material barMaterial;
        Texture2D whiteTexture;
        Camera cachedCam;                           // 1.2.0：缓存主相机，避免每帧 Camera.main 查找
        // 每个 (sortingLayerID, sortingOrder) 组合一个 MeshRenderer；通常只有寥寥几组
        readonly Dictionary<SortKey, MeshGroup> groups = new Dictionary<SortKey, MeshGroup>();
        // 按 AI 列表槽位缓存绑定对象，避免每帧对同一敌人重复 GetComponent
        readonly List<EnemyCache> caches = new List<EnemyCache>();

        // 排序分组键（值类型，字典查找不产生装箱/GC）
        struct SortKey : IEquatable<SortKey>
        {
            public int LayerId;
            public int Order;

            public bool Equals(SortKey other)
            {
                return LayerId == other.LayerId && Order == other.Order;
            }

            public override bool Equals(object obj)
            {
                return obj is SortKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (LayerId * 397) ^ Order;
                }
            }
        }

        // 一个敌人的组件缓存（仅绑定信息，不再持有每条血条的 GameObject / SpriteRenderer）
        // 1.4.0：Owner 从 AIComponent 放宽为 Component，以复用同一套缓存装下 AIComponent 与联机影子木偶 NetPuppet。
        sealed class EnemyCache
        {
            public Component Owner;
            public bool IsPuppet;
            public Transform CachedTransform;
            public Health CachedHealth;
            public SpriteRenderer CachedEnemyRenderer;
        }

        // 1.4.0：单帧绘制上下文，让原版 AI 敌人与联机影子木偶共用同一个 RenderOwner 逻辑（无每帧委托/闭包分配）
        struct BarFrame
        {
            public float PxPerUnit;
            public float MinW;
            public float MaxW;
            public float BarH;
            public float Gap;
            public bool CanCull;
            public float CullMinX, CullMaxX, CullMinY, CullMaxY;
            public int Used;
        }

        // 一个排序组对应的合批网格与可复用顶点缓冲
        sealed class MeshGroup
        {
            public GameObject Go;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Mesh Mesh;
            public readonly List<Vector3> Vertices = new List<Vector3>(256);
            public readonly List<Color> Colors = new List<Color>(256);
            public readonly List<Vector2> Uvs = new List<Vector2>(256);
            public readonly List<int> Triangles = new List<int>(384);
            public bool Used;
            public bool HasMesh;
            public float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

            // 每帧开始清空缓冲并重置包围盒统计（List.Clear 保留容量，不产生 GC）
            public void BeginFrame()
            {
                Used = false;
                Vertices.Clear();
                Colors.Clear();
                Uvs.Clear();
                Triangles.Clear();
                MinX = MinY = MinZ = float.PositiveInfinity;
                MaxX = MaxY = MaxZ = float.NegativeInfinity;
            }

            // 追加一个面向相机的轴对齐四边形（两个三角形），并更新包围盒
            public void AddQuad(float left, float right, float bottom, float top, float z, Color color)
            {
                int v = Vertices.Count;
                Vertices.Add(new Vector3(left, bottom, z));
                Vertices.Add(new Vector3(left, top, z));
                Vertices.Add(new Vector3(right, top, z));
                Vertices.Add(new Vector3(right, bottom, z));
                Colors.Add(color);
                Colors.Add(color);
                Colors.Add(color);
                Colors.Add(color);
                // 1×1 纯白贴图，UV 取中心即可
                Uvs.Add(new Vector2(0.5f, 0.5f));
                Uvs.Add(new Vector2(0.5f, 0.5f));
                Uvs.Add(new Vector2(0.5f, 0.5f));
                Uvs.Add(new Vector2(0.5f, 0.5f));
                Triangles.Add(v);
                Triangles.Add(v + 1);
                Triangles.Add(v + 2);
                Triangles.Add(v);
                Triangles.Add(v + 2);
                Triangles.Add(v + 3);

                if (left < MinX) MinX = left;
                if (right > MaxX) MaxX = right;
                if (bottom < MinY) MinY = bottom;
                if (top > MaxY) MaxY = top;
                if (z < MinZ) MinZ = z;
                if (z > MaxZ) MaxZ = z;
            }
        }

        void Awake()
        {
            whiteTexture = CreateWhiteTexture();
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                shader = Shader.Find("Unlit/Transparent");
            }
            if (shader == null)
            {
                Debug.LogWarning("[SimpleHealthBars] 找不到可用的精灵着色器，血条网格无法创建");
                return;
            }
            barMaterial = new Material(shader);
            barMaterial.mainTexture = whiteTexture;
            barMaterial.SetColor("_Color", Color.white);
        }

        void OnDestroy()
        {
            foreach (var pair in groups)
            {
                MeshGroup group = pair.Value;
                if (group.Mesh != null)
                {
                    Destroy(group.Mesh);
                }
                if (group.Go != null)
                {
                    Destroy(group.Go);
                }
            }
            groups.Clear();
            if (barMaterial != null)
            {
                Destroy(barMaterial);
            }
            if (whiteTexture != null)
            {
                Destroy(whiteTexture);
            }
        }

        // 1×1 纯白贴图：四边形颜色由顶点色决定，所有血条共用同一张材质和贴图
        static Texture2D CreateWhiteTexture()
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            return tex;
        }

        void LateUpdate()
        {
            try
            {
                if (barMaterial == null)
                {
                    return;
                }

                foreach (var pair in groups)
                {
                    pair.Value.BeginFrame();
                }

                var cam = cachedCam;
                if (cam == null)
                {
                    cam = Camera.main;
                    cachedCam = cam;
                }
                var list = AiComponentsField != null
                    ? AiComponentsField.GetValue(null) as List<AIComponent>
                    : null;

                BarFrame frame = default(BarFrame);
                if (cam != null && list != null)
                {
                    // 屏幕像素 → 世界单位（游戏是正交 2D 相机；万一不是就退回一个固定比例）
                    frame.PxPerUnit = (cam.orthographic && cam.orthographicSize > 0f)
                        ? Screen.height / (2f * cam.orthographicSize)
                        : 100f;
                    frame.MinW = MinWidthPx / frame.PxPerUnit;
                    frame.MaxW = MaxWidthPx / frame.PxPerUnit;
                    frame.BarH = BarHeightPx / frame.PxPerUnit;
                    frame.Gap = HeadGapPx / frame.PxPerUnit;
                    // 1.2.1：屏幕外剔除。相机视野四周留一个很宽的外扩边界（最大血条宽 + 两条高 + 6 世界单位），
                    // 保证“敌人本体刚出画、但头顶血条还在屏幕里”的时候不会被漏画；只有连外扩区域都在屏幕外的敌人才跳过。
                    frame.CanCull = cam.orthographic && cam.orthographicSize > 0f;
                    Vector3 camPos = cam.transform.position;
                    float camHalfH = cam.orthographicSize;
                    float camHalfW = camHalfH * cam.aspect;
                    float cullMargin = frame.MaxW + frame.BarH * 2f + 6f;
                    frame.CullMinX = camPos.x - camHalfW - cullMargin;
                    frame.CullMaxX = camPos.x + camHalfW + cullMargin;
                    frame.CullMinY = camPos.y - camHalfH - cullMargin;
                    frame.CullMaxY = camPos.y + camHalfH + cullMargin;

                    for (int i = 0; i < list.Count; i++)
                    {
                        RenderOwner(list[i], false, ref frame);
                    }
                }

                // 1.4.0：房客端联机影子敌人（NetPuppet 不是 AIComponent、不在 aiComponents 列表里）也画血条。
                // 只在主相机存在时尝试；用松散反射拿 LMaxLanCoop 的影子木偶字典，缺失/版本不含该字段就自然跳过。
                if (cam != null)
                {
                    IDictionary coopPuppets = TryGetCoopPuppets(ref nextCoopResolveAt);
                    if (coopPuppets != null)
                    {
                        foreach (object value in coopPuppets.Values)
                        {
                            Component puppet = value as Component;
                            if (puppet == null) continue;
                            RenderOwner(puppet, true, ref frame);
                        }
                    }
                }
                int used = frame.Used;

                // 对象池里没用到的缓存清掉绑定，避免持有已销毁敌人
                for (int i = used; i < caches.Count; i++)
                {
                    EnemyCache unused = caches[i];
                    unused.Owner = null;
                    unused.CachedTransform = null;
                    unused.CachedHealth = null;
                    unused.CachedEnemyRenderer = null;
                }

                // 把本帧收集到的顶点提交给各自排序组的网格
                foreach (var pair in groups)
                {
                    MeshGroup group = pair.Value;
                    if (group.Used && group.Vertices.Count > 0)
                    {
                        UploadGroup(group);
                    }
                    else if (group.HasMesh)
                    {
                        group.Mesh.Clear();
                        group.HasMesh = false;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[SimpleHealthBars] LateUpdate failed: " + e); }
        }

        // 1.4.0：单敌人血条绘制（原版 AI 敌人与联机影子木偶共用同一套缓存/剔除/合批逻辑）
        void RenderOwner(Component owner, bool puppet, ref BarFrame frame)
        {
            if (owner == null) return;
            if (!owner.gameObject.activeInHierarchy) return;

            EnemyCache cache = GetCache(frame.Used++);
            // 1.2.0 性能优化：同一个缓存槽位连续绑定同一个敌人时，复用已经找到的 Health / SpriteRenderer，
            // 不再每帧做 4 次 GetComponent / GetComponentInChildren。列表顺序变化换了敌人时再重新绑定。
            if (!ReferenceEquals(cache.Owner, owner) || cache.IsPuppet != puppet)
            {
                cache.Owner = owner;
                cache.IsPuppet = puppet;
                cache.CachedTransform = owner.transform;
                if (puppet)
                {
                    // 1.4.0：影子木偶的 Health 在视觉子物体上（与精灵、影子受击体同物体），这里从子物体找
                    Health boundHealth = owner.GetComponentInChildren<Health>(true);
                    cache.CachedHealth = boundHealth;
                    SpriteRenderer boundSr = boundHealth != null ? boundHealth.GetComponent<SpriteRenderer>() : null;
                    if (boundSr == null && boundHealth != null) boundSr = boundHealth.GetComponentInChildren<SpriteRenderer>(true);
                    if (boundSr == null) boundSr = owner.GetComponentInChildren<SpriteRenderer>(true);
                    cache.CachedEnemyRenderer = boundSr;
                }
                else
                {
                    // 血量：敌人本体上的 Health（没挂就往上找一层）
                    var boundHealth = owner.GetComponent<Health>();
                    if (boundHealth == null) boundHealth = owner.GetComponentInParent<Health>();
                    cache.CachedHealth = boundHealth;
                    // 头顶位置与精灵宽度：取敌人的 SpriteRenderer 包围盒
                    var boundSr = owner.GetComponent<SpriteRenderer>();
                    if (boundSr == null) boundSr = owner.GetComponentInChildren<SpriteRenderer>();
                    cache.CachedEnemyRenderer = boundSr;
                }
            }

            // SpriteRenderer 随对象池销毁后会变成 Unity 假空，重新找一次兜底
            var sr = cache.CachedEnemyRenderer;
            if (sr == null)
            {
                if (puppet)
                {
                    var h = cache.CachedHealth;
                    sr = h != null ? h.GetComponent<SpriteRenderer>() : null;
                    if (sr == null && h != null) sr = h.GetComponentInChildren<SpriteRenderer>(true);
                    if (sr == null) sr = owner.GetComponentInChildren<SpriteRenderer>(true);
                }
                else
                {
                    sr = owner.GetComponent<SpriteRenderer>();
                    if (sr == null) sr = owner.GetComponentInChildren<SpriteRenderer>();
                }
                cache.CachedEnemyRenderer = sr;
            }

            // 1.2.1 屏幕外剔除：用敌人根节点位置直接和“相机视野 + 宽外扩边界”比较。
            // 只读 Transform.position，不再为屏幕外的敌人算 SpriteRenderer.bounds。
            if (frame.CanCull && sr != null)
            {
                Vector3 ep = cache.CachedTransform.position;
                if (ep.x < frame.CullMinX || ep.x > frame.CullMaxX || ep.y < frame.CullMinY || ep.y > frame.CullMaxY)
                {
                    return;
                }
            }

            var health = cache.CachedHealth;
            if (health == null) return;
            int hp = health.HP;
            int max = health.maxHP;
            if (hp <= 0 || max <= 0) return;   // 已死 / 无血量上限的 AI 不画（影子 Health 的 HP 由主机快照镜像）

            Vector3 head;
            float worldWidth;
            if (sr != null)
            {
                Bounds b = sr.bounds;
                // 条的中心点 = 精灵顶边再往上 gap + 半个条高
                head = new Vector3(b.center.x, b.max.y + frame.Gap + frame.BarH * 0.5f, b.center.z);
                worldWidth = b.size.x;
            }
            else
            {
                head = cache.CachedTransform.position + new Vector3(0f, frame.Gap + frame.BarH * 0.5f, 0f);
                worldWidth = frame.PxPerUnit > 0f ? 40f / frame.PxPerUnit : 1f;
            }

            float width = Mathf.Clamp(worldWidth * WidthRatio, frame.MinW, frame.MaxW);

            // 1.1.2：血条与所属敌人精灵共用排序层 / 排序序号（底槽与红条同组同序号，
            // 不能 +1，否则脑怪藏在树后时红条会高一级重新露在树上）。
            int layerId = sr != null ? sr.sortingLayerID : 0;
            int order = sr != null ? sr.sortingOrder : FallbackSortingOrder;
            var key = new SortKey { LayerId = layerId, Order = order };
            if (!groups.TryGetValue(key, out MeshGroup group))
            {
                group = CreateGroup(key);
            }
            group.Used = true;

            float left = head.x - width * 0.5f;
            float right = head.x + width * 0.5f;
            float bottom = head.y - frame.BarH * 0.5f;
            float top = head.y + frame.BarH * 0.5f;
            // 先追加黑底槽，再追加红条；同一网格内按三角形提交顺序先画底槽后画红条
            group.AddQuad(left, right, bottom, top, head.z, BgColor);
            float ratio = Mathf.Clamp01((float)hp / max);
            if (ratio > 0f)
            {
                // 红条左对齐：左边缘和底槽左边缘重合，宽度 = 整条宽 × 血量比例
                group.AddQuad(left, left + width * ratio, bottom, top, head.z + FillZOffset, FillColor);
            }
        }

        // 1.4.0：松散反射获取联机房客端影子木偶字典（Dictionary<int, NetPuppet>）。
        // 只在房客角色时返回；LMaxLanCoop 未安装/版本不含对应字段/解析异常时返回 null，每秒最多重试解析一次。
        static IDictionary TryGetCoopPuppets(ref float nextResolveAt)
        {
            if (s_coopSessionInstanceField == null || s_coopEnemyPuppetsField == null)
            {
                if (Time.unscaledTime < nextResolveAt) return null;
                nextResolveAt = Time.unscaledTime + 1f;
                try
                {
                    Type sessionType = Type.GetType("LMaxLanCoop.CoopSession, LMaxLanCoop", false);
                    if (sessionType == null) return null;
                    s_coopSessionInstanceField = sessionType.GetField("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    s_coopEnemyPuppetsField = sessionType.GetField("_enemyPuppets", BindingFlags.Instance | BindingFlags.NonPublic);
                    s_coopRoleProperty = sessionType.GetProperty("Role", BindingFlags.Public | BindingFlags.Instance);
                    if (s_coopSessionInstanceField == null || s_coopEnemyPuppetsField == null)
                    {
                        s_coopSessionInstanceField = null;
                        s_coopEnemyPuppetsField = null;
                        return null;
                    }
                }
                catch
                {
                    s_coopSessionInstanceField = null;
                    s_coopEnemyPuppetsField = null;
                    s_coopRoleProperty = null;
                    return null;
                }
            }
            try
            {
                object session = s_coopSessionInstanceField.GetValue(null);
                if (session == null) return null;
                if (s_coopRoleProperty != null)
                {
                    object role = s_coopRoleProperty.GetValue(session);
                    if (role == null || role.ToString() != "Client") return null;
                }
                return s_coopEnemyPuppetsField.GetValue(session) as IDictionary;
            }
            catch
            {
                return null;
            }
        }

        // 把一组的顶点/颜色/UV/索引写进 Mesh；手算包围盒避免 RecalculateBounds 再遍历一遍顶点
        static void UploadGroup(MeshGroup group)
        {
            if (group.Vertices.Count > 65000 && group.Mesh.indexFormat != IndexFormat.UInt32)
            {
                group.Mesh.indexFormat = IndexFormat.UInt32;
            }
            group.Mesh.SetVertices(group.Vertices);
            group.Mesh.SetColors(group.Colors);
            group.Mesh.SetUVs(0, group.Uvs);
            group.Mesh.SetTriangles(group.Triangles, 0, false);
            group.Mesh.bounds = new Bounds(
                new Vector3((group.MinX + group.MaxX) * 0.5f, (group.MinY + group.MaxY) * 0.5f, (group.MinZ + group.MaxZ) * 0.5f),
                new Vector3(group.MaxX - group.MinX, group.MaxY - group.MinY, group.MaxZ - group.MinZ));
            group.HasMesh = true;
        }

        // 为一个新的 (sortingLayerID, sortingOrder) 建合批网格对象
        MeshGroup CreateGroup(SortKey key)
        {
            var go = new GameObject("HealthBarMesh_L" + key.LayerId + "_O" + key.Order);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            var mesh = new Mesh { name = "HealthBarMesh" };
            mesh.indexFormat = IndexFormat.UInt16;
            var filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;

            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = barMaterial;
            renderer.sortingLayerID = key.LayerId;
            renderer.sortingOrder = key.Order;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            var group = new MeshGroup
            {
                Go = go,
                Filter = filter,
                Renderer = renderer,
                Mesh = mesh,
            };
            group.BeginFrame();
            groups[key] = group;
            return group;
        }

        // 从缓存槽位池取第 i 个，不够就现造一个
        EnemyCache GetCache(int i)
        {
            while (caches.Count <= i) caches.Add(new EnemyCache());
            return caches[i];
        }
    }
}
