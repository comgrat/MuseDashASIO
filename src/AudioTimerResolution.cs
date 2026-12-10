using System;
using System.Runtime.InteropServices;

namespace MuseDashASIO.Shared {
    internal static class AudioTimerResolution {
        private const int ProcessPowerThrottling = 4;
        private const uint PowerThrottlingCurrentVersion = 1;
        private const uint IgnoreTimerResolution = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerThrottlingState {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessInformation(IntPtr process, int informationClass,
            ref PowerThrottlingState state, uint size);

        internal static bool TryHonorInBackground() {
            // Windows 11 can ignore timeBeginPeriod when a process is hidden. The bridge
            // uses ASIO instead of a Windows audio session that could keep it audible to the OS.
            var state = new PowerThrottlingState {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = IgnoreTimerResolution,
                StateMask = 0
            };
            try {
                return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling,
                    ref state, (uint)Marshal.SizeOf(typeof(PowerThrottlingState)));
            } catch (EntryPointNotFoundException) {
                return false;
            }
        }
    }
}
