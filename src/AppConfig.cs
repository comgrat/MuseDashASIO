using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace MuseDashASIO {
    public sealed class AppConfig {
        public string AsioDriverName = string.Empty;
        public int RequestedSampleRate = 0; // 0 = Auto (driver default)
        public int OutputChannelOffset = 0; // 0 = Ch 1-2
        public LatencyProfile Latency = LatencyProfile.Low;
        public float MasterVolume = 1.0f;
        public bool SoftClip = true;
        public string GameExePath = string.Empty;
        public string LaunchArgs = string.Empty;
        public bool InjectSteamAppId = true;
        public bool MinimizeOnGameLaunch = false;

        public static string ConfigPath {
            get {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MuseDashASIO");
                return Path.Combine(dir, "config.ini");
            }
        }

        public static AppConfig Load() {
            var cfg = new AppConfig();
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
                            case "OutputChannelOffset": int.TryParse(v, out cfg.OutputChannelOffset); break;
                            case "Latency":
                                int lp;
                                if (int.TryParse(v, out lp) && lp >= 0 && lp <= 2) cfg.Latency = (LatencyProfile)lp;
                                break;
                            case "MasterVolume":
                                float mv;
                                if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out mv))
                                    cfg.MasterVolume = Math.Max(0f, Math.Min(1.5f, mv));
                                break;
                            case "SoftClip": cfg.SoftClip = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)); break;
                            case "GameExePath": cfg.GameExePath = v; break;
                            case "LaunchArgs": cfg.LaunchArgs = v; break;
                            case "InjectSteamAppId": cfg.InjectSteamAppId = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)); break;
                            case "MinimizeOnGameLaunch": cfg.MinimizeOnGameLaunch = (v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase)); break;
                        }
                    }
                }
            } catch { }

            if (string.IsNullOrEmpty(cfg.GameExePath) || !File.Exists(cfg.GameExePath)) {
                cfg.GameExePath = DetectMuseDashExe();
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
                    "OutputChannelOffset=" + OutputChannelOffset,
                    "Latency=" + (int)Latency,
                    "MasterVolume=" + MasterVolume.ToString("0.###", CultureInfo.InvariantCulture),
                    "SoftClip=" + (SoftClip ? "1" : "0"),
                    "GameExePath=" + (GameExePath ?? string.Empty),
                    "LaunchArgs=" + (LaunchArgs ?? string.Empty),
                    "InjectSteamAppId=" + (InjectSteamAppId ? "1" : "0"),
                    "MinimizeOnGameLaunch=" + (MinimizeOnGameLaunch ? "1" : "0")
                };
                File.WriteAllLines(ConfigPath, lines.ToArray());
            } catch { }
        }

        public static string DetectMuseDashExe() {
            var candidates = new List<string>();
            try {
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (!string.IsNullOrEmpty(exeDir)) {
                    candidates.Add(Path.Combine(exeDir, "MuseDash.exe"));
                    DirectoryInfo parent = Directory.GetParent(exeDir);
                    if (parent != null) candidates.Add(Path.Combine(parent.FullName, "MuseDash.exe"));
                }
            } catch { }

            candidates.Add(@"F:\Muse Dash\MuseDash.exe");
            candidates.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Muse Dash\MuseDash.exe");
            candidates.Add(@"D:\SteamLibrary\steamapps\common\Muse Dash\MuseDash.exe");
            candidates.Add(@"E:\SteamLibrary\steamapps\common\Muse Dash\MuseDash.exe");
            candidates.Add(@"F:\SteamLibrary\steamapps\common\Muse Dash\MuseDash.exe");

            foreach (string c in candidates) {
                if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
            }
            return string.Empty;
        }
    }
}
