using System;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;

namespace TerrariaTurbo.Patches
{
    /// <summary>
    /// Stops frames from waiting for the monitor. Terraria sets SynchronizeWithVerticalRetrace back to true on
    /// every update, so leave that property alone and change the final device settings instead, just before XNA
    /// creates or resets the graphics device.
    /// </summary>
    public static class VSyncPatch
    {
        private static Action<object> _presentImmediately;
        private static bool _reported;

        public static void Apply(Harmony harmony)
        {
            // GraphicsDeviceManager lives in Microsoft.Xna.Framework.Game.dll, which the build cannot always find,
            // so reach it and its settings types by reflection.
            Type manager = typeof(global::Terraria.Main)
                .GetField("graphics", BindingFlags.Public | BindingFlags.Static)?.FieldType;
            MethodInfo prepare = manager?.GetMethod("OnPreparingDeviceSettings", BindingFlags.NonPublic | BindingFlags.Instance);
            if (prepare == null)
            {
                Console.WriteLine("[TerrariaTurbo] Warning: could not turn VSync off; the game keeps its own setting.");
                return;
            }

            // args => args.GraphicsDeviceInformation.PresentationParameters.PresentationInterval = Immediate
            ParameterExpression args = Expression.Parameter(typeof(object));
            Expression settings = Expression.Convert(args, prepare.GetParameters()[1].ParameterType);
            Expression interval = Expression.Property(
                Expression.Property(Expression.Property(settings, "GraphicsDeviceInformation"), "PresentationParameters"),
                "PresentationInterval");
            Expression immediate = Expression.Constant(Enum.Parse(interval.Type, "Immediate"));
            _presentImmediately = Expression.Lambda<Action<object>>(Expression.Assign(interval, immediate), args).Compile();

            harmony.Patch(prepare, postfix: new HarmonyMethod(typeof(VSyncPatch), nameof(AfterPreparingDeviceSettings)));
        }

        private static void AfterPreparingDeviceSettings(object __1)
        {
            _presentImmediately(__1);
            if (!_reported)
            {
                _reported = true;
                Console.WriteLine("[TerrariaTurbo] VSync is off. Use --vsync to turn it back on.");
            }
        }
    }
}
