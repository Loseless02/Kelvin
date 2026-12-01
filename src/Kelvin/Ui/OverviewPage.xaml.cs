using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Kelvin.Hw;

namespace Kelvin.Ui
{
    public partial class OverviewPage : UserControl, IPage
    {
        public string Title => "Genel bakış";
        public string Sub => "Sıcaklıklar, yükler ve fanlar. Son iki dakika grafikte.";

        public OverviewPage()
        {
            InitializeComponent();
            CpuName.Text = Fmt.CpuShort(Core.I.Sensors.CpuName) + " · " + Core.I.Sensors.Cores + " iş parçacığı";
        }

        public void Update(Snapshot s)
        {
            var c = Core.I;
            var sn = c.Sensors;

            CpuTemp.Text = Fmt.Deg(s.CpuTemp);
            CpuTemp.Foreground = Fmt.TempBrush(s.CpuTemp, 80, 92);
            CpuSpark.Set(sn.CpuTemp.Series(), CpuTemp.Foreground);
            CpuLoad.Text = Fmt.Pct(s.CpuLoad);
            CpuMhz.Text = Fmt.Mhz(s.CpuMhz);
            CpuRange.Text = Fmt.Range(sn.CpuTemp, Fmt.Deg);

            GpuName.Text = string.IsNullOrEmpty(s.GpuName) ? "NVIDIA kartı bulunamadı" : s.GpuName.Replace("NVIDIA ", "");
            GpuTemp.Text = Fmt.Deg(s.GpuTemp);
            GpuTemp.Foreground = Fmt.TempBrush(s.GpuTemp, 75, 87);
            GpuSpark.Set(sn.GpuTemp.Series(), GpuTemp.Foreground);
            GpuLoad.Text = Fmt.Pct(s.GpuLoad);
            GpuMhz.Text = Fmt.Mhz(s.GpuCoreMhz);
            GpuPower.Text = Fmt.W(s.GpuPowerW);
            Vram.Text = double.IsNaN(s.VramUsedMb) ? "—" : Fmt.Gb(s.VramUsedMb) + " / " + Fmt.Gb(s.VramTotalMb);

            RamTotal.Text = Fmt.Gb(s.RamTotalMb) + " toplam";
            RamUsed.Text = Fmt.Gb(s.RamUsedMb);
            RamUsed.Foreground = Fmt.LoadBrush(s.RamLoad);
            RamSpark.Set(sn.Ram.Series(), RamUsed.Foreground);
            RamPct.Text = Fmt.Pct(s.RamLoad);
            var top = c.Processes.GroupBy(p => p.Name).Select(g => (g.Key, Mb: g.Sum(p => p.PrivateMb))).OrderByDescending(x => x.Mb).FirstOrDefault();
            RamTop.Text = top.Key == null ? "—" : top.Key.Replace(".exe", "") + " " + Fmt.Gb(top.Mb);

            FanCpu.Text = s.CpuFanRpm < 0 ? "—" : Fmt.Int(s.CpuFanRpm);
            FanCpu2.Text = Fmt.Rpm(s.CpuFanRpm);
            FanGpu.Text = Fmt.Rpm(s.GpuFanRpm);
            FanSpark.Set(sn.CpuFan.Series(), Fmt.Res("Text2"));
            FanMode.Text = "rpm · " + Fmt.ModeName(c.EffectiveMode) + " mod";

            if (s.HasBattery)
            {
                BatPct.Text = Fmt.Pct(s.BatteryPct);
                BatBar.Value = double.IsNaN(s.BatteryPct) ? 0 : s.BatteryPct;
                BatBar.Foreground = s.BatteryPct < 20 ? Fmt.Res("Hot") : Fmt.Res("Accent");
                string limit = c.S.BatteryLimit < 100 ? " · sınır %" + c.S.BatteryLimit : "";
                BatState.Text = !s.OnAc ? $"Pilde · {Fmt.W(Math.Abs(s.BatteryW))} çekiliyor"
                    : s.BatteryW > 0.5 ? $"Şarj oluyor · {Fmt.W(s.BatteryW)}{limit}"
                    : "Prizde" + limit;
            }
            else { BatPct.Text = "—"; BatState.Text = "Pil yok"; }

            bool hasFps = !double.IsNaN(s.Fps);
            Fps.Text = hasFps ? Fmt.N0(s.Fps) : "—";
            FpsName.Text = hasFps ? s.FpsProcess : c.ActiveGame ?? "Oyun yok";
            FpsMore.Text = hasFps ? $"%1 düşük {Fmt.N0(s.FpsLow1)} · kare {Fmt.N1(s.FrameMs)} ms" : "";
            FpsSpark.Set(hasFps ? sn.Fps.Series() : new double[0], Fmt.Res("Accent"));
            FpsEmpty.Text = hasFps ? "" : !c.Elevated
                ? "FPS'i görmek için soldan yönetici izni ver. Oyuna hiçbir şey enjekte edilmez; anti-cheat ile güvenli."
                : "Bir oyun ya da 3D uygulama öne gelince FPS burada görünür.";
        }
    }
}
