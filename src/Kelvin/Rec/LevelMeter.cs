using System;
using System.Threading;

namespace Kelvin.Rec
{
    /// <summary>Live peak level of one audio device for a few seconds ("Dene" buttons).</summary>
    public sealed class LevelMeter
    {
        volatile bool run;

        /// <param name="level">0..1, about 20 times a second, on a background thread. NaN = device failed.</param>
        public void Start(string deviceId, bool loopback, int seconds, Action<double> level, Action done)
        {
            Stop();
            run = true;
            var t = new Thread(() =>
            {
                var q = new FloatQueue();
                try
                {
                    using (var src = new AudioSource(deviceId == "-" ? "" : deviceId, loopback))
                    {
                        var end = DateTime.UtcNow.AddSeconds(seconds);
                        double shown = 0;
                        while (run && DateTime.UtcNow < end)
                        {
                            Thread.Sleep(50);
                            src.Read(q);
                            float peak = 0;
                            while (q.Frames > 0) { float v = Math.Abs(q.Take()); if (v > peak) peak = v; }
                            // fast attack, slow fall: easier to read than raw peaks
                            shown = Math.Max(peak, shown * 0.8);
                            level(Math.Min(1, shown));
                        }
                    }
                }
                catch { level(double.NaN); }
                finally { done?.Invoke(); }
            }) { IsBackground = true, Name = "Kelvin meter" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        public void Stop() => run = false;
    }
}
