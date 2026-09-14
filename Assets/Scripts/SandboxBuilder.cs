using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace OpticalNetTwin
{
    // M1 沙盘构建器：Start 协程经 UnityWebRequest 读取 StreamingAssets/network.json
    // （Android 上 StreamingAssets 位于 APK 的 jar 包内，File.ReadAllText 读不到，
    //   只有 UnityWebRequest 能访问 jar:file:// URI），再程序化生成节点与链路。
    public class SandboxBuilder : MonoBehaviour
    {
        [Header("沙盘摆放（相对 FloorLevel 跟踪空间原点）")]
        public Vector3 sandboxCenter = new Vector3(0f, 0.72f, 1.1f); // 约桌面高度、身前 1 米
        public float boardWidth = 1.6f;   // 拓扑映射区域宽（世界 x，米）
        public float boardDepth = 1.0f;   // 拓扑映射区域深（世界 z，米）

        [Header("信息面板")]
        public Vector3 infoPanelOffset = new Vector3(0f, 0.7f, -0.25f); // 相对沙盘根的悬浮偏移

        [Header("着色器（可由场景生成器注入资产引用，避免 Shader.Find 在打包时被裁剪）")]
        public Shader nodeShaderOverride;
        public Shader linkShaderOverride;

        // 类型 → 配色（自发光观感：URP Unlit 本身不吃光照，再抬高基色让 Bloom 能拾取）
        // M1.5 增量：改为 public，供 HUD（图例色块 / KPI 强调色）直接引用同一色源，避免两处维护漂移。
        public static readonly Color ColorCore = new Color(0.00f, 1.00f, 1.00f);     // 青
        public static readonly Color ColorOlt = new Color(1.00f, 0.55f, 0.10f);      // 橙
        public static readonly Color ColorCrossbox = new Color(1.00f, 0.92f, 0.20f); // 黄
        public static readonly Color ColorSplitter = new Color(0.30f, 1.00f, 0.35f); // 绿
        public static readonly Color ColorOnt = new Color(0.95f, 0.95f, 0.95f);      // 白
        static readonly Color ColorUnknown = new Color(0.80f, 0.80f, 0.85f);
        public static readonly Color ColorLink = new Color(0.35f, 0.90f, 1.00f, 0.55f);

        // 兜底着色器链：首个 Shader.Find 命中的生效。打包前应把它们（或注入的字段）
        // 加入 Always Included Shaders，否则纯 Shader.Find 引用会在构建时被裁剪。
        static readonly string[] NodeShaderNames =
        {
            "Universal Render Pipeline/Unlit", "Unlit/Color", "Sprites/Default"
        };
        static readonly string[] LinkShaderNames =
        {
            "Sprites/Default", "Universal Render Pipeline/Particles/Unlit", "Particles/Alpha Blended"
        };

        // ── M1.5 增量：构建完成信号（SandboxHud 图例统计 / LinkFlowFx / NodePulse 的同步点）──
        // 沙盘经协程异步加载，外部组件在各自 Start 里还看不到节点与链路；
        // 这里广播一次"构建完成"事件并保留静态标志供晚启动组件查询，避免它们每帧轮询。
        // 沙盘在场景中唯一，静态成员安全。
        public static bool IsBuilt { get; private set; }
        public static event System.Action Built;

        readonly Dictionary<string, NodeData> _nodeById = new Dictionary<string, NodeData>();
        readonly Dictionary<string, Vector3> _localPosById = new Dictionary<string, Vector3>();
        readonly Dictionary<string, List<LinkData>> _linksByNode = new Dictionary<string, List<LinkData>>();
        readonly Dictionary<string, Material> _materialByType = new Dictionary<string, Material>();
        Material _linkMaterial;
        int _builtNodeCount;
        int _builtLinkCount;

        void Start()
        {
            // 场景按 FloorLevel 模式跟踪，跟踪空间原点即世界原点，直接摆世界坐标即可
            transform.position = sandboxCenter;
            IsBuilt = false; // M1.5 增量：每次进入 Play 重新构建前复位（兼容关闭域重载的工程设置）
            StartCoroutine(LoadAndBuild());
        }

        IEnumerator LoadAndBuild()
        {
            string url = Application.streamingAssetsPath + "/network.json";
            UnityWebRequest request = UnityWebRequest.Get(url);
            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                Debug.LogError($"[SandboxBuilder] 读取 {url} 失败：{request.error}（responseCode={request.responseCode}）。请确认 StreamingAssets/network.json 已存在。");
                yield break;
            }

            string json = request.downloadHandler.text;
            TopologyData topo;
            try
            {
                topo = JsonUtility.FromJson<TopologyData>(json);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[SandboxBuilder] network.json 不是合法 JSON，解析失败：{e.Message}");
                yield break;
            }

            if (topo == null || topo.nodes == null || topo.nodes.Length == 0)
            {
                Debug.LogError("[SandboxBuilder] network.json 解析结果为空或缺少 nodes 字段，沙盘无法构建。");
                yield break;
            }

            Build(topo);
        }

        void Build(TopologyData topo)
        {
            IndexNodes(topo);
            IndexLinks(topo.links);
            ComputeMapping(out float scale, out float centerX, out float centerZ);

            foreach (NodeData node in topo.nodes)
                CreateNode(node, scale, centerX, centerZ);

            if (topo.links != null)
                foreach (LinkData link in topo.links)
                    CreateLink(link);

            EnsureInfoPanel();

            // M1.5 增量：广播构建完成（SandboxHud 图例统计、LinkFlowFx、NodePulse 据此一次性初始化）
            IsBuilt = true;
            Built?.Invoke();

            Debug.Log($"[SandboxBuilder] 沙盘构建完成：{_builtNodeCount} 节点 / {_builtLinkCount} 链路，区域 {boardWidth}m x {boardDepth}m，中心 {sandboxCenter}。");
        }

        // ---- 索引 ----

        void IndexNodes(TopologyData topo)
        {
            foreach (NodeData node in topo.nodes)
            {
                if (node == null || string.IsNullOrEmpty(node.id))
                {
                    Debug.LogWarning("[SandboxBuilder] 发现缺少 id 的节点，已跳过。");
                    continue;
                }
                if (_nodeById.ContainsKey(node.id))
                {
                    Debug.LogWarning($"[SandboxBuilder] 节点 id 重复：{node.id}，后者覆盖前者。");
                }
                _nodeById[node.id] = node;
                _linksByNode[node.id] = new List<LinkData>();
            }
        }

        void IndexLinks(LinkData[] links)
        {
            if (links == null)
            {
                Debug.LogWarning("[SandboxBuilder] network.json 缺少 links 字段，只构建节点。");
                return;
            }
            foreach (LinkData link in links)
            {
                if (link == null || string.IsNullOrEmpty(link.id))
                {
                    Debug.LogWarning("[SandboxBuilder] 发现缺少 id 的链路，已跳过。");
                    continue;
                }
                if (!_nodeById.ContainsKey(link.from) || !_nodeById.ContainsKey(link.to))
                {
                    Debug.LogWarning($"[SandboxBuilder] 链路 {link.id} 引用了未知节点（from={link.from}, to={link.to}），已跳过。");
                    continue;
                }
                _linksByNode[link.from].Add(link);
                _linksByNode[link.to].Add(link);
            }
        }

        // 拓扑坐标 → 沙盘局部坐标：等比缩放保持纵横比，居中放进 boardWidth x boardDepth。
        // z 用恒等映射：数据 z 减小即世界 z 减小（朝向用户），即"地图 -z 朝向用户"。
        void ComputeMapping(out float scale, out float centerX, out float centerZ)
        {
            float minX = float.MaxValue, maxX = float.MinValue;
            float minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (NodeData node in _nodeById.Values)
            {
                minX = Mathf.Min(minX, node.x);
                maxX = Mathf.Max(maxX, node.x);
                minZ = Mathf.Min(minZ, node.z);
                maxZ = Mathf.Max(maxZ, node.z);
            }
            centerX = (minX + maxX) * 0.5f;
            centerZ = (minZ + maxZ) * 0.5f;
            float extentX = Mathf.Max(maxX - minX, 1e-4f);
            float extentZ = Mathf.Max(maxZ - minZ, 1e-4f);
            scale = Mathf.Min(boardWidth / extentX, boardDepth / extentZ);
        }

        // ---- 节点 ----

        void CreateNode(NodeData node, float scale, float centerX, float centerZ)
        {
            GetNodeStyle(node.type, out PrimitiveType shape, out float size, out Color color);
            Material mat = GetNodeMaterial(node.type, color);

            GameObject go = GameObject.CreatePrimitive(shape);
            go.name = $"Node_{node.id}_{node.name}";
            go.transform.SetParent(transform, false);

            Vector3 local = new Vector3((node.x - centerX) * scale, size * 0.5f, (node.z - centerZ) * scale);
            go.transform.localPosition = local;

            // Unity 原始体基准尺寸不同（方块 1m、球 1m、圆柱高 2m），分别校正到目标尺寸
            switch (shape)
            {
                case PrimitiveType.Cylinder:
                    go.transform.localScale = new Vector3(size, size * 0.5f, size);
                    break;
                default:
                    go.transform.localScale = Vector3.one * size;
                    break;
            }

            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer != null) renderer.sharedMaterial = mat;

            // 契约要求节点统一挂 SphereCollider；先移除原始体自带的 Box/Capsule
            Collider legacy = go.GetComponent<Collider>();
            if (legacy != null) Destroy(legacy);
            SphereCollider col = go.AddComponent<SphereCollider>();
            col.radius = 0.6f; // 本地单位（0.5 即贴边），略放大便于远距点选

            NodeInfo info = go.AddComponent<NodeInfo>();
            info.title = node.name;
            info.body = BuildNodeBody(node);
            info.nodeType = node.type; // M1.5 增量：记录类型，供 NodePulse（core 呼吸）与 SandboxHud（图例统计）识别节点

            _localPosById[node.id] = local;
            _builtNodeCount++;
        }

        void GetNodeStyle(string type, out PrimitiveType shape, out float size, out Color color)
        {
            // 不同类型用不同几何/尺寸/颜色，远看即可分辨层级
            switch (type)
            {
                case "core":     shape = PrimitiveType.Cylinder; size = 0.100f; color = ColorCore;     break;
                case "olt":      shape = PrimitiveType.Cube;     size = 0.090f; color = ColorOlt;      break;
                case "crossbox": shape = PrimitiveType.Cube;     size = 0.075f; color = ColorCrossbox; break;
                case "splitter": shape = PrimitiveType.Sphere;   size = 0.060f; color = ColorSplitter; break;
                case "ont":      shape = PrimitiveType.Sphere;   size = 0.045f; color = ColorOnt;      break;
                default:         shape = PrimitiveType.Sphere;   size = 0.050f; color = ColorUnknown;  break;
            }
        }

        Material GetNodeMaterial(string type, Color color)
        {
            if (_materialByType.TryGetValue(type, out Material cached) && cached != null)
                return cached;

            Shader shader = nodeShaderOverride != null ? nodeShaderOverride : FindShader(NodeShaderNames, "节点");
            Material mat = new Material(shader);
            // URP Unlit 没有独立 Emission 槽，直接用 >1 的 HDR 基色模拟自发光（有 Bloom 时会泛光）
            Color emissive = color * 1.5f;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", emissive);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", emissive);
            if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", emissive);
            _materialByType[type] = mat;
            return mat;
        }

        string BuildNodeBody(NodeData node)
        {
            var sb = new StringBuilder();
            sb.Append("类型：").AppendLine(TypeLabel(node.type));
            sb.Append("编号：").AppendLine(node.id);

            List<LinkData> links = _linksByNode.TryGetValue(node.id, out List<LinkData> list) ? list : null;
            int count = links != null ? links.Count : 0;
            sb.Append("连接链路：").Append(count).AppendLine(" 条");

            const int maxLines = 6; // 面板空间有限，超出的省略
            for (int i = 0; i < count; i++)
            {
                if (i >= maxLines)
                {
                    sb.AppendLine($"…… 其余 {count - maxLines} 条略");
                    break;
                }
                LinkData link = links[i];
                string otherId = link.from == node.id ? link.to : link.from;
                string otherName = _nodeById.TryGetValue(otherId, out NodeData other) && !string.IsNullOrEmpty(other.name)
                    ? other.name
                    : otherId;
                sb.AppendLine($"· {otherName}｜{link.lengthKm:0.#}km｜{link.lossDb:0.#}dB");
            }
            return sb.ToString().TrimEnd();
        }

        static string TypeLabel(string type)
        {
            switch (type)
            {
                case "core": return "核心传输站";
                case "olt": return "OLT 局端机房";
                case "crossbox": return "光缆交接箱";
                case "splitter": return "分光器";
                case "ont": return "ONT 用户终端";
                default: return $"未知类型({type})";
            }
        }

        // ---- 链路 ----

        void CreateLink(LinkData link)
        {
            if (!_localPosById.TryGetValue(link.from, out Vector3 pa) ||
                !_localPosById.TryGetValue(link.to, out Vector3 pb))
                return; // IndexLinks 已警告过

            Vector3 delta = pb - pa;
            float length = delta.magnitude;
            if (length < 0.01f)
            {
                Debug.LogWarning($"[SandboxBuilder] 链路 {link.id} 两端重合，未生成。");
                return;
            }

            // 容器同时承载碰撞体与 LineRenderer，hover 放大时两者一起变
            GameObject holder = new GameObject($"Link_{link.id}");
            holder.transform.SetParent(transform, false);
            holder.transform.localPosition = (pa + pb) * 0.5f;
            Vector3 dir = delta / length;
            // LookRotation 的参考向上向量不能与朝向共线（竖直光缆时退化为默认 up）
            Vector3 upRef = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? Vector3.right : Vector3.up;
            holder.transform.localRotation = Quaternion.LookRotation(dir, upRef);

            // 细长碰撞体让射线能选中光缆（尽力而为，失败不影响整体）
            try
            {
                BoxCollider col = holder.AddComponent<BoxCollider>();
                col.size = new Vector3(0.012f, 0.012f, length); // 比线宽略粗，远距更好指
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[SandboxBuilder] 链路 {link.id} 碰撞体创建失败（不影响显示）：{e.Message}");
            }

            NodeInfo info = holder.AddComponent<NodeInfo>();
            info.title = $"光缆 {link.id}";
            info.body = $"类型：{KindLabel(link.kind)}\n" +
                        $"长度：{link.lengthKm:0.#} km\n" +
                        $"损耗：{link.lossDb:0.#} dB\n" +
                        $"走向：{NodeName(link.from)} → {NodeName(link.to)}";

            GameObject lineGO = new GameObject("Line");
            lineGO.transform.SetParent(holder.transform, false);
            LineRenderer line = lineGO.AddComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.positionCount = 2;
            line.SetPosition(0, new Vector3(0f, 0f, -length * 0.5f));
            line.SetPosition(1, new Vector3(0f, 0f, length * 0.5f));
            line.startWidth = 0.004f;
            line.endWidth = 0.004f;
            line.startColor = ColorLink;
            line.endColor = ColorLink;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            if (_linkMaterial == null)
            {
                Shader shader = linkShaderOverride != null ? linkShaderOverride : FindShader(LinkShaderNames, "链路");
                _linkMaterial = new Material(shader);
            }
            line.sharedMaterial = _linkMaterial;

            _builtLinkCount++;
        }

        string NodeName(string id)
        {
            return _nodeById.TryGetValue(id, out NodeData node) && !string.IsNullOrEmpty(node.name) ? node.name : id;
        }

        static string KindLabel(string kind)
        {
            switch (kind)
            {
                case "trunk": return "主干光缆";
                case "branch": return "配线光缆";
                case "drop": return "皮线光缆";
                default: return string.IsNullOrEmpty(kind) ? "光缆" : $"光缆({kind})";
            }
        }

        // ---- 信息面板 ----

        void EnsureInfoPanel()
        {
            if (FindFirstObjectByType<InfoPanel>() != null) return;

            GameObject panelGO = new GameObject("InfoPanel");
            panelGO.AddComponent<InfoPanel>();
            Vector3 pos = transform.TransformPoint(infoPanelOffset);
            panelGO.transform.position = pos;
            // 面板竖直朝向用户站立位置（跟踪原点），Canvas 文字面朝 +z
            panelGO.transform.rotation = Quaternion.LookRotation(new Vector3(0f, pos.y, 0f) - pos);
        }

        // ---- 工具 ----

        static Shader FindShader(string[] names, string usage)
        {
            foreach (string name in names)
            {
                Shader shader = Shader.Find(name);
                if (shader != null) return shader;
            }
            Debug.LogWarning($"[SandboxBuilder] 兜底着色器链均未命中（{usage}），材质可能显示为洋红；" +
                             "请在场景生成器中注入 Shader 引用或加入 Always Included Shaders。");
            return Shader.Find("UI/Default"); // 最后兜底：一定随 ugui 进构建，纯色显示
        }
    }
}
