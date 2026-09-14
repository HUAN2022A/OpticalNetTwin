// BatchSetupDriver.cs
// 无头（batchmode）推进 MetaQuestVRSetup 装配流程的驱动器。
//
// 用法（注意：不带 -quit，由本方法自行调用 EditorApplication.Exit 结束进程）:
//   "C:\Program Files\Unity\Hub\Editor\6000.3.3f1\Editor\Unity.exe" ^
//     -batchmode -nographics ^
//     -projectPath "C:\software\quest3Software\OpticalNetTwin" ^
//     -executeMethod BatchSetupDriver.Drive ^
//     -logFile Library\BatchSetupDriver.log
//
// 退出码:
//   0 = 装配处于完成态，或本轮轮询期间检测到 "[Meta Quest VR Setup] SETUP COMPLETE"
//   1 = 装配无法启动（RunSetup 反射调用失败 / 有限重试后状态机仍未推进）
//   2 = 超时（本进程运行超过 30 分钟仍未完成）
//
// 幂等性说明:
//   装配过程中平台切换 / 安装包会引发多次域重载甚至整个进程重启。
//   - 域重载后 [InitializeOnLoad] 静态构造函数重新执行，用 "-= 再 +=" 幂等重挂轮询；
//   - 进程重启后由外部调用方重新执行同一条 -executeMethod 命令，本驱动器依据
//     SessionState（跨域重载）/ EditorPrefs（跨进程）的持久化状态判断"完成 / 续跑 /
//     启动"，不会重复启动或破坏 MetaQuestVRSetup 自身的状态机。
//
// 对 MetaQuestVRSetup 的访问全部走反射（按 MetaQuestVRSetup.cs 1.1.0 源码核实的成员名）：
//   - RunSetup()        私有静态方法（MetaQuestVRSetup.cs:553）
//   - KEY_PHASE         私有常量（:66，SessionState 键）
//   - KEY_EP_PHASE      私有静态只读字段（:90-91，EditorPrefs 键，含 PROJECT_HASH）
//   - _autoRunMarkerPath / _deferredScriptPath 私有静态只读字段（:147、:60）
//   每个成员都带本地兜底值，官方脚本版本变更时驱动器不会直接崩掉。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace OpticalNetTwin.Editor
{
[InitializeOnLoad]
public static class BatchSetupDriver
{
    // ── 常量 ─────────────────────────────────────────────────────────

    // MetaQuestVRSetup 完成时打印的日志行前缀（由其生成的 deferred 脚本打印，
    // 见 MetaQuestVRSetup.cs:1713: "[Meta Quest VR Setup] SETUP COMPLETE — ..."）。
    private const string CompleteLogMarker = "[Meta Quest VR Setup] SETUP COMPLETE";

    private const double TimeoutSeconds = 30 * 60; // 超时上限：30 分钟
    private const double StartRetryIntervalSeconds = 5.0; // 启动重试间隔
    private const int MaxStartAttempts = 3;               // RunSetup 最多尝试启动次数
    private const string LogPrefix = "[BatchSetupDriver] ";

    // SessionState 键：跨域重载保留；进程重启自动清空（正好对应"新进程新预算"）。
    private const string KeyStartTicks = "BatchSetupDriver_StartTicks";      // 本进程起始时刻
    private const string KeySeenRunning = "BatchSetupDriver_SeenRunning";    // 已见证装配运行
    private const string KeyCompleteLogged = "BatchSetupDriver_CompleteLogged"; // 已捕获完成日志行

    // ── 运行时状态（域重载后重置，静态构造函数会重新挂接轮询）────────
    private static bool _completeLogged;         // logMessageReceived 已捕获完成行
    private static int _startAttempts;           // 已尝试启动 RunSetup 的次数
    private static double _nextStartAttemptTime; // 下次允许尝试启动的时刻
    private static double _nextCompleteCheckTime;// 完成态兜底判定的节流时刻（1 秒一次）
    private static bool _startFailureReported;   // "启动失败"错误日志只报一次

    // 反射结果缓存（键名 / 路径成员每次域重载解析一次即可）。
    private static readonly Dictionary<string, string> MemberStringCache = new Dictionary<string, string>();
    private static bool? _coreSdkInstalled;

    static BatchSetupDriver()
    {
        // 仅在批处理模式下挂轮询；交互式编辑器中不干扰正常开发。
        // 注意：Unity 6000.3 的批量模式标志是 Application.isBatchMode（已按本机
        // 6000.3.3f1 的 UnityEngine.CoreModule.xml 核实），EditorApplication 上没有该成员。
        if (!Application.isBatchMode)
            return;
        Hook();
    }

    // 幂等挂接："-= 再 +=" 保证同一事件不会重复挂接；域重载后事件字段被重置，
    // 由 [InitializeOnLoad] 静态构造函数重新调用本方法恢复轮询。
    private static void Hook()
    {
        EditorApplication.update -= Poll;
        EditorApplication.update += Poll;
        Application.logMessageReceived -= OnLogMessage;
        Application.logMessageReceived += OnLogMessage;
    }

    // ── -executeMethod 入口 ─────────────────────────────────────────

    public static void Drive()
    {
        Hook(); // 幂等：静态构造函数通常已挂过，这里防御性重挂

        // 记录本进程起始时刻（只在首次写入；域重载后保留，进程重启后重置）。
        if (string.IsNullOrEmpty(SessionState.GetString(KeyStartTicks, "")))
            SessionState.SetString(KeyStartTicks,
                EditorApplication.timeSinceStartup.ToString("R", CultureInfo.InvariantCulture));

        Debug.Log(LogPrefix + "Drive() 进入: batch=" + Application.isBatchMode +
                  ", 平台=" + EditorUserBuildSettings.activeBuildTarget +
                  ", 本进程已运行 " + EditorApplication.timeSinceStartup.ToString("F0", CultureInfo.InvariantCulture) + "s");

        // a) 完成态（核心 SDK 已装 + 无持久化阶段状态 + 无自动运行标记 + 无 deferred 脚本）
        //    → 直接 Exit(0)。这是装配完成后重复执行本命令的快速通道。
        if (IsSetupComplete())
        {
            Debug.Log(LogPrefix + "装配已处于完成态 → Exit(0)。");
            EditorApplication.Exit(0);
            return;
        }

        // 若存在持久化阶段状态 / marker / deferred 脚本，说明状态机自己在本进程内推进
        // （CheckForResume / CheckForAutoRun 会在 delayCall 里续跑），本驱动器只轮询。
        MarkSeenRunningIfEngaged();

        // b) 空闲态且自动运行标记丢失 → 反射调用 MetaQuestVRSetup.RunSetup() 启动装配
        //    （内部带 5 秒间隔的有限重试，见 TryStartSetupIfIdle 的注释）。
        TryStartSetupIfIdle();

        Debug.Log(LogPrefix + "开始轮询装配进度（超时上限 " + (TimeoutSeconds / 60) + " 分钟）...");
        // 注意：这里不退出 —— 返回后由编辑器主循环驱动 Poll()，检测完成日志 / 完成态 /
        // 超时并自行退出进程。
    }

    // ── 轮询 ─────────────────────────────────────────────────────────

    private static void Poll()
    {
        if (!Application.isBatchMode)
            return;

        // c) 检测到完成日志行 → Exit(0)。
        if (_completeLogged || SessionState.GetBool(KeyCompleteLogged, false))
        {
            Debug.Log(LogPrefix + "检测到 \"" + CompleteLogMarker + "\" → Exit(0)。");
            EditorApplication.Exit(0);
            return;
        }

        MarkSeenRunningIfEngaged();

        // 空闲且尚未成功启动过 → 有限重试启动（覆盖 Drive() 与状态机 delayCall 的
        // 执行顺序竞态，以及状态机自身清除陈旧状态后回到空闲的情形）。
        TryStartSetupIfIdle();

        // 完成态兜底：若完成日志行因域重载竞态被错过（COMPLETE 之后 deferred 脚本
        // 自删还会触发一次域重载），但装配四项完成条件全部满足且本进程确曾见证装配
        // 运行，同样按成功收尾。节流为每秒一次，避免每帧读文件。
        if (SessionState.GetBool(KeySeenRunning, false) &&
            EditorApplication.timeSinceStartup >= _nextCompleteCheckTime)
        {
            _nextCompleteCheckTime = EditorApplication.timeSinceStartup + 1.0;
            if (IsSetupComplete())
            {
                Debug.Log(LogPrefix + "装配进入完成态（兜底判定，未捕获到完成日志行）→ Exit(0)。");
                EditorApplication.Exit(0);
                return;
            }
        }

        // d) 超时保护：本进程运行超过 30 分钟仍不完成 → Exit(2)。
        if (TryGetElapsedSeconds(out double elapsed) && elapsed > TimeoutSeconds)
        {
            Debug.LogError(LogPrefix + "装配超时（" + (elapsed / 60).ToString("F1", CultureInfo.InvariantCulture) +
                " 分钟）→ Exit(2)。请查看 Library/MetaQuestSetup_Log.txt 与本次 -logFile 定位卡点。");
            EditorApplication.Exit(2);
        }
    }

    // Application.logMessageReceived 回调：捕获装配完成日志行。
    private static void OnLogMessage(string condition, string stackTrace, LogType type)
    {
        if (_completeLogged || condition == null)
            return;
        if (condition.Contains(CompleteLogMarker))
        {
            _completeLogged = true;
            // SessionState 兜底：COMPLETE 打印之后 deferred 脚本自删（AssetDatabase.
            // DeleteAsset）会再触发一次域重载，静态标志会丢，SessionState 能扛过去。
            SessionState.SetBool(KeyCompleteLogged, true);
        }
    }

    // ── 启动装配 ─────────────────────────────────────────────────────

    // 启动条件：装配空闲（SessionState 与 EditorPrefs 均无阶段状态）、无自动运行标记、
    // 无待执行的 deferred 配置脚本。后两者存在时绝不能代跑 —— RunSetup 会把"遗留的"
    // deferred 脚本当垃圾删除（MetaQuestVRSetup.cs:577-585），会破坏进行中的 XR 配置。
    private static void TryStartSetupIfIdle()
    {
        // 注意：marker 存在时也允许由驱动器代为启动 —— 批处理模式下官方脚本的
        // CheckForAutoRun 依赖 delayCall，可能不触发。只避开"deferred 脚本存在 /
        // 状态机非空闲"这两种真正危险的情形。
        if (FileExistsSafe(PathDeferred()) || !IsIdle())
            return;

        if (_startAttempts >= MaxStartAttempts)
        {
            if (!_startFailureReported)
            {
                _startFailureReported = true;
                Debug.LogError(LogPrefix + "启动重试 " + MaxStartAttempts + " 次后装配仍处于空闲态。" +
                    "常见原因：Android Build Support 未安装、Unity 版本不满足、Meta Quest 平台未启用，" +
                    "或 RunSetup 同步失败（见上方状态机日志）→ Exit(1)。");
                EditorApplication.Exit(1);
            }
            return;
        }

        if (EditorApplication.timeSinceStartup < _nextStartAttemptTime)
            return;
        _startAttempts++;
        _nextStartAttemptTime = EditorApplication.timeSinceStartup + StartRetryIntervalSeconds;

        // 消费自动运行标记（与 CheckForAutoRun 相同的语义），否则 IsSetupComplete()
        // 的"无 marker"条件永远差一项，完成态兜底判定会失效。
        try { if (FileExistsSafe(PathMarker())) File.Delete(PathMarker()); }
        catch { /* 删不掉不阻塞：官方脚本域重载后仍会自行消费 */ }

        Debug.Log(LogPrefix + "装配空闲 → 反射调用 MetaQuestVRSetup.RunSetup()（第 " +
            _startAttempts + "/" + MaxStartAttempts + " 次尝试）...");

        Type setupType = FindSetupType();
        if (setupType == null)
        {
            Debug.LogError(LogPrefix + "未找到 MetaQuestVRSetup 类型（Assets/Editor/MetaQuestVRSetup.cs 编译失败？）");
            return;
        }

        MethodInfo runSetup = setupType.GetMethod("RunSetup",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            null, Type.EmptyTypes, null);
        if (runSetup == null)
        {
            Debug.LogError(LogPrefix + "未找到 MetaQuestVRSetup.RunSetup() 私有静态方法（官方脚本版本变更？）");
            return;
        }

        try
        {
            runSetup.Invoke(null, null);
        }
        catch (Exception ex)
        {
            Exception inner = ex is TargetInvocationException tie && tie.InnerException != null
                ? tie.InnerException : ex;
            Debug.LogError(LogPrefix + "RunSetup() 抛出异常: " + inner.GetType().Name + ": " + inner.Message);
            return;
        }

        // 启动成功的标志：状态机写入了非空闲阶段（PHASE_RUNNING 会立刻被后续 SavePhase
        // 覆盖为切平台/装包阶段；若 RunSetup 同步失败，它会自行 ClearPhase 回到空闲）。
        if (!IsIdle())
        {
            SessionState.SetBool(KeySeenRunning, true);
            Debug.Log(LogPrefix + "RunSetup() 已启动，当前阶段=" + ReadSessionPhase() + "。");
        }
    }

    // 见证标记：阶段状态非零、marker 或 deferred 脚本任一存在即视为"装配确实在进行/进行过"。
    // 完成态兜底判定只有在见证过运行时才生效，避免"从未跑过装配的新项目"被误判为完成。
    private static void MarkSeenRunningIfEngaged()
    {
        if (SessionState.GetBool(KeySeenRunning, false))
            return;
        if (ReadSessionPhase() != 0 || FileExistsSafe(PathDeferred()) || FileExistsSafe(PathMarker()))
            SessionState.SetBool(KeySeenRunning, true);
    }

    // ── 装配状态读取（反射 + 本地兜底）───────────────────────────────

    // 完成态 = 核心 SDK 已装 且 无持久化阶段状态（SessionState + EditorPrefs）
    //          且 无自动运行标记 且 无待执行的 deferred 配置脚本。
    private static bool IsSetupComplete()
    {
        return CoreSdkInstalled() &&
               ReadSessionPhase() == 0 &&
               ReadEditorPrefsPhase() == 0 &&
               !FileExistsSafe(PathMarker()) &&
               !FileExistsSafe(PathDeferred());
    }

    private static bool IsIdle()
    {
        return ReadSessionPhase() == 0 && ReadEditorPrefsPhase() == 0;
    }

    private static int ReadSessionPhase()
    {
        // KEY_PHASE 常量（MetaQuestVRSetup.cs:66），兜底键名取自源码字面值。
        return SessionState.GetInt(SetupKey("KEY_PHASE", "MetaQuestVRSetup_Phase"), 0);
    }

    private static int ReadEditorPrefsPhase()
    {
        // KEY_EP_PHASE（MetaQuestVRSetup.cs:90-91）
        // = "MetaQuestVRSetup_" + PROJECT_HASH + "_EP_Phase"。
        // KEY_EP_PHASE 本身就是完整键，直接反射读；反射失败时用与 StablePathHash
        // 相同的算法（MetaQuestVRSetup.cs:80-89，djb2 变体）本地重算兜底。
        return EditorPrefs.GetInt(SetupKey("KEY_EP_PHASE",
            "MetaQuestVRSetup_" + ComputeProjectHashFallback() + "_EP_Phase"), 0);
    }

    private static bool CoreSdkInstalled()
    {
        // 与 MetaQuestVRSetup.IsCoreSDKInstalled()（:538-549）相同的判定：
        // manifest.json 中出现 com.meta.xr.sdk.core。每域只读一次。
        if (_coreSdkInstalled.HasValue)
            return _coreSdkInstalled.Value;
        bool installed = false;
        try
        {
            string manifest = Path.Combine(Application.dataPath, "..", "Packages", "manifest.json");
            installed = File.Exists(manifest) && File.ReadAllText(manifest).Contains("com.meta.xr.sdk.core");
        }
        catch { /* 读不到视作未安装 */ }
        _coreSdkInstalled = installed;
        return installed;
    }

    // ── 反射辅助 ─────────────────────────────────────────────────────

    private static Type FindSetupType()
    {
        // MetaQuestVRSetup 是全局命名空间类（MetaQuestVRSetup.cs:32），位于
        // Assembly-CSharp-Editor。先精确查找，再全程序集按短名扫描兜底。
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t;
            try { t = asm.GetType("MetaQuestVRSetup"); }
            catch { continue; }
            if (t != null)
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
                if (t != null && t.Name == "MetaQuestVRSetup")
                    return t;
            }
        }
        return null;
    }

    // 读取 MetaQuestVRSetup 的静态 string 成员（常量 / static readonly 字段），
    // 失败时返回调用方给的兜底值。每域缓存一次。
    private static string SetupKey(string memberName, string fallback)
    {
        if (MemberStringCache.TryGetValue(memberName, out string cached))
            return cached;

        string value = fallback;
        try
        {
            Type t = FindSetupType();
            if (t != null)
            {
                const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                FieldInfo field = t.GetField(memberName, Flags);
                if (field != null && field.GetValue(null) is string s && !string.IsNullOrEmpty(s))
                    value = s;
            }
        }
        catch { /* 反射失败 → 用兜底值 */ }

        MemberStringCache[memberName] = value;
        return value;
    }

    private static string PathMarker()
    {
        // _autoRunMarkerPath（MetaQuestVRSetup.cs:147-148）
        return SetupKey("_autoRunMarkerPath",
            Path.Combine(Application.dataPath, "..", "Library", "MetaQuestVRSetup_AutoRun.marker"));
    }

    private static string PathDeferred()
    {
        // _deferredScriptPath（MetaQuestVRSetup.cs:60-61）
        return SetupKey("_deferredScriptPath",
            Path.Combine(Application.dataPath, "Editor", "MetaQuestXRConfig_AutoRun.cs"));
    }

    // 与 MetaQuestVRSetup.StablePathHash 相同的确定性算法（:80-89），
    // 仅在无法反射读取 KEY_EP_PHASE 时兜底。
    private static string ComputeProjectHashFallback()
    {
        unchecked
        {
            int hash = 5381;
            string s = Application.dataPath;
            for (int i = 0; i < s.Length; i++)
                hash = hash * 33 + s[i];
            return (hash & 0x7FFFFFFF).ToString("X", CultureInfo.InvariantCulture);
        }
    }

    private static bool FileExistsSafe(string path)
    {
        try { return !string.IsNullOrEmpty(path) && File.Exists(path); }
        catch { return false; }
    }

    private static bool TryGetElapsedSeconds(out double elapsed)
    {
        elapsed = 0;
        string raw = SessionState.GetString(KeyStartTicks, "");
        if (string.IsNullOrEmpty(raw))
            return false;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double start))
            return false;
        elapsed = EditorApplication.timeSinceStartup - start;
        return true;
    }
}
}
