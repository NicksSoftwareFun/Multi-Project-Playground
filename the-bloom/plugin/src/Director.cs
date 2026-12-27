using System.Collections.Generic;
using System.Diagnostics;
using NuclearOption.Networking;
using UnityEngine;

namespace TheBloom.Swarm
{
    internal sealed class Pack
    {
        public int Id;
        public readonly List<int> Members = new List<int>();
        public Route Route;
        public float S;
        public float AnchorSpeed;
        public float Cohesion = 1f;
        public int Target = -1;
        public float TargetSince;
        public bool Engaged;
        public Vector3 Centroid;
        public Vector3 RouteGoal;
        public float LastRouteTime;
        public float NextThink;
        public float IdleSince;
        public readonly Dictionary<int, float> SkipUntil = new Dictionary<int, float>();
        public readonly HashSet<int> Skip = new HashSet<int>();
        public bool Dead;
    }

    /// <summary>
    /// Runs the swarm each frame: pack decisions, route following, surround slots,
    /// crowd step, terrain sampling and waves.
    /// </summary>
    internal static class Director
    {
        public const float RowSpacing = 2.3f;
        public const float ColSpacing = 2.0f;
        public const float EngageExtra = 120f;
        public const float DirectRange = 250f;

        public static readonly List<Pack> Packs = new List<Pack>();
        public static float SimMs;
        public static float SimMsPeak;
        public static int WaveIndex;
        public static bool AutoWaves;
        public static Vector3 LastSpawnPoint;
        public static bool HasSpawnPoint;

        private static int nextPackId = 1;
        private static float nextAutoWave;
        private static bool wasInGame;
        private static readonly Stopwatch watch = new Stopwatch();

        private static bool InGame()
        {
            GameState gs = GameManager.gameState;
            if (gs != GameState.SinglePlayer && gs != GameState.Multiplayer) return false;
            return LevelInfo.i != null && Datum.origin != null;
        }

        private static bool IsServer() =>
            NetworkManagerNuclearOption.i != null && NetworkManagerNuclearOption.i.Server.Active;

        public static void Tick(float dt)
        {
            bool inGame = InGame();
            if (!inGame)
            {
                if (wasInGame) ResetAll();
                wasInGame = false;
                return;
            }
            wasInGame = true;
            // Version 0.1 simulates on the host only. Clients get creature sync in a later build.
            if (!IsServer()) return;

            watch.Reset();
            watch.Start();
            dt = Mathf.Min(dt, 0.1f);

            Terrain.Complete();
            Targets.Tick(dt);

            float now = Time.time;
            for (int p = Packs.Count - 1; p >= 0; p--)
            {
                Pack pack = Packs[p];
                Prune(pack);
                if (pack.Members.Count == 0) { RemovePack(p); continue; }
                if (now >= pack.NextThink)
                {
                    pack.NextThink = now + 1f + Random.Range(0f, 0.2f);
                    Think(pack, now);
                    if (pack.Dead) { RemovePack(p); continue; }
                }
            }

            foreach (Pack pack in Packs) UpdatePack(pack, dt);

            Swarm.Step(dt);
            Flocks.Tick(dt);
            Targets.CountClingers();
            Swarm.UpdateCorpses();
            Terrain.Schedule();

            if (AutoWaves && HasSpawnPoint && Settings.WaveInterval.Value > 0f && now >= nextAutoWave)
            {
                nextAutoWave = now + Settings.WaveInterval.Value;
                SpawnWave(LastSpawnPoint, true);
            }

            watch.Stop();
            float ms = (float)watch.Elapsed.TotalMilliseconds;
            SimMs = Mathf.Lerp(SimMs, ms, 0.05f);
            SimMsPeak = Mathf.Max(SimMsPeak * 0.999f, ms);
        }

        public static void ResetAll()
        {
            Swarm.ClearAll();
            Flocks.Clear();
            foreach (Pack p in Packs) Roads.Use(p.Route, -1);
            Packs.Clear();
            Targets.Clear();
            Roads.Reset();
            Creep.Clear();
            AutoWaves = false;
            HasSpawnPoint = false;
            WaveIndex = 0;
            Swarm.KilledByBlast = Swarm.KilledByBullets = Swarm.KilledByCrush = Swarm.Absorbed = 0;
        }

        public static void ToggleAutoWaves()
        {
            AutoWaves = !AutoWaves;
            nextAutoWave = Time.time + Mathf.Max(5f, Settings.WaveInterval.Value);
            BloomLog.Add(AutoWaves
                ? (Settings.WaveInterval.Value > 0f ? $"Automatic waves on, every {Settings.WaveInterval.Value:0} s" : "Automatic waves on, but WaveInterval is 0 in the config")
                : "Automatic waves off");
        }

        private static void Prune(Pack pack)
        {
            List<int> m = pack.Members;
            Vector3 sum = Vector3.zero;
            int w = 0;
            for (int k = 0; k < m.Count; k++)
            {
                int i = m[k];
                if (!Swarm.IsAlive(i) || Swarm.PackId[i] != pack.Id) continue;
                m[w++] = i;
                sum += Swarm.Pos[i];
            }
            if (w < m.Count) m.RemoveRange(w, m.Count - w);
            if (w > 0) pack.Centroid = sum / w;
        }

        private static void RemovePack(int index)
        {
            Pack pack = Packs[index];
            Roads.Use(pack.Route, -1);
            pack.Route = null;
            Packs.RemoveAt(index);
        }

        public static void OnTargetLost(int target)
        {
            foreach (Pack p in Packs)
            {
                if (p.Target != target) continue;
                p.Target = -1;
                p.Engaged = false;
                p.NextThink = 0f;
            }
        }

        private static void Think(Pack pack, float now)
        {
            int n = pack.Members.Count;

            // Worn-down packs join a neighbour.
            if (n < 8 && n < Settings.PackSize.Value / 3)
            {
                Pack other = null;
                float best = 250f * 250f;
                foreach (Pack q in Packs)
                {
                    if (q == pack || q.Dead || q.Members.Count + n > 40) continue;
                    float d = (q.Centroid - pack.Centroid).sqrMagnitude;
                    if (d < best) { best = d; other = q; }
                }
                if (other != null)
                {
                    foreach (int i in pack.Members)
                    {
                        ReleaseCling(i);
                        Swarm.PackId[i] = other.Id;
                        other.Members.Add(i);
                    }
                    pack.Members.Clear();
                    pack.Dead = true;
                    return;
                }
            }

            // Expire the give-up list.
            if (pack.SkipUntil.Count > 0)
            {
                List<int> expired = null;
                foreach (var kv in pack.SkipUntil)
                    if (now >= kv.Value) (expired ?? (expired = new List<int>())).Add(kv.Key);
                if (expired != null)
                    foreach (int k in expired) { pack.SkipUntil.Remove(k); pack.Skip.Remove(k); }
            }

            int target = Targets.Nearest(pack.Centroid, Settings.AggroRange.Value, pack.Skip);
            if (target >= 0)
            {
                TargetEntry e = Targets.Entries[target];
                if (target != pack.Target)
                {
                    pack.Target = target;
                    pack.TargetSince = now;
                    Replan(pack, e.Pos, now);
                }
                else if (!pack.Engaged && (e.Pos - pack.RouteGoal).sqrMagnitude > 60f * 60f)
                {
                    Replan(pack, e.Pos, now);
                }
                pack.IdleSince = now;
            }
            else
            {
                pack.Target = -1;
                int objective = Targets.Nearest(pack.Centroid, 1e7f, pack.Skip);
                if (objective >= 0)
                {
                    Vector3 goal = Targets.Entries[objective].Pos;
                    if (pack.Route == null || (goal - pack.RouteGoal).sqrMagnitude > 200f * 200f || now - pack.LastRouteTime > 30f)
                        Replan(pack, goal, now);
                    pack.IdleSince = now;
                }
                else if (pack.Route == null)
                {
                    Replan(pack, pack.Centroid, now);
                }
            }

            pack.Engaged = false;
            if (pack.Target >= 0)
            {
                TargetEntry e = Targets.Entries[pack.Target];
                float d = Flat(e.Pos - pack.Centroid);
                pack.Engaged = d < e.Radius + EngageExtra;

                bool anyClinging = false;
                foreach (int i in pack.Members)
                    if (Swarm.State[i] == CreatureState.Clinging && Swarm.ClingTarget[i] == pack.Target) { anyClinging = true; break; }
                if (anyClinging) pack.TargetSince = now;
                else if (now - pack.TargetSince > Settings.ChaseGiveUpSeconds.Value)
                {
                    // Give up the chase and carry on.
                    pack.SkipUntil[pack.Target] = now + 90f;
                    pack.Skip.Add(pack.Target);
                    pack.Target = -1;
                    pack.Engaged = false;
                    pack.Route = null;
                }
            }

            // Small groups with nothing to do die off and sink into the creep.
            if (n <= 3 && pack.Target < 0 && now - pack.IdleSince > 30f)
            {
                foreach (int i in pack.Members) { Swarm.Absorbed++; Swarm.Kill(i); }
                pack.Members.Clear();
                pack.Dead = true;
            }
        }

        private static void Replan(Pack pack, Vector3 goal, float now)
        {
            Roads.Use(pack.Route, -1);
            pack.Route = Roads.Build(pack.Centroid, goal);
            Roads.Use(pack.Route, 1);
            pack.RouteGoal = goal;
            pack.LastRouteTime = now;
            int cols = Mathf.Max(1, Mathf.FloorToInt(Settings.RibbonWidth.Value / ColSpacing));
            int rows = Mathf.CeilToInt(pack.Members.Count / (float)cols);
            pack.S = Mathf.Min(pack.Route.Length, rows * RowSpacing * 0.5f);
        }

        private static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);

        private static void ReleaseCling(int i)
        {
            if (Swarm.ClingTarget[i] >= 0) Targets.ReleaseSlot(Swarm.ClingTarget[i], Swarm.ClingSlot[i]);
            Swarm.ClingTarget[i] = -1;
            Swarm.ClingSlot[i] = -1;
            if (Swarm.State[i] == CreatureState.Clinging) Swarm.State[i] = CreatureState.Moving;
        }

        private static Vector3 Steer(int i, Vector3 point, Vector3 follow, float maxSpeed)
        {
            Vector3 d = point - Swarm.Pos[i];
            d.y = 0f;
            float dist = d.magnitude;
            if (Swarm.InWater[i]) maxSpeed *= Settings.SwimSpeedFactor.Value;
            if (dist < 0.25f) return follow;
            float speed = Mathf.Min(maxSpeed, dist * 1.4f + follow.magnitude);
            return d * (speed / dist);
        }

        private static void UpdatePack(Pack pack, float dt)
        {
            List<int> m = pack.Members;
            if (m.Count == 0) return;

            if (pack.Engaged && pack.Target >= 0 && Targets.Entries[pack.Target].Active)
            {
                UpdateEngaged(pack, Targets.Entries[pack.Target]);
                return;
            }

            for (int k = 0; k < m.Count; k++) ReleaseCling(m[k]);

            Route route = pack.Route;
            if (route == null || route.Points.Count == 0)
            {
                for (int k = 0; k < m.Count; k++) Swarm.Desired[m[k]] = Vector3.zero;
                return;
            }

            float run = Settings.RunSpeed.Value;
            pack.AnchorSpeed = run * 0.8f * (pack.Cohesion > 0.6f ? 1f : 0.35f);
            pack.S = Mathf.Min(pack.S + pack.AnchorSpeed * dt, route.Length);
            bool atEnd = pack.S >= route.Length - 0.1f;

            float wide = Settings.RibbonWidth.Value;
            float narrow = Settings.BridgeRibbonWidth.Value;
            int placed = 0, row = 0, close = 0;
            while (placed < m.Count)
            {
                float arc = pack.S - row * RowSpacing;
                Vector3 tan;
                bool bridge;
                Vector3 c = route.PointAt(Mathf.Max(arc, 0f), out tan, out bridge);
                if (arc < 0f) c -= tan * (-arc);
                float width = bridge ? narrow : wide;
                int cols = Mathf.Max(1, Mathf.FloorToInt(width / ColSpacing));
                Vector3 right = new Vector3(tan.z, 0f, -tan.x);
                Vector3 follow = atEnd ? Vector3.zero : tan * pack.AnchorSpeed;
                for (int col = 0; col < cols && placed < m.Count; col++, placed++)
                {
                    int i = m[placed];
                    float lateral = (col - (cols - 1) * 0.5f) * ColSpacing;
                    Vector3 slot = c + right * lateral;
                    Swarm.Desired[i] = Steer(i, slot, follow, Swarm.MaxSpeed[i] * 1.15f);
                    float dx = slot.x - Swarm.Pos[i].x, dz = slot.z - Swarm.Pos[i].z;
                    if (dx * dx + dz * dz < 20f * 20f) close++;
                }
                row++;
            }
            pack.Cohesion = close / (float)m.Count;
        }

        private static void UpdateEngaged(Pack pack, TargetEntry e)
        {
            List<int> m = pack.Members;
            int target = pack.Target;
            Vector3 follow = new Vector3(e.Vel.x, 0f, e.Vel.z);
            float waitRadius = e.Radius + 3.5f;
            for (int k = 0; k < m.Count; k++)
            {
                int i = m[k];
                if (Swarm.ClingTarget[i] != target) ReleaseCling(i);
                if (Swarm.ClingTarget[i] < 0)
                {
                    int slot = Targets.ClaimSlot(target, i);
                    if (slot >= 0)
                    {
                        Swarm.ClingTarget[i] = target;
                        Swarm.ClingSlot[i] = slot;
                    }
                }

                Vector3 pos = Swarm.Pos[i];
                if (Swarm.ClingSlot[i] >= 0)
                {
                    Vector3 sp = Targets.SlotPosition(e, Swarm.ClingSlot[i], pos.y);
                    if (Swarm.State[i] == CreatureState.Clinging)
                    {
                        Swarm.ClingPos[i] = sp;
                        Vector3 look = e.Pos - sp;
                        Swarm.Yaw[i] = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
                    }
                    else
                    {
                        float dx = sp.x - pos.x, dz = sp.z - pos.z;
                        if (dx * dx + dz * dz < 1.2f * 1.2f)
                        {
                            Swarm.State[i] = CreatureState.Clinging;
                            Swarm.ClingPos[i] = sp;
                            Swarm.Vel[i] = Vector3.zero;
                        }
                        else
                        {
                            Swarm.Desired[i] = Steer(i, sp, follow, Swarm.MaxSpeed[i] * 1.2f);
                        }
                    }
                }
                else
                {
                    // Every slot is taken: crowd round in a second ring and wait for a gap.
                    Vector3 away = pos - e.Pos;
                    away.y = 0f;
                    if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
                    Vector3 ringPoint = e.Pos + away.normalized * waitRadius;
                    Swarm.Desired[i] = Steer(i, ringPoint, follow, Swarm.MaxSpeed[i]);
                }
            }
        }

        public static bool TryGetAimPoint(out Vector3 globalPoint)
        {
            globalPoint = Vector3.zero;
            Camera cam = Camera.main;
            if (cam == null) return false;
            var ray = new Ray(cam.transform.position, cam.transform.forward);
            if (!Physics.Raycast(ray, out RaycastHit hit, 30000f, 1 << PhysicsLayers.Statics, QueryTriggerInteraction.Ignore)) return false;
            globalPoint = hit.point - Datum.originPosition;
            return true;
        }

        public static void SpawnWave(Vector3 center, bool auto)
        {
            int budget = Settings.Cap - Swarm.AliveCount;
            if (budget <= 0)
            {
                BloomLog.Add($"Wave skipped: {Swarm.AliveCount} alive is at the cap of {Settings.Cap}");
                return;
            }
            WaveIndex++;
            int packs = Settings.PacksPerWave.Value + (auto ? (WaveIndex - 1) / 3 : 0);
            int size = Mathf.Clamp(Settings.PackSize.Value, 4, 40);
            int spawned = 0, made = 0;
            float now = Time.time;
            for (int p = 0; p < packs && budget > 0; p++)
            {
                int count = Mathf.Min(size, budget);
                var pack = new Pack { Id = nextPackId++, NextThink = now + p * 0.1f, IdleSince = now };
                float ang = p * 2.39996f;
                Vector3 pc = center + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (p == 0 ? 0f : 25f + 8f * p);
                float discR = Mathf.Sqrt(count) * 1.3f;
                for (int k = 0; k < count; k++)
                {
                    Vector2 off = Random.insideUnitCircle * discR;
                    int i = Swarm.Spawn(pc + new Vector3(off.x, 0f, off.y), pack.Id, Settings.RunSpeed.Value);
                    if (i < 0) break;
                    pack.Members.Add(i);
                    spawned++;
                }
                if (pack.Members.Count == 0) break;
                pack.Centroid = pc;
                Packs.Add(pack);
                budget -= pack.Members.Count;
                made++;
            }
            LastSpawnPoint = center;
            HasSpawnPoint = true;
            BloomLog.Add($"Wave {WaveIndex}: {made} packs, {spawned} creatures ({Swarm.AliveCount} alive, cap {Settings.Cap})", true);
        }
    }
}
