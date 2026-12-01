using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Kelvin.Sys
{
    public sealed class FoundGame
    {
        public string Name, Exe, Path, Source;
    }

    /// <summary>
    /// Finds installed games from the launchers' own records (Steam, Epic, GOG, EA, Ubisoft,
    /// Rockstar, Riot, Battle.net, Xbox app) and picks the exe the game actually runs as.
    /// </summary>
    public static class GameScanner
    {
        public static List<FoundGame> Scan()
        {
            var found = new List<FoundGame>();
            void Try(Action a) { try { a(); } catch { } }
            Try(() => Steam(found));
            Try(() => Epic(found));
            Try(() => Gog(found));
            Try(() => RegistryInstalls(found, @"SOFTWARE\WOW6432Node\EA Games", "EA"));
            Try(() => RegistryInstalls(found, @"SOFTWARE\WOW6432Node\Electronic Arts", "EA"));
            Try(() => RegistryInstalls(found, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs", "Ubisoft"));
            Try(() => RegistryInstalls(found, @"SOFTWARE\WOW6432Node\Rockstar Games", "Rockstar"));
            Try(() => Uninstall(found));
            Try(() => Xbox(found));
            // one entry per exe
            return found.Where(g => g.Exe != null)
                .GroupBy(g => g.Exe, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        // ---------- launchers ----------
        static readonly Regex SteamSkip = new Regex(@"Redistributable|Proton|Steam Linux Runtime|SteamVR|Steamworks|Wallpaper Engine|Dedicated Server|SDK|^Blender$|OBS Studio|Aseprite|Krita|3DMark|Lossless Scaling|Soundpad|Godot|GameMaker|RPG Maker|Unity Hub|Shotcut|Spacewar", RegexOptions.IgnoreCase);

        static void Steam(List<FoundGame> found)
        {
            string steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            if (steam == null) return;
            var libs = new List<string> { steam.Replace('/', '\\') };
            string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"(.+?)\""))
                    libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            foreach (var lib in libs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                {
                    string text = File.ReadAllText(acf);
                    string name = Field(text, "name"), dir = Field(text, "installdir");
                    if (name == null || dir == null || SteamSkip.IsMatch(name)) continue;
                    // StateFlags bit 4 = fully installed; uninstalled games can leave a manifest and a folder behind
                    if (int.TryParse(Field(text, "StateFlags"), out int flags) && (flags & 4) == 0) continue;
                    Add(found, name, Path.Combine(apps, "common", dir), "Steam");
                }
            }
        }

        static string Field(string vdf, string key)
        {
            var m = Regex.Match(vdf, "\"" + key + "\"\\s+\"(.*?)\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        static void Epic(List<FoundGame> found)
        {
            string dir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
            if (!Directory.Exists(dir)) return;
            foreach (var item in Directory.GetFiles(dir, "*.item"))
            {
                string json = File.ReadAllText(item);
                if (!Regex.IsMatch(json, "\"AppCategories\"\\s*:\\s*\\[[^\\]]*\"games\"")) continue; // skip engines, plugins
                string name = Json(json, "DisplayName"), loc = Json(json, "InstallLocation"), exe = Json(json, "LaunchExecutable");
                if (name == null || loc == null) continue;
                if (!string.IsNullOrEmpty(exe) && File.Exists(Path.Combine(loc, exe)))
                {
                    // the launch exe can be a small bootstrapper; a *-Shipping.exe next to it is the real process
                    string best = PickExe(loc) ?? Path.Combine(loc, exe);
                    found.Add(Make(name, best, "Epic"));
                }
                else Add(found, name, loc, "Epic");
            }
        }

        static string Json(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? Regex.Unescape(m.Groups[1].Value) : null;
        }

        static void Gog(List<FoundGame> found)
        {
            using (var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
            {
                if (root == null) return;
                foreach (var id in root.GetSubKeyNames())
                    using (var k = root.OpenSubKey(id))
                    {
                        string name = k?.GetValue("gameName") as string, exe = k?.GetValue("exe") as string, path = k?.GetValue("path") as string;
                        if (name == null) continue;
                        if (exe != null && File.Exists(exe)) found.Add(Make(name, PickExe(path) ?? exe, "GOG"));
                        else Add(found, name, path, "GOG");
                    }
            }
        }

        static void RegistryInstalls(List<FoundGame> found, string key, string source)
        {
            using (var root = Registry.LocalMachine.OpenSubKey(key))
            {
                if (root == null) return;
                foreach (var sub in root.GetSubKeyNames())
                    using (var k = root.OpenSubKey(sub))
                    {
                        if (k == null || Regex.IsMatch(sub, "Launcher|Social Club|EA Desktop|EA Core|EADM|EA Games|Steam|Patch", RegexOptions.IgnoreCase)) continue;
                        string dir = new[] { "Install Dir", "InstallDir", "InstallFolder", "InstallLocation" }.Select(v => k.GetValue(v) as string).FirstOrDefault(v => !string.IsNullOrEmpty(v));
                        string name = (k.GetValue("DisplayName") as string) ?? sub;
                        if (Regex.IsMatch(name, @"^\d+$")) name = Path.GetFileName((dir ?? "").TrimEnd('\\', '/'));
                        Add(found, name, dir, source);
                    }
            }
        }

        static readonly Regex GamePublisher = new Regex(@"Riot Games|Blizzard|Mojang|Rockstar|Valve|Bethesda|CD PROJEKT|Ubisoft|Electronic Arts|2K|Bandai|Capcom|SEGA|Square Enix|Paradox", RegexOptions.IgnoreCase);
        static readonly Regex NotAGame = new Regex(@"Vanguard|Client|Anti-?Cheat|Launcher|Prerequisite|SDK|Online Services|Redistributable|Runtime|Driver|^EA app$|Social Club|Battle\.net|Agent|Updater|Helper|Overlay", RegexOptions.IgnoreCase);

        static void Uninstall(List<FoundGame> found)
        {
            foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                foreach (var path in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                    using (var root = hive.OpenSubKey(path))
                    {
                        if (root == null) continue;
                        foreach (var sub in root.GetSubKeyNames())
                            using (var k = root.OpenSubKey(sub))
                            {
                                string pub = k?.GetValue("Publisher") as string, name = k?.GetValue("DisplayName") as string, loc = k?.GetValue("InstallLocation") as string;
                                if (pub == null || name == null || string.IsNullOrEmpty(loc) || !GamePublisher.IsMatch(pub) || NotAGame.IsMatch(name)) continue;
                                Add(found, name, loc, PublisherSource(pub));
                            }
                    }
        }

        static string PublisherSource(string pub) =>
            pub.IndexOf("Riot", StringComparison.OrdinalIgnoreCase) >= 0 ? "Riot" :
            pub.IndexOf("Blizzard", StringComparison.OrdinalIgnoreCase) >= 0 ? "Battle.net" :
            pub.IndexOf("Rockstar", StringComparison.OrdinalIgnoreCase) >= 0 ? "Rockstar" : "Yüklü";

        static void Xbox(List<FoundGame> found)
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string root = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
                if (!Directory.Exists(root)) continue;
                foreach (var game in Directory.GetDirectories(root))
                {
                    string content = Path.Combine(game, "Content");
                    if (Directory.Exists(content) && !Path.GetFileName(game).Contains("Launcher")) Add(found, Path.GetFileName(game), content, "Xbox");
                }
            }
        }

        // ---------- which exe is the game ----------
        static readonly Regex SkipExe = new Regex(
            @"^hlds|^hltv|^srcds|unins|setup|install|crash|report|redist|vc_?redist|dxsetup|directx|dotnet|helper|update|patch|anticheat|easyanticheat|battleye|_be\.exe$|^be_|eac|uploader|cef|webhelper|dedicated|server|benchmark|config|settings|editor|7z|python|java|prereq|handler|vulkan|touchup|cleanup|launcher|bootstrap|register|activation|socialclub|overlay|ffmpeg|steamerrorreporter|quicksfv|dowser|mod_?tool|sdk",
            RegexOptions.IgnoreCase);

        /// <summary>Unreal games run as *-Shipping.exe; otherwise the biggest plausible exe wins.</summary>
        public static string PickExe(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            var exes = new List<FileInfo>();
            Collect(new DirectoryInfo(dir), 0, exes);
            var ok = exes.Where(f => !SkipExe.IsMatch(f.Name)).ToList();
            return (ok.FirstOrDefault(f => f.Name.IndexOf("Shipping", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? ok.OrderByDescending(f => f.Length).FirstOrDefault())?.FullName;
        }

        static void Collect(DirectoryInfo d, int depth, List<FileInfo> into)
        {
            if (depth > 4 || into.Count > 600) return;
            try
            {
                into.AddRange(d.GetFiles("*.exe"));
                foreach (var sub in d.GetDirectories())
                    if ((sub.Attributes & FileAttributes.ReparsePoint) == 0 && !Regex.IsMatch(sub.Name, @"^(redist|_CommonRedist|DirectX|Support|Installers?|__Installer|EasyAntiCheat|BattlEye|Tools)$", RegexOptions.IgnoreCase))
                        Collect(sub, depth + 1, into);
            }
            catch { }
        }

        static void Add(List<FoundGame> found, string name, string dir, string source)
        {
            string exe = PickExe(dir?.Replace('/', '\\'));
            if (exe != null) found.Add(Make(name, exe, source));
        }

        static FoundGame Make(string name, string exePath, string source) =>
            new FoundGame { Name = Clean(name), Exe = System.IO.Path.GetFileName(exePath), Path = exePath, Source = source };

        static string Clean(string n) => Regex.Replace(n ?? "", @"\(tm\)|™|®", "", RegexOptions.IgnoreCase).Trim();
    }
}
