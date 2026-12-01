using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace Kelvin.Rec
{
    /// <summary>Finds ffmpeg on the machine, or fetches the BtbN Windows build (checksum-verified).</summary>
    public static class FfmpegTool
    {
        const string Release = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/";
        const string Zip = "ffmpeg-master-latest-win64-gpl.zip";

        public static string OwnCopy => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kelvin", "ffmpeg.exe");

        static string cached;
        static DateTime cachedAt;

        /// <summary>Find(), remembered for 10 s (the replay page asks every second).</summary>
        public static string FindCached()
        {
            if ((DateTime.UtcNow - cachedAt).TotalSeconds > 10 || cached == null) { cached = Find(); cachedAt = DateTime.UtcNow; }
            return cached;
        }

        public static string Find()
        {
            string exeDir = Path.GetDirectoryName(typeof(FfmpegTool).Assembly.Location);
            var candidates = new[]
            {
                Path.Combine(exeDir, "ffmpeg.exe"),
                OwnCopy,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet\Links\ffmpeg.exe"),
            }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(d => d.Length > 0).Select(d => Path.Combine(d.Trim(), "ffmpeg.exe")));
            foreach (var c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return null;
        }

        /// <summary>~200 MB download; only ffmpeg.exe is kept.</summary>
        public static string Download(Action<double> progress, CancellationToken ct)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Directory.CreateDirectory(Path.GetDirectoryName(OwnCopy));
            string zipPath = Path.Combine(Path.GetTempPath(), "kelvin-" + Zip);
            string expected;
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Kelvin";
                expected = wc.DownloadString(Release + "checksums.sha256").Split('\n')
                    .Select(l => l.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    .FirstOrDefault(p => p.Length == 2 && p[1] == Zip)?[0];
            }
            if (expected == null) throw new InvalidOperationException("ffmpeg sağlama toplamı bulunamadı");

            var req = (HttpWebRequest)WebRequest.Create(Release + Zip);
            req.UserAgent = "Kelvin";
            using (var resp = req.GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(zipPath))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dst.Write(buf, 0, n);
                    done += n;
                    if (total > 0) progress?.Invoke((double)done / total);
                }
            }
            try
            {
                string actual;
                using (var f = File.OpenRead(zipPath)) actual = BitConverter.ToString(SHA256.Create().ComputeHash(f)).Replace("-", "").ToLowerInvariant();
                if (actual != expected.ToLowerInvariant()) throw new InvalidOperationException("ffmpeg indirmesi bozuk (sağlama toplamı uyuşmadı)");
                using (var zip = ZipFile.OpenRead(zipPath))
                {
                    var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException("Arşivde ffmpeg.exe yok");
                    entry.ExtractToFile(OwnCopy, true);
                }
                return OwnCopy;
            }
            finally { try { File.Delete(zipPath); } catch { } }
        }
    }
}
