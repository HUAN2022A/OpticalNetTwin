using UnityEngine;
using UnityEngine.UI;

namespace OpticalNetTwin
{
    // M1.5 HUD 构建助手（静态类）：与 InfoPanel 同一套程序化 UI 约定 ——
    //  · 字体只用内置动态字体 LegacyRuntime.ttf（旧版 Unity 回退 Arial.ttf）：
    //    动态字体在 Android 上经系统字体回退链可直接渲染中文，零外部字体资产；
    //    禁用 TextMeshPro（TMP 静态字体资产无 CJK 字形，理由详见 InfoPanel 头注释）；
    //  · 面板 = 纯色 Image（半透明黑底 alpha≈0.55，风格与 InfoPanel 一致）；
    //  · 文字 = 旧版 UnityEngine.UI.Text，字号/颜色/对齐参数化；
    //  · 强调色取自 SandboxBuilder 的节点配色常量（public static readonly，单一色源）。
    // 所有创建出的 Graphic 均关闭 raycastTarget：HUD 纯展示，绝不干扰射线点选。
    public static class HudKit
    {
        // HUD 画布像素密度：1px = 1mm（画布整体缩放 1/1000），字号换算直觉化
        public const float PixelsPerMeter = 1000f;

        static Font _cachedFont;

        // 解析内置字体（成功一次后缓存；Unity 6 内置字体叫 LegacyRuntime.ttf，旧版叫 Arial.ttf）。
        // 两者都是动态字体：运行时缺字形（如中文）会走 OS 字体回退，Android 上可正常渲染 CJK。
        public static Font ResolveFont()
        {
            if (_cachedFont != null) return _cachedFont;
            _cachedFont = TryBuiltinFont("LegacyRuntime.ttf") ?? TryBuiltinFont("Arial.ttf");
            if (_cachedFont == null)
                Debug.LogError("[HudKit] 找不到内置动态字体，HUD 中文文本将无法渲染。");
            return _cachedFont;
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

        // 半透明纯色面板（默认黑底；传节点色可做强调色块）。中心锚点：anchoredPosition 即面板中心。
        public static Image CreatePanel(Transform parent, string objectName, Color color)
        {
            GameObject go = new GameObject(objectName);
            go.transform.SetParent(parent, false);
            Image image = go.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            RectTransform rect = image.rectTransform;
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            return image;
        }

        // 文字（旧版 UI.Text）。fontSizePx 为画布像素（1px = 1mm，55px ≈ 0.055m 字高）。
        public static Text CreateText(Transform parent, string objectName, string content,
            int fontSizePx, Color color, TextAnchor alignment)
        {
            GameObject go = new GameObject(objectName);
            go.transform.SetParent(parent, false);
            Text text = go.AddComponent<Text>();
            text.font = ResolveFont();
            text.text = content ?? string.Empty;
            text.fontSize = fontSizePx;
            text.color = color;
            text.alignment = alignment;
            text.horizontalOverflow = HorizontalWrapMode.Overflow; // HUD 单行短文案：不折行不裁字
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            text.supportRichText = false; // 与 InfoPanel 一致：文案原样展示，'<' 不当标签吞掉
            RectTransform rect = text.rectTransform;
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            return text;
        }

        // 程序化圆点贴图（底部状态条"绿点"用）：32×32 实心圆 + 1px 羽化边，白色纯色，颜色由 Image.color 控制
        static Sprite _dotSprite;

        public static Sprite GetDotSprite()
        {
            if (_dotSprite != null) return _dotSprite;

            const int size = 32;
            float radius = size * 0.5f - 1f;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color clear = new Color(1f, 1f, 1f, 0f);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - size * 0.5f;
                    float dy = y + 0.5f - size * 0.5f;
                    float alpha = Mathf.Clamp01(radius - Mathf.Sqrt(dx * dx + dy * dy));
                    tex.SetPixel(x, y, alpha <= 0f ? clear : new Color(1f, 1f, 1f, alpha));
                }
            }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply(false, false);
            _dotSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
            return _dotSprite;
        }
    }
}
