using System;
using System.Collections.Generic;
using HarmonyLib;
using NuclearOption.SavedMission;

namespace ModdedAircraftIntegration
{
    // Record the stock aircraft list the first time the game builds its encyclopedia.
    // Mod loaders add their aircraft after this point.
    // Encyclopedia has a static AfterLoad(Encyclopedia) and an instance AfterLoad(), so name the overload.
    [HarmonyPatch(typeof(Encyclopedia), "AfterLoad", new Type[0])]
    internal static class EncyclopediaAfterLoadPatch
    {
        private static void Postfix(Encyclopedia __instance)
        {
            try
            {
                Matcher.RecordVanilla(__instance, source: "encyclopedia");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not record the stock aircraft list: {e}");
            }
        }
    }

    // After a faction loads its mission settings, copy each vanilla aircraft's
    // starting count and restriction onto the modded aircraft matched to it.
    [HarmonyPatch(typeof(FactionHQ), "OnMissionLoad")]
    internal static class FactionMissionLoadPatch
    {
        private static void Postfix(FactionHQ __instance, Mission mission)
        {
            if (!Plugin.Enabled.Value || mission == null || !__instance.IsServer)
                return;
            if (GameManager.gameState == GameState.Editor)
                return;

            try
            {
                Apply(__instance, mission);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not apply modded aircraft settings for a faction: {e}");
            }
        }

        private static void Apply(FactionHQ hq, Mission mission)
        {
            if (!Matcher.Ready)
            {
                Plugin.Log.LogWarning("Mission loaded before the stock aircraft list was recorded. Modded aircraft were not matched.");
                return;
            }
            var matches = Matcher.VanillaFor;
            if (matches.Count == 0)
                return;

            mission.GetFactionFromHq(hq, out MissionFaction missionFaction);
            var listedByMission = new HashSet<string>(StringComparer.Ordinal);
            if (missionFaction?.supplies != null)
            {
                foreach (UnitCount supply in missionFaction.supplies)
                {
                    if (supply != null && !string.IsNullOrEmpty(supply.UnitType))
                        listedByMission.Add(supply.UnitType);
                }
            }

            string factionName = hq.faction != null ? hq.faction.factionName : "faction";

            foreach (KeyValuePair<AircraftDefinition, AircraftDefinition> pair in matches)
            {
                AircraftDefinition mod = pair.Key;
                AircraftDefinition vanilla = pair.Value;

                if (Plugin.MatchInventory.Value &&
                    !(Plugin.KeepMissionCounts.Value && listedByMission.Contains(mod.jsonKey)))
                {
                    int vanillaCount = hq.GetUnitSupply(vanilla);
                    int current = hq.GetUnitSupply(mod);
                    if (vanillaCount != current)
                        hq.ModifyUnitSupply(mod, vanillaCount - current);
                    Plugin.Log.LogInfo($"{factionName}: {mod.jsonKey} starting count set to {vanillaCount} to match {vanilla.jsonKey} (was {current})");
                }
                else if (Plugin.MatchInventory.Value)
                {
                    Plugin.Log.LogInfo($"{factionName}: {mod.jsonKey} keeps the mission's starting count of {hq.GetUnitSupply(mod)}");
                }

                if (Plugin.MatchRestrictions.Value &&
                    hq.restrictedAircraft.Contains(vanilla.jsonKey) &&
                    !hq.restrictedAircraft.Contains(mod.jsonKey))
                {
                    hq.restrictedAircraft.Add(mod.jsonKey);
                    Plugin.Log.LogInfo($"{factionName}: {mod.jsonKey} restricted because {vanilla.jsonKey} is restricted");
                }
            }
        }
    }

    // When a factory finishes building a vanilla aircraft, add one of each modded
    // aircraft matched to it to the same faction's supply.
    [HarmonyPatch(typeof(Factory), "Produce")]
    internal static class FactoryProducePatch
    {
        private static void Prefix(Factory __instance, out float __state)
        {
            __state = __instance.lastProductionTime;
        }

        private static void Postfix(Factory __instance, float __state)
        {
            if (!Plugin.Enabled.Value || !Plugin.MatchFactories.Value || !__instance.IsServer)
                return;
            if (__instance.lastProductionTime == __state)
                return;
            if (__instance.factoryType != Factory.FactoryType.Aircraft)
                return;
            if (!(__instance.productionUnit is AircraftDefinition vanilla))
                return;

            try
            {
                FactionHQ hq = __instance.attachedUnit != null ? __instance.attachedUnit.NetworkHQ : null;
                if (hq == null)
                    return;
                List<AircraftDefinition> mods = Matcher.ModdedFor(vanilla);
                if (mods == null)
                    return;
                foreach (AircraftDefinition mod in mods)
                {
                    if (Plugin.MatchRestrictions.Value && hq.restrictedAircraft.Contains(mod.jsonKey))
                        continue;
                    hq.AddSupplyUnit(mod, 1);
                    string factionName = hq.faction != null ? hq.faction.factionName : "faction";
                    string factoryName = __instance.attachedUnit.unitName;
                    Plugin.Log.LogInfo($"{factionName} factory {factoryName} building {vanilla.jsonKey} also built {mod.jsonKey}");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not add modded aircraft from a factory: {e}");
            }
        }
    }
}
