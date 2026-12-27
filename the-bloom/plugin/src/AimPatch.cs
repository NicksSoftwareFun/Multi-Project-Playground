using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TheBloom.Swarm
{
    /// <summary>
    /// Guns locked on a flock carrier aim at one flyer and its lead, not at the
    /// flock centre. Each aim solver keeps its flyer for a few seconds, or until
    /// it dies, and prefers flyers no other gun is already on.
    /// </summary>
    [HarmonyPatch(typeof(AimSolver), nameof(AimSolver.GetAimVector))]
    internal static class AimPatch
    {
        private static readonly AccessTools.FieldRef<AimSolver, Unit> targetRef = AccessTools.FieldRefAccess<AimSolver, Unit>("currentTarget");
        private static readonly AccessTools.FieldRef<AimSolver, Unit> ownerRef = AccessTools.FieldRefAccess<AimSolver, Unit>("attachedUnit");
        private static readonly AccessTools.FieldRef<AimSolver, Transform> muzzleRef = AccessTools.FieldRefAccess<AimSolver, Transform>("firingTransform");
        private static readonly AccessTools.FieldRef<AimSolver, WeaponInfo> infoRef = AccessTools.FieldRefAccess<AimSolver, WeaponInfo>("weaponInfo");

        private struct Pick { public int Member; public float Until; }
        private static readonly Dictionary<AimSolver, Pick> picks = new Dictionary<AimSolver, Pick>();
        private static readonly Dictionary<int, int> taken = new Dictionary<int, int>();
        public static readonly Dictionary<Unit, int> OwnerMember = new Dictionary<Unit, int>();

        public static void Clear()
        {
            picks.Clear();
            taken.Clear();
            OwnerMember.Clear();
        }

        private static void Postfix(AimSolver __instance, ref Vector3 __result, ref float targetRange)
        {
            if (Flocks.All.Count == 0 || targetRange <= 0f) return;
            Unit target = targetRef(__instance);
            if (target == null || !Flocks.ByCarrier.TryGetValue(target, out Flock f)) return;
            Transform muzzle = muzzleRef(__instance);
            WeaponInfo info = infoRef(__instance);
            if (muzzle == null || info == null || info.missile) return;

            float now = Time.time;
            picks.TryGetValue(__instance, out Pick pick);
            bool valid = pick.Until > now && pick.Member >= 0 && Flocks.Alive[pick.Member] && Flocks.FlockId[pick.Member] == f.Id;
            if (!valid)
            {
                if (pick.Member >= 0 && taken.TryGetValue(pick.Member, out int c)) { if (c <= 1) taken.Remove(pick.Member); else taken[pick.Member] = c - 1; }
                pick.Member = Choose(f);
                pick.Until = now + 3f + Random.value * 2f;
                if (pick.Member < 0) return;
                taken.TryGetValue(pick.Member, out int c2);
                taken[pick.Member] = c2 + 1;
                picks[__instance] = pick;
            }

            int m = pick.Member;
            Unit owner = ownerRef(__instance);
            if (owner != null) OwnerMember[owner] = m;

            Vector3 origin = Datum.originPosition;
            Vector3 muzzleG = muzzle.position - origin;
            Vector3 shooterVel = owner != null && owner.rb != null && owner.speed > 1f ? owner.rb.linearVelocity : Vector3.zero;
            float v0 = Mathf.Max(50f, info.muzzleVelocity);
            float drag = Mathf.Max(0f, info.dragCoef);
            Vector3 aimPoint = Flocks.Pos[m];
            float t = 0f;
            for (int it = 0; it < 3; it++)
            {
                float x = Vector3.Distance(aimPoint, muzzleG);
                // Bullet drag in the game: dv/dt = -(dragCoef / muzzleVelocity) v^2.
                t = drag > 1e-4f ? (Mathf.Exp(drag * x / v0) - 1f) / drag : x / v0;
                aimPoint = Flocks.Pos[m] + (Flocks.Vel[m] - shooterVel) * t;
            }
            aimPoint += Vector3.up * (0.5f * 9.81f * info.gravMult * t * t);
            __result = aimPoint - muzzleG;
            targetRange = Vector3.Distance(Flocks.Pos[m], muzzleG);
        }

        private static int Choose(Flock f)
        {
            int best = -1, bestTaken = int.MaxValue;
            int start = Random.Range(0, Mathf.Max(1, f.Members.Count));
            for (int k = 0; k < f.Members.Count; k++)
            {
                int i = f.Members[(start + k) % f.Members.Count];
                if (!Flocks.Alive[i]) continue;
                taken.TryGetValue(i, out int c);
                if (c < bestTaken) { bestTaken = c; best = i; if (c == 0) break; }
            }
            return best;
        }
    }

    /// <summary>
    /// The carrier moves without physics velocity, so radar would treat it as
    /// ground clutter. Give it a plain return instead.
    /// </summary>
    [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.GetRadarReturn))]
    internal static class CarrierRadarPatch
    {
        private static void Postfix(Aircraft __instance, RadarParams radarParams, float dist, ref float __result)
        {
            if (Flocks.All.Count == 0 || !Flocks.ByCarrier.ContainsKey(__instance)) return;
            if (dist > radarParams.maxRange) return;
            __result = Mathf.Max(__result, radarParams.minSignal * 3f);
        }
    }
}
