using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Microsoft.Win32;
using ReLogic.OS;
using TerrariaTurbo.Diagnostics;
using TerrariaTurbo.Patches;

namespace TerrariaTurbo
{
    public static class Program
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

        [STAThread]
        private static int Main(string[] args)
        {
            PerfConfig config = PerfConfig.ParseArgs(args, out string[] gameArgs);
            string terrariaDir = ResolveTerrariaDirectory(config.TerrariaDir);

            if (string.IsNullOrEmpty(terrariaDir) || !File.Exists(Path.Combine(terrariaDir, "Terraria.exe")))
            {
                Console.Error.WriteLine("[TerrariaTurbo] Could not locate Terraria.exe.");
                Console.Error.WriteLine("Pass --terraria-dir=\"C:\\path\\to\\Terraria\"");
                return 1;
            }

            Console.WriteLine($"[TerrariaTurbo] Terraria directory: {terrariaDir}");
            Environment.CurrentDirectory = terrariaDir;

            TerrariaAssemblyResolver.Register(terrariaDir);

            // Force-load embedded ReLogic so AccessTools can see FastParallel etc.
            try
            {
                var terrariaAsm = Assembly.LoadFrom(Path.Combine(terrariaDir, "Terraria.exe"));
                using (var stream = terrariaAsm.GetManifestResourceStream("Terraria.Libraries.ReLogic.ReLogic.dll"))
                {
                    if (stream != null)
                    {
                        byte[] data = new byte[stream.Length];
                        stream.Read(data, 0, data.Length);
                        Assembly.Load(data);
                        Console.WriteLine("[TerrariaTurbo] Preloaded embedded ReLogic.dll");
                    }
                    else
                    {
                        Console.WriteLine("[TerrariaTurbo] Warning: ReLogic.dll resource not found in Terraria.exe");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[TerrariaTurbo] Warning: could not preload ReLogic: " + ex.Message);
            }

            PreloadNativeDll(Path.Combine(terrariaDir, "msvcr100.dll"));
            PreloadNativeDll(Path.Combine(terrariaDir, "msvcp100.dll"));
            PreloadNativeDll(Path.Combine(terrariaDir, "d3dx9_41.dll"));
            PreloadNativeDll(Path.Combine(terrariaDir, "X3DAudio1_7.dll"));

            SetXnaContentRoot(terrariaDir);
            PresetSavePath(gameArgs);

            var harmony = new Harmony("com.terrariaturbo.patches");
            ApplyPatches(harmony, config);
            if (config.SpreadCores)
                CpuAffinity.Enable();
            if (config.PerfLog)
                PerfLog.Enable(args);

            Console.WriteLine("[TerrariaTurbo] All enabled Harmony patches active. Launching Terraria...");

            AppDomain.CurrentDomain.ProcessExit += (_, __) =>
            {
                if (config.Verbose)
                    Console.WriteLine("[TerrariaTurbo] Session telemetry: " + PerfTelemetry.FormatSummary());
            };

            LaunchTerraria(gameArgs);
            return 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ApplyPatches(Harmony harmony, PerfConfig config)
        {
            if (config.EnableFastParallel)
            {
                FastParallelPatch.Apply(harmony);
                Console.WriteLine("[TerrariaTurbo] [+] FastParallel zero-alloc worker pool patch applied.");
            }
            if (config.EnableLightingPipeline)
            {
                LightingPipelinePatch.Apply(harmony);
                Console.WriteLine("[TerrariaTurbo] [+] LightMap + TileLightScanner unsafe/zero-closure patch applied.");
            }
            if (config.EnableCraftingAndChests)
            {
                CraftingAndChestsPatch.Apply(harmony);
                Console.WriteLine("[TerrariaTurbo] [+] Recipe.UpdateRecipeList + NearbyChests + NewCraftingUI patch applied.");
            }
            if (!config.VSync)
                VSyncPatch.Apply(harmony);
        }

        /// <summary>
        /// XNA resolves "Content\..." against the folder of the running .exe, which here is TerrariaTurbo's
        /// build folder. It caches that folder in TitleLocation._titleLocation, so fill the cache first.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetXnaContentRoot(string terrariaDir)
        {
            FieldInfo field = typeof(Microsoft.Xna.Framework.Vector2).Assembly
                .GetType("Microsoft.Xna.Framework.TitleLocation", true)
                .GetField("_titleLocation", BindingFlags.NonPublic | BindingFlags.Static);
            if (field == null)
                throw new MissingFieldException("Microsoft.Xna.Framework.TitleLocation", "_titleLocation");

            field.SetValue(null, terrariaDir);
            Console.WriteLine($"[TerrariaTurbo] Content root: '{terrariaDir}'");
        }

        /// <summary>
        /// Terraria.Main's static constructor builds paths from Program.SavePath, which is normally set by
        /// LaunchGame. Patching can run that constructor before LaunchGame does, so set the same value first.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void PresetSavePath(string[] gameArgs)
        {
            // Same two calls LaunchGame makes; it assigns SavePath again itself later.
            var launchParameters = global::Terraria.Utils.ParseArguements(gameArgs);
            if (!launchParameters.TryGetValue("-savedirectory", out string savePath))
                savePath = Platform.Get<IPathService>().GetStoragePath("Terraria");

            global::Terraria.Program.SavePath = savePath;
            Console.WriteLine($"[TerrariaTurbo] Save path: '{savePath}'");
        }

        private static void LaunchTerraria(string[] gameArgs)
        {
            Type programType = AccessTools.TypeByName("Terraria.Program");
            MethodInfo launchGame = AccessTools.Method(programType, "LaunchGame", new[] { typeof(string[]), typeof(bool) });
            launchGame.Invoke(null, new object[] { gameArgs, false });
        }

        private static void PreloadNativeDll(string fullPath)
        {
            if (File.Exists(fullPath))
                LoadLibraryEx(fullPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
        }

        private static string ResolveTerrariaDirectory(string explicitDir)
        {
            if (!string.IsNullOrEmpty(explicitDir))
                return explicitDir;

            string defaultSteam = @"C:\Program Files (x86)\Steam\steamapps\common\Terraria";
            if (File.Exists(Path.Combine(defaultSteam, "Terraria.exe")))
                return defaultSteam;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    string steamPath = key?.GetValue("SteamPath") as string;
                    if (!string.IsNullOrEmpty(steamPath))
                    {
                        string candidate = Path.Combine(steamPath.Replace('/', Path.DirectorySeparatorChar), "steamapps", "common", "Terraria");
                        if (File.Exists(Path.Combine(candidate, "Terraria.exe")))
                            return candidate;
                    }
                }
            }
            catch
            {
            }

            return null;
        }
    }
}
