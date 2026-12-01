using System;
using System.IO;

namespace Kelvin
{
    /// <summary>Small event log (%APPDATA%\Kelvin\kelvin.log): what Kelvin changed and when. Capped at 256 KB.</summary>
    static class Log
    {
        static readonly object gate = new object();

        public static void Write(string msg)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Sys.Settings.Dir);
                    string path = Path.Combine(Sys.Settings.Dir, "kelvin.log");
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 256 * 1024) File.Delete(path);
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}
