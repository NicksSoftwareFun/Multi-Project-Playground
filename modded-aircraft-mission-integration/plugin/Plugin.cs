using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace ModdedAircraftIntegration
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "nick.nuclearoption.moddedaircraftintegration";
        public const string Name = "Modded Aircraft Mission Integration";
        public const string Version = "0.1.3";

        internal static ManualLogSource Log;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> SameKindOnly;
        internal static ConfigEntry<string> Overrides;
        internal static ConfigEntry<string> WeightSource;
        internal static ConfigEntry<bool> MatchInventory;
        internal static ConfigEntry<bool> KeepMissionCounts;
        internal static ConfigEntry<bool> MatchFactories;
        internal static ConfigEntry<bool> MatchRestrictions;

        private void Awake()
        {
            Log = Logger;

            Enabled = Config.Bind("General", "Enabled", true,
                "Turn the whole mod on or off.");
            SameKindOnly = Config.Bind("Matching", "SameKindOnly", true,
                "Helicopters are only matched to vanilla helicopters, and fixed wing aircraft to vanilla fixed wing aircraft. " +
                "Set to false to match purely on the nearest weight.");
            WeightSource = Config.Bind("Matching", "WeightSource", "PartsMass",
                new ConfigDescription(
                    "EmptyWeight uses the empty weight shown in the encyclopedia. PartsMass uses the mass the game adds up from the aircraft's parts.",
                    new AcceptableValueList<string>("EmptyWeight", "PartsMass")));
            Overrides = Config.Bind("Matching", "Overrides", "P220Primrose=EW1,UL2Airtrike=COIN",
                "Manual matches that replace the automatic one. Comma separated list of ModdedKey=VanillaKey using the aircraft JSON keys, " +
                "for example PB22Trident=Darkreach. The BepInEx log lists every key at startup.");
            MatchInventory = Config.Bind("Missions", "MatchStartingInventory", true,
                "Give each modded aircraft the same starting count as its matched vanilla aircraft in every faction.");
            KeepMissionCounts = Config.Bind("Missions", "KeepMissionCounts", true,
                "If a mission already lists a modded aircraft in a faction's starting inventory, keep the mission's number.");
            MatchFactories = Config.Bind("Missions", "MatchFactories", true,
                "Factories that build the matched vanilla aircraft also build one of each matched modded aircraft per cycle.");
            MatchRestrictions = Config.Bind("Missions", "MatchRestrictions", true,
                "If a mission restricts the matched vanilla aircraft for a faction, restrict the modded aircraft too.");

            var harmony = new Harmony(Guid);
            PatchSafely(harmony, typeof(EncyclopediaAfterLoadPatch));
            PatchSafely(harmony, typeof(FactionMissionLoadPatch));
            PatchSafely(harmony, typeof(FactoryProducePatch));
            BlueprinterHook.TryPatch(harmony);
            StartCoroutine(ReportWhenLoaded());
        }

        private static void PatchSafely(Harmony harmony, System.Type patchClass)
        {
            try
            {
                harmony.CreateClassProcessor(patchClass).Patch();
            }
            catch (System.Exception e)
            {
                Log.LogError($"Could not apply {patchClass.Name}: {e}");
            }
        }

        // Mod loaders add their aircraft shortly after the stock encyclopedia loads.
        // Wait for the aircraft count to settle, then log the matches once.
        private IEnumerator ReportWhenLoaded()
        {
            while (Matcher.Encyclopedia == null)
            {
                if (Encyclopedia.Lookup != null && Encyclopedia.i != null)
                {
                    Log.LogWarning("The encyclopedia loaded without passing through the load hooks.");
                    Matcher.Encyclopedia = Encyclopedia.i;
                    break;
                }
                yield return new WaitForSeconds(1f);
            }

            int lastCount = -1;
            float stableSince = Time.realtimeSinceStartup;
            while (true)
            {
                int count = Matcher.Encyclopedia.aircraft != null ? Matcher.Encyclopedia.aircraft.Count : 0;
                if (count != lastCount)
                {
                    lastCount = count;
                    stableSince = Time.realtimeSinceStartup;
                }
                else if (Time.realtimeSinceStartup - stableSince > 5f)
                {
                    break;
                }
                yield return new WaitForSeconds(1f);
            }

            Matcher.Rebuild(logResult: true);
        }
    }
}
