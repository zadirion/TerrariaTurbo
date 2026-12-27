using System;
using System.Diagnostics;
using Terraria;

namespace TerrariaTurbo.Diagnostics
{
    /// <summary>
    /// Prints frame timing averaged over 30 seconds of play, so two runs can be compared without relying on
    /// the once-a-second F10 counter. Menus and time spent in other windows are left out.
    /// </summary>
    public static class PerfLog
    {
        private const double WindowSeconds = 30;

        private static readonly double[] _frameMs = new double[(int)WindowSeconds * 500];
        private static int _count;
        private static double _totalMs;
        private static long _lastTimestamp;
        private static int _gcAtStart;
        private static TimeSpan _cpuAtStart;
        private static Process _process;

        public static void Enable()
        {
            _process = Process.GetCurrentProcess();
            Main.OnPostDraw += _ => OnFrame();
        }

        private static void OnFrame()
        {
            if (Main.gameMenu || !Main.instance.IsActive)
            {
                _lastTimestamp = 0;
                return;
            }

            long now = Stopwatch.GetTimestamp();
            if (_lastTimestamp == 0)
            {
                // First frame after a menu or another window: start a fresh measurement.
                Restart(now);
                return;
            }

            double ms = (now - _lastTimestamp) * 1000.0 / Stopwatch.Frequency;
            _lastTimestamp = now;
            _frameMs[_count++] = ms;
            _totalMs += ms;

            if (_totalMs >= WindowSeconds * 1000 || _count == _frameMs.Length)
            {
                Print();
                Restart(Stopwatch.GetTimestamp());
            }
        }

        private static void Restart(long now)
        {
            _count = 0;
            _totalMs = 0;
            _lastTimestamp = now;
            _gcAtStart = GC.CollectionCount(0);
            _process.Refresh();
            _cpuAtStart = _process.TotalProcessorTime;
        }

        private static void Print()
        {
            _process.Refresh();
            double cpu = (_process.TotalProcessorTime - _cpuAtStart).TotalMilliseconds * 100.0 / _totalMs;
            double seconds = _totalMs / 1000.0;
            double gcPerSecond = (GC.CollectionCount(0) - _gcAtStart) / seconds;

            Array.Sort(_frameMs, 0, _count);
            Console.WriteLine(
                $"[Perf] {seconds:F0}s: {_count / seconds:F1} fps | frame ms: typical {At(0.5):F1}, slowest 10% over {At(0.9):F1}, slowest 1% over {At(0.99):F1}" +
                $" | game CPU {cpu:F0}% of one core | memory cleanups {gcPerSecond:F1}/s");
        }

        private static double At(double quantile) => _frameMs[(int)((_count - 1) * quantile)];
    }
}
