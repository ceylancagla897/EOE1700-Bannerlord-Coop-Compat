// v1.13.56: Havan fire control (research/HAVAN_FIRE_CONTROL_PLAN.md).
// Verified 12.12 (rgl_log_23296 + decompiled TaleWorlds 1.5.7):
//  * native RangedSiegeWeaponAi picks structures/siege engines (Trebuchet.ProcessTargetValue x2.5) and, before every shot,
//    CanShootAtThreat casts a STRAIGHT ray muzzle->target, so anything behind a wall is dropped after 4 fails;
//  * the havan fires "pot" (Boulder class, AirFrictionBoulder 0.003 = MortarBoulderDrag) which was never in
//    top_mermi_idleri, so no impact log and no blast damage ever ran for havan shells.
// This replaces RangedSiegeWeaponAi.UpdateAim for siege Trebuchet/FireTrebuchet on the PC that simulates the machine:
// own target picker (enemy guns first, then the densest enemy crowd, walls do not matter - only the arc path),
// drag-arc clearance check, adjust-fire from measured landings, own blast damage, full telemetry.
using System;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace DedicatedServer.EOE1700CoopClient
{
    public partial class SubModule
    {
        // ---- settings (ayarlar.txt) ----
        private static bool _havanFC = true;            // havan_atis_kontrol
        private static int _havanMode;                  // havan_hedef: 0 guns first then crowds, 1 crowds only, 2 guns only
        private static float _havanBlastR = 5f;         // havan_patlama_yaricap
        private static float _havanBlastDmg = 120f;     // havan_patlama_hasar
        private static int _havanBlastMax = 8;          // havan_patlama_max
        private static bool _havanAdjust = true;        // havan_duzeltme
        private static float _havanFriendR = 15f;       // havan_dost_mesafe
        private static float _havanMinRange = 40f;      // havan_min_menzil

        private sealed class HavanState
        {
            public Vec3 Target; public bool HasTarget; public string Desc = ""; public float PickTime = -100f;
            public float AimSince = -1f;
            public float RangeFrac, SideAng; public int Corrections;      // adjust-fire offsets (fraction of range, radians)
            public RangedSiegeWeapon.WeaponState LastState = RangedSiegeWeapon.WeaponState.Invalid; public float LastStateTime;
            public float NoTargetLogTime = -100f;
            public float IntendedElev, IntendedYaw; public Vec3 AimPoint;  // for the shot being fired
            // v1.13.59: shells that blow up at the muzzle (12.12 empire_castle_g: 24/24 shots, flight 0.0 s, 1 m from the muzzle)
            public float MuzzleNudge; public int MuzzleHits; public bool MuzzleBlocked; public string MuzzleHitWhat = "";
        }

        private sealed class HavanShot
        {
            public Mission.Missile Missile; public int Index; public RangedSiegeWeapon Weapon; public HavanState State;
            public Vec3 Start, Aim, Target, LastPos; public string Desc; public float FireTime, ExpectT; public bool Landed;
            public Agent Shooter;
        }

        private static readonly Dictionary<RangedSiegeWeapon, HavanState> _havanStates = new Dictionary<RangedSiegeWeapon, HavanState>();
        private static readonly List<HavanShot> _havanShots = new List<HavanShot>();
        private static Mission _havanMission;
        private static RangedSiegeWeapon _havanFiringWeapon;
        private static int _hfTargetLogs, _hfFireLogs, _hfLandLogs, _hfStateLogs, _hfNoTgtLogs, _hfErrLogs;
        private static PropertyInfo _pUserCountNotInStruck;

        private static bool IsHavan(RangedSiegeWeapon w) => w != null && (w.GetType().Name ?? "").IndexOf("Trebuchet", StringComparison.OrdinalIgnoreCase) >= 0;

        private static void HavanResetIfNewMission()
        {
            Mission m = Mission.Current;
            if (ReferenceEquals(_havanMission, m)) return;
            _havanMission = m;
            _havanStates.Clear(); _havanShots.Clear(); _havanFiringWeapon = null;
            _hfTargetLogs = _hfFireLogs = _hfLandLogs = _hfStateLogs = _hfNoTgtLogs = 0;
        }

        private static HavanState HavanGetState(RangedSiegeWeapon w)
        {
            HavanResetIfNewMission();
            if (!_havanStates.TryGetValue(w, out HavanState s)) { s = new HavanState(); _havanStates[w] = s; }
            return s;
        }

        private static void ApplyHavanFireControlPatch()
        {
            if (!_havanFC) { Log("havan fire control: off (havan_atis_kontrol=0), native siege AI aims the havan"); return; }
            MethodInfo upd = typeof(RangedSiegeWeaponAi).GetMethod("UpdateAim", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                new[] { typeof(RangedSiegeWeapon), typeof(float) }, null);
            if (upd == null) { Log("havan fire control: RangedSiegeWeaponAi.UpdateAim not found, NOT active"); return; }
            _pUserCountNotInStruck = typeof(UsableMachine).GetProperty("UserCountNotInStruckAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.havanfc").Patch(upd,
                prefix: typeof(SubModule).GetMethod(nameof(HavanUpdateAimPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            Log("havan fire control: active (mode=" + _havanMode + " guns-first/crowds, blast " + _havanBlastR.ToString("F1") + " m / " + _havanBlastDmg.ToString("F0") +
                " dmg / max " + _havanBlastMax + ", adjust fire=" + _havanAdjust + ", friend radius " + _havanFriendR.ToString("F0") + " m, min range " + _havanMinRange.ToString("F0") + " m)");
        }

        private static int UsersNotInStruck(RangedSiegeWeapon w)
        {
            try { if (_pUserCountNotInStruck != null) return (int)_pUserCountNotInStruck.GetValue(w, null); } catch { }
            return w.PilotAgent != null ? 1 : 0;
        }

        private static Vec3 HavanStart(RangedSiegeWeapon w)
        {
            try { if (_pStart != null) return (Vec3)_pStart.GetValue(w, null); } catch { }
            return w.ProjectileEntityCurrentGlobalPosition;
        }

        private static float HavanSpeed(RangedSiegeWeapon w)
        {
            float speed = _mortarSpeed > 0f ? _mortarSpeed : 55f;
            try { if (_pShootingSpeed != null) { float s = (float)_pShootingSpeed.GetValue(w, null); if (s > 10f) speed = s; } } catch { }
            return speed;
        }

        // Replaces the native UpdateAim for havans on the simulating PC. Returns true = run native code.
        private static bool HavanUpdateAimPrefix(RangedSiegeWeapon rangedSiegeWeapon, float dt)
        {
            RangedSiegeWeapon w = rangedSiegeWeapon;
            try
            {
                if (!_havanFC || !MortarActiveNow() || !IsHavan(w)) return true;
                if (!HavanAuthorityHere(w)) return true;
                Mission m = Mission.Current;
                HavanState st = HavanGetState(w);
                float now = m.CurrentTime;
                if (st.LastState != w.State)
                {
                    if (_hfStateLogs++ < 120)
                        Log("havan state: #" + w.Id.Id + " " + st.LastState + " -> " + w.State + " after " + (now - st.LastStateTime).ToString("F1") + " s, crew=" + UsersNotInStruck(w));
                    st.LastState = w.State; st.LastStateTime = now;
                }
                if (dt <= 0f) return false;
                if (st.MuzzleBlocked) { st.AimSince = -1f; return false; }   // v1.13.59: every shell blew up at the muzzle even 4 m out
                if (w.State != RangedSiegeWeapon.WeaponState.Idle || UsersNotInStruck(w) <= 0 || w.PilotAgent == null || !w.PilotAgent.IsAIControlled)
                {
                    st.AimSince = -1f;
                    return false;
                }
                if (!st.HasTarget || now - st.PickTime > 10f)   // keep one target until fired; re-pick only if the barrel never got there
                {
                    if (!HavanPickTarget(w, st, now)) { st.AimSince = -1f; return false; }   // nothing valid: hold fire (no wasted pots on walls)
                }
                Vec3 start = HavanStart(w);
                Vec3 aim = HavanCorrectedAim(start, st.Target, st);
                bool reached = w.AimAtTarget(aim);
                if (!reached) { st.AimSince = -1f; return false; }
                if (st.AimSince < 0f) st.AimSince = now;
                if (now - st.AimSince < 0.6f) return false;   // let the barrel settle
                float v = HavanSpeed(w);
                Vec2 d2 = aim.AsVec2 - start.AsVec2; float dx = d2.Normalize();
                st.IntendedElev = MortarDragHighAngle(dx, aim.z - start.z, v);
                st.IntendedYaw = (float)Math.Atan2(d2.y, d2.x);
                st.AimPoint = aim;
                _havanFiringWeapon = w;
                w.AiRequestsShoot();
                st.HasTarget = false;     // pick again after reload (target may have moved/died)
                st.AimSince = -1f;
                return false;
            }
            catch (Exception e)
            {
                if (_hfErrLogs++ < 10) Log("havan fire control error (native aim used this tick): " + e.Message);
                return true;
            }
        }

        private static Vec3 HavanCorrectedAim(Vec3 start, Vec3 target, HavanState st)
        {
            if (!_havanAdjust || st.Corrections == 0) return target;
            Vec2 d = target.AsVec2 - start.AsVec2; float dist = d.Normalize();
            float nd = dist * (1f - st.RangeFrac);
            float c = (float)Math.Cos(-st.SideAng), s = (float)Math.Sin(-st.SideAng);
            Vec2 rd = new Vec2(d.x * c - d.y * s, d.x * s + d.y * c);
            Vec2 p = start.AsVec2 + rd * nd;
            return new Vec3(p.x, p.y, target.z, -1f);
        }

        private struct HavanCand { public Vec3 P; public float Score; public string Desc; }

        private static bool HavanPickTarget(RangedSiegeWeapon w, HavanState st, float now)
        {
            Mission m = Mission.Current;
            BattleSideEnum side = w.Side;
            Vec3 start = HavanStart(w);
            float v = HavanSpeed(w);
            var cands = new List<HavanCand>();
            var own = new List<Vec2>(256);
            var enemy = new List<Vec3>(256);
            foreach (Agent a in m.Agents)
            {
                if (a == null || !a.IsActive() || !a.IsHuman || a.Team == null) continue;
                if (a.Team.Side == side) own.Add(a.Position.AsVec2);
                else if (a.Team.Side != BattleSideEnum.None) enemy.Add(a.Position);
            }
            int guns = 0;
            if (_havanMode != 1)
            {
                foreach (MissionObject mo in m.ActiveMissionObjects)
                {
                    var r = mo as RangedSiegeWeapon;
                    if (r == null || ReferenceEquals(r, w) || r.Side == side || r.Side == BattleSideEnum.None) continue;
                    try
                    {
                        if (r.IsDeactivated || (r.DestructionComponent != null && r.DestructionComponent.IsDestroyed)) continue;
                        if (!r.GameEntity.IsValid || !r.GameEntity.IsVisibleIncludeParents()) continue;
                    }
                    catch { continue; }
                    bool crewed = r.PilotAgent != null || UsersNotInStruck(r) > 0;
                    Vec3 p = r.PilotAgent != null ? r.PilotAgent.Position : r.GameEntity.GlobalPosition;
                    cands.Add(new HavanCand { P = p, Score = crewed ? 60f : 12f, Desc = "gun " + r.GetType().Name + "#" + r.Id.Id + (crewed ? " (crewed)" : " (empty)") });
                    guns++;
                }
            }
            if (_havanMode != 2 && enemy.Count > 0)
            {
                int step = Math.Max(1, enemy.Count / 90);
                for (int i = 0; i < enemy.Count; i += step)
                {
                    Vec2 c = enemy[i].AsVec2; int dens = 0; Vec2 sum = Vec2.Zero; float zsum = 0f;
                    foreach (Vec3 e in enemy)
                        if (e.AsVec2.DistanceSquared(c) < 36f) { dens++; sum += e.AsVec2; zsum += e.z; }
                    if (dens < 3) continue;
                    Vec2 ctr = sum * (1f / dens);
                    cands.Add(new HavanCand { P = new Vec3(ctr.x, ctr.y, zsum / dens, -1f), Score = dens * 2f, Desc = "crowd " + dens + " men/6m" });
                }
            }
            cands.Sort((a, b) => b.Score.CompareTo(a.Score));
            int rRange = 0, rFriend = 0, rBlocked = 0, rNative = 0, tried = 0;
            var usedCentres = new List<Vec2>();
            foreach (HavanCand c in cands)
            {
                bool dup = false;
                foreach (Vec2 u in usedCentres) if (u.DistanceSquared(c.P.AsVec2) < 25f) { dup = true; break; }
                if (dup) continue;
                usedCentres.Add(c.P.AsVec2);
                if (++tried > 14) break;
                Vec2 d = c.P.AsVec2 - start.AsVec2; float dx = d.Length;
                float th = dx < _havanMinRange ? float.NaN : MortarDragHighAngle(dx, c.P.z - start.z, v);
                if (float.IsNaN(th) || th > w.TopReleaseAngleRestriction + 0.01f || th < w.BottomReleaseAngleRestriction - 0.01f) { rRange++; continue; }
                bool friend = false;
                float fr2 = _havanFriendR * _havanFriendR;
                foreach (Vec2 o in own) if (o.DistanceSquared(c.P.AsVec2) < fr2) { friend = true; break; }
                if (friend) { rFriend++; continue; }
                if (!HavanArcClear(w, start, c.P, th, v)) { rBlocked++; continue; }
                if (!HavanWithinTurn(w, c.P)) { rNative++; continue; }   // native turn limit (Trebuchet +-40 deg)
                st.Target = c.P; st.HasTarget = true; st.PickTime = now; st.Desc = c.Desc;
                if (_hfTargetLogs++ < 60)
                    Log("havan target: #" + w.Id.Id + " " + c.Desc + " dist=" + dx.ToString("F0") + " m dZ=" + (c.P.z - start.z).ToString("F1") +
                        " elev=" + MBMath.ToDegrees(th).ToString("F1") + " | candidates=" + cands.Count + " (guns " + guns + "), rejected range=" + rRange +
                        " friend=" + rFriend + " arc-blocked=" + rBlocked + " turn/native=" + rNative);
                return true;
            }
            st.HasTarget = false;
            if (now - st.NoTargetLogTime > 15f && _hfNoTgtLogs++ < 30)
            {
                st.NoTargetLogTime = now;
                Log("havan no target: #" + w.Id.Id + " candidates=" + cands.Count + " (guns " + guns + ", enemies " + enemy.Count + ") rejected range=" + rRange +
                    " friend=" + rFriend + " arc-blocked=" + rBlocked + " turn/native=" + rNative + " -> holding fire");
            }
            return false;
        }

        // Same turn test as native CanShootAtPoint (RangedSiegeWeapon.CalculateLocalDirectionAndLocalAngleToShootTarget,
        // |localDirection| <= DirectionRestriction/2) without its flat-line friendly-engine check, which blocks lobs.
        private static MethodInfo _mHavanLocalAngles;
        private static bool HavanWithinTurn(RangedSiegeWeapon w, Vec3 target)
        {
            try
            {
                if (_mHavanLocalAngles == null)
                    _mHavanLocalAngles = typeof(RangedSiegeWeapon).GetMethod("CalculateLocalDirectionAndLocalAngleToShootTarget", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_mHavanLocalAngles == null) return true;
                object[] args = { target, 0f, 0f };
                _mHavanLocalAngles.Invoke(w, args);
                float dir = (float)args[1];
                return Math.Abs(dir) <= w.DirectionRestriction * 0.5f;
            }
            catch { return true; }
        }

        // Drag arc (same model as MortarDragHighAngle) cut in 12 chords; any wall/tower/terrain before 92% of the way blocks.
        private static bool HavanArcClear(RangedSiegeWeapon w, Vec3 start, Vec3 target, float theta, float v)
        {
            Mission m = Mission.Current;
            Vec2 d = target.AsVec2 - start.AsVec2; float dx = d.Normalize();
            const int N = 12;
            Vec3 prev = start;
            for (int i = 1; i <= N; i++)
            {
                float x = dx * i / N;
                float hz = SimHeightAt(theta, v, MortarBoulderDrag, x);
                if (float.IsNaN(hz)) return false;
                Vec3 p = new Vec3(start.AsVec2 + d * x, start.z + hz, -1f);
                if (m.Scene.RayCastForClosestEntityOrTerrainIgnoreEntity(in prev, in p, w.GameEntity.Root, out float hitDist, out TaleWorlds.Engine.GameEntity hit, 0.2f)
                    && !IsOwnGunPart(w, hit))
                {
                    float along = (prev.AsVec2 - start.AsVec2).Length + hitDist * (p.AsVec2 - prev.AsVec2).Length / Math.Max(0.01f, (p - prev).Length);
                    if (along < dx * 0.92f) return false;
                }
                prev = p;
            }
            return true;
        }

        private static float HavanFlightTime(float theta, float v, float dx)
        {
            const float g = 9.806f, dt = 0.01f;
            float k = MortarBoulderDrag;
            float vx = v * (float)Math.Cos(theta), vz = v * (float)Math.Sin(theta), x = 0f;
            for (int i = 0; i < 6000; i++)
            {
                float s = (float)Math.Sqrt(vx * vx + vz * vz);
                vx -= k * s * vx * dt; vz -= (g + k * s * vz) * dt;
                x += vx * dt;
                if (x >= dx) return i * dt;
                if (vx < 0.3f) break;
            }
            return float.NaN;
        }

        // Called from FiredMissilePostfix (AddCustomMissile) when ShootProjectile of a havan ran on this PC.
        private static void HavanOnFired(Mission m, Mission.Missile missile, Agent shooter, Vec3 position, Vec3 direction, float speed)
        {
            RangedSiegeWeapon w = _havanFiringWeapon;
            _havanFiringWeapon = null;
            if (missile == null) return;
            HavanResetIfNewMission();
            HavanState st = w != null && _havanStates.TryGetValue(w, out HavanState s0) ? s0 : null;
            var shot = new HavanShot { Missile = missile, Index = missile.Index, Weapon = w, State = st, Start = position, LastPos = position, FireTime = m.CurrentTime, Shooter = shooter };
            Vec3 dir = direction; if (dir.LengthSquared > 0.0001f) dir.Normalize();
            float actElev = (float)Math.Atan2(dir.z, Math.Max(1e-4f, dir.AsVec2.Length));
            float actYaw = (float)Math.Atan2(dir.y, dir.x);
            string intended = "native aim (fire control idle)";
            if (st != null && st.AimPoint != Vec3.Zero)
            {
                shot.Aim = st.AimPoint; shot.Target = st.Target; shot.Desc = st.Desc;
                Vec2 d = st.AimPoint.AsVec2 - position.AsVec2; float dx = d.Length;
                float th = MortarDragHighAngle(dx, st.AimPoint.z - position.z, speed > 10f ? speed : HavanSpeed(w));
                shot.ExpectT = float.IsNaN(th) ? float.NaN : HavanFlightTime(th, speed > 10f ? speed : HavanSpeed(w), dx);
                float yawErr = MBMath.WrapAngle(actYaw - st.IntendedYaw);
                intended = "target " + st.Desc + " aim " + dx.ToString("F0") + " m | intended elev " + MBMath.ToDegrees(st.IntendedElev).ToString("F1") +
                           " | ACTUAL elev " + MBMath.ToDegrees(actElev).ToString("F1") + " yawErr " + MBMath.ToDegrees(yawErr).ToString("+0.0;-0.0") +
                           " speed " + speed.ToString("F1") + " | corr range " + (st.RangeFrac * 100f).ToString("+0;-0") + "% side " + MBMath.ToDegrees(st.SideAng).ToString("+0.0;-0.0") + " deg";
                st.AimPoint = Vec3.Zero;
            }
            else
            {
                shot.Aim = shot.Target = Vec3.Invalid; shot.Desc = "native";
                intended += " | ACTUAL elev " + MBMath.ToDegrees(actElev).ToString("F1") + " speed " + speed.ToString("F1");
            }
            _havanShots.Add(shot);
            if (_hfFireLogs++ < 60) Log("havan fire: missile=" + missile.Index + " #" + (w != null ? w.Id.Id : -1) + " " + intended);
        }

        // Called from Explode (MissileHitCallback / MissileAreaDamageCallback prefix). True = this was a tracked havan shell.
        private static bool HavanOnMissileHit(Mission m, int idx, Mission.Missile missile, Vec3 pos, Agent direct, string path, TaleWorlds.Engine.GameEntity hitEntity = null)
        {
            if (_havanShots.Count == 0 || !ReferenceEquals(_havanMission, m)) return false;
            foreach (HavanShot s in _havanShots)
            {
                if (s.Landed || s.Index != idx || !ReferenceEquals(s.Missile, missile)) continue;
                HavanLand(m, s, pos, direct, path, hitEntity);
                return true;
            }
            return false;
        }

        // v1.13.59: what did the shell hit? (name of the entity, its root, and whether it is part of the firing havan)
        private static string HavanDescribeHit(HavanShot s, TaleWorlds.Engine.GameEntity e, Agent direct)
        {
            try
            {
                if (direct != null) return "agent " + (direct.Name ?? "?");
                if (e == null) return "terrain/none";
                TaleWorlds.Engine.GameEntity root = e.Root;
                bool own = s.Weapon != null && s.Weapon.GameEntity != null && (root == s.Weapon.GameEntity.Root || IsOwnGunPart(s.Weapon, e));
                return "entity '" + (e.Name ?? "?") + "' root '" + (root?.Name ?? "?") + "'" + (own ? " (OWN HAVAN)" : "");
            }
            catch (Exception ex) { return "? (" + ex.Message + ")"; }
        }

        // v1.13.60: where the havan shell really starts.
        // 12.12 logs (both sieges, both PCs): the shell did NOT start at projectile_leaving_position (0,-0.35,1.85 under
        // "clean", 1.85 m above the havan base). The start moved 3-4 m between shots of the same havan (975,757 -> 978,755)
        // and lay ~7 m off and 3.5-4.5 m below the scene's trebuchet spawner: the old trebuchet sling bone
        // (bn_projectile_holder). Moving the projectile entity (TrySnapProjectileToLeaving) does not change what
        // AddCustomMissile gets. On empire_castle_g that sling spot is under the terrain -> 40/40 shells "struck terrain"
        // after one engine step. Now the start position itself is replaced in a Mission.AddCustomMissile prefix:
        //   start = projectile_leaving_position (= MissileStartingGlobalPositionForSimulation, the point the aim maths use),
        //   lifted so the first 4 m of the barrel line stay >= 0.6 m above the terrain (max 3 m),
        //   pushed 2 m / 4 m along the barrel if this havan's shells still blow up at the muzzle.
        // Runs for every havan shot on this PC (authority or not), only inside ShootProjectile of a Trebuchet in siege.
        private static bool _havanForcedSet;
        private static Vec3 _havanForcedStart;
        private static RangedSiegeWeapon _havanForcedFor;
        private static float _havanForcedTime;
        private static int _spawnLogs;
        private static void HavanPrepareStart(RangedSiegeWeapon w)
        {
            _havanForcedSet = false;
            try
            {
                if (w == null || Mission.Current == null || _pStart == null) return;
                Vec3 muzzle = (Vec3)_pStart.GetValue(w, null);
                if (!muzzle.IsValid || muzzle.LengthSquared < 1f) return;
                _havanStates.TryGetValue(w, out HavanState st);
                float e = st != null ? st.IntendedElev : float.NaN, y = st != null ? st.IntendedYaw : 0f;
                bool dirOk = !float.IsNaN(e) && e > 0f;
                Vec3 dir = dirOk ? new Vec3((float)(Math.Cos(e) * Math.Cos(y)), (float)(Math.Cos(e) * Math.Sin(y)), (float)Math.Sin(e), -1f) : new Vec3(0f, 0f, 1f, -1f);
                var scene = Mission.Current.Scene;
                float lift = 0f, terr0 = float.NaN;
                for (float d = 0f; d <= 4.01f; d += 1f)
                {
                    Vec3 p = muzzle + dir * d;
                    float tz = scene.GetTerrainHeight(p.AsVec2, true);
                    if (d == 0f) terr0 = tz;
                    if (tz > -9000f && tz < 9000f) lift = Math.Max(lift, tz + 0.6f - p.z);
                }
                if (lift > 3f) lift = 3f;
                Vec3 start = muzzle;
                if (lift > 0f) start.z += lift;
                float push = (st != null && dirOk) ? st.MuzzleNudge : 0f;
                if (push > 0f) start += dir * push;
                _havanForcedStart = start;
                _havanForcedFor = w;
                _havanForcedTime = Mission.Current.CurrentTime;
                _havanForcedSet = true;
                _spawnTerr = terr0; _spawnLift = lift; _spawnPush = push;
            }
            catch (Exception ex) { if (_hfErrLogs++ < 10) Log("havan start fix error: " + ex.Message); }
        }
        private static float _spawnTerr, _spawnLift, _spawnPush;

        // Mission.AddCustomMissile prefix: replace the sling-bone start of a havan shell by the muzzle start above.
        private static void HavanAddMissileStartPrefix(ref Vec3 position)
        {
            if (!_havanForcedSet) return;
            try
            {
                Mission m = Mission.Current;
                if (m == null || m.CurrentTime != _havanForcedTime) { _havanForcedSet = false; return; }
                Vec3 native = position;
                position = _havanForcedStart;
                if (_spawnLogs++ < 24)
                    Log("havan spawn: #" + (_havanForcedFor != null ? _havanForcedFor.Id.Id : -1) +
                        " native start (" + native.x.ToString("F1") + "," + native.y.ToString("F1") + "," + native.z.ToString("F1") + ")" +
                        " -> muzzle (" + position.x.ToString("F1") + "," + position.y.ToString("F1") + "," + position.z.ToString("F1") + ")" +
                        " moved " + native.Distance(position).ToString("F1") + " m | terrain z " + _spawnTerr.ToString("F1") +
                        " (native " + (native.z - _spawnTerr).ToString("+0.0;-0.0") + " m, muzzle " + (position.z - _spawnTerr).ToString("+0.0;-0.0") + " m vs terrain)" +
                        " lifted " + Math.Max(0f, _spawnLift).ToString("F1") + " m, pushed " + _spawnPush.ToString("F0") + " m");
            }
            catch (Exception ex) { if (_hfErrLogs++ < 10) Log("havan start prefix error: " + ex.Message); }
        }

        // ShootProjectile postfix: the forced start is only for the missile(s) of this one ShootProjectile call.
        private static void HavanShootProjectilePostfix() { _havanForcedSet = false; }

        private static void HavanLand(Mission m, HavanShot s, Vec3 pos, Agent direct, string via, TaleWorlds.Engine.GameEntity hitEntity = null)
        {
            s.Landed = true;
            float t = m.CurrentTime - s.FireTime;
            // v1.13.59: muzzle blow-up (flight < 0.3 s, less than 6 m from where the shell started)
            string hitWhat = HavanDescribeHit(s, hitEntity, direct);
            if (t < 0.3f && pos.Distance(s.Start) < 6f && s.State != null)
            {
                HavanState ms = s.State;
                ms.MuzzleHits++;
                ms.MuzzleHitWhat = hitWhat;
                string act;
                if (ms.MuzzleNudge < 4f) { ms.MuzzleNudge += 2f; act = "next shell starts " + ms.MuzzleNudge.ToString("F0") + " m further along the barrel"; }
                else if (ms.MuzzleHits >= 4) { ms.MuzzleBlocked = true; act = "STILL blocked 4 m out -> this havan holds fire for the rest of the battle"; }
                else act = "already 4 m out, one more try";
                Log("havan MUZZLE HIT: #" + (s.Weapon != null ? s.Weapon.Id.Id : -1) + " missile=" + s.Index + " hit " + hitWhat + " at " +
                    pos.Distance(s.Start).ToString("F1") + " m after " + t.ToString("F2") + " s (muzzle hits " + ms.MuzzleHits + ") -> " + act);
            }
            else if (s.State != null && t >= 0.3f) s.State.MuzzleHits = 0;
            Team st = s.Shooter?.Team;
            // blast damage (this PC simulated the shot; Co-op replicates deaths to the other PC)
            int hits = 0, down = 0, enemiesNear = 0;
            if (_havanBlastR > 0f && _havanBlastDmg > 0f)
            {
                var near = new MBList<Agent>();
                m.GetNearbyAgents(pos.AsVec2, _havanBlastR + 1f, near);
                var list = new List<KeyValuePair<Agent, float>>();
                foreach (Agent a in near)
                {
                    if (a == null || !a.IsActive() || a == s.Shooter) continue;
                    Team at = a.IsMount ? a.RiderAgent?.Team : a.Team;
                    bool enemyOf = at != null && st != null && at.IsEnemyOf(st);
                    if (!enemyOf && !_friendDmg) continue;
                    float r = a.Position.Distance(pos);
                    if (r > _havanBlastR) continue;
                    if (enemyOf && a.IsHuman) enemiesNear++;
                    list.Add(new KeyValuePair<Agent, float>(a, _havanBlastDmg * (1f - 0.7f * r / _havanBlastR)));
                }
                list.Sort((x, y) => y.Value.CompareTo(x.Value));
                foreach (var kv in list)
                {
                    if (hits >= _havanBlastMax) break;
                    hits++;
                    Vec3 dir = kv.Key.Position - pos; dir.z = 0f; if (dir.LengthSquared < 0.01f) dir = new Vec3(0f, 1f, 0f, -1f); dir.Normalize(); dir.z = -0.3f;
                    if (HitWithBall(kv.Key, s.Shooter, kv.Value, dir, s.Index)) down++;
                }
            }
            try
            {
                MatrixFrame f = MatrixFrame.Identity; f.origin = pos;
                m.AddParticleSystemBurstByName("cla_explosion", f, false);
                if (_cannonImpactSound) { int cid = SoundId("eoe_top_carpma"); if (cid >= 0) GrenadeSoundLogic.PlayAt(m, cid, pos, 25f, 400f, "havan impact"); }
            }
            catch { }
            // error vs aim and adjust fire
            string err = "";
            bool blockedEnRoute = false;
            if (s.Aim.IsValid && s.Aim != Vec3.Zero)
            {
                Vec2 shotDir = s.Aim.AsVec2 - s.Start.AsVec2; float aimDist = shotDir.Normalize();
                Vec2 e = pos.AsVec2 - s.Aim.AsVec2;
                float lng = Vec2.DotProduct(e, shotDir), side = e.x * shotDir.y - e.y * shotDir.x;
                float fromGun = (pos.AsVec2 - s.Start.AsVec2).Length;
                float toTarget = s.Target.IsValid ? pos.AsVec2.Distance(s.Target.AsVec2) : -1f;
                blockedEnRoute = !float.IsNaN(s.ExpectT) && s.ExpectT > 1f && t < s.ExpectT * 0.85f && fromGun < aimDist * 0.9f;
                err = " | aim " + aimDist.ToString("F0") + " m: long/short " + lng.ToString("+0.0;-0.0") + " sideways " + side.ToString("+0.0;-0.0") +
                      " | " + toTarget.ToString("F1") + " m from target | flight " + t.ToString("F1") + " s (expected " + (float.IsNaN(s.ExpectT) ? "?" : s.ExpectT.ToString("F1")) + ")" +
                      (blockedEnRoute ? " [HIT SOMETHING EN ROUTE - no correction]" : "");
                HavanState hs = s.State;
                if (_havanAdjust && hs != null && !blockedEnRoute && aimDist > 20f && Math.Abs(lng) < aimDist * 0.6f)
                {
                    const float gain = 0.6f;
                    hs.RangeFrac = MBMath.ClampFloat(hs.RangeFrac + gain * lng / aimDist, -0.4f, 0.4f);
                    hs.SideAng = MBMath.ClampFloat(hs.SideAng + gain * (float)Math.Atan2(-side, aimDist), -0.35f, 0.35f);
                    hs.Corrections++;
                    err += " | new corr range " + (hs.RangeFrac * 100f).ToString("+0;-0") + "% side " + MBMath.ToDegrees(hs.SideAng).ToString("+0.0;-0.0") + " deg";
                }
            }
            if (_hfLandLogs++ < 80)
                Log("havan land: missile=" + s.Index + " via=" + via + " target=" + (s.Desc ?? "?") + " pos=(" + pos.x.ToString("F0") + "," + pos.y.ToString("F0") + "," + pos.z.ToString("F0") + ")" +
                    " enemies<" + _havanBlastR.ToString("F0") + "m=" + enemiesNear + " hit=" + hits + " down=" + down + (direct != null ? " directHit" : "") + err + " | struck " + hitWhat);
        }

        // Tracks havan shells every tick; a shell that disappears without a hit callback lands at its last position.
        internal sealed class HavanFireLogic : MissionLogic
        {
            public override void OnMissionTick(float dt)
            {
                try
                {
                    Mission m = Mission;
                    if (m == null || _havanShots.Count == 0 || !ReferenceEquals(_havanMission, m)) return;
                    MBReadOnlyList<Mission.Missile> list = m.MissilesList;
                    for (int i = _havanShots.Count - 1; i >= 0; i--)
                    {
                        HavanShot s = _havanShots[i];
                        if (s.Landed) { _havanShots.RemoveAt(i); continue; }
                        bool alive = false;
                        for (int j = 0; j < list.Count; j++) if (ReferenceEquals(list[j], s.Missile)) { alive = true; break; }
                        if (alive) { s.LastPos = s.Missile.GetPosition(); if (m.CurrentTime - s.FireTime > 30f) { s.Landed = true; } continue; }
                        HavanLand(m, s, s.LastPos, null, "removed");
                        _havanShots.RemoveAt(i);
                    }
                }
                catch (Exception e) { if (_hfErrLogs++ < 10) Log("havan tracking error: " + e.Message); }
            }
        }
    }
}
