using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace OpticalNetTwin
{
    // M1.5 HUD 六件套：顶部标题栏（主标题 + 实时时钟）、左侧节点图例（色块+名称+数量）、
    // 右侧 KPI 卡 ×3（数字滚动）、底部状态条（绿点 + 系统状态）。
    // 全部经 HudKit 程序化生成（零外部素材、无 TextMeshPro）；Start 里自建 World Space Canvas
    // 挂在自身，再把自身挂到沙盘根（SandboxBuilder）坐标系内并固定朝向用户（不 billboard）。
    // 性能：每帧逻辑只有时钟秒跳守卫与 KPI 滚动窗口（仅 2.5s，滚完即停），无每帧分配；
    // 图例统计走 SandboxBuilder.Built 事件一次性完成（沙盘是异步协程构建的，Start 时还没有节点）。
    public class SandboxHud : MonoBehaviour
    {
        // ── 布局常量（单位：米，坐标相对沙盘根；沙盘区域 1.6m 宽 × 1.0m 深，中心为原点）──
        const float TitleY = 0.62f;   // 顶部标题栏中心高度
        const float TitleW = 1.10f;
        const float TitleH = 0.10f;
        const float LegendX = -1.02f; // 左侧图例中心（画布本地坐标，朝向用户后即用户左手侧）
        const float LegendW = 0.30f;
        const float LegendH = 0.52f;
        const float KpiX = 1.02f;     // 右侧 KPI 卡中心
        const float KpiW = 0.34f;
        const float KpiH = 0.17f;
        const float KpiGap = 0.04f;
        const float StatusY = -0.64f; // 底部状态条中心高度
        const float StatusW = 1.10f;
        const float StatusH = 0.07f;

        // ── 字号（画布像素，1px = 1mm）──
        const int TitleFontPx = 55;   // 主标题 ≈0.055m 白字
        const int ClockFontPx = 34;
        const int LegendFontPx = 22;
        const int KpiLabelFontPx = 22;
        const int KpiValueFontPx = 40; // KPI 大数字
        const int StatusFontPx = 20;

        // ── KPI 滚动参数 ──
        const float RollDelaySeconds = 0.5f;   // Start 后延迟 0.5s 开始
        const float RollDurationSeconds = 2f;  // 2 秒内完成，只滚动一次

        // ── 文案与统计口径（与 SandboxBuilder 的节点类型/配色一一对应，色值引用同一色源）──
        static readonly string[] LegendTypes = { "core", "olt", "crossbox", "splitter", "ont" };
        static readonly string[] LegendNames = { "核心传输站", "OLT机房", "光交箱", "分光器", "接入终端" };
        static readonly string[] KpiLabels = { "网络可用率", "在线用户", "今日告警" };
        static readonly float[] KpiTargets = { 99.98f, 8642f, 0f };
        static readonly Color[] KpiColors =
        {
            SandboxBuilder.ColorCore,     // 网络可用率：青色大数字
            Color.white,                  // 在线用户：白色
            SandboxBuilder.ColorSplitter, // 今日告警：绿色
        };

        const string MainTitleText = "XX科技城 · 光网络数字孪生";
        const string StatusPrefix = "系统运行正常 · 数据更新于 ";

        static readonly Color PanelBg = new Color(0f, 0f, 0f, 0.55f); // 黑底 alpha≈0.55，风格与 InfoPanel 一致
        static readonly Color TextMain = Color.white;
        static readonly Color TextSub = new Color(0.80f, 0.86f, 0.92f, 1f);

        // ── 运行时引用 ──
        Text _clockText;
        Text _statusText;
        readonly Text[] _legendCountTexts = new Text[5];
        readonly Text[] _kpiValueTexts = new Text[3];

        float _rollStartTime;
        bool _rollDone;
        int _lastSecond = -1;

        void OnEnable()
        {
            // 沙盘异步构建完成事件：图例统计的唯一可靠时机（晚于沙盘建成时 IsBuilt 兜底）
            SandboxBuilder.Built += OnSandboxBuilt;
        }

        void OnDisable()
        {
            SandboxBuilder.Built -= OnSandboxBuilt;
        }

        void Start()
        {
            AttachToSandbox();
            BuildAllPanels();
            _rollStartTime = Time.time + RollDelaySeconds;

            if (SandboxBuilder.IsBuilt)
                CollectStats(); // 组件晚于沙盘建成才启用时的兜底
        }

        void OnSandboxBuilt()
        {
            CollectStats();
        }

        // 把 HUD 根挂到沙盘根之下并居中：此后四块 HUD 的坐标即"沙盘坐标系"坐标，
        // 且沙盘若被整体移动，HUD 跟随。固定朝向（不 billboard）：绕 y 转 180°，
        // 画布 +z 指向用户站立方向（与 InfoPanel 的 LookRotation(用户) 同效）。
        // 转向后画布本地 -x 落在用户左手侧 —— 故"左图例 x=-1.02 / 右 KPI x=+1.02"直接按本地方程布置。
        void AttachToSandbox()
        {
            SandboxBuilder sandbox = FindFirstObjectByType<SandboxBuilder>();
            if (sandbox == null)
            {
                Debug.LogWarning("[SandboxHud] 未找到 SandboxBuilder，HUD 暂挂世界原点（图例统计待沙盘出现后经 Built 事件补齐）。");
                transform.rotation = Quaternion.Euler(0f, 180f, 0f);
                return;
            }
            transform.SetParent(sandbox.transform, false);
            transform.localPosition = Vector3.zero;
            transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            transform.localScale = Vector3.one;
        }

        // ── 画布与四块 HUD ──────────────────────────────────────────

        void BuildAllPanels()
        {
            // 画布覆盖四块 HUD 包络（±1.3m × ±0.8m），1px = 1mm（同 InfoPanel 的手动缩放做法）
            GameObject canvasGO = new GameObject("HudCanvas");
            canvasGO.transform.SetParent(transform, false);
            Canvas canvas = canvasGO.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;

            RectTransform canvasRect = canvas.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(2.6f * HudKit.PixelsPerMeter, 1.6f * HudKit.PixelsPerMeter);
            canvasRect.localPosition = Vector3.zero;
            canvasRect.localRotation = Quaternion.identity;
            canvasGO.transform.localScale = Vector3.one * (1f / HudKit.PixelsPerMeter);

            BuildTitleBar(canvasGO.transform);
            BuildLegend(canvasGO.transform);
            BuildKpiCards(canvasGO.transform);
            BuildStatusBar(canvasGO.transform);
        }

        void BuildTitleBar(Transform parent)
        {
            Image bar = HudKit.CreatePanel(parent, "TitleBar", PanelBg);
            bar.rectTransform.sizeDelta = Px(TitleW, TitleH);
            bar.rectTransform.anchoredPosition = Px(0f, TitleY);

            // 主标题居左（左缘留 0.03m 内边距），右侧留给时钟
            Text title = HudKit.CreateText(bar.transform, "Title", MainTitleText,
                TitleFontPx, TextMain, TextAnchor.MiddleLeft);
            title.rectTransform.sizeDelta = Px(0.70f, TitleH);
            title.rectTransform.anchoredPosition = Px(-0.17f, 0f);

            _clockText = HudKit.CreateText(bar.transform, "Clock", "--:--:--",
                ClockFontPx, SandboxBuilder.ColorCore, TextAnchor.MiddleRight); // 时钟青色
            _clockText.rectTransform.sizeDelta = Px(0.30f, TitleH);
            _clockText.rectTransform.anchoredPosition = Px(0.37f, 0f);
        }

        void BuildLegend(Transform parent)
        {
            Image panel = HudKit.CreatePanel(parent, "Legend", PanelBg);
            panel.rectTransform.sizeDelta = Px(LegendW, LegendH);
            panel.rectTransform.anchoredPosition = Px(LegendX, 0f);

            float rowHeight = LegendH / LegendTypes.Length;
            for (int i = 0; i < LegendTypes.Length; i++)
            {
                float y = LegendH * 0.5f - (i + 0.5f) * rowHeight;

                // 色块：颜色取 SandboxBuilder 节点配色（同一色源，不重复定义色值）
                Image swatch = HudKit.CreatePanel(panel.transform, "Swatch_" + LegendTypes[i],
                    NodeColor(LegendTypes[i]));
                swatch.rectTransform.sizeDelta = Px(0.024f, 0.024f);
                swatch.rectTransform.anchoredPosition = Px(-LegendW * 0.5f + 0.02f, y);

                Text name = HudKit.CreateText(panel.transform, "Name_" + LegendTypes[i],
                    LegendNames[i], LegendFontPx, TextMain, TextAnchor.MiddleLeft);
                name.rectTransform.sizeDelta = Px(0.16f, rowHeight);
                name.rectTransform.anchoredPosition = Px(-0.03f, y);

                Text count = HudKit.CreateText(panel.transform, "Count_" + LegendTypes[i],
                    "…", LegendFontPx, TextMain, TextAnchor.MiddleRight); // 数量待沙盘统计后回填
                count.rectTransform.sizeDelta = Px(0.07f, rowHeight);
                count.rectTransform.anchoredPosition = Px(LegendW * 0.5f - 0.045f, y);

                _legendCountTexts[i] = count;
            }
        }

        void BuildKpiCards(Transform parent)
        {
            // 竖排三张：中心距 = 卡高 + 间距，整组以 y=0 居中
            float pitch = KpiH + KpiGap;
            for (int i = 0; i < 3; i++)
            {
                float y = pitch - i * pitch; // +0.21 / 0 / -0.21

                Image card = HudKit.CreatePanel(parent, "Kpi_" + KpiLabels[i], PanelBg);
                card.rectTransform.sizeDelta = Px(KpiW, KpiH);
                card.rectTransform.anchoredPosition = Px(KpiX, y);

                Text label = HudKit.CreateText(card.transform, "Label", KpiLabels[i],
                    KpiLabelFontPx, TextSub, TextAnchor.MiddleCenter);
                label.rectTransform.sizeDelta = Px(KpiW - 0.04f, 0.05f);
                label.rectTransform.anchoredPosition = Px(0f, 0.045f);

                Text value = HudKit.CreateText(card.transform, "Value", FormatKpi(i, 0f),
                    KpiValueFontPx, KpiColors[i], TextAnchor.MiddleCenter); // 初始显示 0，随后滚动
                value.rectTransform.sizeDelta = Px(KpiW - 0.04f, 0.06f);
                value.rectTransform.anchoredPosition = Px(0f, -0.028f);

                _kpiValueTexts[i] = value;
            }
        }

        void BuildStatusBar(Transform parent)
        {
            Image bar = HudKit.CreatePanel(parent, "StatusBar", PanelBg);
            bar.rectTransform.sizeDelta = Px(StatusW, StatusH);
            bar.rectTransform.anchoredPosition = Px(0f, StatusY);

            Image dot = HudKit.CreatePanel(bar.transform, "Dot", SandboxBuilder.ColorSplitter); // 绿点
            dot.sprite = HudKit.GetDotSprite();
            dot.rectTransform.sizeDelta = Px(0.018f, 0.018f);
            dot.rectTransform.anchoredPosition = Px(-StatusW * 0.5f + 0.03f, 0f);

            _statusText = HudKit.CreateText(bar.transform, "Status", StatusPrefix + "--:--:--",
                StatusFontPx, TextMain, TextAnchor.MiddleLeft);
            _statusText.rectTransform.sizeDelta = Px(StatusW - 0.06f, StatusH);
            _statusText.rectTransform.anchoredPosition = Px(0.055f, 0f); // 文本左缘跟在圆点之后
        }

        // ── 图例统计（与 SandboxBuilder 实际构建对齐）────────────────

        // 节点创建时都挂 NodeInfo 且 SandboxBuilder 已写入 nodeType（M1.5 增量字段）；
        // 链路对象虽也有 NodeInfo，但 nodeType 为空，天然不会计入任何类型。
        void CollectStats()
        {
            SandboxBuilder sandbox = FindFirstObjectByType<SandboxBuilder>();
            if (sandbox == null) return;

            int[] counts = new int[LegendTypes.Length];
            NodeInfo[] infos = sandbox.GetComponentsInChildren<NodeInfo>();
            foreach (NodeInfo info in infos)
            {
                if (info == null || string.IsNullOrEmpty(info.nodeType)) continue;
                for (int i = 0; i < LegendTypes.Length; i++)
                {
                    if (info.nodeType == LegendTypes[i])
                    {
                        counts[i]++;
                        break;
                    }
                }
            }

            for (int i = 0; i < counts.Length; i++)
            {
                if (_legendCountTexts[i] != null)
                    _legendCountTexts[i].text = counts[i].ToString();
            }
            Debug.Log($"[SandboxHud] 图例统计完成：核心传输站 {counts[0]} / OLT {counts[1]} / " +
                      $"光交箱 {counts[2]} / 分光器 {counts[3]} / 接入终端 {counts[4]}。");
        }

        static Color NodeColor(string type)
        {
            switch (type)
            {
                case "core": return SandboxBuilder.ColorCore;
                case "olt": return SandboxBuilder.ColorOlt;
                case "crossbox": return SandboxBuilder.ColorCrossbox;
                case "splitter": return SandboxBuilder.ColorSplitter;
                case "ont": return SandboxBuilder.ColorOnt;
                default: return TextMain;
            }
        }

        // ── 每帧逻辑（轻量、无持续分配）──────────────────────────────

        void Update()
        {
            UpdateClock();   // 秒跳守卫：每秒最多生成 2 个字符串
            UpdateKpiRoll(); // 滚动窗口 2.5s，结束即停
        }

        void UpdateClock()
        {
            int second = System.DateTime.Now.Second;
            if (second == _lastSecond) return; // 帧间零开销
            _lastSecond = second;

            string now = System.DateTime.Now.ToString("HH:mm:ss"); // 时钟与状态条同源
            if (_clockText != null) _clockText.text = now;
            if (_statusText != null) _statusText.text = StatusPrefix + now;
        }

        void UpdateKpiRoll()
        {
            if (_rollDone) return;

            float t = (Time.time - _rollStartTime) / RollDurationSeconds;
            if (t < 0f) return; // 延迟期内保持 0（创建时已写入）
            if (t >= 1f)
            {
                t = 1f;
                _rollDone = true; // 只滚动一次
            }

            float eased = 1f - (1f - t) * (1f - t) * (1f - t); // easeOutCubic
            for (int i = 0; i < _kpiValueTexts.Length; i++)
            {
                if (_kpiValueTexts[i] != null)
                    _kpiValueTexts[i].text = FormatKpi(i, KpiTargets[i] * eased);
            }
        }

        static string FormatKpi(int index, float value)
        {
            switch (index)
            {
                case 0: return value.ToString("0.00", CultureInfo.InvariantCulture) + "%";        // 99.98%
                case 1: return ((long)value).ToString("N0", CultureInfo.InvariantCulture);        // 8,642
                default: return ((int)value).ToString(CultureInfo.InvariantCulture);             // 0
            }
        }

        // 米 → 画布像素
        static Vector2 Px(float xMeters, float yMeters)
        {
            return new Vector2(xMeters * HudKit.PixelsPerMeter, yMeters * HudKit.PixelsPerMeter);
        }
    }
}
