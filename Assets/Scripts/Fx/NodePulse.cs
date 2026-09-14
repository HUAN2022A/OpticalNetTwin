using System.Collections.Generic;
using UnityEngine;

namespace OpticalNetTwin
{
    // M1.5 核心节点呼吸：对 type=core 的节点做正弦 scale 脉动（1.0 → 1.15，周期 2s）。
    // 节点识别与 SandboxBuilder 对齐：创建节点时已向 NodeInfo.nodeType 写入类型（M1.5 最小增量字段），
    // 沙盘异步构建完成后（SandboxBuilder.Built 事件）一次性收集 core 节点及其基准 scale，
    // 之后每帧只写 4 个 transform 的 scale，零分配。
    // 注：RaySelector 的 hover 缩放同样直接操作节点 scale，两者在核心节点上会相互覆盖
    //（脉动每帧从基准值重算，不会累积误差；核心节点被指向时高亮变弱，属演示可接受取舍）。
    public class NodePulse : MonoBehaviour
    {
        const float PeriodSeconds = 2f;     // 脉动周期
        const float MaxAmplitude = 0.15f;   // 1.0 → 1.15

        readonly List<Transform> _cores = new List<Transform>(8);
        readonly List<Vector3> _baseScales = new List<Vector3>(8);

        void OnEnable()
        {
            SandboxBuilder.Built += OnSandboxBuilt;
            if (SandboxBuilder.IsBuilt) CollectCoreNodes(); // 组件晚于沙盘建成才启用时的兜底
        }

        void OnDisable()
        {
            SandboxBuilder.Built -= OnSandboxBuilt;
        }

        void OnSandboxBuilt()
        {
            CollectCoreNodes();
        }

        void CollectCoreNodes()
        {
            _cores.Clear();
            _baseScales.Clear();

            SandboxBuilder sandbox = FindFirstObjectByType<SandboxBuilder>();
            if (sandbox == null)
            {
                Debug.LogWarning("[NodePulse] 未找到 SandboxBuilder，核心节点呼吸未启用。");
                return;
            }

            NodeInfo[] infos = sandbox.GetComponentsInChildren<NodeInfo>();
            foreach (NodeInfo info in infos)
            {
                if (info == null || info.nodeType != "core") continue;
                _cores.Add(info.transform);
                _baseScales.Add(info.transform.localScale); // SandboxBuilder 已按类型设好的基准尺寸
            }

            if (_cores.Count == 0)
                Debug.Log("[NodePulse] 沙盘中没有 type=core 的节点，呼吸动效待命。");
            else
                Debug.Log($"[NodePulse] 已对 {_cores.Count} 个核心传输站启用呼吸脉动（1.0→1.15，周期 {PeriodSeconds}s）。");
        }

        void Update()
        {
            int count = _cores.Count;
            if (count == 0) return;

            // 0.5*(1-cos) 相位：t=0 时恰为最小值 1.0，1s 后到峰值 1.15，2s 回到 1.0（正弦族、连续）
            float wave = 0.5f * (1f - Mathf.Cos(Time.time / PeriodSeconds * (2f * Mathf.PI)));
            float factor = 1f + MaxAmplitude * wave;

            for (int i = 0; i < count; i++)
            {
                Transform core = _cores[i];
                if (core == null) continue; // 物件被销毁时跳过
                core.localScale = _baseScales[i] * factor;
            }
        }
    }
}
