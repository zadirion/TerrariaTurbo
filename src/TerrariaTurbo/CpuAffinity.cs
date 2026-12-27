using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using Terraria;

namespace TerrariaTurbo
{
    /// <summary>
    /// The game's main thread ends up tied to CPU 0. Once the game has loaded, let it use every core, and keep
    /// the local "Host &amp; Play" server off CPU 0 so the two do not compete for the same core.
    /// </summary>
    public static class CpuAffinity
    {
        private const long Cpu0 = 1;

        public static void Enable()
        {
            if (Environment.ProcessorCount < 2)
                return;

            // Raised after Terraria has started and loaded its settings, so nothing pins the thread again later.
            Main.OnEngineLoad += () => new Thread(Run) { IsBackground = true, Name = "TerrariaTurbo CPU affinity" }.Start();
        }

        private static void Run()
        {
            try
            {
                using (Process game = Process.GetCurrentProcess())
                {
                    long allowed = game.ProcessorAffinity.ToInt64();
                    long withoutCpu0 = WithoutCpu0(allowed);
                    if (withoutCpu0 == allowed)
                    {
                        Console.WriteLine($"[TerrariaTurbo] CPU: nothing to adjust (allowed cores mask 0x{allowed:X}).");
                        return;
                    }

                    // Changing a process's affinity resets it for all of its threads, which removes the pin.
                    // Terraria's own "UnpinFromCore0" setting works the same way.
                    game.ProcessorAffinity = new IntPtr(withoutCpu0);
                    try
                    {
                        Thread.Sleep(100);
                    }
                    finally
                    {
                        game.ProcessorAffinity = new IntPtr(allowed);
                    }
                }
                Console.WriteLine("[TerrariaTurbo] CPU: game can use all cores.");

                WatchLocalServer();
            }
            catch (Exception ex)
            {
                Console.WriteLine("[TerrariaTurbo] Warning: could not adjust CPU cores: " + ex.Message);
            }
        }

        private static void WatchLocalServer()
        {
            FieldInfo serverField = typeof(Main).GetField("tServer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (serverField == null)
            {
                Console.WriteLine("[TerrariaTurbo] Warning: Main.tServer not found; the local server keeps its default CPU cores.");
                return;
            }

            Process handled = null;
            while (true)
            {
                Thread.Sleep(2000);
                var server = serverField.GetValue(null) as Process;
                if (server == null || ReferenceEquals(server, handled))
                    continue;

                try
                {
                    server.ProcessorAffinity = new IntPtr(WithoutCpu0(server.ProcessorAffinity.ToInt64()));
                    Console.WriteLine("[TerrariaTurbo] CPU: local server moved off CPU 0.");
                }
                catch (InvalidOperationException)
                {
                    continue; // Not started yet, or already exited: look again next time.
                }
                handled = server;
            }
        }

        /// <summary>Removes CPU 0 from an affinity mask, unless it is the only CPU in it.</summary>
        public static long WithoutCpu0(long mask)
        {
            long rest = mask & ~Cpu0;
            return rest == 0 ? mask : rest;
        }
    }
}
