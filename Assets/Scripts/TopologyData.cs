using System;

namespace OpticalNetTwin
{
    // 三个类与 StreamingAssets/network.json 的字段一一对应。
    // JsonUtility 只序列化 public 字段（不认属性），且场景生成器也引用这些字段名，勿改名。

    [Serializable]
    public class NodeData
    {
        public string id;
        public string type;   // core / olt / crossbox / splitter / ont
        public string name;
        public float x;
        public float z;
    }

    [Serializable]
    public class LinkData
    {
        public string id;
        public string from;   // 起点 NodeData.id
        public string to;     // 终点 NodeData.id
        public string kind;   // trunk / branch / drop ...
        public float lengthKm;
        public float lossDb;
    }

    [Serializable]
    public class TopologyData
    {
        public NodeData[] nodes;
        public LinkData[] links;
    }
}
