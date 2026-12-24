using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ModdedAircraftIntegration
{
    // Works out which aircraft are modded and which vanilla aircraft each one stands in for.
    internal static class Matcher
    {
        internal static Encyclopedia Encyclopedia;

        // Stock aircraft keys, recorded when the game first builds its encyclopedia,
        // before any mod loader adds to it.
        private static HashSet<string> vanillaKeys;

        private static readonly Dictionary<AircraftDefinition, AircraftDefinition> vanillaFor =
            new Dictionary<AircraftDefinition, AircraftDefinition>();
        private static readonly Dictionary<AircraftDefinition, List<AircraftDefinition>> moddedFor =
            new Dictionary<AircraftDefinition, List<AircraftDefinition>>();
        private static int builtForCount = -1;

        internal static void RecordVanilla(Encyclopedia encyclopedia, string source)
        {
            Encyclopedia = encyclopedia;
            if (vanillaKeys != null || encyclopedia.aircraft == null)
                return;

            vanillaKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (AircraftDefinition def in encyclopedia.aircraft)
            {
                if (def != null && !string.IsNullOrEmpty(def.jsonKey))
                    vanillaKeys.Add(def.jsonKey);
            }
            Plugin.Log.LogInfo($"Recorded {vanillaKeys.Count} stock aircraft ({source} load).");
        }

        internal static bool Ready => Encyclopedia != null && vanillaKeys != null;

        internal static IReadOnlyDictionary<AircraftDefinition, AircraftDefinition> VanillaFor
        {
            get { EnsureBuilt(); return vanillaFor; }
        }

        internal static List<AircraftDefinition> ModdedFor(AircraftDefinition vanilla)
        {
            EnsureBuilt();
            return vanilla != null && moddedFor.TryGetValue(vanilla, out var list) ? list : null;
        }

        private static void EnsureBuilt()
        {
            if (!Ready || Encyclopedia.aircraft == null)
                return;
            if (Encyclopedia.aircraft.Count != builtForCount)
                Rebuild(logResult: false);
        }

        internal static void Rebuild(bool logResult)
        {
            vanillaFor.Clear();
            moddedFor.Clear();
            if (!Ready || Encyclopedia.aircraft == null)
            {
                if (logResult)
                    Plugin.Log.LogWarning("The stock aircraft list was not recorded, so no modded aircraft can be told apart. Nothing will be matched.");
                return;
            }
            builtForCount = Encyclopedia.aircraft.Count;

            var vanilla = new List<AircraftDefinition>();
            var modded = new List<AircraftDefinition>();
            foreach (AircraftDefinition def in Encyclopedia.aircraft)
            {
                if (def == null || string.IsNullOrEmpty(def.jsonKey))
                    continue;
                if (vanillaKeys.Contains(def.jsonKey))
                {
                    // Disabled and event-only aircraft never appear in normal missions.
                    if (def.IsAllowed(false))
                        vanilla.Add(def);
                }
                else
                {
                    modded.Add(def);
                }
            }

            Dictionary<string, string> overrides = ParseOverrides(Plugin.Overrides.Value);

            foreach (AircraftDefinition mod in modded)
            {
                AircraftDefinition match = null;
                bool manual = false;
                if (overrides.TryGetValue(mod.jsonKey, out string wanted))
                {
                    match = vanilla.Find(v => string.Equals(v.jsonKey, wanted, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                        manual = true;
                    else
                        Plugin.Log.LogWarning($"Override {mod.jsonKey}={wanted} names no vanilla aircraft. Using the automatic match.");
                }
                if (match == null)
                    match = Nearest(mod, vanilla, UsePartsMass);
                if (match == null)
                    continue;

                vanillaFor[mod] = match;
                if (!moddedFor.TryGetValue(match, out var list))
                    moddedFor[match] = list = new List<AircraftDefinition>();
                list.Add(mod);

                if (logResult)
                {
                    AircraftDefinition byEmpty = Nearest(mod, vanilla, false);
                    AircraftDefinition byParts = Nearest(mod, vanilla, true);
                    Plugin.Log.LogInfo(
                        $"Modded aircraft {Describe(mod)} matched to {Describe(match)}" +
                        (manual ? " (manual override)" : $" (by {Plugin.WeightSource.Value})") +
                        $". Nearest by EmptyWeight: {byEmpty?.jsonKey}, by PartsMass: {byParts?.jsonKey}");
                }
            }

            if (logResult)
            {
                var sb = new StringBuilder();
                sb.Append($"Found {modded.Count} modded aircraft and {vanilla.Count} vanilla aircraft. Vanilla keys: ");
                for (int i = 0; i < vanilla.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append($"{vanilla[i].jsonKey} ({EmptyWeight(vanilla[i]):0} kg empty, {PartsMass(vanilla[i]):0} kg parts{(IsRotorcraft(vanilla[i]) ? ", helicopter" : "")})");
                }
                Plugin.Log.LogInfo(sb.ToString());
            }
        }

        private static AircraftDefinition Nearest(AircraftDefinition mod, List<AircraftDefinition> vanilla, bool partsMass)
        {
            float weight = Weight(mod, partsMass);
            bool rotor = IsRotorcraft(mod);

            AircraftDefinition best = Pick(vanilla, weight, rotor, Plugin.SameKindOnly.Value, partsMass);
            // If no vanilla aircraft of the same kind exists, fall back to any kind.
            return best ?? Pick(vanilla, weight, rotor, false, partsMass);
        }

        private static AircraftDefinition Pick(List<AircraftDefinition> vanilla, float weight, bool rotor, bool sameKind, bool partsMass)
        {
            AircraftDefinition best = null;
            float bestDiff = float.MaxValue;
            foreach (AircraftDefinition v in vanilla)
            {
                if (sameKind && IsRotorcraft(v) != rotor)
                    continue;
                float diff = Mathf.Abs(Weight(v, partsMass) - weight);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    best = v;
                }
            }
            return best;
        }

        private static readonly Dictionary<AircraftDefinition, float> partsMassCache = new Dictionary<AircraftDefinition, float>();

        internal static float PartsMass(AircraftDefinition def)
        {
            if (partsMassCache.TryGetValue(def, out float mass))
                return mass;
            mass = 0f;
            Unit unit = def.unitPrefab != null ? def.unitPrefab.GetComponent<Unit>() : null;
            if (unit != null)
                mass = unit.GetPrefabMass();
            if (mass <= 0f)
                mass = def.mass;
            partsMassCache[def] = mass;
            return mass;
        }

        internal static bool UsePartsMass =>
            string.Equals(Plugin.WeightSource.Value, "PartsMass", StringComparison.OrdinalIgnoreCase);

        internal static float Weight(AircraftDefinition def, bool partsMass) => partsMass ? PartsMass(def) : EmptyWeight(def);

        internal static float EmptyWeight(AircraftDefinition def)
        {
            if (def.aircraftInfo != null && def.aircraftInfo.emptyWeight > 0f)
                return def.aircraftInfo.emptyWeight;
            return def.mass;
        }

        private static readonly Dictionary<AircraftDefinition, bool> rotorCache = new Dictionary<AircraftDefinition, bool>();

        internal static bool IsRotorcraft(AircraftDefinition def)
        {
            if (rotorCache.TryGetValue(def, out bool rotor))
                return rotor;
            rotor = def.unitPrefab != null && def.unitPrefab.GetComponentInChildren<SwashRotor>(true) != null;
            rotorCache[def] = rotor;
            return rotor;
        }

        private static string Describe(AircraftDefinition def)
        {
            string name = string.IsNullOrEmpty(def.unitName) ? def.jsonKey : $"{def.unitName} [{def.jsonKey}]";
            return $"{name} ({EmptyWeight(def):0} kg empty, {PartsMass(def):0} kg parts, {(IsRotorcraft(def) ? "helicopter" : "fixed wing")})";
        }

        private static Dictionary<string, string> ParseOverrides(string text)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text))
                return result;
            foreach (string pair in text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0 || eq == pair.Length - 1)
                    continue;
                result[pair.Substring(0, eq).Trim()] = pair.Substring(eq + 1).Trim();
            }
            return result;
        }
    }
}
