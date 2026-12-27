using UnityEngine;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Uniform grid hash over creature positions (x/z only). Rebuilt every tick.
    /// </summary>
    internal static class SpatialHash
    {
        private const int TableSize = 8192;
        private const int Mask = TableSize - 1;

        private static readonly int[] head = new int[TableSize];
        private static readonly int[] next = new int[Swarm.Capacity];
        private static readonly int[] stamp = new int[Swarm.Capacity];
        private static readonly Vector3[] delta = new Vector3[Swarm.Capacity];
        private static int stampValue;
        private static float cell = 1.8f;
        private static float invCell = 1f / 1.8f;

        public static float CellSize => cell;

        public static void Clear()
        {
            for (int i = 0; i < TableSize; i++) head[i] = -1;
        }

        private static int Hash(int ix, int iz) => ((ix * 73856093) ^ (iz * 19349663)) & Mask;

        public static int CellX(float x) => Mathf.FloorToInt(x * invCell);

        public static void Build(Vector3[] points, float cellSize)
        {
            cell = Mathf.Max(0.5f, cellSize);
            invCell = 1f / cell;
            Clear();
            int hw = Swarm.HighWater;
            CreatureState[] st = Swarm.State;
            for (int i = 0; i < hw; i++)
            {
                if (st[i] != CreatureState.Moving && st[i] != CreatureState.Clinging) continue;
                int h = Hash(Mathf.FloorToInt(points[i].x * invCell), Mathf.FloorToInt(points[i].z * invCell));
                next[i] = head[h];
                head[h] = i;
            }
        }

        /// <summary>One Jacobi pass of sphere separation on the x/z plane.</summary>
        public static void Separate(Vector3[] p, float minDist)
        {
            int hw = Swarm.HighWater;
            CreatureState[] st = Swarm.State;
            float minSq = minDist * minDist;
            for (int i = 0; i < hw; i++) delta[i] = Vector3.zero;

            for (int i = 0; i < hw; i++)
            {
                if (st[i] != CreatureState.Moving) continue;
                float px = p[i].x, pz = p[i].z;
                int cx = Mathf.FloorToInt(px * invCell), cz = Mathf.FloorToInt(pz * invCell);
                float dx = 0f, dz = 0f;
                for (int ox = -1; ox <= 1; ox++)
                {
                    for (int oz = -1; oz <= 1; oz++)
                    {
                        for (int j = head[Hash(cx + ox, cz + oz)]; j >= 0; j = next[j])
                        {
                            if (j == i) continue;
                            float ex = px - p[j].x, ez = pz - p[j].z;
                            float d2 = ex * ex + ez * ez;
                            if (d2 >= minSq) continue;
                            if (d2 < 1e-6f)
                            {
                                // Exactly on top of each other: split on a stable axis.
                                dx += (i < j ? 0.5f : -0.5f) * minDist;
                                continue;
                            }
                            float d = Mathf.Sqrt(d2);
                            // Clinging creatures do not move, so the mover takes the whole correction.
                            float share = st[j] == CreatureState.Clinging ? 1f : 0.5f;
                            float k = (minDist - d) * share / d;
                            dx += ex * k;
                            dz += ez * k;
                        }
                    }
                }
                delta[i] = new Vector3(dx, 0f, dz);
            }

            for (int i = 0; i < hw; i++)
            {
                if (st[i] != CreatureState.Moving) continue;
                Vector3 d = delta[i];
                // Limit how far one pass can shove a creature, which keeps dense crowds stable.
                float m2 = d.x * d.x + d.z * d.z;
                if (m2 > 0.36f) d *= 0.6f / Mathf.Sqrt(m2);
                p[i].x += d.x;
                p[i].z += d.z;
            }
        }

        public static readonly int[] QueryBuffer = new int[Swarm.Capacity];

        /// <summary>Fills QueryBuffer with living creatures whose cell touches the circle. Returns the count.</summary>
        public static int Query(Vector3 center, float radius)
        {
            int x0 = Mathf.FloorToInt((center.x - radius) * invCell), x1 = Mathf.FloorToInt((center.x + radius) * invCell);
            int z0 = Mathf.FloorToInt((center.z - radius) * invCell), z1 = Mathf.FloorToInt((center.z + radius) * invCell);
            stampValue++;
            int n = 0;
            for (int x = x0; x <= x1; x++)
            {
                for (int z = z0; z <= z1; z++)
                {
                    for (int j = head[Hash(x, z)]; j >= 0; j = next[j])
                    {
                        if (stamp[j] == stampValue) continue;
                        stamp[j] = stampValue;
                        QueryBuffer[n++] = j;
                    }
                }
            }
            return n;
        }

        /// <summary>Number of grid cells a circle query would visit.</summary>
        public static long CellsFor(float radius)
        {
            long n = (long)(2f * radius * invCell) + 2;
            return n * n;
        }

        /// <summary>
        /// Segment against creature spheres (centre at body height). Marches the
        /// segment one cell at a time and checks the 3x3 block around each step.
        /// </summary>
        public static int Raycast(Vector3 start, Vector3 seg, float radius, float bodyHeight, out float bestT)
        {
            bestT = 1f;
            int best = -1;
            float len = Mathf.Sqrt(seg.x * seg.x + seg.z * seg.z);
            int steps = Mathf.Max(1, Mathf.CeilToInt(len * invCell));
            if (steps > 200) steps = 200;
            float segLenSq = seg.sqrMagnitude;
            if (segLenSq < 1e-8f) return -1;
            float r2 = radius * radius;
            stampValue++;
            int lastCx = int.MinValue, lastCz = int.MinValue;
            for (int s = 0; s <= steps; s++)
            {
                float t = (float)s / steps;
                int cx = Mathf.FloorToInt((start.x + seg.x * t) * invCell);
                int cz = Mathf.FloorToInt((start.z + seg.z * t) * invCell);
                if (cx == lastCx && cz == lastCz) continue;
                lastCx = cx; lastCz = cz;
                for (int ox = -1; ox <= 1; ox++)
                {
                    for (int oz = -1; oz <= 1; oz++)
                    {
                        for (int j = head[Hash(cx + ox, cz + oz)]; j >= 0; j = next[j])
                        {
                            if (stamp[j] == stampValue) continue;
                            stamp[j] = stampValue;
                            Vector3 c = Swarm.Pos[j];
                            c.y += bodyHeight;
                            // Closest approach of the segment to the sphere centre.
                            Vector3 w = c - start;
                            float tc = Vector3.Dot(w, seg) / segLenSq;
                            if (tc < 0f || tc > 1f) continue;
                            Vector3 closest = start + seg * tc;
                            if ((closest - c).sqrMagnitude > r2) continue;
                            if (tc < bestT)
                            {
                                bestT = tc;
                                best = j;
                            }
                        }
                    }
                }
                // Once something is hit, stop after the cell that holds it.
                if (best >= 0 && t > bestT + 2f * cell / Mathf.Max(len, 0.01f)) break;
            }
            return best;
        }
    }
}
