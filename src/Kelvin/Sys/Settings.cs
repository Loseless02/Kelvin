using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace Kelvin.Sys
{
    [DataContract]
    public sealed class GameProfile
    {
        [DataMember] public string Exe = "";         // e.g. "GTA5.exe"
        [DataMember] public string Name = "";        // shown in the list
        [DataMember] public string Path = "";
        [DataMember] public bool Enabled = true;
        [DataMember] public int AsusMode = -1;       // -1 leave alone, else AsusAcpi.Balanced/Turbo/Silent
        [DataMember] public int WinPower = -1;       // -1 leave alone, 0 efficiency, 1 balanced, 2 performance
        [DataMember] public uint Priority;           // 0 leave alone, else priority class
        [DataMember] public bool GpuHighPerf;        // Windows "High performance" GPU = the NVIDIA card
        [DataMember] public int FpsCap;              // 0 = no cap (NVIDIA)
        [DataMember] public bool LowLatency;         // NVIDIA low latency mode "On"
        [DataMember] public bool MaxPower;           // NVIDIA "Prefer maximum performance"
        [DataMember] public int VSync = -1;          // -1 app decides, 0 off, 1 on
        [DataMember] public string Source = "";      // Steam, Epic… when found by the scanner
        [DataMember] public int TexQuality = -1;     // -1 driver, 0 high quality, 1 quality, 2 performance, 3 high performance
        [DataMember] public int Aniso;               // 0 app decides, else 2/4/8/16
        [DataMember] public int Fxaa = -1;           // -1 driver, 0 off, 1 on
        [DataMember] public int ShaderCache = -1;    // -1 driver, 0 off, 1 on

        // DataContract skips constructors: start from the same defaults as new GameProfile().
        [OnDeserializing] void Defaults(StreamingContext c) { var d = new GameProfile(); foreach (var f in GetType().GetFields()) f.SetValue(this, f.GetValue(d)); }
    }

    [DataContract]
    public sealed class Settings
    {
        [DataMember] public int AsusMode = -1;            // last mode the user picked
        [DataMember] public bool SyncWindowsPower = true;  // move Windows' power slider with the ASUS mode
        [DataMember] public int AutoModeAc = -1;           // mode to switch to when plugged in, -1 = off
        [DataMember] public int AutoModeBattery = -1;      // mode to switch to on battery, -1 = off
        [DataMember] public int OverlayMode = 1;           // 0 off, 1 only in games, 2 always
        [DataMember] public int OverlayCorner;             // 0 TL, 1 TR, 2 BL, 3 BR
        [DataMember] public double OverlayScale = 1.0;
        [DataMember] public bool OverlayCompact;           // one line instead of a block
        [DataMember] public int OverlayItems = 0xFF;       // bit flags, see Overlay
        [DataMember] public bool CloseToTray = true;
        [DataMember] public bool Animations = true;
        [DataMember] public bool Tips = true;                     // mascot hover tips + page tips
        [DataMember] public List<string> TipsSeen = new List<string>();
        [DataMember] public string Theme = "night";               // night, black, graphite, ocean
        [DataMember] public string Accent1 = "#34D399";
        [DataMember] public string Accent2 = "";                  // "" = no gradient
        [DataMember] public string Language = "";                 // "" = follow Windows, "tr", "en"
        [DataMember] public int BatteryLimit = 100;
        [DataMember] public bool StudioDriver;
        [DataMember] public string LastDriverCheck = "";
        [DataMember] public int TempWarn = 90;
        [DataMember] public List<GameProfile> Games = new List<GameProfile>();
        [DataMember] public List<string> IgnoredGames = new List<string>();   // exes the user removed; the scanner skips them

        // instant replay
        [DataMember] public bool ReplayOn;
        [DataMember] public int ReplaySeconds = 120;
        [DataMember] public int ReplayFps = 60;
        [DataMember] public int ReplayQuality = 1;          // 0..3, see Replay.Mbps
        [DataMember] public string ReplayDisplay = "";      // \.\DISPLAYn, "" = main screen
        [DataMember] public string ReplayAudioOut = "";     // device id, "" = Windows default, "-" = none
        [DataMember] public string ReplayMic = "";
        [DataMember] public int ReplaySysVolume = 100;
        [DataMember] public int ReplayMicVolume = 100;
        [DataMember] public string ReplayFolder = "";
        [DataMember] public bool ReplayCursor = true;
        [DataMember] public bool ReplayPauseOnBattery = true;
        [DataMember] public int ReplayHotkey;               // old 0.1 setting, migrated into Hotkeys
        [DataMember] public int ReplayHeight;
        [DataMember] public string CamDevice = "";          // dshow name, "" = no webcam
        [DataMember] public int CamCorner = 1;              // 0 TL, 1 TR, 2 BL, 3 BR
        [DataMember] public int CamSize = 1;                // 0 small, 1 medium, 2 large
        [DataMember] public bool CamMirror = true;
        [DataMember] public bool CamInReplay;
        [DataMember] public bool CamInRecord = true;               // 0 = screen's own resolution, else 1440/1080/720/480
        [DataMember] public Dictionary<string, string> Hotkeys = new Dictionary<string, string>(); // action id -> "Ctrl+Shift+O"
        [DataMember] public string OverlayScreen = "";      // "" = the game's screen, "*" = every screen, else \\.\DISPLAYn

        [OnDeserializing] void Defaults(StreamingContext c) { var d = new Settings(); foreach (var f in GetType().GetFields()) f.SetValue(this, f.GetValue(d)); }

        public static string Dir => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kelvin");
        static string FilePath => System.IO.Path.Combine(Dir, "settings.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    using (var f = File.OpenRead(FilePath))
                    {
                        var s = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(f);
                        if (s.Games == null) s.Games = new List<GameProfile>();
                        if (s.OverlayScale < 0.6 || s.OverlayScale > 2.5) s.OverlayScale = 1;
                        return s;
                    }
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string tmp = FilePath + ".tmp";
                using (var f = File.Create(tmp)) new DataContractJsonSerializer(typeof(Settings)).WriteObject(f, this);
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
            }
            catch { }
        }
    }
}
