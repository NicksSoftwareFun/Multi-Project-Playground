using HarmonyLib;
using NuclearOption.Jobs;
using NuclearOption.Networking;
using UnityEngine;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Bullets: before the game traces a bullet step, test the same segment against
    /// the swarm. A hit damages that creature and ends the bullet there. Creatures
    /// have no colliders, so vehicle ground rays and frag traces never see them.
    /// </summary>
    [HarmonyPatch(typeof(BulletSim.Bullet), nameof(BulletSim.Bullet.TrajectoryTrace))]
    internal static class BulletPatch
    {
        private static readonly int occluders =
            ~((1 << PhysicsLayers.ExclusionZones) | (1 << PhysicsLayers.IgnoreCollisions) | (1 << PhysicsLayers.MusicArea));

        private static bool Prefix(BulletSim.Bullet __instance, WeaponInfo info, Unit owner,
            ParticleEffectManager.PrefabEffect[] impactEffects, bool visualOnly, float deltaTime, ref GlobalPosition targetPos)
        {
            if (info == null) return true;
            bool flyers = Flocks.AliveCount > 0;
            if (!Swarm.HasBounds && !flyers) return true;
            Vector3 start = __instance.position.AsVector3();
            Vector3 seg = __instance.velocity * (1.5f * deltaTime);

            // Proximity fuses on rounds fired at a flock work off the nearest flyer.
            if (flyers && __instance.target != null && Flocks.ByCarrier.TryGetValue(__instance.target, out Flock fl))
            {
                int near = Flocks.NearestMember(fl, start);
                if (near >= 0) targetPos = new GlobalPosition(Flocks.Pos[near]);
            }

            float t = 1f, tf = 1f;
            int fly = flyers ? Flocks.RaycastSegment(start, seg, out tf) : -1;
            int idx = Swarm.HasBounds ? Swarm.RaycastSegment(start, seg, out t) : -1;
            if (fly >= 0 && (idx < 0 || tf < t)) { idx = -1; t = tf; }
            else fly = -1;
            if (idx < 0 && fly < 0) return true;

            Vector3 origin = Datum.originPosition;
            Vector3 hitG = start + seg * t;
            Vector3 localStart = start + origin;
            Vector3 localHit = hitG + origin;
            // Something solid in front of the creature: let the game handle the bullet.
            if (Physics.Linecast(localStart, localHit, occluders, QueryTriggerInteraction.Ignore)) return true;

            int fx = fly >= 0 ? (int)ImpactType.ArmorHits : (int)ImpactType.GroundHits;
            if (impactEffects != null && impactEffects.Length > fx && __instance.velocity.sqrMagnitude > 1f)
                impactEffects[fx]?.Play(localHit, Quaternion.LookRotation(-__instance.velocity.normalized, Vector3.up));

            if (!visualOnly)
            {
                float mv = Mathf.Max(info.muzzleVelocity, 1f);
                float pierce = info.pierceDamage * __instance.velocity.sqrMagnitude / (mv * mv);
                float dmg = pierce / Mathf.Max(0.01f, Settings.PierceTolerance.Value)
                          + info.blastDamage / Mathf.Max(0.01f, Settings.BlastTolerance.Value);
                if (fly >= 0) Flocks.Damage(fly, dmg, __instance.velocity);
                else if (Swarm.Damage(idx, dmg)) Swarm.KilledByBullets++;
                // High explosive shells splash the creatures around the one they hit.
                if (info.blastDamage >= 0.3f) SwarmBlast.Apply(info.blastDamage, hitG, false);
            }

            __instance.position = new GlobalPosition(hitG);
            __instance.impacted = true;
            __instance.active = false;
            return false;
        }
    }

    /// <summary>Every bomb, missile and shell blast also hits creatures by their own distance.</summary>
    [HarmonyPatch(typeof(DamageEffects), nameof(DamageEffects.BlastFrag))]
    internal static class BlastPatch
    {
        private static void Postfix(float blastYield, Vector3 blastPosition)
        {
            if (!Swarm.HasBounds && Flocks.AliveCount == 0) return;
            if (NetworkManagerNuclearOption.i == null || !NetworkManagerNuclearOption.i.Server.Active) return;
            SwarmBlast.Apply(blastYield, blastPosition - Datum.originPosition, true);
        }
    }

    /// <summary>Clinging creatures drag vehicles down to a fraction of their speed.</summary>
    [HarmonyPatch(typeof(GroundVehicle), nameof(GroundVehicle.UpdateJobFields))]
    internal static class SlowPatch
    {
        private static readonly AccessTools.FieldRef<GroundVehicle, PtrAllocation<GroundVehicleFields>> jobFields =
            AccessTools.FieldRefAccess<GroundVehicle, PtrAllocation<GroundVehicleFields>>("JobFields");

        private static void Postfix(GroundVehicle __instance)
        {
            if (Targets.SlowFactor.Count == 0) return;
            if (!Targets.SlowFactor.TryGetValue(__instance, out float f)) return;
            ref PtrAllocation<GroundVehicleFields> fields = ref jobFields(__instance);
            if (!fields.IsCreated) return;
            fields.Ref().speedLimit *= f;
        }
    }

    internal static class SwarmBlast
    {
        private const int MaxOcclusionRays = 48;
        public static int LastKills;
        public static float LastYield;

        /// <summary>
        /// Same falloff as the game's frag trace: overpressure 25000 / (d / p)^3 with
        /// p = yield^(1/3), out to 20p. Hills between the blast and a creature block it.
        /// </summary>
        public static void Apply(float yield, Vector3 center, bool log)
        {
            if (yield <= 0f) return;
            int flyKills = Flocks.ApplyBlast(yield, center);
            if (!Swarm.HasBounds) return;
            float p = Mathf.Pow(yield, 0.3333f);
            float range = 20f * p;
            float tol = Mathf.Max(0.01f, Settings.BlastTolerance.Value);
            Vector3 origin = Datum.originPosition;
            Vector3 localCenter = center + origin + Vector3.up * 0.5f;
            int rays = 0, kills = 0;

            bool useHash = SpatialHash.CellsFor(range) <= 4000;
            int n = useHash ? SpatialHash.Query(center, range) : Swarm.HighWater;
            int[] buf = SpatialHash.QueryBuffer;
            for (int q = 0; q < n; q++)
            {
                int i = useHash ? buf[q] : q;
                if (!Swarm.IsAlive(i)) continue;
                Vector3 c = Swarm.Pos[i];
                c.y += Swarm.BodyHeight;
                float d = Vector3.Distance(c, center);
                if (d > range) continue;
                float scaled = Mathf.Max(d / p, 1f);
                float over = 25000f / (scaled * scaled * scaled);
                float dmg = over / tol;
                if (dmg < 1f) continue;
                if (d > 4f && rays < MaxOcclusionRays)
                {
                    rays++;
                    if (Physics.Linecast(localCenter, c + origin, 1 << PhysicsLayers.Statics, QueryTriggerInteraction.Ignore)) continue;
                }
                if (Swarm.Damage(i, dmg)) { kills++; Swarm.KilledByBlast++; }
            }
            if (log && kills > 0)
            {
                LastKills = kills;
                LastYield = yield;
                BloomLog.Add($"Blast {yield:0.##} killed {kills}");
            }
        }
    }
}
