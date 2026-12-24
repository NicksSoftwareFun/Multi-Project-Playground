using System;
using HarmonyLib;

namespace ModdedAircraftIntegration
{
    // Blueprinter adds mod definitions to the encyclopedia in EncyclopediaLoader.Load.
    // A prefix there records the stock aircraft list right before any mod aircraft go in.
    // Blueprinter is optional: without it this hook is skipped.
    internal static class BlueprinterHook
    {
        internal static void TryPatch(Harmony harmony)
        {
            Type loader = AccessTools.TypeByName("Blueprinter.Ops.EncyclopediaLoader");
            if (loader == null)
            {
                Plugin.Log.LogInfo("Blueprinter not found. Using the game's own encyclopedia load to find stock aircraft.");
                return;
            }
            try
            {
                var target = AccessTools.Method(loader, "Load");
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(BlueprinterHook), nameof(Prefix)));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not hook Blueprinter's encyclopedia loader: {e}");
            }
        }

        private static void Prefix(Encyclopedia encyclopedia)
        {
            try
            {
                if (encyclopedia != null)
                    Matcher.RecordVanilla(encyclopedia, source: "Blueprinter");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not record the stock aircraft list: {e}");
            }
        }
    }
}
