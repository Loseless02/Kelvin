using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Kelvin.Nv
{
    /// <summary>
    /// Driver download/install that lives as long as Kelvin, not as long as the window:
    /// closing the window or switching pages never interrupts it.
    /// </summary>
    public sealed class DriverJob
    {
        public enum St { Idle, Downloading, Ready, Installing, Done, Failed }

        public St State { get; private set; } = St.Idle;
        public double Progress { get; private set; }
        public string Message { get; private set; } = "";
        public DriverInfo Info { get; private set; }
        public string File { get; private set; }
        public bool Busy => State == St.Downloading || State == St.Installing;
        public string Phase { get; private set; } = "";
        public DateTime InstallStarted { get; private set; }
        public event Action Changed;

        CancellationTokenSource cts;

        void Set(St st, string msg) { State = st; Message = msg; Changed?.Invoke(); }

        /// <summary>New lookup result: remembers an installer that is already on disk.</summary>
        public void SetInfo(DriverInfo info)
        {
            if (Busy) return;
            Info = info;
            File = DriverUpdate.Existing(info);
            Set(File != null ? St.Ready : St.Idle, File != null ? "İndirilmiş, kurulmaya hazır." : "");
        }

        public void Cancel() => cts?.Cancel();

        public async Task Download(bool thenInstall, bool clean)
        {
            if (Busy || Info == null) return;
            cts = new CancellationTokenSource();
            var info = Info;
            Progress = 0;
            Set(St.Downloading, "İndiriliyor…");
            try
            {
                File = await Task.Run(() => DriverUpdate.Download(info, p =>
                {
                    if ((int)(p * 1000) != (int)(Progress * 1000)) { Progress = p; Changed?.Invoke(); }
                }, cts.Token));
                Set(St.Ready, "İndirildi, kurulmaya hazır.");
            }
            catch (OperationCanceledException) { Set(St.Idle, "İndirme durduruldu. Tekrar başlatınca kaldığı yerden devam eder."); return; }
            catch (Exception ex) { Set(St.Failed, ex.Message); return; }
            if (thenInstall) await Install(clean);
        }

        public async Task Install(bool clean)
        {
            if (Busy || File == null || !System.IO.File.Exists(File)) return;
            var file = File;
            Phase = "İmza kontrol ediliyor";
            InstallStarted = DateTime.Now;
            Set(St.Installing, "Kuruluyor… ekran birkaç kez kararabilir. Kelvin bu sırada kapanmaz.");
            Core.I.BeginDriverInstall();
            try
            {
                int code = await Task.Run(() => DriverUpdate.Install(file, clean, p => { if (p != Phase) { Phase = p; Changed?.Invoke(); } }));
                // The version Windows now reports is the real verdict; exit codes of NVIDIA's packer vary.
                string now = DriverUpdate.InstalledVersion();
                bool ok = code == 0 || code == 1 || (Info != null && now == Info.Version);
                Log.Write($"driver install exit {code}, installed now {now}");
                if (ok)
                {
                    try { System.IO.File.Delete(file); } catch { }
                    File = null;
                    Set(St.Done, code == 1 ? $"{Info?.Version} kuruldu. Yeniden başlatman önerilir." : $"{Info?.Version} kuruldu.");
                }
                else Set(St.Failed, "Kurulum hata kodu verdi: " + code + ". İndirilen dosya duruyor, tekrar deneyebilirsin.");
            }
            catch (System.ComponentModel.Win32Exception) { Set(St.Ready, "Yönetici izni verilmedi, kurulum yapılmadı."); }
            catch (Exception ex) { File = DriverUpdate.Existing(Info); Set(File != null ? St.Ready : St.Failed, ex.Message); }
            finally { Core.I.EndDriverInstall(); }
        }
    }
}
