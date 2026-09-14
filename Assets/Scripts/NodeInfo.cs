using UnityEngine;

namespace OpticalNetTwin
{
    // 挂在一切可被射线点选的物体上（节点、链路碰撞体），
    // RaySelector 命中后读取 title/body 送入 InfoPanel 显示。
    public class NodeInfo : MonoBehaviour
    {
        public string title;
        [TextArea(3, 10)] public string body;
        public string nodeType; // M1.5 增量：节点类型 core/olt/crossbox/splitter/ont，SandboxBuilder 创建节点时赋值（链路对象为空），供 NodePulse / SandboxHud 图例统计识别
    }
}
