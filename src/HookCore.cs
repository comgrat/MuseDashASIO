using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MuseDashASIO.Shared;

namespace MuseDashAsioHook {
    public unsafe static class HookMain {
        // --- Win32 P/Invoke ---
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORY_BASIC_INFORMATION {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public ushort PartitionId;
            public ushort Reserved;
            public UIntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr VirtualQuery(IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, UIntPtr dwLength);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("kernel32.dll")]
        private static extern bool SetEvent(IntPtr hEvent);

        [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

        [DllImport("avrt.dll")]
        private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

        private const uint PAGE_READWRITE = 0x04;
        private const uint MEM_COMMIT = 0x1000;

        private static bool IsReadablePtr(IntPtr ptr) {
            if (ptr == IntPtr.Zero || ptr.ToInt64() < 0x10000) return false;
            MEMORY_BASIC_INFORMATION mbi;
            if (VirtualQuery(ptr, out mbi, (UIntPtr)Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION))) == UIntPtr.Zero)
                return false;
            if (mbi.State != MEM_COMMIT) return false;
            uint p = mbi.Protect & 0xFF;
            return p == 0x02 /*R*/ || p == 0x04 /*RW*/ || p == 0x08 /*WC*/ || p == 0x20 /*RX*/ || p == 0x40 /*RWX*/;
        }

        // --- HRESULTs ---
        private const int S_OK = 0;
        private const int S_FALSE = 1;
        private const int E_NOINTERFACE = unchecked((int)0x80004002);
        private const int E_POINTER = unchecked((int)0x80004003);
        private const int E_FAIL = unchecked((int)0x80004005);
        private const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
        private const int E_NOTIMPL = unchecked((int)0x80004001);
        private const int E_ACCESSDENIED = unchecked((int)0x80070005);
        private const int E_INVALIDARG = unchecked((int)0x80070057);
        private const int E_NOTFOUND = unchecked((int)0x80070490);
        private const int AUDCLNT_E_NOT_INITIALIZED = unchecked((int)0x88890001);
        private const int AUDCLNT_E_ALREADY_INITIALIZED = unchecked((int)0x88890002);
        private const int AUDCLNT_E_NOT_STOPPED = unchecked((int)0x88890005);
        private const int AUDCLNT_E_BUFFER_TOO_LARGE = unchecked((int)0x88890006);
        private const int AUDCLNT_E_OUT_OF_ORDER = unchecked((int)0x88890007);
        private const int AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);
        private const int AUDCLNT_E_INVALID_SIZE = unchecked((int)0x88890009);
        private const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
        private const int AUDCLNT_E_BUFFER_OPERATION_PENDING = unchecked((int)0x8889000B);
        private const int AUDCLNT_E_EVENTHANDLE_NOT_EXPECTED = unchecked((int)0x88890011);
        private const int AUDCLNT_E_EVENTHANDLE_NOT_SET = unchecked((int)0x88890014);

        private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        private const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
        private const uint DEVICE_STATE_ACTIVE = 0x1;

        // --- COM GUIDs ---
        private static readonly Guid IID_IUnknown = new Guid("00000000-0000-0000-C000-000000000046");
        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IMMDeviceEnumerator = new Guid("A95664D2-9614-4F35-A746-DE8DB63617E6");
        private static readonly Guid IID_IMMDeviceCollection = new Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E");
        private static readonly Guid IID_IMMDevice = new Guid("D666063F-1587-4E43-81F1-B948E807363F");
        private static readonly Guid IID_IMMEndpoint = new Guid("1BE09788-6894-4089-8586-9A2A6C265AC5");
        private static readonly Guid IID_IPropertyStore = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioRenderClient = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");

        private static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new Guid("00000001-0000-0010-8000-00AA00389B71");
        private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00AA00389B71");

        // --- Shared Memory & Hook State ---
        private static SharedAudioRing _ring;
        private static AudioClientState _streamClient;
        private static int _initialized;

        // NOTE: Every reverse P/Invoke delegate uses strictly primitive IntPtr/int/uint/long parameters
        // so .NET 4.x Marshal.GetFunctionPointerForDelegate never fails on non-blittable pointer types!
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CoCreateInstanceDel(IntPtr rclsid, IntPtr pUnkOuter, uint dwClsContext, IntPtr riid, IntPtr ppv);

        private static CoCreateInstanceDel _origCoCreateInstance;
        private static CoCreateInstanceDel _hookCoCreateInstanceDelegate;
        private static IntPtr _hookCoCreateInstancePtr;

        // Keep all vtable delegates alive for process lifetime
        private static readonly List<Delegate> _pinnedDelegates = new List<Delegate>();

        // Native COM object header (allocated via AllocHGlobal)
        [StructLayout(LayoutKind.Sequential)]
        private struct ComObj {
            public IntPtr Vtbl;
            public int RefCount;
            public int ObjId;
            public int Kind; // 1=Enum, 2=Coll, 3=Dev, 4=Endpoint, 5=PropStore, 6=AudioClient, 7=RenderClient
        }

        private static int _nextObjId = 1;
        private static readonly ConcurrentDictionary<int, object> _objects = new ConcurrentDictionary<int, object>();

        private sealed class CollectionState {
            public int Count; // 1 for eRender/eAll, 0 for eCapture
        }

        private sealed class AudioClientState {
            public int SampleRate;
            public int Channels;
            public int BitsPerSample;
            public int BlockAlign;
            public bool IsFloat;
            public uint BufferFrames;
            public IntPtr StagingBuffer;
            public bool Initialized;
            public bool Started;
            public uint PendingFrames;
            public bool EventDriven;
            public IntPtr EventHandle;
            public EventWaitHandle RenderEvent;
            public ManualResetEvent StopEvent;
            public Thread EventThread;
            public long FallbackLastTicks;
            public double FallbackAccumFrames;
        }

        private sealed class RenderClientState {
            public AudioClientState Client;
            public IntPtr ClientComPtr;
        }

        private static IntPtr _vtblEnum;
        private static IntPtr _vtblColl;
        private static IntPtr _vtblDev;
        private static IntPtr _vtblEndpoint;
        private static IntPtr _vtblPropStore;
        private static IntPtr _vtblAudioClient;
        private static IntPtr _vtblRenderClient;
        private static bool _backgroundTimer;

        private static Guid ReadGuid(IntPtr ptr) {
            return *(Guid*)ptr;
        }

        // --- Entry Point called via HookExport.il ---
        public static uint Init(IntPtr param) {
            if (Interlocked.Exchange(ref _initialized, 1) != 0) return 1;

            try {
                string customRingName = null;
                if (IsReadablePtr(param)) {
                    try {
                        string candidate = Marshal.PtrToStringUni(param);
                        if (!string.IsNullOrEmpty(candidate) && candidate.StartsWith("Local\\", StringComparison.OrdinalIgnoreCase)) {
                            customRingName = candidate;
                        }
                    } catch { }
                }

                _ring = SharedAudioRing.OpenExisting(customRingName);
                if (_ring == null || !_ring.IsValid) return 0xE001;

                var h = _ring.Header;
                h->GameProcessId = Process.GetCurrentProcess().Id;
                Volatile.Write(ref h->HookState, RingConstants.StateWaiting);
                _ring.SetMessage("Hook DLL loaded, initializing vtables");

                BuildVtables();

                // Patch UnityPlayer.dll first; fallback to main exe module (for unit test hosts)
                IntPtr targetMod = GetModuleHandleW("UnityPlayer.dll");
                string targetName = "UnityPlayer.dll";
                if (targetMod == IntPtr.Zero) {
                    targetMod = GetModuleHandleW(null);
                    targetName = "MainModule";
                }

                if (targetMod == IntPtr.Zero) {
                    Volatile.Write(ref h->HookState, RingConstants.StateError);
                    h->LastErrorCode = 0xE002;
                    _ring.SetMessage("Target module not found");
                    return 0xE002;
                }

                _hookCoCreateInstanceDelegate = new CoCreateInstanceDel(HookedCoCreateInstance);
                _pinnedDelegates.Add(_hookCoCreateInstanceDelegate);
                _hookCoCreateInstancePtr = Marshal.GetFunctionPointerForDelegate(_hookCoCreateInstanceDelegate);

                IntPtr origPtr;
                bool patched = PatchIat(targetMod, "ole32.dll", "CoCreateInstance", _hookCoCreateInstancePtr, out origPtr);
                if (!patched) {
                    Volatile.Write(ref h->HookState, RingConstants.StateError);
                    h->LastErrorCode = 0xE003;
                    _ring.SetMessage("IAT CoCreateInstance not found in " + targetName);
                    return 0xE003;
                }

                long presetOrig = Volatile.Read(ref h->OrigCoCreateInstance);
                if (presetOrig != 0) {
                    origPtr = new IntPtr(presetOrig);
                    Volatile.Write(ref h->OrigCoCreateInstance, 0);
                }

                _origCoCreateInstance = (CoCreateInstanceDel)Marshal.GetDelegateForFunctionPointer(origPtr, typeof(CoCreateInstanceDel));
                bool backgroundTimer = AudioTimerResolution.TryHonorInBackground();
                _backgroundTimer = timeBeginPeriod(1) == 0 && backgroundTimer;
                Volatile.Write(ref h->HookState, RingConstants.StateHookInstalled);
                _ring.SetMessage("IAT hooked: " + targetName + "!CoCreateInstance");
                return 1;
            } catch (Exception ex) {
                try {
                    if (_ring != null && _ring.IsValid) {
                        Volatile.Write(ref _ring.Header->HookState, RingConstants.StateError);
                        _ring.Header->LastErrorCode = unchecked((int)0xE0FF);
                        _ring.SetMessage("Init ex: " + ex.GetType().Name);
                    }
                } catch { }
                return 0xE0FF;
            }
        }

        // --- PE x64 IAT Patcher ---
        private static bool PatchIat(IntPtr moduleBase, string targetDll, string targetFunc, IntPtr newFuncPtr, out IntPtr origFuncPtr) {
            origFuncPtr = IntPtr.Zero;
            byte* basePtr = (byte*)moduleBase;

            if (*(ushort*)basePtr != 0x5A4D) return false;
            int e_lfanew = *(int*)(basePtr + 0x3C);
            byte* nt = basePtr + e_lfanew;
            if (*(uint*)nt != 0x00004550) return false;

            ushort optMagic = *(ushort*)(nt + 24);
            if (optMagic != 0x020B) return false; // PE32+ (x64)

            uint importRva = *(uint*)(nt + 144);
            if (importRva == 0) return false;

            byte* desc = basePtr + importRva;
            while (true) {
                uint origFirstThunk = *(uint*)(desc + 0);
                uint nameRva = *(uint*)(desc + 12);
                uint firstThunk = *(uint*)(desc + 16);
                if (origFirstThunk == 0 && nameRva == 0 && firstThunk == 0) break;

                string dllName = ReadAnsiString(basePtr + nameRva);
                if (dllName.Equals(targetDll, StringComparison.OrdinalIgnoreCase)) {
                    ulong* intThunk = (ulong*)(basePtr + (origFirstThunk != 0 ? origFirstThunk : firstThunk));
                    IntPtr* iatThunk = (IntPtr*)(basePtr + firstThunk);

                    for (int i = 0; intThunk[i] != 0; i++) {
                        ulong val = intThunk[i];
                        if ((val & 0x8000000000000000UL) != 0) continue;
                        string fnName = ReadAnsiString(basePtr + (uint)val + 2);
                        if (fnName.Equals(targetFunc, StringComparison.Ordinal)) {
                            IntPtr slotAddr = (IntPtr)(&iatThunk[i]);
                            uint oldProt;
                            if (!VirtualProtect(slotAddr, (UIntPtr)IntPtr.Size, PAGE_READWRITE, out oldProt))
                                return false;
                            origFuncPtr = iatThunk[i];
                            iatThunk[i] = newFuncPtr;
                            uint dummy;
                            VirtualProtect(slotAddr, (UIntPtr)IntPtr.Size, oldProt, out dummy);
                            return true;
                        }
                    }
                }
                desc += 20;
            }
            return false;
        }

        private static string ReadAnsiString(byte* ptr) {
            int len = 0;
            while (len < 256 && ptr[len] != 0) len++;
            return Encoding.ASCII.GetString(ptr, len);
        }

        // --- Hooked CoCreateInstance ---
        private static int HookedCoCreateInstance(IntPtr rclsid, IntPtr pUnkOuter, uint dwClsContext, IntPtr riid, IntPtr ppv) {
            if (rclsid != IntPtr.Zero && riid != IntPtr.Zero && ppv != IntPtr.Zero) {
                Guid clsid = ReadGuid(rclsid);
                if (clsid == CLSID_MMDeviceEnumerator) {
                    Guid iid = ReadGuid(riid);
                    if (iid == IID_IMMDeviceEnumerator || iid == IID_IUnknown) {
                        *(IntPtr*)ppv = CreateComObj(_vtblEnum, 1, null);
                        if (_ring != null && _ring.IsValid) {
                            int st = Volatile.Read(ref _ring.Header->HookState);
                            if (st < RingConstants.StateEnumerated) {
                                Volatile.Write(ref _ring.Header->HookState, RingConstants.StateEnumerated);
                                _ring.SetMessage("Intercepted MMDeviceEnumerator");
                            }
                        }
                        return S_OK;
                    }
                }
            }
            return _origCoCreateInstance(rclsid, pUnkOuter, dwClsContext, riid, ppv);
        }

        // --- COM Object Helpers ---
        private static IntPtr CreateComObj(IntPtr vtbl, int kind, object state) {
            IntPtr mem = Marshal.AllocHGlobal(sizeof(ComObj));
            ComObj* obj = (ComObj*)mem;
            obj->Vtbl = vtbl;
            obj->RefCount = 1;
            obj->Kind = kind;
            if (state != null) {
                int id = Interlocked.Increment(ref _nextObjId);
                obj->ObjId = id;
                _objects[id] = state;
            } else {
                obj->ObjId = 0;
            }
            return mem;
        }

        private static T GetState<T>(IntPtr self) where T : class {
            ComObj* obj = (ComObj*)self;
            if (obj->ObjId == 0) return null;
            object val;
            return _objects.TryGetValue(obj->ObjId, out val) ? (val as T) : null;
        }

        private static IntPtr AllocVtable(params Delegate[] methods) {
            IntPtr mem = Marshal.AllocHGlobal(methods.Length * IntPtr.Size);
            for (int i = 0; i < methods.Length; i++) {
                _pinnedDelegates.Add(methods[i]);
                Marshal.WriteIntPtr(mem, i * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(methods[i]));
            }
            return mem;
        }

        // --- Primitive-Only COM Delegates ---
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int QIDel(IntPtr self, IntPtr riid, IntPtr ppv);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint AddRefDel(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseDel(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumEndpointsDel(IntPtr self, int dataFlow, uint dwStateMask, IntPtr ppDevices);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDefaultEndpointDel(IntPtr self, int dataFlow, int role, IntPtr ppEndpoint);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDeviceDel(IntPtr self, IntPtr pwstrId, IntPtr ppDevice);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RegNotifyDel(IntPtr self, IntPtr pClient);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutPtrDel(IntPtr self, IntPtr pOut);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ItemDel(IntPtr self, uint nDevice, IntPtr ppDevice);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ActivateDel(IntPtr self, IntPtr iid, uint dwClsCtx, IntPtr pActivationParams, IntPtr ppInterface);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OpenPropStoreDel(IntPtr self, uint stgmAccess, IntPtr ppProperties);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int PropGetAtDel(IntPtr self, uint iProp, IntPtr pkey);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int PropTwoPtrDel(IntPtr self, IntPtr p1, IntPtr p2);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SimpleDel(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcInitDel(IntPtr self, int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcIsFormatSupportedDel(IntPtr self, int shareMode, IntPtr pFormat, IntPtr ppClosestMatch);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcGetPeriodDel(IntPtr self, IntPtr phnsDefault, IntPtr phnsMin);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcSetEventDel(IntPtr self, IntPtr eventHandle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcGetServiceDel(IntPtr self, IntPtr riid, IntPtr ppv);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RcGetBufferDel(IntPtr self, uint numFramesRequested, IntPtr ppData);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RcReleaseBufferDel(IntPtr self, uint numFramesWritten, uint dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PropVariant {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(2)] public ushort wReserved1;
            [FieldOffset(4)] public ushort wReserved2;
            [FieldOffset(6)] public ushort wReserved3;
            [FieldOffset(8)] public IntPtr ptrVal;
            [FieldOffset(16)] public IntPtr pad;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WaveFormatEx {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WaveFormatExtensible {
            public WaveFormatEx Format;
            public ushort wValidBitsPerSample;
            public uint dwChannelMask;
            public Guid SubFormat;
        }

        private static void BuildVtables() {
            var qi = new QIDel(Com_QueryInterface);
            var addRef = new AddRefDel(Com_AddRef);
            var release = new ReleaseDel(Com_Release);

            _vtblEnum = AllocVtable(
                qi, addRef, release,
                new EnumEndpointsDel(Enum_EnumAudioEndpoints),
                new GetDefaultEndpointDel(Enum_GetDefaultAudioEndpoint),
                new GetDeviceDel(Enum_GetDevice),
                new RegNotifyDel(Enum_RegisterNotification),
                new RegNotifyDel(Enum_UnregisterNotification));

            _vtblColl = AllocVtable(
                qi, addRef, release,
                new OutPtrDel(Coll_GetCount),
                new ItemDel(Coll_Item));

            _vtblDev = AllocVtable(
                qi, addRef, release,
                new ActivateDel(Dev_Activate),
                new OpenPropStoreDel(Dev_OpenPropertyStore),
                new OutPtrDel(Dev_GetId),
                new OutPtrDel(Dev_GetState));

            _vtblEndpoint = AllocVtable(
                qi, addRef, release,
                new OutPtrDel(Endpoint_GetDataFlow));

            _vtblPropStore = AllocVtable(
                qi, addRef, release,
                new OutPtrDel(Prop_GetCount),
                new PropGetAtDel(Prop_GetAt),
                new PropTwoPtrDel(Prop_GetValue),
                new PropTwoPtrDel(Prop_SetValue),
                new SimpleDel(Prop_Commit));

            _vtblAudioClient = AllocVtable(
                qi, addRef, release,
                new AcInitDel(Ac_Initialize),
                new OutPtrDel(Ac_GetBufferSize),
                new OutPtrDel(Ac_GetStreamLatency),
                new OutPtrDel(Ac_GetCurrentPadding),
                new AcIsFormatSupportedDel(Ac_IsFormatSupported),
                new OutPtrDel(Ac_GetMixFormat),
                new AcGetPeriodDel(Ac_GetDevicePeriod),
                new SimpleDel(Ac_Start),
                new SimpleDel(Ac_Stop),
                new SimpleDel(Ac_Reset),
                new AcSetEventDel(Ac_SetEventHandle),
                new AcGetServiceDel(Ac_GetService));

            _vtblRenderClient = AllocVtable(
                qi, addRef, release,
                new RcGetBufferDel(Rc_GetBuffer),
                new RcReleaseBufferDel(Rc_ReleaseBuffer));
        }

        // --- IUnknown ---
        private static int Com_QueryInterface(IntPtr self, IntPtr riid, IntPtr ppv) {
            if (ppv == IntPtr.Zero || riid == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppv = IntPtr.Zero;
            ComObj* obj = (ComObj*)self;
            Guid g = ReadGuid(riid);

            if (g == IID_IUnknown) {
                Com_AddRef(self);
                *(IntPtr*)ppv = self;
                return S_OK;
            }

            switch (obj->Kind) {
                case 1:
                    if (g == IID_IMMDeviceEnumerator) { Com_AddRef(self); *(IntPtr*)ppv = self; return S_OK; }
                    break;
                case 2:
                    if (g == IID_IMMDeviceCollection) { Com_AddRef(self); *(IntPtr*)ppv = self; return S_OK; }
                    break;
                case 3:
                    if (g == IID_IMMDevice) { Com_AddRef(self); *(IntPtr*)ppv = self; return S_OK; }
                    if (g == IID_IMMEndpoint) { *(IntPtr*)ppv = CreateComObj(_vtblEndpoint, 4, null); return S_OK; }
                    break;
                case 4:
                    if (g == IID_IMMEndpoint) { Com_AddRef(self); *(IntPtr*)ppv = self; return S_OK; }
                    if (g == IID_IMMDevice) { *(IntPtr*)ppv = CreateComObj(_vtblDev, 3, null); return S_OK; }
                    break;
                case 5:
                    if (g == IID_IPropertyStore) { Com_AddRef(self); *(IntPtr*)ppv = self; return S_OK; }
                    break;
                case 6:
                    if (g == IID_IAudioClient) { Com_AddRef(self); *(IntPtr*)ppv = self; return S_OK; }
                    break;
                case 7:
                    if (g == IID_IAudioRenderClient) { Com_AddRef(self); *(IntPtr*)ppv = self; return S_OK; }
                    break;
            }
            return E_NOINTERFACE;
        }

        private static uint Com_AddRef(IntPtr self) {
            ComObj* obj = (ComObj*)self;
            return (uint)Interlocked.Increment(ref obj->RefCount);
        }

        private static uint Com_Release(IntPtr self) {
            ComObj* obj = (ComObj*)self;
            int cnt = Interlocked.Decrement(ref obj->RefCount);
            if (cnt <= 0) {
                if (obj->ObjId != 0) {
                    object state;
                    if (_objects.TryRemove(obj->ObjId, out state)) {
                        var ac = state as AudioClientState;
                        if (ac != null) {
                            if (ac.Started) StopStream(ac);
                            if (ac.Initialized) _ring.DiscardQueuedAudio();
                            if (ac.StagingBuffer != IntPtr.Zero) {
                                Marshal.FreeHGlobal(ac.StagingBuffer);
                            }
                            Interlocked.CompareExchange(ref _streamClient, null, ac);
                        }
                        var rc = state as RenderClientState;
                        if (rc != null && rc.ClientComPtr != IntPtr.Zero) {
                            Com_Release(rc.ClientComPtr);
                            rc.ClientComPtr = IntPtr.Zero;
                        }
                    }
                }
                Marshal.FreeHGlobal(self);
                return 0;
            }
            return (uint)cnt;
        }

        // --- IMMDeviceEnumerator ---
        private static int Enum_EnumAudioEndpoints(IntPtr self, int dataFlow, uint dwStateMask, IntPtr ppDevices) {
            if (ppDevices == IntPtr.Zero) return E_POINTER;
            int count = (dataFlow == 1) ? 0 : 1; // eCapture = 1 -> 0; eRender/eAll -> 1
            *(IntPtr*)ppDevices = CreateComObj(_vtblColl, 2, new CollectionState { Count = count });
            return S_OK;
        }

        private static int Enum_GetDefaultAudioEndpoint(IntPtr self, int dataFlow, int role, IntPtr ppEndpoint) {
            if (ppEndpoint == IntPtr.Zero) return E_POINTER;
            if (dataFlow == 1) {
                *(IntPtr*)ppEndpoint = IntPtr.Zero;
                return E_NOTFOUND;
            }
            *(IntPtr*)ppEndpoint = CreateComObj(_vtblDev, 3, null);
            return S_OK;
        }

        private static int Enum_GetDevice(IntPtr self, IntPtr pwstrId, IntPtr ppDevice) {
            if (ppDevice == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppDevice = CreateComObj(_vtblDev, 3, null);
            return S_OK;
        }

        private static int Enum_RegisterNotification(IntPtr self, IntPtr pClient) { return S_OK; }
        private static int Enum_UnregisterNotification(IntPtr self, IntPtr pClient) { return S_OK; }

        // --- IMMDeviceCollection ---
        private static int Coll_GetCount(IntPtr self, IntPtr pcDevices) {
            if (pcDevices == IntPtr.Zero) return E_POINTER;
            var st = GetState<CollectionState>(self);
            *(uint*)pcDevices = (uint)(st != null ? st.Count : 0);
            return S_OK;
        }

        private static int Coll_Item(IntPtr self, uint nDevice, IntPtr ppDevice) {
            if (ppDevice == IntPtr.Zero) return E_POINTER;
            var st = GetState<CollectionState>(self);
            if (st == null || nDevice >= (uint)st.Count) {
                *(IntPtr*)ppDevice = IntPtr.Zero;
                return E_INVALIDARG;
            }
            *(IntPtr*)ppDevice = CreateComObj(_vtblDev, 3, null);
            return S_OK;
        }

        // --- IMMDevice ---
        private static int Dev_Activate(IntPtr self, IntPtr iid, uint dwClsCtx, IntPtr pActivationParams, IntPtr ppInterface) {
            if (iid == IntPtr.Zero || ppInterface == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppInterface = IntPtr.Zero;
            if (ReadGuid(iid) == IID_IAudioClient) {
                *(IntPtr*)ppInterface = CreateComObj(_vtblAudioClient, 6, new AudioClientState());
                return S_OK;
            }
            return E_NOINTERFACE;
        }

        private static int Dev_OpenPropertyStore(IntPtr self, uint stgmAccess, IntPtr ppProperties) {
            if (ppProperties == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppProperties = CreateComObj(_vtblPropStore, 5, null);
            return S_OK;
        }

        private static IntPtr AllocCoTaskMemStringW(string s) {
            byte[] bytes = Encoding.Unicode.GetBytes(s + "\0");
            IntPtr p = Marshal.AllocCoTaskMem(bytes.Length);
            Marshal.Copy(bytes, 0, p, bytes.Length);
            return p;
        }

        private static int Dev_GetId(IntPtr self, IntPtr ppstrId) {
            if (ppstrId == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppstrId = AllocCoTaskMemStringW("{MUSEDASH-ASIO-BRIDGE-0001}");
            return S_OK;
        }

        private static int Dev_GetState(IntPtr self, IntPtr pdwState) {
            if (pdwState == IntPtr.Zero) return E_POINTER;
            *(uint*)pdwState = DEVICE_STATE_ACTIVE;
            return S_OK;
        }

        // --- IMMEndpoint ---
        private static int Endpoint_GetDataFlow(IntPtr self, IntPtr pDataFlow) {
            if (pDataFlow == IntPtr.Zero) return E_POINTER;
            *(int*)pDataFlow = 0; // eRender
            return S_OK;
        }

        // --- IPropertyStore ---
        private static int Prop_GetCount(IntPtr self, IntPtr cProps) {
            if (cProps == IntPtr.Zero) return E_POINTER;
            *(uint*)cProps = 2;
            return S_OK;
        }

        private static int Prop_GetAt(IntPtr self, uint iProp, IntPtr pkey) { return E_NOTIMPL; }

        private static int Prop_GetValue(IntPtr self, IntPtr pKey, IntPtr pPv) {
            if (pPv == IntPtr.Zero) return E_POINTER;
            PropertyKey* key = (PropertyKey*)pKey;
            PropVariant* pv = (PropVariant*)pPv;
            pv->vt = 31; // VT_LPWSTR
            pv->wReserved1 = 0;
            pv->wReserved2 = 0;
            pv->wReserved3 = 0;
            pv->pad = IntPtr.Zero;
            string name = (key != null && key->pid == 2) ? "MuseDash ASIO" : "MuseDash ASIO Bridge";
            pv->ptrVal = AllocCoTaskMemStringW(name);
            return S_OK;
        }

        private static int Prop_SetValue(IntPtr self, IntPtr key, IntPtr pv) { return E_ACCESSDENIED; }
        private static int Prop_Commit(IntPtr self) { return E_ACCESSDENIED; }

        // --- Mix Format Builder ---
        private static int GetHostSampleRate() {
            if (_ring != null && _ring.IsValid) {
                int sr = Volatile.Read(ref _ring.Header->SampleRate);
                if (sr >= 8000 && sr <= 384000) return sr;
            }
            return 48000;
        }

        private static IntPtr AllocMixFormat() {
            int sr = GetHostSampleRate();
            IntPtr mem = Marshal.AllocCoTaskMem(sizeof(WaveFormatExtensible));
            WaveFormatExtensible* wf = (WaveFormatExtensible*)mem;
            wf->Format.wFormatTag = 0xFFFE; // WAVE_FORMAT_EXTENSIBLE
            wf->Format.nChannels = 2;
            wf->Format.nSamplesPerSec = (uint)sr;
            wf->Format.wBitsPerSample = 32;
            wf->Format.nBlockAlign = 8;
            wf->Format.nAvgBytesPerSec = (uint)(sr * 8);
            wf->Format.cbSize = 22;
            wf->wValidBitsPerSample = 32;
            wf->dwChannelMask = 0x3; // SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT
            wf->SubFormat = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
            return mem;
        }

        private static bool ParseWaveFormat(IntPtr pFormat, out int sampleRate, out int channels, out int bits, out int blockAlign, out bool isFloat) {
            sampleRate = 0; channels = 0; bits = 0; blockAlign = 0; isFloat = false;
            if (pFormat == IntPtr.Zero) return false;
            WaveFormatEx* wfx = (WaveFormatEx*)pFormat;
            sampleRate = (int)wfx->nSamplesPerSec;
            channels = wfx->nChannels;
            bits = wfx->wBitsPerSample;
            blockAlign = wfx->nBlockAlign;

            if (sampleRate < 8000 || sampleRate > 384000 || channels < 1 ||
                blockAlign != channels * (bits / 8)) return false;

            ushort tag = wfx->wFormatTag;
            if (tag == 0xFFFE && wfx->cbSize >= 22) {
                WaveFormatExtensible* wfe = (WaveFormatExtensible*)pFormat;
                if (wfe->SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT) tag = 3;
                else if (wfe->SubFormat == KSDATAFORMAT_SUBTYPE_PCM) tag = 1;
            }
            isFloat = (tag == 3);
            return isFloat ? bits == 32 : tag == 1 && (bits == 16 || bits == 24 || bits == 32);
        }

        // --- IAudioClient ---
        private static int Ac_GetMixFormat(IntPtr self, IntPtr ppDeviceFormat) {
            if (ppDeviceFormat == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppDeviceFormat = AllocMixFormat();
            return S_OK;
        }

        private static int Ac_IsFormatSupported(IntPtr self, int shareMode, IntPtr pFormat, IntPtr ppClosestMatch) {
            if (ppClosestMatch != IntPtr.Zero) *(IntPtr*)ppClosestMatch = IntPtr.Zero;
            if (pFormat == IntPtr.Zero) return E_POINTER;

            if (shareMode != 0) return AUDCLNT_E_UNSUPPORTED_FORMAT;

            int sr, ch, bits, ba; bool isFlt;
            if (!ParseWaveFormat(pFormat, out sr, out ch, out bits, out ba, out isFlt)) {
                return AUDCLNT_E_UNSUPPORTED_FORMAT;
            }

            int hostSr = GetHostSampleRate();
            if (sr == hostSr && ch == 2 && isFlt && bits == 32) {
                return S_OK;
            }

            if (ppClosestMatch != IntPtr.Zero) {
                *(IntPtr*)ppClosestMatch = AllocMixFormat();
                return S_FALSE;
            }
            return S_OK;
        }

        private static int Ac_GetDevicePeriod(IntPtr self, IntPtr phnsDefault, IntPtr phnsMin) {
            long period = 30000;
            if (_ring != null && _ring.IsValid) {
                int p = Volatile.Read(ref _ring.Header->DevicePeriodHns);
                if (p >= 10000) period = p;
            }
            if (period < 10000) period = 10000;
            if (phnsDefault != IntPtr.Zero) *(long*)phnsDefault = period;
            if (phnsMin != IntPtr.Zero) *(long*)phnsMin = period;
            return S_OK;
        }

        private static int Ac_Initialize(IntPtr self, int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid) {
            var st = GetState<AudioClientState>(self);
            if (st == null || pFormat == IntPtr.Zero) return E_INVALIDARG;
            if (st.Initialized) return AUDCLNT_E_ALREADY_INITIALIZED;
            if (shareMode != 0) return AUDCLNT_E_UNSUPPORTED_FORMAT;

            int sr, ch, bits, ba; bool isFlt;
            if (!ParseWaveFormat(pFormat, out sr, out ch, out bits, out ba, out isFlt)) {
                return AUDCLNT_E_UNSUPPORTED_FORMAT;
            }

            st.SampleRate = sr;
            st.Channels = ch;
            st.BitsPerSample = bits;
            st.BlockAlign = ba;
            st.IsFloat = isFlt;
            st.EventDriven = (streamFlags & AUDCLNT_STREAMFLAGS_EVENTCALLBACK) != 0;

            var h = _ring.Header;
            int hostRate = GetHostSampleRate();
            int minHostBuf = Volatile.Read(ref h->VirtualWasapiBufferFrames);
            long minFrames = ((long)minHostBuf * sr + hostRate - 1) / hostRate;
            const int maxFrames = RingConstants.RingCapacityFrames / 2;
            int blockFrames = Volatile.Read(ref h->AsioBufferFrames);
            int requiredFrames = SharedAudioRing.MaxRequiredSourceFrames(blockFrames, sr, hostRate);
            if (requiredFrames > maxFrames) return AUDCLNT_E_UNSUPPORTED_FORMAT;
            long duration = Math.Max(0, Math.Min(hnsBufferDuration, maxFrames * 10000000L / sr));
            long requestedFrames = (duration * sr + 9999999L) / 10000000L;
            int bufFrames = (int)Math.Min(maxFrames,
                Math.Max(Math.Max(64, requiredFrames), Math.Max(minFrames, requestedFrames)));

            if (Interlocked.CompareExchange(ref _streamClient, st, null) != null)
                return AUDCLNT_E_DEVICE_IN_USE;
            try {
                st.StagingBuffer = Marshal.AllocHGlobal(checked(bufFrames * st.BlockAlign));
            } catch (OutOfMemoryException) {
                Interlocked.CompareExchange(ref _streamClient, null, st);
                return E_OUTOFMEMORY;
            }
            st.BufferFrames = (uint)bufFrames;
            st.Initialized = true;

            _ring.DiscardQueuedAudio();
            h->GameRequestedSampleRate = sr;
            h->GameRequestedChannels = ch;
            h->InputBitsPerSample = bits;
            h->InputIsFloat = isFlt ? 1 : 0;
            h->ActiveWasapiBufferFrames = bufFrames;
            Volatile.Write(ref h->HookState, RingConstants.StateInitialized);
            _ring.SetMessage(string.Format("Init {0}Hz {1}ch {2}b{3} buf={4} {5}", sr, ch, bits, isFlt ? "f" : "i", bufFrames, st.EventDriven ? "event" : "timer"));
            return S_OK;
        }

        private static int Ac_GetBufferSize(IntPtr self, IntPtr pNumBufferFrames) {
            if (pNumBufferFrames == IntPtr.Zero) return E_POINTER;
            var st = GetState<AudioClientState>(self);
            if (st == null || !st.Initialized) return E_FAIL;
            *(uint*)pNumBufferFrames = st.BufferFrames;
            return S_OK;
        }

        private static int Ac_GetStreamLatency(IntPtr self, IntPtr phnsLatency) {
            if (phnsLatency == IntPtr.Zero) return E_POINTER;
            long period = 30000;
            if (_ring != null && _ring.IsValid) {
                int p = Volatile.Read(ref _ring.Header->DevicePeriodHns);
                if (p >= 10000) period = p;
            }
            *(long*)phnsLatency = period;
            return S_OK;
        }

        // HOT PATH: ZERO ALLOCATIONS!
        private static int Ac_GetCurrentPadding(IntPtr self, IntPtr pNumPaddingFrames) {
            if (pNumPaddingFrames == IntPtr.Zero) return E_POINTER;
            var st = GetState<AudioClientState>(self);
            if (st == null || !st.Initialized) return AUDCLNT_E_NOT_INITIALIZED;
            *(uint*)pNumPaddingFrames = GetPadding(st);
            return S_OK;
        }

        private static uint GetPadding(AudioClientState st) {
            var h = _ring.Header;
            long readPos = SharedAudioRing.GetReadPosition(h);
            long writePos = Volatile.Read(ref h->WriteFrameIndex);

            if (st.Started && Volatile.Read(ref h->HostAsioRunning) == 0) {
                long now = Stopwatch.GetTimestamp();
                if (st.FallbackLastTicks == 0) {
                    st.FallbackLastTicks = now;
                } else {
                    double elapsedSec = (double)(now - st.FallbackLastTicks) / Stopwatch.Frequency;
                    st.FallbackLastTicks = now;
                    if (elapsedSec > 0) {
                        st.FallbackAccumFrames += elapsedSec * st.SampleRate;
                        long drain = (long)st.FallbackAccumFrames;
                        if (drain > 0) {
                            st.FallbackAccumFrames -= drain;
                            readPos += Math.Min(drain, writePos - readPos);
                            _ring.DiscardThrough(readPos);
                        }
                    }
                }
            } else {
                st.FallbackLastTicks = 0;
                st.FallbackAccumFrames = 0;
            }

            return (uint)Math.Max(0, Math.Min(writePos - readPos, st.BufferFrames));
        }

        private static int Ac_Start(IntPtr self) {
            var st = GetState<AudioClientState>(self);
            if (st == null || !st.Initialized) return AUDCLNT_E_NOT_INITIALIZED;
            if (st.Started) return AUDCLNT_E_NOT_STOPPED;
            if (st.EventDriven) {
                if (st.EventHandle == IntPtr.Zero) return AUDCLNT_E_EVENTHANDLE_NOT_SET;
                try {
                    st.RenderEvent = _ring.OpenRenderEvent();
                    st.StopEvent = new ManualResetEvent(false);
                    st.EventThread = new Thread(delegate() { RunRenderNotifications(st); });
                    st.EventThread.IsBackground = true;
                    st.EventThread.Start();
                } catch {
                    if (st.RenderEvent != null) st.RenderEvent.Dispose();
                    if (st.StopEvent != null) st.StopEvent.Dispose();
                    st.RenderEvent = null;
                    st.StopEvent = null;
                    st.EventThread = null;
                    return E_FAIL;
                }
            }
            st.Started = true;
            st.FallbackLastTicks = 0;
            st.FallbackAccumFrames = 0;
            Volatile.Write(ref _ring.Header->EventDriven, st.EventDriven ? 1 : 0);
            Volatile.Write(ref _ring.Header->StreamActive, 1);
            if (st.EventDriven) SetEvent(st.EventHandle);
            Volatile.Write(ref _ring.Header->HookState, RingConstants.StatePlaying);
            _ring.SetMessage("Playing -> ASIO (" + st.SampleRate + "Hz, " + (st.EventDriven ? "event" : "timer") + ")" +
                (_backgroundTimer ? " | background timer kept" : ""));
            return S_OK;
        }

        private static int Ac_Stop(IntPtr self) {
            var st = GetState<AudioClientState>(self);
            if (st == null || !st.Initialized) return AUDCLNT_E_NOT_INITIALIZED;
            if (!st.Started) return S_FALSE;
            StopStream(st);
            return S_OK;
        }

        private static void StopStream(AudioClientState st) {
            st.Started = false;
            Volatile.Write(ref _ring.Header->StreamActive, 0);
            Volatile.Write(ref _ring.Header->EventDriven, 0);
            if (st.EventThread != null) {
                st.StopEvent.Set();
                st.EventThread.Join();
                st.RenderEvent.Dispose();
                st.StopEvent.Dispose();
                st.EventThread = null;
            }
            Volatile.Write(ref _ring.Header->HookState, RingConstants.StateStopped);
            _ring.SetMessage("Stream stopped");
        }

        private static void RunRenderNotifications(AudioClientState st) {
            var handles = new WaitHandle[] { st.StopEvent, st.RenderEvent };
            var h = _ring.Header;
            uint taskIndex = 0;
            IntPtr mmcss = AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex);
            try {
                while (true) {
                    int periodMs = Math.Max(1, (Volatile.Read(ref h->DevicePeriodHns) + 9999) / 10000);
                    int result = WaitHandle.WaitAny(handles, periodMs);
                    if (result == 0) return;
                    if (Volatile.Read(ref h->StreamActive) != 0 &&
                        (result == 1 || Volatile.Read(ref h->HostAsioRunning) == 0)) {
                        SetEvent(st.EventHandle);
                    }
                }
            } finally {
                if (mmcss != IntPtr.Zero) AvRevertMmThreadCharacteristics(mmcss);
            }
        }

        private static int Ac_Reset(IntPtr self) {
            var st = GetState<AudioClientState>(self);
            if (st == null || !st.Initialized) return AUDCLNT_E_NOT_INITIALIZED;
            if (st.Started) return AUDCLNT_E_NOT_STOPPED;
            if (st.PendingFrames != 0) return AUDCLNT_E_BUFFER_OPERATION_PENDING;
            _ring.DiscardQueuedAudio();
            return S_OK;
        }

        private static int Ac_SetEventHandle(IntPtr self, IntPtr eventHandle) {
            var st = GetState<AudioClientState>(self);
            if (st == null || !st.Initialized) return AUDCLNT_E_NOT_INITIALIZED;
            if (!st.EventDriven) return AUDCLNT_E_EVENTHANDLE_NOT_EXPECTED;
            if (st.Started) return AUDCLNT_E_NOT_STOPPED;
            if (eventHandle == IntPtr.Zero) return E_INVALIDARG;
            st.EventHandle = eventHandle;
            return S_OK;
        }

        private static int Ac_GetService(IntPtr self, IntPtr riid, IntPtr ppv) {
            if (riid == IntPtr.Zero || ppv == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppv = IntPtr.Zero;
            var st = GetState<AudioClientState>(self);
            if (st == null || !st.Initialized) return E_FAIL;

            if (ReadGuid(riid) == IID_IAudioRenderClient) {
                Com_AddRef(self);
                *(IntPtr*)ppv = CreateComObj(_vtblRenderClient, 7, new RenderClientState {
                    Client = st,
                    ClientComPtr = self
                });
                return S_OK;
            }
            return E_NOINTERFACE;
        }

        // --- IAudioRenderClient (HOT PATH: ZERO ALLOCATIONS!) ---
        private static int Rc_GetBuffer(IntPtr self, uint numFramesRequested, IntPtr ppData) {
            if (ppData == IntPtr.Zero) return E_POINTER;
            *(IntPtr*)ppData = IntPtr.Zero;
            var rc = GetState<RenderClientState>(self);
            if (rc == null || !rc.Client.Initialized) return AUDCLNT_E_NOT_INITIALIZED;

            var cl = rc.Client;
            if (numFramesRequested == 0) return S_OK;
            if (cl.PendingFrames != 0) return AUDCLNT_E_OUT_OF_ORDER;
            if (numFramesRequested > cl.BufferFrames - GetPadding(cl)) {
                return AUDCLNT_E_BUFFER_TOO_LARGE;
            }
            cl.PendingFrames = numFramesRequested;
            *(IntPtr*)ppData = cl.StagingBuffer;
            return S_OK;
        }

        private static int Rc_ReleaseBuffer(IntPtr self, uint numFramesWritten, uint dwFlags) {
            var rc = GetState<RenderClientState>(self);
            if (rc == null || !rc.Client.Initialized) return AUDCLNT_E_NOT_INITIALIZED;
            var cl = rc.Client;
            if (numFramesWritten != 0 && cl.PendingFrames == 0) return AUDCLNT_E_OUT_OF_ORDER;
            if (numFramesWritten > cl.PendingFrames) return AUDCLNT_E_INVALID_SIZE;
            cl.PendingFrames = 0;

            if (numFramesWritten == 0) return S_OK;

            var h = _ring.Header;
            float* dstBase = _ring.AudioSamples;
            long writePos = Volatile.Read(ref h->WriteFrameIndex);
            long readPos = SharedAudioRing.GetReadPosition(h);
            long freeFrames = RingConstants.RingCapacityFrames - (writePos - readPos);
            if (freeFrames < numFramesWritten) {
                h->OverrunCount++;
                return AUDCLNT_E_BUFFER_TOO_LARGE;
            }

            bool silent = (dwFlags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
            int startIdx = (int)(writePos & RingConstants.RingMask);
            int firstPart = Math.Min((int)numFramesWritten, RingConstants.RingCapacityFrames - startIdx);
            int secondPart = (int)numFramesWritten - firstPart;

            if (silent) {
                ClearFloats(dstBase + startIdx * 2, firstPart * 2);
                if (secondPart > 0) ClearFloats(dstBase, secondPart * 2);
            } else if (cl.IsFloat && cl.BitsPerSample == 32 && cl.Channels == 2) {
                float* src = (float*)cl.StagingBuffer;
                long b1 = (long)firstPart * 2 * sizeof(float);
                Buffer.MemoryCopy(src, dstBase + startIdx * 2, b1, b1);
                if (secondPart > 0) {
                    long b2 = (long)secondPart * 2 * sizeof(float);
                    Buffer.MemoryCopy(src + firstPart * 2, dstBase, b2, b2);
                }
            } else {
                ConvertToStereoFloat(cl, (byte*)cl.StagingBuffer, dstBase, writePos, (int)numFramesWritten);
            }

            Volatile.Write(ref h->WriteFrameIndex, writePos + numFramesWritten);
            h->ProducerCallbacks++;
            return S_OK;
        }

        private static void ClearFloats(float* ptr, int count) {
            for (int i = 0; i < count; i++) ptr[i] = 0f;
        }

        private static void ConvertToStereoFloat(AudioClientState cl, byte* src, float* ringDst, long writePos, int frames) {
            int ch = cl.Channels;
            int ba = cl.BlockAlign;
            for (int i = 0; i < frames; i++) {
                int idx = (int)((writePos + i) & RingConstants.RingMask) * 2;
                byte* framePtr = src + i * ba;
                float l = 0f, r = 0f;

                if (cl.IsFloat && cl.BitsPerSample == 32) {
                    float* f = (float*)framePtr;
                    l = f[0];
                    r = (ch >= 2) ? f[1] : l;
                    if (ch >= 3) {
                        float c = f[2] * 0.70710678f;
                        l += c; r += c;
                    }
                } else if (!cl.IsFloat && cl.BitsPerSample == 16) {
                    short* s = (short*)framePtr;
                    l = s[0] * (1.0f / 32768.0f);
                    r = (ch >= 2) ? (s[1] * (1.0f / 32768.0f)) : l;
                } else if (!cl.IsFloat && cl.BitsPerSample == 24) {
                    int s0 = (framePtr[0] << 8) | (framePtr[1] << 16) | (framePtr[2] << 24);
                    l = (s0 >> 8) * (1.0f / 8388608.0f);
                    if (ch >= 2) {
                        int s1 = (framePtr[3] << 8) | (framePtr[4] << 16) | (framePtr[5] << 24);
                        r = (s1 >> 8) * (1.0f / 8388608.0f);
                    } else {
                        r = l;
                    }
                } else if (!cl.IsFloat && cl.BitsPerSample == 32) {
                    int* p32 = (int*)framePtr;
                    l = p32[0] * (1.0f / 2147483648.0f);
                    r = (ch >= 2) ? (p32[1] * (1.0f / 2147483648.0f)) : l;
                }

                ringDst[idx] = l;
                ringDst[idx + 1] = r;
            }
        }
    }
}
