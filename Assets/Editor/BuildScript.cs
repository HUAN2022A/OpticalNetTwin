// BuildScript.cs —— Android APK 构建脚本（IL2CPP / 仅 ARM64 / Vulkan→GLES3）。
//
// 用法（-executeMethod 不带 -quit，方法末尾自行 Exit）:
//   "C:\Program Files\Unity\Hub\Editor\6000.3.3f1\Editor\Unity.exe" ^
//     -batchmode -nographics ^
//     -projectPath "C:\software\quest3Software\OpticalNetTwin" ^
//     -executeMethod BuildScript.BuildAndroid ^
//     -logFile Library\BuildScript.log
//
// 前置条件: BatchSetupDriver.Drive 与 SceneGenerator.GenerateAndSave 均已成功
// （EditorBuildSettings 已有启用场景）。
//
// 退出码: 0 = BuildResult.Succeeded；1 = 失败（先 Debug.LogError 再退出）。
//
// 续跑说明: 从非 Android 平台切换平台会触发域重载，重载后 -executeMethod 不会重跑，
// 因此切换前写入 SessionState 续跑标记，由 [InitializeOnLoad] 静态构造函数在
// 批处理模式下自动继续构建（见下方静态构造函数）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpticalNetTwin.Editor
{
[InitializeOnLoad]
public static class BuildScript
{
    private const string LogPrefix = "[BuildScript] ";
    private const string OutputPath = "Builds/OpticalNetTwin.apk"; // 相对项目根
    // 包名按任务指定拼写（com.opticalnetlab.opticalnettwin），与产品名 OpticalNetTwin 保持任务原文。
    private const string AndroidPackageName = "com.opticalnetlab.opticalnettwin";
    private const string ProductName = "OpticalNetTwin";

    // SessionState 键：平台切换引发域重载后继续构建的标记（跨域重载保留）。
    private const string KeyPendingBuild = "BuildScript_PendingBuild";

    static BuildScript()
    {
        // 仅批处理模式参与续跑；交互式编辑器中不自动触发构建。
        // 批量模式标志用 Application.isBatchMode（Unity 6000.3 已核实，EditorApplication
        // 上没有 isBatchMode 成员）。
        if (!Application.isBatchMode)
            return;
        if (!SessionState.GetBool(KeyPendingBuild, false))
            return;
        SessionState.EraseBool(KeyPendingBuild);
        Debug.Log(LogPrefix + "检测到平台切换后的续跑标记 → 编辑器就绪后继续构建...");
        EditorApplication.delayCall += ContinueBuild;
    }

    // ── -executeMethod 入口 ─────────────────────────────────────────

    public static void BuildAndroid()
    {
        try
        {
            Run();
        }
        catch (BuildFailedException ex)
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
        Debug.Log(LogPrefix + "BuildAndroid() 进入: 当前平台=" + EditorUserBuildSettings.activeBuildTarget);

        // 1) 平台：确保处于 Android 构建体系。当前已在 Android（或 Meta Quest 目标，
        //    其本质同为 Android 构建）时不重复切换，避免无谓的域重载。
        string targetName = EditorUserBuildSettings.activeBuildTarget.ToString();
        bool onAndroidFamily =
            EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android ||
            targetName.IndexOf("Quest", StringComparison.OrdinalIgnoreCase) >= 0;

        if (!onAndroidFamily)
        {
            // 先写续跑标记再切平台 —— 域重载后由静态构造函数继续。
            SessionState.SetBool(KeyPendingBuild, true);
            Debug.Log(LogPrefix + "切换到 Android 平台（将触发域重载，之后自动继续构建）...");
            if (!EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android))
            {
                SessionState.EraseBool(KeyPendingBuild);
                throw new BuildFailedException("切换到 Android 平台失败（Android Build Support 未安装？）。");
            }
            return; // 域重载后从静态构造函数继续
        }

        Debug.Log(LogPrefix + "已处于 Android 构建体系（" + targetName + "），无需切换平台。");
        DoBuild();
    }

    // 域重载后的续跑入口（delayCall 回调）。
    private static void ContinueBuild()
    {
        try
        {
            DoBuild();
        }
        catch (BuildFailedException ex)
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

    private static void DoBuild()
    {
        // 2) PlayerSettings：IL2CPP + 仅 ARM64 + Vulkan→OpenGLES3 + 包名/产品名。
        PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64; // 仅 ARM64（Quest 3 硬性要求）
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[]
        {
            GraphicsDeviceType.Vulkan,   // 首选：Quest 3 上的推荐图形 API
            GraphicsDeviceType.OpenGLES3 // 兜底
        });
        PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, AndroidPackageName);
        PlayerSettings.productName = ProductName;
        Debug.Log(LogPrefix + "PlayerSettings 已配置: IL2CPP / 仅ARM64 / Vulkan→GLES3 / " +
                  AndroidPackageName + " / " + ProductName);

        // 3) 构建场景：SceneGenerator 应已设置唯一构建场景；为空则失败。
        var enabledScenes = new List<string>();
        foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
        {
            if (scene.enabled)
                enabledScenes.Add(scene.path);
        }
        if (enabledScenes.Count == 0)
        {
            throw new BuildFailedException(
                "EditorBuildSettings 中没有启用的构建场景。请先运行 SceneGenerator.GenerateAndSave。");
        }
        Debug.Log(LogPrefix + "构建场景: " + string.Join(", ", enabledScenes.ToArray()));

        // 4) 构建到 项目根/Builds/OpticalNetTwin.apk。
        BuildPlayerOptions options = new BuildPlayerOptions
        {
            scenes = enabledScenes.ToArray(),
            locationPathName = OutputPath,
            target = BuildTarget.Android,
            targetGroup = BuildTargetGroup.Android,
            options = BuildOptions.None
        };

        Debug.Log(LogPrefix + "开始构建（IL2CPP 首次构建耗时可能较长）...");
        BuildReport report = BuildPipeline.BuildPlayer(options);
        BuildSummary summary = report.summary;

        Debug.Log(LogPrefix +
            "构建结果=" + summary.result +
            " 输出=" + summary.outputPath +
            " 大小=" + (summary.totalSize / (1024.0 * 1024.0)).ToString("F1", CultureInfo.InvariantCulture) + "MB" +
            " 耗时=" + summary.totalTime.TotalMinutes.ToString("F1", CultureInfo.InvariantCulture) + "min" +
            " 错误=" + summary.totalErrors +
            " 警告=" + summary.totalWarnings);

        // 5) 结论与退出码。
        if (summary.result == BuildResult.Succeeded)
        {
            Debug.Log(LogPrefix + "BUILD SUCCEEDED → Exit(0)。APK: " + Path.GetFullPath(OutputPath));
            EditorApplication.Exit(0);
        }
        else
        {
            throw new BuildFailedException("BUILD FAILED（result=" + summary.result +
                ", errors=" + summary.totalErrors + "）→ Exit(1)。详见上方构建日志。");
        }
    }

    // 失败路径：以退出码 1 结束进程（通过异常中断后续执行流）。
    private class BuildFailedException : Exception
    {
        public BuildFailedException(string message) : base(message) { }
    }
}
}
