using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Draws every creature with GPU instancing: one placeholder body mesh and one
    /// glow mesh, no GameObjects, no Animator. Walk, claw and death poses are done
    /// in the instance matrix until the real creature mesh and its animation
    /// texture arrive.
    /// </summary>
    internal static class SwarmRenderer
    {
        private const int Batch = 1023;

        private static Mesh body, glow;
        private static Material bodyMat, glowMat;
        private static bool triedSetup, ready;
        private static readonly Matrix4x4[] matrices = new Matrix4x4[Swarm.Capacity];
        private static readonly Matrix4x4[] chunk = new Matrix4x4[Batch];
        private static readonly System.Diagnostics.Stopwatch watch = new System.Diagnostics.Stopwatch();
        public static float RenderMs;
        public static string ShaderName = "none";

        public static void Draw()
        {
            if (Swarm.HighWater == 0 || (Swarm.AliveCount == 0 && Swarm.CorpseCount == 0)) return;
            if (!triedSetup) Setup();
            if (!ready) return;

            watch.Reset();
            watch.Start();
            Vector3 origin = Datum.originPosition;
            Camera cam = Camera.main;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
            float maxDist = 6000f;
            float maxDistSq = maxDist * maxDist;
            float now = Time.time;
            int n = 0;
            Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), mx = -mn;

            for (int i = 0; i < Swarm.HighWater; i++)
            {
                CreatureState s = Swarm.State[i];
                if (s == CreatureState.Free) continue;
                Vector3 p = Swarm.Pos[i] + origin;
                if (cam != null && (p - camPos).sqrMagnitude > maxDistSq) continue;

                float yaw = Swarm.Yaw[i];
                float pitch = 0f, roll = 0f;
                float ph = Swarm.Phase[i];
                switch (s)
                {
                    case CreatureState.Moving:
                    {
                        Vector3 v = Swarm.Vel[i];
                        float spd = Mathf.Sqrt(v.x * v.x + v.z * v.z);
                        float gait = Mathf.Clamp01(spd / 6f);
                        p.y += Mathf.Abs(Mathf.Sin(ph)) * 0.12f * gait;
                        pitch = Mathf.Sin(ph * 2f) * 4f * gait;
                        roll = Mathf.Sin(ph) * 3f * gait;
                        break;
                    }
                    case CreatureState.Clinging:
                    {
                        // Lunge and claw at the target from the ground. Feet stay down: no creature climbs onto a vehicle.
                        float lunge = Mathf.Sin(ph);
                        float yr = yaw * Mathf.Deg2Rad;
                        p += new Vector3(Mathf.Sin(yr), 0f, Mathf.Cos(yr)) * (0.15f * lunge);
                        p.y += 0.04f * Mathf.Max(0f, lunge);
                        pitch = -6f * Mathf.Max(0f, lunge);
                        break;
                    }
                    case CreatureState.Corpse:
                    {
                        float age = now - Swarm.DeathTime[i];
                        roll = 85f;
                        p.y += 0.1f - Mathf.Clamp01((age - 15f) / 10f) * 0.9f;
                        break;
                    }
                }
                matrices[n++] = Matrix4x4.TRS(p, Quaternion.Euler(pitch, yaw, roll), Vector3.one);
                mn = Vector3.Min(mn, p);
                mx = Vector3.Max(mx, p);
            }

            if (n > 0)
            {
                var bounds = new Bounds((mn + mx) * 0.5f, (mx - mn) + new Vector3(6f, 6f, 6f));
                var rpBody = new RenderParams(bodyMat)
                {
                    worldBounds = bounds,
                    shadowCastingMode = ShadowCastingMode.On,
                    receiveShadows = true,
                    layer = 0,
                };
                var rpGlow = new RenderParams(glowMat)
                {
                    worldBounds = bounds,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    layer = 0,
                };
                for (int start = 0; start < n; start += Batch)
                {
                    int count = Mathf.Min(Batch, n - start);
                    System.Array.Copy(matrices, start, chunk, 0, count);
                    Graphics.RenderMeshInstanced(rpBody, body, 0, chunk, count, 0);
                    Graphics.RenderMeshInstanced(rpGlow, glow, 0, chunk, count, 0);
                }
            }
            watch.Stop();
            RenderMs = Mathf.Lerp(RenderMs, (float)watch.Elapsed.TotalMilliseconds, 0.05f);
        }

        private static void Setup()
        {
            triedSetup = true;
            Shader shader = FindShader("Universal Render Pipeline/Lit")
                         ?? FindShader("Universal Render Pipeline/Simple Lit")
                         ?? FindShader("Universal Render Pipeline/Unlit");
            if (shader == null)
            {
                SwarmPlugin.Log.LogError("No URP shader found for swarm rendering");
                BloomLog.Add("Rendering off: no URP shader found");
                return;
            }
            ShaderName = shader.name;
            bodyMat = MakeMaterial(shader, new Color(0.16f, 0.22f, 0.21f), Color.black, 0.35f);
            glowMat = MakeMaterial(shader, new Color(1f, 0.62f, 0.18f), new Color(1f, 0.55f, 0.12f) * 4f, 0.2f);
            body = CreatureMesh.BuildBody();
            glow = CreatureMesh.BuildGlow();
            ready = true;
            SwarmPlugin.Log.LogInfo($"Swarm renderer using {shader.name}");
        }

        public static Shader FindLit() => FindShader("Universal Render Pipeline/Lit") ?? FindShader("Universal Render Pipeline/Simple Lit");

        private static Shader FindShader(string name)
        {
            Shader s = Shader.Find(name);
            if (s != null) return s;
            foreach (Shader sh in Resources.FindObjectsOfTypeAll<Shader>())
                if (sh != null && sh.name == name) return sh;
            return null;
        }

        private static Material MakeMaterial(Shader shader, Color baseColor, Color emission, float smooth)
        {
            var m = new Material(shader) { enableInstancing = true, name = "BloomSwarm" };
            m.SetColor("_BaseColor", baseColor);
            m.SetColor("_Color", baseColor);
            m.SetFloat("_Smoothness", smooth);
            m.SetFloat("_Metallic", 0f);
            if (emission.maxColorComponent > 0f)
            {
                m.EnableKeyword("_EMISSION");
                m.SetColor("_EmissionColor", emission);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            return m;
        }
    }

    /// <summary>
    /// Original placeholder creature built from simple shapes: a low reptile body
    /// with a heavy head, a tail and four legs, about 2.6 m long. Glow mesh holds
    /// the eyes and a row of back spots.
    /// </summary>
    internal static class CreatureMesh
    {
        public static Mesh BuildBody()
        {
            var b = new Builder();
            b.Ellipsoid(new Vector3(0f, 0.62f, 0f), new Vector3(0.30f, 0.26f, 0.68f), 10, 7);        // torso
            b.Ellipsoid(new Vector3(0f, 0.70f, 0.72f), new Vector3(0.19f, 0.17f, 0.30f), 8, 6);      // head
            b.Ellipsoid(new Vector3(0f, 0.58f, 0.86f), new Vector3(0.15f, 0.08f, 0.26f), 8, 5);      // jaw
            b.Ellipsoid(new Vector3(0f, 0.60f, -0.78f), new Vector3(0.14f, 0.12f, 0.42f), 8, 5);     // tail root
            b.Ellipsoid(new Vector3(0f, 0.56f, -1.32f), new Vector3(0.07f, 0.06f, 0.34f), 6, 4);     // tail tip
            b.Ellipsoid(new Vector3(0f, 0.86f, -0.05f), new Vector3(0.06f, 0.10f, 0.50f), 6, 4);     // back ridge
            foreach (float side in new[] { -1f, 1f })
            {
                b.Limb(new Vector3(0.24f * side, 0.58f, 0.40f), new Vector3(0.36f * side, 0f, 0.52f), 0.07f);
                b.Limb(new Vector3(0.24f * side, 0.56f, -0.38f), new Vector3(0.38f * side, 0f, -0.50f), 0.08f);
            }
            return b.ToMesh("BloomSkitterPlaceholder");
        }

        public static Mesh BuildGlow()
        {
            var b = new Builder();
            foreach (float side in new[] { -1f, 1f })
                b.Ellipsoid(new Vector3(0.12f * side, 0.78f, 0.90f), new Vector3(0.035f, 0.035f, 0.035f), 6, 4);
            for (int k = 0; k < 4; k++)
                b.Ellipsoid(new Vector3(0f, 0.93f, 0.25f - k * 0.22f), new Vector3(0.035f, 0.03f, 0.05f), 5, 3);
            return b.ToMesh("BloomSkitterGlow");
        }

        private sealed class Builder
        {
            private readonly List<Vector3> v = new List<Vector3>();
            private readonly List<int> t = new List<int>();

            public void Ellipsoid(Vector3 c, Vector3 r, int seg, int rings)
            {
                int start = v.Count;
                for (int y = 0; y <= rings; y++)
                {
                    float a = Mathf.PI * y / rings;
                    for (int x = 0; x <= seg; x++)
                    {
                        float b = 2f * Mathf.PI * x / seg;
                        v.Add(c + new Vector3(Mathf.Sin(a) * Mathf.Cos(b) * r.x, Mathf.Cos(a) * r.y, Mathf.Sin(a) * Mathf.Sin(b) * r.z));
                    }
                }
                for (int y = 0; y < rings; y++)
                {
                    for (int x = 0; x < seg; x++)
                    {
                        int i0 = start + y * (seg + 1) + x, i1 = i0 + 1, i2 = i0 + seg + 1, i3 = i2 + 1;
                        t.Add(i0); t.Add(i1); t.Add(i2);
                        t.Add(i1); t.Add(i3); t.Add(i2);
                    }
                }
            }

            /// <summary>A tapered four-sided leg from hip to foot.</summary>
            public void Limb(Vector3 hip, Vector3 foot, float w)
            {
                Vector3 knee = Vector3.Lerp(hip, foot, 0.5f) + new Vector3(Mathf.Sign(foot.x) * 0.10f, 0.08f, 0f);
                Segment(hip, knee, w);
                Segment(knee, foot, w * 0.7f);
            }

            private void Segment(Vector3 a, Vector3 b, float w)
            {
                Vector3 dir = (b - a).normalized;
                Vector3 side = Vector3.Cross(dir, Vector3.forward);
                if (side.sqrMagnitude < 1e-4f) side = Vector3.right;
                side = side.normalized;
                Vector3 up = Vector3.Cross(side, dir).normalized;
                int s = v.Count;
                Vector3[] ring = { side + up, -side + up, -side - up, side - up };
                foreach (Vector3 o in ring) v.Add(a + o * w);
                foreach (Vector3 o in ring) v.Add(b + o * w * 0.8f);
                for (int k = 0; k < 4; k++)
                {
                    int k1 = (k + 1) % 4;
                    t.Add(s + k); t.Add(s + 4 + k); t.Add(s + k1);
                    t.Add(s + k1); t.Add(s + 4 + k); t.Add(s + 4 + k1);
                }
            }

            public Mesh ToMesh(string name)
            {
                var m = new Mesh { name = name };
                m.SetVertices(v);
                m.SetTriangles(t, 0);
                m.RecalculateNormals();
                m.RecalculateBounds();
                m.UploadMeshData(true);
                return m;
            }
        }
    }
}
