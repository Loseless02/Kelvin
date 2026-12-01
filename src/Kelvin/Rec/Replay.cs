using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kelvin.Sys;

namespace Kelvin.Rec
{
    /// <summary>
    /// Instant replay. ffmpeg grabs the screen with Desktop Duplication and encodes on the GPU
    /// that drives that screen (NVENC / Quick Sync / AMF), writing 2-second MPEG-TS pieces into a
    /// rotating folder. Kelvin feeds it sound (speakers via loopback + microphone) through stdin.
    /// Saving glues the newest pieces into an MP4 without re-encoding, so it is instant.
    /// </summary>
    public sealed class Replay : IDisposable
    {
        public enum State { Off, Starting, Running, Failed }

        /// <summary>true: a normal recording into one MP4 (start/stop) instead of the rolling replay buffer.</summary>
        readonly bool recorder;
        string label, recordFile;
        int part;
        public string RecordFile => recordFile;
        public DateTime RecordStarted { get; private set; }
        /// <summary>The webcam could not be opened (busy in another app): recording went on without it.</summary>
        public bool CameraFailed { get; private set; }
        bool camOff;

        public Replay(bool recorder = false) { this.recorder = recorder; }

        public State Now { get; private set; } = State.Off;
        public string Info { get; private set; } = "";
        public string Encoder { get; private set; } = "";
        public string DisplayLabel { get; private set; } = "";
        public event Action Changed;

        const int SegmentSeconds = 2;
        static readonly string SegRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kelvin", "replay");
        /// <summary>One folder per Kelvin process, so a second copy (or a self-test) never mixes pieces.</summary>
        static readonly string SegDir = Path.Combine(SegRoot, Process.GetCurrentProcess().Id.ToString());

        static Replay()
        {
            // folders left by Kelvin processes that are gone (crash, power cut)
            try
            {
                foreach (var dir in Directory.GetDirectories(SegRoot))
                    if (int.TryParse(Path.GetFileName(dir), out int pid) && !Alive(pid)) Directory.Delete(dir, true);
                foreach (var f in Directory.GetFiles(SegRoot, "*.ts")) File.Delete(f);   // 0.1 layout
            }
            catch { }
        }

        static bool Alive(int pid) { try { using (var p = Process.GetProcessById(pid)) return !p.HasExited; } catch { return false; } }
        /// <summary>Bitrate that keeps fast motion clean: ~20 Mbps for 1080p60, scaled by pixels and frame rate.</summary>
        public static int Kbps(int w, int h, int fps) => (int)(20000 * (double)w * h / (1920 * 1080) * Math.Pow(fps / 60.0, 0.75));

        readonly object gate = new object();
        Settings s;
        Process ff;
        Child child;
        Thread audio;
        volatile bool audioRun, wanted;
        readonly Queue<string> errLines = new Queue<string>();
        readonly List<DateTime> crashes = new List<DateTime>();
        int encoderTry;
        string startedEncoder;

        public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kelvin");
        public string Folder => string.IsNullOrEmpty(s?.ReplayFolder) ? DefaultFolder : s.ReplayFolder;

        string Tag => recorder ? "record" : "replay";

        void Set(State st, string info)
        {
            Now = st; Info = info;
            Log.Write(Tag + ": " + st + " " + info);
            Changed?.Invoke();
        }

        public void Start(Settings settings, string clipLabel = null)
        {
            lock (gate)
            {
                Kill();
                s = settings;
                wanted = true;
                encoderTry = 0;
                part = 0;
                camOff = false;
                CameraFailed = false;
                crashes.Clear();
                label = clipLabel;
                RecordStarted = DateTime.Now;
                Launch();
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                wanted = false;
                Kill();
                if (!recorder) RemoveSegDir();
                Set(State.Off, "");
            }
        }

        /// <summary>Restart with new settings if running.</summary>
        public void Restart(Settings settings)
        {
            if (!wanted || recorder) return;   // a recording keeps the settings it started with
            lock (gate) { Kill(); s = settings; encoderTry = 0; camOff = false; Launch(); }
        }

        // ---------- ffmpeg ----------
        void Launch()
        {
            string exe = FfmpegTool.Find();
            if (exe == null) { Set(State.Failed, "ffmpeg bulunamadı. 'ffmpeg'i indir' ile kur."); return; }

            var displays = Displays.List();
            var d = displays.FirstOrDefault(x => x.Device == s.ReplayDisplay) ?? displays.FirstOrDefault(x => x.Primary) ?? displays.FirstOrDefault();
            if (d == null) { Set(State.Failed, "Ekran bulunamadı"); return; }
            DisplayLabel = d.Label;

            var encoders = EncodersFor(d.Vendor);
            if (encoderTry >= encoders.Length) { Set(State.Failed, "Hiçbir kodlayıcı çalışmadı. " + LastError()); return; }
            var (encName, filterTail, encArgs) = encoders[encoderTry];

            int fps = s.ReplayFps <= 30 ? 30 : s.ReplayFps >= 120 ? 120 : 60;
            int outH = s.ReplayHeight > 0 && s.ReplayHeight < d.Height ? s.ReplayHeight : d.Height;
            int outW = outH == d.Height ? d.Width : (int)Math.Round(d.Width * (double)outH / d.Height / 2) * 2;
            int kbps = Kbps(outW, outH, fps);
            if (outH != d.Height)
            {
                // GPU-side scalers (scale_d3d11 / CUDA) fail on common laptop drivers, so downscale on the CPU
                // with the cheapest filter; the encoder still runs on the GPU.
                filterTail = $",hwdownload,format=bgra,scale={outW}:{outH}:flags=fast_bilinear,format=nv12";
            }
            int wrap = Math.Max(4, s.ReplaySeconds / SegmentSeconds + 4);

            // webcam picture-in-picture: frames have to meet on the CPU to be combined
            string cam = !camOff && !string.IsNullOrEmpty(s.CamDevice) && (recorder ? s.CamInRecord : s.CamInReplay) ? s.CamDevice : null;
            string camInput = "", graph;
            string grabBase = $"ddagrab=output_idx={d.Output}:framerate={fps}:draw_mouse={(s.ReplayCursor ? 1 : 0)}";
            if (cam != null)
            {
                int camH = (int)(outH * (s.CamSize <= 0 ? 0.20 : s.CamSize == 1 ? 0.27 : 0.36)) / 2 * 2;
                int m = Math.Max(8, outH / 40);
                string x = s.CamCorner == 1 || s.CamCorner == 3 ? $"W-w-{m}" : $"{m}";
                string y = s.CamCorner >= 2 ? $"H-h-{m}" : $"{m}";
                string screen = outH != d.Height ? $"scale={outW}:{outH}:flags=fast_bilinear," : "";
                camInput = $"-f dshow -rtbufsize 64M -thread_queue_size 64 -i video=\"{cam.Replace("\"", "")}\" ";
                graph = $"{grabBase},hwdownload,format=bgra,{screen}format=bgra[s];" +
                        $"[1:v]scale=-2:{camH}{(s.CamMirror ? ",hflip" : "")},format=bgra[c];" +
                        $"[s][c]overlay={x}:{y}:eof_action=pass,format={(encName == "libx264" ? "yuv420p" : "nv12")}[v]";
            }
            else graph = grabBase + filterTail + "[v]";

            string output;
            if (recorder)
            {
                Directory.CreateDirectory(Folder);
                string name = SafeName(label ?? "Kayıt");
                recordFile = Path.Combine(Folder, $"{name} {RecordStarted:yyyy-MM-dd HH-mm-ss}{(part > 0 ? $" ({part + 1})" : "")}.mp4");
                // fragmented MP4: whatever was recorded stays playable even if Kelvin or Windows dies mid-recording
                output = $"-shortest -movflags +frag_keyframe+empty_moov+default_base_moof -f mp4 \"{recordFile}\"";
            }
            else
            {
                Directory.CreateDirectory(SegDir);
                CleanSegments();
                output = $"-f segment -segment_time {SegmentSeconds} -segment_format mpegts -segment_wrap {wrap} -reset_timestamps 0 \"{Path.Combine(SegDir, "s%03d.ts")}\"";
            }

            string hw = $"-init_hw_device d3d11va=dx:{d.Adapter} " + (encName == "h264_qsv" && cam == null ? "-init_hw_device qsv=qs@dx " : "") + "-filter_hw_device dx";
            if (cam != null && encName == "h264_qsv") filterTail = "";
            string enc = string.Format(encArgs, kbps, kbps * 3 / 2, kbps * 2, fps * SegmentSeconds);
            string args = $"-hide_banner -loglevel warning -nostats -y {hw} " +
                $"-thread_queue_size 1024 -f f32le -ar {AudioSource.OutRate} -ac 2 -i pipe:0 {camInput}" +
                $"-filter_complex \"{graph}\" -map [v] -map 0:a {enc} -c:a aac -b:a 192k {output}";

            errLines.Clear();
            Encoder = encName;
            startedEncoder = encName;
            Set(State.Starting, "Başlıyor…");
            try
            {
                child = Child.Start(exe, args, withStdin: true);
                child.ErrorLine += line => { lock (errLines) { errLines.Enqueue(line); while (errLines.Count > 20) errLines.Dequeue(); } };
                ff = child.Process;
                ff.EnableRaisingEvents = true;
                var mine = ff;
                ff.Exited += (o, e) => OnExited(mine);
            }
            catch (Exception ex) { Set(State.Failed, "ffmpeg başlatılamadı: " + ex.Message); return; }

            StartAudio(child.StdIn);
            Watch(ff, encName, fps, kbps, $"{outH}p" + (cam != null ? " · " + "kamera" : ""));
        }

        static string SafeName(string label)
        {
            string name = new string(label.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch)).ToArray()).Trim();
            return name.Length == 0 ? "Kayıt" : name;
        }

        /// <summary>
        /// Running = new pieces keep arriving. No new piece for 10 s means ffmpeg hung
        /// (driver reset, display change): kill it and the exit handler restarts it.
        /// </summary>
        void Watch(Process mine, string encName, int fps, int kbps, string res)
        {
            new Thread(() =>
            {
                var started = DateTime.UtcNow;
                while (true)
                {
                    Thread.Sleep(1000);
                    lock (gate)
                    {
                        if (ff != mine || mine.HasExited) return;
                        DateTime newest = DateTime.MinValue;
                        try
                        {
                            if (recorder) { var fi = new FileInfo(recordFile); if (fi.Exists && fi.Length > 0) newest = fi.LastWriteTimeUtc; }
                            else foreach (var f in new DirectoryInfo(SegDir).GetFiles("*.ts")) if (f.LastWriteTimeUtc > newest) newest = f.LastWriteTimeUtc;
                        }
                        catch { }
                        if (newest > started && Now != State.Running)
                            Set(State.Running, (recorder ? "Kaydediliyor" : $"Son {Fmt(s.ReplaySeconds)} tutuluyor") + $" · {EncoderLabel(encName)} · {res} · {fps} FPS · {kbps / 1000.0:0.#} Mbps");
                        var quiet = DateTime.UtcNow - (newest > started ? newest : started);
                        if (quiet.TotalSeconds > (Now == State.Running ? 10 : 25))
                        {
                            Log.Write(Tag + ": nothing written for " + (int)quiet.TotalSeconds + " s, restarting ffmpeg");
                            try { mine.Kill(); } catch { }
                            return;
                        }
                    }
                }
            }) { IsBackground = true, Name = "Kelvin " + Tag + " watch" }.Start();
        }

        /// <summary>(name, filter tail after ddagrab, encoder args {0}=kbps {1}=max {2}=buf {3}=gop)</summary>
        static (string, string, string)[] EncodersFor(uint vendor)
        {
            var nvenc = ("h264_nvenc", "", "-c:v h264_nvenc -preset p4 -tune hq -rc vbr -b:v {0}k -maxrate {1}k -bufsize {2}k -g {3} -bf 0");
            var qsv = ("h264_qsv", ",hwmap=derive_device=qsv,format=qsv", "-c:v h264_qsv -preset faster -b:v {0}k -maxrate {1}k -bufsize {2}k -g {3} -bf 0");
            var amf = ("h264_amf", "", "-c:v h264_amf -quality speed -rc vbr_peak -b:v {0}k -maxrate {1}k -bufsize {2}k -g {3} -bf 0");
            var x264 = ("libx264", ",hwdownload,format=bgra,format=yuv420p", "-c:v libx264 -preset veryfast -b:v {0}k -maxrate {1}k -bufsize {2}k -g {3} -bf 0");
            switch (vendor)
            {
                case 0x10DE: return new[] { nvenc, x264 };
                case 0x8086: return new[] { qsv, x264 };
                case 0x1002: return new[] { amf, x264 };
                default: return new[] { x264 };
            }
        }

        static string EncoderLabel(string e) => e == "h264_nvenc" ? "NVIDIA NVENC" : e == "h264_qsv" ? "Intel Quick Sync" : e == "h264_amf" ? "AMD AMF" : "işlemci (x264)";
        public static string Fmt(int seconds) => seconds < 60 ? seconds + " sn" : seconds % 60 == 0 ? seconds / 60 + " dk" : $"{seconds / 60} dk {seconds % 60} sn";

        string LastError() { lock (errLines) return errLines.LastOrDefault(l => l.Trim().Length > 0) ?? ""; }

        void OnExited(Process p)
        {
            lock (gate)
            {
                if (p != ff) return;            // an old process we replaced
                StopAudio();
                if (!wanted) return;
                string err = LastError();
                Log.Write($"{Tag}: ffmpeg exited {SafeExit(p)} ({startedEncoder}): {err}");
                if (Now == State.Starting && !camOff && (err.Contains("dshow") || err.Contains("video=") || err.Contains("I/O error") || err.Contains("Could not run graph")))
                {
                    camOff = true; CameraFailed = true;
                    Log.Write(Tag + ": webcam unavailable, going on without it");
                    Launch();
                    return;
                }
                // Encoder could not even open: try the next one (e.g. software x264).
                if (Now == State.Starting && (err.Contains("encoder") || err.Contains("Encode") || err.Contains("qsv") || err.Contains("hwmap") || err.Contains("nvenc") || err.Contains("amf")))
                {
                    encoderTry++;
                    Launch();
                    return;
                }
                bool ranLong = false;
                try { ranLong = (DateTime.Now - p.StartTime).TotalSeconds > 20; } catch { }
                if (!ranLong) crashes.Add(DateTime.Now);
                crashes.RemoveAll(t => (DateTime.Now - t).TotalMinutes > 5);
                if (crashes.Count > 3) { Set(State.Failed, "Kayıt sürekli duruyor: " + err); return; }
                Set(State.Starting, "Ekran yakalama koptu (ekran değişti ya da sürücü yenilendi), yeniden bağlanıyor…");
                if (recorder) part++;   // the file so far is complete and playable; go on in a new one
                Task.Delay(ranLong ? 3000 : 2000).ContinueWith(_ => { lock (gate) if (wanted && ff == p) Launch(); });
            }
        }

        static string SafeExit(Process p) { try { return p.ExitCode.ToString(); } catch { return "?"; } }

        void Kill()
        {
            // closing the audio pipe ends the recording cleanly (-shortest), so close it before waiting
            try { if (recorder) child?.StdIn?.Close(); } catch { }
            StopAudio();
            var p = ff;
            var c = child;
            ff = null; child = null;
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    try { c?.StdIn?.Close(); } catch { }   // end of audio lets ffmpeg finish cleanly
                    if (!p.WaitForExit(recorder ? 8000 : 3000)) p.Kill();
                }
            }
            catch { }
            c?.Dispose();
        }

        static void CleanSegments()
        {
            try { foreach (var f in Directory.EnumerateFiles(SegDir, "*.ts")) File.Delete(f); } catch { }
        }

        static void RemoveSegDir() { try { Directory.Delete(SegDir, true); } catch { } }

        // ---------- audio ----------
        void StartAudio(Stream sink)
        {
            audioRun = true;
            string outId = s.ReplayAudioOut, micId = s.ReplayMic;
            float sysVol = s.ReplaySysVolume / 100f, micVol = s.ReplayMicVolume / 100f;
            audio = new Thread(() => AudioLoop(sink, outId, micId, sysVol, micVol)) { IsBackground = true, Name = "Kelvin audio", Priority = ThreadPriority.AboveNormal };
            audio.SetApartmentState(ApartmentState.MTA);
            audio.Start();
        }

        void StopAudio()
        {
            audioRun = false;
            var t = audio;
            audio = null;
            if (t != null && t != Thread.CurrentThread) t.Join(1500);
        }

        /// <summary>
        /// Paced by the wall clock, not by the devices: loopback goes quiet when nothing plays,
        /// so missing sound is written as silence and the track never drifts from the video.
        /// </summary>
        void AudioLoop(Stream sink, string outId, string micId, float sysVol, float micVol)
        {
            var sources = new List<(AudioSource src, FloatQueue q)>();
            void Open(string id, bool loopback, float vol)
            {
                if (id == "-") return;
                try { sources.Add((new AudioSource(id, loopback) { Volume = vol }, new FloatQueue())); }
                catch (Exception ex) { Log.Write("replay: audio device failed: " + ex.Message); }
            }
            Open(outId, true, sysVol);
            Open(micId, false, micVol);
            Log.Write($"replay: audio sources {sources.Count}");

            const int rate = AudioSource.OutRate;
            var clock = Stopwatch.StartNew();
            long written = 0;
            var bytes = new byte[rate / 10 * 8 * 4];
            var mix = new float[rate / 10 * 2 * 4];
            try
            {
                while (audioRun)
                {
                    Thread.Sleep(10);
                    foreach (var (src, q) in sources) src.Read(q);
                    long target = (long)((clock.Elapsed.TotalSeconds - 0.08) * rate);
                    int need = (int)Math.Min(target - written, mix.Length / 2);
                    if (need <= 0) continue;
                    Array.Clear(mix, 0, need * 2);
                    foreach (var (_, q) in sources)
                    {
                        // keep latency bounded if a device runs fast
                        if (q.Frames > need + rate / 4) q.DropFrames(q.Frames - need - rate / 20);
                        int take = Math.Min(need, q.Frames);
                        for (int i = 0; i < take * 2; i++) mix[i] += q.Take();
                    }
                    for (int i = 0; i < need * 2; i++)
                    {
                        if (mix[i] > 1f) mix[i] = 1f; else if (mix[i] < -1f) mix[i] = -1f;
                    }
                    Buffer.BlockCopy(mix, 0, bytes, 0, need * 8);
                    sink.Write(bytes, 0, need * 8);
                    written += need;
                }
            }
            catch (IOException) { }      // ffmpeg went away; OnExited handles it
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Write("replay: audio loop died: " + ex.Message); }
            finally { foreach (var (src, _) in sources) src.Dispose(); }
        }

        // ---------- saving ----------
        /// <summary>Glues the newest pieces into an MP4 in the clips folder. Returns its path.</summary>
        public string Save(string clipName)
        {
            if (Now != State.Running) throw new InvalidOperationException("Anlık tekrar çalışmıyor");
            string exe = FfmpegTool.Find() ?? throw new InvalidOperationException("ffmpeg yok");
            var pieces = new DirectoryInfo(SegDir).GetFiles("*.ts").Where(f => f.Length > 4096)
                .OrderBy(f => f.LastWriteTimeUtc).ToList();
            int count = (int)Math.Ceiling(s.ReplaySeconds / (double)SegmentSeconds) + 1;
            pieces = pieces.Skip(Math.Max(0, pieces.Count - count)).ToList();
            if (pieces.Count == 0) throw new InvalidOperationException("Henüz kayıt birikmedi");

            // Copy first: ffmpeg keeps rotating the files while we work.
            string work = Path.Combine(Path.GetTempPath(), "kelvin-clip-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            try
            {
                var copies = new List<string>();
                for (int i = 0; i < pieces.Count; i++)
                {
                    string dst = Path.Combine(work, i.ToString("D3") + ".ts");
                    using (var src = new FileStream(pieces[i].FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var o = File.Create(dst)) src.CopyTo(o);
                    copies.Add(dst);
                }
                Directory.CreateDirectory(Folder);
                string name = SafeName(clipName ?? "Masaüstü");
                string outFile = Path.Combine(Folder, $"{name} {DateTime.Now:yyyy-MM-dd HH-mm-ss}.mp4");
                var err = new StringBuilder();
                using (var c = Child.Start(exe, $"-hide_banner -loglevel error -y -i \"concat:{string.Join("|", copies)}\" -c copy -bsf:a aac_adtstoasc -movflags +faststart \"{outFile}\"", withStdin: false))
                {
                    c.ErrorLine += l => { lock (err) err.AppendLine(l); };
                    if (!c.Process.WaitForExit(60000)) { try { c.Process.Kill(); } catch { } }
                    if (!File.Exists(outFile) || new FileInfo(outFile).Length == 0) throw new InvalidOperationException("Birleştirilemedi: " + err.ToString().Trim());
                }
                Log.Write("replay: saved " + outFile);
                return outFile;
            }
            finally { try { Directory.Delete(work, true); } catch { } }
        }

        public void Dispose() => Stop();
    }
}
