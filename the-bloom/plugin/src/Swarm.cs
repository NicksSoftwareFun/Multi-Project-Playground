using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace TheBloom.Swarm
{
    internal enum CreatureState : byte
    {
        Free = 0,
        Moving = 1,
        Clinging = 2,
        Corpse = 3,
    }

    /// <summary>
    /// All small swarm creatures, stored as parallel arrays. Positions are global
    /// (floating origin removed) so they survive origin shifts.
    /// </summary>
    internal static class Swarm
    {
        public const int Capacity = 2048;
        public const float BodyHeight = 0.6f;
        public const float HitRadius = 0.75f;
        public const float CorpseSeconds = 25f;

        public static readonly Vector3[] Pos = new Vector3[Capacity];
        public static readonly Vector3[] Vel = new Vector3[Capacity];
        public static readonly Vector3[] Pred = new Vector3[Capacity];
        public static readonly Vector3[] Desired = new Vector3[Capacity];
        public static readonly float[] GroundY = new float[Capacity];
        public static readonly bool[] InWater = new bool[Capacity];
        public static readonly float[] Hp = new float[Capacity];
        public static readonly float[] Yaw = new float[Capacity];
        public static readonly float[] Phase = new float[Capacity];
        public static readonly float[] MaxSpeed = new float[Capacity];
        public static readonly float[] DeathTime = new float[Capacity];
        public static readonly int[] PackId = new int[Capacity];
        public static readonly int[] ClingTarget = new int[Capacity];
        public static readonly int[] ClingSlot = new int[Capacity];
        public static readonly Vector3[] ClingPos = new Vector3[Capacity];
        public static readonly CreatureState[] State = new CreatureState[Capacity];

        public static int HighWater;
        public static int AliveCount;
        public static int CorpseCount;

        private static readonly int[] freeStack = new int[Capacity];
        private static int freeTop;
        private static bool initialised;

        // Stats for the Bloom Log.
        public static int KilledByBullets;
        public static int KilledByBlast;
        public static int KilledByCrush;
        public static int Absorbed;

        // Bounds of living creatures (global), refreshed every tick.
        public static Vector3 BoundsMin, BoundsMax;
        public static bool HasBounds;

        public static void Init()
        {
            if (initialised) return;
            initialised = true;
            freeTop = 0;
            for (int i = Capacity - 1; i >= 0; i--) freeStack[freeTop++] = i;
            HighWater = 0;
        }

        public static int Spawn(Vector3 globalPos, int pack, float speed)
        {
            Init();
            if (freeTop == 0) return -1;
            int i = freeStack[--freeTop];
            if (i >= HighWater) HighWater = i + 1;
            Pos[i] = globalPos;
            Pred[i] = globalPos;
            Vel[i] = Vector3.zero;
            Desired[i] = Vector3.zero;
            GroundY[i] = globalPos.y;
            InWater[i] = false;
            Hp[i] = Settings.CreatureHitPoints.Value;
            Yaw[i] = Random.Range(0f, 360f);
            Phase[i] = Random.Range(0f, 6.28f);
            MaxSpeed[i] = speed * Random.Range(0.9f, 1.1f);
            PackId[i] = pack;
            ClingTarget[i] = -1;
            ClingSlot[i] = -1;
            State[i] = CreatureState.Moving;
            AliveCount++;
            Terrain.MarkFresh(i);
            return i;
        }

        public static bool IsAlive(int i) => State[i] == CreatureState.Moving || State[i] == CreatureState.Clinging;

        public static void Kill(int i, bool leaveCorpse = true)
        {
            if (!IsAlive(i)) return;
            if (ClingTarget[i] >= 0) Targets.ReleaseSlot(ClingTarget[i], ClingSlot[i]);
            ClingTarget[i] = -1;
            ClingSlot[i] = -1;
            AliveCount--;
            if (leaveCorpse)
            {
                State[i] = CreatureState.Corpse;
                DeathTime[i] = Time.time;
                Vel[i] = Vector3.zero;
                CorpseCount++;
                Creep.OnCorpse(Pos[i]);
            }
            else
            {
                Free(i);
            }
        }

        private static void Free(int i)
        {
            if (State[i] == CreatureState.Corpse) CorpseCount--;
            State[i] = CreatureState.Free;
            PackId[i] = -1;
            freeStack[freeTop++] = i;
        }

        public static void ClearAll()
        {
            Init();
            for (int i = 0; i < HighWater; i++)
            {
                if (State[i] != CreatureState.Free)
                {
                    if (ClingTarget[i] >= 0) Targets.ReleaseSlot(ClingTarget[i], ClingSlot[i]);
                    ClingTarget[i] = -1;
                    ClingSlot[i] = -1;
                    State[i] = CreatureState.Free;
                    PackId[i] = -1;
                }
            }
            freeTop = 0;
            for (int i = Capacity - 1; i >= 0; i--) freeStack[freeTop++] = i;
            HighWater = 0;
            AliveCount = 0;
            CorpseCount = 0;
            HasBounds = false;
            SpatialHash.Clear();
        }

        public static void Shutdown()
        {
            Terrain.Dispose();
        }

        /// <summary>Damage from a bullet or claw. Returns true if the creature died.</summary>
        public static bool Damage(int i, float amount)
        {
            if (!IsAlive(i) || amount <= 0f) return false;
            Hp[i] -= amount;
            if (Hp[i] <= 0f)
            {
                Kill(i);
                return true;
            }
            return false;
        }

        /// <summary>Corpses sink into the creep and are freed after a while.</summary>
        public static void UpdateCorpses()
        {
            float now = Time.time;
            for (int i = 0; i < HighWater; i++)
            {
                if (State[i] == CreatureState.Corpse && now - DeathTime[i] > CorpseSeconds) Free(i);
            }
        }

        /// <summary>
        /// One crowd step: steer towards the desired velocity, then push overlapping
        /// spheres apart (position based, one layer deep, no stacking), then push
        /// creatures out of vehicle and building footprints.
        /// </summary>
        public static void Step(float dt)
        {
            if (dt <= 0f) return;
            float r = Settings.CreatureRadius.Value;
            float minDist = 2f * r;
            float accel = Mathf.Clamp01(4f * dt);

            for (int i = 0; i < HighWater; i++)
            {
                switch (State[i])
                {
                    case CreatureState.Moving:
                    {
                        Vector3 v = Vel[i];
                        Vector3 d = Desired[i];
                        v.x += (d.x - v.x) * accel;
                        v.z += (d.z - v.z) * accel;
                        Vel[i] = v;
                        Pred[i] = new Vector3(Pos[i].x + v.x * dt, Pos[i].y, Pos[i].z + v.z * dt);
                        break;
                    }
                    case CreatureState.Clinging:
                        Pred[i] = ClingPos[i];
                        break;
                }
            }

            SpatialHash.Build(Pred, minDist);
            int passes = Mathf.Clamp(Settings.SolverPasses.Value, 1, 6);
            for (int p = 0; p < passes; p++)
            {
                SpatialHash.Separate(Pred, minDist);
                Targets.PushOutOfFootprints(Pred, r);
            }

            float invDt = 1f / dt;
            bool any = false;
            Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 mx = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            for (int i = 0; i < HighWater; i++)
            {
                CreatureState s = State[i];
                if (s != CreatureState.Moving && s != CreatureState.Clinging) continue;

                Vector3 np = Pred[i];
                Vector3 nv = (np - Pos[i]) * invDt;
                nv.y = 0f;
                float cap = MaxSpeed[i] * 1.6f;
                if (s == CreatureState.Moving && nv.sqrMagnitude > cap * cap) nv = nv.normalized * cap;
                if (s == CreatureState.Moving) Vel[i] = nv;

                // Height follows the terrain samples, smoothed.
                float gy = InWater[i] ? GroundY[i] - 0.35f : GroundY[i];
                np.y = Mathf.Lerp(Pos[i].y, gy, Mathf.Clamp01(10f * dt));
                if (Mathf.Abs(np.y - gy) > 8f) np.y = gy;
                Pos[i] = np;

                float speed = Mathf.Sqrt(nv.x * nv.x + nv.z * nv.z);
                if (s == CreatureState.Moving && speed > 0.4f)
                {
                    float targetYaw = Mathf.Atan2(nv.x, nv.z) * Mathf.Rad2Deg;
                    Yaw[i] = Mathf.MoveTowardsAngle(Yaw[i], targetYaw, 360f * dt);
                }
                Phase[i] += (s == CreatureState.Clinging ? 9f : speed * 1.9f) * dt;

                if (np.x < mn.x) mn.x = np.x;
                if (np.y < mn.y) mn.y = np.y;
                if (np.z < mn.z) mn.z = np.z;
                if (np.x > mx.x) mx.x = np.x;
                if (np.y > mx.y) mx.y = np.y;
                if (np.z > mx.z) mx.z = np.z;
                any = true;
            }

            HasBounds = any;
            if (any)
            {
                BoundsMin = mn - new Vector3(2f, 2f, 2f);
                BoundsMax = mx + new Vector3(2f, 3f, 2f);
            }

            // Final positions go into the hash used by bullets and blasts.
            SpatialHash.Build(Pos, minDist);
        }

        /// <summary>
        /// First living creature hit by a segment (global coordinates), or -1.
        /// </summary>
        public static int RaycastSegment(Vector3 start, Vector3 delta, out float hitT)
        {
            hitT = 1f;
            if (!HasBounds) return -1;
            Vector3 end = start + delta;
            // Quick reject against the swarm bounding box.
            if (Mathf.Max(start.y, end.y) < BoundsMin.y || Mathf.Min(start.y, end.y) > BoundsMax.y) return -1;
            if (Mathf.Max(start.x, end.x) < BoundsMin.x || Mathf.Min(start.x, end.x) > BoundsMax.x) return -1;
            if (Mathf.Max(start.z, end.z) < BoundsMin.z || Mathf.Min(start.z, end.z) > BoundsMax.z) return -1;
            return SpatialHash.Raycast(start, delta, HitRadius, BodyHeight, out hitT);
        }
    }
}
