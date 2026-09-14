// SceneGenerator.cs —— 装配完成后生成并保存演示场景。
//
// 用法（-executeMethod 不带 -quit，方法末尾自行 Exit）:
//   "C:\Program Files\Unity\Hub\Editor\6000.3.3f1\Editor\Unity.exe" ^
//     -batchmode -nographics ^
//     -projectPath "C:\software\quest3Software\OpticalNetTwin" ^
//     -executeMethod SceneGenerator.GenerateAndSave ^
//     -logFile Library\SceneGenerator.log
//
// 前置条件:
//   1. BatchSetupDriver.Drive 已成功（Meta XR Core SDK 已装、场景里已有 OVRCameraRig）
//   2. Assets/Scenes 下已有已保存的 .unity 场景
//   3. 运行时契约已编译（Assets/Scripts，命名空间 OpticalNetTwin:
//      SandboxBuilder / InfoPanel / RaySelector，由"运行时脚本工程师"并行开发）
//
// 退出码: 0 = 成功；1 = 失败（先 Debug.LogError 再退出）。
//
// 反射说明（重要）: OVRPassthroughLayer / OVRManager 来自 UPM 包 com.meta.xr.sdk.core，
// SandboxBuilder 等契约类型来自运行时程序集 —— 这些类型在"本编辑器程序集编译时"可能
// 尚不存在，编译期直接引用会让整个 Assembly-CSharp-Editor 编译失败（连带装配驱动器、
// 构建脚本一起失效）。因此一律按类型名/成员名反射访问，与 MetaQuestVRSetup 自己反射
// 访问 OVRProjectSetup 的做法一致（见 MetaQuestVRSetup.cs:1862-1885 的注释）。

using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace OpticalNetTwin.Editor
{
public static class SceneGenerator
{
    private const string LogPrefix = "[SceneGenerator] ";
    private const string ScenesFolderName = "Scenes";           // Assets/Scenes
    private const string PreferredSceneFile = "OpticalNetTwin.unity"; // 约定的场景文件名

    // Fail() 通过异常中断执行流（EditorApplication.Exit 只在帧末生效，
    // 直接调用后后续代码仍会执行，必须用异常短路）。
    private class SetupFailedException : Exception
    {
        public SetupFailedException(string message) : base(message) { }
    }

    // ── -executeMethod 入口 ─────────────────────────────────────────

    public static void GenerateAndSave()
    {
        try
        {
            Run();
        }
        catch (SetupFailedException ex)
        {
            Debug.LogError(LogPrefix + ex.Message);
            EditorApplication.Exit(1);
        }
        catch (Exception ex)
        {
            Debug.LogError(LogPrefix + "未处理异常: " + ex);
            EditorApplication.Exit(1);
        }
    }

    private static void Run()
    {
        // 1) 打开 Assets/Scenes 下的场景；blank 模板可能一个场景都没有，那就新建。
        string scenePath = FindScenePath();
        bool isNewScene = false;
        UnityEngine.SceneManagement.Scene scene;
        if (scenePath == null)
        {
            scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            scenePath = "Assets/Scenes/" + PreferredSceneFile;
            isNewScene = true;
            Debug.Log(LogPrefix + "Assets/Scenes 下没有场景（blank 模板），已新建空场景，稍后保存为 " + scenePath);
        }
        else
        {
            scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            Debug.Log(LogPrefix + "已打开场景: " + scenePath);
        }

        // 2) 确认 OVRCameraRig 在场景中；批处理装配时 SetupVRScene 把它加进了未保存的
        //    临时场景，进程退出即丢失 —— 所以这里缺就现场从 Core 包实例化补齐。
        GameObject rig = FindCameraRig();
        if (rig == null)
        {
            rig = InstantiateRigFromPackage();
            if (rig == null)
            {
                Fail("场景中没有 OVRCameraRig，且无法从 com.meta.xr.sdk.core 包实例化" +
                    "（包未安装或预制体路径变化）。");
            }
            Debug.Log(LogPrefix + "已从 Meta XR Core 包实例化 OVRCameraRig。");
        }
        Debug.Log(LogPrefix + "找到 OVRCameraRig: \"" + rig.name + "\"");

        // 预制体实例上通过反射改字段不会被预制体系统记录为 override，保存场景时会丢
        //（真机 mr_passthrough:0 的根因：isInsightPassthroughEnabled 没进场景文件）。
        // 彻底解包成普通场景物体，让所有字段完整序列化。
        if (PrefabUtility.IsPartOfPrefabInstance(rig))
        {
            PrefabUtility.UnpackPrefabInstance(rig, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            Debug.Log(LogPrefix + "OVRCameraRig 预制体实例已完全解包（保证反射写入的字段可序列化）。");
        }

        // 3) 给 OVRCameraRig 添加 OVRPassthroughLayer 并启用透视。
        SetupPassthrough(rig);

        // 3b) 构建期开关：不打开 OVRProjectConfig 的透视支持，Meta 构建管线不会向
        //     AndroidManifest 写透视特性，真机上透视会静默失效。
        EnableProjectPassthroughSupport();

        // 4) 创建三个运行时契约物体。
        CreateRuntimeObjects();

        // 5) 保存场景（新建场景先确保目录存在，再另存到约定路径）。
        if (isNewScene)
        {
            string dir = Path.Combine(Application.dataPath, ScenesFolderName);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            if (!EditorSceneManager.SaveScene(scene, scenePath))
                Fail("EditorSceneManager.SaveScene 失败: " + scenePath);
        }
        else if (!EditorSceneManager.SaveScene(scene))
        {
            Fail("EditorSceneManager.SaveScene 失败: " + scene.path);
        }
        Debug.Log(LogPrefix + "场景已保存: " + scenePath);

        // 6) 设为 EditorBuildSettings 唯一构建场景。
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(scene.path, true) };
        Debug.Log(LogPrefix + "已将 " + scene.path + " 设为唯一构建场景（EditorBuildSettings.scenes）。");

        Debug.Log(LogPrefix + "完成 → Exit(0)。");
        EditorApplication.Exit(0);
    }

    // ── 透视 ─────────────────────────────────────────────────────────

    private static void SetupPassthrough(GameObject rig)
    {
        Type layerType = FindComponentType("OVRPassthroughLayer");
        if (layerType == null)
        {
            Fail("未找到 OVRPassthroughLayer 类型 —— Meta XR Core SDK 尚未安装或未编译。" +
                "请先运行 BatchSetupDriver.Drive 完成装配，再运行本方法。");
        }

        Component layer = rig.GetComponent(layerType);
        if (layer == null)
        {
            layer = rig.AddComponent(layerType); // GameObject.AddComponent(Type) 公共 API
            Debug.Log(LogPrefix + "已为 OVRCameraRig 添加 OVRPassthroughLayer。");
        }
        else
        {
            Debug.Log(LogPrefix + "OVRCameraRig 已挂有 OVRPassthroughLayer，跳过添加。");
        }

        // 投影面类型：Reconstructed（系统重建深度）。已按本机 SDK 源码核实
        // （com.meta.xr.sdk.core@c0efcbf2ba70/Scripts/OVRPassthroughLayer.cs:52-69）：
        // projectionSurfaceType 是公共"字段"而非属性，枚举类型名 ProjectionSurfaceType。
        SetEnumMemberOrWarn(layer, layerType, "projectionSurfaceType", "ProjectionSurfaceType", "Reconstructed",
            "透视投影面类型");

        // 跟踪原点显式设为 FloorLevel：预制体默认已是 FloorLevel（OVRManager.cs:1818），
        // 这里再写一次防止 SDK 版本默认值变化导致沙盘高度漂移。
        Component manager = FindComponentByName(rig, "OVRManager");
        if (manager == null)
        {
            Debug.LogWarning(LogPrefix + "OVRCameraRig 上未找到 OVRManager，跳过透视开关与跟踪原点设置" +
                "（运行时透视可能不显示）。TODO: 核实 OVRCameraRig 预制体结构。");
            return;
        }
        try
        {
            PropertyInfo originProp = manager.GetType().GetProperty("trackingOriginType",
                BindingFlags.Public | BindingFlags.Instance);
            if (originProp != null && originProp.CanWrite && originProp.PropertyType.IsEnum)
            {
                originProp.SetValue(manager, Enum.Parse(originProp.PropertyType, "FloorLevel"));
                Debug.Log(LogPrefix + "跟踪原点已设为 FloorLevel。");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning(LogPrefix + "设置跟踪原点失败（沿用预制体默认值）: " + ex.Message);
        }

        // 已按本机 SDK 源码核实（OVRManager.cs:1215）：isInsightPassthroughEnabled 是公共"字段"。
        // 反射先查字段再查属性（更早版本曾是属性），两个成员名依次尝试。
        bool enabled = false;
        foreach (string memberName in new[] { "isInsightPassthroughEnabled", "isPassthroughEnabled" })
        {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            FieldInfo field = manager.GetType().GetField(memberName, Flags);
            if (field != null && field.FieldType == typeof(bool))
            {
                field.SetValue(manager, true);
                Debug.Log(LogPrefix + "已通过 OVRManager." + memberName + "（字段）启用透视。");
                enabled = true;
                break;
            }
            PropertyInfo prop = manager.GetType().GetProperty(memberName, Flags);
            if (prop != null && prop.CanWrite && prop.PropertyType == typeof(bool))
            {
                prop.SetValue(manager, true);
                Debug.Log(LogPrefix + "已通过 OVRManager." + memberName + "（属性）启用透视。");
                enabled = true;
                break;
            }
        }
        if (!enabled)
        {
            Debug.LogWarning(LogPrefix +
                "OVRManager 上未找到 isInsightPassthroughEnabled / isPassthroughEnabled 可写 bool 属性。" +
                "TODO: 核实当前 Core SDK 的透视启用 API 后更新 SceneGenerator.SetupPassthrough。");
        }

        // 透视是 Underlay 合成：眼缓冲必须清成"全透明纯色"，否则默认天空盒会把真实房间整个盖住
        //（首次真机截图正是这个现象）。Camera 是 Unity 自身 API，可直接引用。
        foreach (Camera cam in rig.GetComponentsInChildren<Camera>(true))
        {
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
            EditorUtility.SetDirty(cam);
        }
        EditorUtility.SetDirty(manager);
        EditorUtility.SetDirty(layer);
        Debug.Log(LogPrefix + "相机清屏已设为全透明纯色（透视 Underlay 需要）。");
    }

    // 构建期开关：OVRProjectConfig.insightPassthroughSupport = Required。
    // 已按本机 SDK 源码核实（Editor/OVRProjectConfig.cs:198/259/435）：均为属性 / 静态方法。
    private static void EnableProjectPassthroughSupport()
    {
        try
        {
            Type cfgType = FindAnyTypeByName("OVRProjectConfig");
            if (cfgType == null)
            {
                Debug.LogWarning(LogPrefix + "未找到 OVRProjectConfig 类型，跳过透视支持开关（构建产物可能无透视权限）。");
                return;
            }
            const BindingFlags StaticFlags = BindingFlags.Public | BindingFlags.Static;
            const BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.Instance;
            PropertyInfo cachedProp = cfgType.GetProperty("CachedProjectConfig", StaticFlags);
            object cfg = cachedProp != null ? cachedProp.GetValue(null) : null;
            PropertyInfo supportProp = cfgType.GetProperty("insightPassthroughSupport", InstanceFlags);
            MethodInfo commit = cfgType.GetMethod("CommitProjectConfig", StaticFlags);
            if (cfg == null || supportProp == null || !supportProp.CanWrite || commit == null)
            {
                Debug.LogWarning(LogPrefix + "OVRProjectConfig 成员缺失（CachedProjectConfig / " +
                    "insightPassthroughSupport / CommitProjectConfig），跳过透视支持开关。");
                return;
            }
            supportProp.SetValue(cfg, Enum.Parse(supportProp.PropertyType, "Required"));
            commit.Invoke(null, new object[] { cfg });
            Debug.Log(LogPrefix + "OVRProjectConfig.insightPassthroughSupport 已设为 Required 并提交。");
        }
        catch (Exception ex)
        {
            Debug.LogWarning(LogPrefix + "设置 OVRProjectConfig 透视支持失败: " + ex.Message);
        }
    }

    // 不限定 Component 子类的类型查找（OVRProjectConfig 是 ScriptableObject）。
    private static Type FindAnyTypeByName(string shortName)
    {
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types; }
            catch { continue; }
            if (types == null)
                continue;
            foreach (Type t in types)
            {
                if (t != null && t.Name == shortName)
                    return t;
            }
        }
        return null;
    }

    // 通过反射设置枚举成员（字段或属性均可，支持嵌套枚举类型），失败仅警告不中断 ——
    // 透视参数属于 SDK 版本敏感项，不应让整个场景生成失败。
    private static void SetEnumMemberOrWarn(Component target, Type declaringType,
        string memberName, string nestedEnumTypeName, string enumValueName, string label)
    {
        try
        {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            FieldInfo field = declaringType.GetField(memberName, Flags);
            PropertyInfo prop = field == null ? declaringType.GetProperty(memberName, Flags) : null;
            Type memberType = field != null ? field.FieldType : (prop != null && prop.CanWrite ? prop.PropertyType : null);
            if (memberType == null)
            {
                Debug.LogWarning(LogPrefix + "未找到可写成员 " + declaringType.Name + "." + memberName +
                    "（" + label + "）。TODO: 核实 SDK 实际 API。");
                return;
            }

            Type enumType = memberType.IsEnum
                ? memberType
                : (nestedEnumTypeName != null ? declaringType.GetNestedType(nestedEnumTypeName) : null);
            if (enumType == null || !enumType.IsEnum)
            {
                Debug.LogWarning(LogPrefix + "成员 " + declaringType.Name + "." + memberName +
                    " 的枚举类型无法解析（嵌套类型 " + nestedEnumTypeName + " 未找到）。TODO: 核实 SDK 实际 API。");
                return;
            }

            object value = Enum.Parse(enumType, enumValueName);
            if (field != null)
                field.SetValue(target, value);
            else
                prop.SetValue(target, value);
            Debug.Log(LogPrefix + "已设置 " + declaringType.Name + "." + memberName + " = " + enumValueName + "。");
        }
        catch (Exception ex)
        {
            Debug.LogWarning(LogPrefix + "设置 " + memberName + " 失败: " + ex.Message + " TODO: 核实 SDK 实际 API。");
        }
    }

    // ── 运行时契约物体 ───────────────────────────────────────────────

    private static void CreateRuntimeObjects()
    {
        // 幂等：重跑场景生成时先清掉上一次创建的三个物体，避免重复挂载。
        // M1.5 增量：HudRoot（HUD 六件套 + 链路流光 + 核心节点脉动的宿主）同样纳入幂等清理。
        foreach (string name in new[] { "SandboxRoot", "InfoPanelRoot", "RaySelectorObject", "HudRoot" })
        {
            GameObject old = GameObject.Find(name);
            if (old != null)
            {
                UnityEngine.Object.DestroyImmediate(old);
                Debug.Log(LogPrefix + "已移除旧物体 " + name + "（重跑幂等）。");
            }
        }

        Type sandboxType = FindContractType("SandboxBuilder");
        Type panelType = FindContractType("InfoPanel");
        Type selectorType = FindContractType("RaySelector");

        if (sandboxType == null || panelType == null || selectorType == null)
        {
            string missing = (sandboxType == null ? "SandboxBuilder " : "") +
                             (panelType == null ? "InfoPanel " : "") +
                             (selectorType == null ? "RaySelector" : "");
            Fail("运行时契约类型缺失（命名空间 OpticalNetTwin）: " + missing +
                "。请确认 Assets/Scripts 下由运行时脚本工程师提供的契约已写入并编译通过。");
        }

        NewObjectWithComponent("SandboxRoot", sandboxType);
        Component panel = NewObjectWithComponent("InfoPanelRoot", panelType);
        Component selector = NewObjectWithComponent("RaySelectorObject", selectorType);

        // RaySelector 若有 InfoPanel 引用字段/属性则注入（按类型匹配；契约允许没有该字段，
        // 找不到只警告不失败）。
        if (!InjectInfoPanelReference(selector, panel, panelType))
        {
            Debug.LogWarning(LogPrefix + "RaySelector 上未发现 InfoPanel 类型的可写引用字段/属性，跳过注入。");
        }

        // M1.5 增量（视觉丰富）：末尾创建 HudRoot，不触碰上方既有透视/契约物体逻辑。
        CreateHudRoot();
    }

    // M1.5 增量：创建 HudRoot —— 挂 SandboxHud（HUD 六件套），同物挂 LinkFlowFx / NodePulse
    //（运行时 SandboxHud 会自行把该物体挂到沙盘根坐标系内）。
    // 与上方三个核心契约不同，M1.5 组件缺失时降级为警告跳过，不阻塞 M1 主流程的场景生成。
    private static void CreateHudRoot()
    {
        Type hudType = FindContractType("SandboxHud");
        Type flowType = FindContractType("LinkFlowFx");
        Type pulseType = FindContractType("NodePulse");

        if (hudType == null)
        {
            Debug.LogWarning(LogPrefix + "未找到 OpticalNetTwin.SandboxHud，跳过 HudRoot 创建（HUD 六件套不可用）。");
            return;
        }

        GameObject hudRoot = new GameObject("HudRoot");
        hudRoot.AddComponent(hudType);
        if (flowType != null)
            hudRoot.AddComponent(flowType);
        else
            Debug.LogWarning(LogPrefix + "未找到 OpticalNetTwin.LinkFlowFx，链路流光不会启用。");
        if (pulseType != null)
            hudRoot.AddComponent(pulseType);
        else
            Debug.LogWarning(LogPrefix + "未找到 OpticalNetTwin.NodePulse，核心节点呼吸不会启用。");

        Debug.Log(LogPrefix + "已创建 HudRoot（挂载 SandboxHud" +
                  (flowType != null ? " / LinkFlowFx" : "") +
                  (pulseType != null ? " / NodePulse" : "") + "）。");
    }

    private static Component NewObjectWithComponent(string objectName, Type componentType)
    {
        GameObject go = new GameObject(objectName);
        Component component = go.AddComponent(componentType);
        Debug.Log(LogPrefix + "已创建 " + objectName + "（挂载 " + componentType.FullName + "）。");
        return component;
    }

    // 按类型把 InfoPanel 实例注入 RaySelector 的引用字段/属性。
    // 只按"字段类型可接受 InfoPanel 实例"匹配（字段类型 == InfoPanel 或其基类/接口），
    // 不按字段名猜测，避免把不兼容类型的同名字段写坏。
    private static bool InjectInfoPanelReference(Component selector, Component panel, Type panelType)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        foreach (FieldInfo field in selector.GetType().GetFields(Flags))
        {
            if (field.IsStatic || field.IsInitOnly)
                continue;
            if (panel.GetType().IsAssignableFrom(field.FieldType) && field.FieldType != typeof(object))
            {
                field.SetValue(selector, panel);
                Debug.Log(LogPrefix + "已注入 RaySelector." + field.Name + " ← InfoPanel 实例。");
                return true;
            }
        }

        foreach (PropertyInfo prop in selector.GetType().GetProperties(Flags))
        {
            if (!prop.CanWrite || prop.GetIndexParameters().Length > 0)
                continue;
            if (panel.GetType().IsAssignableFrom(prop.PropertyType))
            {
                prop.SetValue(selector, panel);
                Debug.Log(LogPrefix + "已注入 RaySelector." + prop.Name + " ← InfoPanel 实例（属性）。");
                return true;
            }
        }
        return false;
    }

    // ── 场景与类型查找 ───────────────────────────────────────────────

    // 在 Assets/Scenes 下找场景：优先 OpticalNetTwin.unity，否则取排序后的第一个。
    private static string FindScenePath()
    {
        string dir = Path.Combine(Application.dataPath, ScenesFolderName); // <项目>/Assets/Scenes
        if (!Directory.Exists(dir))
            return null;

        string dataPath = Application.dataPath.Replace('\\', '/');
        string preferred = null;
        string first = null;

        foreach (string file in Directory.GetFiles(dir, "*.unity"))
        {
            string assetPath = "Assets" + file.Replace('\\', '/').Substring(dataPath.Length);
            if (first == null || string.Compare(assetPath, first, StringComparison.OrdinalIgnoreCase) < 0)
                first = assetPath;
            if (Path.GetFileName(file) == PreferredSceneFile)
                preferred = assetPath;
        }

        if (preferred != null)
            return preferred;
        return first; // 没有约定文件名时退回排序第一个；找不到返回 null
    }

    private static GameObject FindCameraRig()
    {
        // 优先按组件类型名找（对改名/嵌套稳健），其次按物体名兜底。
        GameObject[] all = UnityEngine.Object.FindObjectsByType<GameObject>(
            FindObjectsInactive.Include, FindObjectsSortMode.None);

        foreach (GameObject go in all)
        {
            foreach (Component comp in go.GetComponents<Component>())
            {
                if (comp != null && comp.GetType().Name == "OVRCameraRig")
                    return go;
            }
        }
        foreach (GameObject go in all)
        {
            if (go.name == "OVRCameraRig")
                return go;
        }
        return null;
    }

    // 从已安装的 Meta XR Core 包实例化 OVRCameraRig（UPM 包路径优先，Assets/Oculus 兜底）。
    private static GameObject InstantiateRigFromPackage()
    {
        string[] candidates =
        {
            "Packages/com.meta.xr.sdk.core/Prefabs/OVRCameraRig.prefab",
            "Assets/Oculus/VR/Prefabs/OVRCameraRig.prefab",
        };
        foreach (string path in candidates)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
                continue;
            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            if (go != null)
                return go;
        }
        return null;
    }

    private static Component FindComponentByName(GameObject root, string componentTypeName)
    {
        foreach (Component comp in root.GetComponents<Component>())
        {
            if (comp != null && comp.GetType().Name == componentTypeName)
                return comp;
        }
        // 兜底查子物体（含未激活）。
        foreach (Component comp in root.GetComponentsInChildren<Component>(true))
        {
            if (comp != null && comp.GetType().Name == componentTypeName)
                return comp;
        }
        return null;
    }

    // 运行时契约类型：命名空间 OpticalNetTwin 下的 Component 子类。
    private static Type FindContractType(string shortName)
    {
        return FindTypeByNames("OpticalNetTwin", shortName);
    }

    // 全局命名空间的 SDK 组件类型（如 OVRPassthroughLayer）。
    private static Type FindComponentType(string shortName)
    {
        return FindTypeByNames(null, shortName);
    }

    // 在所有已加载程序集中查找类型：先按完整名精确匹配，再按短名（+可选命名空间）扫描。
    // 只接受 Component 子类，保证可用于 GameObject.AddComponent(Type)。
    private static Type FindTypeByNames(string ns, string shortName)
    {
        string fullName = string.IsNullOrEmpty(ns) ? shortName : ns + "." + shortName;

        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t;
            try { t = asm.GetType(fullName); }
            catch { continue; }
            if (t != null && typeof(Component).IsAssignableFrom(t))
                return t;
        }

        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types; }
            catch { continue; }
            if (types == null)
                continue;
            foreach (Type t in types)
            {
                if (t == null || !typeof(Component).IsAssignableFrom(t))
                    continue;
                if (t.Name != shortName)
                    continue;
                if (!string.IsNullOrEmpty(ns) && t.Namespace != ns)
                    continue;
                return t;
            }
        }
        return null;
    }

    // 失败路径：LogError 后以退出码 1 结束进程（通过异常中断后续执行流）。
    private static void Fail(string message)
    {
        throw new SetupFailedException(message);
    }
}
}
