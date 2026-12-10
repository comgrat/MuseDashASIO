using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MuseDashASIO.Shared {
    public static class RingConstants {
        public const string MappingName = @"Local\MuseDashASIO_Ring_v2";
        public const uint Magic = 0x4D444153; // "MDAS"
        public const uint Version = 2;
        public const int RingCapacityFrames = 65536; // power of 2 (~1.36s @ 48kHz)
        public const int RingMask = RingCapacityFrames - 1;
        public const int HeaderSize = 256;
        public const int AudioBytes = RingCapacityFrames * 2 * sizeof(float); // 524,288 bytes
        public const int TotalMappingBytes = HeaderSize + AudioBytes;

        // Hook states
        public const int StateWaiting = 0;
        public const int StateHookInstalled = 1;
        public const int StateEnumerated = 2;
        public const int StateInitialized = 3;
        public const int StatePlaying = 4;
        public const int StateStopped = 5;
        public const int StateError = -1;
    }

    // Explicit byte layout for the 256-byte shared-memory control header.
    // All cross-process fields use 32-bit/64-bit aligned offsets for atomic access.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    public unsafe struct SharedRingHeader {
        // Cache line 0 (0x00..0x3F): Configuration & lifecycle
        [FieldOffset(0x00)] public uint Magic;
        [FieldOffset(0x04)] public uint Version;
        [FieldOffset(0x08)] public int HostReady;                 // 1 when ASIO host configured/ready
        [FieldOffset(0x0C)] public int StreamActive;              // 1 when game called IAudioClient::Start
        [FieldOffset(0x10)] public int SampleRate;                // ASIO sample rate (Hz)
        [FieldOffset(0x14)] public int Channels;                  // Always 2 (stereo)
        [FieldOffset(0x18)] public int AsioBufferFrames;          // Actual ASIO hardware buffer size
        [FieldOffset(0x1C)] public int VirtualWasapiBufferFrames; // Minimum WASAPI buffer size reported
        [FieldOffset(0x20)] public int DevicePeriodHns;           // Reported GetDevicePeriod (100ns units, >= 20000)
        [FieldOffset(0x24)] public int RingCapacityFrames;        // 65536
        [FieldOffset(0x28)] public int TargetPrebufferFrames;     // ASIO frames required before playback resumes
        [FieldOffset(0x2C)] public int GameProcessId;             // PID of hooked MuseDash.exe
        [FieldOffset(0x30)] public int HookState;                 // RingConstants.State*
        [FieldOffset(0x34)] public int LastErrorCode;
        [FieldOffset(0x38)] public int GameRequestedSampleRate;   // Actual rate FMOD initialized with
        [FieldOffset(0x3C)] public int GameRequestedChannels;     // Actual channels FMOD initialized with

        // Cache line 1 (0x40..0x7F): Producer (MuseDash.exe WASAPI hook) counters
        [FieldOffset(0x40)] public long WriteFrameIndex;          // Monotonic frames written
        [FieldOffset(0x48)] public long ProducerCallbacks;        // ReleaseBuffer count
        [FieldOffset(0x50)] public long OverrunCount;
        [FieldOffset(0x58)] public int ActiveWasapiBufferFrames;  // Actual buffer size returned by GetBufferSize
        [FieldOffset(0x5C)] public int InputBitsPerSample;
        [FieldOffset(0x60)] public int InputIsFloat;
        [FieldOffset(0x64)] public int HostAsioRunning;           // 1 while ASIO driver is actively streaming
        [FieldOffset(0x68)] public long DiscardBeforeFrame;       // Flush requests leave the ASIO read cursor untouched
        [FieldOffset(0x70)] public int EventDriven;               // Wake the game's renderer on ASIO callbacks

        // Cache line 2 (0x80..0xBF): Consumer (MuseDashASIO.exe ASIO host) counters & live mixer
        [FieldOffset(0x80)] public long ReadFrameIndex;           // Monotonic frames consumed
        [FieldOffset(0x88)] public long ConsumerCallbacks;        // ASIO bufferSwitch count
        [FieldOffset(0x90)] public long UnderrunCount;            // ASIO underrun count
        [FieldOffset(0x98)] public float PeakL;                   // Instant peak L (0..1+)
        [FieldOffset(0x9C)] public float PeakR;                   // Instant peak R (0..1+)
        [FieldOffset(0xA0)] public float MasterVolume;            // Live volume (0..1)
        [FieldOffset(0xA4)] public int Mute;                      // 0 or 1
        [FieldOffset(0xA8)] public int SoftClip;                  // 1 = soft clip, 0 = hard clip
        [FieldOffset(0xAC)] public int OutputSampleType;          // ASIOSampleType enum
        [FieldOffset(0xB0)] public int OutputLatencyFrames;       // ASIO reported output latency
        [FieldOffset(0xB8)] public long OrigCoCreateInstance;      // Optional preset original CoCreateInstance ptr (Steam gate mode)

        // Cache line 3 (0xC0..0xFF): Short ASCII diagnostic message (64 bytes)
        [FieldOffset(0xC0)] public fixed byte LastMessage[64];
    }

    public unsafe sealed class SharedAudioRing : IDisposable {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileMappingW(
            IntPtr hFile, IntPtr lpAttributes, uint flProtect,
            uint dwMaximumSizeHigh, uint dwMaximumSizeLow, string lpName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenFileMappingW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(
            IntPtr hFileMappingObject, uint dwDesiredAccess,
            uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint PAGE_READWRITE = 0x04;
        private const uint FILE_MAP_ALL_ACCESS = 0x000F001F;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        private IntPtr _mappingHandle;
        private IntPtr _viewPtr;
        private bool _isOwner;
        private string _renderEventName;
        private EventWaitHandle _renderEvent;

        public SharedRingHeader* Header {
            get { return (SharedRingHeader*)_viewPtr; }
        }

        public float* AudioSamples {
            get { return (float*)((byte*)_viewPtr + RingConstants.HeaderSize); }
        }

        public bool IsValid {
            get { return _viewPtr != IntPtr.Zero; }
        }

        public static SharedAudioRing CreateOrOpen(bool initializeAsHost, string customName = null) {
            string name = string.IsNullOrEmpty(customName) ? RingConstants.MappingName : customName;
            IntPtr hMap = CreateFileMappingW(
                INVALID_HANDLE_VALUE,
                IntPtr.Zero,
                PAGE_READWRITE,
                0,
                (uint)RingConstants.TotalMappingBytes,
                name);

            if (hMap == IntPtr.Zero) {
                int err = Marshal.GetLastWin32Error();
                throw new IOException("CreateFileMappingW failed with Win32 error " + err);
            }

            IntPtr view = MapViewOfFile(hMap, FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)RingConstants.TotalMappingBytes);
            if (view == IntPtr.Zero) {
                int err = Marshal.GetLastWin32Error();
                CloseHandle(hMap);
                throw new IOException("MapViewOfFile failed with Win32 error " + err);
            }

            var ring = new SharedAudioRing {
                _mappingHandle = hMap,
                _viewPtr = view,
                _isOwner = initializeAsHost,
                _renderEventName = name + "_Render"
            };

            if (initializeAsHost) {
                try {
                    ring._renderEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ring._renderEventName);
                } catch {
                    ring.Dispose();
                    throw;
                }
                var h = ring.Header;
                if (h->Magic != RingConstants.Magic || h->Version != RingConstants.Version) {
                    // Fresh zeroed mapping
                    h->Magic = RingConstants.Magic;
                    h->Version = RingConstants.Version;
                    h->Channels = 2;
                    h->SampleRate = 48000;
                    h->AsioBufferFrames = 256;
                    h->VirtualWasapiBufferFrames = 512;
                    h->DevicePeriodHns = 30000;
                    h->RingCapacityFrames = RingConstants.RingCapacityFrames;
                    h->MasterVolume = 1.0f;
                    h->SoftClip = 1;
                    h->Mute = 0;
                    h->WriteFrameIndex = 0;
                    h->ReadFrameIndex = 0;
                    h->HookState = RingConstants.StateWaiting;
                }
            }

            return ring;
        }

        public static SharedAudioRing OpenExisting(string customName = null) {
            string name = string.IsNullOrEmpty(customName) ? RingConstants.MappingName : customName;
            IntPtr hMap = OpenFileMappingW(FILE_MAP_ALL_ACCESS, false, name);
            if (hMap == IntPtr.Zero) return null;
            IntPtr view = MapViewOfFile(hMap, FILE_MAP_ALL_ACCESS, 0, 0, (UIntPtr)RingConstants.TotalMappingBytes);
            if (view == IntPtr.Zero) {
                CloseHandle(hMap);
                return null;
            }
            var ring = new SharedAudioRing {
                _mappingHandle = hMap,
                _viewPtr = view,
                _renderEventName = name + "_Render"
            };
            if (ring.Header->Magic == RingConstants.Magic && ring.Header->Version == RingConstants.Version) return ring;
            ring.Dispose();
            return null;
        }

        public void SetMessage(string msg) {
            if (_viewPtr == IntPtr.Zero) return;
            var h = Header;
            byte[] bytes = Encoding.ASCII.GetBytes(msg ?? string.Empty);
            int len = Math.Min(bytes.Length, 63);
            for (int i = 0; i < len; i++) h->LastMessage[i] = bytes[i];
            h->LastMessage[len] = 0;
        }

        public string GetMessage() {
            if (_viewPtr == IntPtr.Zero) return string.Empty;
            var h = Header;
            int len = 0;
            while (len < 63 && h->LastMessage[len] != 0) len++;
            if (len == 0) return string.Empty;
            byte[] buf = new byte[len];
            for (int i = 0; i < len; i++) buf[i] = h->LastMessage[i];
            return Encoding.ASCII.GetString(buf);
        }

        public static long GetReadPosition(SharedRingHeader* h) {
            return Math.Max(Volatile.Read(ref h->ReadFrameIndex), Volatile.Read(ref h->DiscardBeforeFrame));
        }

        // The last interpolated sample and the new read cursor must both fit in the queue.
        internal static int RequiredSourceFrames(int frames, int sourceRate, int outputRate, int phase) {
            if (frames == 0) return 0;
            long last = phase + (long)(frames - 1) * sourceRate;
            long end = last + sourceRate;
            return (int)Math.Max(end / outputRate, (last + outputRate - 1) / outputRate + 1);
        }

        internal static int MaxRequiredSourceFrames(int frames, int sourceRate, int outputRate) {
            // The resampler only reaches phases that are multiples of the rates' GCD.
            int divisor = outputRate;
            int remainder = sourceRate % divisor;
            while (remainder != 0) {
                int next = divisor % remainder;
                divisor = remainder;
                remainder = next;
            }
            return RequiredSourceFrames(frames, sourceRate, outputRate, outputRate - divisor);
        }

        public void DiscardQueuedAudio() {
            DiscardThrough(Volatile.Read(ref Header->WriteFrameIndex));
        }

        public void DiscardThrough(long frame) {
            var h = Header;
            long current = Volatile.Read(ref h->DiscardBeforeFrame);
            while (frame > current) {
                long previous = Interlocked.CompareExchange(ref h->DiscardBeforeFrame, frame, current);
                if (previous == current) break;
                current = previous;
            }
        }

        public EventWaitHandle OpenRenderEvent() {
            return EventWaitHandle.OpenExisting(_renderEventName);
        }

        public void SignalRenderEvent() {
            _renderEvent.Set();
        }

        public void Dispose() {
            if (_renderEvent != null) {
                _renderEvent.Dispose();
                _renderEvent = null;
            }
            if (_viewPtr != IntPtr.Zero) {
                if (_isOwner) {
                    Volatile.Write(ref Header->HostAsioRunning, 0);
                    Volatile.Write(ref Header->HostReady, 0);
                }
                UnmapViewOfFile(_viewPtr);
                _viewPtr = IntPtr.Zero;
            }
            if (_mappingHandle != IntPtr.Zero) {
                CloseHandle(_mappingHandle);
                _mappingHandle = IntPtr.Zero;
            }
        }
    }
}
