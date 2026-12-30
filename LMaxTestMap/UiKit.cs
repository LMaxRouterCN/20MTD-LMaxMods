using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LMaxTestMap
{
    // 测试地图自带的一套极小 UGUI/TMP 工具，不依赖 LMaxCodex。
    // 所有坐标采用「父物体左上角为原点、y 向下」的顶左锚点/枢轴约定；
    // 颜色与直角边框保持与游戏内图鉴/菜单相近的深色木头 + 深绿色调，不使用圆角。
    internal sealed class UiButton
    {
        internal RectTransform Rect;
        internal Image Image;
        internal Button Button;
        internal TMP_Text Label;
    }

    internal static class UiKit
    {
        internal static readonly Color PanelBg = new Color(0.075f, 0.09f, 0.065f, 0.96f);
        internal static readonly Color PanelBorder = new Color(0.42f, 0.62f, 0.38f, 1f);
        internal static readonly Color SectionLine = new Color(0.25f, 0.36f, 0.23f, 1f);
        internal static readonly Color ButtonBg = new Color(0.25f, 0.2f, 0.16f, 0.95f);
        internal static readonly Color ButtonBgActive = new Color(0.16f, 0.36f, 0.18f, 0.98f);
        internal static readonly Color ButtonBgDanger = new Color(0.32f, 0.18f, 0.14f, 0.95f);
        internal static readonly Color TextNormal = new Color(0.95f, 0.91f, 0.82f, 1f);
        internal static readonly Color TextMuted = new Color(0.68f, 0.70f, 0.62f, 1f);
        internal static readonly Color TextActive = new Color(0.62f, 1f, 0.62f, 1f);
        internal static readonly Color ViewportBg = new Color(0.02f, 0.025f, 0.02f, 0.55f);

        internal static TMP_FontAsset GetSceneFont()
        {
            // 标题/战斗场景里都有 TMP_Text，取场景字体；没有时退回 TMP 默认字体。
            TMP_Text[] texts = UnityEngine.Object.FindObjectsOfType<TMP_Text>();
            if (texts != null && texts.Length > 0 && texts[0] != null && texts[0].font != null)
            {
                return texts[0].font;
            }
            return TMP_Settings.defaultFontAsset;
        }

        internal static GameObject MakeOverlayCanvas(string name, int sortingOrder)
        {
            GameObject go = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            UnityEngine.Object.DontDestroyOnLoad(go);
            Canvas canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            CanvasScaler scaler = go.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            return go;
        }

        // 顶左锚点/枢轴，rect.x / rect.y 表示父物体左上角向右/向下偏移。
        internal static RectTransform NewRect(string name, Transform parent, Rect rect)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(rect.width, rect.height);
            rt.anchoredPosition = new Vector2(rect.x, -rect.y);
            return rt;
        }

        internal static TMP_Text MakeText(string name, Transform parent, TMP_FontAsset font, int size, Rect rect,
            string text, TextAlignmentOptions align = TextAlignmentOptions.Left, Color? color = null, bool bold = false)
        {
            RectTransform rt = NewRect(name, parent, rect);
            TextMeshProUGUI tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = font;
            tmp.fontSize = size;
            tmp.alignment = align;
            tmp.color = color.HasValue ? color.Value : TextNormal;
            tmp.raycastTarget = false;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.extraPadding = true;
            tmp.text = bold ? "<b>" + text + "</b>" : text;
            return tmp;
        }

        internal static UiButton MakeButton(string name, Transform parent, Rect rect, string label,
            TMP_FontAsset font, int fontSize, Action onClick, Color? bg = null, Color? textColor = null)
        {
            RectTransform rt = NewRect(name, parent, rect);
            Image img = rt.gameObject.AddComponent<Image>();
            img.color = bg.HasValue ? bg.Value : ButtonBg;
            img.raycastTarget = true;

            Button btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.ColorTint;
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.18f, 1.18f, 1.18f, 1f);
            cb.pressedColor = new Color(0.72f, 0.72f, 0.72f, 1f);
            cb.selectedColor = Color.white;
            cb.disabledColor = new Color(0.5f, 0.5f, 0.5f, 0.6f);
            cb.colorMultiplier = 1f;
            cb.fadeDuration = 0.06f;
            btn.colors = cb;
            if (onClick != null)
            {
                btn.onClick.AddListener(() => onClick());
            }

            RectTransform labelRt = NewRect("label", rt, new Rect(0f, 0f, rect.width, rect.height));
            TextMeshProUGUI tmp = labelRt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = font;
            tmp.fontSize = fontSize;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = textColor.HasValue ? textColor.Value : TextNormal;
            tmp.raycastTarget = false;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.extraPadding = true;
            tmp.text = label;

            return new UiButton { Rect = rt, Image = img, Button = btn, Label = tmp };
        }

        internal static void SetButtonState(UiButton button, string label, bool active)
        {
            if (button == null)
            {
                return;
            }
            if (button.Label != null)
            {
                button.Label.text = label;
                button.Label.color = active ? TextActive : TextNormal;
            }
            if (button.Image != null)
            {
                button.Image.color = active ? ButtonBgActive : ButtonBg;
            }
        }

        internal static void SetButtonColor(UiButton button, Color bg, Color textColor)
        {
            if (button == null)
            {
                return;
            }
            if (button.Image != null)
            {
                button.Image.color = bg;
            }
            if (button.Label != null)
            {
                button.Label.color = textColor;
            }
        }

        // 直角细边框：在指定区域四周各铺一条细条。
        internal static void AddFrame(Transform parent, float x, float y, float width, float height, Color color, float thickness)
        {
            MakeStripe(parent, x, y, width, thickness, color);
            MakeStripe(parent, x, y + height - thickness, width, thickness, color);
            MakeStripe(parent, x, y, thickness, height, color);
            MakeStripe(parent, x + width - thickness, y, thickness, height, color);
        }

        internal static void MakeStripe(Transform parent, float x, float y, float width, float height, Color color)
        {
            RectTransform rt = NewRect("stripe", parent, new Rect(x, y, width, height));
            Image img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
        }

        internal static void MakeLine(Transform parent, float x, float y, float width, float height, Color color)
        {
            MakeStripe(parent, x, y, width, height, color);
        }
    }
}