using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using MuseDashASIO.Shared;

[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]
[assembly: AssemblyInformationalVersion("1.1.1")]

namespace MuseDashASIO {
    internal static class Program {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args) {
            bool autoLaunch = false;
            bool selfTest = false;

            if (args != null) {
                for (int i = 0; i < args.Length; i++) {
                    string a = args[i] ?? string.Empty;
                    if (a.Equals("--autolaunch", StringComparison.OrdinalIgnoreCase) ||
                        a.Equals("-autolaunch", StringComparison.OrdinalIgnoreCase)) {
                        autoLaunch = true;
                    } else if (a.Equals("--selftest", StringComparison.OrdinalIgnoreCase)) {
                        selfTest = true;
                    }
                }
            }

            if (selfTest) {
                return RunSelfTest();
            }

            // The fixed WinForms layout uses system DPI. Windows scales it on other monitors.
            SetProcessDPIAware();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\MuseDashASIO_SingleInstance_v1", out createdNew)) {
                if (!createdNew) {
                    MessageBox.Show(
                        "MuseDash ASIO 已经在运行中，请查看任务栏窗口。",
                        "MuseDash ASIO",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(autoLaunch));
                return 0;
            }
        }

        private unsafe static int RunSelfTest() {
            try {
                // 1. Verify embedded hook DLL extraction
                string hookPath = ProcessInjector.EnsureHookDllsExtracted(null);
                if (!File.Exists(hookPath)) return 10;
                string corePath = Path.Combine(Path.GetDirectoryName(hookPath), "MuseDashAsioHookCore.dll");
                if (!File.Exists(corePath)) return 11;

                // 2. Verify SharedAudioRing create/open & write/read
                string testMap = @"Local\MuseDashASIO_SelfTest_" + Guid.NewGuid().ToString("N");
                using (SharedAudioRing host = SharedAudioRing.CreateOrOpen(true, testMap))
                using (SharedAudioRing client = SharedAudioRing.OpenExisting(testMap)) {
                    if (!host.IsValid || !client.IsValid) return 12;
                    host.Header->SampleRate = 96000;
                    if (client.Header->SampleRate != 96000) return 13;
                    client.AudioSamples[0] = 0.5f;
                    client.AudioSamples[1] = -0.25f;
                    if (Math.Abs(host.AudioSamples[0] - 0.5f) > 1e-6f || Math.Abs(host.AudioSamples[1] + 0.25f) > 1e-6f) return 14;
                    client.Header->WriteFrameIndex = 128;
                    client.DiscardQueuedAudio();
                    client.DiscardThrough(64);
                    if (host.Header->ReadFrameIndex != 0 || SharedAudioRing.GetReadPosition(host.Header) != 128) return 19;
                    using (var renderEvent = client.OpenRenderEvent()) {
                        host.SignalRenderEvent();
                        if (!renderEvent.WaitOne(1000)) return 20;
                    }
                }

                // 3. Verify ASIO sample format conversions and buffer stride.
                IntPtr buf = Marshal.AllocHGlobal(64);
                try {
                    AsioEngine.WriteSample(buf, AsioEngine.ASIOSTInt32LSB, 0, 0.5f);
                    int v32 = Marshal.ReadInt32(buf, 0);
                    if (Math.Abs(v32 - 1073741823) > 256) return 15;

                    AsioEngine.WriteSample(buf, AsioEngine.ASIOSTInt16LSB, 0, -0.5f);
                    short v16 = Marshal.ReadInt16(buf, 0);
                    if (Math.Abs(v16 + 16383) > 2) return 16;

                    AsioEngine.WriteSample(buf, AsioEngine.ASIOSTInt24LSB, 0, 0.5f);
                    int b0 = Marshal.ReadByte(buf, 0);
                    int b1 = Marshal.ReadByte(buf, 1);
                    int b2 = Marshal.ReadByte(buf, 2);
                    int v24 = b0 | (b1 << 8) | (b2 << 16);
                    if (Math.Abs(v24 - 4194303) > 4) return 17;

                    AsioEngine.WriteSample(buf, AsioEngine.ASIOSTFloat32LSB, 0, 0.75f);
                    float vf = *(float*)buf;
                    if (Math.Abs(vf - 0.75f) > 1e-6f) return 18;

                    AsioEngine.WriteSample(buf, AsioEngine.ASIOSTInt32LSB24, 0, -0.5f);
                    if (Marshal.ReadInt32(buf) != -4194303) return 21;

                    AsioEngine.WriteSample(buf, AsioEngine.ASIOSTFloat64MSB, 1, -0.5f);
                    if (Marshal.ReadByte(buf, 8) != 0xBF || Marshal.ReadByte(buf, 9) != 0xE0 ||
                        Marshal.ReadInt32(buf, 12) != 0) return 22;
                } finally {
                    Marshal.FreeHGlobal(buf);
                }

                RunAudioRenderSelfTest();

                // Verify ASIO driver enumeration & game auto-detection don't throw
                var drivers = AsioEngine.EnumerateDrivers();
                string gamePath = AppConfig.DetectMuseDashExe();
                File.WriteAllText(
                    Path.Combine(Path.GetTempPath(), "musedash_asio_selftest.txt"),
                    string.Format("OK|hook={0}|drivers={1}|game={2}", hookPath, drivers.Count, gamePath));
                return 0;
            } catch (Exception ex) {
                try {
                    File.WriteAllText(
                        Path.Combine(Path.GetTempPath(), "musedash_asio_selftest.txt"),
                        "FAIL|" + ex.ToString());
                } catch { }
                return 99;
            }
        }

        private static unsafe void RunAudioRenderSelfTest() {
            const int frames = 64, rate = 48000, format = AsioEngine.ASIOSTFloat32LSB;
            string name = RingConstants.MappingName + "_RenderTest_" + Guid.NewGuid().ToString("N");
            float* left = stackalloc float[frames];
            float* right = stackalloc float[frames];
            using (var ring = SharedAudioRing.CreateOrOpen(true, name))
            using (var engine = new AsioEngine()) {
                var h = ring.Header;
                h->StreamActive = 1;
                h->SoftClip = 0;
                h->GameRequestedSampleRate = rate;
                h->ActiveWasapiBufferFrames = 4 * frames;
                h->TargetPrebufferFrames = 2 * frames;
                long start = RingConstants.RingCapacityFrames - 16;
                h->ReadFrameIndex = h->WriteFrameIndex = start;
                // Cross the end of the ring during the first block.
                WriteTestFrames(ring, frames);
                engine.RenderBuffer(ring, (IntPtr)left, (IntPtr)right, frames, rate, format, format, false);
                CheckAudio(h->ReadFrameIndex == start && left[0] == 0f, "startup waits for the prebuffer");
                WriteTestFrames(ring, frames);
                engine.RenderBuffer(ring, (IntPtr)left, (IntPtr)right, frames, rate, format, format, false);
                CheckAudio(h->ReadFrameIndex == start + frames && left[63] > 0f && right[63] < 0f, "startup and ring wrap");
                engine.RenderBuffer(ring, (IntPtr)left, (IntPtr)right, frames, rate, format, format, false);

                WriteTestFrames(ring, 40);
                engine.RenderBuffer(ring, (IntPtr)left, (IntPtr)right, frames, rate, format, format, false);
                CheckAudio(h->ReadFrameIndex == h->WriteFrameIndex && h->UnderrunCount == 1 &&
                    left[7] > 0f && left[38] > 0f && left[39] == 0f && left[63] == 0f, "short block plays and fades");
                WriteTestFrames(ring, 2 * frames);
                engine.RenderBuffer(ring, (IntPtr)left, (IntPtr)right, frames, rate, format, format, false);
                CheckAudio(h->WriteFrameIndex - h->ReadFrameIndex == 2 * frames && h->UnderrunCount == 1 &&
                    left[63] == 0f, "recovery waits for more headroom");
                WriteTestFrames(ring, frames);
                engine.RenderBuffer(ring, (IntPtr)left, (IntPtr)right, frames, rate, format, format, false);
                CheckAudio(h->WriteFrameIndex - h->ReadFrameIndex == 2 * frames && left[0] > 0f &&
                    left[0] < left[31], "recovery fades in");

                ring.DiscardQueuedAudio();
                h->GameRequestedSampleRate = 44100;
                h->TargetPrebufferFrames = 1;
                long origin = h->WriteFrameIndex;
                CheckAudio(SharedAudioRing.RequiredSourceFrames(2, 44100, rate, 0) == 2 &&
                    SharedAudioRing.MaxRequiredSourceFrames(2, 44100, rate) == 3, "fractional lookahead bounds");
                for (int block = 0; block < 1500; block++) {
                    WriteTestFrames(ring, h->ActiveWasapiBufferFrames -
                        (int)(h->WriteFrameIndex - SharedAudioRing.GetReadPosition(h)));
                    engine.RenderBuffer(ring, (IntPtr)left, (IntPtr)right, frames, rate, format, format, false);
                    if (block != 0) {
                        for (int i = 0; i < frames; i++) {
                            long position = (long)(block * frames + i) * 44100;
                            long index = origin + position / rate;
                            float sample = TestSample(index);
                            float expected = sample + (TestSample(index + 1) - sample) * (position % rate / (float)rate);
                            CheckAudio(Math.Abs(left[i] - expected) < 1e-6f &&
                                Math.Abs(right[i] + expected) < 1e-6f, "resampling phase and stereo across callbacks");
                        }
                    }
                    CheckAudio(h->ReadFrameIndex == origin + (long)(block + 1) * frames * 44100 / rate &&
                        h->UnderrunCount == 1, "resampling cursor and underrun count");
                }
            }
        }

        private static float TestSample(long index) {
            return 0.25f + (index & 127) / 512f;
        }

        private static unsafe void WriteTestFrames(SharedAudioRing ring, int frames) {
            long write = ring.Header->WriteFrameIndex;
            for (int i = 0; i < frames; i++) {
                int sample = (int)((write + i) & RingConstants.RingMask) * 2;
                float value = TestSample(write + i);
                ring.AudioSamples[sample] = value;
                ring.AudioSamples[sample + 1] = -value;
            }
            Volatile.Write(ref ring.Header->WriteFrameIndex, write + frames);
        }

        private static void CheckAudio(bool condition, string scenario) {
            if (!condition) throw new InvalidOperationException("Audio render self-test failed: " + scenario);
        }
    }
}
