using UnityEngine;

namespace OpticalNetTwin
{
    // M1 射线点选：每帧从右手锚点发射物理射线，hover 高亮 + 扳机/A 键触发选中，
    // 命中 NodeInfo 则把信息送进 InfoPanel，未命中任何目标则常驻提示。
    public class RaySelector : MonoBehaviour
    {
        [Header("射线来源（留空则自动查找 OVRCameraRig.rightHandAnchor）")]
        public Transform rightHandAnchor;

        [Header("信息面板（留空则自动查找场景中的 InfoPanel）")]
        public InfoPanel infoPanel;

        [Header("射线参数")]
        public float maxRayDistance = 8f;
        public float rayWidth = 0.004f;
        public Color rayColorIdle = new Color(1f, 1f, 1f, 0.35f);
        public Color rayColorHover = new Color(0.2f, 1f, 1f, 0.85f);
        public Color rayColorPress = new Color(1f, 0.9f, 0.2f, 0.9f);

        [Header("Hover 提示")]
        public float hoverScale = 1.18f;

        // 与 SandboxBuilder 的链路着色器保持同源兜底链（Sprites/Default 支持顶点色半透明）
        static readonly string[] RayShaderNames =
        {
            "Sprites/Default", "Universal Render Pipeline/Particles/Unlit", "Particles/Alpha Blended"
        };

        LineRenderer _ray;
        GameObject _hoverGO;
        Vector3 _hoverOriginalScale;
        NodeInfo _currentHit;      // 本帧射线命中的可点选对象
        bool _prevTriggerPressed;
        float _nextProbeTime;      // 场景装配晚于本组件 Start 时，延迟重试查找

        void Awake()
        {
            GameObject go = new GameObject("AimRay");
            go.transform.SetParent(transform, false);
            _ray = go.AddComponent<LineRenderer>();
            _ray.useWorldSpace = true;
            _ray.positionCount = 2;
            _ray.startWidth = rayWidth;
            _ray.endWidth = rayWidth;
            _ray.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            Shader shader = Shader.Find(RayShaderNames[0]);
            if (shader == null)
                foreach (string name in RayShaderNames)
                {
                    shader = Shader.Find(name);
                    if (shader != null) break;
                }
            if (shader != null)
                _ray.material = new Material(shader);
            else
                Debug.LogWarning("[RaySelector] 未找到射线指示线着色器，指示线可能显示为洋红。");
        }

        void Start()
        {
            TryResolveAnchor();
            if (infoPanel == null) infoPanel = FindFirstObjectByType<InfoPanel>();
        }

        void Update()
        {
            // Meta SDK 由装配脚本晚于本脚本安装是常态，找不到就周期性重试
            if (rightHandAnchor == null && Time.time >= _nextProbeTime)
            {
                TryResolveAnchor();
                if (infoPanel == null) infoPanel = FindFirstObjectByType<InfoPanel>();
                _nextProbeTime = Time.time + 1f;
            }

            if (rightHandAnchor != null)
                UpdateAim();

            HandleInput();
        }

        void TryResolveAnchor()
        {
            OVRCameraRig rig = FindFirstObjectByType<OVRCameraRig>();
            if (rig != null && rig.rightHandAnchor != null)
                rightHandAnchor = rig.rightHandAnchor;
            else
                Debug.LogWarning("[RaySelector] 尚未找到 OVRCameraRig / rightHandAnchor，射线暂不可用。");
        }

        void UpdateAim()
        {
            Vector3 origin = rightHandAnchor.position;
            Vector3 direction = rightHandAnchor.forward;

            NodeInfo hitInfo = null;
            Vector3 endPoint = origin + direction * maxRayDistance;

            if (Physics.Raycast(origin, direction, out RaycastHit hit, maxRayDistance, Physics.DefaultRaycastLayers))
            {
                NodeInfo info = hit.collider.GetComponentInParent<NodeInfo>();
                if (info != null)
                {
                    hitInfo = info;
                    endPoint = hit.point;
                }
                // 射到无 NodeInfo 的物体（如地面）视同未命中，继续显示提示
            }

            _currentHit = hitInfo;
            _ray.SetPosition(0, origin + direction * 0.02f);
            _ray.SetPosition(1, endPoint);

            SetHover(hitInfo != null ? hitInfo.gameObject : null);

            // 兜底原则：指空时面板常驻提示（ShowHint 内部有去重，不会每帧重刷）
            if (hitInfo == null && infoPanel != null)
                infoPanel.ShowHint();
        }

        void SetHover(GameObject target)
        {
            if (target == _hoverGO) return;

            if (_hoverGO != null)
                _hoverGO.transform.localScale = _hoverOriginalScale;

            _hoverGO = target;
            if (_hoverGO != null)
            {
                _hoverOriginalScale = _hoverGO.transform.localScale;
                _hoverGO.transform.localScale = _hoverOriginalScale * hoverScale;
            }
        }

        void HandleInput()
        {
            bool triggerPressed = OVRInput.Get(OVRInput.Axis1D.PrimaryIndexTrigger) > 0.5f;
            bool selectPressed = OVRInput.GetDown(OVRInput.Button.One) ||
                                 (triggerPressed && !_prevTriggerPressed); // 扳机上升沿

            if (_ray != null)
            {
                Color c = triggerPressed ? rayColorPress
                    : _currentHit != null ? rayColorHover
                    : rayColorIdle;
                _ray.startColor = c;
                _ray.endColor = c;
            }

            if (selectPressed)
                Select();

            _prevTriggerPressed = triggerPressed;
        }

        void Select()
        {
            if (infoPanel == null) return;
            if (_currentHit != null)
                infoPanel.Show(_currentHit.title, _currentHit.body);
            else
                infoPanel.ShowHint();
        }
    }
}
