# OpticalNetTwin —— Quest 3 光网络 MR 数字孪生沙盘

> 全息沙盘 M1 · Unity 6000.3.3f1 · Meta Quest 3（透视 MR）· 包名 `com.opticalnetlab.opticalnettwin`

## 项目简介

面向管理层/客户的**光网络 MR 数字孪生可视化演示**（5~8 分钟单人讲解，可重复、可投屏）。
在 Quest 3 真实桌面上呈现"全息沙盘"：透视背景下，虚拟光网络拓扑锚定桌面，包含
骨干 OTN 环（4 核心站）、OLT 机房（2 局）、光缆交接箱（4）、一级分光器（8）、
ONT（32），合计 **50 节点、54 链路**（见 `Assets/StreamingAssets/network.json`，
节点字段 `id/type/name/x/z`，链路字段 `id/from/to/kind/lengthKm/lossDb`）。
运行时经 `UnityWebRequest` 读取该 JSON（`SandboxBuilder.cs`，Android 上
StreamingAssets 位于 APK 内，不能用 `File.ReadAllText`）。

演示剧本走"单一故障闭环"六幕：全网总览 → 光路探察 → 故障爆发 → 影响定位 →
保护倒换 → 恢复总结。需求基线见 `docs/需求与实施方案.md`。

技术要点：IL2CPP + ARM64 + Vulkan，Meta XR Core SDK（`com.meta.xr.sdk.core` 205.0.0，
`Packages/manifest.json`），`OVRCameraRig` + `OVRPassthroughLayer` 透视，
射线点选节点弹出信息浮窗（`RaySelector` / `InfoPanel` / `NodeInfo`）。
当前状态：M1 沙盘已构建出 `Builds/OpticalNetTwin.apk` 并通过验收截图验证。

## 目录结构

```
OpticalNetTwin/
├── Assets/
│   ├── Editor/                          # 编辑器扩展（Assembly-CSharp-Editor）
│   │   ├── MetaQuestVRSetup.cs          # Meta 官方装配状态机（装包/切平台/配XR/加OVRCameraRig）
│   │   ├── MetaQuestXRConfig_AutoRun.cs # XR 工程设置自动补齐
│   │   ├── BatchSetupDriver.cs          # 无头装配驱动器（-executeMethod BatchSetupDriver.Drive）
│   │   ├── SceneGenerator.cs            # 场景装配器（-executeMethod SceneGenerator.GenerateAndSave）
│   │   └── BuildScript.cs               # APK 构建（-executeMethod BuildScript.BuildAndroid）
│   ├── Scripts/                         # 运行时（命名空间 OpticalNetTwin）
│   │   ├── SandboxBuilder.cs            # M1 沙盘构建器：读 network.json → 生成节点/链路
│   │   ├── TopologyData.cs              # 拓扑数据契约（与 network.json 字段一一对应）
│   │   ├── RaySelector.cs               # 控制器射线点选
│   │   ├── InfoPanel.cs                 # 节点信息浮窗
│   │   └── NodeInfo.cs                  # 节点可点选信息载体
│   ├── Scenes/
│   │   └── OpticalNetTwin.unity         # 演示场景（已由 SceneGenerator 装配生成）
│   ├── StreamingAssets/
│   │   └── network.json                 # 拓扑数据：50 节点 / 54 链路
│   ├── Oculus/OculusProjectConfig.asset # Oculus 工程配置（装配流程生成）
│   ├── Plugins/Android/AndroidManifest.xml
│   ├── Resources/                       # OVR/平台设置资产（装配流程生成）
│   └── XR/                              # XR 设置（装配流程自动生成）
├── Builds/
│   └── OpticalNetTwin.apk               # 构建产物（~49 MB，BuildScript.BuildAndroid 输出）
├── docs/
│   └── 需求与实施方案.md                 # M1/M2 需求基线
├── Packages/manifest.json               # UPM 包清单（已含 com.meta.xr.sdk.core 205.0.0）
├── ProjectSettings/                     # productName: OpticalNetTwin；包名 com.opticalnetlab.opticalnettwin
├── Library/                             # 本地缓存与装配日志 MetaQuestSetup_Log.txt
├── Logs/                                # 编辑器运行日志
├── _parked/                             # 暂存区（当前为空）
└── README.md
```

## Unity batchmode 构建命令

Unity 编辑器路径（本机已确认安装，`ProjectSettings/ProjectVersion.txt` = 6000.3.3f1）：
`C:\Program Files\Unity\Hub\Editor\6000.3.3f1\Editor\Unity.exe`

三阶段按顺序执行，**均不带 `-quit`**（脚本内调用 `EditorApplication.Exit` 自行退出进程，
见 `BatchSetupDriver.cs` 头部注释），每步幂等、可安全重复。第 1 步若返回非 0，
**用同一条命令重跑**即可——装配会引发域重载甚至进程重启，状态机依据
SessionState/EditorPrefs 从断点续跑；直至退出码 0。

演示场景 `Assets/Scenes/OpticalNetTwin.unity` 已存在并由第 2 步幂等重建，
无需再手工新建场景。

```bat
:: 第 1 步：无头装配（装包 + 切平台 + 配 XR + 加 OVRCameraRig；已完成过一次，重跑即幂等校验）
"C:\Program Files\Unity\Hub\Editor\6000.3.3f1\Editor\Unity.exe" ^
  -batchmode -nographics ^
  -projectPath "C:\software\quest3Software\OpticalNetTwin" ^
  -executeMethod BatchSetupDriver.Drive ^
  -logFile Library\BatchSetupDriver.log

:: 第 2 步：装配演示场景（加 OVRPassthroughLayer/透视 + SandboxRoot/InfoPanelRoot/RaySelectorObject）
"C:\Program Files\Unity\Hub\Editor\6000.3.3f1\Editor\Unity.exe" ^
  -batchmode -nographics ^
  -projectPath "C:\software\quest3Software\OpticalNetTwin" ^
  -executeMethod SceneGenerator.GenerateAndSave ^
  -logFile Library\SceneGenerator.log

:: 第 3 步：构建 APK（IL2CPP/ARM64/Vulkan → 项目根\Builds\OpticalNetTwin.apk）
"C:\Program Files\Unity\Hub\Editor\6000.3.3f1\Editor\Unity.exe" ^
  -batchmode -nographics ^
  -projectPath "C:\software\quest3Software\OpticalNetTwin" ^
  -executeMethod BuildScript.BuildAndroid ^
  -logFile Library\BuildScript.log
```

### 退出码约定

| 脚本 | 0 | 1 | 2 |
|---|---|---|---|
| `BatchSetupDriver.Drive` | 装配完成 / 检测到 `SETUP COMPLETE` | 装配无法启动（重试 3 次仍空闲） | 超时（30 分钟） |
| `SceneGenerator.GenerateAndSave` | 场景装配并保存成功 | 任何失败（缺场景/缺 OVRCameraRig/缺契约类型，先 LogError） | — |
| `BuildScript.BuildAndroid` | `BuildResult.Succeeded` | 构建失败（先 LogError） | — |

装配阶段详细日志另见 `Library/MetaQuestSetup_Log.txt`。首次构建慢属正常
（IL2CPP 全量转译 + Gradle 下载）。

## metavr 部署命令（Quest 3）

`metavr` 经 npx 按需拉起（npm 包 `@meta-quest/metavr`），封装 ADB。前置：
Quest 3 经 **USB-C 数据线**连接（充电线不行）、头显开发者模式已开启、并在头显中
确认"允许 USB 调试"。

```bash
npx -y metavr device list                                 # 确认设备已连接（无设备查线/开发者模式/USB调试授权）
npx -y metavr app install Builds/OpticalNetTwin.apk       # 安装 APK
npx -y metavr app launch com.opticalnetlab.opticalnettwin # 启动应用
npx -y metavr log                                         # 最近 100 行日志（-n 500 加量，--tag Unity 过滤）
npx -y metavr capture screenshot                          # 截取当前 VR/MR 画面（-o shot.png 存文件）
```

常用补充：`npx -y metavr app list`（列已装应用）、`npx -y metavr app stop <package>`
（强停应用）、`npx -y metavr log --level E`（只看错误）、
`npx -y metavr adb logcat --follow`（实时跟踪完整 logcat）。
排查崩溃：`npx -y metavr adb logcat` 中检索 `native crash` / `SIGABRT` / `SIGSEGV`
等崩溃签名。

## 已知限制与注意事项

- **batch 装配时的场景对话框**：装配往场景加 OVRCameraRig 前可能弹
  "Set Up VR Scene?" 对话框，`-batchmode` 下其返回值不受文档保证；若场景搭建被跳过，
  第 2 步会明确报错退出，按提示在编辑器里补 OVRCameraRig 保存后重跑第 2 步。
- **包名拼写**：`com.opticalnetlab.opticalnettwin` 为任务指定拼写（结尾与产品名
  OpticalNetTwin 字母不同），已同步 `ProjectSettings.asset` 与本文档；如需修改请一并
  更新 `BuildScript.cs`。
- **透视 API 反射兜底**：`OVRPassthroughLayer` / 透视启用 API 按稳定成员名反射写入；
  若日志出现"未找到成员/TODO"警告，按 `Library/PackageCache/com.meta.xr.sdk.core@*/`
  源码核实成员名并更新 `SceneGenerator.SetupPassthrough`。
- **修改 `Assets/Editor/*.cs` 无需重跑装配**——普通编辑器脚本，Unity 自动重编译；
  只有重置工程（删 Library）或换机时才需从第 1 步重跑流水线。
