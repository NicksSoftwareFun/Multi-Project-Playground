using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Ground height for every creature from one batched raycast job per frame.
    /// The job is scheduled at the end of a tick and read at the start of the next.
    /// </summary>
    internal static class Terrain
    {
        private const float RayStart = 60f;
        private const float RayLength = 200f;
        private const int WaterLayer = 4;

        private static NativeArray<RaycastCommand> commands;
        private static NativeArray<RaycastHit> hits;
        private static readonly int[] rayOwner = new int[Swarm.Capacity];
        private static readonly bool[] fresh = new bool[Swarm.Capacity];
        private static int rayCount;
        private static JobHandle handle;
        private static bool pending;
        private static Vector3 originAtSchedule;
        private static int frame;

        public static void MarkFresh(int i) => fresh[i] = true;

        private static void Ensure()
        {
            if (commands.IsCreated) return;
            commands = new NativeArray<RaycastCommand>(Swarm.Capacity, Allocator.Persistent);
            hits = new NativeArray<RaycastHit>(Swarm.Capacity, Allocator.Persistent);
        }

        public static void Complete()
        {
            if (!pending) return;
            handle.Complete();
            pending = false;
            float oy = originAtSchedule.y;
            for (int k = 0; k < rayCount; k++)
            {
                int i = rayOwner[k];
                if (Swarm.State[i] == CreatureState.Free) continue;
                RaycastHit h = hits[k];
                Collider c = h.collider;
                if (c == null) continue;
                Swarm.InWater[i] = c.gameObject.layer == WaterLayer;
                float y = h.point.y - oy;
                // Global sea level is y = 0.
                if (y < 0f) { y = 0f; Swarm.InWater[i] = true; }
                Swarm.GroundY[i] = y;
                if (fresh[i])
                {
                    fresh[i] = false;
                    Swarm.Pos[i].y = Swarm.InWater[i] ? y - 0.35f : y;
                }
            }
        }

        public static void Schedule()
        {
            Ensure();
            Vector3 origin = Datum.originPosition;
            originAtSchedule = origin;
            int mask = (1 << PhysicsLayers.Statics) | (1 << WaterLayer);
            var query = new QueryParameters(mask, false, QueryTriggerInteraction.Ignore, false);
            frame++;
            int n = 0;
            int hw = Swarm.HighWater;
            for (int i = 0; i < hw; i++)
            {
                CreatureState s = Swarm.State[i];
                if (s == CreatureState.Free) continue;
                // Corpses and clinging creatures only need an occasional sample.
                if (!fresh[i] && s != CreatureState.Moving && ((i + frame) & 7) != 0) continue;
                Vector3 p = Swarm.Pos[i] + origin;
                p.y = Mathf.Max(p.y, Swarm.GroundY[i] + origin.y) + RayStart;
                commands[n] = new RaycastCommand(p, Vector3.down, query, RayLength);
                rayOwner[n] = i;
                n++;
            }
            rayCount = n;
            if (n == 0) return;
            var cmdSlice = commands.GetSubArray(0, n);
            var hitSlice = hits.GetSubArray(0, n);
            handle = RaycastCommand.ScheduleBatch(cmdSlice, hitSlice, 32, 1, default(JobHandle));
            pending = true;
        }

        public static void Dispose()
        {
            if (pending) { handle.Complete(); pending = false; }
            if (commands.IsCreated) commands.Dispose();
            if (hits.IsCreated) hits.Dispose();
        }
    }
}
