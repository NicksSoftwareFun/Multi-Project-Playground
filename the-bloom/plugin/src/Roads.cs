using System.Collections.Generic;
using RoadPathfinding;
using UnityEngine;

namespace TheBloom.Swarm
{
    /// <summary>A route as a polyline in global coordinates, with arc length lookup.</summary>
    internal sealed class Route
    {
        public readonly List<Vector3> Points = new List<Vector3>();
        public readonly List<bool> Bridge = new List<bool>();
        public readonly List<float> Cum = new List<float>();
        public readonly List<Road> Roads = new List<Road>();
        public float Length;

        public void Add(Vector3 p, bool bridge)
        {
            if (Points.Count > 0)
            {
                Vector3 last = Points[Points.Count - 1];
                float d = Flat(p - last);
                if (d < 0.5f) return;
                Length += d;
            }
            Points.Add(p);
            Bridge.Add(bridge);
            Cum.Add(Length);
        }

        private static float Flat(Vector3 v) => Mathf.Sqrt(v.x * v.x + v.z * v.z);

        private int Segment(float s)
        {
            int lo = 0, hi = Cum.Count - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (Cum[mid] <= s) lo = mid; else hi = mid;
            }
            return lo;
        }

        public Vector3 PointAt(float s, out Vector3 tangent, out bool bridge)
        {
            int n = Points.Count;
            if (n == 0) { tangent = Vector3.forward; bridge = false; return Vector3.zero; }
            if (n == 1) { tangent = Vector3.forward; bridge = Bridge[0]; return Points[0]; }
            s = Mathf.Clamp(s, 0f, Length);
            int i = Segment(s);
            if (i >= n - 1) i = n - 2;
            Vector3 a = Points[i], b = Points[i + 1];
            float segLen = Cum[i + 1] - Cum[i];
            float t = segLen > 1e-4f ? (s - Cum[i]) / segLen : 0f;
            Vector3 d = b - a; d.y = 0f;
            tangent = d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.forward;
            bridge = Bridge[i] && Bridge[i + 1];
            return Vector3.Lerp(a, b, t);
        }
    }

    /// <summary>
    /// Shortest paths over the map's road network. Each pack routed over a road
    /// adds RoutePenalty to that road's cost, so later packs fan out onto parallel
    /// roads instead of queueing behind the first one.
    /// </summary>
    internal static class Roads
    {
        private const float MaxRoadJoinDistance = 1500f;

        private static RoadNetwork network;
        private static readonly Dictionary<Node, int> index = new Dictionary<Node, int>();
        private static readonly List<Node> nodes = new List<Node>();
        private static readonly Dictionary<Road, int> usage = new Dictionary<Road, int>();
        private static float[] dist = new float[0];
        private static int[] prevNode = new int[0];
        private static Road[] prevRoad = new Road[0];
        private static bool[] done = new bool[0];

        public static int NodeCount => nodes.Count;

        public static void Reset()
        {
            network = null;
            index.Clear();
            nodes.Clear();
            usage.Clear();
        }

        private static bool Ready()
        {
            LevelInfo li = LevelInfo.i;
            RoadNetwork net = li != null ? li.roadNetwork : null;
            if (net == null || net.nodes == null || net.nodes.Count == 0) return false;
            if (!ReferenceEquals(net, network) || nodes.Count != net.nodes.Count)
            {
                network = net;
                index.Clear();
                nodes.Clear();
                usage.Clear();
                foreach (Node n in net.nodes)
                {
                    if (n == null || index.ContainsKey(n)) continue;
                    index[n] = nodes.Count;
                    nodes.Add(n);
                }
                int c = nodes.Count;
                dist = new float[c];
                prevNode = new int[c];
                prevRoad = new Road[c];
                done = new bool[c];
            }
            return nodes.Count > 0;
        }

        public static void Use(Route r, int amount)
        {
            if (r == null) return;
            foreach (Road road in r.Roads)
            {
                usage.TryGetValue(road, out int u);
                u += amount;
                if (u <= 0) usage.Remove(road); else usage[road] = u;
            }
        }

        private static int NearestNode(Vector3 g, out float d)
        {
            d = float.MaxValue;
            int best = -1;
            for (int i = 0; i < nodes.Count; i++)
            {
                GlobalPosition p = nodes[i].position;
                float dx = p.x - g.x, dz = p.z - g.z;
                float dd = dx * dx + dz * dz;
                if (dd < d) { d = dd; best = i; }
            }
            d = Mathf.Sqrt(d);
            return best;
        }

        /// <summary>Builds a road route from start to goal, or a straight one if roads do not help.</summary>
        public static Route Build(Vector3 start, Vector3 goal)
        {
            var route = new Route();
            float direct = Vector3.Distance(new Vector3(start.x, 0f, start.z), new Vector3(goal.x, 0f, goal.z));
            if (direct < 350f || !Ready())
            {
                route.Add(start, false);
                route.Add(goal, false);
                return route;
            }

            int a = NearestNode(start, out float da);
            int b = NearestNode(goal, out float db);
            if (a < 0 || b < 0 || a == b || da > MaxRoadJoinDistance || db > MaxRoadJoinDistance || da + db > direct)
            {
                route.Add(start, false);
                route.Add(goal, false);
                return route;
            }

            if (!Dijkstra(a, b))
            {
                route.Add(start, false);
                route.Add(goal, false);
                return route;
            }

            // Walk back from the goal node, then emit road points start to goal.
            var chain = new List<int>();
            var chainRoads = new List<Road>();
            for (int n = b; n != a; n = prevNode[n])
            {
                chain.Add(n);
                chainRoads.Add(prevRoad[n]);
                if (chain.Count > nodes.Count) break;
            }
            chain.Reverse();
            chainRoads.Reverse();

            route.Add(start, false);
            int from = a;
            for (int k = 0; k < chain.Count; k++)
            {
                Road road = chainRoads[k];
                if (road == null || road.points == null || road.points.Count == 0) { from = chain[k]; continue; }
                bool bridge = road.IsBridge();
                Vector3 fromPos = nodes[from].position.AsVector3();
                Vector3 first = road.points[0].AsVector3();
                Vector3 last = road.points[road.points.Count - 1].AsVector3();
                bool forward = (first - fromPos).sqrMagnitude <= (last - fromPos).sqrMagnitude;
                int cnt = road.points.Count;
                for (int q = 0; q < cnt; q++)
                {
                    Vector3 p = road.points[forward ? q : cnt - 1 - q].AsVector3();
                    route.Add(p, bridge);
                }
                route.Roads.Add(road);
                from = chain[k];
            }
            route.Add(goal, false);
            return route;
        }

        private static bool Dijkstra(int src, int dst)
        {
            int c = nodes.Count;
            for (int i = 0; i < c; i++)
            {
                dist[i] = float.MaxValue;
                prevNode[i] = -1;
                prevRoad[i] = null;
                done[i] = false;
            }
            float penalty = Settings.RoutePenalty.Value;
            var heap = new MinHeap(256);
            dist[src] = 0f;
            heap.Push(src, 0f);
            while (heap.Count > 0)
            {
                heap.Pop(out int u, out float du);
                if (done[u]) continue;
                done[u] = true;
                if (u == dst) return true;
                foreach (var kv in nodes[u].connectionsLookup)
                {
                    Road road = kv.Key;
                    Node vn = kv.Value;
                    if (road == null || vn == null || !index.TryGetValue(vn, out int v) || done[v]) continue;
                    // A destroyed bridge already carries a huge length.
                    if (road.length >= 1e5f) continue;
                    usage.TryGetValue(road, out int used);
                    float w = Mathf.Max(1f, road.length) * (1f + penalty * used);
                    float nd = du + w;
                    if (nd < dist[v])
                    {
                        dist[v] = nd;
                        prevNode[v] = u;
                        prevRoad[v] = road;
                        heap.Push(v, nd);
                    }
                }
            }
            return false;
        }

        private sealed class MinHeap
        {
            private int[] items;
            private float[] keys;
            public int Count;

            public MinHeap(int cap)
            {
                items = new int[cap];
                keys = new float[cap];
            }

            public void Push(int item, float key)
            {
                if (Count == items.Length)
                {
                    System.Array.Resize(ref items, Count * 2);
                    System.Array.Resize(ref keys, Count * 2);
                }
                int i = Count++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (keys[p] <= key) break;
                    items[i] = items[p]; keys[i] = keys[p];
                    i = p;
                }
                items[i] = item; keys[i] = key;
            }

            public void Pop(out int item, out float key)
            {
                item = items[0]; key = keys[0];
                int lastItem = items[--Count];
                float lastKey = keys[Count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1;
                    if (l >= Count) break;
                    int r = l + 1;
                    int m = (r < Count && keys[r] < keys[l]) ? r : l;
                    if (keys[m] >= lastKey) break;
                    items[i] = items[m]; keys[i] = keys[m];
                    i = m;
                }
                if (Count > 0) { items[i] = lastItem; keys[i] = lastKey; }
            }
        }
    }
}
