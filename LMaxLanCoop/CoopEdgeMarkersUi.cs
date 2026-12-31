using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.4.3：战斗内队友出屏标记。
    /// 队友在屏幕内时由头顶名牌显示；一旦离开视口，就在对应方向的屏幕边缘画一个圆形裁剪头像 + 玩家名。
    /// 使用 uGUI ScreenSpaceOverlay（不依赖 IMGUI 皮肤），圆形裁剪通过 Mask + 运行时生成的圆盘 Sprite 实现。
    /// </summary>
    internal sealed class CoopEdgeMarkersUi : MonoBehaviour
    {
        private sealed class MarkerView
        {
            public uint PlayerId;
            public RectTransform Root;
            public Image Border;
            public Image Avatar;
            public Text Name;
            public string LastCharName;
            public bool LastDowned;
            public bool LastHasPortrait;
        }

        // 0.4.4：出屏队友头像整体缩小（原 54px 头像在 1080p 以下窗口里几乎占了 1/9 屏高，用户反馈“人物圆圈太大”）
        private const float MarkerWidth = 76f;
        private const float MarkerHeight = 58f;
        // 头像圆心在标记根节点内的局部坐标（根节点 pivot 在左下角）
        private const float AvatarLocalX = 38f;
        private const float AvatarLocalY = 40f;
        // 边距：0.4.4 实测 44px 时底部标记的名字会压在原版底部操作提示上，抬高到 68 让名字落在提示条上方；X 48 保证名字不被屏幕左右边裁切
        private const float ScreenMarginX = 48f;
        private const float ScreenMarginY = 68f;

        private Canvas _canvas;
        private readonly Dictionary<uint, MarkerView> _views = new Dictionary<uint, MarkerView>();
        private readonly HashSet<uint> _seenIds = new HashSet<uint>();
        private readonly List<TeammateMarkerInfo> _markers = new List<TeammateMarkerInfo>();
        private static Sprite s_circleSprite;

        private void EnsureCanvas()
        {
            if (_canvas != null) return;
            GameObject go = new GameObject("CoopEdgeMarkersCanvas");
            go.transform.SetParent(transform, false);
            _canvas = go.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 700;
            CanvasScaler scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = 1f;
        }

        private static Sprite CircleSprite
        {
            get
            {
                if (s_circleSprite != null) return s_circleSprite;
                // 运行时生成 64×64 抗锯齿白色圆盘，Mask 与边框共用同一张 Sprite
                const int n = 64;
                Texture2D tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
                tex.name = "CoopEdgeMarkerCircle";
                tex.filterMode = FilterMode.Bilinear;
                tex.wrapMode = TextureWrapMode.Clamp;
                float r = n * 0.5f - 1f;
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        float dx = x + 0.5f - n * 0.5f;
                        float dy = y + 0.5f - n * 0.5f;
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = Mathf.Clamp01(r - d + 0.5f);
                        tex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
                    }
                }
                tex.Apply();
                s_circleSprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), n);
                return s_circleSprite;
            }
        }

        private static Font s_markerFont;

        private static Font MarkerFont
        {
            get
            {
                // 多玩家时复用同一个动态字体对象，避免每个标记都新建一份 OS 字体
                if (s_markerFont != null) return s_markerFont;
                Font f = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Arial" }, 13);
                s_markerFont = f != null ? f : Resources.GetBuiltinResource<Font>("Arial.ttf");
                return s_markerFont;
            }
        }

        private MarkerView CreateView(uint playerId)
        {
            EnsureCanvas();
            MarkerView v = new MarkerView();
            v.PlayerId = playerId;

            GameObject rootGo = new GameObject("EdgeMarker_" + playerId, typeof(RectTransform));
            rootGo.transform.SetParent(_canvas.transform, false);
            RectTransform rootRt = rootGo.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.zero;
            rootRt.pivot = Vector2.zero;
            rootRt.sizeDelta = new Vector2(MarkerWidth, MarkerHeight);
            rootRt.anchoredPosition = Vector2.zero;
            v.Root = rootRt;

            // 外圈：比头像略大一圈的圆盘，作为浅色描边/暗底
            GameObject borderGo = new GameObject("Border", typeof(RectTransform));
            borderGo.transform.SetParent(rootGo.transform, false);
            RectTransform borderRt = borderGo.GetComponent<RectTransform>();
            borderRt.anchorMin = Vector2.zero;
            borderRt.anchorMax = Vector2.zero;
            borderRt.pivot = new Vector2(0.5f, 0.5f);
            borderRt.sizeDelta = new Vector2(40f, 40f);
            borderRt.anchoredPosition = new Vector2(AvatarLocalX, AvatarLocalY);
            v.Border = borderGo.AddComponent<Image>();
            v.Border.sprite = CircleSprite;
            v.Border.color = new Color(1f, 1f, 1f, 0.92f);
            v.Border.raycastTarget = false;

            // 圆形裁剪容器：Mask + 圆形 Image（自身不显示），子物体头像被圆盘形状裁切
            GameObject maskGo = new GameObject("AvatarMask", typeof(RectTransform));
            maskGo.transform.SetParent(rootGo.transform, false);
            RectTransform maskRt = maskGo.GetComponent<RectTransform>();
            maskRt.anchorMin = Vector2.zero;
            maskRt.anchorMax = Vector2.zero;
            maskRt.pivot = new Vector2(0.5f, 0.5f);
            maskRt.sizeDelta = new Vector2(36f, 36f);
            maskRt.anchoredPosition = new Vector2(AvatarLocalX, AvatarLocalY);
            Image maskImage = maskGo.AddComponent<Image>();
            maskImage.sprite = CircleSprite;
            maskImage.color = Color.white;
            maskImage.raycastTarget = false;
            Mask mask = maskGo.AddComponent<Mask>();
            mask.showMaskGraphic = false;

            GameObject avatarGo = new GameObject("Avatar", typeof(RectTransform));
            avatarGo.transform.SetParent(maskGo.transform, false);
            RectTransform avatarRt = avatarGo.GetComponent<RectTransform>();
            avatarRt.anchorMin = Vector2.zero;
            avatarRt.anchorMax = Vector2.one;
            avatarRt.offsetMin = Vector2.zero;
            avatarRt.offsetMax = Vector2.zero;
            v.Avatar = avatarGo.AddComponent<Image>();
            v.Avatar.preserveAspect = true;
            v.Avatar.raycastTarget = false;

            // 玩家名：头像正下方居中，带黑色描边保证任何背景上都看得清
            GameObject textGo = new GameObject("Name", typeof(RectTransform));
            textGo.transform.SetParent(rootGo.transform, false);
            RectTransform textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.zero;
            textRt.pivot = new Vector2(0.5f, 0f);
            textRt.sizeDelta = new Vector2(MarkerWidth, 18f);
            textRt.anchoredPosition = new Vector2(AvatarLocalX, 0f);
            v.Name = textGo.AddComponent<Text>();
            v.Name.font = MarkerFont;
            v.Name.fontSize = 12;
            v.Name.alignment = TextAnchor.LowerCenter;
            v.Name.horizontalOverflow = HorizontalWrapMode.Overflow;
            v.Name.verticalOverflow = VerticalWrapMode.Overflow;
            v.Name.color = Color.white;
            v.Name.raycastTarget = false;
            Outline outline = textGo.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
            outline.effectDistance = new Vector2(1f, -1f);

            _views[playerId] = v;
            return v;
        }

        private void Update()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsBattleMarkersActive)
            {
                HideAll();
                return;
            }
            Camera cam = Camera.main;
            if (cam == null)
            {
                HideAll();
                return;
            }

            _markers.Clear();
            s.CollectTeammateMarkers(_markers);
            _seenIds.Clear();
            float w = Screen.width;
            float h = Screen.height;
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float halfW = Mathf.Max(1f, cx - ScreenMarginX);
            float halfH = Mathf.Max(1f, cy - ScreenMarginY);

            for (int i = 0; i < _markers.Count; i++)
            {
                TeammateMarkerInfo info = _markers[i];
                if (info.PlayerId == 0 || info.PlayerId == CoopSession.LocalPlayerId) continue;
                _seenIds.Add(info.PlayerId);

                Vector3 sp = cam.WorldToScreenPoint(info.WorldPos);
                bool behind = sp.z < 0f;
                if (behind)
                {
                    // 在镜头背后时 WorldToScreenPoint 会左右/上下翻转且 z 为负，镜像回来才能得到正确的屏幕外方向
                    sp.x = w - sp.x;
                    sp.y = h - sp.y;
                }
                bool onScreen = !behind && sp.x >= 0f && sp.x <= w && sp.y >= 0f && sp.y <= h;
                MarkerView view;
                if (!_views.TryGetValue(info.PlayerId, out view))
                {
                    if (onScreen) continue; // 屏幕内不需要边缘标记，等真正出屏再创建
                    view = CreateView(info.PlayerId);
                }
                if (onScreen)
                {
                    if (view.Root.gameObject.activeSelf) view.Root.gameObject.SetActive(false);
                    continue;
                }

                float dx = sp.x - cx;
                float dy = sp.y - cy;
                if (dx * dx + dy * dy < 0.01f) { dx = 1f; dy = 0f; }
                // 从屏幕中心沿目标方向射线，夹到留出头像/名字边距的屏幕矩形边缘
                float tx = Mathf.Abs(dx) > 0.0001f ? halfW / Mathf.Abs(dx) : float.MaxValue;
                float ty = Mathf.Abs(dy) > 0.0001f ? halfH / Mathf.Abs(dy) : float.MaxValue;
                float t = Mathf.Min(tx, ty);
                float ax = cx + dx * t;
                float ay = cy + dy * t;

                if (!view.Root.gameObject.activeSelf) view.Root.gameObject.SetActive(true);
                view.Root.anchoredPosition = new Vector2(Mathf.Round(ax - AvatarLocalX), Mathf.Round(ay - AvatarLocalY));

                bool downed = info.LifeState == CoopLifeState.Downed;
                UpdateAppearance(view, info, downed);
            }

            // 清理已经不在队伍/已上线的成员标记
            if (_views.Count > 0)
            {
                _removeIds.Clear();
                foreach (KeyValuePair<uint, MarkerView> kv in _views)
                {
                    if (!_seenIds.Contains(kv.Key)) _removeIds.Add(kv.Key);
                }
                for (int i = 0; i < _removeIds.Count; i++)
                {
                    MarkerView v;
                    if (_views.TryGetValue(_removeIds[i], out v) && v.Root != null) Destroy(v.Root.gameObject);
                    _views.Remove(_removeIds[i]);
                }
            }
        }
        private readonly List<uint> _removeIds = new List<uint>();

        private void UpdateAppearance(MarkerView view, TeammateMarkerInfo info, bool downed)
        {
            string charName = info.CharName ?? "";
            if (view.LastCharName != charName || view.LastDowned != downed)
            {
                view.LastCharName = charName;
                view.LastDowned = downed;
                Sprite portrait = CoopSession.FindCharacterPortrait(charName);
                view.LastHasPortrait = portrait != null;
                if (portrait != null)
                {
                    view.Avatar.sprite = portrait;
                    view.Avatar.preserveAspect = true;
                    view.Avatar.color = downed ? new Color(0.62f, 0.62f, 0.62f, 1f) : Color.white;
                }
                else
                {
                    // 找不到角色头像时兜底：按名字哈希取一个可区分的底色圆
                    view.Avatar.sprite = CircleSprite;
                    view.Avatar.preserveAspect = false;
                    Color baseColor = NameColor(info.Name ?? charName);
                    view.Avatar.color = downed ? new Color(0.5f, 0.5f, 0.5f, 1f) : baseColor;
                }
                view.Border.color = downed ? new Color(0.62f, 0.62f, 0.62f, 0.95f) : new Color(1f, 1f, 1f, 0.92f);
            }
            string nm = info.Name ?? "";
            if (view.Name.text != nm) view.Name.text = nm;
            Color nc = downed ? new Color(0.75f, 0.75f, 0.75f, 1f) : Color.white;
            if (view.Name.color != nc) view.Name.color = nc;
        }

        private static Color NameColor(string s)
        {
            int h = 17;
            if (!string.IsNullOrEmpty(s))
            {
                for (int i = 0; i < s.Length; i++) h = h * 31 + s[i];
            }
            float hue = Mathf.Abs(h % 360) / 360f;
            return Color.HSVToRGB(hue, 0.55f, 0.78f);
        }

        private void HideAll()
        {
            foreach (KeyValuePair<uint, MarkerView> kv in _views)
            {
                if (kv.Value != null && kv.Value.Root != null && kv.Value.Root.gameObject.activeSelf)
                    kv.Value.Root.gameObject.SetActive(false);
            }
        }
    }
}
