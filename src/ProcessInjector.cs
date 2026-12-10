using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MuseDashASIO.Shared;

namespace MuseDashASIO {
    public sealed class LaunchResult {
        public int ProcessId;
        public uint HookInitCode;
        public string HookDllPath;
        public string ExecutablePath;
    }

    public static class ProcessInjector {
        // --- Win32 Constants ---
        private const uint DEBUG_ONLY_THIS_PROCESS = 0x00000002;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        private const uint DBG_CONTINUE = 0x00010002;
        private const uint DBG_EXCEPTION_NOT_HANDLED = 0x80010001;

        private const uint EXCEPTION_DEBUG_EVENT = 1;
        private const uint CREATE_PROCESS_DEBUG_EVENT = 3;
        private const uint EXIT_PROCESS_DEBUG_EVENT = 5;
        private const uint LOAD_DLL_DEBUG_EVENT = 6;
        private const uint STATUS_BREAKPOINT = 0x80000003;

        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;
        private const uint PAGE_EXECUTE_READWRITE = 0x40;
        private const uint CONTEXT_AMD64 = 0x00100000;
        private const uint CONTEXT_CONTROL = CONTEXT_AMD64 | 0x00000001;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private const uint TH32CS_SNAPMODULE = 0x00000008;
        private const uint TH32CS_SNAPMODULE32 = 0x00000010;
        private const uint PROCESS_ATTACH_ACCESS = 0x00100C3A; // CREATE_THREAD|VM_OP|VM_READ|VM_WRITE|QUERY_INFO|SUSPEND_RESUME|SYNCHRONIZE
        private const int ERROR_ACCESS_DENIED = 5;

        // --- Win32 Structs ---
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MODULEENTRY32W {
            public uint dwSize;
            public uint th32ModuleID;
            public uint th32ProcessID;
            public uint GlblcntUsage;
            public uint ProccntUsage;
            public IntPtr modBaseAddr;
            public uint modBaseSize;
            public IntPtr hModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExePath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        // --- Win32 P/Invoke ---
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DebugSetProcessKillOnExit(bool KillOnExit);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WaitForDebugEvent(IntPtr lpDebugEvent, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ContinueDebugEvent(uint dwProcessId, uint dwThreadId, uint dwContinueStatus);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DebugActiveProcessStop(uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SuspendThread(IntPtr hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesWritten);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtectEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushInstructionCache(IntPtr hProcess, IntPtr lpBaseAddress, UIntPtr dwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetThreadContext(IntPtr hThread, IntPtr lpContext);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetThreadContext(IntPtr hThread, IntPtr lpContext);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, UIntPtr dwStackSize, IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out uint lpThreadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeThread(IntPtr hThread, out uint lpExitCode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        // --- Extract embedded hook DLLs (single-file standalone support) ---
        public static string EnsureHookDllsExtracted(Action<string> log) {
            Assembly asm = Assembly.GetExecutingAssembly();
            byte[] hookBytes = ReadEmbeddedResource(asm, "MuseDashAsioHook.dll");
            byte[] coreBytes = ReadEmbeddedResource(asm, "MuseDashAsioHookCore.dll");

            if (hookBytes == null || coreBytes == null) {
                // Fallback: look next to executable
                string localDir = Path.GetDirectoryName(asm.Location);
                string localHook = Path.Combine(localDir, "MuseDashAsioHook.dll");
                string localCore = Path.Combine(localDir, "MuseDashAsioHookCore.dll");
                if (File.Exists(localHook) && File.Exists(localCore)) {
                    return localHook;
                }
                throw new FileNotFoundException("找不到内嵌或同目录的 MuseDashAsioHook.dll / MuseDashAsioHookCore.dll。");
            }

            string combinedHash = ComputeShortHash(hookBytes, coreBytes);
            string baseDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MuseDashASIO", "runtime", combinedHash);
            Directory.CreateDirectory(baseDir);

            string hookPath = Path.Combine(baseDir, "MuseDashAsioHook.dll");
            string corePath = Path.Combine(baseDir, "MuseDashAsioHookCore.dll");

            WriteIfDifferent(hookPath, hookBytes);
            WriteIfDifferent(corePath, coreBytes);

            if (log != null) log("已准备 Hook 运行库: " + baseDir);
            return hookPath;
        }

        private static byte[] ReadEmbeddedResource(Assembly asm, string endsWithName) {
            foreach (string name in asm.GetManifestResourceNames()) {
                if (name.Equals(endsWithName, StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith("." + endsWithName, StringComparison.OrdinalIgnoreCase)) {
                    using (Stream s = asm.GetManifestResourceStream(name)) {
                        if (s == null) return null;
                        byte[] buf = new byte[s.Length];
                        int read = 0;
                        while (read < buf.Length) {
                            int n = s.Read(buf, read, buf.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        return buf;
                    }
                }
            }
            return null;
        }

        private static string ComputeShortHash(byte[] a, byte[] b) {
            using (SHA256 sha = SHA256.Create()) {
                sha.TransformBlock(a, 0, a.Length, null, 0);
                sha.TransformFinalBlock(b, 0, b.Length);
                byte[] h = sha.Hash;
                return string.Format("{0:x2}{1:x2}{2:x2}{3:x2}{4:x2}{5:x2}", h[0], h[1], h[2], h[3], h[4], h[5]);
            }
        }

        private static void WriteIfDifferent(string path, byte[] expected) {
            if (File.Exists(path)) {
                try {
                    byte[] existing = File.ReadAllBytes(path);
                    if (existing.Length == expected.Length) {
                        bool same = true;
                        for (int i = 0; i < existing.Length; i++) {
                            if (existing[i] != expected[i]) { same = false; break; }
                        }
                        if (same) return;
                    }
                } catch { }
            }
            File.WriteAllBytes(path, expected);
        }

        // --- Launch via Steam AppID, catch MuseDash.exe spawn, gate CoCreateInstance IAT, inject ---
        public static unsafe LaunchResult LaunchViaSteamAndHook(
            string steamAppId,
            string steamExePath,
            string expectedGameExePath,
            string extraArgs,
            SharedAudioRing ring,
            string customRingName,
            Func<bool> isCancelled,
            Action<string> log) {

            string appId = SteamLocator.ParseNumericAppId(steamAppId);
            if (string.IsNullOrEmpty(appId)) appId = SteamLocator.DefaultMuseDashAppId;
            if (!File.Exists(expectedGameExePath) ||
                !string.Equals(Path.GetFileName(expectedGameExePath), SteamLocator.GameExeName, StringComparison.OrdinalIgnoreCase)) {
                throw new InvalidOperationException("Steam 启动模式需要已识别的 MuseDash.exe 路径。");
            }

            string hookDllPath = EnsureHookDllsExtracted(log);
            uint initExportRva = FindPeExportRva(hookDllPath, "InitWasapiHook");
            if (initExportRva == 0) {
                throw new InvalidOperationException("无法在 MuseDashAsioHook.dll 中找到导出函数 InitWasapiHook。");
            }

            IntPtr k32 = GetModuleHandleW("kernel32.dll");
            IntPtr loadLibW = GetProcAddress(k32, "LoadLibraryW");
            IntPtr sleepAddr = GetProcAddress(k32, "Sleep");
            if (loadLibW == IntPtr.Zero || sleepAddr == IntPtr.Zero) {
                throw new InvalidOperationException("无法获取 kernel32!LoadLibraryW 或 Sleep 地址。");
            }

            HashSet<uint> existingPids = GetProcessIdsByName(SteamLocator.GameExeName);

            bool usedSteamExe = false;
            if (!string.IsNullOrEmpty(steamExePath) && File.Exists(steamExePath)) {
                string args = "-applaunch " + appId;
                if (!string.IsNullOrWhiteSpace(extraArgs)) {
                    args += " " + extraArgs.Trim();
                }
                if (log != null) log("正在通过 Steam 启动 Muse Dash (AppID " + appId + ")...");
                using (Process p = Process.Start(new ProcessStartInfo(steamExePath, args) {
                    UseShellExecute = false
                })) { }
                usedSteamExe = true;
            }
            if (!usedSteamExe) {
                if (!string.IsNullOrWhiteSpace(extraArgs))
                    throw new InvalidOperationException("Steam 协议无法传递启动参数。请重新检测 steam.exe 或改用直接启动。");
                string uri = "steam://rungameid/" + appId;
                if (log != null) log("正在通过 Steam 协议启动 Muse Dash (" + uri + ")...");
                using (Process p = Process.Start(new ProcessStartInfo(uri) {
                    UseShellExecute = true
                })) { }
            }

            if (log != null) log("等待 Steam 拉起 MuseDash.exe...");

            uint targetPid = 0;
            bool timerBoosted = (timeBeginPeriod(1) == 0);
            try {
                Stopwatch watchSw = Stopwatch.StartNew();
                while (watchSw.ElapsedMilliseconds < 60000) {
                    if (isCancelled != null && isCancelled()) {
                        throw new OperationCanceledException("已取消等待 Steam 启动。");
                    }
                    targetPid = FindNewProcessByName(SteamLocator.GameExeName, existingPids);
                    if (targetPid != 0) break;
                    Thread.Sleep(2);
                }

                if (targetPid == 0) {
                    throw new TimeoutException("等待 Steam 启动 MuseDash.exe 超时 (60s)。请确认 Steam 已登录且已安装 Muse Dash。");
                }

                IntPtr hProcess = OpenProcess(PROCESS_ATTACH_ACCESS, false, targetPid);
                if (hProcess == IntPtr.Zero) {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ERROR_ACCESS_DENIED) {
                        throw new InvalidOperationException("无法访问 Steam 启动的 Muse Dash。请确认游戏与桥接器在同一 Windows 用户会话中运行。");
                    }
                    throw new InvalidOperationException("OpenProcess 失败 (PID=" + targetPid + ", Win32 error=" + err + ")");
                }

                IntPtr iatSlotAddr = IntPtr.Zero;
                IntPtr origCoCreate = IntPtr.Zero;
                IntPtr gateStubMem = IntPtr.Zero;
                IntPtr gateStubCodeAddr = IntPtr.Zero;
                bool gateInstalled = false;

                try {
                    string detectedExePath = QueryProcessExePath(hProcess);
                    if (!SteamLocator.IsSamePath(detectedExePath, expectedGameExePath))
                        throw new InvalidOperationException("Steam 启动的进程路径与选中的 MuseDash.exe 不一致。请重新检测游戏路径。");

                    // Wait for UnityPlayer.dll to be mapped and its CoCreateInstance IAT entry resolved
                    IntPtr unityBase = IntPtr.Zero;
                    bool iatResolved = false;
                    Stopwatch modSw = Stopwatch.StartNew();
                    while (modSw.ElapsedMilliseconds < 12000) {
                        if (isCancelled != null && isCancelled())
                            throw new OperationCanceledException("已取消等待 Steam 启动。");
                        if (WaitForSingleObject(hProcess, 0) == WAIT_OBJECT_0) {
                            throw new InvalidOperationException("MuseDash.exe 在注入前已退出。");
                        }
                        if (unityBase == IntPtr.Zero) {
                            unityBase = FindRemoteModuleBase(targetPid, "UnityPlayer.dll");
                        }
                        if (unityBase != IntPtr.Zero) {
                            if (FindRemoteIatSlot(hProcess, unityBase, "ole32.dll", "CoCreateInstance",
                                out iatSlotAddr, out origCoCreate, out iatResolved)) {
                                if (iatResolved) break;
                            } else {
                                // Module is mapped but CoCreateInstance import not found; proceed to direct inject
                                break;
                            }
                        }
                        Thread.Sleep(1);
                    }

                    // Install ultra-fast x64 Gate Stub in UnityPlayer.dll IAT so FMOD cannot call CoCreateInstance
                    // while CLR & MuseDashAsioHook.dll are initializing.
                    if (iatResolved && iatSlotAddr != IntPtr.Zero && origCoCreate != IntPtr.Zero) {
                        byte[] stubBytes = BuildGateStubImage(IntPtr.Zero, sleepAddr);
                        gateStubMem = VirtualAllocEx(hProcess, IntPtr.Zero, (UIntPtr)128, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
                        if (gateStubMem != IntPtr.Zero) {
                            UIntPtr written;
                            if (WriteProcessMemory(hProcess, gateStubMem, stubBytes, (UIntPtr)stubBytes.Length, out written) &&
                                written.ToUInt64() == (ulong)stubBytes.Length) {
                                FlushInstructionCache(hProcess, gateStubMem, (UIntPtr)stubBytes.Length);
                                gateStubCodeAddr = IntPtr.Add(gateStubMem, 0x10);
                                if (ring != null && ring.IsValid) {
                                    Volatile.Write(ref ring.Header->OrigCoCreateInstance, origCoCreate.ToInt64());
                                }
                                if (WriteRemotePointer(hProcess, iatSlotAddr, gateStubCodeAddr)) {
                                    gateInstalled = true;
                                } else if (ring != null && ring.IsValid) {
                                    Volatile.Write(ref ring.Header->OrigCoCreateInstance, 0);
                                }
                            }
                        }
                    }

                    if (log != null) {
                        log(string.Format("已捕获 Steam 启动的 MuseDash.exe (PID={0}{1})，正在注入 WASAPI→ASIO 桥接...",
                            targetPid, gateInstalled ? ", IAT 门控已就绪" : string.Empty));
                    }

                    // Step 1: Remote LoadLibraryW(hookDllPath)
                    RunRemoteCall(hProcess, loadLibW, Encoding.Unicode.GetBytes(hookDllPath + "\0"), "LoadLibraryW");

                    // Step 2: Find remote base of MuseDashAsioHook.dll
                    IntPtr remoteHookBase = FindRemoteModuleBase(targetPid, "MuseDashAsioHook.dll");
                    if (remoteHookBase == IntPtr.Zero) {
                        throw new InvalidOperationException("LoadLibraryW 执行后未在目标进程中找到 MuseDashAsioHook.dll。");
                    }

                    // Step 3: Call InitWasapiHook(customRingName)
                    IntPtr remoteInitFn = new IntPtr(remoteHookBase.ToInt64() + initExportRva);
                    byte[] argBytes = string.IsNullOrEmpty(customRingName) ? null : Encoding.Unicode.GetBytes(customRingName + "\0");
                    uint initRet = RunRemoteCall(hProcess, remoteInitFn, argBytes, "InitWasapiHook");
                    if (initRet != 1) {
                        throw new InvalidOperationException(string.Format("InitWasapiHook 返回错误码 0x{0:X}。", initRet));
                    }

                    // Step 4: Release gate stub to forward any waiting CoCreateInstance calls directly to our hook
                    if (gateInstalled && gateStubMem != IntPtr.Zero) {
                        IntPtr hookedFn = ReadRemotePointer(hProcess, iatSlotAddr);
                        IntPtr releaseTarget = (hookedFn != IntPtr.Zero && hookedFn != gateStubCodeAddr) ? hookedFn : origCoCreate;
                        if (!WriteRemotePointerDirect(hProcess, gateStubMem, releaseTarget))
                            throw new InvalidOperationException("无法解除游戏音频启动等待。");
                        gateInstalled = false;
                    }

                    if (log != null) log("WASAPI→ASIO Hook 注入成功! 游戏正通过 Steam + ASIO 运行。");

                    return new LaunchResult {
                        ProcessId = (int)targetPid,
                        HookInitCode = initRet,
                        HookDllPath = hookDllPath,
                        ExecutablePath = detectedExePath
                    };
                } catch {
                    if (ring != null && ring.IsValid) {
                        Volatile.Write(ref ring.Header->OrigCoCreateInstance, 0);
                    }
                    if (gateInstalled && iatSlotAddr != IntPtr.Zero && origCoCreate != IntPtr.Zero) {
                        try {
                            IntPtr cur = ReadRemotePointer(hProcess, iatSlotAddr);
                            if (cur == gateStubCodeAddr) {
                                WriteRemotePointer(hProcess, iatSlotAddr, origCoCreate);
                            }
                        } catch { }
                    }
                    if (gateStubMem != IntPtr.Zero && origCoCreate != IntPtr.Zero) {
                        try { WriteRemotePointerDirect(hProcess, gateStubMem, origCoCreate); } catch { }
                    }
                    throw;
                } finally {
                    CloseHandle(hProcess);
                }
            } finally {
                if (timerBoosted) timeEndPeriod(1);
            }
        }

        internal static byte[] BuildGateStubImage(IntPtr initialTarget, IntPtr sleepFnAddr) {
            byte[] buf = new byte[0x5B];
            byte[] targetBytes = BitConverter.GetBytes(initialTarget.ToInt64());
            byte[] sleepBytes = BitConverter.GetBytes(sleepFnAddr.ToInt64());
            Buffer.BlockCopy(targetBytes, 0, buf, 0x00, 8);
            Buffer.BlockCopy(sleepBytes, 0, buf, 0x08, 8);

            byte[] code = new byte[] {
                0x48, 0x8B, 0x05, 0xE9, 0xFF, 0xFF, 0xFF,       // 0x10: mov rax, [rip - 0x17] -> [0x00]
                0x48, 0x85, 0xC0,                               // 0x17: test rax, rax
                0x75, 0x3D,                                     // 0x1A: jnz +0x3D -> 0x59
                0x48, 0x83, 0xEC, 0x48,                         // 0x1C: sub rsp, 0x48
                0x48, 0x89, 0x4C, 0x24, 0x20,                   // 0x20: mov [rsp+0x20], rcx
                0x48, 0x89, 0x54, 0x24, 0x28,                   // 0x25: mov [rsp+0x28], rdx
                0x4C, 0x89, 0x44, 0x24, 0x30,                   // 0x2A: mov [rsp+0x30], r8
                0x4C, 0x89, 0x4C, 0x24, 0x38,                   // 0x2F: mov [rsp+0x38], r9
                0xB9, 0x01, 0x00, 0x00, 0x00,                   // 0x34: mov ecx, 1
                0xFF, 0x15, 0xC9, 0xFF, 0xFF, 0xFF,             // 0x39: call qword ptr [rip - 0x37] -> [0x08]
                0x48, 0x8B, 0x4C, 0x24, 0x20,                   // 0x3F: mov rcx, [rsp+0x20]
                0x48, 0x8B, 0x54, 0x24, 0x28,                   // 0x44: mov rdx, [rsp+0x28]
                0x4C, 0x8B, 0x44, 0x24, 0x30,                   // 0x49: mov r8,  [rsp+0x30]
                0x4C, 0x8B, 0x4C, 0x24, 0x38,                   // 0x4E: mov r9,  [rsp+0x38]
                0x48, 0x83, 0xC4, 0x48,                         // 0x53: add rsp, 0x48
                0xEB, 0xB7,                                     // 0x57: jmp -0x49 -> 0x10
                0xFF, 0xE0                                      // 0x59: jmp rax
            };
            Buffer.BlockCopy(code, 0, buf, 0x10, code.Length);
            return buf;
        }

        // --- Launch target process directly, pause at loader breakpoint, detach, inject, resume ---
        public static LaunchResult LaunchAndHook(
            string exePath,
            string extraArgs,
            string steamAppId,
            string customRingName,
            Action<string> log) {

            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) {
                throw new FileNotFoundException("找不到目标可执行文件: " + exePath);
            }

            string appId = SteamLocator.ParseNumericAppId(steamAppId);
            if (string.IsNullOrEmpty(appId)) appId = SteamLocator.DefaultMuseDashAppId;

            string hookDllPath = EnsureHookDllsExtracted(log);
            uint initExportRva = FindPeExportRva(hookDllPath, "InitWasapiHook");
            if (initExportRva == 0) {
                throw new InvalidOperationException("无法在 MuseDashAsioHook.dll 中找到导出函数 InitWasapiHook。");
            }

            string workDir = Path.GetDirectoryName(exePath);
            StringBuilder cmdLine = new StringBuilder();
            cmdLine.Append('"').Append(exePath).Append('"');
            if (!string.IsNullOrWhiteSpace(extraArgs)) {
                cmdLine.Append(' ').Append(extraArgs.Trim());
            }

            IntPtr envBlock = BuildEnvironmentBlock(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "SteamAppId", appId },
                { "SteamGameId", appId }
            });
            uint flags = DEBUG_ONLY_THIS_PROCESS | CREATE_UNICODE_ENVIRONMENT;

            STARTUPINFO si = new STARTUPINFO();
            si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;

            try {
                if (log != null) log("正在启动目标进程: " + exePath);
                bool created = CreateProcessW(
                    exePath, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                    flags, envBlock, workDir, ref si, out pi);
                if (!created) {
                    int err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException("CreateProcessW 失败 (Win32 error=" + err + ")");
                }
            } finally {
                if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
            }

            bool detached = false;
            bool resumed = false;
            IntPtr debugEventMem = Marshal.AllocHGlobal(256);

            try {
                DebugSetProcessKillOnExit(false);

                // Phase 1: Wait for OS loader breakpoint, arm a 1-byte INT3 at lpStartAddress (PE EntryPoint).
                // Phase 2: Let ntdll!LdrpInitializeProcess complete fully (LdrpProcessInitialized = TRUE, all static
                //          DLLs including UnityPlayer.dll & ole32.dll loaded, zero loader locks held), then catch the
                //          EntryPoint INT3, restore original byte & RIP, detach debugger, and inject cleanly!
                Stopwatch sw = Stopwatch.StartNew();
                IntPtr entryPoint = IntPtr.Zero;
                byte origEntryByte = 0;
                bool entryBpArmed = false;
                bool hitEntryBp = false;

                while (sw.ElapsedMilliseconds < 15000) {
                    if (!WaitForDebugEvent(debugEventMem, 200)) continue;

                    uint code = (uint)Marshal.ReadInt32(debugEventMem, 0);
                    uint pid = (uint)Marshal.ReadInt32(debugEventMem, 4);
                    uint tid = (uint)Marshal.ReadInt32(debugEventMem, 8);

                    if (code == CREATE_PROCESS_DEBUG_EVENT) {
                        IntPtr hFile = Marshal.ReadIntPtr(debugEventMem, 16);
                        if (pid == pi.dwProcessId) {
                            // CREATE_PROCESS_DEBUG_INFO starts at offset 16; lpStartAddress is at +48 => offset 64
                            entryPoint = Marshal.ReadIntPtr(debugEventMem, 64);
                        }
                        if (hFile != IntPtr.Zero) CloseHandle(hFile);
                        ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                    } else if (code == LOAD_DLL_DEBUG_EVENT) {
                        IntPtr hFile = Marshal.ReadIntPtr(debugEventMem, 16);
                        if (hFile != IntPtr.Zero) CloseHandle(hFile);
                        ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                    } else if (code == EXIT_PROCESS_DEBUG_EVENT) {
                        ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                        throw new InvalidOperationException("目标进程在初始化完成前意外退出。");
                    } else if (code == EXCEPTION_DEBUG_EVENT) {
                        uint excCode = (uint)Marshal.ReadInt32(debugEventMem, 16);
                        IntPtr excAddr = Marshal.ReadIntPtr(debugEventMem, 32);

                        if (excCode == STATUS_BREAKPOINT && pid == pi.dwProcessId) {
                            if (!entryBpArmed) {
                                if (entryPoint == IntPtr.Zero) {
                                    throw new InvalidOperationException("无法获取目标进程入口点地址 (lpStartAddress)。");
                                }
                                origEntryByte = WritePatchByte(pi.hProcess, entryPoint, 0xCC);
                                entryBpArmed = true;
                                ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                                continue;
                            }

                            if (excAddr == entryPoint) {
                                // Restore original entry-point byte and rewind RIP by 1!
                                WritePatchByte(pi.hProcess, entryPoint, origEntryByte);
                                RewindRipByOne(pi.hThread);
                                SuspendThread(pi.hThread);
                                ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                                DebugActiveProcessStop(pi.dwProcessId);
                                detached = true;
                                hitEntryBp = true;
                                break;
                            }

                            ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                        } else {
                            ContinueDebugEvent(pid, tid, DBG_EXCEPTION_NOT_HANDLED);
                        }
                    } else {
                        ContinueDebugEvent(pid, tid, DBG_CONTINUE);
                    }
                }

                if (!hitEntryBp) {
                    throw new TimeoutException("等待进程入口点断点超时 (15s)。");
                }
                if (log != null) log("进程加载完成 (PID=" + pi.dwProcessId + ", Entry=0x" + entryPoint.ToInt64().ToString("X") + ")，已脱离引导调试器，正在注入 WASAPI→ASIO 桥接...");

                // Step 1: Remote LoadLibraryW(hookDllPath)
                IntPtr k32 = GetModuleHandleW("kernel32.dll");
                IntPtr loadLibW = GetProcAddress(k32, "LoadLibraryW");
                if (loadLibW == IntPtr.Zero) throw new InvalidOperationException("无法获取 kernel32!LoadLibraryW 地址。");

                RunRemoteCall(pi.hProcess, loadLibW, Encoding.Unicode.GetBytes(hookDllPath + "\0"), "LoadLibraryW");

                // Step 2: Find full 64-bit module base of MuseDashAsioHook.dll inside remote process
                IntPtr remoteHookBase = FindRemoteModuleBase(pi.dwProcessId, "MuseDashAsioHook.dll");
                if (remoteHookBase == IntPtr.Zero) {
                    throw new InvalidOperationException("LoadLibraryW 执行后未在目标进程中找到 MuseDashAsioHook.dll。");
                }

                // Step 3: Call InitWasapiHook(customRingNameOrNull)
                IntPtr remoteInitFn = new IntPtr(remoteHookBase.ToInt64() + initExportRva);
                byte[] argBytes = string.IsNullOrEmpty(customRingName) ? null : Encoding.Unicode.GetBytes(customRingName + "\0");
                uint initRet = RunRemoteCall(pi.hProcess, remoteInitFn, argBytes, "InitWasapiHook");

                if (initRet != 1) {
                    throw new InvalidOperationException(string.Format("InitWasapiHook 返回错误码 0x{0:X}。", initRet));
                }

                if (log != null) log("WASAPI→ASIO Hook 注入成功! 正在恢复游戏主线程...");
                ResumeThread(pi.hThread);
                resumed = true;

                return new LaunchResult {
                    ProcessId = (int)pi.dwProcessId,
                    HookInitCode = initRet,
                    HookDllPath = hookDllPath,
                    ExecutablePath = exePath
                };
            } catch {
                if (!detached) {
                    try { DebugActiveProcessStop(pi.dwProcessId); } catch { }
                }
                if (!resumed) {
                    try { TerminateProcess(pi.hProcess, 1); } catch { }
                }
                throw;
            } finally {
                Marshal.FreeHGlobal(debugEventMem);
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            }
        }

        private static byte WritePatchByte(IntPtr hProcess, IntPtr addr, byte newByte) {
            byte[] oldBuf = new byte[1];
            UIntPtr read;
            if (!ReadProcessMemory(hProcess, addr, oldBuf, (UIntPtr)1, out read) || read.ToUInt64() != 1) {
                throw new InvalidOperationException("ReadProcessMemory 失败 (err=" + Marshal.GetLastWin32Error() + ")");
            }
            uint oldProt;
            if (!VirtualProtectEx(hProcess, addr, (UIntPtr)1, PAGE_EXECUTE_READWRITE, out oldProt)) {
                throw new InvalidOperationException("VirtualProtectEx 失败 (err=" + Marshal.GetLastWin32Error() + ")");
            }
            byte[] newBuf = new byte[] { newByte };
            UIntPtr written;
            bool ok = WriteProcessMemory(hProcess, addr, newBuf, (UIntPtr)1, out written);
            uint dummy;
            VirtualProtectEx(hProcess, addr, (UIntPtr)1, oldProt, out dummy);
            FlushInstructionCache(hProcess, addr, (UIntPtr)1);
            if (!ok || written.ToUInt64() != 1) {
                throw new InvalidOperationException("WriteProcessMemory (entry patch) 失败 (err=" + Marshal.GetLastWin32Error() + ")");
            }
            return oldBuf[0];
        }

        private static void RewindRipByOne(IntPtr hThread) {
            // x64 CONTEXT must be 16-byte aligned; allocate 1280 + 16 and align pointer
            IntPtr raw = Marshal.AllocHGlobal(1296);
            try {
                long alignedAddr = (raw.ToInt64() + 15L) & ~15L;
                IntPtr ctx = new IntPtr(alignedAddr);
                for (int i = 0; i < 1280; i += 8) Marshal.WriteInt64(ctx, i, 0);
                // ContextFlags is at offset 0x30 (48); Rip is at offset 0xF8 (248) on x64
                Marshal.WriteInt32(ctx, 0x30, unchecked((int)CONTEXT_CONTROL));
                if (!GetThreadContext(hThread, ctx)) {
                    throw new InvalidOperationException("GetThreadContext 失败 (err=" + Marshal.GetLastWin32Error() + ")");
                }
                long rip = Marshal.ReadInt64(ctx, 0xF8);
                Marshal.WriteInt64(ctx, 0xF8, rip - 1L);
                if (!SetThreadContext(hThread, ctx)) {
                    throw new InvalidOperationException("SetThreadContext 失败 (err=" + Marshal.GetLastWin32Error() + ")");
                }
            } finally {
                Marshal.FreeHGlobal(raw);
            }
        }

        private static uint RunRemoteCall(IntPtr hProcess, IntPtr fnAddr, byte[] paramBytes, string label) {
            IntPtr remoteMem = IntPtr.Zero;
            IntPtr hThread = IntPtr.Zero;
            bool threadExited = false;
            try {
                if (paramBytes != null && paramBytes.Length > 0) {
                    remoteMem = VirtualAllocEx(hProcess, IntPtr.Zero, (UIntPtr)paramBytes.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                    if (remoteMem == IntPtr.Zero) {
                        throw new InvalidOperationException(label + ": VirtualAllocEx 失败 (err=" + Marshal.GetLastWin32Error() + ")");
                    }
                    UIntPtr written;
                    if (!WriteProcessMemory(hProcess, remoteMem, paramBytes, (UIntPtr)paramBytes.Length, out written) ||
                        written.ToUInt64() != (ulong)paramBytes.Length) {
                        throw new InvalidOperationException(label + ": WriteProcessMemory 失败 (err=" + Marshal.GetLastWin32Error() + ")");
                    }
                }

                uint tid;
                hThread = CreateRemoteThread(hProcess, IntPtr.Zero, UIntPtr.Zero, fnAddr, remoteMem, 0, out tid);
                if (hThread == IntPtr.Zero) {
                    throw new InvalidOperationException(label + ": CreateRemoteThread 失败 (err=" + Marshal.GetLastWin32Error() + ")");
                }

                uint waitRes = WaitForSingleObject(hThread, 15000);
                if (waitRes != WAIT_OBJECT_0) {
                    throw new TimeoutException(label + ": 远程线程执行超时 (wait=" + waitRes + ")");
                }
                threadExited = true;

                uint exitCode;
                if (!GetExitCodeThread(hThread, out exitCode))
                    throw new InvalidOperationException(label + ": 无法读取线程退出状态。");
                return exitCode;
            } finally {
                // On timeout the game may still be reading this buffer.
                if (remoteMem != IntPtr.Zero && (hThread == IntPtr.Zero || threadExited))
                    VirtualFreeEx(hProcess, remoteMem, UIntPtr.Zero, MEM_RELEASE);
                if (hThread != IntPtr.Zero) CloseHandle(hThread);
            }
        }

        private static HashSet<uint> GetProcessIdsByName(string exeFileName) {
            var set = new HashSet<uint>();
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return set;
            try {
                PROCESSENTRY32W pe = new PROCESSENTRY32W();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                if (Process32FirstW(snap, ref pe)) {
                    do {
                        if (string.Equals(pe.szExeFile, exeFileName, StringComparison.OrdinalIgnoreCase)) {
                            set.Add(pe.th32ProcessID);
                        }
                    } while (Process32NextW(snap, ref pe));
                }
            } finally {
                CloseHandle(snap);
            }
            return set;
        }

        private static uint FindNewProcessByName(string exeFileName, HashSet<uint> existingPids) {
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;
            try {
                PROCESSENTRY32W pe = new PROCESSENTRY32W();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W));
                if (Process32FirstW(snap, ref pe)) {
                    do {
                        if (string.Equals(pe.szExeFile, exeFileName, StringComparison.OrdinalIgnoreCase) &&
                            !existingPids.Contains(pe.th32ProcessID)) {
                            return pe.th32ProcessID;
                        }
                    } while (Process32NextW(snap, ref pe));
                }
                return 0;
            } finally {
                CloseHandle(snap);
            }
        }

        private static string QueryProcessExePath(IntPtr hProcess) {
            try {
                uint size = 1024;
                StringBuilder sb = new StringBuilder((int)size);
                if (QueryFullProcessImageNameW(hProcess, 0, sb, ref size)) {
                    return sb.ToString();
                }
            } catch { }
            return string.Empty;
        }

        private static IntPtr ReadRemotePointer(IntPtr hProcess, IntPtr addr) {
            byte[] buf = new byte[8];
            UIntPtr read;
            if (!ReadProcessMemory(hProcess, addr, buf, (UIntPtr)8, out read) || read.ToUInt64() != 8) {
                return IntPtr.Zero;
            }
            return new IntPtr(BitConverter.ToInt64(buf, 0));
        }

        private static bool WriteRemotePointerDirect(IntPtr hProcess, IntPtr addr, IntPtr value) {
            byte[] buf = BitConverter.GetBytes(value.ToInt64());
            UIntPtr written;
            return WriteProcessMemory(hProcess, addr, buf, (UIntPtr)8, out written) && written.ToUInt64() == 8;
        }

        private static bool WriteRemotePointer(IntPtr hProcess, IntPtr addr, IntPtr value) {
            uint oldProt;
            if (!VirtualProtectEx(hProcess, addr, (UIntPtr)8, PAGE_READWRITE, out oldProt)) {
                return false;
            }
            byte[] buf = BitConverter.GetBytes(value.ToInt64());
            UIntPtr written;
            bool ok = WriteProcessMemory(hProcess, addr, buf, (UIntPtr)8, out written);
            uint dummy;
            VirtualProtectEx(hProcess, addr, (UIntPtr)8, oldProt, out dummy);
            FlushInstructionCache(hProcess, addr, (UIntPtr)8);
            return ok && written.ToUInt64() == 8;
        }

        private static string ReadRemoteAnsiString(IntPtr hProcess, IntPtr addr, int maxLen) {
            byte[] buf = new byte[maxLen];
            UIntPtr read;
            if (!ReadProcessMemory(hProcess, addr, buf, (UIntPtr)maxLen, out read) || read.ToUInt64() == 0) {
                return string.Empty;
            }
            int len = 0;
            int avail = (int)Math.Min((ulong)maxLen, read.ToUInt64());
            while (len < avail && buf[len] != 0) len++;
            return Encoding.ASCII.GetString(buf, 0, len);
        }

        private static bool FindRemoteIatSlot(
            IntPtr hProcess,
            IntPtr moduleBase,
            string targetDll,
            string targetFunc,
            out IntPtr iatSlotAddr,
            out IntPtr currentTarget,
            out bool iatResolved) {

            iatSlotAddr = IntPtr.Zero;
            currentTarget = IntPtr.Zero;
            iatResolved = false;

            byte[] dos = new byte[64];
            UIntPtr read;
            if (!ReadProcessMemory(hProcess, moduleBase, dos, (UIntPtr)64, out read) || read.ToUInt64() < 64) return false;
            if (BitConverter.ToUInt16(dos, 0) != 0x5A4D) return false;
            int e_lfanew = BitConverter.ToInt32(dos, 0x3C);
            if (e_lfanew <= 0 || e_lfanew > 0x10000) return false;

            byte[] nt = new byte[160];
            if (!ReadProcessMemory(hProcess, IntPtr.Add(moduleBase, e_lfanew), nt, (UIntPtr)160, out read) || read.ToUInt64() < 160) return false;
            if (BitConverter.ToUInt32(nt, 0) != 0x00004550) return false;
            if (BitConverter.ToUInt16(nt, 24) != 0x020B) return false; // PE32+ (x64)

            uint importRva = BitConverter.ToUInt32(nt, 144);
            if (importRva == 0) return false;

            byte[] descBuf = new byte[20];
            for (int d = 0; d < 256; d++) {
                IntPtr descAddr = new IntPtr(moduleBase.ToInt64() + importRva + d * 20L);
                if (!ReadProcessMemory(hProcess, descAddr, descBuf, (UIntPtr)20, out read) || read.ToUInt64() < 20) return false;
                uint origFirstThunk = BitConverter.ToUInt32(descBuf, 0);
                uint nameRva = BitConverter.ToUInt32(descBuf, 12);
                uint firstThunk = BitConverter.ToUInt32(descBuf, 16);
                if (origFirstThunk == 0 && nameRva == 0 && firstThunk == 0) break;

                string dllName = ReadRemoteAnsiString(hProcess, new IntPtr(moduleBase.ToInt64() + nameRva), 128);
                if (!dllName.Equals(targetDll, StringComparison.OrdinalIgnoreCase)) continue;

                uint lookupRva = origFirstThunk != 0 ? origFirstThunk : firstThunk;
                byte[] thunkBuf = new byte[8];
                for (int i = 0; i < 1024; i++) {
                    IntPtr intAddr = new IntPtr(moduleBase.ToInt64() + lookupRva + i * 8L);
                    if (!ReadProcessMemory(hProcess, intAddr, thunkBuf, (UIntPtr)8, out read) || read.ToUInt64() < 8) break;
                    ulong intVal = BitConverter.ToUInt64(thunkBuf, 0);
                    if (intVal == 0) break;
                    if ((intVal & 0x8000000000000000UL) != 0) continue;

                    string fnName = ReadRemoteAnsiString(hProcess, new IntPtr(moduleBase.ToInt64() + (long)(uint)intVal + 2L), 128);
                    if (fnName.Equals(targetFunc, StringComparison.Ordinal)) {
                        iatSlotAddr = new IntPtr(moduleBase.ToInt64() + firstThunk + i * 8L);
                        currentTarget = ReadRemotePointer(hProcess, iatSlotAddr);
                        ulong cur = unchecked((ulong)currentTarget.ToInt64());
                        iatResolved = (cur != intVal && cur > 0x10000000UL);
                        return true;
                    }
                }
            }
            return false;
        }

        private static IntPtr FindRemoteModuleBase(uint pid, string moduleName) {
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return IntPtr.Zero;
            try {
                MODULEENTRY32W me = new MODULEENTRY32W();
                me.dwSize = (uint)Marshal.SizeOf(typeof(MODULEENTRY32W));
                if (Module32FirstW(snap, ref me)) {
                    do {
                        if (string.Equals(me.szModule, moduleName, StringComparison.OrdinalIgnoreCase)) {
                            return me.modBaseAddr;
                        }
                    } while (Module32NextW(snap, ref me));
                }
                return IntPtr.Zero;
            } finally {
                CloseHandle(snap);
            }
        }

        private static uint FindPeExportRva(string dllPath, string exportName) {
            byte[] data = File.ReadAllBytes(dllPath);
            int peOff = BitConverter.ToInt32(data, 0x3C);
            int nsec = BitConverter.ToUInt16(data, peOff + 6);
            int optSz = BitConverter.ToUInt16(data, peOff + 20);
            int optStart = peOff + 24;
            ushort magic = BitConverter.ToUInt16(data, optStart);
            int expDirOff = (magic == 0x20B) ? (optStart + 112) : (optStart + 96);
            uint expRva = BitConverter.ToUInt32(data, expDirOff);
            if (expRva == 0) return 0;

            int secStart = optStart + optSz;
            uint[,] secs = new uint[nsec, 4]; // VA, VS, RP, RS
            for (int i = 0; i < nsec; i++) {
                int o = secStart + i * 40;
                secs[i, 1] = BitConverter.ToUInt32(data, o + 8);
                secs[i, 0] = BitConverter.ToUInt32(data, o + 12);
                secs[i, 3] = BitConverter.ToUInt32(data, o + 16);
                secs[i, 2] = BitConverter.ToUInt32(data, o + 20);
            }

            Func<uint, int> rvaToOff = delegate(uint rva) {
                for (int i = 0; i < nsec; i++) {
                    uint end = secs[i, 0] + Math.Max(secs[i, 1], secs[i, 3]);
                    if (rva >= secs[i, 0] && rva < end) return (int)(secs[i, 2] + (rva - secs[i, 0]));
                }
                return -1;
            };

            int eo = rvaToOff(expRva);
            if (eo < 0) return 0;
            uint numNames = BitConverter.ToUInt32(data, eo + 24);
            uint addrFuncs = BitConverter.ToUInt32(data, eo + 28);
            uint addrNames = BitConverter.ToUInt32(data, eo + 32);
            uint addrOrds = BitConverter.ToUInt32(data, eo + 36);

            int funcsOff = rvaToOff(addrFuncs);
            int namesOff = rvaToOff(addrNames);
            int ordsOff = rvaToOff(addrOrds);

            for (uint i = 0; i < numNames; i++) {
                uint nameRva = BitConverter.ToUInt32(data, namesOff + (int)(i * 4));
                int no = rvaToOff(nameRva);
                int ne = no;
                while (ne < data.Length && data[ne] != 0) ne++;
                string name = Encoding.ASCII.GetString(data, no, ne - no);
                if (name == exportName) {
                    ushort ord = BitConverter.ToUInt16(data, ordsOff + (int)(i * 2));
                    return BitConverter.ToUInt32(data, funcsOff + ord * 4);
                }
            }
            return 0;
        }

        private static IntPtr BuildEnvironmentBlock(Dictionary<string, string> overrides) {
            var dict = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry de in Environment.GetEnvironmentVariables()) {
                string k = de.Key as string;
                string v = de.Value as string;
                if (!string.IsNullOrEmpty(k)) dict[k] = v ?? string.Empty;
            }
            foreach (var kv in overrides) {
                dict[kv.Key] = kv.Value;
            }
            var sb = new StringBuilder();
            foreach (var kv in dict) {
                sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            }
            sb.Append('\0');
            byte[] bytes = Encoding.Unicode.GetBytes(sb.ToString());
            IntPtr mem = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, mem, bytes.Length);
            return mem;
        }
    }
}
