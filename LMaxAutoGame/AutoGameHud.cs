using UnityEngine;

namespace LMaxAutoGame
{
    // 战斗画面中间偏下的「正在托管中」提示（IMGUI 绘制，只读 AutoGameBot 的状态）。
    // 用 1x1 纯色贴纸画直角底框和描边，不依赖 GUI.skin.box（避免原版皮肤圆角），风格跟随机内直角色块 UI。
    internal sealed class AutoGameHud : MonoBehaviour
    {
        private GUIStyle _textStyle;
        private GUIStyle _shadowStyle;
        private Font _font;
        private Texture2D _whiteTex;
        private int _cachedFontSize;
        private bool _colorsParsed;

        private Color _textColor = new Color(0.91f, 0.96f, 0.91f, 1f);
        private Color _backColor = new Color(0.05f, 0.09f, 0.07f, 0.55f);
        private Color _borderColor = new Color(0.50f, 0.72f, 0.54f, 0.85f);

        private void EnsureResources()
        {
            if (_font == null)
            {
                _font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 32);
            }
            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _whiteTex.SetPixel(0, 0, Color.white);
                _whiteTex.Apply();
            }
            if (_textStyle == null)
            {
                _textStyle = new GUIStyle(GUI.skin.label)
                {
                    font = _font != null ? _font : GUI.skin.font,
                    fontSize = 32,
                    fontStyle = FontStyle.Bold,
                    richText = false,
                    wordWrap = false,
                    alignment = TextAnchor.MiddleCenter,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0),
                    clipping = TextClipping.Overflow,
                };
                _textStyle.normal.textColor = _textColor;

                _shadowStyle = new GUIStyle(_textStyle);
                _shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.60f);
            }

            // 颜色配置只在资源初始化时解析一次（配置在插件启动时读入，运行期不改）
            if (!_colorsParsed)
            {
                _colorsParsed = true;
                Color c;
                if (ColorUtility.TryParseHtmlString(AutoGameSettings.OverlayTextColor, out c)) _textColor = c;
                if (ColorUtility.TryParseHtmlString(AutoGameSettings.OverlayBackColor, out c))
                {
                    _backColor = new Color(c.r, c.g, c.b, Mathf.Clamp01(AutoGameSettings.OverlayBackAlpha) * c.a);
                }
                else
                {
                    _backColor = new Color(0.05f, 0.09f, 0.07f, Mathf.Clamp01(AutoGameSettings.OverlayBackAlpha));
                }
                if (ColorUtility.TryParseHtmlString(AutoGameSettings.OverlayBorderColor, out c))
                {
                    _borderColor = new Color(c.r, c.g, c.b, c.a * 0.85f);
                }
            }
            if (_textStyle != null) _textStyle.normal.textColor = _textColor;
        }

        private void OnGUI()
        {
            AutoGameBot bot = AutoGameBot.Instance;
            if (!AutoGameSettings.ShowOverlay || bot == null || !bot.IsHudVisible()) return;

            EnsureResources();

            string text = string.IsNullOrEmpty(AutoGameSettings.OverlayText) ? "正在托管中" : AutoGameSettings.OverlayText;
            int fontSize = Mathf.Clamp(Mathf.RoundToInt(Screen.height * AutoGameSettings.OverlayFontScale), 12, 96);
            if (fontSize != _cachedFontSize)
            {
                _cachedFontSize = fontSize;
                _textStyle.fontSize = fontSize;
                _shadowStyle.fontSize = fontSize;
            }

            GUIContent content = new GUIContent(text);
            Vector2 textSize = _textStyle.CalcSize(content);
            float padX = Mathf.Max(14f, fontSize * 0.9f);
            float padY = Mathf.Max(8f, fontSize * 0.42f);
            float width = textSize.x + padX * 2f;
            float height = textSize.y + padY * 2f;
            float centerX = Screen.width * 0.5f;
            float centerY = Screen.height * Mathf.Clamp(AutoGameSettings.OverlayVerticalPosition, 0f, 1f);
            Rect box = new Rect(centerX - width * 0.5f, centerY - height * 0.5f, width, height);

            // 背景直角块
            GUI.color = _backColor;
            GUI.DrawTexture(box, _whiteTex);

            // 1~2px 直角描边
            float border = Mathf.Max(1f, Mathf.Round(Screen.height / 1080f * 2f));
            GUI.color = _borderColor;
            GUI.DrawTexture(new Rect(box.x, box.y, box.width, border), _whiteTex);
            GUI.DrawTexture(new Rect(box.x, box.yMax - border, box.width, border), _whiteTex);
            GUI.DrawTexture(new Rect(box.x, box.y, border, box.height), _whiteTex);
            GUI.DrawTexture(new Rect(box.xMax - border, box.y, border, box.height), _whiteTex);

            // 文字 + 右下阴影
            GUI.color = Color.white;
            float shadow = Mathf.Max(1f, Mathf.Round(fontSize * 0.06f));
            GUI.Label(new Rect(box.x + shadow, box.y + shadow, box.width, box.height), content, _shadowStyle);
            GUI.Label(box, content, _textStyle);
        }
    }
}
