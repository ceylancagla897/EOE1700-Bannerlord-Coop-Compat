// v1.13.28: visual canister (kartec) balls.
// A canister shot of a field cannon (decided in SubModule.SetupPrefix: enemies inside the canister cone) does its
// damage with the cone rule in SubModule.Canister, exactly as in v1.13.24-27. This class only draws it: the round
// ball of that shot is removed one tick after it was created, and top_kartec_parca small copies of the same ball
// mesh (projectile_grapeshot_piece_a_fire, Europe1700 items.xml) fly out in the cone with gravity, bounce once
// and stop; every top_kartec_duman_her-th ball carries the round ball's own trail particle
// (psys_game_burning_jar_trail, the ball's trail_particle_name). The balls are plain entities without physics,
// so they can never hit or hurt anyone.
using System;
using System.Collections.Generic;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using MBDebug = TaleWorlds.Library.Debug;

namespace DedicatedServer.EOE1700CoopClient
{
    internal sealed class CanisterFxLogic : MissionLogic
    {
        internal static CanisterFxLogic Current;
        private static void Log(string m) { MBDebug.Print("[EOE1700CoopClient] " + m); }

        private sealed class Pellet
        {
            public GameEntity E;
            public Vec3 P, V;
            public float Age, StopAge;
            public int Bounces;
            public bool Stopped;
        }

        private readonly List<Pellet> _pellets = new List<Pellet>();
        private readonly List<int> _removeMissiles = new List<int>();
        private bool _meshMissing;
        private int _logs, _removeLogs;
        private const int MaxLive = 400;

        public override void OnBehaviorInitialize()
        {
            base.OnBehaviorInitialize();
            Current = this;
        }

        public override void OnRemoveBehavior()
        {
            foreach (Pellet p in _pellets) RemoveEntity(p);
            _pellets.Clear();
            if (ReferenceEquals(Current, this)) Current = null;
            base.OnRemoveBehavior();
        }

        internal void QueueRemoveMissile(int index) { _removeMissiles.Add(index); }

        internal void Spawn(Vec3 pos, Vec3 dir, float speed, int count, float coneDeg, float scale, int smokeEvery)
        {
            if (_meshMissing || count <= 0 || Mission?.Scene == null) return;
            Scene scene = Mission.Scene;
            if (dir.LengthSquared < 1e-6f) return;
            dir.Normalize();
            Mat3 basis = new Mat3 { f = dir, u = Vec3.Up };
            basis.Orthonormalize();
            float cone = MBMath.ToRadians(coneDeg);
            int made = 0, trails = 0;
            for (int i = 0; i < count && _pellets.Count < MaxLive; i++)
            {
                MetaMesh mm = MetaMesh.GetCopy(SubModule.PelletMesh, false, true);
                if (mm == null)
                {
                    _meshMissing = true;
                    Log("canister visual: mesh " + SubModule.PelletMesh + " not found - visual balls off");
                    return;
                }
                Mat3 sc = Mat3.Identity; sc.s *= scale; sc.f *= scale; sc.u *= scale;
                mm.Frame = new MatrixFrame(sc, Vec3.Zero);
                GameEntity e = GameEntity.CreateEmpty(scene, false, false, false);
                e.AddMultiMesh(mm);
                if (smokeEvery > 0 && i % smokeEvery == 0)
                {
                    try
                    {
                        MatrixFrame local = MatrixFrame.Identity;
                        ParticleSystem.CreateParticleSystemAttachedToEntity(SubModule.PelletTrail, e, ref local);
                        trails++;
                    }
                    catch { }
                }
                // direction inside the cone (uniform over the cone's disc), speed 80-100 % of the ball's
                float th = (float)Math.Sqrt(MBRandom.RandomFloat) * cone, ph = MBRandom.RandomFloat * (float)(Math.PI * 2.0);
                Vec3 v = basis.f * (float)Math.Cos(th) + (basis.s * (float)Math.Cos(ph) + basis.u * (float)Math.Sin(ph)) * (float)Math.Sin(th);
                v *= speed * (0.8f + 0.2f * MBRandom.RandomFloat);
                // start spread over the first 0.5 m so they do not all sit in one point
                Vec3 p0 = pos + basis.f * (0.5f * MBRandom.RandomFloat);
                var pel = new Pellet { E = e, P = p0, V = v };
                MatrixFrame fr = new MatrixFrame(Mat3.Identity, p0);
                e.SetGlobalFrame(in fr);
                _pellets.Add(pel);
                made++;
            }
            if (_logs++ < 10) Log("canister visual: " + made + " balls, " + trails + " with smoke trail, cone " + coneDeg.ToString("0.#") + " deg, speed " + speed.ToString("F0"));
        }

        public override void OnMissionTick(float dt)
        {
            if (_removeMissiles.Count > 0)
            {
                foreach (int idx in _removeMissiles)
                {
                    try
                    {
                        bool alive = false;
                        foreach (Mission.Missile ms in Mission.MissilesList) if (ms != null && ms.Index == idx) { alive = true; break; }
                        if (!alive) continue;
                        Mission.RemoveMissileAsClient(idx);
                        if (_removeLogs++ < 5) Log("canister visual: round ball #" + idx + " removed (replaced by the canister balls)");
                    }
                    catch (Exception e) { if (_removeLogs++ < 5) Log("canister visual: ball remove error " + e.Message); }
                }
                _removeMissiles.Clear();
            }
            if (_pellets.Count == 0 || dt <= 0f) return;
            Scene scene = Mission.Scene;
            for (int i = _pellets.Count - 1; i >= 0; i--)
            {
                Pellet p = _pellets[i];
                p.Age += dt;
                if (p.Stopped)
                {
                    if (p.Age - p.StopAge > 0.8f) { RemoveEntity(p); _pellets.RemoveAt(i); }
                    continue;
                }
                if (p.Age > 3f) { RemoveEntity(p); _pellets.RemoveAt(i); continue; }
                p.V = new Vec3(p.V.x, p.V.y, p.V.z - 9.806f * dt);
                p.P += p.V * dt;
                float g;
                try { g = scene.GetGroundHeightAtPosition(p.P + new Vec3(0f, 0f, 0.5f)); } catch { g = float.MinValue; }
                if (p.P.z <= g)
                {
                    if (p.Bounces < 1 && p.V.AsVec2.Length > 25f)
                    {
                        p.Bounces++;
                        p.P = new Vec3(p.P.x, p.P.y, g + 0.05f);
                        p.V = new Vec3(p.V.x * 0.55f, p.V.y * 0.55f, Math.Abs(p.V.z) * 0.25f);
                    }
                    else
                    {
                        p.P = new Vec3(p.P.x, p.P.y, g + 0.05f);
                        p.Stopped = true; p.StopAge = p.Age;
                    }
                }
                try { MatrixFrame fr = new MatrixFrame(Mat3.Identity, p.P); p.E.SetGlobalFrame(in fr, false); } catch { }
            }
        }

        private static void RemoveEntity(Pellet p)
        {
            try { p.E?.Remove(81); } catch { }
            p.E = null;
        }
    }
}

namespace DedicatedServer.EOE1700CoopClient
{
    // v1.13.31: 07.12 03:38 the server picked battle_terrain_v for an all-plain spot because its profile said "no trees"
    // (the tree flora layer settings of the scene files), but the scene is a dense forest: 196 tree objects are placed in
    // it one by one. The flora layer settings do not show how much area is painted with trees (that is in terrain.bin),
    // so the server profile now counts the placed tree objects, and every PC MEASURES each field-battle scene it loads:
    // 8 s into the battle, 81 points on a 20 m grid around the armies, 4 rays each at 3 m height and 12 m long; a ray
    // that stops more than 1 m above the ground hit a tree, rock or building. The share of blocked rays is appended to
    // Documents\Mount and Blade II Bannerlord\EOE1700_scene_forest.txt; the server (same PC as the host) uses the
    // measured value instead of the estimate once a scene has been measured.
    internal sealed class SceneForestProbe : MissionLogic
    {
        private bool _done;
        private static void Log(string m) { MBDebug.Print("[EOE1700CoopClient] " + m); }

        public override void OnMissionTick(float dt)
        {
            if (_done || Mission == null || Mission.CurrentTime < 8f) return;
            _done = true;
            try
            {
                if (Mission.IsSiegeBattle || Mission.Scene == null || Mission.Agents.Count < 10) return;
                string scene = Mission.SceneName;
                if (string.IsNullOrEmpty(scene) || !scene.StartsWith("battle_terrain", StringComparison.OrdinalIgnoreCase)) return;
                Vec2 c = Vec2.Zero; int n = 0;
                foreach (Agent a in Mission.Agents) if (a != null && a.IsActive() && a.IsHuman) { c += a.Position.AsVec2; n++; }
                if (n == 0) return;
                c *= 1f / n;
                Scene s = Mission.Scene;
                int rays = 0, blocked = 0;
                // v1.13.35: 07.12 19:21-19:30 two scenes measured only 5 % with 81 points / 12 m rays at 3 m, yet the balls
                // of that battle hit trees 4-6 m above the ground 20-60 m in front of the guns. Armies stand in clearings,
                // so the grid is now 13 x 13 points 25 m apart (300 m square), 8 directions, 25 m rays at 2.5 m and 6 m.
                var dirs = new Vec2[8];
                for (int k = 0; k < 8; k++) dirs[k] = new Vec2((float)Math.Cos(k * Math.PI / 4.0), (float)Math.Sin(k * Math.PI / 4.0));
                for (int ix = -6; ix <= 6; ix++)
                    for (int iy = -6; iy <= 6; iy++)
                    {
                        Vec2 p = c + new Vec2(ix * 25f, iy * 25f);
                        float g = s.GetTerrainHeight(p, true);
                        if (g < -500f) continue;
                        foreach (float hgt in new[] { 2.5f, 6f })
                        {
                            Vec3 from = new Vec3(p, g + hgt);
                            foreach (Vec2 d in dirs)
                            {
                                Vec3 to = from + new Vec3(d * 25f, 0f);
                                rays++;
                                if (s.RayCastForClosestEntityOrTerrain(from, to, out float dist, out Vec3 hit, 0.05f))
                                {
                                    float gh = s.GetTerrainHeight(hit.AsVec2, true);
                                    if (hit.z > gh + 1f) blocked++;
                                }
                            }
                        }
                    }
                if (rays < 50) return;
                float frac = blocked / (float)rays;
                Log("scene forest measured: " + scene + " blocked " + blocked + " of " + rays + " rays = " + (frac * 100f).ToString("F0") + "%");
                try { TaleWorlds.Library.InformationManager.DisplayMessage(new TaleWorlds.Library.InformationMessage("Savas haritasi: " + scene + " (agac/engel olcumu %" + (frac * 100f).ToString("F0") + ")")); } catch { }
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord");
                if (System.IO.Directory.Exists(dir))
                    System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "EOE1700_scene_forest.txt"),
                        scene + ";" + frac.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + ";" + rays + ";" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "\r\n");
            }
            catch (Exception e) { Log("scene forest measure error: " + e.Message); }
        }
    }
}
