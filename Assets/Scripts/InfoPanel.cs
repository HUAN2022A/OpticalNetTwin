using UnityEngine;
using UnityEngine.UI;

namespace OpticalNetTwin
{
    // M1 信息浮窗：程序化 World Space Canvas + 旧版 UnityEngine.UI.Text。
    // 为什么不用 TextMeshPro：TMP 静态字体资产没有 CJK 字形，需要自制思源黑体子集；
    // 而内置动态字体（LegacyRuntime.ttf）在 Android 上能经系统字体回退直接渲染中文。
    // M2 引入 TMP 中文字体资产后再迁移（docs 第 8 节风险项）。
    public class InfoPanel : MonoBehaviour
    {
        [Header("面板尺寸（世界坐标，米）")]
        public float textHeightMeters = 0.12f; // 单行文字的名义世界高度，保证头显内可读
        public int fontSizePx = 40;
        public float panelWidthMeters = 1.3f;
        public float panelHeightMeters = 1.0f;

        [Header("配色：半透明黑底白字")]
        public Color backgroundColor = new Color(0f, 0f, 0f, 0.75f);
        public Color textColor = Color.white;

        public float sidePaddingPx = 24f;

        const string HintText = "将射线指向沙盘中的节点或光缆\n按 A 键或扣动右手食指扳机查看详情";

        Text _text;
        bool _showingHint;

        void Awake()
        {
            BuildCanvas();
            ShowHint();
        }

        public void Show(string title, string body)
        {
            EnsureText();
            _showingHint = false;
            string bodyText = body ?? string.Empty;
            _text.text = string.IsNullOrEmpty(title) ? bodyText : $"【{title}】\n{bodyText}";
        }

        public void ShowHint()
        {
            // 射线未命中时每帧都会调用，用标记去重避免每帧重设文本
            if (_showingHint) return;
            EnsureText();
            _showingHint = true;
            _text.text = HintText;
        }

        void EnsureText()
        {
            if (_text == null) BuildCanvas();
        }

        void BuildCanvas()
        {
            if (_text != null) return;

            // 像素 → 米：localScale 使 fontSizePx 对应 textHeightMeters，
            // 面板像素尺寸再由期望的米制宽高反推
            float scale = Mathf.Max(textHeightMeters, 0.01f) / Mathf.Max(fontSizePx, 1);
            int widthPx = Mathf.Max(Mathf.RoundToInt(panelWidthMeters / scale), 64);
            int heightPx = Mathf.Max(Mathf.RoundToInt(panelHeightMeters / scale), 64);

            GameObject canvasGO = new GameObject("PanelCanvas");
            canvasGO.transform.SetParent(transform, false);
            Canvas canvas = canvasGO.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            RectTransform canvasRect = canvas.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(widthPx, heightPx);
            canvasRect.localPosition = Vector3.zero;
            canvasRect.localRotation = Quaternion.identity;
            canvasGO.transform.localScale = new Vector3(scale, scale, scale);

            GameObject bgGO = new GameObject("Background");
            bgGO.transform.SetParent(canvasGO.transform, false);
            Image bg = bgGO.AddComponent<Image>();
            bg.color = backgroundColor;
            bg.raycastTarget = false; // 纯展示，不参与 UI 事件
            Stretch(bg.GetComponent<RectTransform>(), 0f);

            GameObject textGO = new GameObject("Text");
            textGO.transform.SetParent(canvasGO.transform, false);
            _text = textGO.AddComponent<Text>();
            _text.font = ResolveFont();
            _text.fontSize = fontSizePx;
            _text.color = textColor;
            _text.alignment = TextAnchor.UpperLeft;
            _text.horizontalOverflow = HorizontalWrapMode.Wrap;
            _text.verticalOverflow = VerticalWrapMode.Overflow; // 内容超出面板时向下延伸，不裁字
            _text.raycastTarget = false;
            // 关闭富文本：数据里的 '<' 会被当作标签吞掉，宁要原样显示
            _text.supportRichText = false;
            Stretch(textGO.GetComponent<RectTransform>(), sidePaddingPx);
        }

        static void Stretch(RectTransform rect, float padding)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(padding, padding);
            rect.offsetMax = new Vector2(-padding, -padding);
        }

        static Font ResolveFont()
        {
            // Unity 6 内置字体叫 LegacyRuntime.ttf，旧版叫 Arial.ttf，按序尝试
            Font font = TryBuiltinFont("LegacyRuntime.ttf") ?? TryBuiltinFont("Arial.ttf");
            if (font == null)
                Debug.LogError("[InfoPanel] 找不到内置动态字体，中文文本将无法渲染。");
            return font;
        }

        static Font TryBuiltinFont(string name)
        {
            try
            {
                return Resources.GetBuiltinResource<Font>(name);
            }
            catch (System.Exception)
            {
                return null;
            }
        }
    }
}
