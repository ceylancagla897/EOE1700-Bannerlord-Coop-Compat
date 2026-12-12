// v1.13.58 (Coodsz review, items 7 and 8)
//  7. Co-op skips modules whose id starts with "DedicatedServer.", so it never checks that both players run the same
//     version of this module or the same ayarlar.txt. CannonSync sends our version + a hash of the gameplay settings
//     (EoeModHello) and warns on screen when the other player differs. The cannon drag also travels with each shot.
//  8. Per-mission static state (keyed by mission objects or missile indices) is cleared when a new mission starts,
//     so old missions are not kept in memory and stale missile indices cannot match new missiles.
using System;
using System.Collections.Generic;
using System.Text;

namespace DedicatedServer.EOE1700CoopClient
{
    public partial class SubModule
    {
        public const string ModVersion = "v1.13.60";

        /// <summary>Hash of the gameplay keys of ayarlar.txt (top_*, havan_*, osmanli_*; sounds/visuals left out).</summary>
        public static string SettingsHash { get; private set; } = "none";

        /// <summary>Cannon ball drag from ayarlar.txt (top_gulle_surtunme), sent with every cannon shot.</summary>
        public static float CannonBallDrag { get { return _ballDrag; } }

        [ThreadStatic] private static float _spawnDrag;

        /// <summary>CannonSync mirror shot: use the owner's drag (0 = our own setting).</summary>
        public static void BeginCannonSpawn(float ownerDrag)
        {
            _lowDragShot = true;
            _spawnDrag = ownerDrag > 0f && ownerDrag < 0.05f ? ownerDrag : 0f;
        }

        private static string ComputeSettingsHash(string[] lines)
        {
            var parts = new List<string>();
            foreach (string raw in lines)
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                int eq = l.IndexOf('=');
                if (eq <= 0) continue;
                string key = l.Substring(0, eq).Trim().ToLowerInvariant();
                string val = l.Substring(eq + 1).Trim().Replace(',', '.');
                int hash = val.IndexOf('#'); if (hash >= 0) val = val.Substring(0, hash).Trim();
                if (!(key.StartsWith("top_") || key.StartsWith("havan_") || key.StartsWith("osmanli_"))) continue;
                if (key.Contains("_sesi") || key.Contains("gorsel") || key.Contains("duman") || key.Contains("parca")) continue;   // sounds / looks only
                parts.Add(key + "=" + val);
            }
            parts.Sort(StringComparer.Ordinal);
            uint h = 2166136261;                      // FNV-1a 32
            foreach (byte b in Encoding.UTF8.GetBytes(string.Join("\n", parts)))
            {
                h ^= b;
                h *= 16777619;
            }
            return h.ToString("X8") + "/" + parts.Count;
        }

        private static void ClearPerMissionState()
        {
            int n = _canisterShots.Count + _holdSince.Count + _havanStates.Count + _havanShots.Count + _muzzleCache.Count + _firedBalls.Count + _lastAim.Count;
            _canisterShots.Clear(); _holdSince.Clear();
            _havanStates.Clear(); _havanShots.Clear(); _havanFiringWeapon = null;
            _havanShotStart.Clear(); _havanShotAim.Clear();
            _explodedMissiles.Clear(); _twoD.Clear(); _firedBalls.Clear();
            _lastAim.Clear(); _ballAim.Clear(); _ballStart.Clear();
            _muzzleCache.Clear(); _muzzleCacheAim.Clear(); _muzzleHoldSince.Clear();
            _arcCache.Clear();
            if (n > 0) Log("cleared " + n + " leftover entries of the previous mission");
        }
    }
}
