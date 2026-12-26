using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using flanne;
using HarmonyLib;
using UnityEngine;

namespace SimpleHealthBars
{
    // 简单血条 / Simple Health Bars
    // 原版没有敌人血条；本模组在每个活着的敌人头顶画一条红色血条（半透明黑底槽 + 红条，红条长度 = 当前 HP / 最大 HP）。
    // 数据全部取自原版运行时对象，不碰任何资产、不改游戏逻辑：
    //   · 敌人清单：AIController 的静态私有列表 aiComponents（Awake 里建表，AIComponent.Register/UnRegister 维护，活着的 AI 都在这）
    //   · 血量：敌人 GameObject 上的 flanne.Health（HP / maxHP，碰撞受击检测也是这么拿的）
    //   · 头顶位置：敌人 SpriteRenderer.bounds 的顶边，直接摆在世界坐标里
    // 1.1.0 起血条画在**世界空间**（普通 SpriteRenderer），不再用 Overlay Canvas：
    //   游戏的界面（HUD、升级选卡、ESC 暂停菜单…）挂在 ScreenSpaceCamera 画布（相机 UICam）上，
    //   而 ScreenSpaceOverlay 画布永远在所有相机之后绘制——所以 1.0.x 不管 sortingOrder 调多小，
    //   Overlay 血条都压在游戏 UI 上面。改成世界里的 SpriteRenderer 后，它由主相机在场景里绘制，
    //   天然排在所有 UI 之下（升级选卡时血条留在选卡面板下面，不再需要隐藏血条），又靠 sortingOrder 排在本局精灵之上。
    [BepInPlugin(GUID, PluginName, Version)]
    public class SimpleHealthBarsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.simplehealthbars";
        public const string PluginName = "Simple Health Bars";
        public const string Version = "1.1.0";

        internal void Awake()
        {
            // 常驻承载物体：跨场景存活，场景切走/切回来组件还在，列表自然随对象销毁清空
            var go = new GameObject("LMaxSimpleHealthBars");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<HealthBarLayer>();
            Logger.LogMessage("[SimpleHealthBars] Awake — 简单血条 armed");
        }
    }

    // 血条图层：世界空间 SpriteRenderer，每帧刷新
    internal sealed class HealthBarLayer : MonoBehaviour
    {
        const float BarHeightPx = 6f;     // 血条高度（屏幕像素，按主相机换算成世界单位）
        const float WidthRatio = 0.8f;    // 血条宽度 = 敌人精灵宽 × 该比例
        const float MinWidthPx = 30f;     // 血条宽度下限（屏幕像素）
        const float MaxWidthPx = 140f;    // 血条宽度上限（屏幕像素）
        const float HeadGapPx = 4f;       // 血条底边离精灵顶边的间距（屏幕像素）
        // 世界空间绘制顺序：排在敌人精灵之上（敌人用默认排序层 0 附近的 order），
        // 但它仍是世界里的物体，主相机画完后才由 UI 相机画界面 → 永远在升级选卡 / ESC 菜单 / HUD 之下。
        const int SortingOrder = 30000;

        static readonly FieldInfo AiComponentsField = AccessTools.Field(typeof(AIController), "aiComponents");

        Sprite whiteSprite;
        readonly List<Bar> bars = new List<Bar>();   // 对象池：第 i 个敌人复用第 i 条

        sealed class Bar
        {
            public Transform Root;   // 根节点：定位到敌人头顶正上方，localScale = (条宽, 条高, 1)（世界单位）
            public Transform Fill;   // 红条子物体：localScale.x = 血量比例，localPosition.x 让它左对齐
        }

        void Awake()
        {
            whiteSprite = CreateWhiteSprite();
        }

        // 4×4 纯白贴图 → 1×1 世界单位的 Sprite（4 像素 / 4 PPU）：
        // 条的长宽直接用父节点 localScale 的世界单位数表示，不用任何 UI 组件
        static Sprite CreateWhiteSprite()
        {
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var px = new Color32[16];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(255, 255, 255, 255);
            tex.SetPixels32(px);
            tex.Apply();
            tex.filterMode = FilterMode.Point;   // 像素风：点采样，免得边缘发虚
            return Sprite.Create(tex, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 4f);
        }

        void LateUpdate()
        {
            try
            {
                var cam = Camera.main;
                var list = AiComponentsField != null
                    ? AiComponentsField.GetValue(null) as List<AIComponent>
                    : null;

                int used = 0;
                if (cam != null && list != null)
                {
                    // 屏幕像素 → 世界单位（游戏是正交 2D 相机；万一不是就退回一个固定比例）
                    float pxPerUnit = (cam.orthographic && cam.orthographicSize > 0f)
                        ? Screen.height / (2f * cam.orthographicSize)
                        : 100f;
                    float minW = MinWidthPx / pxPerUnit;
                    float maxW = MaxWidthPx / pxPerUnit;
                    float barH = BarHeightPx / pxPerUnit;
                    float gap = HeadGapPx / pxPerUnit;

                    for (int i = 0; i < list.Count; i++)
                    {
                        var ai = list[i];
                        if (ai == null) continue;
                        if (!ai.gameObject.activeInHierarchy) continue;
                        // 跳过树、装饰物这类被动物件（它们也挂在 aiComponents 里、也有 Health，画血条很突兀）：
                        // 判据和游戏自己的一模一样 —— AIController.GetClosestAIPos 里就是 ai.tag.Contains("Passive") 就跳过。
                        if (ai.tag.Contains("Passive")) continue;

                        // 血量：敌人本体上的 Health（没挂就往上找一层）
                        var health = ai.GetComponent<Health>();
                        if (health == null) health = ai.GetComponentInParent<Health>();
                        if (health == null) continue;
                        int hp = health.HP;
                        int max = health.maxHP;
                        if (hp <= 0 || max <= 0) continue;   // 已死 / 无血量上限的 AI 不画

                        // 头顶位置与精灵宽度：取敌人的 SpriteRenderer 包围盒
                        var sr = ai.GetComponent<SpriteRenderer>();
                        if (sr == null) sr = ai.GetComponentInChildren<SpriteRenderer>();
                        Vector3 head;
                        float worldWidth;
                        if (sr != null)
                        {
                            Bounds b = sr.bounds;
                            // 条的中心点 = 精灵顶边再往上 gap + 半个条高
                            head = new Vector3(b.center.x, b.max.y + gap + barH * 0.5f, b.center.z);
                            worldWidth = b.size.x;
                        }
                        else
                        {
                            head = ai.transform.position + new Vector3(0f, gap + barH * 0.5f, 0f);
                            worldWidth = pxPerUnit > 0f ? 40f / pxPerUnit : 1f;
                        }

                        float width = Mathf.Clamp(worldWidth * WidthRatio, minW, maxW);

                        var bar = GetBar(used++);
                        if (!bar.Root.gameObject.activeSelf) bar.Root.gameObject.SetActive(true);
                        bar.Root.position = head;
                        bar.Root.localScale = new Vector3(width, barH, 1f);
                        float ratio = Mathf.Clamp01((float)hp / max);
                        bar.Fill.localScale = new Vector3(ratio, 1f, 1f);
                        // 红条左对齐：根节点局部坐标里 x ∈ [-0.5, +0.5]，
                        // 缩到 ratio 宽后中心要挪到 -0.5 + ratio/2，右边缘才跟着血量缩
                        bar.Fill.localPosition = new Vector3(-0.5f + ratio * 0.5f, 0f, -0.01f);
                    }
                }

                // 对象池里没用到的条全部藏起来
                for (int i = used; i < bars.Count; i++)
                {
                    if (bars[i].Root.gameObject.activeSelf) bars[i].Root.gameObject.SetActive(false);
                }
            }
            catch (Exception e) { Debug.LogWarning("[SimpleHealthBars] LateUpdate failed: " + e); }
        }

        // 从池里取第 i 条，不够就现造一条
        Bar GetBar(int i)
        {
            while (bars.Count <= i) bars.Add(CreateBar());
            return bars[i];
        }

        // 造一条血条：root（空节点，负责定位与整体缩放） > bg（半透明黑底槽） + fill（红条，左对齐按比例伸缩）
        Bar CreateBar()
        {
            var rootGo = new GameObject("bar");
            rootGo.transform.SetParent(transform, false);

            var bgGo = new GameObject("bg");
            bgGo.transform.SetParent(rootGo.transform, false);
            var bg = bgGo.AddComponent<SpriteRenderer>();
            bg.sprite = whiteSprite;
            bg.color = new Color(0f, 0f, 0f, 0.72f);   // 半透明黑底槽
            bg.sortingOrder = SortingOrder;

            var fillGo = new GameObject("fill");
            fillGo.transform.SetParent(rootGo.transform, false);
            fillGo.transform.localPosition = new Vector3(0f, 0f, -0.01f);   // 往相机方向挪一点，盖在底槽上
            var fill = fillGo.AddComponent<SpriteRenderer>();
            fill.sprite = whiteSprite;
            fill.color = new Color(0.92f, 0.13f, 0.16f, 1f);   // 红
            fill.sortingOrder = SortingOrder + 1;

            rootGo.SetActive(false);
            return new Bar { Root = rootGo.transform, Fill = fillGo.transform };
        }
    }
}