using System.Collections.Generic;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace TheBloom.Swarm
{
    internal enum TargetKind : byte
    {
        Vehicle,
        Building,
        Container,
        Pilot,
        Aircraft,
    }

    internal sealed class TargetEntry
    {
        public bool Active;
        public Unit Unit;
        public GroundVehicle Vehicle;
        public TargetKind Kind;
        public Vector3 Pos;       // global
        public Vector3 Fwd;
        public Vector3 Right;
        public Vector3 Vel;
        public float Speed;
        public float HalfLength;
        public float HalfWidth;
        public float Radius;
        public float ArmorTier;
        public float ClawFactor;
        public UnitPart Part;
        public int SlotCount;
        public int[] SlotOwner = new int[0];
        public int Clingers;
        public float DamageAccum;
        public float DamageDealt;
        public bool Seen;
    }

    /// <summary>
    /// Units the swarm can attack, kept with stable indices so creatures can hold
    /// a reference to the one they cling to. Membership refreshes twice a second,
    /// positions every frame.
    /// </summary>
    internal static class Targets
    {
        public static readonly List<TargetEntry> Entries = new List<TargetEntry>();
        public static readonly Dictionary<GroundVehicle, float> SlowFactor = new Dictionary<GroundVehicle, float>();
        public static FactionHQ TargetHQ;
        /// <summary>Set by the demo: the faction the Bloom attacks, ahead of the config and the local player.</summary>
        public static FactionHQ ForcedHQ;
        public static string TargetName = "none";

        private static readonly Dictionary<Unit, int> lookup = new Dictionary<Unit, int>();
        private static readonly Stack<int> freeEntries = new Stack<int>();
        private static float nextRefresh;
        private static float nextDamage;

        private static readonly AccessTools.FieldRef<UnitPart, bool> criticalPartRef =
            AccessTools.FieldRefAccess<UnitPart, bool>("criticalPart");

        public static int ActiveCount
        {
            get
            {
                int n = 0;
                foreach (var e in Entries) if (e.Active) n++;
                return n;
            }
        }

        public static void Clear()
        {
            Entries.Clear();
            lookup.Clear();
            freeEntries.Clear();
            SlowFactor.Clear();
            TargetHQ = null;
            ForcedHQ = null;
            nextRefresh = 0f;
        }

        private static FactionHQ ResolveHQ()
        {
            if (ForcedHQ != null) return ForcedHQ;
            string name = Settings.TargetFaction.Value;
            if (!string.IsNullOrEmpty(name)) return FactionRegistry.HqFromName(name);
            if (GameManager.GetLocalHQ(out FactionHQ hq) && hq != null) return hq;
            // Spectating with no faction: attack whichever faction has the most units.
            var counts = new Dictionary<FactionHQ, int>();
            FactionHQ best = null;
            int bestCount = 0;
            foreach (Unit u in UnitRegistry.allUnits)
            {
                if (u == null || u.disabled || u.NetworkHQ == null) continue;
                counts.TryGetValue(u.NetworkHQ, out int c);
                counts[u.NetworkHQ] = ++c;
                if (c > bestCount) { bestCount = c; best = u.NetworkHQ; }
            }
            return best;
        }

        private static bool IsValid(Unit u, out TargetKind kind)
        {
            kind = TargetKind.Vehicle;
            if (u == null || u.disabled) return false;
            if (TargetHQ == null || u.NetworkHQ != TargetHQ) return false;
            Vector3 gp = u.transform.position - Datum.originPosition;
            // Air too thin to breathe is safe from the Bloom.
            if (gp.y > 6000f) return false;
            switch (u)
            {
                case GroundVehicle _:
                    kind = TargetKind.Vehicle;
                    return true;
                case Building _:
                    kind = TargetKind.Building;
                    return u.definition != null && u.definition.armorTier <= Settings.MaxClawArmorTier.Value;
                case Container _:
                    kind = TargetKind.Container;
                    return true;
                case PilotDismounted _:
                    kind = TargetKind.Pilot;
                    return true;
                case Aircraft _:
                    kind = TargetKind.Aircraft;
                    // Landed, taxiing or parked aircraft only.
                    return u.radarAlt < 4f && u.speed < 60f;
                default:
                    return false;
            }
        }

        public static void Tick(float dt)
        {
            if (Time.time >= nextRefresh)
            {
                nextRefresh = Time.time + 0.5f;
                Refresh();
            }

            Vector3 origin = Datum.originPosition;
            SlowFactor.Clear();
            float slowPer = Settings.SlowPerClinger.Value;
            float slowFloor = Settings.SlowFloor.Value;
            float dps = Settings.ClawDamagePerSecond.Value;

            for (int k = 0; k < Entries.Count; k++)
            {
                TargetEntry e = Entries[k];
                if (!e.Active) continue;
                if (e.Unit == null || e.Unit.disabled)
                {
                    Remove(k);
                    continue;
                }
                Transform t = e.Unit.transform;
                Vector3 np = t.position - origin;
                if (dt > 0f) e.Vel = Vector3.Lerp(e.Vel, (np - e.Pos) / dt, 0.3f);
                e.Pos = np;
                Vector3 f = t.forward; f.y = 0f;
                e.Fwd = f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward;
                e.Right = new Vector3(e.Fwd.z, 0f, -e.Fwd.x);
                e.Speed = new Vector3(e.Vel.x, 0f, e.Vel.z).magnitude;

                if (e.Clingers > 0)
                {
                    e.DamageAccum += e.Clingers * dps * e.ClawFactor * dt;
                    if (e.Vehicle != null)
                        SlowFactor[e.Vehicle] = Mathf.Max(slowFloor, 1f - slowPer * e.Clingers);
                }
            }

            if (Time.time >= nextDamage)
            {
                nextDamage = Time.time + 0.5f;
                ApplyClawDamage();
            }
        }

        public static void Refresh()
        {
            TargetHQ = ResolveHQ();
            TargetName = TargetHQ != null && TargetHQ.faction != null ? TargetHQ.faction.factionName : "none";
            foreach (var e in Entries) e.Seen = false;

            if (TargetHQ != null)
            {
                List<Unit> all = UnitRegistry.allUnits;
                for (int i = 0; i < all.Count; i++)
                {
                    Unit u = all[i];
                    if (!IsValid(u, out TargetKind kind)) continue;
                    if (lookup.TryGetValue(u, out int idx))
                    {
                        Entries[idx].Seen = true;
                        continue;
                    }
                    Add(u, kind);
                }
            }

            for (int k = 0; k < Entries.Count; k++)
            {
                if (Entries[k].Active && !Entries[k].Seen) Remove(k);
            }
        }

        private static void Add(Unit u, TargetKind kind)
        {
            int idx;
            TargetEntry e;
            if (freeEntries.Count > 0)
            {
                idx = freeEntries.Pop();
                e = Entries[idx];
            }
            else
            {
                idx = Entries.Count;
                e = new TargetEntry();
                Entries.Add(e);
            }

            UnitDefinition def = u.definition;
            float len = def != null ? def.length : 0f;
            float wid = def != null ? def.width : 0f;
            if (len <= 0.1f || wid <= 0.1f)
            {
                float r0 = Mathf.Max(1f, u.maxRadius);
                len = r0 * 1.6f;
                wid = r0 * 1.0f;
            }
            if (kind == TargetKind.Pilot) { len = 0.6f; wid = 0.6f; }

            e.Active = true;
            e.Seen = true;
            e.Unit = u;
            e.Vehicle = u as GroundVehicle;
            e.Kind = kind;
            e.Pos = u.transform.position - Datum.originPosition;
            e.Vel = Vector3.zero;
            e.HalfLength = len * 0.5f;
            e.HalfWidth = wid * 0.5f;
            e.Radius = Mathf.Sqrt(e.HalfLength * e.HalfLength + e.HalfWidth * e.HalfWidth);
            e.ArmorTier = def != null ? def.armorTier : 0f;
            e.ClawFactor = 1f / (1f + Mathf.Max(0f, e.ArmorTier) * Settings.ClawArmorScale.Value);
            e.Part = PickPart(u);
            e.Clingers = 0;
            e.DamageAccum = 0f;
            e.DamageDealt = 0f;

            float r = Settings.CreatureRadius.Value;
            float a = e.HalfWidth + r, b = e.HalfLength + r;
            float perimeter = 4f * (a + b);
            e.SlotCount = Mathf.Clamp(Mathf.FloorToInt(perimeter / (2.04f * r)), 3, 64);
            if (e.SlotOwner.Length < e.SlotCount) e.SlotOwner = new int[e.SlotCount];
            for (int s = 0; s < e.SlotOwner.Length; s++) e.SlotOwner[s] = -1;

            lookup[u] = idx;
        }

        private static UnitPart PickPart(Unit u)
        {
            List<UnitPart> parts = u.partLookup;
            if (parts == null || parts.Count == 0) return null;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i] != null && criticalPartRef(parts[i])) return parts[i];
            }
            return parts[0];
        }

        private static void Remove(int k)
        {
            TargetEntry e = Entries[k];
            if (!e.Active) return;
            // Let go of everything that was clinging to it.
            for (int s = 0; s < e.SlotOwner.Length; s++)
            {
                int c = e.SlotOwner[s];
                if (c >= 0 && Swarm.State[c] == CreatureState.Clinging && Swarm.ClingTarget[c] == k)
                {
                    Swarm.State[c] = CreatureState.Moving;
                    Swarm.ClingTarget[c] = -1;
                    Swarm.ClingSlot[c] = -1;
                }
                e.SlotOwner[s] = -1;
            }
            for (int i = 0; i < Swarm.HighWater; i++)
            {
                if (Swarm.ClingTarget[i] == k) { Swarm.ClingTarget[i] = -1; Swarm.ClingSlot[i] = -1; }
            }
            // A destroyed Unity object still hashes by instance id, so this also works after destruction.
            if (!ReferenceEquals(e.Unit, null)) lookup.Remove(e.Unit);
            e.Active = false;
            e.Unit = null;
            e.Vehicle = null;
            e.Part = null;
            e.Clingers = 0;
            freeEntries.Push(k);
            Director.OnTargetLost(k);
        }

        private static void ApplyClawDamage()
        {
            bool server = NetworkManagerNuclearOption.i != null && NetworkManagerNuclearOption.i.Server.Active;
            for (int k = 0; k < Entries.Count; k++)
            {
                TargetEntry e = Entries[k];
                if (!e.Active || e.DamageAccum <= 0f) continue;
                float dmg = e.DamageAccum;
                e.DamageAccum = 0f;
                if (!server || e.Part == null) continue;
                e.DamageDealt += dmg;
                // Claws count as impact damage, which skips armour. Armour tier already scaled it.
                e.Part.TakeDamage(0f, 0f, 1f, 0f, dmg, PersistentID.None);
            }
        }

        public static Vector3 SlotPosition(TargetEntry e, int slot, float y)
        {
            float r = Settings.CreatureRadius.Value;
            float a = e.HalfWidth + r, b = e.HalfLength + r;
            float perimeter = 4f * (a + b);
            float u = (slot + 0.5f) / e.SlotCount * perimeter;
            float x, z;
            if (u < 2f * a) { x = -a + u; z = b; }
            else if ((u -= 2f * a) < 2f * b) { x = a; z = b - u; }
            else if ((u -= 2f * b) < 2f * a) { x = a - u; z = -b; }
            else { u -= 2f * a; x = -a; z = -b + u; }
            Vector3 p = e.Pos + e.Right * x + e.Fwd * z;
            p.y = y;
            return p;
        }

        /// <summary>Claims the free slot nearest to a creature. Returns -1 if the target is full.</summary>
        public static int ClaimSlot(int targetIdx, int creature)
        {
            TargetEntry e = Entries[targetIdx];
            Vector3 cp = Swarm.Pos[creature];
            int best = -1;
            float bestD = float.MaxValue;
            for (int s = 0; s < e.SlotCount; s++)
            {
                if (e.SlotOwner[s] >= 0) continue;
                float d = (SlotPosition(e, s, cp.y) - cp).sqrMagnitude;
                if (d < bestD) { bestD = d; best = s; }
            }
            if (best >= 0) e.SlotOwner[best] = creature;
            return best;
        }

        public static void ReleaseSlot(int targetIdx, int slot)
        {
            if (targetIdx < 0 || targetIdx >= Entries.Count) return;
            TargetEntry e = Entries[targetIdx];
            if (slot >= 0 && slot < e.SlotOwner.Length) e.SlotOwner[slot] = -1;
        }

        /// <summary>Nearest valid target to a point, or -1.</summary>
        public static int Nearest(Vector3 gpos, float maxRange, HashSet<int> skip)
        {
            int best = -1;
            float bestD = maxRange * maxRange;
            for (int k = 0; k < Entries.Count; k++)
            {
                TargetEntry e = Entries[k];
                if (!e.Active) continue;
                if (skip != null && skip.Contains(k)) continue;
                float dx = e.Pos.x - gpos.x, dz = e.Pos.z - gpos.z;
                float d = dx * dx + dz * dz;
                if (d < bestD) { bestD = d; best = k; }
            }
            return best;
        }

        /// <summary>
        /// Pushes creatures out of target footprints, and crushes the ones under a
        /// vehicle moving faster than CrushSpeed.
        /// </summary>
        public static void PushOutOfFootprints(Vector3[] p, float r)
        {
            if (!Swarm.HasBounds) return;
            float crush = Settings.CrushSpeed.Value;
            Vector3 bmin = Swarm.BoundsMin, bmax = Swarm.BoundsMax;
            for (int k = 0; k < Entries.Count; k++)
            {
                TargetEntry e = Entries[k];
                if (!e.Active || e.Kind == TargetKind.Pilot) continue;
                float reach = e.Radius + r + 1f;
                if (e.Pos.x + reach < bmin.x - 20f || e.Pos.x - reach > bmax.x + 20f) continue;
                if (e.Pos.z + reach < bmin.z - 20f || e.Pos.z - reach > bmax.z + 20f) continue;
                if (SpatialHash.CellsFor(reach) > 4000) continue;

                bool crushing = e.Vehicle != null && e.Speed > crush;
                float a = e.HalfWidth + r, b = e.HalfLength + r;
                int n = SpatialHash.Query(e.Pos, reach);
                int[] buf = SpatialHash.QueryBuffer;
                for (int q = 0; q < n; q++)
                {
                    int i = buf[q];
                    if (Swarm.State[i] != CreatureState.Moving) continue;
                    Vector3 d = p[i] - e.Pos;
                    float lx = d.x * e.Right.x + d.z * e.Right.z;
                    float lz = d.x * e.Fwd.x + d.z * e.Fwd.z;
                    float px = a - Mathf.Abs(lx), pz = b - Mathf.Abs(lz);
                    if (px <= 0f || pz <= 0f) continue;
                    if (crushing && Mathf.Abs(lx) < e.HalfWidth && Mathf.Abs(lz) < e.HalfLength)
                    {
                        Swarm.KilledByCrush++;
                        Swarm.Kill(i);
                        continue;
                    }
                    if (px < pz)
                    {
                        float s = lx >= 0f ? px : -px;
                        p[i].x += e.Right.x * s;
                        p[i].z += e.Right.z * s;
                    }
                    else
                    {
                        float s = lz >= 0f ? pz : -pz;
                        p[i].x += e.Fwd.x * s;
                        p[i].z += e.Fwd.z * s;
                    }
                }
            }
        }

        public static void CountClingers()
        {
            for (int k = 0; k < Entries.Count; k++) Entries[k].Clingers = 0;
            for (int i = 0; i < Swarm.HighWater; i++)
            {
                if (Swarm.State[i] != CreatureState.Clinging) continue;
                int t = Swarm.ClingTarget[i];
                if (t >= 0 && t < Entries.Count && Entries[t].Active) Entries[t].Clingers++;
            }
        }
    }
}
