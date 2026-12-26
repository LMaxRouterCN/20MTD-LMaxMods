using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using flanne;
using flanne.Core;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace SimpleHealthBars
{
    // 简单血条 / Simple Health Bars
    // 原版没有敌人血条；本模组在每个活着的敌人头顶画一条红色血条（半透明黑底槽 + 红条，红条长度 = 当前 HP / 最大 HP）。
    // 数据全部取自原版运行时对象，不碰任何资产、不改游戏逻辑：
    //   · 敌人清单：AIController 的静态私有列表 aiComponents（Awake 里建表，AIComponent.Register/UnRegister 维护，活着的 AI 都在这）
    //   · 血量：敌人 GameObject 上的 flanne.Health（HP / maxHP，碰撞受击检测也是这么拿的）
    //   · 头顶位置：敌人 SpriteRenderer.bounds 的顶边中点，经 Camera.main.WorldToScreenPoint 投到屏幕坐标
    // 画在一张独立的常驻 Overlay Canvas 上（DontDestroyOnLoad），每帧从条对象池里取，多余的下帧隐藏。
    [BepInPlugin(GUID, PluginName, Version)]
    public class SimpleHealthBarsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.simplehealthbars";
        public const string PluginName = "Simple Health Bars";
        public const string Version = "1.0.3";

        internal void Awake()
        {
            // 常驻承载物体：跨场景存活，场景切走/切回来组件还在，列表自然随对象销毁清空
            // 直接带 RectTransform 建出来（Canvas 需要它），再 AddComponent<Canvas> 当血条图层
            var go = new GameObject("LMaxSimpleHealthBars", typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<HealthBarLayer>();
            Logger.LogMessage("[SimpleHealthBars] Awake — 简单血条 armed");
        }
    }

    // 血条图层：一块常驻 Overlay Canvas + 每帧刷新
    internal sealed class HealthBarLayer : MonoBehaviour
    {
        // 压在世界之上：ScreenSpaceOverlay Canvas 永远画在场景相机之后，sortingOrder 只决定它和别的 Overlay Canvas 的先后。
        // 实测把 sortingOrder 降到 -100 也压不到游戏 UI 下面（游戏 UI 不是普通 0 序 Overlay，大概是相机空间 Canvas 或更小的排序值），
        // 所以防盖 UI 靠的是 LateUpdate 里「只在 CombatState 画、其它状态整套收起」，这里的负数只是尽量垫底。
        const int SortingOrder = -100;
        const float BarHeight = 6f;     // 血条高度（屏幕像素）
        const float WidthRatio = 0.8f;  // 血条宽度 = 敌人精灵宽（换算成屏幕像素）× 该比例
        const float MinWidth = 30f;     // 血条宽度下限（屏幕像素）
        const float MaxWidth = 140f;    // 血条宽度上限（屏幕像素）
        const float HeadGap = 4f;       // 血条底边离精灵顶边的间距（屏幕像素）

        static readonly FieldInfo AiComponentsField = AccessTools.Field(typeof(AIController), "aiComponents");

        Canvas canvas;
        readonly List<Bar> bars = new List<Bar>();   // 对象池：第 i 个敌人复用第 i 条
        GameController gameController;               // 缓存，场景切走销毁后自动重找

        sealed class Bar
        {
            public RectTransform Root;   // 整条（底槽所在），底边中点作为锚点对准敌人头顶
            public RectTransform Fill;   // 红条，宽度按血量比例改 sizeDelta.x
        }

        void Awake()
        {
            canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = SortingOrder;
        }

        void LateUpdate()
        {
            try
            {
                var cam = Camera.main;
                var list = AiComponentsField != null
                    ? AiComponentsField.GetValue(null) as List<AIComponent>
                    : null;

                // 只在正常战斗状态（CombatState）画血条：升级选卡是 PowerupMenuState、ESC 暂停是 PauseState、
                // 宝箱 / 恶魔交易 / 武器进化也各有各的状态。
                // 血条层是 ScreenSpaceOverlay Canvas，实测 sortingOrder 调到 -100 仍然排在游戏 UI 上面
                //（1.0.1 的改法无效），所以改成按游戏状态整套显示/隐藏：当前状态不是 CombatState 时直接跳到下面的隐藏循环。
                if (gameController == null) gameController = UnityEngine.Object.FindObjectOfType<GameController>();
                bool inCombat = gameController != null && gameController.CurrentState is CombatState;

                int used = 0;
                if (inCombat && cam != null && list != null)
                {
                    float sf = canvas.scaleFactor > 0f ? canvas.scaleFactor : 1f;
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

                        // 头顶世界坐标与精灵宽度：取敌人的 SpriteRenderer 包围盒
                        var sr = ai.GetComponent<SpriteRenderer>();
                        if (sr == null) sr = ai.GetComponentInChildren<SpriteRenderer>();
                        Vector3 head;
                        float worldWidth;
                        if (sr != null)
                        {
                            Bounds b = sr.bounds;
                            head = new Vector3(b.center.x, b.max.y, b.center.z);
                            worldWidth = b.size.x;
                        }
                        else
                        {
                            head = ai.transform.position;
                            worldWidth = 1f;
                        }

                        Vector3 sp = cam.WorldToScreenPoint(head);
                        if (sp.z <= 0f) continue;   // 在摄像机后面
                        if (sp.x < -200f || sp.x > Screen.width + 200f || sp.y < -100f || sp.y > Screen.height + 100f) continue;

                        // 世界单位 → 屏幕像素（游戏是正交 2D 相机；万一不是就退回一个固定比例）
                        float pxPerUnit = (cam.orthographic && cam.orthographicSize > 0f)
                            ? Screen.height / (2f * cam.orthographicSize)
                            : 100f;
                        float width = Mathf.Clamp(worldWidth * pxPerUnit * WidthRatio, MinWidth, MaxWidth);

                        var bar = GetBar(used++);
                        if (!bar.Root.gameObject.activeSelf) bar.Root.gameObject.SetActive(true);
                        bar.Root.sizeDelta = new Vector2(width, BarHeight);
                        // Overlay Canvas 的坐标原点在屏幕左下角、单位是 canvas 单位（屏幕像素 / scaleFactor）
                        bar.Root.position = new Vector3(sp.x / sf, (sp.y + HeadGap) / sf, 0f);
                        bar.Fill.sizeDelta = new Vector2(width * Mathf.Clamp01((float)hp / max), 0f);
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

        // 造一条血条：root（透明容器，负责定位） > bg（半透明黑底槽） + fill（红条，左对齐按比例伸缩）
        Bar CreateBar()
        {
            // root：锚在 Canvas 左下角，pivot 放在底边中点（底边中点对准敌人头顶）
            var rootGo = new GameObject("bar", typeof(RectTransform));
            var root = rootGo.GetComponent<RectTransform>();
            root.SetParent(transform, false);
            root.anchorMin = new Vector2(0f, 0f);
            root.anchorMax = new Vector2(0f, 0f);
            root.pivot = new Vector2(0.5f, 0f);
            root.sizeDelta = new Vector2(40f, BarHeight);

            // 底槽：撑满 root，半透明黑（Image 不设 sprite 时就是一整块纯色四边形）
            var bgGo = new GameObject("bg", typeof(RectTransform));
            var bgRt = bgGo.GetComponent<RectTransform>();
            bgRt.SetParent(root, false);
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            var bgImg = bgGo.AddComponent<Image>();
            bgImg.color = new Color(0f, 0f, 0f, 0.72f);
            bgImg.raycastTarget = false;

            // 红条：锚在左边、高度撑满 root，宽度 = sizeDelta.x（血量为满格时由 LateUpdate 写成整条宽）
            var fillGo = new GameObject("fill", typeof(RectTransform));
            var fillRt = fillGo.GetComponent<RectTransform>();
            fillRt.SetParent(root, false);
            fillRt.anchorMin = new Vector2(0f, 0f);
            fillRt.anchorMax = new Vector2(0f, 1f);
            fillRt.pivot = new Vector2(0f, 0.5f);
            fillRt.anchoredPosition = Vector2.zero;
            fillRt.sizeDelta = new Vector2(40f, 0f);   // y = 0：高度跟随父级
            var fillImg = fillGo.AddComponent<Image>();
            fillImg.color = new Color(0.92f, 0.13f, 0.16f, 1f);   // 红
            fillImg.raycastTarget = false;

            rootGo.SetActive(false);
            return new Bar { Root = root, Fill = fillRt };
        }
    }
}