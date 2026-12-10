using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

namespace MuseDashASIO {
    public sealed class SteamDetectionResult {
        public string GameExePath = string.Empty;
        public string SteamExePath = string.Empty;
        public string SteamInstallPath = string.Empty;
        public string SteamAppId = SteamLocator.DefaultMuseDashAppId;
        public bool IsSteamInstall;
        public bool HasSteamProtocol;
        public string DetectionSource = string.Empty;

        public bool CanLaunchViaSteam {
            get {
                return (!string.IsNullOrEmpty(SteamExePath) && File.Exists(SteamExePath)) || HasSteamProtocol;
            }
        }

        public bool CanLaunchGameViaSteam(string gameExePath) {
            return IsSteamInstall && File.Exists(gameExePath) && CanLaunchViaSteam &&
                SteamLocator.IsSamePath(gameExePath, GameExePath);
        }
    }

    public static class SteamLocator {
        public const string DefaultMuseDashAppId = "774171";
        public const string GameExeName = "MuseDash.exe";
        public const string DefaultGameFolderName = "Muse Dash";

        public static SteamDetectionResult Detect() {
            var result = new SteamDetectionResult();

            string steamPath;
            string steamExe;
            bool hasProtocol;
            FindSteamInstallation(out steamPath, out steamExe, out hasProtocol);
            result.SteamInstallPath = steamPath ?? string.Empty;
            result.SteamExePath = steamExe ?? string.Empty;
            result.HasSteamProtocol = hasProtocol;

            List<string> libraries = GetSteamLibraryFolders(result.SteamInstallPath);

            // 1. Check Steam Uninstall registry key for Muse Dash (AppID 774171)
            string uninstallExe = FindFromSteamUninstallKey(DefaultMuseDashAppId);
            if (!string.IsNullOrEmpty(uninstallExe)) {
                result.GameExePath = uninstallExe;
                result.IsSteamInstall = true;
                result.SteamAppId = ResolveSteamAppId(uninstallExe, libraries);
                result.DetectionSource = "Steam 注册表";
                return result;
            }

            // 2. Check Steam libraries (appmanifest_774171.acf, common\Muse Dash, or any matching manifest)
            foreach (string lib in libraries) {
                string appIdFound;
                string exeFound = FindGameInSteamLibrary(lib, out appIdFound);
                if (!string.IsNullOrEmpty(exeFound)) {
                    result.GameExePath = exeFound;
                    result.IsSteamInstall = true;
                    result.SteamAppId = !string.IsNullOrEmpty(appIdFound)
                        ? appIdFound
                        : ResolveSteamAppId(exeFound, libraries);
                    result.DetectionSource = "Steam 库";
                    return result;
                }
            }

            // 3. Check running MuseDash process
            string runningExe = FindFromRunningProcess("MuseDash");
            if (!string.IsNullOrEmpty(runningExe)) {
                result.GameExePath = runningExe;
                result.IsSteamInstall = IsPathInSteamLibrary(runningExe);
                result.SteamAppId = ResolveSteamAppId(runningExe, libraries);
                result.DetectionSource = "运行中进程";
                return result;
            }

            // 4. Check executable directory & parent directory
            try {
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (!string.IsNullOrEmpty(exeDir)) {
                    string localExe = Path.Combine(exeDir, GameExeName);
                    if (File.Exists(localExe)) {
                        result.GameExePath = localExe;
                        result.IsSteamInstall = IsPathInSteamLibrary(localExe);
                        result.SteamAppId = ResolveSteamAppId(localExe, libraries);
                        result.DetectionSource = "程序同目录";
                        return result;
                    }
                    DirectoryInfo parent = Directory.GetParent(exeDir);
                    if (parent != null) {
                        string parentExe = Path.Combine(parent.FullName, GameExeName);
                        if (File.Exists(parentExe)) {
                            result.GameExePath = parentExe;
                            result.IsSteamInstall = IsPathInSteamLibrary(parentExe);
                            result.SteamAppId = ResolveSteamAppId(parentExe, libraries);
                            result.DetectionSource = "上级目录";
                            return result;
                        }
                    }
                }
            } catch { }

            // 5. Fallback: scan common Steam / standalone locations across all fixed drives
            string scannedExe = ScanFixedDrivesForGame();
            if (!string.IsNullOrEmpty(scannedExe)) {
                result.GameExePath = scannedExe;
                result.IsSteamInstall = IsPathInSteamLibrary(scannedExe);
                result.SteamAppId = ResolveSteamAppId(scannedExe, libraries);
                result.DetectionSource = result.IsSteamInstall ? "Steam 目录扫描" : "磁盘扫描";
                return result;
            }

            // Even if exe path wasn't found locally, resolve AppID from Steam manifests / default
            result.SteamAppId = ResolveSteamAppId(string.Empty, libraries);
            return result;
        }

        public static string ResolveSteamAppId(string gameExePath, IEnumerable<string> knownLibraries = null) {
            // 1. Check steam_appid.txt next to MuseDash.exe
            if (!string.IsNullOrEmpty(gameExePath)) {
                try {
                    string gameDir = Path.GetDirectoryName(gameExePath);
                    if (!string.IsNullOrEmpty(gameDir)) {
                        string appIdFile = Path.Combine(gameDir, "steam_appid.txt");
                        if (File.Exists(appIdFile)) {
                            string parsed = ParseNumericAppId(File.ReadAllText(appIdFile));
                            if (!string.IsNullOrEmpty(parsed)) return parsed;
                        }

                        // 2. Check parent steamapps\appmanifest_*.acf matching this game's folder name
                        DirectoryInfo dirInfo = new DirectoryInfo(gameDir);
                        DirectoryInfo commonDir = dirInfo.Parent;
                        if (commonDir != null &&
                            string.Equals(commonDir.Name, "common", StringComparison.OrdinalIgnoreCase) &&
                            commonDir.Parent != null &&
                            string.Equals(commonDir.Parent.Name, "steamapps", StringComparison.OrdinalIgnoreCase)) {
                            string steamAppsDir = commonDir.Parent.FullName;
                            string fromManifest = FindAppIdForInstallDir(steamAppsDir, dirInfo.Name);
                            if (!string.IsNullOrEmpty(fromManifest)) return fromManifest;
                        }
                    }
                } catch { }
            }

            // 3. Check known Steam libraries for Muse Dash manifest
            try {
                IEnumerable<string> libs = knownLibraries;
                if (libs == null) {
                    string sp, se;
                    bool hp;
                    FindSteamInstallation(out sp, out se, out hp);
                    libs = GetSteamLibraryFolders(sp);
                }
                foreach (string lib in libs) {
                    string steamAppsDir = Path.Combine(lib, "steamapps");
                    string defaultAcf = Path.Combine(steamAppsDir, "appmanifest_" + DefaultMuseDashAppId + ".acf");
                    if (File.Exists(defaultAcf)) {
                        string id = ParseNumericAppId(ParseVdfValue(File.ReadAllText(defaultAcf), "appid"));
                        if (!string.IsNullOrEmpty(id)) return id;
                        return DefaultMuseDashAppId;
                    }
                    string byFolder = FindAppIdForInstallDir(steamAppsDir, DefaultGameFolderName);
                    if (!string.IsNullOrEmpty(byFolder)) return byFolder;
                }
            } catch { }

            return DefaultMuseDashAppId;
        }

        public static bool IsPathInSteamLibrary(string gameExePath) {
            if (string.IsNullOrEmpty(gameExePath)) return false;
            string normalized = gameExePath.Replace('/', '\\');
            return normalized.IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static bool IsSamePath(string first, string second) {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second)) return false;
            try {
                return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
            } catch (ArgumentException) {
                return false;
            } catch (NotSupportedException) {
                return false;
            } catch (PathTooLongException) {
                return false;
            }
        }

        public static void FindSteamInstallation(out string steamInstallPath, out string steamExePath, out bool hasSteamProtocol) {
            steamInstallPath = string.Empty;
            steamExePath = string.Empty;
            hasSteamProtocol = false;

            // HKCU\Software\Valve\Steam
            try {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")) {
                    if (key != null) {
                        string sp = NormalizePath(key.GetValue("SteamPath") as string);
                        string se = NormalizePath(key.GetValue("SteamExe") as string);
                        if (!string.IsNullOrEmpty(sp) && Directory.Exists(sp)) steamInstallPath = sp;
                        if (!string.IsNullOrEmpty(se) && File.Exists(se)) steamExePath = se;
                    }
                }
            } catch { }

            // HKLM\SOFTWARE\Valve\Steam (both 32-bit WOW6432Node and 64-bit views)
            if (string.IsNullOrEmpty(steamInstallPath)) {
                foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 }) {
                    try {
                        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                        using (RegistryKey key = baseKey.OpenSubKey(@"SOFTWARE\Valve\Steam")) {
                            if (key == null) continue;
                            string ip = NormalizePath(key.GetValue("InstallPath") as string);
                            if (!string.IsNullOrEmpty(ip) && Directory.Exists(ip)) {
                                steamInstallPath = ip;
                                break;
                            }
                        }
                    } catch { }
                }
            }

            // HKCR\steam\shell\open\command
            try {
                using (RegistryKey key = Registry.ClassesRoot.OpenSubKey(@"steam\shell\open\command")) {
                    if (key != null) {
                        string cmd = key.GetValue(null) as string;
                        if (!string.IsNullOrEmpty(cmd)) {
                            hasSteamProtocol = true;
                            if (string.IsNullOrEmpty(steamExePath)) {
                                string extracted = ExtractExeFromCommand(cmd);
                                if (!string.IsNullOrEmpty(extracted) && File.Exists(extracted)) {
                                    steamExePath = extracted;
                                }
                            }
                        }
                    }
                }
            } catch { }

            // Running steam.exe process
            if (string.IsNullOrEmpty(steamExePath)) {
                string runningSteam = FindFromRunningProcess("steam");
                if (!string.IsNullOrEmpty(runningSteam)) {
                    steamExePath = runningSteam;
                }
            }

            // Cross-fill steamExePath and steamInstallPath
            if (string.IsNullOrEmpty(steamExePath) && !string.IsNullOrEmpty(steamInstallPath)) {
                string candidate = Path.Combine(steamInstallPath, "steam.exe");
                if (File.Exists(candidate)) steamExePath = candidate;
            }
            if (string.IsNullOrEmpty(steamInstallPath) && !string.IsNullOrEmpty(steamExePath)) {
                string dir = Path.GetDirectoryName(steamExePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) steamInstallPath = dir;
            }
        }

        public static List<string> GetSteamLibraryFolders(string steamInstallPath) {
            var libs = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string> addLib = delegate(string p) {
                string norm = NormalizePath(p);
                if (string.IsNullOrEmpty(norm)) return;
                if (seen.Add(norm)) libs.Add(norm);
            };

            if (!string.IsNullOrEmpty(steamInstallPath)) {
                addLib(steamInstallPath);
                string[] vdfCandidates = new[] {
                    Path.Combine(steamInstallPath, @"steamapps\libraryfolders.vdf"),
                    Path.Combine(steamInstallPath, @"config\libraryfolders.vdf")
                };
                foreach (string vdf in vdfCandidates) {
                    try {
                        if (!File.Exists(vdf)) continue;
                        foreach (string folder in ParseLibraryFoldersVdf(File.ReadAllText(vdf, Encoding.UTF8))) {
                            addLib(folder);
                        }
                    } catch { }
                }
            }

            return libs;
        }

        public static List<string> ParseLibraryFoldersVdf(string content) {
            var results = new List<string>();
            if (string.IsNullOrEmpty(content)) return results;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (StringReader sr = new StringReader(content)) {
                string line;
                while ((line = sr.ReadLine()) != null) {
                    string key, val;
                    if (!TryParseVdfKeyValue(line, out key, out val)) continue;

                    bool isPathKey = string.Equals(key, "path", StringComparison.OrdinalIgnoreCase);
                    bool isLegacyIndexPath = false;
                    if (!isPathKey) {
                        int idx;
                        if (int.TryParse(key, out idx) && val.Length >= 3 &&
                            (val.IndexOf(':') == 1 || val.StartsWith(@"\\", StringComparison.Ordinal))) {
                            isLegacyIndexPath = true;
                        }
                    }

                    if (isPathKey || isLegacyIndexPath) {
                        string norm = NormalizePath(val);
                        if (!string.IsNullOrEmpty(norm) && seen.Add(norm)) {
                            results.Add(norm);
                        }
                    }
                }
            }
            return results;
        }

        public static string ParseVdfValue(string content, string targetKey) {
            if (string.IsNullOrEmpty(content) || string.IsNullOrEmpty(targetKey)) return string.Empty;
            using (StringReader sr = new StringReader(content)) {
                string line;
                while ((line = sr.ReadLine()) != null) {
                    string key, val;
                    if (TryParseVdfKeyValue(line, out key, out val) &&
                        string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase)) {
                        return val;
                    }
                }
            }
            return string.Empty;
        }

        private static bool TryParseVdfKeyValue(string line, out string key, out string val) {
            key = null;
            val = null;
            if (string.IsNullOrEmpty(line)) return false;

            int pos = 0;
            if (!TryReadQuotedToken(line, ref pos, out key)) return false;
            if (!TryReadQuotedToken(line, ref pos, out val)) return false;
            return true;
        }

        private static bool TryReadQuotedToken(string s, ref int pos, out string token) {
            token = null;
            int len = s.Length;
            while (pos < len && char.IsWhiteSpace(s[pos])) pos++;
            if (pos >= len || s[pos] != '"') return false;
            pos++; // skip opening quote

            var sb = new StringBuilder();
            while (pos < len) {
                char c = s[pos++];
                if (c == '\\' && pos < len) {
                    char next = s[pos++];
                    if (next == '\\' || next == '"') sb.Append(next);
                    else if (next == 't') sb.Append('\t');
                    else if (next == 'n') sb.Append('\n');
                    else { sb.Append('\\'); sb.Append(next); }
                } else if (c == '"') {
                    token = sb.ToString();
                    return true;
                } else {
                    sb.Append(c);
                }
            }
            return false;
        }

        private static string FindFromSteamUninstallKey(string appId) {
            string subKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App " + appId;
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 }) {
                try {
                    using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (RegistryKey key = baseKey.OpenSubKey(subKey)) {
                        if (key == null) continue;
                        string loc = NormalizePath(key.GetValue("InstallLocation") as string);
                        if (string.IsNullOrEmpty(loc)) continue;
                        string exe = Path.Combine(loc, GameExeName);
                        if (File.Exists(exe)) return exe;
                    }
                } catch { }
            }
            return string.Empty;
        }

        private static string FindGameInSteamLibrary(string libraryRoot, out string foundAppId) {
            foundAppId = string.Empty;
            if (string.IsNullOrEmpty(libraryRoot)) return string.Empty;

            string steamAppsDir = Path.Combine(libraryRoot, "steamapps");
            if (!Directory.Exists(steamAppsDir)) return string.Empty;

            // 1. Check appmanifest_774171.acf directly
            string defaultAcf = Path.Combine(steamAppsDir, "appmanifest_" + DefaultMuseDashAppId + ".acf");
            if (File.Exists(defaultAcf)) {
                try {
                    string text = File.ReadAllText(defaultAcf, Encoding.UTF8);
                    string installDir = ParseVdfValue(text, "installdir");
                    string appId = ParseNumericAppId(ParseVdfValue(text, "appid"));
                    if (IsLibraryInstallFolder(installDir)) {
                        string exe = Path.Combine(steamAppsDir, "common", installDir, GameExeName);
                        if (File.Exists(exe)) {
                            foundAppId = string.IsNullOrEmpty(appId) ? DefaultMuseDashAppId : appId;
                            return exe;
                        }
                    }
                } catch { }
            }

            // 2. Check steamapps\common\Muse Dash\MuseDash.exe directly
            string directExe = Path.Combine(Path.Combine(steamAppsDir, "common"), Path.Combine(DefaultGameFolderName, GameExeName));
            if (File.Exists(directExe)) {
                foundAppId = FindAppIdForInstallDir(steamAppsDir, DefaultGameFolderName);
                return directExe;
            }

            // 3. Scan other appmanifest_*.acf in case installdir or appid differs
            try {
                foreach (string acf in Directory.GetFiles(steamAppsDir, "appmanifest_*.acf")) {
                    try {
                        string text = File.ReadAllText(acf, Encoding.UTF8);
                        string installDir = ParseVdfValue(text, "installdir");
                        string name = ParseVdfValue(text, "name");
                        bool matches =
                            string.Equals(installDir, DefaultGameFolderName, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(name, DefaultGameFolderName, StringComparison.OrdinalIgnoreCase);
                        if (!matches || !IsLibraryInstallFolder(installDir)) continue;

                        string exe = Path.Combine(steamAppsDir, "common", installDir, GameExeName);
                        if (File.Exists(exe)) {
                            foundAppId = ParseNumericAppId(ParseVdfValue(text, "appid"));
                            return exe;
                        }
                    } catch { }
                }
            } catch { }

            return string.Empty;
        }

        internal static bool IsLibraryInstallFolder(string name) {
            return !string.IsNullOrWhiteSpace(name) && name != "." && name != ".." &&
                name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }

        private static string FindAppIdForInstallDir(string steamAppsDir, string installDirName) {
            if (string.IsNullOrEmpty(steamAppsDir) || string.IsNullOrEmpty(installDirName) || !Directory.Exists(steamAppsDir)) {
                return string.Empty;
            }
            try {
                string defaultAcf = Path.Combine(steamAppsDir, "appmanifest_" + DefaultMuseDashAppId + ".acf");
                if (File.Exists(defaultAcf)) {
                    string text = File.ReadAllText(defaultAcf, Encoding.UTF8);
                    string dir = ParseVdfValue(text, "installdir");
                    if (string.Equals(dir, installDirName, StringComparison.OrdinalIgnoreCase)) {
                        string id = ParseNumericAppId(ParseVdfValue(text, "appid"));
                        return string.IsNullOrEmpty(id) ? DefaultMuseDashAppId : id;
                    }
                }

                foreach (string acf in Directory.GetFiles(steamAppsDir, "appmanifest_*.acf")) {
                    try {
                        string text = File.ReadAllText(acf, Encoding.UTF8);
                        string dir = ParseVdfValue(text, "installdir");
                        if (string.Equals(dir, installDirName, StringComparison.OrdinalIgnoreCase)) {
                            string id = ParseNumericAppId(ParseVdfValue(text, "appid"));
                            if (!string.IsNullOrEmpty(id)) return id;
                        }
                    } catch { }
                }
            } catch { }
            return string.Empty;
        }

        private static string FindFromRunningProcess(string processName) {
            try {
                Process[] procs = Process.GetProcessesByName(processName);
                try {
                    foreach (Process p in procs) {
                        try {
                            string fn = p.MainModule != null ? p.MainModule.FileName : null;
                            if (!string.IsNullOrEmpty(fn) && File.Exists(fn)) return fn;
                        } catch { }
                    }
                } finally {
                    foreach (Process p in procs) p.Dispose();
                }
            } catch { }
            return string.Empty;
        }

        private static string ScanFixedDrivesForGame() {
            string[] relPaths = new[] {
                @"Program Files (x86)\Steam\steamapps\common\Muse Dash\MuseDash.exe",
                @"Program Files\Steam\steamapps\common\Muse Dash\MuseDash.exe",
                @"Steam\steamapps\common\Muse Dash\MuseDash.exe",
                @"SteamLibrary\steamapps\common\Muse Dash\MuseDash.exe",
                @"Games\Steam\steamapps\common\Muse Dash\MuseDash.exe",
                @"Games\SteamLibrary\steamapps\common\Muse Dash\MuseDash.exe",
                @"Game\Steam\steamapps\common\Muse Dash\MuseDash.exe",
                @"Game\SteamLibrary\steamapps\common\Muse Dash\MuseDash.exe",
                @"Muse Dash\MuseDash.exe"
            };

            try {
                foreach (DriveInfo drive in DriveInfo.GetDrives()) {
                    try {
                        if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                        string root = drive.RootDirectory.FullName;
                        foreach (string rel in relPaths) {
                            string candidate = Path.Combine(root, rel);
                            if (File.Exists(candidate)) return candidate;
                        }
                    } catch { }
                }
            } catch { }
            return string.Empty;
        }

        private static string ExtractExeFromCommand(string cmd) {
            if (string.IsNullOrEmpty(cmd)) return string.Empty;
            string trimmed = cmd.Trim();
            if (trimmed.StartsWith("\"", StringComparison.Ordinal)) {
                int end = trimmed.IndexOf('"', 1);
                if (end > 1) return NormalizePath(trimmed.Substring(1, end - 1));
            }
            int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0) {
                return NormalizePath(trimmed.Substring(0, exeIdx + 4));
            }
            return string.Empty;
        }

        public static string ParseNumericAppId(string raw) {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            uint val;
            return uint.TryParse(raw.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out val) && val > 0
                ? val.ToString(CultureInfo.InvariantCulture) : string.Empty;
        }

        private static string NormalizePath(string path) {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            string s = path.Trim().Trim('"').Replace('/', '\\');
            while (s.Length > 3 && s.EndsWith("\\", StringComparison.Ordinal)) {
                s = s.Substring(0, s.Length - 1);
            }
            return s;
        }
    }
}
