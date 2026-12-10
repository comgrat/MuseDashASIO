using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace MuseDashASIO {
    public sealed class AppConfig {
        public string AsioDriverName = string.Empty;
        public int RequestedSampleRate = 0; // 0 = Auto (driver default)
        public int RequestedBufferSize = 0; // 0 = Auto (driver preferred)
        public int OutputChannelOffset = 0; // 0 = Ch 1-2
        public LatencyProfile Latency = LatencyProfile.Low;
        public float MasterVolume = 1.0f;
        public bool SoftClip = true;
        public string GameExePath = string.Empty;
        public bool GamePathIsManual = false;
        public string LaunchArgs = string.Empty;
        public bool LaunchThroughSteam = true;
        public bool MinimizeOnGameLaunch = false;

        public static string ConfigPath {
            get {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MuseDashASIO");
                return Path.Combine(dir, "config.ini");
            }
        }

        public static AppConfig Load(SteamDetectionResult detection = null) {
            var cfg = new AppConfig();
            bool manualPathSettingFound = false;
            try {
                if (File.Exists(ConfigPath)) {
                    foreach (string raw in File.ReadAllLines(ConfigPath)) {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        switch (k) {
                            case "AsioDriverName": cfg.AsioDriverName = v; break;
                            case "RequestedSampleRate": int.TryParse(v, out cfg.RequestedSampleRate); break;
                            case "RequestedBufferSize":
                                int bs;
                                if (int.TryParse(v, out bs) && bs >= 0) cfg.RequestedBufferSize = bs;
                                break;
                            case "OutputChannelOffset": int.TryParse(v, out cfg.OutputChannelOffset); break;
                            case "Latency":
                                int lp;
                                if (int.TryParse(v, out lp) && lp >= 0 && lp <= 2) cfg.Latency = (LatencyProfile)lp;
                                break;
                            case "MasterVolume":
                                float mv;
                                if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out mv) && !float.IsNaN(mv))
                                    cfg.MasterVolume = Math.Max(0f, Math.Min(1.5f, mv));
                                break;
                            case "SoftClip": cfg.SoftClip = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)); break;
                            case "GameExePath": cfg.GameExePath = v; break;
                            case "GamePathIsManual":
                                cfg.GamePathIsManual = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                                manualPathSettingFound = true;
                                break;
                            case "LaunchArgs": cfg.LaunchArgs = v; break;
                            case "LaunchThroughSteam": cfg.LaunchThroughSteam = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)); break;
                            case "MinimizeOnGameLaunch": cfg.MinimizeOnGameLaunch = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)); break;
                        }
                    }
                }
            } catch { }

            if (!cfg.GamePathIsManual || !File.Exists(cfg.GameExePath)) {
                string detected = (detection ?? SteamLocator.Detect()).GameExePath;
                if (!manualPathSettingFound && File.Exists(cfg.GameExePath) &&
                    !SteamLocator.IsSamePath(cfg.GameExePath, detected)) {
                    cfg.GamePathIsManual = true;
                    return cfg;
                }
                if (!string.IsNullOrEmpty(detected)) {
                    cfg.GameExePath = detected;
                    cfg.GamePathIsManual = false;
                } else if (string.IsNullOrEmpty(cfg.GameExePath) || !File.Exists(cfg.GameExePath)) {
                    cfg.GameExePath = string.Empty;
                    cfg.GamePathIsManual = false;
                }
            }
            return cfg;
        }

        public void Save() {
            try {
                string dir = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var lines = new List<string> {
                    "# MuseDash ASIO Standalone Configuration",
                    "AsioDriverName=" + (AsioDriverName ?? string.Empty),
                    "RequestedSampleRate=" + RequestedSampleRate,
                    "RequestedBufferSize=" + RequestedBufferSize,
                    "OutputChannelOffset=" + OutputChannelOffset,
                    "Latency=" + (int)Latency,
                    "MasterVolume=" + MasterVolume.ToString("0.###", CultureInfo.InvariantCulture),
                    "SoftClip=" + (SoftClip ? "1" : "0"),
                    "GameExePath=" + (GameExePath ?? string.Empty),
                    "GamePathIsManual=" + (GamePathIsManual ? "1" : "0"),
                    "LaunchArgs=" + (LaunchArgs ?? string.Empty),
                    "LaunchThroughSteam=" + (LaunchThroughSteam ? "1" : "0"),
                    "MinimizeOnGameLaunch=" + (MinimizeOnGameLaunch ? "1" : "0")
                };
                File.WriteAllLines(ConfigPath, lines.ToArray());
            } catch { }
        }

        public static string DetectMuseDashExe() {
            return SteamLocator.Detect().GameExePath;
        }
    }
}
