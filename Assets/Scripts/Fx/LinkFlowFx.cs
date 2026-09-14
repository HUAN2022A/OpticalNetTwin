using UnityEngine;
using UnityEngine.Rendering;

namespace OpticalNetTwin
{
    // M1.5 链路流光：把沙盘全部链路 LineRenderer 换上共享的"流动虚线"材质。
    //  · 贴图 64×4 程序化生成：白段/透明段各 16px 交替（一张贴图两个周期），Repeat 平铺；
    //  · 着色器优先 Shader.Find("Universal Render Pipeline/Unlit")（切透明表面、青色调）；
    //    运行时拿不到该 shader 时兜底为链路顶点色呼吸渐变（必须可用的退路）；
    //  · 所有链路共享一个材质实例；Update 仅滚动贴图 offset（≈0.25 圈/秒），零每帧分配。
    // 引用方式与 SandboxBuilder 对齐：链路 = 沙盘根之下 Link_* 容器里的 "Line" LineRenderer。
    // 沙盘经异步协程构建（Start 时还不存在），因此等待 SandboxBuilder.Built 事件后一次性收集。
    public class LinkFlowFx : MonoBehaviour
    {
        const float ScrollCyclesPerSecond = 0.25f; // 流速：0.25 圈/秒
        const string UrpUnlitShaderName = "Universal Render Pipeline/Unlit";
        const string BaseMapProp = "_BaseMap"; // URP 主纹理槽（旧版 URP 为 _MainTex，逐一兼容）
        const string MainTexProp = "_MainTex";

        // 每条链路平铺 2 个虚线周期，流动方向感更清晰（offset 滚动在 scale 之后生效，互不影响）
        static readonly Vector2 DashScale = new Vector2(2f, 1f);
        static readonly Color FlowTint = new Color(0.45f, 1.00f, 1.00f, 0.90f); // 青色调
        static readonly Color BreathBaseColor = new Color(0.35f, 0.90f, 1.00f, 0.55f); // = SandboxBuilder.ColorLink

        Material _flowMaterial;
        LineRenderer[] _lines;
        bool _breathingFallback; // shader 缺失兜底开关
        float _offset;

        void OnEnable()
        {
            SandboxBuilder.Built += OnSandboxBuilt;
            if (SandboxBuilder.IsBuilt) CollectLines(); // 组件晚于沙盘建成才启用时的兜底
        }

        void OnDisable()
        {
            SandboxBuilder.Built -= OnSandboxBuilt;
        }

        void OnSandboxBuilt()
        {
            CollectLines();
        }

        void CollectLines()
        {
            SandboxBuilder sandbox = FindFirstObjectByType<SandboxBuilder>();
            if (sandbox == null)
            {
                Debug.LogWarning("[LinkFlowFx] 未找到 SandboxBuilder，链路流光未启用。");
                return;
            }

            // 一次性收集（此后每帧零分配）。搜索范围限定沙盘子级，天然排除 RaySelector 的瞄准线；
            // 名称兜底过滤 "AimRay"，防止手工搭场景时把瞄准线误收进来。
            LineRenderer[] all = sandbox.GetComponentsInChildren<LineRenderer>();
            int count = 0;
            foreach (LineRenderer line in all)
            {
                if (line != null && line.gameObject.name != "AimRay") count++;
            }
            _lines = new LineRenderer[count];
            int index = 0;
            foreach (LineRenderer line in all)
            {
                if (line != null && line.gameObject.name != "AimRay")
                    _lines[index++] = line;
            }

            if (_lines.Length == 0)
            {
                Debug.Log("[LinkFlowFx] 沙盘暂无链路 LineRenderer，流光待命（network.json 无 links 或未生成）。");
                return;
            }

            _flowMaterial = BuildFlowMaterial();
            if (_flowMaterial != null)
            {
                _breathingFallback = false;
                foreach (LineRenderer line in _lines)
                    line.sharedMaterial = _flowMaterial; // 共享同一材质实例
                Debug.Log($"[LinkFlowFx] 已为 {_lines.Length} 条链路应用共享流光材质（{UrpUnlitShaderName}，0.25 圈/秒）。");
            }
            else
            {
                // 兜底：不换材质，改为每帧正弦呼吸链路顶点色
                _breathingFallback = true;
                Debug.LogWarning($"[LinkFlowFx] 运行时拿不到 {UrpUnlitShaderName}，退化为链路颜色呼吸渐变（{_lines.Length} 条）。");
            }
        }

        // 程序化 64×4 虚线贴图：白段/透明段各 16px 交替（Repeat 可平铺滚动）
        static Texture2D BuildDashTexture()
        {
            const int width = 64;
            const int height = 4;
            Texture2D tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            Color32 solid = new Color32(255, 255, 255, 255); // 白段（明暗交给材质色）
            Color32 clear = new Color32(0, 0, 0, 0);         // 透明段
            for (int x = 0; x < width; x++)
            {
                Color32 column = (x % 32) < 16 ? solid : clear;
                for (int y = 0; y < height; y++)
                    tex.SetPixel(x, y, column);
            }
            tex.wrapMode = TextureWrapMode.Repeat; // offset 滚动可无缝平铺
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply(false, false);
            return tex;
        }

        Material BuildFlowMaterial()
        {
            Shader shader = Shader.Find(UrpUnlitShaderName);
            if (shader == null) return null; // 调用方走呼吸兜底

            Material mat = new Material(shader);

            // URP/Unlit 切到透明表面（属性逐一 HasProperty 判断，兼容 URP 版本差异）
            if (mat.HasProperty("_Surface"))
            {
                mat.SetFloat("_Surface", 1f); // 1 = Transparent
                mat.SetOverrideTag("RenderType", "Transparent");
                if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }

            // 青色调（URP Unlit 无独立 Emission 槽，用基色表达）
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", FlowTint);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", FlowTint);

            Texture2D dash = BuildDashTexture();
            if (mat.HasProperty(BaseMapProp))
            {
                mat.SetTexture(BaseMapProp, dash);
                mat.SetTextureScale(BaseMapProp, DashScale);
            }
            else if (mat.HasProperty(MainTexProp))
            {
                mat.SetTexture(MainTexProp, dash);
                mat.SetTextureScale(MainTexProp, DashScale);
            }
            return mat;
        }

        void Update()
        {
            if (_lines == null || _lines.Length == 0) return;

            if (_breathingFallback)
            {
                // 兜底动效：正弦呼吸（周期 2s，与 NodePulse 同节奏），只写顶点色，零分配
                float wave = 0.5f + 0.5f * Mathf.Sin(Time.time * Mathf.PI); // 2π/π = 2s 周期
                Color c = BreathBaseColor;
                c.a = BreathBaseColor.a * (0.45f + 0.55f * wave);
                for (int i = 0; i < _lines.Length; i++)
                {
                    if (_lines[i] == null) continue;
                    _lines[i].startColor = c;
                    _lines[i].endColor = c;
                }
                return;
            }

            if (_flowMaterial == null) return;

            // 流光主路径：滚动贴图 offset（0.25 圈/秒），单材质单次写入
            _offset = (_offset + ScrollCyclesPerSecond * Time.deltaTime) % 1f;
            Vector2 offset = new Vector2(_offset, 0f);
            if (_flowMaterial.HasProperty(BaseMapProp))
                _flowMaterial.SetTextureOffset(BaseMapProp, offset);
            else if (_flowMaterial.HasProperty(MainTexProp))
                _flowMaterial.SetTextureOffset(MainTexProp, offset);
        }
    }
}
