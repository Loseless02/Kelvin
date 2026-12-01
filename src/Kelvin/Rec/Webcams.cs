using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Kelvin.Rec
{
    /// <summary>Cameras as ffmpeg's DirectShow input sees them (the names it accepts back).</summary>
    public static class Webcams
    {
        public static List<string> List()
        {
            var list = new List<string>();
            string exe = FfmpegTool.Find();
            if (exe == null) return list;
            try
            {
                var psi = new ProcessStartInfo(exe, "-hide_banner -list_devices true -f dshow -i dummy")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, StandardErrorEncoding = System.Text.Encoding.UTF8 };
                using (var p = Process.Start(psi))
                {
                    string text = p.StandardError.ReadToEnd();
                    p.WaitForExit(5000);
                    foreach (Match m in Regex.Matches(text, @"""([^""]+)"" \(video\)")) list.Add(m.Groups[1].Value);
                }
            }
            catch { }
            return list;
        }
    }
}
