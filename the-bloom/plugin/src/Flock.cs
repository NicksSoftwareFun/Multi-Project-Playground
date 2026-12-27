using System.Collections.Generic;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using UnityEngine;

namespace TheBloom.Swarm
{
    internal sealed class Flock
    {
        public int Id;
        public readonly List<int> Members = new List<int>();
        public Aircraft Carrier;
        public Vector3 Anchor;      // global
        public Vector3 AnchorVel;
        public float Heading;
        public float OrbitSign = 1f;
        public float Born;
        public Vector3 Center;
        public float Radius;
        public List<Rigidbody> Bodies;
        public float NextHide;
    }

    /// <summary>
    /// Flocks of small flyers. Each flock flies around an anchor that carries a
    /// hidden stock aircraft (the carrier) so air defences can detect and lock it.
    /// Guns are then re-aimed at single flyers (see AimPatch), and every flyer can
    /// be hit by bullets and blasts on its own.
    /// </summary>
    internal static class Flocks
    {
        public const int Capacity = 512;
        public const float HitRadius = 1.5f;

        public static readonly Vector3[] Pos = new Vector3[Capacity];
        public static readonly Vector3[] Vel = new Vector3[Capacity];
        public static readonly Vector3[] Offset = new Vector3[Capacity];
        public static readonly float[] Hp = new float[Capacity];
        public static readonly float[] Phase = new float[Capacity];
        public static readonly float[] Bank = new float[Capacity];
        public static readonly int[] FlockId = new int[Capacity];
        public static readonly bool[] Alive = new bool[Capacity];
        public static int HighWater;
        public static int AliveCount;
        public static int Killed;

        public static readonly List<Flock> All = new List<Flock>();
        public static readonly Dictionary<Unit, Flock> ByCarrier = new Dictionary<Unit, Flock>();
        private static readonly Stack<int> free = new Stack<int>();
        private static int nextId = 1;
        private static bool init;

        // Debris from flyers that splat in the air.
        public const int DebrisCap = 2048;
        public static readonly Vector3[] DPos = new Vector3[DebrisCap];
        public static readonly Vector3[] DVel = new Vector3[DebrisCap];
        public static readonly Vector3[] DSpin = new Vector3[DebrisCap];
        public static readonly Vector3[] DRot = new Vector3[DebrisCap];
        public static readonly float[] DLife = new float[DebrisCap];
        public static readonly float[] DSize = new float[DebrisCap];
        public static readonly bool[] DGlow = new bool[DebrisCap];
        public static int DebrisCount;

        private static void Init()
        {
            if (init) return;
            init = true;
            for (int i = Capacity - 1; i >= 0; i--) free.Push(i);
        }

        public static string Name(FactionHQ hq) => hq != null && hq.faction != null ? hq.faction.factionName : "none";

        public static FactionHQ BloomHQ()
        {
            FactionHQ target = Targets.TargetHQ;
            foreach (FactionHQ hq in FactionRegistry.GetAllHQs())
                if (hq != null && hq != target) return hq;
            return null;
        }

        public static Flock Spawn(Vector3 center, int count)
        {
            Init();
            float now = Time.time;
            var f = new Flock { Id = nextId++, Anchor = center, Born = now, OrbitSign = Random.value < 0.5f ? -1f : 1f };
            int ti = Targets.Nearest(center, 1e7f, null);
            Vector3 dir = ti >= 0 ? Targets.Entries[ti].Pos - center : Vector3.forward;
            dir.y = 0f;
            f.Heading = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            float spacing = Settings.FlockSpacing.Value;
            float r = spacing * Mathf.Pow(count, 1f / 3f) * 0.75f;
            for (int k = 0; k < count && free.Count > 0; k++)
            {
                int i = free.Pop();
                if (i >= HighWater) HighWater = i + 1;
                Vector3 o = Random.insideUnitSphere;
                o = new Vector3(o.x * r * 1.3f, o.y * r * 0.45f, o.z * r);
                Offset[i] = o;
                Pos[i] = center + Quaternion.Euler(0f, f.Heading, 0f) * o;
                Vel[i] = Quaternion.Euler(0f, f.Heading, 0f) * Vector3.forward * Settings.FlockSpeed.Value;
                Hp[i] = Settings.FlyerHitPoints.Value;
                Phase[i] = Random.value * 24f;
                Bank[i] = 0f;
                FlockId[i] = f.Id;
                Alive[i] = true;
                AliveCount++;
                f.Members.Add(i);
            }
            f.Carrier = SpawnCarrier(f);
            All.Add(f);
            BloomLog.Add($"Flock {f.Id}: {f.Members.Count} Skates" + (f.Carrier != null ? "" : " (no carrier: air defence cannot lock it)"), true);
            return f;
        }

        private static Aircraft SpawnCarrier(Flock f)
        {
            try
            {
                UnitDefinition def = FindCarrierDefinition(Settings.CarrierAircraft.Value);
                if (def == null || def.unitPrefab == null)
                {
                    BloomLog.Add($"Carrier aircraft {Settings.CarrierAircraft.Value} not found");
                    return null;
                }
                FactionHQ hq = BloomHQ();
                if (hq == null) { BloomLog.Add("No faction left over to own the flock"); return null; }
                Spawner sp = NetworkSceneSingleton<Spawner>.i;
                Aircraft a = sp.SpawnAircraft(null, def.unitPrefab, new Loadout(), 1f, default(LiveryKey),
                    new GlobalPosition(f.Anchor), Quaternion.Euler(0f, f.Heading, 0f), Vector3.zero, null, hq,
                    "Bloom Flock " + f.Id, 0.5f, 0.5f);
                if (a == null) return null;
                SwarmPlugin.Log.LogInfo($"Flock {f.Id} carrier {def.jsonKey} owned by {Name(hq)}, attacking {Name(Targets.TargetHQ)}");
                ByCarrier[a] = f;
                Hide(f, a);
                return a;
            }
            catch (System.Exception ex)
            {
                SwarmPlugin.Log.LogError("Carrier spawn failed: " + ex);
                return null;
            }
        }

        private static UnitDefinition FindCarrierDefinition(string key)
        {
            if (Encyclopedia.Lookup != null && Encyclopedia.Lookup.TryGetValue(key, out UnitDefinition d) && d != null) return d;
            var list = Encyclopedia.i != null ? Encyclopedia.i.aircraft : null;
            if (list == null) return null;
            AircraftDefinition lightest = null;
            foreach (AircraftDefinition a in list)
            {
                if (a == null || a.unitPrefab == null) continue;
                if (a.jsonKey == key || a.name == key || (a.unitName != null && a.unitName.Contains(key))) return a;
                if (a.mass > 100f && (lightest == null || a.mass < lightest.mass)) lightest = a;
            }
            return lightest;
        }

        /// <summary>The carrier is invisible, silent, has no colliders and is moved by the flock.</summary>
        private static void Hide(Flock f, Aircraft a)
        {
            f.Bodies = new List<Rigidbody>(a.GetComponentsInChildren<Rigidbody>(true));
            foreach (Rigidbody rb in f.Bodies) { rb.isKinematic = true; rb.useGravity = false; rb.detectCollisions = false; }
            foreach (Collider c in a.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            foreach (Renderer r in a.GetComponentsInChildren<Renderer>(true)) { r.enabled = false; r.forceRenderingOff = true; }
            foreach (AudioSource s in a.GetComponentsInChildren<AudioSource>(true)) s.mute = true;
            foreach (ParticleSystem ps in a.GetComponentsInChildren<ParticleSystem>(true)) ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            foreach (Light l in a.GetComponentsInChildren<Light>(true)) l.enabled = false;
            foreach (TrailRenderer t in a.GetComponentsInChildren<TrailRenderer>(true)) t.enabled = false;
        }

        public static void Clear()
        {
            foreach (Flock f in All) DestroyCarrier(f);
            All.Clear();
            ByCarrier.Clear();
            for (int i = 0; i < HighWater; i++) Alive[i] = false;
            free.Clear();
            for (int i = Capacity - 1; i >= 0; i--) free.Push(i);
            init = true;
            HighWater = 0;
            AliveCount = 0;
            DebrisCount = 0;
            AimPatch.Clear();
        }

        private static void DestroyCarrier(Flock f)
        {
            if (f.Carrier == null) return;
            ByCarrier.Remove(f.Carrier);
            try
            {
                var nm = NetworkManagerNuclearOption.i;
                if (nm != null && nm.Server.Active) nm.ServerObjectManager.Destroy(f.Carrier.Identity, true);
            }
            catch (System.Exception ex) { SwarmPlugin.Log.LogWarning("Carrier removal failed: " + ex.Message); }
            f.Carrier = null;
        }

        public static bool Damage(int i, float amount, Vector3 hitVel)
        {
            if (!Alive[i] || amount <= 0f) return false;
            Hp[i] -= amount;
            if (Hp[i] > 0f) return false;
            Splat(i, hitVel);
            return true;
        }

        /// <summary>Small flyers burst in the air: the body is gone and chunks fall.</summary>
        private static void Splat(int i, Vector3 hitVel)
        {
            Alive[i] = false;
            AliveCount--;
            Killed++;
            free.Push(i);
            Vector3 push = hitVel.sqrMagnitude > 1f ? hitVel.normalized * 6f : Vector3.zero;
            for (int k = 0; k < 9 && DebrisCount < DebrisCap; k++)
            {
                int d = DebrisCount++;
                DPos[d] = Pos[i] + Random.insideUnitSphere * 0.8f;
                DVel[d] = Vel[i] * 0.6f + push + Random.insideUnitSphere * 11f;
                DSpin[d] = Random.insideUnitSphere * 720f;
                DRot[d] = Random.insideUnitSphere * 180f;
                DLife[d] = 2.5f + Random.value * 2f;
                DSize[d] = k < 2 ? 0.9f : 0.45f + Random.value * 0.6f;
                DGlow[d] = k == 2 || k == 3;
            }
        }

        public static void Tick(float dt)
        {
            if (dt <= 0f) return;
            float now = Time.time;
            for (int n = All.Count - 1; n >= 0; n--)
            {
                Flock f = All[n];
                f.Members.RemoveAll(i => !Alive[i] || FlockId[i] != f.Id);
                if (f.Members.Count == 0)
                {
                    DestroyCarrier(f);
                    All.RemoveAt(n);
                    BloomLog.Add($"Flock {f.Id} destroyed");
                    continue;
                }
                FlyAnchor(f, dt, now);
                FlyMembers(f, dt, now);
                MoveCarrier(f, now);
            }
            UpdateDebris(dt);
        }

        private static float GroundY(Vector3 g)
        {
            Vector3 o = Datum.originPosition;
            if (Physics.Raycast(new Vector3(g.x + o.x, 9000f, g.z + o.z), Vector3.down, out RaycastHit h, 12000f, 1 << PhysicsLayers.Statics, QueryTriggerInteraction.Ignore))
                return Mathf.Max(h.point.y - o.y, 0f);
            return 0f;
        }

        private static void FlyAnchor(Flock f, float dt, float now)
        {
            float speed = Settings.FlockSpeed.Value;
            int ti = Targets.Nearest(f.Anchor, 1e7f, null);
            float desiredHeading = f.Heading;
            float agl = Settings.FlockAltitude.Value;
            if (ti >= 0)
            {
                Vector3 to = Targets.Entries[ti].Pos - f.Anchor;
                to.y = 0f;
                float d = to.magnitude;
                float orbitR = Settings.FlockOrbitRadius.Value;
                Vector3 dir;
                if (d > orbitR * 1.6f) dir = to / Mathf.Max(d, 1f);
                else
                {
                    // Circle the target, pulling in or out towards the orbit radius.
                    Vector3 radial = -to / Mathf.Max(d, 1f);
                    Vector3 tangent = new Vector3(-radial.z, 0f, radial.x) * f.OrbitSign;
                    dir = (tangent + radial * Mathf.Clamp((orbitR - d) / orbitR, -0.8f, 0.8f) * 1.5f).normalized;
                    agl = agl * 0.7f + Mathf.Sin(now * 0.15f + f.Id) * agl * 0.25f;
                }
                desiredHeading = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            }
            f.Heading = Mathf.MoveTowardsAngle(f.Heading, desiredHeading, 14f * dt);
            float ground = GroundY(f.Anchor);
            float vy = Mathf.Clamp((ground + agl - f.Anchor.y) * 0.4f, -12f, 12f);
            Vector3 fwd = Quaternion.Euler(0f, f.Heading, 0f) * Vector3.forward;
            f.AnchorVel = fwd * speed + Vector3.up * vy;
            f.Anchor += f.AnchorVel * dt;
        }

        private static void FlyMembers(Flock f, float dt, float now)
        {
            Quaternion rot = Quaternion.Euler(0f, f.Heading, 0f);
            float maxSpeed = Settings.FlockSpeed.Value * 1.7f;
            List<int> m = f.Members;
            Vector3 sum = Vector3.zero;
            for (int k = 0; k < m.Count; k++)
            {
                int i = m[k];
                float s = i * 0.37f;
                Vector3 wander = new Vector3(Mathf.Sin(now * 0.31f + s), Mathf.Sin(now * 0.43f + s * 2f) * 0.5f, Mathf.Sin(now * 0.27f + s * 3f)) * 6f;
                Vector3 goal = f.Anchor + rot * Offset[i] + wander;
                Vector3 acc = (goal - Pos[i]) * 0.6f + (f.AnchorVel - Vel[i]) * 1.2f;
                // Keep clear of neighbours.
                for (int q = 0; q < m.Count; q++)
                {
                    int j = m[q];
                    if (j == i) continue;
                    Vector3 d = Pos[i] - Pos[j];
                    float d2 = d.sqrMagnitude;
                    if (d2 < 36f && d2 > 1e-4f) acc += d * (12f / d2);
                }
                Vector3 old = Vel[i];
                Vector3 v = old + Vector3.ClampMagnitude(acc, 25f) * dt;
                if (v.sqrMagnitude > maxSpeed * maxSpeed) v = v.normalized * maxSpeed;
                Vel[i] = v;
                Pos[i] += v * dt;
                Vector3 right = Vector3.Cross(Vector3.up, v).normalized;
                float lateral = Vector3.Dot((v - old) / dt, right);
                Bank[i] = Mathf.Lerp(Bank[i], Mathf.Clamp(-lateral * 4f, -55f, 55f), Mathf.Clamp01(3f * dt));
                Phase[i] += dt * 30f * (v.y > 6f ? 1.4f : 1f);
                sum += Pos[i];
            }
            f.Center = sum / m.Count;
            float r2 = 0f;
            for (int k = 0; k < m.Count; k++) r2 = Mathf.Max(r2, (Pos[m[k]] - f.Center).sqrMagnitude);
            f.Radius = Mathf.Sqrt(r2) + HitRadius;
        }

        private static void MoveCarrier(Flock f, float now)
        {
            if (f.Carrier == null) return;
            if (f.Carrier.disabled) { ByCarrier.Remove(f.Carrier); f.Carrier = null; return; }
            Vector3 local = f.Center + Datum.originPosition;
            Quaternion rot = f.AnchorVel.sqrMagnitude > 1f ? Quaternion.LookRotation(f.AnchorVel) : Quaternion.identity;
            if (now < f.Born + 5f || now > f.NextHide)
            {
                // Parts can be set up after spawn, so keep them hidden and inert.
                f.NextHide = now + 2f;
                Hide(f, f.Carrier);
            }
            f.Carrier.transform.SetPositionAndRotation(local, rot);
        }

        private static void UpdateDebris(float dt)
        {
            int n = DebrisCount;
            for (int d = n - 1; d >= 0; d--)
            {
                DLife[d] -= dt;
                Vector3 v = DVel[d];
                v.y -= 9.81f * dt;
                v *= 1f - 0.4f * dt;
                DVel[d] = v;
                DPos[d] += v * dt;
                DRot[d] += DSpin[d] * dt;
                if (DLife[d] <= 0f)
                {
                    int last = --DebrisCount;
                    DPos[d] = DPos[last]; DVel[d] = DVel[last]; DSpin[d] = DSpin[last]; DRot[d] = DRot[last];
                    DLife[d] = DLife[last]; DSize[d] = DSize[last]; DGlow[d] = DGlow[last];
                }
            }
        }

        /// <summary>First living flyer hit by a segment (global), or -1.</summary>
        public static int RaycastSegment(Vector3 start, Vector3 seg, out float bestT)
        {
            bestT = 1f;
            int best = -1;
            float segLenSq = seg.sqrMagnitude;
            if (segLenSq < 1e-8f || All.Count == 0) return -1;
            float r2 = HitRadius * HitRadius;
            foreach (Flock f in All)
            {
                // Segment against the flock's bounding sphere first.
                Vector3 w0 = f.Center - start;
                float t0 = Mathf.Clamp01(Vector3.Dot(w0, seg) / segLenSq);
                if ((start + seg * t0 - f.Center).sqrMagnitude > f.Radius * f.Radius) continue;
                foreach (int i in f.Members)
                {
                    if (!Alive[i]) continue;
                    Vector3 w = Pos[i] - start;
                    float tc = Vector3.Dot(w, seg) / segLenSq;
                    if (tc < 0f || tc > bestT) continue;
                    if ((start + seg * tc - Pos[i]).sqrMagnitude > r2) continue;
                    bestT = tc;
                    best = i;
                }
            }
            return best;
        }

        public static int NearestMember(Flock f, Vector3 g)
        {
            int best = -1;
            float bd = float.MaxValue;
            foreach (int i in f.Members)
            {
                if (!Alive[i]) continue;
                float d = (Pos[i] - g).sqrMagnitude;
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        /// <summary>Blast damage to flyers, same falloff as the ground swarm.</summary>
        public static int ApplyBlast(float yield, Vector3 center)
        {
            if (AliveCount == 0) return 0;
            float p = Mathf.Pow(yield, 0.3333f);
            float range = 20f * p;
            float tol = Mathf.Max(0.01f, Settings.BlastTolerance.Value);
            int kills = 0;
            foreach (Flock f in All)
            {
                if ((f.Center - center).magnitude > range + f.Radius) continue;
                for (int k = 0; k < f.Members.Count; k++)
                {
                    int i = f.Members[k];
                    if (!Alive[i]) continue;
                    float d = Vector3.Distance(Pos[i], center);
                    if (d > range) continue;
                    float scaled = Mathf.Max(d / p, 1f);
                    float dmg = 25000f / (scaled * scaled * scaled) / tol;
                    if (Damage(i, dmg, Pos[i] - center)) kills++;
                }
            }
            return kills;
        }
    }
}
