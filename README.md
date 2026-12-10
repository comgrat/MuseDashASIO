# MuseDash ASIO — 独立低延迟 ASIO 音频桥接器

将 **Muse Dash**（Unity 2019.4.41f1 IL2CPP / 内置 FMOD WASAPI 输出引擎）的音频**零修改、低延迟**地直通到任意 64 位原生 **ASIO** 驱动（如 **TOPPING Pro USB Audio Device**、**Realtek ASIO**、Steinberg、Focusrite、FlexASIO 等）。

## 为什么需要这个应用？

对 `f:\Muse Dash` 目录进行二进制分析后发现：
- 游戏本体基于 **Unity 2019.4.41f1 (x64 IL2CPP)**，全部音频（BGM、打击音效、语音）均通过 `UnityPlayer.dll` 内置的 FMOD 引擎播放。
- `UnityPlayer.dll` 仅编译了 **WASAPI**（默认）、DirectSound、WinMM 三种 Windows 后端，**未内置 ASIO 后端**。
- `UnityPlayer.dll` 内的 FMOD WASAPI 后端通过 `ole32.dll!CoCreateInstance` 请求 `CLSID_MMDeviceEnumerator` → `IAudioClient` → `IAudioRenderClient` 输出音频。

因此，本工具采用**双进程共享内存 + 入口点无痕 WASAPI→ASIO 桥接架构**：
1. **`MuseDashASIO.exe`（独立单文件应用）**：在独立的 STA UI 线程上以原生 64 位 COM `IASIO` 接口托管你的 ASIO 驱动（提供真实窗口句柄 `HWND`，兼容 Thesycon/Topping 等 `ThreadingModel=Apartment` 驱动，支持直接打开驱动控制面板与实时热重载缓冲区）。
2. **内嵌 Hook 运行库（运行时自动解压，不修改任何游戏文件）**：直接启动时在游戏入口点前接入音频。通过 Steam 启动时，桥接器校验新进程的游戏路径再接入音频。游戏的 WASAPI 输出通过共享内存环形缓冲区送到 ASIO，由硬件时钟控制输出。

## 核心特性

- **独立单文件**：`MuseDashASIO.exe` 内嵌 Hook DLL，可复制到桌面或任意目录运行。启动后会自动解包运行库。
- **ASIO 硬件时钟**：游戏与 ASIO 以同一采样率运行时逐帧输出。采样率不同时按实际比率转换，界面会显示两端的采样率。
- **断音恢复**：支持 **极低延迟 (Ultra-Low)**、**低延迟 (推荐)**、**稳定模式 (Safe)** 三档缓冲。缺帧时播完可用帧并淡出，积累更多缓冲后淡入。界面显示缓冲水位、预估延迟、回调、断音和溢出计数。
- **Steam 启动**：自动从 Steam 注册表和库目录（`libraryfolders.vdf`、`appmanifest_*.acf`）检测 Muse Dash。可让 Steam 启动已识别的安装，也可由桥接器直接启动所选的游戏路径。
- **实用功能**：支持在界面直接调节 **ASIO 缓冲大小**（并一键打开 **ASIO 驱动控制面板**）、**440Hz 测试音**验证输出、**主音量/静音/防削波软限幅**实时调节、双声道 **VU 电平表**、默认折叠的游戏路径与启动参数面板，以及 `--autolaunch` 命令行参数一键静默启动。

## 使用方法

1. 从 [GitHub Releases](https://github.com/comgrat/MuseDashASIO/releases/latest) 下载并运行 `MuseDashASIO.exe`，也可以运行本地编译生成的同名单文件。更新时先退出旧版桥接器和由它启动的游戏，再用新版启动。
2. 在 **ASIO 驱动与硬件时钟** 中选择你的 ASIO 设备（如 `TOPPING Pro USB Audio Device`）：
   - 可直接在 **缓冲大小** 下拉框调整缓冲区（音游建议 64 ~ 256 samples；若驱动由控制面板锁定缓冲，可点击 **控制面板** 调整）。
   - 可点击 **测试音 (440Hz)** 提前确认 ASIO 驱动与耳机/音箱输出正常。
3. 在 **Muse Dash 游戏直通启动** 中会自动识别 Steam 与游戏路径。展开 **路径与启动设置** 可修改游戏路径、参数，或关闭 **通过 Steam 启动** 以直接启动游戏。
4. 点击 **▶ 启动 MUSE DASH · 通过 ASIO 输出音频**。
5. 游戏运行期间请**保持 `MuseDashASIO.exe` 开启**（可打开“启动最小化”），关闭游戏后再关闭本程序。

> **快捷一键启动技巧**：可以为 `MuseDashASIO.exe` 创建桌面快捷方式，在目标末尾加上 `--autolaunch`，双击即可自动启动 ASIO 并拉起 Muse Dash。

## 源码结构与重新编译

所有源码位于 `src/`，仅依赖 Windows 系统自带的 `.NET Framework 4.x` 工具链（`csc.exe` + `ilasm.exe`），无需安装 Visual Studio 或额外 SDK：

- `src/SharedAudioRing.cs` — 跨进程无锁 SPSC 共享内存环形缓冲与遥测头
- `src/HookCore.cs` — `UnityPlayer.dll` IAT 劫持与完整 WASAPI COM 接口实现（零分配音频热路径）
- `src/HookExport.il` — x64 原生导出入口 `InitWasapiHook`
- `src/AsioEngine.cs` — 原生 64 位 COM `IASIO` 引擎，支持 18 种整数和浮点 PCM 编码，含大小端及 32 位容器内对齐格式
- `src/ProcessInjector.cs` — 支持 Steam AppID 启动捕获 + IAT 门控注入与入口点断点注入（注入后自动脱离）
- `src/SteamLocator.cs` — 自动解析 Steam 注册表、`libraryfolders.vdf`、`appmanifest_*.acf` 与游戏路径/AppID
- `src/AppConfig.cs` — 配置持久化（保存于 `%LOCALAPPDATA%\MuseDashASIO\config.ini`）
- `src/UiControls.cs` — 自定义 Muse Dash 霓虹暗色风格 GDI+ 控件库（顶部动态主视觉横幅、旋转黑胶唱片盘、分段式 LED VU 电平表、自定义滑块/下拉框/开关与延迟档位分段器）
- `src/MainForm.cs` / `src/Program.cs` — 双栏低延迟音频控制台 GUI、高分屏 DPI 适配与自检入口
- `assets/` — 应用图标、顶部主视觉横幅与旋转唱片盘美术素材（编译时自动打包内嵌至单文件 `MuseDashASIO.exe`）

重新编译只需在 PowerShell 中运行：
```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

用 `Start-Process .\MuseDashASIO.exe -ArgumentList '--selftest' -Wait -PassThru` 检查内嵌运行库、断音恢复、重采样、驱动缓冲档位和 Steam 配置解析。退出码为 0 表示通过，日志位于 `%TEMP%\musedash_asio_selftest.txt`。

## 许可证

本项目的源码和构建脚本采用 [MIT 许可证](LICENSE)。发行的 EXE 内嵌许可证文本。游戏、商标及 `assets/` 中的美术资源各自适用其权利条款。
