using System;
using System.Collections;
using System.IO;
using System.Threading;
using BepInEx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Records the game view as numbered JPEG frames. Game time is locked to the
    /// recording frame rate, so the result plays smoothly at that rate whatever
    /// the real frame rate was. Encoding and writing run off the main thread.
    /// </summary>
    internal static class Recorder
    {
        public static bool Recording { get; private set; }
        public static int Frames;
        public static string Folder;
        private static int pending;
        private static RenderTexture full, small;
        private static Coroutine loop;

        public static void Toggle()
        {
            if (Recording) Stop(); else Start();
        }

        public static void Start()
        {
            if (Recording) return;
            string root = Settings.RecordFolder.Value;
            if (string.IsNullOrEmpty(root)) root = Path.Combine(Paths.GameRootPath, "BloomFrames");
            Folder = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(Folder);
            Frames = 0;
            Recording = true;
            Time.captureFramerate = Mathf.Clamp(Settings.RecordFps.Value, 10, 60);
            loop = SwarmPlugin.Instance.StartCoroutine(Loop());
            UiHider.Hide(true);
            BloomLog.Add("Recording to " + Folder);
        }

        public static void Stop()
        {
            if (!Recording) return;
            Recording = false;
            Time.captureFramerate = 0;
            if (loop != null) SwarmPlugin.Instance.StopCoroutine(loop);
            loop = null;
            UiHider.Hide(false);
            string folder = Folder;
            int frames = Frames;
            // Wait for the last frames to be written, then leave a marker.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                for (int k = 0; k < 200 && Volatile.Read(ref pending) > 0; k++) Thread.Sleep(50);
                File.WriteAllText(Path.Combine(folder, "done.txt"), $"{frames} frames at {Settings.RecordFps.Value} fps\n");
            });
            BloomLog.Add($"Recording stopped: {frames} frames");
        }

        private static IEnumerator Loop()
        {
            var eof = new WaitForEndOfFrame();
            while (Recording)
            {
                yield return eof;
                if (!Recording) break;
                Capture();
            }
        }

        private static void Capture()
        {
            int sw = Screen.width, sh = Screen.height;
            int w = Mathf.Min(Settings.RecordWidth.Value, sw) & ~1;
            int h = Mathf.RoundToInt(w * (float)sh / sw) & ~1;
            if (full == null || full.width != sw || full.height != sh)
            {
                if (full != null) full.Release();
                full = new RenderTexture(sw, sh, 0, RenderTextureFormat.ARGB32);
            }
            if (small == null || small.width != w || small.height != h)
            {
                if (small != null) small.Release();
                small = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
            }
            ScreenCapture.CaptureScreenshotIntoRenderTexture(full);
            Graphics.Blit(full, small);
            int index = Frames++;
            string path = Path.Combine(Folder, $"f{index:00000}.jpg");
            Interlocked.Increment(ref pending);
            AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, req =>
            {
                if (req.hasError) { Interlocked.Decrement(ref pending); return; }
                byte[] data = req.GetData<byte>().ToArray();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        byte[] jpg = ImageConversion.EncodeArrayToJPG(data, GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h, 0, 82);
                        File.WriteAllBytes(path, jpg);
                    }
                    catch (Exception ex) { SwarmPlugin.Log.LogWarning("Frame write failed: " + ex.Message); }
                    finally { Interlocked.Decrement(ref pending); }
                });
            });
        }
    }

    /// <summary>Hides screen-space UI (HUD, menus) while filming.</summary>
    internal static class UiHider
    {
        private static readonly System.Collections.Generic.List<Canvas> hidden = new System.Collections.Generic.List<Canvas>();
        private static float next;
        private static bool active;

        public static void Hide(bool on)
        {
            active = on;
            if (!on)
            {
                foreach (Canvas c in hidden) if (c != null) c.enabled = true;
                hidden.Clear();
            }
            else Tick(true);
        }

        public static void Tick(bool force = false)
        {
            if (!active || (!force && Time.unscaledTime < next)) return;
            next = Time.unscaledTime + 0.25f;
            foreach (Canvas c in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                if (c.enabled && c.renderMode != RenderMode.WorldSpace)
                {
                    c.enabled = false;
                    hidden.Add(c);
                }
            }
        }
    }
}
