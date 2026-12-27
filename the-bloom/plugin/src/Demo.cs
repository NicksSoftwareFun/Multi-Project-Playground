using System;
using System.Linq;
using UnityEngine;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Flock demo. Shift+F8 spawns a flock near the nearest air defence target.
    /// Starting the game with -bloomflockdemo runs it unattended: once a mission
    /// is running it spawns a flock, records with a scripted camera, and stops.
    /// </summary>
    internal static class Demo
    {
        private static bool auto;
        private static float duration = 50f;
        private static int stage;           // 0 waiting, 1 filming, 2 done
        private static float stageStart;
        private static Unit sentry;
        private static GlobalPosition eye, look;
        private static Vector3 lookVel;
        private static bool camOn;
        private static string shotName = "";
        private static float shotStart;

        static Demo()
        {
            string[] args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-bloomflockdemo");
            if (i >= 0)
            {
                auto = true;
                if (i + 1 < args.Length && float.TryParse(args[i + 1], out float d)) duration = Mathf.Clamp(d, 10f, 300f);
            }
        }

        public static Unit FindSentry()
        {
            Unit best = null;
            foreach (TargetEntry e in Targets.Entries)
            {
                if (!e.Active || e.Unit == null || e.Unit.definition == null) continue;
                string key = e.Unit.definition.jsonKey ?? "";
                if (key.IndexOf("SPAAG", StringComparison.OrdinalIgnoreCase) >= 0) return e.Unit;
                if (best == null && e.Kind == TargetKind.Vehicle) best = e.Unit;
            }
            if (best != null) return best;
            // Fall back to any air defence vehicle of any faction.
            return UnitRegistry.allUnits.FirstOrDefault(u => u != null && !u.disabled && u.definition != null && (u.definition.jsonKey ?? "").Contains("SPAAG"));
        }

        public static void SpawnFlockNearTarget()
        {
            Unit s = FindSentry();
            Vector3 c;
            if (s != null)
            {
                Vector3 g = s.transform.position - Datum.originPosition;
                float a = UnityEngine.Random.Range(0f, 360f) * Mathf.Deg2Rad;
                c = g + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 1800f;
                c.y = g.y + Settings.FlockAltitude.Value;
            }
            else if (!Director.TryGetAimPoint(out c)) { BloomLog.Add("No target and no ground under the camera for a flock"); return; }
            else c.y += Settings.FlockAltitude.Value;
            Flocks.Spawn(c, Mathf.Clamp(Settings.FlockSize.Value, 4, 200));
        }

        public static void Tick()
        {
            UiHider.Tick();
            if (!auto || stage == 2) return;
            if (!MissionManager.IsRunning || Datum.origin == null) return;
            if (stage == 0)
            {
                if (Time.timeSinceLevelLoad < 12f) return;
                // Only in missions made for the demo, not the quick-start game.
                string mission = MissionManager.CurrentMission?.Name ?? "";
                if (mission.IndexOf("Flock", StringComparison.OrdinalIgnoreCase) < 0 && !UnitRegistry.TryGetUnit("BDF AeroSentry", out Unit _)) return;
                sentry = FindSentry();
                if (sentry == null) return;
                // The Bloom attack the AeroSentry's side, so the flock belongs to the other side.
                Targets.ForcedHQ = sentry.NetworkHQ;
                Targets.Refresh();
                SpawnFlockNearTarget();
                nextDiag = 0f;
                stage = 1;
                stageStart = Time.time;
                camOn = true;
                Recorder.Start();
                SwarmPlugin.Log.LogInfo($"DEMO filming {duration:0} s around {sentry.definition.unitName}");
                return;
            }
            if (Time.time >= nextDiag) { nextDiag = Time.time + 3f; Diag(); }
            if (Time.time - stageStart > duration || (Flocks.All.Count == 0 && Time.time - stageStart > 8f))
            {
                Recorder.Stop();
                camOn = false;
                stage = 2;
                SwarmPlugin.Log.LogInfo($"DEMO DONE {Recorder.Frames} frames in {Recorder.Folder}, Skates splatted {Flocks.Killed}");
            }
        }

        /// <summary>Scripted camera: alternates shots of the flock and of the gun.</summary>
        public static void LateTick()
        {
            if (!camOn) return;
            CameraStateManager csm = SceneSingleton<CameraStateManager>.i;
            if (csm == null || csm.mainCamera == null) return;
            if (Flocks.All.Count == 0 || sentry == null) return;
            Flock f = Flocks.All[0];
            Vector3 origin = Datum.originPosition;
            Vector3 flock = f.Center + origin;
            Vector3 gun = sentry.transform.position;
            float t = Time.time - stageStart;
            Vector3 toFlock = flock - gun; toFlock.y = 0f;
            Vector3 dir = toFlock.sqrMagnitude > 1f ? toFlock.normalized : Vector3.forward;
            Vector3 side = Vector3.Cross(Vector3.up, dir);
            Vector3 fwd = f.AnchorVel.sqrMagnitude > 1f ? f.AnchorVel.normalized : dir;
            Vector3 fside = Vector3.Cross(Vector3.up, fwd);

            int shot = (int)(t / 9f) % 4;
            Vector3 e, target;
            float fov;
            switch (shot)
            {
                case 0: // behind the gun, looking up at the flock
                    e = gun - dir * 30f + side * 9f + Vector3.up * 6f;
                    target = Vector3.Lerp(gun, flock, 0.35f);
                    fov = 45f;
                    SetName("gun");
                    break;
                case 1: // alongside the flock
                    e = flock + fside * (f.Radius + 70f) - fwd * 40f + Vector3.up * 12f;
                    target = flock;
                    fov = 50f;
                    SetName("flock side");
                    break;
                case 2: // chase from behind and above the flock, gun in the distance
                    e = flock - fwd * (f.Radius + 90f) + Vector3.up * 35f;
                    target = Vector3.Lerp(flock, gun, 0.25f);
                    fov = 55f;
                    SetName("flock chase");
                    break;
                default: // wide, from beside the gun
                    e = gun + side * 140f - dir * 90f + Vector3.up * 60f;
                    target = Vector3.Lerp(gun, flock, 0.6f);
                    fov = 50f;
                    SetName("wide");
                    break;
            }
            if (Physics.Raycast(e + Vector3.up * 200f, Vector3.down, out RaycastHit h, 600f, 1 << PhysicsLayers.Statics) && e.y < h.point.y + 2f) e.y = h.point.y + 2f;
            // Smooth the aim point, hold positions as global so origin shifts do not move them.
            Vector3 prevLook = look.ToLocalPosition();
            bool fresh = Time.time - shotStart < 0.05f;
            Vector3 aim = fresh ? target : Vector3.SmoothDamp(prevLook, target, ref lookVel, 0.25f, 9999f, Time.deltaTime);
            if (fresh) lookVel = Vector3.zero;
            look = aim.ToGlobalPosition();
            eye = e.ToGlobalPosition();
            csm.mainCamera.transform.SetPositionAndRotation(eye.ToLocalPosition(), Quaternion.LookRotation(aim - eye.ToLocalPosition()));
            csm.mainCamera.fieldOfView = fov;
        }

        private static float nextDiag;
        private static readonly System.Reflection.FieldInfo TurretTarget = typeof(Turret).GetField("target", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        /// <summary>One log line on what the gun and its side know about the flock.</summary>
        private static void Diag()
        {
            try
            {
                if (sentry == null || Flocks.All.Count == 0) return;
                Flock f = Flocks.All[0];
                Vector3 g = sentry.transform.position - Datum.originPosition;
                Vector3 d = f.Center - g;
                string msg = $"DEMO diag t={Time.time - stageStart:0} range={d.magnitude:0} m alt={d.y:0} m alive={f.Members.Count} target={Flocks.Name(Targets.TargetHQ)} sentryHQ={Flocks.Name(sentry.NetworkHQ)}";
                Aircraft c = f.Carrier;
                if (c != null)
                {
                    bool tracked = false, known = false;
                    if (sentry.NetworkHQ != null)
                    {
                        tracked = sentry.NetworkHQ.IsTargetBeingTracked(c);
                        known = sentry.NetworkHQ.TryGetKnownPosition(c, out GlobalPosition _);
                    }
                    msg += $" carrierHQ={Flocks.Name(c.NetworkHQ)} disabled={c.disabled} speed={c.speed:0} radarAlt={c.radarAlt:0} tracked={tracked} known={known}";
                }
                else msg += " carrier=none";
                foreach (Turret t in sentry.GetComponentsInChildren<Turret>(true))
                {
                    Unit tu = TurretTarget != null ? TurretTarget.GetValue(t) as Unit : null;
                    msg += $" turret[{t.name}]={(tu != null ? tu.unitName : "-")}";
                }
                SwarmPlugin.Log.LogInfo(msg);
            }
            catch (Exception ex) { SwarmPlugin.Log.LogWarning("DEMO diag failed: " + ex.Message); }
        }

        private static void SetName(string n)
        {
            if (n == shotName) return;
            shotName = n;
            shotStart = Time.time;
            SwarmPlugin.Log.LogInfo($"DEMO shot {n} at {Time.time - stageStart:0.0} s");
        }
    }
}
