using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace Kelvin.Nv
{
    public sealed class DriverInfo
    {
        public string Version, Url, Size, Date, DetailsUrl, Product;
    }

    /// <summary>Asks NVIDIA's own download service for the newest Game Ready driver for this GPU.</summary>
    public static class DriverUpdate
    {
        const string LookupUrl = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=";
        const string DriverUrl = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
            "?func=DriverManualLookup&psid={0}&pfid={1}&osID=57&languageCode=1033&beta=0&isWHQL=1&dltype=-1&dch=1&upCRD={2}&qnf=0&sort1=0&numberOfResults=1";

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var c = new WebClient();
            c.Headers[HttpRequestHeader.UserAgent] = "Kelvin/" + typeof(DriverUpdate).Assembly.GetName().Version;
            return c;
        }

        /// <param name="gpuName">As NVML reports it, e.g. "NVIDIA GeForce GTX 1650".</param>
        /// <param name="studio">Studio driver instead of Game Ready.</param>
        public static DriverInfo Latest(string gpuName, bool notebook, bool studio = false)
        {
            string name = Regex.Replace(gpuName ?? "", @"^NVIDIA\s+", "").Replace(" Laptop GPU", "").Trim();
            using (var c = Client())
            {
                var series = XDocument.Parse(c.DownloadString(LookupUrl + "2")).Descendants("LookupValue")
                    .Select(x => new { Id = (string)x.Element("Value"), Name = (string)x.Element("Name") }).ToList();
                var products = XDocument.Parse(c.DownloadString(LookupUrl + "3")).Descendants("LookupValue")
                    .Select(x => new { Parent = (string)x.Attribute("ParentID"), Id = (string)x.Element("Value"), Name = (string)x.Element("Name") })
                    .Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (products.Count == 0) throw new InvalidOperationException("NVIDIA listesinde bulunamadı: " + name);

                var pick = products.FirstOrDefault(p => IsNotebook(series.FirstOrDefault(x => x.Id == p.Parent)?.Name) == notebook) ?? products[0];
                string json = c.DownloadString(string.Format(DriverUrl, pick.Parent, pick.Id, studio ? 1 : 0));
                string F(string key) { var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\""); return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null; }
                var info = new DriverInfo { Version = F("Version"), Url = F("DownloadURL"), Size = F("DownloadURLFileSize"), Date = F("ReleaseDateTime"), DetailsUrl = F("DetailsURL"), Product = name };
                if (string.IsNullOrEmpty(info.Version) || string.IsNullOrEmpty(info.Url)) throw new InvalidOperationException("Sürücü bilgisi alınamadı");
                return info;
            }
        }

        static bool IsNotebook(string seriesName) => seriesName != null && seriesName.IndexOf("Notebook", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>True when 'latest' is newer than 'installed' (e.g. 621.47 vs 621.40).</summary>
        public static bool IsNewer(string latest, string installed)
        {
            return decimal.TryParse(latest, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var a)
                && decimal.TryParse(installed, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var b)
                && a > b;
        }

        public static string DownloadDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kelvin", "drivers");

        static string FileFor(DriverInfo info) => Path.Combine(DownloadDir, Path.GetFileName(new Uri(info.Url).LocalPath));

        /// <summary>The installer if it was already downloaded completely, else null.</summary>
        public static string Existing(DriverInfo info)
        {
            try { string f = FileFor(info); return File.Exists(f) ? f : null; } catch { return null; }
        }

        /// <summary>
        /// Downloads the installer from NVIDIA's download host only. Resumes a half-finished
        /// download (HTTP Range) and keeps the finished file until it is installed.
        /// </summary>
        public static string Download(DriverInfo info, Action<double> progress, CancellationToken ct)
        {
            var uri = new Uri(info.Url);
            if (uri.Scheme != "https" || !uri.Host.EndsWith(".download.nvidia.com", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Beklenmeyen indirme adresi: " + uri.Host);

            Directory.CreateDirectory(DownloadDir);
            string file = FileFor(info), part = file + ".part";
            if (File.Exists(file)) return file;
            // older driver installers are of no use once a newer one is wanted
            foreach (var old in Directory.GetFiles(DownloadDir))
                if (!string.Equals(old, part, StringComparison.OrdinalIgnoreCase)) try { File.Delete(old); } catch { }

            var drive = new DriveInfo(Path.GetPathRoot(DownloadDir));
            if (drive.AvailableFreeSpace < 3L * 1024 * 1024 * 1024)
                throw new InvalidOperationException("Diskte en az 3 GB boş yer gerekli (indirme + kurulum açılması).");

            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            var req = (HttpWebRequest)WebRequest.Create(uri);
            req.UserAgent = "Kelvin";
            if (have > 0) req.AddRange(have);
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var src = resp.GetResponseStream())
            {
                bool resumed = have > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                if (!resumed) have = 0;
                long total = resp.ContentLength + have, done = have;
                using (var dst = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buf = new byte[1 << 16];
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();   // the .part stays; next time we continue from here
                        dst.Write(buf, 0, n);
                        done += n;
                        if (total > 0) progress?.Invoke((double)done / total);
                    }
                }
                if (resp.ContentLength > 0 && new FileInfo(part).Length < total) throw new IOException("İndirme yarıda kesildi, tekrar dene (kaldığı yerden devam eder).");
            }
            File.Move(part, file);
            return file;
        }

        /// <summary>Refuses anything not Authenticode-signed by NVIDIA.</summary>
        public static void VerifySignature(string file)
        {
            if (!WinTrust.IsTrusted(file)) { TryDelete(file); throw new InvalidOperationException("İmza doğrulanamadı, dosya silindi."); }
            var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
            if (cert.GetNameInfo(X509NameType.SimpleName, false)?.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0)
            {
                TryDelete(file);
                throw new InvalidOperationException("Dosya NVIDIA tarafından imzalanmamış: " + cert.Subject);
            }
        }

        static void TryDelete(string f) { try { File.Delete(f); } catch { } } // Install may still hold it; the caller deletes it after

        /// <summary>
        /// Silent install. The file stays open with writes and deletes denied from the signature
        /// check until the installer has started, so nothing can swap it in between.
        /// Asks for admin (UAC) if Kelvin is not elevated.
        /// </summary>
        public static int Install(string file, bool clean, Action<string> phase = null)
        {
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                VerifySignature(file);
                var psi = new ProcessStartInfo(file, "-s -noreboot" + (clean ? " -clean" : "")) { UseShellExecute = true, Verb = "runas" };
                var p = Process.Start(psi);
                if (p == null) return -1;
                int pid = p.Id;
                using (p)
                {
                    // Poll instead of WaitForExit: the handle of an elevated child can be too weak to wait on,
                    // and the screen resets during the install. Phases come from the helper processes we can see.
                    while (Alive(pid))
                    {
                        phase?.Invoke(Running("drvinst") ? "Windows sürücüyü yüklüyor"
                                    : Running("setup") ? "Sürücü kuruluyor"
                                    : "Dosyalar açılıyor");
                        System.Threading.Thread.Sleep(1000);
                    }
                    try { return p.ExitCode; } catch { return -2; } // -2: finished, exit code not readable
                }
            }
        }

        static bool Alive(int pid)
        {
            try { using (var x = Process.GetProcessById(pid)) return !x.HasExited; }
            catch (ArgumentException) { return false; }
            catch { return true; }
        }

        static bool Running(string name)
        {
            var list = Process.GetProcessesByName(name);
            foreach (var x in list) x.Dispose();
            return list.Length > 0;
        }

        /// <summary>
        /// NVIDIA version as Windows reports it: "32.0.16.2147" -> "621.47".
        /// Fresh from WMI, so it is right even while NVML still holds the old driver.
        /// </summary>
        public static string InstalledVersion()
        {
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController"))
                    foreach (System.Management.ManagementObject o in s.Get())
                        using (o)
                            if (((o["Name"] as string) ?? "").IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                var parts = ((o["DriverVersion"] as string) ?? "").Split('.');
                                if (parts.Length != 4) continue;
                                string digits = (parts[2] + parts[3].PadLeft(4, '0'));
                                digits = digits.Substring(digits.Length - 5);
                                return digits.Substring(0, 3) + "." + digits.Substring(3);
                            }
            }
            catch { }
            return null;
        }
    }

    static class WinTrust
    {
        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, IntPtr data);

        static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        /// <summary>WINTRUST_FILE_INFO (32 bytes) + WINTRUST_DATA (88 bytes), x64 layout.</summary>
        public static bool IsTrusted(string path)
        {
            IntPtr pathPtr = Marshal.StringToHGlobalUni(path);
            IntPtr fileInfo = Marshal.AllocHGlobal(32);
            IntPtr data = Marshal.AllocHGlobal(88);
            try
            {
                for (int i = 0; i < 32; i += 4) Marshal.WriteInt32(fileInfo, i, 0);
                for (int i = 0; i < 88; i += 4) Marshal.WriteInt32(data, i, 0);
                Marshal.WriteInt32(fileInfo, 0, 32);
                Marshal.WriteIntPtr(fileInfo, 8, pathPtr);
                Marshal.WriteInt32(data, 0, 88);
                Marshal.WriteInt32(data, 24, 2);   // WTD_UI_NONE
                Marshal.WriteInt32(data, 32, 1);   // WTD_CHOICE_FILE
                Marshal.WriteIntPtr(data, 40, fileInfo);
                Marshal.WriteInt32(data, 48, 1);   // WTD_STATEACTION_VERIFY
                var g = GenericVerifyV2;
                int rc = WinVerifyTrust(new IntPtr(-1), ref g, data);
                Marshal.WriteInt32(data, 48, 2);   // WTD_STATEACTION_CLOSE
                WinVerifyTrust(new IntPtr(-1), ref g, data);
                return rc == 0;
            }
            finally
            {
                Marshal.FreeHGlobal(data);
                Marshal.FreeHGlobal(fileInfo);
                Marshal.FreeHGlobal(pathPtr);
            }
        }
    }
}
