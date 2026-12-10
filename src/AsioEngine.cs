using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using MuseDashASIO.Shared;

namespace MuseDashASIO {
    public enum LatencyProfile {
        UltraLow = 0,
        Low = 1,
        Safe = 2
    }

    public sealed class AsioDriverInfo {
        public string Name;
        public string Description;
        public string Clsid;
        public string DllPath;

        public override string ToString() {
            return string.IsNullOrEmpty(Description) ? Name : Description;
        }
    }

    public sealed class AsioChannelPair {
        public int FirstChannelIndex;
        public string DisplayName;
        public int SampleType;

        public override string ToString() {
            return DisplayName;
        }
    }

    public unsafe sealed class AsioEngine : IDisposable {
        // --- Win32 COM / Timing ---
        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private const uint CLSCTX_INPROC_SERVER = 1;

        // --- ASIO Error Codes ---
        private const int ASE_OK = 0;
        private const int ASE_SUCCESS = 0x3F4847A0;

        // --- ASIO Sample Types ---
        public const int ASIOSTInt16MSB = 0;
        public const int ASIOSTInt24MSB = 1;
        public const int ASIOSTInt32MSB = 2;
        public const int ASIOSTFloat32MSB = 3;
        public const int ASIOSTFloat64MSB = 4;
        public const int ASIOSTInt32MSB16 = 8;
        public const int ASIOSTInt32MSB18 = 9;
        public const int ASIOSTInt32MSB20 = 10;
        public const int ASIOSTInt32MSB24 = 11;
        public const int ASIOSTInt16LSB = 16;
        public const int ASIOSTInt24LSB = 17;
        public const int ASIOSTInt32LSB = 18;
        public const int ASIOSTFloat32LSB = 19;
        public const int ASIOSTFloat64LSB = 20;
        public const int ASIOSTInt32LSB16 = 24;
        public const int ASIOSTInt32LSB18 = 25;
        public const int ASIOSTInt32LSB20 = 26;
        public const int ASIOSTInt32LSB24 = 27;

        // --- ASIO Message Selectors ---
        private const int kAsioSelectorSupported = 1;
        private const int kAsioEngineVersion = 2;
        private const int kAsioResetRequest = 3;
        private const int kAsioBufferSizeChange = 4;
        private const int kAsioResyncRequest = 5;
        private const int kAsioLatenciesChanged = 6;
        private const int kAsioSupportsTimeInfo = 7;
        private const int kAsioSupportsTimeCode = 8;

        // --- ASIO Structs (#pragma pack(4) per Steinberg ASIO SDK 2.3) ---
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct ASIOChannelInfo {
            public int channel;
            public int isInput;
            public int isActive;
            public int channelGroup;
            public int type;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] name;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct ASIOBufferInfo {
            public int isInput;
            public int channelNum;
            public IntPtr buffer0;
            public IntPtr buffer1;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct ASIOCallbacks {
            public IntPtr bufferSwitch;
            public IntPtr sampleRateDidChange;
            public IntPtr asioMessage;
            public IntPtr bufferSwitchTimeInfo;
        }

        // --- IASIO VTable Delegates (x64 unified ABI) ---
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseDel(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int InitDel(IntPtr self, IntPtr sysHandle);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetDriverNameDel(IntPtr self, byte[] name);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDriverVersionDel(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void GetErrorMessageDel(IntPtr self, byte[] msg);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StartDel(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StopDel(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetChannelsDel(IntPtr self, out int numIn, out int numOut);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetLatenciesDel(IntPtr self, out int inLat, out int outLat);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetBufferSizeDel(IntPtr self, out int min, out int max, out int pref, out int gran);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CanSampleRateDel(IntPtr self, double sr);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetSampleRateDel(IntPtr self, out double sr);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetSampleRateDel(IntPtr self, double sr);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetChannelInfoDel(IntPtr self, ref ASIOChannelInfo info);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateBuffersDel(IntPtr self, IntPtr bufferInfos, int numChannels, int bufferSize, IntPtr callbacks);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DisposeBuffersDel(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ControlPanelDel(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutputReadyDel(IntPtr self);

        // --- ASIO Callback Delegates ---
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void BufferSwitchDel(int doubleBufferIndex, int directProcess);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SampleRateDidChangeDel(double sRate);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AsioMessageDel(int selector, int value, IntPtr message, IntPtr opt);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr BufferSwitchTimeInfoDel(IntPtr timeInfo, int doubleBufferIndex, int directProcess);

        // --- State ---
        private IntPtr _pAsio;
        private OutputReadyDel _outputReadyFn;
        private bool _supportsOutputReady;
        private bool _buffersCreated;
        private bool _isRunning;
        private bool _timerPeriodSet;
        private bool _gcModeSaved;

        private IntPtr _bufferInfosMem;
        private IntPtr _callbacksMem;
        private BufferSwitchDel _cbBufferSwitch;
        private SampleRateDidChangeDel _cbSampleRateChanged;
        private AsioMessageDel _cbAsioMessage;
        private BufferSwitchTimeInfoDel _cbBufferSwitchTimeInfo;

        // Active streaming state accessed on real-time ASIO thread (primitive fields only!)
        private SharedAudioRing _ring;
        private IntPtr _outBufL0, _outBufL1, _outBufR0, _outBufR1;
        private int _sampleTypeL;
        private int _sampleTypeR;
        private int _bufferSize;
        private int _sampleRate;
        private int _outputLatency;
        private int _inputLatency;
        private int _minBuf, _maxBuf, _prefBuf, _granBuf;
        private int _numInputs, _numOutputs;
        private string _driverName;
        private int _driverVersion;
        private GCLatencyMode _prevGcMode;
        private LatencyProfile _profile;

        // Playback state owned by the ASIO callback, except while the driver is stopped.
        private bool _playingGameAudio;
        private bool _wasTestTone;
        private int _resyncRequested;
        private int _pendingSampleRate;
        private int _resetRequested;
        private int _latencyUpdateRequested;
        private int _renderIntervalFrames;
        private int _framesSinceRenderSignal;
        private int _sourceRate;
        private int _resamplePhase;
        private int _recoveryFrames;
        private float _lastL, _lastR;
        private volatile int _testToneEnabled;
        private double _testTonePhase;

        public event Action<string> LogMessage;

        internal bool TakeResetRequest() {
            return Interlocked.Exchange(ref _resetRequested, 0) != 0;
        }

        internal void UpdateDriverLatency() {
            if (Interlocked.Exchange(ref _latencyUpdateRequested, 0) == 0 || !_isRunning) return;
            int inputLatency, outputLatency;
            if (Vt<GetLatenciesDel>(_pAsio, 10)(_pAsio, out inputLatency, out outputLatency) == ASE_OK) {
                _inputLatency = inputLatency;
                _outputLatency = outputLatency;
                Volatile.Write(ref _ring.Header->OutputLatencyFrames, outputLatency);
            }
        }

        public bool IsDriverLoaded { get { return _pAsio != IntPtr.Zero; } }
        public bool IsRunning { get { return _isRunning; } }
        public string DriverName { get { return _driverName ?? string.Empty; } }
        public int DriverVersion { get { return _driverVersion; } }
        public int SampleRate { get { return Volatile.Read(ref _sampleRate); } }
        public int BufferSize { get { return _bufferSize; } }
        public int MinBufferSize { get { return _minBuf; } }
        public int MaxBufferSize { get { return _maxBuf; } }
        public int PreferredBufferSize { get { return _prefBuf; } }
        public int BufferGranularity { get { return _granBuf; } }
        public int OutputLatencyFrames { get { return _outputLatency; } }
        public int InputLatencyFrames { get { return _inputLatency; } }
        public int OutputChannelCount { get { return _numOutputs; } }
        public int SampleType { get { return _sampleTypeL; } }

        public bool TestToneEnabled {
            get { return _testToneEnabled != 0; }
            set { _testToneEnabled = value ? 1 : 0; }
        }

        public static List<AsioDriverInfo> EnumerateDrivers() {
            var list = new List<AsioDriverInfo>();
            try {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASIO")) {
                    if (key == null) return list;
                    foreach (string sub in key.GetSubKeyNames()) {
                        using (RegistryKey sk = key.OpenSubKey(sub)) {
                            if (sk == null) continue;
                            string clsid = sk.GetValue("CLSID") as string;
                            string desc = sk.GetValue("Description") as string;
                            if (string.IsNullOrEmpty(clsid)) continue;

                            string dllPath = null;
                            try {
                                using (RegistryKey ck = Registry.ClassesRoot.OpenSubKey(@"CLSID\" + clsid + @"\InprocServer32")) {
                                    if (ck != null) dllPath = ck.GetValue(null) as string;
                                }
                            } catch { }

                            list.Add(new AsioDriverInfo {
                                Name = sub,
                                Description = string.IsNullOrEmpty(desc) ? sub : desc,
                                Clsid = clsid,
                                DllPath = dllPath
                            });
                        }
                    }
                }
            } catch { }
            return list;
        }

        public static string SampleTypeName(int st) {
            switch (st) {
                case ASIOSTInt16MSB: return "Int16MSB";
                case ASIOSTInt24MSB: return "Int24MSB";
                case ASIOSTInt32MSB: return "Int32MSB";
                case ASIOSTFloat32MSB: return "Float32MSB";
                case ASIOSTFloat64MSB: return "Float64MSB";
                case ASIOSTInt32MSB16: return "Int32MSB16";
                case ASIOSTInt32MSB18: return "Int32MSB18";
                case ASIOSTInt32MSB20: return "Int32MSB20";
                case ASIOSTInt32MSB24: return "Int32MSB24";
                case ASIOSTInt16LSB: return "Int16LSB";
                case ASIOSTInt24LSB: return "Int24LSB";
                case ASIOSTInt32LSB: return "Int32LSB";
                case ASIOSTFloat32LSB: return "Float32LSB";
                case ASIOSTFloat64LSB: return "Float64LSB";
                case ASIOSTInt32LSB16: return "Int32LSB16";
                case ASIOSTInt32LSB18: return "Int32LSB18";
                case ASIOSTInt32LSB20: return "Int32LSB20";
                case ASIOSTInt32LSB24: return "Int32LSB24";
                default: return "Type(" + st + ")";
            }
        }

        private static T Vt<T>(IntPtr obj, int slot) where T : class {
            IntPtr vtbl = Marshal.ReadIntPtr(obj);
            IntPtr fn = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer(fn, typeof(T)) as T;
        }

        private void EmitLog(string msg) {
            Action<string> cb = LogMessage;
            if (cb != null) cb(msg);
        }

        public List<AsioChannelPair> OpenDriver(AsioDriverInfo info, IntPtr hwnd) {
            CloseDriver();
            if (info == null) throw new ArgumentNullException("info");

            Guid clsid = new Guid(info.Clsid);
            IntPtr pAsio;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref clsid, out pAsio);
            if (hr != 0 || pAsio == IntPtr.Zero) {
                throw new InvalidOperationException(string.Format(
                    "无法加载 ASIO COM 驱动 [{0}] (HRESULT=0x{1:X8})。请确认 64 位 ASIO 驱动已正确安装。",
                    info.Description, hr));
            }
            _pAsio = pAsio;

            int ok = Vt<InitDel>(_pAsio, 3)(_pAsio, hwnd);
            if (ok == 0) {
                string errMsg = GetLastDriverError();
                CloseDriver();
                throw new InvalidOperationException(string.Format(
                    "ASIO 驱动 [{0}] 初始化失败: {1} (请确认音频设备已连接、开机且未被其他独占程序占用)",
                    info.Description, string.IsNullOrEmpty(errMsg) ? "init() 返回 0" : errMsg));
            }

            byte[] nameBuf = new byte[64];
            Vt<GetDriverNameDel>(_pAsio, 4)(_pAsio, nameBuf);
            _driverName = Encoding.ASCII.GetString(nameBuf).Split('\0')[0];
            _driverVersion = Vt<GetDriverVersionDel>(_pAsio, 5)(_pAsio);

            int err = Vt<GetChannelsDel>(_pAsio, 9)(_pAsio, out _numInputs, out _numOutputs);
            if (err != ASE_OK || _numOutputs < 2) {
                string errMsg = GetLastDriverError();
                CloseDriver();
                throw new InvalidOperationException(string.Format(
                    "获取 ASIO 通道失败 (err={0}, out={1}): {2}", err, _numOutputs, errMsg));
            }

            err = Vt<GetBufferSizeDel>(_pAsio, 11)(_pAsio, out _minBuf, out _maxBuf, out _prefBuf, out _granBuf);
            if (err != ASE_OK) {
                CloseDriver();
                throw new InvalidOperationException("获取 ASIO 缓冲区大小失败 (err=" + err + ")");
            }
            if (_prefBuf <= 0) _prefBuf = (_minBuf > 0) ? _minBuf : 256;
            _bufferSize = _prefBuf;

            double sr;
            err = Vt<GetSampleRateDel>(_pAsio, 13)(_pAsio, out sr);
            _sampleRate = (err == ASE_OK && sr >= 8000 && sr <= 384000) ? (int)Math.Round(sr) : 48000;

            var pairs = new List<AsioChannelPair>();
            var names = new List<string>();
            var types = new List<int>();
            var getChInfo = Vt<GetChannelInfoDel>(_pAsio, 18);
            for (int i = 0; i < _numOutputs; i++) {
                var ci = new ASIOChannelInfo { channel = i, isInput = 0, name = new byte[32] };
                if (getChInfo(_pAsio, ref ci) == ASE_OK) {
                    string cn = Encoding.ASCII.GetString(ci.name).Split('\0')[0].Trim();
                    names.Add(string.IsNullOrEmpty(cn) ? ("Out " + (i + 1)) : cn);
                    types.Add(ci.type);
                } else {
                    names.Add("Out " + (i + 1));
                    types.Add(ASIOSTInt32LSB);
                }
            }
            _sampleTypeL = types[0];
            _sampleTypeR = types.Count > 1 ? types[1] : types[0];

            for (int i = 0; i + 1 < _numOutputs; i += 2) {
                pairs.Add(new AsioChannelPair {
                    FirstChannelIndex = i,
                    DisplayName = string.Format("Ch {0}-{1}: {2} / {3}", i + 1, i + 2, names[i], names[i + 1]),
                    SampleType = types[i]
                });
            }

            EmitLog(string.Format("ASIO 已打开: {0} (v{1}) | {2}Hz | 缓冲 {3} (范围 {4}-{5}, 步进 {6}) | 输出通道 {7} | 格式 {8}",
                _driverName, _driverVersion, _sampleRate, _prefBuf, _minBuf, _maxBuf, _granBuf, _numOutputs, SampleTypeName(_sampleTypeL)));
            return pairs;
        }

        public List<int> GetSupportedBufferSizes() {
            return BuildSupportedBufferSizes(_minBuf, _maxBuf, _prefBuf, _granBuf);
        }

        public static List<int> BuildSupportedBufferSizes(int minBuf, int maxBuf, int prefBuf, int granBuf) {
            var set = new SortedSet<int>();
            int upper = Math.Min(maxBuf, RingConstants.RingCapacityFrames / 4);
            if (minBuf <= 0 || minBuf > upper) return new List<int>();
            if (prefBuf >= minBuf && prefBuf <= upper) set.Add(prefBuf);

            if (granBuf == -1) {
                int v = minBuf;
                while (v > 0 && v <= upper) {
                    set.Add(v);
                    if (v > upper / 2) break;
                    v <<= 1;
                }
            } else if (granBuf > 0) {
                long steps = (long)(upper - minBuf) / granBuf;
                if (steps <= 24) {
                    for (int v = minBuf; v <= upper; v += granBuf) {
                        set.Add(v);
                        if (upper - v < granBuf) break;
                    }
                } else {
                    int[] presets = new int[] {
                        16, 24, 32, 48, 64, 80, 96, 128, 160, 192,
                        256, 320, 384, 512, 768, 1024, 1536, 2048, 4096
                    };
                    set.Add(minBuf);
                    int maxGrid = minBuf + (int)steps * granBuf;
                    if (maxGrid <= upper) set.Add(maxGrid);
                    foreach (int p in presets) {
                        if (p >= minBuf && p <= upper && ((p - minBuf) % granBuf) == 0) {
                            set.Add(p);
                        }
                    }
                }
            } else {
                int[] presets = new int[] {
                    16, 32, 48, 64, 96, 128, 192, 256, 384, 512, 1024, 2048, 4096
                };
                set.Add(minBuf);
                set.Add(upper);
                foreach (int p in presets) {
                    if (p >= minBuf && p <= upper) set.Add(p);
                }
            }

            return new List<int>(set);
        }

        public static int ResolveBufferSize(int requested, int minBuf, int maxBuf, int prefBuf, int granBuf) {
            int upper = Math.Min(maxBuf, RingConstants.RingCapacityFrames / 4);
            if (minBuf <= 0 || minBuf > upper) return 0;
            if (requested <= 0) return prefBuf >= minBuf && prefBuf <= upper ? prefBuf : minBuf;
            if (minBuf == upper) return minBuf;

            int clamped = Math.Max(minBuf, Math.Min(upper, requested));

            if (granBuf == -1) {
                List<int> valid = BuildSupportedBufferSizes(minBuf, upper, prefBuf, -1);
                int best = valid[0];
                int bestDist = Math.Abs(best - clamped);
                for (int i = 1; i < valid.Count; i++) {
                    int dist = Math.Abs(valid[i] - clamped);
                    if (dist < bestDist) {
                        best = valid[i];
                        bestDist = dist;
                    }
                }
                return best;
            }

            if (granBuf > 0) {
                int step = (int)Math.Round((double)(clamped - minBuf) / granBuf);
                int snapped = minBuf + step * granBuf;
                if (snapped > upper) snapped -= granBuf;
                if (snapped < minBuf) snapped = minBuf;
                return snapped;
            }

            return clamped;
        }

        public string GetLastDriverError() {
            if (_pAsio == IntPtr.Zero) return string.Empty;
            try {
                byte[] buf = new byte[256];
                Vt<GetErrorMessageDel>(_pAsio, 6)(_pAsio, buf);
                return Encoding.ASCII.GetString(buf).Split('\0')[0].Trim();
            } catch {
                return string.Empty;
            }
        }

        public void OpenControlPanel() {
            if (_pAsio == IntPtr.Zero) throw new InvalidOperationException("请先选择并打开一个 ASIO 驱动。");
            int err = Vt<ControlPanelDel>(_pAsio, 21)(_pAsio);
            EmitLog("已请求打开 ASIO 控制面板 (返回 " + err + ")");
        }

        public void Start(int requestedSampleRate, int requestedBufferSize, int firstOutputChannel, LatencyProfile profile, SharedAudioRing ring) {
            if (_pAsio == IntPtr.Zero) throw new InvalidOperationException("ASIO 驱动尚未打开。");
            if (ring == null || !ring.IsValid) throw new ArgumentNullException("ring");

            Stop();
            _ring = ring;
            try {
                StartDriver(requestedSampleRate, requestedBufferSize, firstOutputChannel, profile);
            } catch {
                Stop();
                throw;
            }
        }

        private void StartDriver(int requestedSampleRate, int requestedBufferSize, int firstOutputChannel, LatencyProfile profile) {
            // Optional sample rate switch
            if (requestedSampleRate > 0) {
                double curSr;
                Vt<GetSampleRateDel>(_pAsio, 13)(_pAsio, out curSr);
                if (Math.Abs(curSr - requestedSampleRate) > 1.0) {
                    int canErr = Vt<CanSampleRateDel>(_pAsio, 12)(_pAsio, (double)requestedSampleRate);
                    if (canErr == ASE_OK) {
                        int setErr = Vt<SetSampleRateDel>(_pAsio, 14)(_pAsio, (double)requestedSampleRate);
                        if (setErr == ASE_OK) {
                            EmitLog("已切换 ASIO 采样率 -> " + requestedSampleRate + " Hz");
                        } else {
                            EmitLog("切换采样率失败 (err=" + setErr + ")，将保持驱动当前采样率");
                        }
                    } else {
                        EmitLog("驱动不支持采样率 " + requestedSampleRate + " Hz，将保持驱动当前采样率");
                    }
                }
            }

            // Re-read actual sample rate & buffer size
            double actualSr;
            if (Vt<GetSampleRateDel>(_pAsio, 13)(_pAsio, out actualSr) != ASE_OK ||
                !(actualSr >= 8000 && actualSr <= 384000))
                throw new InvalidOperationException("无法确定 ASIO 设备的实际采样率。");
            _sampleRate = (int)Math.Round(actualSr);
            int err = Vt<GetBufferSizeDel>(_pAsio, 11)(_pAsio, out _minBuf, out _maxBuf, out _prefBuf, out _granBuf);
            int fallbackBuf = ResolveBufferSize(0, _minBuf, _maxBuf, _prefBuf, _granBuf);
            _bufferSize = ResolveBufferSize(requestedBufferSize, _minBuf, _maxBuf, _prefBuf, _granBuf);
            if (err != ASE_OK || _bufferSize <= 0 || _bufferSize > _maxBuf ||
                _bufferSize > RingConstants.RingCapacityFrames / 4)
                throw new InvalidOperationException("ASIO 驱动报告了无效或超出桥接范围的缓冲区大小。");

            if (requestedBufferSize > 0) {
                if (_minBuf > 0 && _minBuf >= _maxBuf && requestedBufferSize != _bufferSize) {
                    EmitLog(string.Format("当前 ASIO 驱动锁定缓冲为 {0} smp（请求 {1} smp 需在驱动控制面板修改）",
                        _bufferSize, requestedBufferSize));
                } else if (_bufferSize != requestedBufferSize) {
                    EmitLog(string.Format("缓冲大小 {0} smp 已按驱动步进对齐为 {1} smp (范围 {2}-{3})",
                        requestedBufferSize, _bufferSize, _minBuf, _maxBuf));
                }
            }

            var h = _ring.Header;
            if (!FitsActiveStream(h, _sampleRate))
                throw new InvalidOperationException("当前游戏音频缓冲无法容纳新的 ASIO 缓冲。请关闭游戏，再从桥接器重新启动。");

            if (firstOutputChannel < 0 || firstOutputChannel >= _numOutputs - 1) firstOutputChannel = 0;

            // Allocate ASIOBufferInfo[2]
            int biSize = Marshal.SizeOf(typeof(ASIOBufferInfo));
            _bufferInfosMem = Marshal.AllocHGlobal(biSize * 2);
            var biL = new ASIOBufferInfo { isInput = 0, channelNum = firstOutputChannel, buffer0 = IntPtr.Zero, buffer1 = IntPtr.Zero };
            var biR = new ASIOBufferInfo { isInput = 0, channelNum = firstOutputChannel + 1, buffer0 = IntPtr.Zero, buffer1 = IntPtr.Zero };
            Marshal.StructureToPtr(biL, _bufferInfosMem, false);
            Marshal.StructureToPtr(biR, IntPtr.Add(_bufferInfosMem, biSize), false);

            // Prepare & pre-JIT callbacks before handing pointers to real-time driver!
            _cbBufferSwitch = new BufferSwitchDel(OnBufferSwitch);
            _cbSampleRateChanged = new SampleRateDidChangeDel(OnSampleRateDidChange);
            _cbAsioMessage = new AsioMessageDel(OnAsioMessage);
            _cbBufferSwitchTimeInfo = new BufferSwitchTimeInfoDel(OnBufferSwitchTimeInfo);
            RuntimeHelpers.PrepareDelegate(_cbBufferSwitch);
            RuntimeHelpers.PrepareDelegate(_cbBufferSwitchTimeInfo);
            RuntimeHelpers.PrepareDelegate(_cbAsioMessage);

            var cbs = new ASIOCallbacks {
                bufferSwitch = Marshal.GetFunctionPointerForDelegate(_cbBufferSwitch),
                sampleRateDidChange = Marshal.GetFunctionPointerForDelegate(_cbSampleRateChanged),
                asioMessage = Marshal.GetFunctionPointerForDelegate(_cbAsioMessage),
                bufferSwitchTimeInfo = Marshal.GetFunctionPointerForDelegate(_cbBufferSwitchTimeInfo)
            };
            _callbacksMem = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ASIOCallbacks)));
            Marshal.StructureToPtr(cbs, _callbacksMem, false);

            err = Vt<CreateBuffersDel>(_pAsio, 19)(_pAsio, _bufferInfosMem, 2, _bufferSize, _callbacksMem);
            if (err != ASE_OK && requestedBufferSize > 0 && fallbackBuf > 0 && fallbackBuf != _bufferSize) {
                EmitLog(string.Format("ASIO 驱动拒绝缓冲大小 {0} smp (err={1})，已自动回退至驱动默认 {2} smp",
                    _bufferSize, err, fallbackBuf));
                _bufferSize = fallbackBuf;
                if (!FitsActiveStream(h, _sampleRate))
                    throw new InvalidOperationException("当前游戏音频缓冲无法容纳驱动默认缓冲。请关闭游戏，再从桥接器重新启动。");
                // A failed createBuffers call can leave output pointers partially populated.
                Marshal.StructureToPtr(biL, _bufferInfosMem, false);
                Marshal.StructureToPtr(biR, IntPtr.Add(_bufferInfosMem, biSize), false);
                err = Vt<CreateBuffersDel>(_pAsio, 19)(_pAsio, _bufferInfosMem, 2, _bufferSize, _callbacksMem);
            }
            if (err != ASE_OK) {
                throw new InvalidOperationException("ASIO createBuffers 失败 (err=" + err + "): " + GetLastDriverError());
            }
            _buffersCreated = true;

            // Read DMA buffer pointers populated by driver
            biL = (ASIOBufferInfo)Marshal.PtrToStructure(_bufferInfosMem, typeof(ASIOBufferInfo));
            biR = (ASIOBufferInfo)Marshal.PtrToStructure(IntPtr.Add(_bufferInfosMem, biSize), typeof(ASIOBufferInfo));
            _outBufL0 = biL.buffer0;
            _outBufL1 = biL.buffer1;
            _outBufR0 = biR.buffer0;
            _outBufR1 = biR.buffer1;

            // Refresh channel sample types after createBuffers
            var getChInfo = Vt<GetChannelInfoDel>(_pAsio, 18);
            var ciL = new ASIOChannelInfo { channel = firstOutputChannel, isInput = 0, name = new byte[32] };
            var ciR = new ASIOChannelInfo { channel = firstOutputChannel + 1, isInput = 0, name = new byte[32] };
            if (getChInfo(_pAsio, ref ciL) != ASE_OK || getChInfo(_pAsio, ref ciR) != ASE_OK)
                throw new InvalidOperationException("无法取得所选 ASIO 输出通道的采样格式。");
            _sampleTypeL = ciL.type;
            _sampleTypeR = ciR.type;
            if (SampleSize(_sampleTypeL) == 0 || SampleSize(_sampleTypeR) == 0)
                throw new InvalidOperationException("当前 ASIO 输出格式不受支持：" +
                    SampleTypeName(_sampleTypeL) + " / " + SampleTypeName(_sampleTypeR));
            if (_outBufL0 == IntPtr.Zero || _outBufL1 == IntPtr.Zero ||
                _outBufR0 == IntPtr.Zero || _outBufR1 == IntPtr.Zero)
                throw new InvalidOperationException("ASIO 驱动未提供完整的双缓冲。");
            WriteSilence(_outBufL0, _sampleTypeL, _bufferSize);
            WriteSilence(_outBufL1, _sampleTypeL, _bufferSize);
            WriteSilence(_outBufR0, _sampleTypeR, _bufferSize);
            WriteSilence(_outBufR1, _sampleTypeR, _bufferSize);

            // Latencies & outputReady probe
            if (Vt<GetLatenciesDel>(_pAsio, 10)(_pAsio, out _inputLatency, out _outputLatency) != ASE_OK) {
                _inputLatency = _bufferSize;
                _outputLatency = _bufferSize;
            }
            _outputReadyFn = Vt<OutputReadyDel>(_pAsio, 23);
            RuntimeHelpers.PrepareDelegate(_outputReadyFn);
            _supportsOutputReady = (_outputReadyFn(_pAsio) == ASE_OK);

            // Publish config into shared memory BEFORE starting ASIO
            _profile = profile;
            h->Channels = 2;
            h->AsioBufferFrames = _bufferSize;
            h->OutputSampleType = _sampleTypeL;
            h->OutputLatencyFrames = _outputLatency;
            PublishTiming(h, _sampleRate);
            _ring.DiscardQueuedAudio();
            _playingGameAudio = false;
            _wasTestTone = false;
            _resyncRequested = 0;
            _pendingSampleRate = 0;
            _framesSinceRenderSignal = 0;
            _sourceRate = 0;
            _resamplePhase = 0;
            _recoveryFrames = 0;
            _lastL = 0f;
            _lastR = 0f;
            Volatile.Write(ref h->HostReady, 1);

            // Boost timer resolution & GC low-latency mode
            bool backgroundTimer = AudioTimerResolution.TryHonorInBackground();
            _timerPeriodSet = (timeBeginPeriod(1) == 0);
            _prevGcMode = GCSettings.LatencyMode;
            _gcModeSaved = true;
            try { GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency; } catch { }

            Volatile.Write(ref h->HostAsioRunning, 1);
            _isRunning = true;
            err = Vt<StartDel>(_pAsio, 7)(_pAsio);
            if (err != ASE_OK) {
                throw new InvalidOperationException("ASIO start() 失败 (err=" + err + "): " + GetLastDriverError());
            }

            EmitLog(string.Format("ASIO 已启动: {0}Hz | 缓冲 {1} 采样 ({2:F2} ms) | 驱动输出延迟 {3} 采样 ({4:F2} ms) | 格式 {5} | outputReady={6}",
                _sampleRate, _bufferSize, _bufferSize * 1000.0 / _sampleRate,
                _outputLatency, _outputLatency * 1000.0 / _sampleRate,
                SampleTypeName(_sampleTypeL), _supportsOutputReady));
            if (backgroundTimer && _timerPeriodSet) EmitLog("ASIO 桥接器已请求在后台保留 1 ms 计时精度。");
        }

        public void Stop() {
            if (_isRunning && _pAsio != IntPtr.Zero) {
                try { Vt<StopDel>(_pAsio, 8)(_pAsio); } catch { }
            }
            if (_ring != null && _ring.IsValid) {
                Volatile.Write(ref _ring.Header->HostAsioRunning, 0);
                Volatile.Write(ref _ring.Header->HostReady, 0);
            }
            _isRunning = false;
            CleanupBuffersOnly();
            Interlocked.Exchange(ref _resetRequested, 0);
            Interlocked.Exchange(ref _latencyUpdateRequested, 0);

            if (_timerPeriodSet) {
                timeEndPeriod(1);
                _timerPeriodSet = false;
            }
            if (_gcModeSaved) {
                try { GCSettings.LatencyMode = _prevGcMode; } catch { }
                _gcModeSaved = false;
            }
        }

        private void CleanupBuffersOnly() {
            if (_buffersCreated && _pAsio != IntPtr.Zero) {
                try { Vt<DisposeBuffersDel>(_pAsio, 20)(_pAsio); } catch { }
            }
            _buffersCreated = false;
            _outBufL0 = _outBufL1 = _outBufR0 = _outBufR1 = IntPtr.Zero;
            _supportsOutputReady = false;
            _outputReadyFn = null;

            if (_bufferInfosMem != IntPtr.Zero) {
                Marshal.FreeHGlobal(_bufferInfosMem);
                _bufferInfosMem = IntPtr.Zero;
            }
            if (_callbacksMem != IntPtr.Zero) {
                Marshal.FreeHGlobal(_callbacksMem);
                _callbacksMem = IntPtr.Zero;
            }
        }

        public void CloseDriver() {
            Stop();
            if (_pAsio != IntPtr.Zero) {
                try { Vt<ReleaseDel>(_pAsio, 2)(_pAsio); } catch { }
                _pAsio = IntPtr.Zero;
            }
        }

        public void Dispose() {
            CloseDriver();
        }

        // =========================================================================
        // REAL-TIME ASIO CALLBACKS (ZERO MANAGED ALLOCATIONS!)
        // =========================================================================
        private IntPtr OnBufferSwitchTimeInfo(IntPtr timeInfo, int doubleBufferIndex, int directProcess) {
            OnBufferSwitch(doubleBufferIndex, directProcess);
            return timeInfo;
        }

        private void OnSampleRateDidChange(double sRate) {
            if (!(sRate >= 8000 && sRate <= 384000)) return;
            Volatile.Write(ref _pendingSampleRate, (int)Math.Round(sRate));
        }

        private bool FitsActiveStream(SharedRingHeader* h, int sampleRate) {
            if (Volatile.Read(ref h->StreamActive) == 0) return true;
            int gameRate = h->GameRequestedSampleRate;
            return gameRate <= 0 ||
                SharedAudioRing.MaxRequiredSourceFrames(_bufferSize, gameRate, sampleRate) <= h->ActiveWasapiBufferFrames;
        }

        private void PublishTiming(SharedRingHeader* h, int sampleRate) {
            int periodMs, bufferMs, blocks;
            switch (_profile) {
                case LatencyProfile.UltraLow: periodMs = 2; bufferMs = 4; blocks = 2; break;
                case LatencyProfile.Safe: periodMs = 5; bufferMs = 16; blocks = 4; break;
                default: periodMs = 3; bufferMs = 8; blocks = 3; break;
            }
            int asioPeriod = (int)(((long)_bufferSize * 10000000 + sampleRate - 1) / sampleRate);
            int minBuffer = Math.Max(_bufferSize * blocks, (sampleRate * bufferMs + 999) / 1000);
            int refillMs = _profile == LatencyProfile.UltraLow ? periodMs : periodMs * 2;
            int cushion = Math.Max(_bufferSize * 2, _bufferSize + (sampleRate * refillMs + 999) / 1000);
            if (_profile == LatencyProfile.Safe) cushion = Math.Max(cushion, (sampleRate * 12 + 999) / 1000);
            _renderIntervalFrames = Math.Max(_bufferSize, (sampleRate * periodMs + 999) / 1000);
            Volatile.Write(ref h->TargetPrebufferFrames, Math.Min(cushion, minBuffer));
            Volatile.Write(ref h->VirtualWasapiBufferFrames, minBuffer);
            Volatile.Write(ref h->DevicePeriodHns, Math.Max(asioPeriod, periodMs * 10000));
            Volatile.Write(ref h->SampleRate, sampleRate);
        }

        private int OnAsioMessage(int selector, int value, IntPtr message, IntPtr opt) {
            switch (selector) {
                case kAsioSelectorSupported:
                    if (value == kAsioEngineVersion || value == kAsioResetRequest ||
                        value == kAsioBufferSizeChange || value == kAsioResyncRequest ||
                        value == kAsioLatenciesChanged || value == kAsioSupportsTimeInfo) {
                        return 1;
                    }
                    return 0;
                case kAsioEngineVersion:
                    return 2;
                case kAsioResetRequest:
                case kAsioBufferSizeChange:
                    Volatile.Write(ref _resetRequested, 1);
                    return 1;
                case kAsioResyncRequest:
                    Volatile.Write(ref _resyncRequested, 1);
                    return 1;
                case kAsioLatenciesChanged:
                    Volatile.Write(ref _latencyUpdateRequested, 1);
                    return 1;
                case kAsioSupportsTimeInfo:
                    return 1;
                case kAsioSupportsTimeCode:
                    return 0;
                default:
                    return 0;
            }
        }

        private void OnBufferSwitch(int doubleBufferIndex, int directProcess) {
            if ((uint)doubleBufferIndex > 1) return;
            IntPtr ptrL = doubleBufferIndex == 0 ? _outBufL0 : _outBufL1;
            IntPtr ptrR = doubleBufferIndex == 0 ? _outBufR0 : _outBufR1;
            int frames = _bufferSize;
            if (ptrL == IntPtr.Zero || ptrR == IntPtr.Zero || frames <= 0) return;

            var ring = _ring;
            var h = ring.Header;
            bool resync = Interlocked.Exchange(ref _resyncRequested, 0) != 0;
            int sampleRate = SampleRate;
            int pendingRate = Interlocked.Exchange(ref _pendingSampleRate, 0);
            if (pendingRate > 0 && pendingRate != sampleRate) {
                sampleRate = pendingRate;
                PublishTiming(h, sampleRate);
                _framesSinceRenderSignal = 0;
                Volatile.Write(ref _sampleRate, sampleRate);
                resync = true;
                if (!FitsActiveStream(h, sampleRate)) Volatile.Write(ref _resetRequested, 1);
            }

            bool underrun = RenderBuffer(ring, ptrL, ptrR, frames, sampleRate, _sampleTypeL, _sampleTypeR, resync);
            if (_supportsOutputReady) _outputReadyFn(_pAsio);
            if (Volatile.Read(ref h->StreamActive) == 0 || Volatile.Read(ref h->EventDriven) == 0) {
                _framesSinceRenderSignal = 0;
                return;
            }
            // Tiny ASIO blocks can arrive thousands of times per second. Wake the game
            // at its advertised WASAPI period, with an immediate wake after starvation.
            _framesSinceRenderSignal += frames;
            if (underrun || _framesSinceRenderSignal >= _renderIntervalFrames) {
                _framesSinceRenderSignal = underrun ? 0 : _framesSinceRenderSignal - _renderIntervalFrames;
                ring.SignalRenderEvent();
            }
        }

        internal bool RenderBuffer(SharedAudioRing ring, IntPtr ptrL, IntPtr ptrR, int frames,
            int sampleRate, int sampleTypeL, int sampleTypeR, bool resync) {
            var h = ring.Header;
            bool streamActive = Volatile.Read(ref h->StreamActive) != 0;
            long previousRead = h->ReadFrameIndex;
            long readPos = Math.Max(previousRead, Volatile.Read(ref h->DiscardBeforeFrame));
            int gameRate = h->GameRequestedSampleRate;
            if (gameRate <= 0) gameRate = sampleRate;
            if (!streamActive || readPos != previousRead || resync || gameRate != _sourceRate) {
                _playingGameAudio = false;
                _sourceRate = gameRate;
                _resamplePhase = 0;
                _recoveryFrames = 0;
            }

            int phase = _resamplePhase;
            int needed = SharedAudioRing.RequiredSourceFrames(frames, gameRate, sampleRate, phase);
            long available = Volatile.Read(ref h->WriteFrameIndex) - readPos;

            bool wasPlaying = _playingGameAudio;
            int prebuffer = (int)(((long)h->TargetPrebufferFrames * gameRate + sampleRate - 1) / sampleRate);
            int capacity = h->ActiveWasapiBufferFrames;
            int threshold = wasPlaying ? needed : Math.Max(needed, Math.Min(prebuffer + _recoveryFrames, capacity));
            int gameFrames = 0;
            bool underrun = false;
            if (streamActive && available >= threshold) {
                gameFrames = frames;
            } else if (streamActive && wasPlaying) {
                // Play the usable prefix, then refill with one more hardware period of headroom.
                gameFrames = AvailableOutputFrames(frames, available, gameRate, sampleRate, phase);
                _recoveryFrames = Math.Min(Math.Max(0, capacity - prebuffer), _recoveryFrames + needed);
                Interlocked.Increment(ref h->UnderrunCount);
                underrun = true;
            }
            _playingGameAudio = gameFrames == frames;

            float vol = h->Mute != 0 ? 0f : h->MasterVolume;
            if (!(vol > 0f)) vol = 0f;
            if (vol > 2f) vol = 2f;
            bool softClip = h->SoftClip != 0;
            bool testTone = TestToneEnabled;
            int fadeFrames = Math.Min(32, frames);
            int fadeOutFrames = gameFrames < frames ? Math.Min(32, gameFrames) : 0;
            bool fadeIn = testTone ? !_wasTestTone : !wasPlaying || _wasTestTone;
            float tailL = _lastL, tailR = _lastR;
            float peakL = 0f, peakR = 0f;
            double tonePhase = _testTonePhase;
            double phaseInc = 2.0 * Math.PI * 440.0 / sampleRate;
            float* samples = ring.AudioSamples;

            if ((gameFrames == 0 && !testTone && tailL == 0f && tailR == 0f) || vol == 0f) {
                WriteSilence(ptrL, sampleTypeL, frames);
                WriteSilence(ptrR, sampleTypeR, frames);
                _lastL = _lastR = 0f;
            } else {
                int offset = 0;
                int samplePhase = phase;
                for (int i = 0; i < frames; i++) {
                    float l, r;
                    if (testTone) {
                        l = r = (float)(Math.Sin(tonePhase) * (0.22f * vol));
                        tonePhase += phaseInc;
                        if (tonePhase >= 2.0 * Math.PI) tonePhase -= 2.0 * Math.PI;
                    } else if (i < gameFrames) {
                        int index = (int)((readPos + offset) & RingConstants.RingMask) * 2;
                        l = samples[index];
                        r = samples[index + 1];
                        if (gameRate == sampleRate) {
                            offset++;
                        } else {
                            if (samplePhase != 0) {
                                float mix = samplePhase / (float)sampleRate;
                                int next = (index + 2) & (RingConstants.RingMask * 2 + 1);
                                l += (samples[next] - l) * mix;
                                r += (samples[next + 1] - r) * mix;
                            }
                            samplePhase += gameRate;
                            int step = samplePhase / sampleRate;
                            offset += step;
                            samplePhase -= step * sampleRate;
                        }
                        l = LimitSample(l * vol, softClip);
                        r = LimitSample(r * vol, softClip);
                    } else if (gameFrames == 0) {
                        float gain = i < fadeFrames ? (fadeFrames - i - 1) / (float)fadeFrames : 0f;
                        l = tailL * gain;
                        r = tailR * gain;
                    } else {
                        l = r = 0f;
                    }

                    if ((i < gameFrames || testTone) && fadeIn && i < fadeFrames) {
                        float gain = (i + 1) / (float)fadeFrames;
                        l = tailL * (1f - gain) + l * gain;
                        r = tailR * (1f - gain) + r * gain;
                    }
                    if (!testTone && i < gameFrames && i >= gameFrames - fadeOutFrames) {
                        float gain = (gameFrames - i - 1) / (float)fadeOutFrames;
                        l *= gain;
                        r *= gain;
                    }
                    WriteSample(ptrL, sampleTypeL, i, l);
                    WriteSample(ptrR, sampleTypeR, i, r);
                    peakL = Math.Max(peakL, Math.Abs(l));
                    peakR = Math.Max(peakR, Math.Abs(r));
                    _lastL = l;
                    _lastR = r;
                }
            }

            long nextPosition = phase + (long)gameFrames * gameRate;
            readPos += nextPosition / sampleRate;
            _resamplePhase = (int)(nextPosition % sampleRate);
            Volatile.Write(ref h->ReadFrameIndex, readPos);
            _testTonePhase = tonePhase;
            _wasTestTone = testTone;
            h->PeakL = peakL;
            h->PeakR = peakR;
            Volatile.Write(ref h->ConsumerCallbacks, h->ConsumerCallbacks + 1);
            return underrun;
        }

        private static int AvailableOutputFrames(int frames, long available, int gameRate, int sampleRate, int phase) {
            int low = 0, high = frames - 1;
            while (low < high) {
                int mid = (low + high + 1) / 2;
                if (SharedAudioRing.RequiredSourceFrames(mid, gameRate, sampleRate, phase) <= available)
                    low = mid;
                else
                    high = mid - 1;
            }
            return low;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float LimitSample(float x, bool softClip) {
            if (float.IsNaN(x) || float.IsInfinity(x)) return 0f;
            if (softClip) {
                // Compress peaks smoothly while leaving samples below the knee unchanged.
                if (x > 0.85f) {
                    float over = (x - 0.85f) / 0.15f;
                    x = 0.85f + 0.15f * (over / (1.0f + over));
                } else if (x < -0.85f) {
                    float over = (-x - 0.85f) / 0.15f;
                    x = -0.85f - 0.15f * (over / (1.0f + over));
                }
            }
            if (x > 1.0f) return 1.0f;
            if (x < -1.0f) return -1.0f;
            return x;
        }

        public static void WriteSilence(IntPtr buf, int sampleType, int frames) {
            byte* p = (byte*)buf;
            int total = frames * SampleSize(sampleType);
            for (int i = 0; i < total; i++) p[i] = 0;
        }

        private static int SampleSize(int sampleType) {
            switch (sampleType) {
                case ASIOSTInt16LSB: case ASIOSTInt16MSB: return 2;
                case ASIOSTInt24LSB: case ASIOSTInt24MSB: return 3;
                case ASIOSTFloat64LSB: case ASIOSTFloat64MSB: return 8;
                case ASIOSTInt32MSB: case ASIOSTFloat32MSB:
                case ASIOSTInt32LSB: case ASIOSTFloat32LSB:
                case ASIOSTInt32MSB16: case ASIOSTInt32MSB18: case ASIOSTInt32MSB20: case ASIOSTInt32MSB24:
                case ASIOSTInt32LSB16: case ASIOSTInt32LSB18: case ASIOSTInt32LSB20: case ASIOSTInt32LSB24: return 4;
                default: return 0;
            }
        }

        private static void WriteBigEndian(byte* dest, ulong bits, int size) {
            for (int i = size - 1; i >= 0; i--) {
                dest[i] = (byte)bits;
                bits >>= 8;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void WriteSample(IntPtr buf, int sampleType, int index, float s) {
            switch (sampleType) {
                case ASIOSTInt32LSB: {
                    double d = s * 2147483647.0;
                    if (d > 2147483647.0) d = 2147483647.0;
                    else if (d < -2147483648.0) d = -2147483648.0;
                    ((int*)buf)[index] = (int)d;
                    break;
                }
                case ASIOSTInt24LSB: {
                    int v = (int)(s * 8388607.0f);
                    if (v > 8388607) v = 8388607;
                    else if (v < -8388608) v = -8388608;
                    byte* p = (byte*)buf + index * 3;
                    p[0] = (byte)(v & 0xFF);
                    p[1] = (byte)((v >> 8) & 0xFF);
                    p[2] = (byte)((v >> 16) & 0xFF);
                    break;
                }
                case ASIOSTInt16LSB: {
                    int v = (int)(s * 32767.0f);
                    if (v > 32767) v = 32767;
                    else if (v < -32768) v = -32768;
                    ((short*)buf)[index] = (short)v;
                    break;
                }
                case ASIOSTFloat32LSB: {
                    ((float*)buf)[index] = s;
                    break;
                }
                case ASIOSTFloat64LSB: {
                    ((double*)buf)[index] = (double)s;
                    break;
                }
                case ASIOSTFloat32MSB:
                    WriteBigEndian((byte*)buf + index * 4, *(uint*)&s, 4);
                    break;
                case ASIOSTFloat64MSB: {
                    double d = s;
                    WriteBigEndian((byte*)buf + index * 8, *(ulong*)&d, 8);
                    break;
                }
                case ASIOSTInt32LSB24: {
                    int v = (int)(s * 8388607.0f);
                    if (v > 8388607) v = 8388607;
                    else if (v < -8388608) v = -8388608;
                    ((int*)buf)[index] = v;
                    break;
                }
                case ASIOSTInt32LSB20: {
                    int v = (int)(s * 524287.0f);
                    if (v > 524287) v = 524287;
                    else if (v < -524288) v = -524288;
                    ((int*)buf)[index] = v;
                    break;
                }
                case ASIOSTInt32LSB18: {
                    int v = (int)(s * 131071.0f);
                    if (v > 131071) v = 131071;
                    else if (v < -131072) v = -131072;
                    ((int*)buf)[index] = v;
                    break;
                }
                case ASIOSTInt32LSB16: {
                    int v = (int)(s * 32767.0f);
                    if (v > 32767) v = 32767;
                    else if (v < -32768) v = -32768;
                    ((int*)buf)[index] = v;
                    break;
                }
                case ASIOSTInt32MSB: {
                    double d = s * 2147483647.0;
                    if (d > 2147483647.0) d = 2147483647.0;
                    else if (d < -2147483648.0) d = -2147483648.0;
                    int v = (int)d;
                    byte* p = (byte*)buf + index * 4;
                    p[0] = (byte)((v >> 24) & 0xFF);
                    p[1] = (byte)((v >> 16) & 0xFF);
                    p[2] = (byte)((v >> 8) & 0xFF);
                    p[3] = (byte)(v & 0xFF);
                    break;
                }
                case ASIOSTInt24MSB: {
                    int v = (int)(s * 8388607.0f);
                    if (v > 8388607) v = 8388607;
                    else if (v < -8388608) v = -8388608;
                    byte* p = (byte*)buf + index * 3;
                    p[0] = (byte)((v >> 16) & 0xFF);
                    p[1] = (byte)((v >> 8) & 0xFF);
                    p[2] = (byte)(v & 0xFF);
                    break;
                }
                case ASIOSTInt16MSB: {
                    int v = (int)(s * 32767.0f);
                    if (v > 32767) v = 32767;
                    else if (v < -32768) v = -32768;
                    byte* p = (byte*)buf + index * 2;
                    p[0] = (byte)((v >> 8) & 0xFF);
                    p[1] = (byte)(v & 0xFF);
                    break;
                }
                case ASIOSTInt32MSB16:
                case ASIOSTInt32MSB18:
                case ASIOSTInt32MSB20:
                case ASIOSTInt32MSB24: {
                    int bits = 16 + (sampleType - ASIOSTInt32MSB16) * 2;
                    if (sampleType == ASIOSTInt32MSB24) bits = 24;
                    int range = 1 << (bits - 1);
                    int v = Math.Max(-range, Math.Min(range - 1, (int)(s * (range - 1))));
                    WriteBigEndian((byte*)buf + index * 4, (uint)v, 4);
                    break;
                }
            }
        }
    }
}
