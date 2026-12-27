using System.IO;
using System.IO.Compression;
using UnityEngine;
using UnityEngine.Rendering;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Draws flock members with the Skate model. The Fly clip is baked into one
    /// mesh per frame (shipped inside the DLL), and each flyer is drawn with the
    /// frame that matches its wing beat.
    /// </summary>
    internal static class FlockRenderer
    {
        private const int Batch = 1023;
        private static Mesh[] frames;
        private static Mesh chunk;
        private static Material skin, glowMat, chunkMat;
        private static bool tried, ready;
        private static readonly Matrix4x4[][] buckets = new Matrix4x4[32][];
        private static readonly int[] bucketCount = new int[32];
        private static readonly Matrix4x4[] tmp = new Matrix4x4[Batch];
        private static readonly Matrix4x4[] debris = new Matrix4x4[Flocks.DebrisCap];
        private static readonly Matrix4x4[] debrisGlow = new Matrix4x4[Flocks.DebrisCap];

        public static void Draw()
        {
            if (Flocks.AliveCount == 0 && Flocks.DebrisCount == 0) return;
            if (!tried) Setup();
            if (!ready) return;
            Vector3 origin = Datum.originPosition;
            int nf = frames.Length;
            for (int b = 0; b < nf; b++) bucketCount[b] = 0;
            Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), mx = -mn;

            for (int i = 0; i < Flocks.HighWater; i++)
            {
                if (!Flocks.Alive[i]) continue;
                Vector3 v = Flocks.Vel[i];
                Vector3 p = Flocks.Pos[i] + origin;
                float yaw = Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;
                float pitch = -Mathf.Atan2(v.y, Mathf.Sqrt(v.x * v.x + v.z * v.z)) * Mathf.Rad2Deg;
                var m = Matrix4x4.TRS(p, Quaternion.Euler(pitch, yaw, Flocks.Bank[i]), Vector3.one);
                int f = ((int)Flocks.Phase[i]) % nf;
                if (f < 0) f += nf;
                buckets[f][bucketCount[f]++] = m;
                mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p);
            }

            int nd = 0, ng = 0;
            for (int d = 0; d < Flocks.DebrisCount; d++)
            {
                Vector3 p = Flocks.DPos[d] + origin;
                float s = Flocks.DSize[d] * Mathf.Clamp01(Flocks.DLife[d] / 0.6f);
                var m = Matrix4x4.TRS(p, Quaternion.Euler(Flocks.DRot[d]), new Vector3(s, s * 0.6f, s * 1.3f));
                if (Flocks.DGlow[d]) debrisGlow[ng++] = m; else debris[nd++] = m;
                mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p);
            }

            var bounds = new Bounds((mn + mx) * 0.5f, (mx - mn) + new Vector3(10f, 10f, 10f));
            var rp = new RenderParams(skin) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.On, receiveShadows = true };
            for (int f = 0; f < nf; f++)
            {
                int c = bucketCount[f];
                for (int s = 0; s < c; s += Batch)
                {
                    int n = Mathf.Min(Batch, c - s);
                    System.Array.Copy(buckets[f], s, tmp, 0, n);
                    Graphics.RenderMeshInstanced(rp, frames[f], 0, tmp, n, 0);
                }
            }
            var rpc = new RenderParams(chunkMat) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off };
            var rpg = new RenderParams(glowMat) { worldBounds = bounds, shadowCastingMode = ShadowCastingMode.Off };
            for (int s = 0; s < nd; s += Batch) { int n = Mathf.Min(Batch, nd - s); System.Array.Copy(debris, s, tmp, 0, n); Graphics.RenderMeshInstanced(rpc, chunk, 0, tmp, n, 0); }
            for (int s = 0; s < ng; s += Batch) { int n = Mathf.Min(Batch, ng - s); System.Array.Copy(debrisGlow, s, tmp, 0, n); Graphics.RenderMeshInstanced(rpg, chunk, 0, tmp, n, 0); }
        }

        private static byte[] Resource(string name)
        {
            using (Stream s = typeof(FlockRenderer).Assembly.GetManifestResourceStream(name))
            {
                if (s == null) return null;
                var ms = new MemoryStream();
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static void Setup()
        {
            tried = true;
            try
            {
                Shader shader = SwarmRenderer.FindLit();
                if (shader == null) { BloomLog.Add("Flock rendering off: no URP shader"); return; }
                frames = LoadFrames();
                if (frames == null) { BloomLog.Add("Flock rendering off: Skate mesh missing"); return; }
                for (int b = 0; b < frames.Length; b++) buckets[b] = new Matrix4x4[Flocks.Capacity];

                Texture2D albedo = LoadTex("Skate_albedo.png", false);
                Texture2D glow = LoadTex("Skate_glow.png", false);
                skin = new Material(shader) { enableInstancing = true, name = "BloomSkate" };
                skin.SetColor("_BaseColor", Color.white);
                if (albedo != null) { skin.SetTexture("_BaseMap", albedo); skin.SetTexture("_MainTex", albedo); }
                skin.SetFloat("_Smoothness", 0.35f);
                skin.SetFloat("_Metallic", 0f);
                skin.SetFloat("_Cull", 0f);
                if (glow != null)
                {
                    skin.EnableKeyword("_EMISSION");
                    skin.SetTexture("_EmissionMap", glow);
                    skin.SetColor("_EmissionColor", new Color(1f, 0.6f, 0.2f) * 2.5f);
                    skin.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                }
                chunkMat = new Material(shader) { enableInstancing = true, name = "BloomChunk" };
                chunkMat.SetColor("_BaseColor", new Color(0.2f, 0.12f, 0.12f));
                chunkMat.SetFloat("_Smoothness", 0.6f);
                chunkMat.SetFloat("_Cull", 0f);
                glowMat = new Material(shader) { enableInstancing = true, name = "BloomChunkGlow" };
                glowMat.SetColor("_BaseColor", new Color(1f, 0.6f, 0.2f));
                glowMat.EnableKeyword("_EMISSION");
                glowMat.SetColor("_EmissionColor", new Color(1f, 0.5f, 0.1f) * 5f);
                chunk = BuildChunk();
                ready = true;
                SwarmPlugin.Log.LogInfo($"Flock renderer ready: {frames.Length} Skate frames, {frames[0].vertexCount} verts");
            }
            catch (System.Exception ex)
            {
                SwarmPlugin.Log.LogError("Flock renderer setup failed: " + ex);
            }
        }

        private static Texture2D LoadTex(string name, bool linear)
        {
            byte[] png = Resource(name);
            if (png == null) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = name };
            // Called through reflection: the span overload of LoadImage is not visible to the net472 compiler.
            var load = typeof(ImageConversion).GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) });
            if (load == null || !(bool)load.Invoke(null, new object[] { t, png, true })) return null;
            return t;
        }

        private static Mesh[] LoadFrames()
        {
            byte[] gz = Resource("skate_fly.bin.gz");
            if (gz == null) return null;
            byte[] raw;
            using (var src = new GZipStream(new MemoryStream(gz), CompressionMode.Decompress))
            using (var dst = new MemoryStream()) { src.CopyTo(dst); raw = dst.ToArray(); }
            var r = new BinaryReader(new MemoryStream(raw));
            if (new string(r.ReadChars(4)) != "BSKT") return null;
            int v = r.ReadInt32(), t = r.ReadInt32(), nf = r.ReadInt32();
            var uv = new Vector2[v];
            for (int i = 0; i < v; i++) uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            var tris = new int[t * 3];
            for (int i = 0; i < t * 3; i++) tris[i] = r.ReadUInt16();
            var meshes = new Mesh[nf];
            for (int f = 0; f < nf; f++)
            {
                var pos = new Vector3[v];
                var nor = new Vector3[v];
                for (int i = 0; i < v; i++) pos[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                for (int i = 0; i < v; i++) nor[i] = new Vector3(r.ReadSByte(), r.ReadSByte(), r.ReadSByte()) / 127f;
                var m = new Mesh { name = "BloomSkate_" + f };
                m.vertices = pos;
                m.normals = nor;
                m.uv = uv;
                m.triangles = tris;
                m.RecalculateBounds();
                m.RecalculateTangents();
                m.UploadMeshData(true);
                meshes[f] = m;
            }
            return meshes;
        }

        /// <summary>A small rough lump for splat debris.</summary>
        private static Mesh BuildChunk()
        {
            var v = new[]
            {
                new Vector3(0f, 0.5f, 0f), new Vector3(0.45f, 0f, 0.2f), new Vector3(-0.35f, 0.05f, 0.4f),
                new Vector3(-0.3f, -0.1f, -0.45f), new Vector3(0.3f, 0f, -0.35f), new Vector3(0f, -0.45f, 0.05f),
            };
            var t = new[] { 0, 1, 2, 0, 2, 3, 0, 3, 4, 0, 4, 1, 5, 2, 1, 5, 3, 2, 5, 4, 3, 5, 1, 4 };
            var m = new Mesh { name = "BloomChunk" };
            m.vertices = v;
            m.triangles = t;
            m.RecalculateNormals();
            m.RecalculateBounds();
            return m;
        }
    }
}
