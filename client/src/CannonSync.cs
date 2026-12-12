// DedicatedServer.EOE1700CoopClient - field-battle cannon sync for Co-op (v1.13.42)
//
// Verified in the decompiled code (BattleArtilleryReworked 1.4.0, Coop v0.1.7):
//  * BattleArtilleryReworked.MissionBallista3 creates the field cannons (prefab "ballista3_a", class Ballista69)
//    locally with Mission.CreateMissionObjectFromPrefab: own cannons on key press during deployment, enemy cannons
//    automatically when the enemy team has "artillery_" units during deployment. Nothing is sent over the network.
//  * Co-op replicates siege machines only in sieges (SiegeMachineStateReplicator.Tick returns when
//    !Mission.IsSiegeBattle) and SiegeWeaponFireReplicator needs that replicator's authority table, so in a field
//    battle the other player never gets the cannons, their aim or their shots.
//  * In a field battle SiegeMissionAuthorityGate.IsMachineSimulatedLocally(id) is
//    IsLocalAuthority ? !remotelyClaimed.Contains(id) : locallyClaimed.Contains(id). Nothing fills those sets in a
//    field battle, so on the player who is NOT the battle host even his own cannons were frozen (Shoot cancelled).
//
// What this does (only in Co-op FIELD battles):
//  1. Every Ballista69 that this client created itself is "owned". Its state (frame, side, aim, destroyed) is sent
//     to the other players with our own message EoeCannonState (P2P battle network, reliable).
//  2. A client that gets EoeCannonState for an unknown cannon creates the same prefab at the same frame ("mirror"),
//     sets its side and keeps frame/aim updated. Mirrors are not force-used, so no local AI crews them.
//  3. SiegeMissionAuthorityGate.SetClaimedMachines(owned, mirrors): owned cannons are simulated here (also on the
//     non-host player), mirrors are not simulated here (Co-op's own Shoot/TickAux/OnTick gates freeze them).
//  4. When an owned cannon fires, Co-op publishes the local event SiegeWeaponFired (SiegeWeaponFireCapturePatch).
//     We send EoeCannonFired. The receiver plays the fire animation, Europe's muzzle effect + cannon sound and
//     spawns the cannonball the same way Co-op does it for siege weapons (SiegeWeaponFireReplicator.TrySpawnProjectile):
//     shooter = the crew agent's puppet, or a stand-in puppet; nothing if the shooter is controlled here.
//  5. Automatic enemy cannons are only created for an enemy artillery formation that has agents controlled by this
//     client; otherwise the owner of those units creates them and they arrive as mirrors (no duplicates).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Common.Messaging;
using GameInterface;
using GameInterface.Services.MapEvents;
using GameInterface.Services.MapEvents.Messages;
using Missions;
using Missions.Battles;
using ProtoBuf;
using TaleWorlds.Core;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;

namespace DedicatedServer.EOE1700CoopClient
{
    [ProtoContract(SkipConstructor = true)]
    public class EoeCannonState : IMessage
    {
        [ProtoMember(1)] public string InstanceId;
        [ProtoMember(2)] public string Owner;
        [ProtoMember(3)] public int Seq;
        [ProtoMember(4)] public float[] Frame;          // s.xyz f.xyz u.xyz origin.xyz
        [ProtoMember(5)] public int Side;
        [ProtoMember(6)] public float Direction;
        [ProtoMember(7)] public float ReleaseAngle;
        [ProtoMember(8)] public bool Destroyed;
        [ProtoMember(9)] public string Prefab;
    }

    [ProtoContract(SkipConstructor = true)]
    public class EoeCannonFired : IMessage
    {
        [ProtoMember(1)] public string InstanceId;
        [ProtoMember(2)] public string Owner;
        [ProtoMember(3)] public int Seq;
        [ProtoMember(4)] public string ShooterAgentId;
        [ProtoMember(5)] public float[] Position;
        [ProtoMember(6)] public float[] Direction;
        [ProtoMember(7)] public float[] Orientation;    // s f u
        [ProtoMember(8)] public float BaseSpeed;
        [ProtoMember(9)] public float Speed;
        [ProtoMember(10)] public string MissileItemId;
        [ProtoMember(11)] public float Drag;            // v1.13.58 (Coodsz 7): owner's top_gulle_surtunme, the mirror ball uses it
    }

    // v1.13.58 (Coodsz 7): Co-op never checks DedicatedServer.* modules, so the players tell each other their version and settings.
    [ProtoContract(SkipConstructor = true)]
    public class EoeModHello : IMessage
    {
        [ProtoMember(1)] public string InstanceId;
        [ProtoMember(2)] public string Owner;
        [ProtoMember(3)] public string Version;
        [ProtoMember(4)] public string SettingsHash;
        [ProtoMember(5)] public float Drag;
    }

    public static class CannonSync
    {
        private const string Prefab = "ballista3_a";
        internal const string CanisterTag = "#canister|";
        public static bool Enabled = true;

        private static void Log(string msg) { Debug.Print("[EOE1700CoopClient] [CannonSync] " + msg); }

        // ---------- reflection (resolved once) ----------
        private static bool _resolved, _resolveOk;
        private static Type _ballistaType;                 // BattleArtilleryReworked.Ballista69
        private static Type _mb3Type;                      // BattleArtilleryReworked.MissionBallista3
        private static FieldInfo _fNetwork, _fBroker;      // CoopMissionController.network / messageBroker
        private static FieldInfo _fCurDir, _fCurRel, _fDefaultSide, _fSkeletons, _fFireAnims;
        private static MethodInfo _mApplyAim;
        private static FieldInfo _fEnemyFormation;

        private static bool Resolve()
        {
            if (_resolved) return _resolveOk;
            _resolved = true;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != "BattleArtilleryReworked") continue;
                _ballistaType = a.GetType("BattleArtilleryReworked.Ballista69", false);
                _mb3Type = a.GetType("BattleArtilleryReworked.MissionBallista3", false);
            }
            const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            _fNetwork = typeof(CoopMissionController).GetField("network", I);
            _fBroker = typeof(CoopMissionController).GetField("messageBroker", I);
            _fCurDir = typeof(RangedSiegeWeapon).GetField("CurrentDirection", I);
            _fCurRel = typeof(RangedSiegeWeapon).GetField("CurrentReleaseAngle", I);
            _fDefaultSide = typeof(RangedSiegeWeapon).GetField("DefaultSide", I);
            _fSkeletons = typeof(RangedSiegeWeapon).GetField("SkeletonOwnerObjects", I);
            _fFireAnims = typeof(RangedSiegeWeapon).GetField("FireAnimations", I);
            _mApplyAim = typeof(RangedSiegeWeapon).GetMethod("ApplyAimChange", I, null, Type.EmptyTypes, null);
            if (_mb3Type != null) _fEnemyFormation = _mb3Type.GetField("EnemySideBallistaFormation", I);
            _resolveOk = _ballistaType != null && _fNetwork != null && _fBroker != null && _fCurDir != null && _fCurRel != null
                         && _fDefaultSide != null && _mApplyAim != null;
            Log("resolve: ballista=" + (_ballistaType != null) + " mb3=" + (_mb3Type != null) + " net=" + (_fNetwork != null)
                + " broker=" + (_fBroker != null) + " aim=" + (_fCurDir != null && _fCurRel != null && _mApplyAim != null)
                + " side=" + (_fDefaultSide != null) + " anim=" + (_fSkeletons != null && _fFireAnims != null)
                + " enemyFormation=" + (_fEnemyFormation != null) + " -> " + (_resolveOk ? "OK" : "DISABLED"));
            return _resolveOk;
        }

        // ---------- install (once per game) ----------
        private static bool _installed;
        private static Receiver _receiver;                 // strong ref: Co-op's MessageBroker keeps only weak delegates
        private static IMessageBroker _subscribedBroker;

        public static void Install(bool enabled)
        {
            Enabled = enabled;
            if (_installed) return;
            _installed = true;
            if (!Enabled) { Log("disabled in ayarlar.txt (top_coop_senkron=0)"); return; }
            if (!Resolve()) return;
            _receiver = new Receiver();
            // v1.13.23: the round shot damage in the main DLL must skip balls of mirror cannons (the owner applies it)
            SubModule.IsMirrorCannon = o => { var a = _active; return a != null && a.IsMirror(o); };
            // v1.13.53: Havan (Trebuchet) AI/telemetry only on the Co-op simulating client — prevents double cluster retarget.
            SubModule.IsSiegeSimulatedHere = mo =>
            {
                try
                {
                    if (mo == null) return false;
                    if (_active == null) return true; // solo / not in our battle hook yet
                    return SiegeMissionAuthorityGate.IsMachineSimulatedLocally(mo.Id.Id);
                }
                catch { return true; }
            };
            MessageBroker.Instance.Subscribe<SiegeWeaponFired>(_receiver.OnLocalFire);
            if (_mb3Type != null)
            {
                MethodInfo place = _mb3Type.GetMethod("PlaceAllBallistas", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (place != null)
                {
                    var hPlace = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.cannonsync");
                    hPlace.Patch(place, prefix: typeof(CannonSync).GetMethod(nameof(PlaceAllPrefix), BindingFlags.NonPublic | BindingFlags.Static));
                    Log("patched MissionBallista3.PlaceAllBallistas (enemy cannons only for locally controlled artillery)");
                    // v1.13.41 (Coodsz): if we skip enemy place because the Co-op session is not ready yet, BAR still
                    // sets EnemyAllBallistaDeployed=true right after — reset it in OnMissionTick postfix so it retries.
                    MethodInfo tick = _mb3Type.GetMethod("OnMissionTick", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(float) }, null);
                    _fEnemyDeployed = _mb3Type.GetField("EnemyAllBallistaDeployed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (tick != null && _fEnemyDeployed != null)
                    {
                        hPlace.Patch(tick, postfix: typeof(CannonSync).GetMethod(nameof(EnemyPlaceTickPostfix), BindingFlags.NonPublic | BindingFlags.Static));
                        Log("patched MissionBallista3.OnMissionTick (retry enemy cannons after Co-op session ready)");
                    }
                    else Log("enemy-cannon defer reset: tick/field missing (tick=" + (tick != null) + " field=" + (_fEnemyDeployed != null) + ")");
                }
                else Log("MissionBallista3.PlaceAllBallistas not found");
            }
            // v1.13.15: Co-op only learns that a siege weapon fired through its patch on RangedSiegeWeapon.ShootProjectileAux.
            // BattleArtilleryReworked.Ballista69 overrides that method without calling the base one, so Co-op never sees a
            // cannon shot (SiegeWeaponFired is never published) and the other player gets no shot, no smoke, no sound, no damage.
            // We capture the shot ourselves: Ballista69.ShootProjectileAux prefix marks the cannon, Mission.AddCustomMissile
            // postfix sends it.
            try
            {
                MethodInfo shoot = _ballistaType?.GetMethod("ShootProjectileAux", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
                MethodInfo add = typeof(Mission).GetMethod("AddCustomMissile", BindingFlags.Instance | BindingFlags.Public);
                if (shoot != null && add != null)
                {
                    var h = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.cannonfire");
                    // v1.13.41 (Coodsz): clear _capturing in a Harmony finalizer so it always runs even if Shoot throws
                    h.Patch(shoot, prefix: typeof(CannonSync).GetMethod(nameof(ShootPrefix), BindingFlags.NonPublic | BindingFlags.Static),
                                   postfix: typeof(CannonSync).GetMethod(nameof(ShootPostfix), BindingFlags.NonPublic | BindingFlags.Static),
                                   finalizer: typeof(CannonSync).GetMethod(nameof(ShootFinalizer), BindingFlags.NonPublic | BindingFlags.Static));
                    h.Patch(add, postfix: typeof(CannonSync).GetMethod(nameof(AddMissilePostfix), BindingFlags.NonPublic | BindingFlags.Static));
                    Log("patched Ballista69.ShootProjectileAux + Mission.AddCustomMissile (cannon shots sent to the other player)");
                }
                else Log("cannon shot capture: methods not found (shoot=" + (shoot != null) + " add=" + (add != null) + ")");
            }
            catch (Exception e) { Log("cannon shot capture patch error: " + e.Message); }
            InstallSiegePatches();
            SubModule.EnemyCannonCentre = side => _active?.MirrorCentre(side);
            Log("installed");
        }

        // ---------- v1.13.22: sieges ----------
        // Log 06.12 (Selanik siege, 23:47): the same battle placed 4 enemy cannons on one PC and 12 on the other.
        // In a siege Co-op's SiegeMachineStateReplicator tracks every UsableMachine by MissionObject.Id.Id. Our cannons are
        // created at runtime on each PC separately, so their ids do not match between the PCs, and Co-op never sees their
        // shots (Ballista69.ShootProjectileAux). So in sieges too the cannons now go through our own sync:
        //  * Ballista69 objects are removed from Co-op's machine cache (Co-op's own siege engines are not touched);
        //  * our owned/mirror cannon ids are ADDED to Co-op's claim sets (never replacing Co-op's own claims), and an id
        //    that belongs to one of Co-op's siege machines is never added.
        private static Type _replType;
        private static FieldInfo _fReplMachines, _fReplById, _fGateLocal, _fGateRemote;
        private static readonly HashSet<int> _sOwnIds = new HashSet<int>();
        private static readonly HashSet<int> _sMirrorIds = new HashSet<int>();
        private static object _lastRepl;
        private static int _cacheLogs, _clashLogs;
        internal static bool SiegeSyncOn;

        private static void InstallSiegePatches()
        {
            try
            {
                const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
                _replType = typeof(CoopBattleController).Assembly.GetType("Missions.Battles.SiegeMachineStateReplicator", false);
                _fReplMachines = _replType?.GetField("machines", I);
                _fReplById = _replType?.GetField("machinesById", I);
                _fGateLocal = typeof(SiegeMissionAuthorityGate).GetField("locallyClaimedMachines", S);
                _fGateRemote = typeof(SiegeMissionAuthorityGate).GetField("remotelyClaimedMachines", S);
                MethodInfo refresh = _replType?.GetMethod("RefreshMachineCache", I);
                MethodInfo push = _replType?.GetMethod("PushClaimsToGate", I);
                if (refresh == null || push == null || _fReplMachines == null || _fReplById == null || _fGateLocal == null || _fGateRemote == null)
                {
                    Log("siege patches: members not found (replicator=" + (_replType != null) + " refresh=" + (refresh != null) + " push=" + (push != null) +
                        " machines=" + (_fReplMachines != null && _fReplById != null) + " gate=" + (_fGateLocal != null && _fGateRemote != null) + ") - cannon sync stays off in sieges");
                    return;
                }
                var h = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.siegecannons");
                h.Patch(refresh, postfix: typeof(CannonSync).GetMethod(nameof(RefreshCachePostfix), BindingFlags.NonPublic | BindingFlags.Static));
                h.Patch(push, postfix: typeof(CannonSync).GetMethod(nameof(PushClaimsPostfix), BindingFlags.NonPublic | BindingFlags.Static));
                SiegeSyncOn = true;
                Log("siege patches installed (cannons leave Co-op's siege machine cache, own claims are merged)");
            }
            catch (Exception e) { Log("siege patch error: " + e.Message); }
        }

        // Co-op rebuilds its machine cache whenever the number of mission objects changes; take our cannons out again.
        private static void RefreshCachePostfix(object __instance)
        {
            try
            {
                _lastRepl = __instance;
                if (_ballistaType == null) return;
                var list = _fReplMachines.GetValue(__instance) as List<UsableMachine>;
                var byId = _fReplById.GetValue(__instance) as Dictionary<int, UsableMachine>;
                if (list == null || byId == null) return;
                int removed = list.RemoveAll(m => m != null && _ballistaType.IsInstanceOfType(m));
                if (removed == 0) return;
                var keys = new List<int>();
                foreach (var kv in byId) if (kv.Value != null && _ballistaType.IsInstanceOfType(kv.Value)) keys.Add(kv.Key);
                foreach (int k in keys)
                {
                    byId.Remove(k);
                    foreach (var m in list) if (m != null && m.Id.Id == k) { byId[k] = m; break; }   // a Co-op machine with the same id
                }
                if (_cacheLogs++ < 6) Log("siege: " + removed + " cannon(s) kept out of Co-op's siege machine sync (" + list.Count + " Co-op machines)");
            }
            catch (Exception e) { if (_cacheLogs++ < 8) Log("siege cache postfix error: " + e.Message); }
        }

        private static void PushClaimsPostfix() { MergeClaims(); }

        internal static void MergeClaims()
        {
            try
            {
                if (_sOwnIds.Count == 0 && _sMirrorIds.Count == 0) return;
                var curLocal = _fGateLocal.GetValue(null) as HashSet<int> ?? new HashSet<int>();
                var curRemote = _fGateRemote.GetValue(null) as HashSet<int> ?? new HashSet<int>();
                Dictionary<int, UsableMachine> coop = null;
                if (_lastRepl != null) coop = _fReplById.GetValue(_lastRepl) as Dictionary<int, UsableMachine>;
                bool ok = true;
                foreach (int id in _sOwnIds) if ((coop == null || !coop.ContainsKey(id)) && (!curLocal.Contains(id) || curRemote.Contains(id))) { ok = false; break; }
                if (ok) foreach (int id in _sMirrorIds) if ((coop == null || !coop.ContainsKey(id)) && (curLocal.Contains(id) || !curRemote.Contains(id))) { ok = false; break; }
                if (ok) return;
                var local = new HashSet<int>(curLocal);
                var remote = new HashSet<int>(curRemote);
                foreach (int id in _sOwnIds)
                {
                    if (coop != null && coop.ContainsKey(id)) { if (_clashLogs++ < 5) Log("siege: own cannon id " + id + " is also a Co-op siege machine id, left to Co-op"); continue; }
                    local.Add(id); remote.Remove(id);
                }
                foreach (int id in _sMirrorIds)
                {
                    if (coop != null && coop.ContainsKey(id)) { if (_clashLogs++ < 5) Log("siege: mirror cannon id " + id + " is also a Co-op siege machine id, left to Co-op"); continue; }
                    remote.Add(id); local.Remove(id);
                }
                SiegeMissionAuthorityGate.SetClaimedMachines(local, remote);
            }
            catch (Exception e) { if (_clashLogs++ < 8) Log("siege claim merge error: " + e.Message); }
        }

        [ThreadStatic] private static RangedSiegeWeapon _capturing;
        private static int _shotLogs;
        private static FieldInfo _fEnemyDeployed;
        private static bool _deferEnemyPlace;
        private static int _deferLogs, _invalidMsgLogs;

        private static void ShootPrefix(object __instance) { _capturing = __instance as RangedSiegeWeapon; }
        private static void ShootPostfix() { _capturing = null; }
        private static Exception ShootFinalizer(Exception __exception) { _capturing = null; return __exception; }

        private static void AddMissilePostfix(Agent shooterAgent, MissionWeapon missileWeapon, Vec3 position, Vec3 direction, Mat3 orientation, float baseSpeed, float speed)
        {
            RangedSiegeWeapon w = _capturing;
            if (w == null) return;
            _capturing = null;
            try { _active?.SendFire(w, shooterAgent, position, direction, orientation, baseSpeed, speed, missileWeapon.Item); }
            catch (Exception e) { Log("cannon shot send error: " + e.Message); }
        }

        // True when this mission already has a Co-op battle session (instance + our controller id).
        private static bool IsBattleSessionReady()
        {
            try
            {
                Mission m = Mission.Current;
                if (m == null) return false;
                CoopBattleController c = m.GetMissionBehavior<CoopBattleController>();
                if (c == null) return false;
                IBattleSession s = c.Session;
                return s != null && s.HasInstance && s.InstanceId != null && s.OwnControllerId != null;
            }
            catch { return false; }
        }

        private static void EnemyPlaceTickPostfix(object __instance)
        {
            if (!_deferEnemyPlace || _fEnemyDeployed == null || __instance == null) return;
            _deferEnemyPlace = false;
            try
            {
                _fEnemyDeployed.SetValue(__instance, false);
                if (_deferLogs++ < 8) Log("enemy cannon deploy flag cleared — will retry when Co-op session is ready");
            }
            catch (Exception e) { Log("enemy deploy reset error: " + e.Message); }
        }

        private static bool IsValidState(EoeCannonState s)
        {
            if (s == null || string.IsNullOrEmpty(s.InstanceId) || string.IsNullOrEmpty(s.Owner)) return false;
            if (s.Seq < 1 || s.Seq > 100000) return false;
            if (s.Frame == null || s.Frame.Length != 12 || !AllFinite(s.Frame)) return false;
            if (s.Side < -1 || s.Side > 2) return false;
            if (!string.IsNullOrEmpty(s.Prefab) && !string.Equals(s.Prefab, Prefab, StringComparison.Ordinal)) return false;
            if (float.IsNaN(s.Direction) || float.IsInfinity(s.Direction) || float.IsNaN(s.ReleaseAngle) || float.IsInfinity(s.ReleaseAngle)) return false;
            return true;
        }

        private static bool IsValidFired(EoeCannonFired f)
        {
            if (f == null || string.IsNullOrEmpty(f.InstanceId) || string.IsNullOrEmpty(f.Owner)) return false;
            if (f.Seq < 1 || f.Seq > 100000) return false;
            if (f.Position == null || f.Position.Length != 3 || !AllFinite(f.Position)) return false;
            if (f.Direction == null || f.Direction.Length != 3 || !AllFinite(f.Direction)) return false;
            if (f.Orientation != null && (f.Orientation.Length != 9 || !AllFinite(f.Orientation))) return false;
            if (float.IsNaN(f.BaseSpeed) || float.IsInfinity(f.BaseSpeed) || float.IsNaN(f.Speed) || float.IsInfinity(f.Speed)) return false;
            if (f.Speed < 0f || f.Speed > 5000f) return false;
            if (string.IsNullOrEmpty(f.MissileItemId) || f.MissileItemId.Length > 128) return false;
            if (float.IsNaN(f.Drag) || float.IsInfinity(f.Drag) || f.Drag < 0f || f.Drag > 0.05f) return false;
            return true;
        }

        private static bool AllFinite(float[] a)
        {
            for (int i = 0; i < a.Length; i++) if (float.IsNaN(a[i]) || float.IsInfinity(a[i])) return false;
            return true;
        }

        public static void AddTo(Mission mission)
        {
            if (!_installed || _receiver == null) return;
            mission.AddMissionBehavior(new CannonSyncLogic());
        }

        private static void EnsureNetworkSubscription(IMessageBroker broker)
        {
            if (broker == null || ReferenceEquals(broker, _subscribedBroker)) return;
            if (_subscribedBroker != null)
            {
                try { _subscribedBroker.Unsubscribe<EoeCannonState>(_receiver.OnState); } catch { }
                try { _subscribedBroker.Unsubscribe<EoeCannonFired>(_receiver.OnFired); } catch { }
                try { _subscribedBroker.Unsubscribe<EoeModHello>(_receiver.OnHello); } catch { }
            }
            broker.Subscribe<EoeCannonState>(_receiver.OnState);
            broker.Subscribe<EoeCannonFired>(_receiver.OnFired);
            broker.Subscribe<EoeModHello>(_receiver.OnHello);
            _subscribedBroker = broker;
            Log("subscribed to battle messages");
        }

        // ---------- current battle state ----------
        private static CannonSyncLogic _active;           // set while a Co-op field battle is running

        private sealed class Receiver
        {
            internal readonly ConcurrentQueue<IMessage> Incoming = new ConcurrentQueue<IMessage>();
            internal readonly ConcurrentQueue<EoeModHello> Hellos = new ConcurrentQueue<EoeModHello>();
            public void OnHello(MessagePayload<EoeModHello> p)
            {
                var h = p?.What;
                if (h == null || string.IsNullOrEmpty(h.Owner) || h.Owner.Length > 128
                    || (h.Version != null && h.Version.Length > 64) || (h.SettingsHash != null && h.SettingsHash.Length > 64)) return;
                if (Hellos.Count < 64) Hellos.Enqueue(h);
            }
            public void OnState(MessagePayload<EoeCannonState> p)
            {
                if (p?.What == null) return;
                if (!IsValidState(p.What)) { if (_invalidMsgLogs++ < 8) Log("dropped invalid EoeCannonState"); return; }
                Incoming.Enqueue(p.What);
            }
            public void OnFired(MessagePayload<EoeCannonFired> p)
            {
                if (p?.What == null) return;
                if (!IsValidFired(p.What)) { if (_invalidMsgLogs++ < 8) Log("dropped invalid EoeCannonFired"); return; }
                Incoming.Enqueue(p.What);
            }
            public void OnLocalFire(MessagePayload<SiegeWeaponFired> p)
            {
                try { _active?.HandleLocalFire(p?.What); }
                catch (Exception e) { Log("local fire error: " + e.Message); }
            }
        }

        private sealed class Owned
        {
            public RangedSiegeWeapon W;
            public int Seq;
            public float[] LastFrame;
            public float LastDir, LastRel;
            public bool LastDestroyed;
            public float LastSent = -100f;
            // v1.13.42: crew=NO recovery (11.12 session: users=0/1, PilotAgent null → gun never fires)
            public float CrewlessSince = -1f;
            public int RecrewAttempts;
            public float LastRecrewTry = -100f;
        }

        private sealed class Mirror
        {
            public RangedSiegeWeapon W;
            public string Owner;
            public int Seq;
        }

        // Enemy cannons (MissionBallista3.PlaceAllBallistas with allyside=false) only if this client controls
        // at least one artillery agent of that formation.
        // v1.13.41 (Coodsz): also wait until the Co-op battle session exists, otherwise both PCs can place enemy guns.
        private static bool PlaceAllPrefix(object __instance, bool allyside, int explicitspawncount)
        {
            try
            {
                Log("PlaceAllBallistas called: allyside=" + allyside + " spawnCount=" + explicitspawncount + " (sync active=" + (_active != null) + " session=" + IsBattleSessionReady() + ")");
                if (allyside) return true;
                if (!IsBattleSessionReady())
                {
                    _deferEnemyPlace = true;
                    if (_deferLogs++ < 8) Log("enemy cannons deferred: Co-op battle session not ready yet");
                    return false;
                }
                if (_fEnemyFormation == null) return true;
                var formation = _fEnemyFormation.GetValue(__instance) as Formation;
                INetworkAgentRegistry reg = null;
                if (formation == null || !ContainerProvider.TryResolve<INetworkAgentRegistry>(out reg) || reg == null) return true;
                int local = formation.GetCountOfUnitsWithCondition(a =>
                    a != null && a.Character != null && a.Character.StringId.StartsWith("artillery_") && reg.IsLocallyControlled(a));
                if (local > 0) return true;
                Log("enemy cannons not created here: their artillery is controlled by another player (they come as mirrors)");
                return false;
            }
            catch (Exception e) { Log("PlaceAll prefix error: " + e.Message); return true; }
        }

        internal sealed class CannonSyncLogic : MissionLogic
        {
            private CoopBattleController _controller;
            private IBattleNetwork _network;
            private IBattleSession _session;
            private bool _isField;
            private bool _announced;
            private float _scanTimer;
            private int _nextSeq;
            private readonly Dictionary<RangedSiegeWeapon, Owned> _owned = new Dictionary<RangedSiegeWeapon, Owned>();
            private readonly Dictionary<string, Mirror> _mirrors = new Dictionary<string, Mirror>();      // owner|seq
            private readonly HashSet<RangedSiegeWeapon> _mirrorSet = new HashSet<RangedSiegeWeapon>();
            private readonly List<KeyValuePair<float, EoeCannonFired>> _pendingFires = new List<KeyValuePair<float, EoeCannonFired>>();
            private int _fireSoundId = -2;
            private bool _claimsDirty = true;
            private bool _gaveUp;
            private float _claimTimer;
            private bool _errorReported;

            private static string Key(string owner, int seq) { return owner + "|" + seq; }

            // ---------- v1.13.25: cannons for AI-led teams ----------
            // Verified in BattleArtilleryReworked.MissionBallista3.OnMissionTick: own cannons are only created when the
            // player presses the deploy key (PlayerTeam), enemy cannons automatically only for PlayerEnemyTeam. Every other
            // team - an allied lord's/king's army that fights beside us, a second enemy team, or our own team when an AI
            // lord is the general - never gets cannons although it brings "artillery_" troops (07.12 22:00 log: allied team
            // 290 men / 22 artillery, 22:24: 367 men / 20 artillery, no cannon). Here those teams get cannons the same way
            // MissionBallista3.BallistaCreate makes them (prefab ballista3_a, side, forced use, range) and their artillery
            // formation is sent to crew them. Only the PC that controls that formation's artillery men creates them; the
            // other player gets them as mirrors through the normal cannon sync (no duplicates).
            private bool _autoDone;
            private float _autoTimer;
            private int _autoTries;
            private readonly HashSet<Team> _autoTeams = new HashSet<Team>();
            private static FieldInfo _fAllowedRange, _fTagColor, _fEachMax;
            private static PropertyInfo _pSearchRange;
            private static MethodInfo _mChangeSide;

            private void AutoArtillery()
            {
                if (++_autoTries > 15) { _autoDone = true; return; }      // first ~30 s of the battle only
                try
                {
                    Mission m = Mission;
                    INetworkAgentRegistry reg = null;
                    if (!ContainerProvider.TryResolve<INetworkAgentRegistry>(out reg) || reg == null) return;
                    object mb3 = null;
                    foreach (var b in m.MissionBehaviors) if (_mb3Type != null && _mb3Type.IsInstanceOfType(b)) { mb3 = b; break; }
                    if (mb3 == null) { _autoDone = true; return; }
                    const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                    if (_fAllowedRange == null)
                    {
                        _fAllowedRange = _ballistaType.GetField("ballistaAllowedRange", I);
                        _fTagColor = _ballistaType.GetField("wptag_color", I);
                        _mChangeSide = _ballistaType.GetMethod("ChangeSide", I);
                        _pSearchRange = _mb3Type.GetProperty("AllowTargetSearchRange", I);
                        _fEachMax = _mb3Type.GetField("EachSideMaxBallistas", I);
                    }
                    float range = _pSearchRange != null ? (float)_pSearchRange.GetValue(mb3, null) : 230f;
                    int maxB = _fEachMax != null ? (int)_fEachMax.GetValue(mb3) : 4; if (maxB <= 0) maxB = 4;
                    foreach (Team t in m.Teams)
                    {
                        if (t == null || t.Side == BattleSideEnum.None || _autoTeams.Contains(t) || t.ActiveAgents.Count == 0) continue;
                        if (t == m.PlayerEnemyTeam) continue;                           // the mod places these itself
                        if (t == m.PlayerTeam && (t.IsPlayerGeneral || t.GeneralAgent == null || t.GeneralAgent == Agent.Main || t.GeneralAgent.IsPlayerControlled)) continue;   // the player places his own (deploy key) unless an AI lord commands
                        Formation arty = null; int artyCount = 0, local = 0;
                        foreach (Formation f in t.FormationsIncludingEmpty)
                        {
                            if (f == null || f.CountOfUnits == 0) continue;
                            int c = f.GetCountOfUnitsWithCondition(a => a.Character != null && a.Character.StringId.StartsWith("artillery_"));
                            if (c > artyCount) { artyCount = c; arty = f; }
                        }
                        if (arty == null || artyCount < 3) { _autoTeams.Add(t); continue; }
                        local = arty.GetCountOfUnitsWithCondition(a => a.Character != null && a.Character.StringId.StartsWith("artillery_") && reg.IsLocallyControlled(a));
                        if (local == 0) continue;                                       // another PC controls them: it places the guns (try again later)
                        _autoTeams.Add(t);
                        // already has guns of its side near the artillery (e.g. placed by the player)?
                        Vec2 ap = arty.CurrentPosition;
                        bool has = false;
                        foreach (var mo in m.MissionObjects) { var w = mo as RangedSiegeWeapon; if (w != null && _ballistaType.IsInstanceOfType(w) && w.Side == t.Side && w.GameEntity.GlobalPosition.AsVec2.Distance(ap) < 60f) { has = true; break; } }
                        if (has) { Log("auto artillery: team side=" + t.Side + " already has cannons, skipped"); continue; }
                        int n = Math.Min(maxB, Math.Max(1, artyCount / 4));
                        // v1.13.29: every lord of the army brings his own guns (same rule as for the player's side)
                        int perLord = SubModule.CannonsForFormation(arty, maxB, out string lordDetail);
                        if (perLord > 0) { n = perLord; Log("auto artillery: cannons per lord [" + lordDetail + "] -> " + n); }
                        Vec2 enemy = Vec2.Zero; int ec = 0;
                        foreach (Team e in m.Teams) if (e != null && e.IsEnemyOf(t) && e.ActiveAgents.Count > 0) { enemy += e.GetAveragePosition() * e.ActiveAgents.Count; ec += e.ActiveAgents.Count; }
                        Vec2 dir = ec > 0 ? (enemy * (1f / ec) - ap) : new Vec2(0f, 1f);
                        if (dir.LengthSquared < 0.01f) dir = new Vec2(0f, 1f);
                        dir.Normalize();
                        Vec3 fwd = new Vec3(dir, 0f, -1f);
                        Mat3 rot = Mat3.CreateMat3WithForward(in fwd);
                        Vec2 side = new Vec2(dir.y, -dir.x);
                        const float gap = 6f;
                        int made = 0;
                        for (int i = 0; i < n; i++)
                        {
                            Vec2 p = ap + dir * 8f + side * ((i - (n - 1) * 0.5f) * gap);
                            var frame = new MatrixFrame(rot, new Vec3(p, m.Scene.GetTerrainHeight(p, true), -1f));
                            Vec3 up = Vec3.Up;
                            frame.Rotate((float)Math.PI, in up);                           // same as BallistaCreate (prefab faces backwards)
                            var w = m.CreateMissionObjectFromPrefab("ballista3_a", frame, false, 0f, _ => { }) as RangedSiegeWeapon;
                            if (w == null) continue;
                            try
                            {
                                w.Focus = (RangedSiegeWeapon.FiringFocus)0;
                                _fAllowedRange?.SetValue(w, range);
                                if (_fTagColor != null) _fTagColor.SetValue(w, Colors.White);
                                var tagField = _ballistaType.GetField("wptag"); tagField?.SetValue(w, "Bombard " + (i + 1));
                                _mChangeSide?.Invoke(w, new object[] { t.Side });
                                ((SiegeWeapon)w).SetForcedUse(true);
                                arty.StartUsingMachine(w, true);
                            }
                            catch (Exception e) { Log("auto artillery setup error: " + e.Message); }
                            made++;
                        }
                        Log("auto artillery: team side=" + t.Side + (t == m.PlayerTeam ? " (our team, AI general)" : t.IsEnemyOf(m.PlayerTeam) ? " (enemy ally)" : " (allied army)") +
                            " artillery men=" + artyCount + " (" + local + " here) -> " + made + " cannons");
                    }
                }
                catch (Exception e) { if (_autoTries < 3) Log("auto artillery error: " + e.Message); }
            }

            internal bool IsMirror(MissionObject o)
            {
                if (o == null) return false;
                var w = o as RangedSiegeWeapon;
                if (w != null && _mirrorSet.Contains(w)) return true;
                try
                {
                    var root = o.GameEntity.Root;
                    foreach (var mw in _mirrorSet) if (mw != null && mw.GameEntity.Root == root) return true;
                }
                catch { }
                return false;
            }
            private bool _artyLogged;

            // v1.13.5 diagnostics: MissionBallista3 only places enemy cannons when an enemy formation has "artillery_"
            // units during deployment (and, with RestrictedFormationSize, fewer than 17 of them).
            private void LogArtillery()
            {
                try
                {
                    foreach (Team t in Mission.Teams)
                    {
                        if (t == null || t.Side == BattleSideEnum.None) continue;
                        int total = 0; var parts = new List<string>();
                        foreach (Formation f in t.FormationsIncludingEmpty)
                        {
                            int c = f.GetCountOfUnitsWithCondition(a => a.Character != null && a.Character.StringId.StartsWith("artillery_"));
                            if (c > 0) { total += c; parts.Add(f.FormationIndex + ":" + c + "/" + f.CountOfUnits); }
                        }
                        Log("artillery units team side=" + t.Side + (t == Mission.PlayerTeam ? " (player)" : t == Mission.PlayerEnemyTeam ? " (enemy)" : "") +
                            " agents=" + t.ActiveAgents.Count + " artillery=" + total + " formations=[" + string.Join(",", parts) + "]");
                    }
                    object mb3 = null;
                    foreach (var b in Mission.MissionBehaviors) if (_mb3Type != null && _mb3Type.IsInstanceOfType(b)) { mb3 = b; break; }
                    if (mb3 != null)
                    {
                        const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                        Func<string, string> v = n => { var fi = _mb3Type.GetField(n, I); return fi == null ? "?" : (fi.GetValue(mb3)?.ToString() ?? "null"); };
                        Log("MissionBallista3: RestrictedFormationSize=" + v("RestrictedFormationSize") + " EnemyBallistaFormationSet=" + v("EnemyBallistaFormationSet") +
                            " EnemyAllBallistaDeployed=" + v("EnemyAllBallistaDeployed") + " EnemySideMaxBallistas=" + v("EnemySideMaxBallistas") + " TeamAIType=" + Mission.MissionTeamAIType);
                    }
                }
                catch (Exception e) { Log("artillery diagnostics error: " + e.Message); }
            }

            private bool Ready()
            {
                if (_session != null) return _session.HasInstance && _session.InstanceId != null && _session.OwnControllerId != null;
                Mission m = Mission;
                if (m == null || _gaveUp) return false;
                _controller = m.GetMissionBehavior<CoopBattleController>();
                if (_controller == null)
                {
                    if (m.CurrentTime > 30f) _gaveUp = true;   // not a Co-op battle (e.g. tournament, scene, single player)
                    return false;
                }
                _sOwnIds.Clear(); _sMirrorIds.Clear(); _cacheLogs = 0; _clashLogs = 0;
                if (m.IsNavalBattle || m.IsNavalRaidBattle) { _gaveUp = true; Log("naval battle: cannon sync off"); return false; }   // v1.13.39
                _isField = !m.IsSiegeBattle;
                if (!_isField) Log(SiegeSyncOn ? "siege battle: cannon sync on (Co-op's own siege engines untouched)"
                                               : "siege battle: siege patches missing, cannon sync off");
                _network = _fNetwork.GetValue(_controller) as IBattleNetwork;
                EnsureNetworkSubscription(_fBroker.GetValue(_controller) as IMessageBroker);
                _session = _controller.Session;
                return _session != null && _session.HasInstance && _session.InstanceId != null && _session.OwnControllerId != null;
            }

            public override void OnMissionTick(float dt)
            {
                try
                {
                    if (!Ready()) { DrainDiscard(); return; }
                    try { TickModHello(dt); } catch (Exception he) { if (_helloErr++ < 3) Log("mod hello error: " + he.Message); }
                    if ((!_isField && !SiegeSyncOn) || _network == null) { DrainDiscard(); return; }
                    _active = this;
                    if (!_announced) { _announced = true; Log("active in " + (_isField ? "field" : "siege") + " battle " +_session.InstanceId + " as " + _session.OwnControllerId + " (host=" + _session.IsLocalHost + ")"); }
                    if (!_artyLogged && Mission.CurrentTime > 6f) { _artyLogged = true; LogArtillery(); }
                    DrainIncoming();
                    if (_isField && !_autoDone && Mission.CurrentTime > 3f) { _autoTimer -= dt; if (_autoTimer <= 0f) { _autoTimer = 2f; AutoArtillery(); } }
                    _scanTimer -= dt;
                    if (_scanTimer <= 0f) { _scanTimer = 0.25f; ScanOwned(); SendOwnedStates(false); }
                    FlushPendingFires();
                    _diagTimer -= dt;
                    if (_diagTimer <= 0f && _diagLines < 60) { _diagTimer = 5f; DiagnoseCannons(); }
                    _crewTimer -= dt;
                    if (_crewTimer <= 0f && _crewLines < 60) { _crewTimer = 5f; DiagnoseCrews(); }
                    // v1.13.42: re-assign AI crew on owned/simulated guns that stay PilotAgent=null (no Co-op DLL touch)
                    _recrewTimer -= dt;
                    if (_recrewTimer <= 0f) { _recrewTimer = 3f; TryRecrewOwned(); }
                    _claimTimer -= dt;
                    if (_claimsDirty || _claimTimer <= 0f) { _claimsDirty = false; _claimTimer = 1f; PushClaims(); }
                }
                catch (Exception e)
                {
                    if (!_errorReported) { _errorReported = true; Log("tick error: " + e); }
                }
            }

            // v1.13.14 diagnostics: every 5 s, where every own cannon and every mirror (the other player's cannon) is and
            // whether the mirror is visible / disabled. Own positions on one PC and mirror positions on the other must match.
            private float _diagTimer = 5f;
            private int _diagLines;
            private int _fireLogs;
            private void DiagnoseCannons()
            {
                Agent main = Agent.Main;
                foreach (var o in _owned.Values)
                {
                    if (o.W == null) continue;
                    Vec3 p = o.W.GameEntity.GlobalPosition;
                    Log("diag own #" + o.Seq + " side=" + o.W.Side + " pos=(" + p.x.ToString("F1") + ", " + p.y.ToString("F1") + ", " + p.z.ToString("F1") + ")" +
                        (main != null ? " distToMe=" + main.Position.Distance(p).ToString("F0") : "") + " destroyed=" + o.W.IsDestroyed);
                    _diagLines++;
                }
                foreach (var mi in _mirrors.Values)
                {
                    var w = mi.W;
                    if (w == null) { Log("diag mirror " + mi.Owner + " #" + mi.Seq + ": object is null"); _diagLines++; continue; }
                    var e = w.GameEntity;
                    if (!e.IsValid) { Log("diag mirror " + mi.Owner + " #" + mi.Seq + ": entity not valid"); _diagLines++; continue; }
                    MatrixFrame f = e.GetGlobalFrame();
                    Vec3 p = f.origin;
                    Log("diag mirror " + mi.Owner + " #" + mi.Seq + " side=" + w.Side + " pos=(" + p.x.ToString("F1") + ", " + p.y.ToString("F1") + ", " + p.z.ToString("F1") + ")" +
                        (main != null ? " distToMe=" + main.Position.Distance(p).ToString("F0") : "") +
                        " visible=" + e.IsVisibleIncludeParents() + " visFlags=" + e.EntityVisibilityFlags +
                        " scale=" + f.rotation.s.Length.ToString("F2") + "/" + f.rotation.f.Length.ToString("F2") + "/" + f.rotation.u.Length.ToString("F2") +
                        " disabled=" + w.IsDisabled + " deactivated=" + w.IsDeactivated + " destroyed=" + w.IsDestroyed +
                        " terrainZ=" + Mission.Scene.GetTerrainHeight(p.AsVec2, true).ToString("F1"));
                    _diagLines++;
                }
                if (_diagLines >= 60) Log("diag: log limit reached");
            }

            // v1.13.38: centre of the other player's cannons on a side (used to face our guns while his troops are not on
            // the field yet, see SubModule.FixFacing).
            internal Vec2? MirrorCentre(BattleSideEnum side)
            {
                Vec2 sum = Vec2.Zero; int n = 0;
                foreach (var mi in _mirrors.Values)
                {
                    var w = mi.W;
                    if (w == null || w.IsDestroyed || w.Side != side) continue;
                    var e = w.GameEntity; if (!e.IsValid) continue;
                    sum += e.GlobalPosition.AsVec2; n++;
                }
                return n > 0 ? sum * (1f / n) : (Vec2?)null;
            }

            // v1.13.38 diagnostics: 08.12 player-vs-player battles: the own guns never asked for a target (no
            // "cannon target" line in 3 battles; vs the AI there are dozens). Every 5 s in the battle phase, for each own
            // gun: crew, state, moving, firing order, Co-op simulation, nearest enemy and how far it is off the gun's line.
            private float _crewTimer = 5f;
            private int _crewLines;
            private float _recrewTimer = 3f;
            private static PropertyInfo _pIsMoving;
            private void DiagnoseCrews()
            {
                if (Mission.Mode != MissionMode.Battle || _owned.Count == 0) return;
                if (_pIsMoving == null && _ballistaType != null) _pIsMoving = _ballistaType.GetProperty("isMoving", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Team mine = Mission.PlayerTeam;
                int enemies = 0;
                foreach (Team t in Mission.Teams) if (t != null && mine != null && t.IsEnemyOf(mine)) enemies += t.ActiveAgents.Count;
                foreach (var o in _owned.Values)
                {
                    var w = o.W;
                    if (w == null || w.IsDestroyed) continue;
                    Agent pilot = w.PilotAgent;
                    Formation pf = pilot?.Formation;
                    int users = 0; foreach (var sp in w.StandingPoints) if (sp != null && sp.HasUser) users++;
                    MatrixFrame f = w.GameEntity.GetGlobalFrame();
                    Vec2 facing = -f.rotation.f.AsVec2; facing.Normalize();
                    Vec2 mz = w.GameEntity.GlobalPosition.AsVec2;
                    Agent near = null; float nd = float.MaxValue;
                    foreach (Agent a in Mission.Agents)
                    {
                        if (a == null || !a.IsActive() || !a.IsHuman || a.Team == null || mine == null || !a.Team.IsEnemyOf(w.PilotAgent?.Team ?? mine)) continue;
                        float d = a.Position.AsVec2.Distance(mz);
                        if (d < nd) { nd = d; near = a; }
                    }
                    string nearInfo = "none";
                    if (near != null)
                    {
                        Vec2 to = near.Position.AsVec2 - mz; to.Normalize();
                        float ang = (float)(Math.Acos(Math.Max(-1f, Math.Min(1f, Vec2.DotProduct(facing, to)))) * 180.0 / Math.PI);
                        nearInfo = nd.ToString("F0") + " m, " + ang.ToString("F0") + " deg off the gun line";
                    }
                    object mv = null; try { mv = _pIsMoving?.GetValue(w, null); } catch { }
                    bool sim = false; try { sim = SiegeMissionAuthorityGate.IsMachineSimulatedLocally(w.Id.Id); } catch { }
                    Log("crew diag own #" + o.Seq + " crew=" + (pilot != null ? "yes" : "NO") + " users=" + users + "/" + w.StandingPoints.Count +
                        " state=" + w.State + " moving=" + (mv ?? "?") + " ai=" + (w.Ai != null ? w.Ai.GetType().Name : "none") +
                        " firing=" + (pf != null ? pf.FiringOrder.OrderType.ToString() : "?") + " formationDeployment=" + (pf != null ? pf.IsDeployment.ToString() : "?") +
                        " simulatedHere=" + sim + " enemiesOnField=" + enemies + " nearestEnemy=" + nearInfo);
                    _crewLines++;
                }
                if (_crewLines >= 60) Log("crew diag: log limit reached");
            }

            // v1.13.42 — 11.12 evidence: crew=NO users=0/1 on owned FieldBallista3 while simulatedHere=True → silent gun.
            // Safe recovery (no Co-op DLL): re-assert ForcedUse + StartUsingMachine on a local artillery_ formation
            // of the same side after the gun has been crewless for ~6 s. Cap attempts so we do not spam AI.
            private void TryRecrewOwned()
            {
                if (Mission.Mode != MissionMode.Battle || _owned.Count == 0) return;
                float now = Mission.CurrentTime;
                INetworkAgentRegistry reg = null;
                bool hasReg = ContainerProvider.TryResolve<INetworkAgentRegistry>(out reg) && reg != null;
                foreach (var o in _owned.Values)
                {
                    var w = o.W;
                    if (w == null || w.IsDestroyed) continue;
                    bool sim = false;
                    try { sim = SiegeMissionAuthorityGate.IsMachineSimulatedLocally(w.Id.Id); } catch { }
                    if (!sim) continue;
                    Agent pilot = w.PilotAgent;
                    int users = 0;
                    foreach (var sp in w.StandingPoints) if (sp != null && sp.HasUser) users++;
                    if (pilot != null || users > 0)
                    {
                        o.CrewlessSince = -1f;
                        continue;
                    }
                    if (o.CrewlessSince < 0f) o.CrewlessSince = now;
                    if (now - o.CrewlessSince < 6f) continue;
                    if (o.RecrewAttempts >= 4) continue;
                    if (now - o.LastRecrewTry < 8f) continue;
                    o.LastRecrewTry = now;
                    o.RecrewAttempts++;
                    try
                    {
                        ((SiegeWeapon)w).SetForcedUse(true);
                        Formation arty = FindLocalArtilleryFormation(w.Side, hasReg ? reg : null);
                        if (arty == null)
                        {
                            Log("recrew own #" + o.Seq + " attempt " + o.RecrewAttempts + ": no local artillery_ formation (side " + w.Side + ")");
                            continue;
                        }
                        arty.StartUsingMachine(w, true);
                        Log("recrew own #" + o.Seq + " attempt " + o.RecrewAttempts + ": ForcedUse+StartUsingMachine via formation (units=" + arty.CountOfUnits + ")");
                    }
                    catch (Exception e)
                    {
                        Log("recrew own #" + o.Seq + " error: " + e.Message);
                    }
                }
            }

            private static Formation FindLocalArtilleryFormation(BattleSideEnum side, INetworkAgentRegistry reg)
            {
                Mission m = Mission.Current;
                if (m == null) return null;
                Formation best = null;
                int bestLocal = 0;
                foreach (Team t in m.Teams)
                {
                    if (t == null || t.Side != side) continue;
                    foreach (Formation f in t.FormationsIncludingEmpty)
                    {
                        if (f == null || f.CountOfUnits == 0) continue;
                        int arty = f.GetCountOfUnitsWithCondition(a =>
                            a != null && a.Character != null && a.Character.StringId.StartsWith("artillery_"));
                        if (arty == 0) continue;
                        int local = reg == null ? arty : f.GetCountOfUnitsWithCondition(a =>
                            a != null && a.Character != null && a.Character.StringId.StartsWith("artillery_") && reg.IsLocallyControlled(a));
                        if (local == 0) continue;
                        if (local > bestLocal) { bestLocal = local; best = f; }
                    }
                }
                return best;
            }

            // ----- v1.13.58 (Coodsz 7): version / settings check between the players -----
            private float _helloTimer;
            private int _helloSent, _helloErr;
            private bool _helloNoneLogged;
            private readonly HashSet<string> _helloSeen = new HashSet<string>();

            private void TickModHello(float dt)
            {
                if (_network == null || _session == null) return;
                _helloTimer -= dt;
                if (_helloTimer <= 0f && _helloSent < 8)          // first ~2 min of the battle, so late joiners also get it
                {
                    _helloTimer = 15f;
                    _helloSent++;
                    _network.SendAll(new EoeModHello
                    {
                        InstanceId = _session.InstanceId, Owner = _session.OwnControllerId,
                        Version = SubModule.ModVersion, SettingsHash = SubModule.SettingsHash, Drag = SubModule.CannonBallDrag
                    });
                    if (_helloSent == 1) Log("mod hello sent: " + SubModule.ModVersion + " settings " + SubModule.SettingsHash);
                }
                int n = 0;
                while (n++ < 16 && _receiver.Hellos.TryDequeue(out EoeModHello h))
                {
                    if (h.InstanceId != _session.InstanceId || h.Owner == _session.OwnControllerId) continue;
                    if (!_helloSeen.Add(h.Owner)) continue;
                    bool sameVer = string.Equals(h.Version, SubModule.ModVersion, StringComparison.Ordinal);
                    bool sameSet = string.Equals(h.SettingsHash, SubModule.SettingsHash, StringComparison.Ordinal);
                    Log("mod check with " + h.Owner + ": their " + h.Version + " settings " + h.SettingsHash + " | ours " + SubModule.ModVersion +
                        " settings " + SubModule.SettingsHash + " -> " + (sameVer && sameSet ? "SAME" : "DIFFERENT" + (sameVer ? "" : " VERSION") + (sameSet ? "" : " SETTINGS")));
                    if (!sameVer)
                        ScreenWarn("EOE1700 Co-op: diger oyuncunun mod surumu farkli (" + h.Version + ", sende " + SubModule.ModVersion + "). Toplar/havanlar iki ekranda farkli calisabilir. Ikiniz de ayni Kurulum.exe ile kurun.");
                    else if (!sameSet)
                        ScreenWarn("EOE1700 Co-op: diger oyuncunun ayarlar.txt dosyasi farkli. Top/havan atislari iki ekranda farkli yere dusebilir.");
                }
                if (!_helloNoneLogged && _helloSeen.Count == 0 && Mission.CurrentTime > 60f)
                {
                    _helloNoneLogged = true;
                    Log("mod check: no hello from another player in 60 s (alone in this battle, or the other PC runs an older version)");
                }
            }

            private static void ScreenWarn(string text)
            {
                Log("WARNING " + text);
                try { InformationManager.DisplayMessage(new InformationMessage(text, Color.FromUint(0xFFFFB000))); } catch { }
            }

            private void DrainDiscard()
            {
                // keep messages of the battle that is loading (instance unknown yet); drop very old backlog
                while (_receiver.Incoming.Count > 512 && _receiver.Incoming.TryDequeue(out _)) { }
            }

            public override void OnRemoveBehavior()
            {
                if (ReferenceEquals(_active, this)) _active = null;
                _sOwnIds.Clear(); _sMirrorIds.Clear(); _lastRepl = null;
                base.OnRemoveBehavior();
            }

            // ----- ownership -----
            private void ScanOwned()
            {
                var list = Mission.MissionObjects;
                for (int i = 0; i < list.Count; i++)
                {
                    var w = list[i] as RangedSiegeWeapon;
                    if (w == null || !_ballistaType.IsInstanceOfType(w)) continue;
                    if (_owned.ContainsKey(w) || _mirrorSet.Contains(w)) continue;
                    var o = new Owned { W = w, Seq = ++_nextSeq };
                    _owned[w] = o;
                    _claimsDirty = true;
                    Log("own cannon #" + o.Seq + " registered (side " + w.Side + ")");
                }
            }

            private void PushClaims()
            {
                var local = new HashSet<int>();
                foreach (var w in _owned.Keys) local.Add(w.Id.Id);
                var remote = new HashSet<int>();
                foreach (var w in _mirrorSet) remote.Add(w.Id.Id);
                if (_isField) { SiegeMissionAuthorityGate.SetClaimedMachines(local, remote); return; }
                // siege: Co-op has its own claims for its siege engines; only add ours
                _sOwnIds.Clear(); _sOwnIds.UnionWith(local);
                _sMirrorIds.Clear(); _sMirrorIds.UnionWith(remote);
                MergeClaims();
            }

            private void SendOwnedStates(bool force)
            {
                float now = Mission.CurrentTime;
                foreach (var o in _owned.Values)
                {
                    float[] fr = FrameOf(o.W);
                    float dir = (float)_fCurDir.GetValue(o.W);
                    float rel = (float)_fCurRel.GetValue(o.W);
                    bool destroyed = o.W.IsDestroyed;
                    bool changed = o.LastFrame == null || FrameMoved(o.LastFrame, fr) || Math.Abs(dir - o.LastDir) > 0.01f
                                   || Math.Abs(rel - o.LastRel) > 0.01f || destroyed != o.LastDestroyed;
                    if (!force && !changed && now - o.LastSent < 3f) continue;
                    _network.SendAll(new EoeCannonState
                    {
                        InstanceId = _session.InstanceId, Owner = _session.OwnControllerId, Seq = o.Seq, Frame = fr,
                        Side = (int)o.W.Side, Direction = dir, ReleaseAngle = rel, Destroyed = destroyed, Prefab = Prefab
                    });
                    o.LastFrame = fr; o.LastDir = dir; o.LastRel = rel; o.LastDestroyed = destroyed; o.LastSent = now;
                }
            }

            private readonly HashSet<RangedSiegeWeapon> _sentThisFrame = new HashSet<RangedSiegeWeapon>();
            private float _sentFrameTime = -1f;

            internal void HandleLocalFire(SiegeWeaponFired f)
            {
                if (f == null || f.Weapon == null) return;
                SendFire(f.Weapon, f.Shooter, f.Position, f.Direction, f.Orientation, f.BaseSpeed, f.Speed, f.MissileItem);
            }

            internal void SendFire(RangedSiegeWeapon weapon, Agent shooterAgent, Vec3 position, Vec3 direction, Mat3 r, float baseSpeed, float speed, ItemObject item)
            {
                if (weapon == null || !_owned.TryGetValue(weapon, out var o) || _network == null || _session == null) return;
                // never send the same shot twice (if Co-op ever publishes it as well)
                float now = Mission.CurrentTime;
                if (now != _sentFrameTime) { _sentFrameTime = now; _sentThisFrame.Clear(); }
                if (!_sentThisFrame.Add(weapon)) return;
                bool canister = SubModule.WasCanisterShot(weapon);
                SendOwnedStates(true);   // aim right before the shot
                string shooter = null;
                INetworkAgentRegistry reg = null;
                if (shooterAgent != null && ContainerProvider.TryResolve<INetworkAgentRegistry>(out reg) && reg != null && reg.TryGetAgentInfo(shooterAgent, out var info) && info != null)
                    shooter = info.AgentId.ToString();
                _network.SendAll(new EoeCannonFired
                {
                    InstanceId = _session.InstanceId, Owner = _session.OwnControllerId, Seq = o.Seq, ShooterAgentId = shooter,
                    Position = new[] { position.x, position.y, position.z },
                    Direction = new[] { direction.x, direction.y, direction.z },
                    Orientation = new[] { r.s.x, r.s.y, r.s.z, r.f.x, r.f.y, r.f.z, r.u.x, r.u.y, r.u.z },
                    BaseSpeed = baseSpeed, Speed = speed,
                    Drag = SubModule.CannonBallDrag,
                    // v1.13.28: a canister shot has no round ball on the owner's PC; the other PC shows the canister balls only
                    MissileItemId = (canister ? CanisterTag : "") + item?.StringId
                });
                if (_shotLogs++ < 10) Log("own cannon #" + o.Seq + " fired -> sent to the other player (ammo=" + item?.StringId + (canister ? ", CANISTER" : "") + ", shooter id " + (shooter ?? "none") + ")");
            }

            // ----- incoming -----
            private void DrainIncoming()
            {
                int n = 0;
                while (n++ < 256 && _receiver.Incoming.TryDequeue(out IMessage m))
                {
                    if (m is EoeCannonState s) ApplyState(s);
                    else if (m is EoeCannonFired f) { if (!ApplyFire(f)) _pendingFires.Add(new KeyValuePair<float, EoeCannonFired>(Mission.CurrentTime, f)); }
                }
            }

            private bool IsForeign(string instanceId, string owner)
            {
                return instanceId == _session.InstanceId && owner != null && owner != _session.OwnControllerId;
            }

            private void ApplyState(EoeCannonState s)
            {
                if (!IsForeign(s.InstanceId, s.Owner) || s.Frame == null || s.Frame.Length != 12) return;
                string key = Key(s.Owner, s.Seq);
                if (!_mirrors.TryGetValue(key, out Mirror mi) || mi.W == null)
                {
                    mi = CreateMirror(s);
                    if (mi == null) return;
                    _mirrors[key] = mi;
                }
                RangedSiegeWeapon w = mi.W;
                MatrixFrame target = ToFrame(s.Frame);
                MatrixFrame cur = w.GameEntity.GetGlobalFrame();
                if (cur.origin.DistanceSquared(target.origin) > 0.0025f || !SameRotation(cur.rotation, target.rotation))
                    w.GameEntity.SetGlobalFrame(target, true);
                if ((int)w.Side != s.Side) _fDefaultSide.SetValue(w, (BattleSideEnum)s.Side);
                _fCurDir.SetValue(w, s.Direction);
                _fCurRel.SetValue(w, s.ReleaseAngle);
                _mApplyAim.Invoke(w, null);
                if (s.Destroyed && !w.IsDisabled) { w.Deactivate(); w.Disable(); }
            }

            private Mirror CreateMirror(EoeCannonState s)
            {
                MissionObject obj = null;
                obj = Mission.CreateMissionObjectFromPrefab(string.IsNullOrEmpty(s.Prefab) ? Prefab : s.Prefab, ToFrame(s.Frame), false, 0f, _ => { });
                var w = obj as RangedSiegeWeapon;
                if (w == null) { Log("could not create mirror cannon for " + s.Owner + " #" + s.Seq); return null; }
                _mirrorSet.Add(w);
                _claimsDirty = true;
                _fDefaultSide.SetValue(w, (BattleSideEnum)s.Side);
                Log("mirror cannon created for player " + s.Owner + " #" + s.Seq + " (side " + (BattleSideEnum)s.Side + ")");
                return new Mirror { W = w, Owner = s.Owner, Seq = s.Seq };
            }

            private void FlushPendingFires()
            {
                if (_pendingFires.Count == 0) return;
                float now = Mission.CurrentTime;
                for (int i = _pendingFires.Count - 1; i >= 0; i--)
                {
                    var kv = _pendingFires[i];
                    if (now - kv.Key > 3f || ApplyFire(kv.Value)) _pendingFires.RemoveAt(i);
                }
            }

            private bool ApplyFire(EoeCannonFired f)
            {
                if (!IsForeign(f.InstanceId, f.Owner)) return true;            // not ours to show: done
                if (!_mirrors.TryGetValue(Key(f.Owner, f.Seq), out Mirror mi) || mi.W == null) return false;   // wait for the state
                RangedSiegeWeapon w = mi.W;
                Vec3 pos = V(f.Position), dir = V(f.Direction);
                if (_fireLogs++ < 10) Log("mirror fire from " + f.Owner + " #" + f.Seq + " at (" + pos.x.ToString("F1") + ", " + pos.y.ToString("F1") + ", " + pos.z.ToString("F1") + ") ammo=" + f.MissileItemId);
                Mat3 rot = f.Orientation != null && f.Orientation.Length == 9
                    ? new Mat3(new Vec3(f.Orientation[0], f.Orientation[1], f.Orientation[2]), new Vec3(f.Orientation[3], f.Orientation[4], f.Orientation[5]), new Vec3(f.Orientation[6], f.Orientation[7], f.Orientation[8]))
                    : Mat3.Identity;
                PlayFireAnimation(w);
                // same muzzle effect + sound as FieldBallista3AI.PlayFireProjectileEffects on the owner's side
                try
                {
                    var fx = new MatrixFrame(rot, pos);
                    Mission.AddParticleSystemBurstByName("cla_explosion", fx, false);
                    if (_fireSoundId == -2) _fireSoundId = SoundEvent.GetEventIdFromString("cla_cannon_1");
                    if (_fireSoundId >= 0) Mission.MakeSound(_fireSoundId, pos, false, false, -1, -1);
                }
                catch { }
                if (f.MissileItemId != null && f.MissileItemId.StartsWith(CanisterTag, StringComparison.Ordinal))
                {
                    try { SubModule.CanisterVisual(Mission, pos, dir, f.Speed); } catch (Exception e) { SpawnLog("canister visual error " + e.Message); }
                    SpawnLog("canister shot shown (no round ball)");
                    return true;
                }
                SpawnProjectile(w, f, pos, dir, rot);
                return true;
            }

            private static void PlayFireAnimation(RangedSiegeWeapon w)
            {
                if (_fSkeletons == null || _fFireAnims == null) return;
                var sk = _fSkeletons.GetValue(w) as SynchedMissionObject[];
                var an = _fFireAnims.GetValue(w) as string[];
                if (sk == null || an == null) return;
                for (int i = 0; i < sk.Length && i < an.Length; i++)
                    if (sk[i] != null && !string.IsNullOrEmpty(an[i])) sk[i].SetAnimationAtChannelSynched(an[i], 0, 1f);
            }

            // Same rules as Co-op's SiegeWeaponFireReplicator.TrySpawnProjectile.
            private void SpawnProjectile(RangedSiegeWeapon w, EoeCannonFired f, Vec3 pos, Vec3 dir, Mat3 rot)
            {
                // v1.13.16: Co-op's own rule skips the projectile when the shooter agent is controlled on this PC (in a siege
                // the machine is simulated where its crew is controlled). Our field cannons are simulated on the owner's PC
                // while their AI crew can be controlled by the host, so that rule dropped every cannonball on the host
                // (only smoke and sound were shown). A mirror never fires by itself, so the ball is always spawned here.
                if (string.IsNullOrEmpty(f.MissileItemId)) { SpawnLog("no ammo id in the message"); return; }
                Agent shooter = null;
                INetworkAgentRegistry reg = null;
                bool hasReg = ContainerProvider.TryResolve<INetworkAgentRegistry>(out reg) && reg != null;
                if (hasReg && f.ShooterAgentId != null && Guid.TryParse(f.ShooterAgentId, out Guid gid) && reg.TryGetAgentInfo(gid, out var info) && info != null && info.Agent != null && info.Agent.IsActive())
                    shooter = info.Agent;
                bool standIn = shooter == null;
                if (shooter == null) shooter = FindStandInShooter(w != null ? w.Side : BattleSideEnum.None);
                if (shooter == null) { SpawnLog("no shooter agent found"); return; }
                ItemObject item = MBObjectManager.Instance.GetObject<ItemObject>(f.MissileItemId);
                if (item == null) { SpawnLog("ammo item " + f.MissileItemId + " not found"); return; }
                SubModule.BeginCannonSpawn(f.Drag);   // v1.13.34: same low drag as the owner's ball; v1.13.58: the owner's own value
                try { Mission.AddCustomMissile(shooter, new MissionWeapon(item, null, null, 1), pos, dir, rot, f.BaseSpeed, f.Speed, false, w, -1); }
                finally { SubModule.EndCannonSpawn(); }
                SpawnLog("cannonball spawned (" + f.MissileItemId + ", shooter " + (standIn ? "stand-in" : "crew") + ", speed " + f.Speed.ToString("F0") + ")");
            }

            private int _spawnLogs;
            private void SpawnLog(string m) { if (_spawnLogs++ < 12) Log("mirror shot: " + m); }

            // v1.13.41 (Coodsz): stand-in shooter ONLY from the other player's troops (not locally controlled).
            // Using a local soldier here could apply damage twice (owner already simulated the hit). Prefer same side.
            // If no remote agent exists, skip the ball (muzzle FX/sound already played in ApplyFire).
            private Agent FindStandInShooter(BattleSideEnum side = BattleSideEnum.None)
            {
                INetworkAgentRegistry reg = null;
                bool hasReg = ContainerProvider.TryResolve<INetworkAgentRegistry>(out reg) && reg != null;
                var agents = Mission.Agents;
                Agent sameSideRemote = null, anyRemote = null;
                for (int i = 0; i < agents.Count; i++)
                {
                    Agent a = agents[i];
                    if (a == null || !a.IsHuman || !a.IsActive()) continue;
                    bool remote = hasReg ? !reg.IsLocallyControlled(a) : (a.Controller == AgentControllerType.None);
                    if (!remote) continue;
                    bool same = side != BattleSideEnum.None && a.Team != null && a.Team.Side == side;
                    if (same) { sameSideRemote = a; break; }
                    if (anyRemote == null) anyRemote = a;
                }
                return sameSideRemote ?? anyRemote;
            }

            // ----- helpers -----
            private static float[] FrameOf(RangedSiegeWeapon w)
            {
                MatrixFrame m = w.GameEntity.GetGlobalFrame();
                return new[] { m.rotation.s.x, m.rotation.s.y, m.rotation.s.z, m.rotation.f.x, m.rotation.f.y, m.rotation.f.z,
                               m.rotation.u.x, m.rotation.u.y, m.rotation.u.z, m.origin.x, m.origin.y, m.origin.z };
            }

            private static MatrixFrame ToFrame(float[] a)
            {
                var rot = new Mat3(new Vec3(a[0], a[1], a[2]), new Vec3(a[3], a[4], a[5]), new Vec3(a[6], a[7], a[8]));
                return new MatrixFrame(rot, new Vec3(a[9], a[10], a[11]));
            }

            private static bool FrameMoved(float[] a, float[] b)
            {
                for (int i = 0; i < 9; i++) if (Math.Abs(a[i] - b[i]) > 0.01f) return true;
                for (int i = 9; i < 12; i++) if (Math.Abs(a[i] - b[i]) > 0.05f) return true;
                return false;
            }

            private static bool SameRotation(Mat3 a, Mat3 b)
            {
                return a.f.DistanceSquared(b.f) < 0.0001f && a.u.DistanceSquared(b.u) < 0.0001f;
            }

            private static Vec3 V(float[] a) { return a != null && a.Length == 3 ? new Vec3(a[0], a[1], a[2]) : Vec3.Zero; }
        }
    }
}
