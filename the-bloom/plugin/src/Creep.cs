using System.Collections.Generic;
using UnityEngine;

namespace TheBloom.Swarm
{
    internal struct CreepCell
    {
        public float Strength;   // 0..1
        public float LastFed;    // Time.time when a creature or corpse last fed it
    }

    /// <summary>
    /// Coarse creep grid, one cell per 20 m. Corpses add strength where they fall.
    /// Freshness (1 when fed in the last few seconds, 0 after about 150 s unfed)
    /// drives the grey receding look in the creep shader. Drawing the creep is
    /// separate work that reads this grid.
    /// </summary>
    internal static class Creep
    {
        public const float CellSize = 20f;
        public const float FreshSeconds = 150f;
        public static readonly Dictionary<long, CreepCell> Cells = new Dictionary<long, CreepCell>();
        public static int CellCount => Cells.Count;

        public static long Key(int cx, int cz) => ((long)cx << 32) ^ (uint)cz;

        private static long Key(Vector3 g) =>
            Key(Mathf.FloorToInt(g.x / CellSize), Mathf.FloorToInt(g.z / CellSize));

        public static void OnCorpse(Vector3 g)
        {
            long k = Key(g);
            Cells.TryGetValue(k, out CreepCell c);
            c.Strength = Mathf.Min(1f, c.Strength + 0.05f);
            c.LastFed = Time.time;
            Cells[k] = c;
        }

        public static float Freshness(in CreepCell c) => Mathf.Clamp01(1f - (Time.time - c.LastFed) / FreshSeconds);

        public static void Clear() => Cells.Clear();
    }
}
