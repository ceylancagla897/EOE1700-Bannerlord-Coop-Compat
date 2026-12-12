// DedicatedServer.EOE1700CoopClient  (CLIENT-side module, installed in the game's Modules folder)
//
// Problem (verified in Coop v0.1.7 client code, GameInterface.dll / Missions.dll):
//  * Co-op patches RangedSiegeWeapon.OnTick / Ballista.OnTickParallel (transpiler: GameNetwork.IsClientOrReplay
//    -> SiegeMachineAuthorityPatches.IsClientForMachine), SiegeWeapon.TickAux (prefix) and RangedSiegeWeapon.Shoot
//    (prefix). All of them ask SiegeMissionAuthorityGate whether the machine is "simulated locally".
//  * CoopBattleController.OnMissionTick fills that gate (IsLocalAuthority / IsAuthorityKnown) ONLY when
//    Mission.IsSiegeBattle. In a field battle the gate stays "unknown / not local", so every siege weapon is
//    treated like a remote copy: UpdateState never runs (no fire/reload animations), Shoot() is cancelled.
//  * Empires of Europe 1700 field cannons (BattleArtilleryReworked.Ballista69 : Ballista) are hit by this.
//
// Fix: after Co-op's own OnMissionTick, for NON-siege battles set the gate exactly the way Co-op does it for
// sieges: IsLocalAuthority = Session.IsLocalHost, IsAuthorityKnown = (battle host is known).
// Siege battles are not touched. The machine-state replicator only runs in sieges, so nothing else changes.
//
// The id starts with "DedicatedServer." on purpose: Co-op's ModuleValidator skips such modules,
// so the server does not need to know about this client module.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;

namespace DedicatedServer.EOE1700CoopClient
{
    public partial class SubModule : MBSubModuleBase
    {
        private const string Tag = "[EOE1700CoopClient] ";
        private static bool _patchTried;
        private static PropertyInfo _pSession;
        private static FieldInfo _fLocalAuthority, _fAuthorityKnown;
        private static PropertyInfo _pHasInstance, _pIsLocalHost, _pHostId;
        private static Mission _reportedMission;
        private static bool _errorReported;

        private static void Log(string msg) { Debug.Print(Tag + msg); }

        // v1.13.40: Europe1700 replaces the Sandbox menu entry with its own "New Game" (Europe1700.Core.EOE_GameManager,
        // derived from MBGameManager, not SandBoxGameManager). StoryMode.View disables the StoryMode module only for a
        // SandBoxGameManager, so EoE campaigns kept StoryMode active and every save listed it in its "Modules" metadata.
        // Co-op 0.1.8's "Host Co-op Sandbox" list hides every save whose modules contain StoryMode (CoopLoadUI.IsSandboxSave),
        // so no EoE save could be hosted. Same rule as StoryModeViewSubModule.OnBeforeGameStart, for EoE's game manager.
        protected override void OnBeforeGameStart(MBGameManager mbGameManager, List<string> disabledModules)
        {
            base.OnBeforeGameStart(mbGameManager, disabledModules);
            try
            {
                if (mbGameManager == null || disabledModules == null) return;
                Type t = mbGameManager.GetType();
                if (t.FullName != "Europe1700.Core.EOE_GameManager") return;
                bool loading = (bool)(t.GetProperty("LoadingSavedGame")?.GetValue(mbGameManager, null) ?? false);
                bool keep = false;
                if (loading)
                {
                    object md = t.GetProperty("MetaData")?.GetValue(mbGameManager, null);
                    MethodInfo gm = typeof(TaleWorlds.Core.Equipment).Assembly.GetType("TaleWorlds.Core.MetaDataExtensions")?.GetMethod("GetModules", BindingFlags.Public | BindingFlags.Static);
                    string[] mods = (md != null && gm != null) ? gm.Invoke(null, new[] { md }) as string[] : null;
                    keep = mods != null && Array.Exists(mods, x => string.Equals(x, "StoryMode", StringComparison.OrdinalIgnoreCase));
                }
                if (!keep && !disabledModules.Contains("StoryMode")) disabledModules.Add("StoryMode");
                Log("EoE " + (loading ? "save load" : "new game") + ": StoryMode module " + (keep ? "kept (save was made with it)" : "turned off, like the vanilla Sandbox") );
            }
            catch (Exception e) { Log("StoryMode off error: " + e.Message); }
        }

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            Log("loaded (v1.13.60)");
            ReadSettings();
            try { ApplyMusicPatch(); }
            catch (Exception e) { Log("battle music patch error: " + e.Message); }
            try { ApplyOrderVoicePatch(); }
            catch (Exception e) { Log("order voice patch error: " + e.Message); }
            try { ApplyBootLogPatch(); } catch (Exception e) { Log("boot log patch error: " + e.Message); }
            try { ApplyClanResourcePatch(); }
            catch (Exception e) { Log("clan resource patch error: " + e.Message); }
        }

        protected override void OnBeforeInitialModuleScreenSetAsRoot()
        {
            base.OnBeforeInitialModuleScreenSetAsRoot();
            try { ApplyRtsCameraCoopPatches(); } catch (Exception e) { Log("rts camera guard error: " + e.Message); }
        }

        protected override void OnGameStart(Game game, IGameStarter gameStarterObject)
        {
            base.OnGameStart(game, gameStarterObject);
            if (!_clanPatchDone) { try { ApplyClanResourcePatch(); } catch (Exception e) { Log("clan resource patch error: " + e.Message); } }
            if (!_bootLogPatched) { try { ApplyBootLogPatch(); } catch (Exception e) { Log("boot log patch error: " + e.Message); } }
        }

        // ---------- Europe1700 ClansResourceAdder on the Co-op client (v1.13.2) ----------
        // ClansResourceAdder.ResourcesAdderEvents.AddResources runs on every DailyTick and adds gold/influence to AI clans.
        // The dedicated server runs it too. On the client Co-op refuses the gold change and logs
        // "Client updated managed Hero.Gold" (455 times in one session). Skip it on the client in exactly the case
        // where Co-op refuses client changes: ModInformation.IsClient && !CallOriginalPolicy.IsOriginalAllowed().
        private static bool _clanPatchDone;
        private static PropertyInfo _coopIsClient;
        private static MethodInfo _coopOriginalAllowed;
        private static int _clanSkipped;

        private static void ApplyClanResourcePatch()
        {
            Type adder = FindType("ClansResourceAdder.ResourcesAdderEvents", "ClansResourceAdder");
            Type mi = FindType("Common.ModInformation", "Common");
            Type pol = FindType("GameInterface.Policies.CallOriginalPolicy", "GameInterface");
            if (adder == null || mi == null || pol == null) { Log("clan resources: not patched yet (adder=" + (adder != null) + " coop=" + (mi != null && pol != null) + ")"); return; }
            _coopIsClient = mi.GetProperty("IsClient", BindingFlags.Public | BindingFlags.Static);
            _coopOriginalAllowed = pol.GetMethod("IsOriginalAllowed", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            MethodInfo target = adder.GetMethod("AddResources", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (_coopIsClient == null || _coopOriginalAllowed == null || target == null) { Log("clan resources: members not found, not patched"); _clanPatchDone = true; return; }
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.clanres").Patch(target,
                prefix: typeof(SubModule).GetMethod(nameof(AddResourcesPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            _clanPatchDone = true;
            Log("clan resources patched (ClansResourceAdder skipped on the Co-op client; the server adds them)");
        }

        // v1.13.20: Coop's BootPatches writes one diagnostic line to BootPatches.log (game bin folder) for EVERY UI
        // movie load, opening and closing the file each time on the game thread: 77,568 such lines in the 06.12
        // session (up to ~20 per second), the file is 18 MB. Only that informational line is dropped; error lines stay.
        private static bool _bootLogPatched;
        private static int _bootLogSkipped;
        private static void ApplyBootLogPatch()
        {
            if (_bootLogPatched) return;
            Type bp = FindType("Coop.BootPatches", "Coop");
            if (bp == null) return;
            _bootLogPatched = true;
            MethodInfo fl = bp.GetMethod("FileLog", BindingFlags.NonPublic | BindingFlags.Static);
            if (fl == null) { Log("Coop BootPatches.FileLog not found, not patched"); return; }
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.bootlog").Patch(fl,
                prefix: typeof(SubModule).GetMethod(nameof(BootFileLogPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            Log("Coop BootPatches.log: per-UI-load info line disabled (errors still written)");
        }
        private static bool BootFileLogPrefix(string message)
        {
            if (message != null && message.StartsWith("LoadMovieAux prefix:", StringComparison.Ordinal)) { _bootLogSkipped++; return false; }
            return true;
        }

        private static bool AddResourcesPrefix()
        {
            try
            {
                if ((bool)_coopIsClient.GetValue(null) && !(bool)_coopOriginalAllowed.Invoke(null, null))
                {
                    if (_clanSkipped++ == 0) Log("clan resources: daily AI-clan gold/influence skipped on the client (server is authoritative)");
                    return false;
                }
            }
            catch { }
            return true;
        }

        // ---------- order voices (v1.11.0) ----------
        // Co-op plays the player's order shouts from the vanilla FMOD bank (VanillaOrderVoiceService.TrySelectClip),
        // which bypasses module_sounds overrides. Returning false there makes Co-op fall back to the normal
        // Agent.MakeVoice locally and send the order without a sample, so the other players also use MakeVoice
        // (and therefore our Turkish order voices from DedicatedServer.1700SoundOverhaul).
        private static bool _turkishOrders = true;
        private static bool _orderPatchDone;

        private static void ApplyOrderVoicePatch()
        {
            if (_orderPatchDone) return;
            if (!_turkishOrders) { _orderPatchDone = true; Log("turkish order voices disabled in ayarlar.txt"); return; }
            Type t = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try { t = asm.GetType("Missions.Agents.Voice.VanillaOrderVoiceService", false); } catch { }
                if (t != null) break;
            }
            if (t == null) { Log("order voice: Co-op VanillaOrderVoiceService not loaded yet"); return; }
            MethodInfo m = t.GetMethod("TrySelectClip", BindingFlags.Public | BindingFlags.Instance);
            if (m == null) { _orderPatchDone = true; Log("order voice: TrySelectClip not found"); return; }
            var harmony = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.ordervoice");
            harmony.Patch(m, prefix: typeof(SubModule).GetMethod(nameof(TrySelectClipPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            _orderPatchDone = true;
            Log("order voice patched (Co-op vanilla order clips disabled, module_sounds used)");
        }

        private static bool TrySelectClipPrefix(ref bool __result)
        {
            __result = false;
            return false;
        }

        // ---------- battle music (v1.10.0) ----------
        // Europe1700's EOEPatches loads Modules/Europe1700/Music/soundtrack.xml in a prefix of MBMusicManager.Initialize.
        // We load the soundtrack of the sound module right after it (postfix). That soundtrack is Europe's own file with
        // every battle segment pointing to our 9 battle tracks; campaign/victory/defeat/intro stay the same.
        private const string MusicModuleId = "DedicatedServer.1700SoundOverhaul";
        private static bool _battleMusic = true;
        private static bool _musicLoaded;

        private static void ApplyMusicPatch()
        {
            if (!_battleMusic) { Log("battle music replacement disabled in ayarlar.txt"); return; }
            string file = TaleWorlds.ModuleManager.ModuleHelper.GetModuleFullPath(MusicModuleId) + "Music/soundtrack.xml";
            if (!System.IO.File.Exists(file)) { Log("battle music: " + file + " not found, not patched"); return; }
            MethodInfo init = typeof(MBMusicManager).GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static);
            if (init == null) { Log("battle music: MBMusicManager.Initialize not found"); return; }
            var harmony = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.music");
            harmony.Patch(init, postfix: typeof(SubModule).GetMethod(nameof(MusicInitPostfix), BindingFlags.NonPublic | BindingFlags.Static));
            Log("battle music patched (soundtrack from " + MusicModuleId + ")");
        }

        // v1.12.0: EOEPatches reloads Europe1700's soundtrack in a prefix on EVERY MBMusicManager.Initialize call
        // (e.g. again when a campaign is loaded), so we must reload ours after every call too, not only once.
        private static void MusicInitPostfix()
        {
            _musicLoaded = true;
            try
            {
                var r = psai.net.PsaiCore.Instance.LoadSoundtrackFromProjectFile(new List<string> { MusicModuleId });
                Log("battle music soundtrack loaded: " + r);
            }
            catch (Exception e) { Log("battle music load error: " + e.Message); }
        }

        // ---------- v1.13.27: battle scene diagnostics ----------
        // 07.12 02:55: a battle on a bare mountain loaded SandBoxCore battle_terrain_k (dense forest). The server picks the
        // scene (Co-op FieldBattleMissionInitializer: map patch index at the battle position -> sp_battle_scenes with that
        // index, a random one if several). This logs what THIS PC's real map says at the battle position, so it can be
        // compared with the scene the server sent.
        private static void LogSceneChoice(Mission mission)
        {
            string sceneName = mission?.SceneName;
            if (string.IsNullOrEmpty(sceneName) || !sceneName.StartsWith("battle_terrain") && !sceneName.Contains("battle")) return;
            Type cs = Type.GetType("TaleWorlds.CampaignSystem.Campaign, TaleWorlds.CampaignSystem", false);
            Type me = Type.GetType("TaleWorlds.CampaignSystem.MapEvents.MapEvent, TaleWorlds.CampaignSystem", false);
            Type gsd = Type.GetType("TaleWorlds.CampaignSystem.GameSceneDataManager, TaleWorlds.CampaignSystem", false);
            object campaign = cs?.GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
            object pme = me?.GetProperty("PlayerMapEvent", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
            if (campaign == null || pme == null) { Log("battle scene: " + sceneName + " (no player map event)"); return; }
            object pos = me.GetProperty("Position", BindingFlags.Public | BindingFlags.Instance)?.GetValue(pme, null);
            object wrapper = cs.GetProperty("MapSceneWrapper", BindingFlags.Public | BindingFlags.Instance)?.GetValue(campaign, null);
            string idxText = "?", terrText = "?";
            int idx = -1;
            if (wrapper != null && pos != null)
            {
                MethodInfo gp = null;
                foreach (var mi in wrapper.GetType().GetInterfaces()) { gp = mi.GetMethod("GetMapPatchAtPosition"); if (gp != null) break; }
                if (gp != null)
                {
                    object[] a = { pos };
                    object patch = gp.Invoke(wrapper, a);
                    object si = patch?.GetType().GetField("sceneIndex")?.GetValue(patch);
                    object nc = patch?.GetType().GetField("normalizedCoordinates")?.GetValue(patch);
                    if (si != null) { idx = (int)si; idxText = idx + " at " + nc; }
                }
                foreach (var it in wrapper.GetType().GetInterfaces())
                {
                    var ft = it.GetMethod("GetFaceTerrainType");
                    var faceP = pos.GetType().GetProperty("Face") ?? null;
                    object face = faceP?.GetValue(pos, null) ?? pos.GetType().GetField("Face")?.GetValue(pos);
                    if (ft != null && face != null) { terrText = ft.Invoke(wrapper, new[] { face })?.ToString(); break; }
                }
            }
            var same = new List<string>();
            object inst = gsd?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
            var scenes = inst?.GetType().GetProperty("SingleplayerBattleScenes")?.GetValue(inst, null) as System.Collections.IEnumerable;
            string loadedInfo = "";
            if (scenes != null)
                foreach (object sc in scenes)
                {
                    string id = sc.GetType().GetProperty("SceneID")?.GetValue(sc, null) as string;
                    var mapIdx = sc.GetType().GetProperty("MapIndices")?.GetValue(sc, null) as System.Collections.IEnumerable;
                    string terr = sc.GetType().GetProperty("Terrain")?.GetValue(sc, null)?.ToString();
                    string forest = sc.GetType().GetProperty("ForestDensity")?.GetValue(sc, null)?.ToString();
                    bool has = false; var all = new List<string>();
                    if (mapIdx != null) foreach (object o in mapIdx) { all.Add(o.ToString()); if (o is int i && i == idx) has = true; }
                    if (has) same.Add(id + "(" + terr + "/" + forest + ")");
                    if (id == sceneName) loadedInfo = " loaded scene data: terrain=" + terr + " forest=" + forest + " indices=[" + string.Join(",", all) + "]";
                }
            Log("battle scene: " + sceneName + loadedInfo + " | this PC's map at the battle: patch index " + idxText + ", terrain " + terrText +
                " | scenes for that index: " + (same.Count == 0 ? "none" : string.Join(", ", same)));
        }

        // ---------- battle terrain index map export (v1.7.0) ----------
        // The Co-op dedicated server picks the battle scene for every field battle, but its map scene returns an empty
        // "map patch" (DedicatedServer.Core A.G returns default), so the server falls back to random scenes. The client
        // map scene has the real data (SandBox.MapScene._battleTerrainIndexMap). We write it once to a file that the
        // server module then loads.
        private static bool _btimDone;
        private static Type _campaignType;
        private static PropertyInfo _pCampaignCurrent;
        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            if (_btimDone) return;
            try
            {
                if (_campaignType == null) _campaignType = Type.GetType("TaleWorlds.CampaignSystem.Campaign, TaleWorlds.CampaignSystem", false);
                Type campaignType = _campaignType;
                if (campaignType == null) { _btimDone = true; return; }
                if (_pCampaignCurrent == null) _pCampaignCurrent = campaignType.GetProperty("Current", BindingFlags.Public | BindingFlags.Static);
                object campaign = _pCampaignCurrent?.GetValue(null, null);
                if (campaign == null) return;
                object ms = campaignType.GetProperty("MapSceneWrapper", BindingFlags.Public | BindingFlags.Instance)?.GetValue(campaign, null);
                if (ms == null) return;
                Type t = ms.GetType();
                while (t != null && t.FullName != "SandBox.MapScene") t = t.BaseType;
                if (t == null) { _btimDone = true; Log("battle terrain map: map scene is " + ms.GetType().FullName + ", not exported"); return; }
                var data = t.GetField("_battleTerrainIndexMap", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(ms) as byte[];
                if (data == null || data.Length == 0) return;   // not loaded yet, try next tick
                int w = (int)t.GetField("_battleTerrainIndexMapWidth", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ms);
                int h = (int)t.GetField("_battleTerrainIndexMapHeight", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ms);
                Vec2 ts = (Vec2)t.GetField("_terrainSize", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ms);
                _btimDone = true;
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord");
                string file = System.IO.Path.Combine(dir, "EOE1700_battle_terrain_index_map.bin");
                using (var bw = new System.IO.BinaryWriter(System.IO.File.Create(file)))
                {
                    bw.Write(System.Text.Encoding.ASCII.GetBytes("EOEBTIM1"));
                    bw.Write(w); bw.Write(h); bw.Write(ts.x); bw.Write(ts.y); bw.Write(data.Length); bw.Write(data);
                }
                Log($"battle terrain map exported: {w}x{h}, terrain {ts.x}x{ts.y}, {data.Length} bytes -> {file}");
            }
            catch (Exception e) { _btimDone = true; Log("battle terrain map export error: " + e.Message); }
        }

        public override void OnBeforeMissionBehaviorInitialize(Mission mission)
        {
            base.OnBeforeMissionBehaviorInitialize(mission);
            try { ApplyRtsCameraCoopPatches(); RtsForceSafeConfig(); } catch (Exception e) { Log("rts camera guard error: " + e.Message); }
            try { ClearPerMissionState(); } catch (Exception e) { Log("mission state clear error: " + e.Message); }
            if (!_patchTried)
            {
                _patchTried = true;
                ReadSettings();
                try { ApplyPatch(); }
                catch (Exception e) { Log("ERROR while patching: " + e); }
                try { ApplyAccuracyPatch(); }
                catch (Exception e) { Log("ERROR while patching cannon accuracy: " + e); }
                try { ApplyAimPatch(); }
                catch (Exception e) { Log("ERROR while patching cannon low aim: " + e.Message); }
                try { ApplyMortarAnglePatch(); }
                catch (Exception e) { Log("ERROR while patching siege mortar HIGH aim: " + e.Message); }
                try { HookBallDrag(); } catch (Exception e) { Log("ball drag hook error: " + e.Message); }
                try { ApplyPerLordPatch(); }
                catch (Exception e) { Log("ERROR while patching cannons per lord: " + e.Message); }
                try { ApplyTargetPatch(); }
                catch (Exception e) { Log("ERROR while patching cannon targeting: " + e); }
                try { ApplyGrenadePatch(); }
                catch (Exception e) { Log("ERROR while patching grenade explosion: " + e); }
            }
            try { LogSceneChoice(mission); } catch (Exception e) { Log("scene diagnostics error: " + e.Message); }
            if (!_orderPatchDone) { try { ApplyOrderVoicePatch(); } catch (Exception e) { Log("order voice patch error: " + e.Message); } }
            try { CannonSyncHook(mission); }
            catch (Exception e) { Log("cannon sync error: " + e.Message); }
            try { if (_grenadeSound || _cannonImpactSound || _killVoiceChance > 0f) mission.AddMissionBehavior(new GrenadeSoundLogic()); }
            catch (Exception e) { Log("grenade sound behavior error: " + e.Message); }
            _targetLogCount = 0;
            try { mission.AddMissionBehavior(new CannonTuneLogic()); }
            catch (Exception e) { Log("cannon tune behavior error: " + e.Message); }
            try { if (_havanFC && _mortarSiege) mission.AddMissionBehavior(new HavanFireLogic()); }
            catch (Exception e) { Log("havan tracking behavior error: " + e.Message); }
            try { ApplyReloadPatch(); } catch (Exception e) { Log("Ottoman reload patch error: " + e.Message); }
            try { mission.AddMissionBehavior(new SceneForestProbe()); } catch (Exception e) { Log("scene forest probe error: " + e.Message); }
            try { mission.AddMissionBehavior(new CanisterFxLogic()); }
            catch (Exception e) { Log("canister visual behavior error: " + e.Message); }
            try { mission.AddMissionBehavior(new CannonHitLogic()); }
            catch (Exception e) { Log("cannon hit log behavior error: " + e.Message); }
            try { if (_cannonWhistle) mission.AddMissionBehavior(new CannonWhistleLogic()); }
            catch (Exception e) { Log("cannon whistle behavior error: " + e.Message); }
            try { if (_killVoiceChance > 0f) mission.AddMissionBehavior(new KillVoiceLogic(_killVoiceChance)); }
            catch (Exception e) { Log("kill voice behavior error: " + e.Message); }
        }

        // ---------- field-battle cannon sync (v1.13.1), code in EOE1700CoopClient.CannonSync.dll ----------
        // v1.13.0 had this code inside this DLL. The game reads every type of this DLL when the module loads,
        // before Co-op's Common.dll is loaded, and refused the whole module ("could not be loaded correctly").
        // Now this DLL has no reference to Co-op at all; the cannon code is a second DLL that is loaded here,
        // at the first mission, when Co-op's assemblies are already in memory.
        private static bool _cannonSyncEnabled = true;
        private static bool _cannonAsmTried;
        private static MethodInfo _cannonInstall, _cannonAddTo;

        private static void CannonSyncHook(Mission mission)
        {
            if (!_cannonAsmTried)
            {
                _cannonAsmTried = true;
                if (FindType("Missions.Battles.CoopBattleController", "Missions") == null) { Log("Co-op not loaded: cannon sync off"); return; }
                AppDomain.CurrentDomain.AssemblyResolve += ResolveLoadedAssembly;
                string dir = System.IO.Path.GetDirectoryName(typeof(SubModule).Assembly.Location);
                string path = System.IO.Path.Combine(dir, "EOE1700CoopClient.CannonSync.dll");
                if (!System.IO.File.Exists(path)) { Log("cannon sync DLL missing: " + path); return; }
                Type t = Assembly.LoadFrom(path).GetType("DedicatedServer.EOE1700CoopClient.CannonSync", true);
                _cannonInstall = t.GetMethod("Install", BindingFlags.Public | BindingFlags.Static);
                _cannonAddTo = t.GetMethod("AddTo", BindingFlags.Public | BindingFlags.Static);
                _cannonInstall.Invoke(null, new object[] { _cannonSyncEnabled });
            }
            if (_cannonAddTo != null) _cannonAddTo.Invoke(null, new object[] { mission });
        }

        // Lets the cannon DLL bind to Co-op's assemblies (Common, Missions, GameInterface, protobuf-net) that are
        // already loaded from Co-op's own folder.
        private static Assembly ResolveLoadedAssembly(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == name) return a;
            return null;
        }

        // ---------- kill shouts (v1.8.0) ----------
        // When a soldier (not the player, male) kills or knocks out an enemy, he sometimes shouts one of the
        // eoe_oldurme_NN.ogg lines (module_sound "eoe_oldurme" in DedicatedServer.1700SoundOverhaul).
        private static float _killVoiceChance = 0.3f;

        internal sealed class KillVoiceLogic : MissionLogic
        {
            private readonly float _chance;
            private int _eventId = -2;
            private float _nextGlobal;
            private readonly Dictionary<int, float> _nextPerAgent = new Dictionary<int, float>();
            public KillVoiceLogic(float chance) { _chance = chance; }

            public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow blow)
            {
                try
                {
                    if (agentState != AgentState.Killed && agentState != AgentState.Unconscious) return;
                    if (affectorAgent == null || affectedAgent == null || affectorAgent == affectedAgent) return;
                    if (!affectorAgent.IsActive() || !affectorAgent.IsHuman || affectorAgent.IsMainAgent || affectorAgent.IsFemale) return;
                    if (!affectedAgent.IsHuman) return;
                    Mission m = Mission;
                    if (m == null) return;
                    float now = m.CurrentTime;
                    if (now < _nextGlobal) return;
                    if (_nextPerAgent.TryGetValue(affectorAgent.Index, out float t) && now < t) return;
                    if (MBRandom.RandomFloat >= _chance) return;
                    if (_eventId == -2) _eventId = TaleWorlds.Engine.SoundEvent.GetEventIdFromString("eoe_oldurme");
                    if (_eventId < 0) return;
                    Vec3 pos = affectorAgent.Position + new Vec3(0f, 0f, 1.6f);
                    GrenadeSoundLogic.PlayAt(m, _eventId, pos, 2f, 60f, "kill shout");
                    _nextGlobal = now + 0.7f;
                    _nextPerAgent[affectorAgent.Index] = now + 8f;
                }
                catch { }
            }
        }

        private static Type FindType(string fullName, string asmName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != asmName) continue;
                Type t = a.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }

        private static void ApplyPatch()
        {
            Type controller = FindType("Missions.Battles.CoopBattleController", "Missions");
            Type gate = FindType("GameInterface.Services.MapEvents.SiegeMissionAuthorityGate", "GameInterface");
            if (controller == null || gate == null)
            {
                Log("Co-op types not found (controller=" + (controller != null) + ", gate=" + (gate != null) + "); nothing patched");
                return;
            }
            MethodInfo tick = controller.GetMethod("OnMissionTick", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, new[] { typeof(float) }, null);
            _pSession = controller.GetProperty("Session", BindingFlags.Public | BindingFlags.Instance);
            _fLocalAuthority = gate.GetField("IsLocalAuthority", BindingFlags.Public | BindingFlags.Static);
            _fAuthorityKnown = gate.GetField("IsAuthorityKnown", BindingFlags.Public | BindingFlags.Static);
            if (tick == null || _pSession == null || _fLocalAuthority == null || _fAuthorityKnown == null)
            {
                Log("Co-op members not found (tick=" + (tick != null) + ", session=" + (_pSession != null) + ", gateFields=" + (_fLocalAuthority != null) + "," + (_fAuthorityKnown != null) + "); nothing patched");
                return;
            }
            var harmony = new HarmonyProxy("DedicatedServer.EOE1700CoopClient");
            harmony.Patch(tick, postfix: typeof(SubModule).GetMethod(nameof(TickPostfix), BindingFlags.NonPublic | BindingFlags.Static));
            Log("patched CoopBattleController.OnMissionTick (field-battle siege-weapon authority)");
        }

        // ---------- cannon accuracy (v1.1.0) ----------
        // BattleArtilleryReworked.Ballista69.SetupProjectileToShoot tilts every shot by MBRandom.RandomFloat degrees
        // (0..1 deg) in a random direction. That random tilt is the only random aiming error in the mod's cannon code
        // (aiming itself is exact, with target-movement lead). We run the same code with the tilt limited to
        // _maxDeviationDeg (default 1/1.5 = 0.667 deg -> 1.5x more precise). Value read from ModuleData/ayarlar.txt.
        private static float _maxDeviationDeg = 1f / 1.5f;
        private static int _exactEvery = 5, _exactLogged;
        private static Mission _shotMission;
        private static readonly Dictionary<object, int> _shotCounts = new Dictionary<object, int>();
        private static PropertyInfo _pShootingDirection, _pShootingSpeed;
        private static MethodInfo _mGlobalVelocity;
        private static bool _accErrorReported;

        private static void ApplyAccuracyPatch()
        {
            Type b = FindType("BattleArtilleryReworked.Ballista69", "BattleArtilleryReworked");
            if (b == null) { Log("BattleArtilleryReworked.Ballista69 not found; accuracy not changed"); return; }
            MethodInfo setup = b.GetMethod("SetupProjectileToShoot", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
            _pShootingDirection = typeof(RangedSiegeWeapon).GetProperty("ShootingDirection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            _pShootingSpeed = typeof(RangedSiegeWeapon).GetProperty("ShootingSpeed", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            _mGlobalVelocity = typeof(RangedSiegeWeapon).GetMethod("GetGlobalVelocity", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
            ParameterInfo[] ps = setup?.GetParameters();
            if (setup == null || ps.Length != 5 || _pShootingDirection == null || _pShootingSpeed == null || _mGlobalVelocity == null)
            {
                Log("cannon accuracy: members not found (setup=" + (setup != null) + "), accuracy not changed");
                return;
            }
            var harmony = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.accuracy");
            harmony.Patch(setup, prefix: typeof(SubModule).GetMethod(nameof(SetupPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            MethodInfo add = typeof(Mission).GetMethod("AddCustomMissile", BindingFlags.Instance | BindingFlags.Public);
            if (add != null) harmony.Patch(add, postfix: typeof(SubModule).GetMethod(nameof(FiredMissilePostfix), BindingFlags.NonPublic | BindingFlags.Static));
            else Log("AddCustomMissile not found: round shot damage off");
            Log("cannon accuracy patched: max deviation " + _maxDeviationDeg.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " deg (mod default 1 deg), exact shot every " + _exactEvery + " shots");
        }

        // ---------- cannon target selection (v1.13.8) ----------
        // BattleArtilleryReworked.FieldBallista3AI.GetTarget (verified): centre = the other side's average position,
        // then the FIRST agent of GetNearbyEnemyAgents with a clear ray from the muzzle to its head (non-mounted
        // preferred). Agents inside a crowd are hidden behind the front rank, so isolated agents (artillery crews at
        // their guns) are picked, and a 0..1 deg random tilt makes a single agent almost impossible to hit.
        // New rule: aim into the enemy formation with the most units in range (cavalry counts 0.6), skip groups with
        // many of our own men within 10 m of the aim point and anything closer than 15 m; aim at the unit nearest to
        // that group's centre. Terrain line of sight is still checked by the mod (CanShootAtAgent, 4 failures ->
        // new target). If nothing qualifies, the mod's own rule is used. Setting: top_hedef_secimi (1 = new, 0 = mod).
        private static bool _crowdTargeting = true;
        private static FieldInfo _fAiBallista, _fAiRange;
        private static int _targetLogCount;

        // ---------- v1.13.29: cannons per lord ----------
        // Verified 07.12 (BattleArtilleryReworked.MissionBallista3): the mod picks ONE artillery formation per side and
        // places floor(formation units / MaxBallistas) cannons, at most MaxBallistas (Europe1700 config.xml: 4) PER SIDE,
        // whatever the number of lords in the army. Its colour list (wptag_colors) has only 4 entries, so a 5th own gun
        // throws inside BallistaCreate, and its move-order points (PlacePoint) hold only 12.
        // New rule: the artillery men of the formation are grouped by the party they came from (agent origin = lord's
        // party); every party with 2+ artillery men gets max(1, men / 4) guns, at most top_lord_basina_top; the side gets
        // the sum, at most top_taraf_max_top (never above 12). The colour list is extended so more guns do not fail.
        private static bool _perLord = true;
        private static int _perLordMax = 4, _sideMax = 12;
        private static FieldInfo _fAllyForm, _fEnemyForm, _fAllyMax, _fColors;

        public static int CannonsForFormation(Formation f, int fallbackMax, out string detail)
        {
            detail = "";
            if (f == null) return 0;
            if (!_perLord) return -1;
            var groups = new Dictionary<object, int>();
            var names = new Dictionary<object, string>();
            object none = new object();
            f.ApplyActionOnEachUnit(a =>
            {
                if (a?.Character == null || !a.Character.StringId.StartsWith("artillery_")) return;
                object key = (object)a.Origin?.BattleCombatant ?? none;
                groups.TryGetValue(key, out int n); groups[key] = n + 1;
                if (!names.ContainsKey(key)) names[key] = a.Origin?.BattleCombatant?.Name?.ToString() ?? "?";
            });
            int total = 0; var parts = new List<string>();
            foreach (var kv in groups)
            {
                if (kv.Value < 2) { parts.Add(names[kv.Key] + ":" + kv.Value + "->0"); continue; }
                int g = Math.Min(_perLordMax, Math.Max(1, kv.Value / 4));
                total += g; parts.Add(names[kv.Key] + ":" + kv.Value + "->" + g);
            }
            detail = string.Join(", ", parts);
            return Math.Min(total, Math.Min(_sideMax, 12));
        }

        private static void ApplyPerLordPatch()
        {
            Type mb3 = FindType("BattleArtilleryReworked.MissionBallista3", "BattleArtilleryReworked");
            if (mb3 == null) { Log("MissionBallista3 not found: cannons per lord off"); return; }
            const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            MethodInfo place = mb3.GetMethod("PlaceAllBallistas", I);
            _fAllyForm = mb3.GetField("AllySideBallistaFormation", I);
            _fEnemyForm = mb3.GetField("EnemySideBallistaFormation", I);
            _fAllyMax = mb3.GetField("AllySideMaxBallistas", I);
            _fColors = mb3.GetField("wptag_colors", I);
            if (place == null || _fAllyForm == null || _fEnemyForm == null || _fAllyMax == null || _fColors == null) { Log("cannons per lord: members not found, off"); return; }
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.perlord").Patch(place, prefix: typeof(SubModule).GetMethod(nameof(PlaceAllPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            Log("cannons per lord patched (per lord max " + _perLordMax + ", per side max " + Math.Min(_sideMax, 12) + ")");
            MethodInfo realloc = mb3.GetMethod("ReallocateBallistas", I);
            if (realloc != null)
            {
                new HarmonyProxy("DedicatedServer.EOE1700CoopClient.facing").Patch(realloc, prefix: typeof(SubModule).GetMethod(nameof(ReallocPrefix), BindingFlags.NonPublic | BindingFlags.Static));
                Log("cannon facing patched (PlaceAllBallistas + ReallocateBallistas face the other player's side when his troops are not on the field yet)");
            }
            else Log("ReallocateBallistas not found: deployment facing fix only at placement");
        }

        // ---------- cannon facing in player-vs-player battles (v1.13.38) ----------
        // The mod (config FaceEnemyDirection=true) turns the guns towards PlayerEnemyTeam.GetAveragePosition(), and
        // Team.GetAveragePosition() returns Vec2.Invalid when the team has no active agents. In a Co-op battle against
        // the other player his troops only appear on this PC after HIS deployment is committed (08.12 log: guns placed at
        // 05:10:22 / 05:16:47 / 05:21:57 while the enemy team had 0 agents; his 500 arrived at 05:10:46 / 05:17:25 /
        // 05:22:35), so the guns were turned by an invalid point and, with a 90 degree traverse, could not swing round
        // to him (05:16 battle: guns at (690,682), enemy at (1035,1020): 45 degrees off the gun line).
        // Fix: only while that team has no active agents, use the centre of his cannons (they come as mirrors before his
        // troops) or, without cannons, the scene's spawn path of his side. With enemy troops on the field nothing changes.
        public static Func<BattleSideEnum, Vec2?> EnemyCannonCentre;      // set by CannonSync
        private static int _faceLogs;
        private static void FixFacing(Vec2 pos, ref Vec2 direction, bool allyside, string what)
        {
            try
            {
                Mission m = Mission.Current;
                if (m == null || m.PlayerTeam == null) return;
                Team enemy = allyside ? m.PlayerEnemyTeam : m.PlayerTeam;
                if (enemy != null && enemy.ActiveAgents.Count > 0) return;
                BattleSideEnum enemySide = allyside ? m.PlayerTeam.Side.GetOppositeSide() : m.PlayerTeam.Side;
                Vec2? c = null; string src = null; string spawnInfo = "none";
                try { c = EnemyCannonCentre?.Invoke(enemySide); if (c.HasValue) src = "the other player's cannons"; } catch { }
                try
                {
                    TaleWorlds.Engine.WorldFrame wf = m.GetSpawnPathFrame(enemySide);
                    if (wf.IsValid)
                    {
                        Vec2 sp = wf.Origin.AsVec2; spawnInfo = "(" + sp.x.ToString("F0") + ", " + sp.y.ToString("F0") + ")";
                        if (!c.HasValue) { c = sp; src = "the spawn path of side " + enemySide; }
                    }
                }
                catch { }
                if (!c.HasValue)
                {
                    if (_faceLogs++ < 20) Log("cannon facing (" + what + "): enemy side " + enemySide + " has no troops, no cannons and no spawn path here: mod direction kept");
                    return;
                }
                Vec2 d = c.Value - pos;
                if (d.Length < 10f) return;
                Vec2 old = direction;
                direction = d.Normalized();
                if (_faceLogs++ < 20)
                    Log("cannon facing (" + what + "): enemy side " + enemySide + " has no troops on the field yet -> facing " + src + " at (" + c.Value.x.ToString("F0") + ", " + c.Value.y.ToString("F0") + "), " +
                        d.Length.ToString("F0") + " m from (" + pos.x.ToString("F0") + ", " + pos.y.ToString("F0") + "); mod direction was (" + old.x.ToString("F2") + ", " + old.y.ToString("F2") + "); spawn path " + spawnInfo);
            }
            catch (Exception e) { if (_faceLogs++ < 20) Log("cannon facing error (mod direction kept): " + e.Message); }
        }

        private static void ReallocPrefix(Vec2 BallistaFormationGroundPos, ref Vec2 direction)
        {
            FixFacing(BallistaFormationGroundPos, ref direction, true, "moved in deployment");
        }

        private static void PlaceAllPrefix(object __instance, Vec2 BallistaFormationGroundPos, ref Vec2 direction, bool allyside, ref int explicitspawncount)
        {
            FixFacing(BallistaFormationGroundPos, ref direction, allyside, allyside ? "own guns placed" : "enemy guns placed");
            try
            {
                if (!_perLord) return;
                var f = (allyside ? _fAllyForm : _fEnemyForm).GetValue(__instance) as Formation;
                int n = CannonsForFormation(f, 4, out string detail);
                if (n <= 0) return;
                int old = explicitspawncount;
                explicitspawncount = n;
                if ((int)_fAllyMax.GetValue(__instance) < n) _fAllyMax.SetValue(__instance, n);
                if (_fColors.GetValue(__instance) is List<Color> cols && cols.Count > 0 && cols.Count < 16)
                { int baseN = cols.Count; for (int i = baseN; i < 16; i++) cols.Add(cols[i % baseN]); }
                Log("cannons per lord (" + (allyside ? "own side" : "enemy side") + "): mod wanted " + old + ", now " + n + " [" + detail + "]");
            }
            catch (Exception e) { Log("cannons per lord error (mod's count kept): " + e.Message); }
        }

        private static void ApplyTargetPatch()
        {
            if (!_crowdTargeting) { Log("cannon targeting: mod default (top_hedef_secimi=0)"); return; }
            Type ai = FindType("BattleArtilleryReworked.FieldBallista3AI", "BattleArtilleryReworked");
            MethodInfo gt = ai?.GetMethod("GetTarget", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            _fAiBallista = ai?.GetField("Ballista", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            _fAiRange = ai?.GetField("AllowedRange", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (gt == null || _fAiBallista == null || _fAiRange == null) { Log("cannon targeting: members not found, mod default kept"); return; }
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.targeting").Patch(gt,
                prefix: typeof(SubModule).GetMethod(nameof(GetTargetPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            MethodInfo can = ai.GetMethod("CanShootAtAgent", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (can != null) new HarmonyProxy("DedicatedServer.EOE1700CoopClient.retarget").Patch(can,
                postfix: typeof(SubModule).GetMethod(nameof(CanShootPostfix), BindingFlags.NonPublic | BindingFlags.Static));
            else Log("cannon retarget: CanShootAtAgent not found");
            Log("cannon targeting patched: aim into the densest enemy group in range");
        }

        // v1.13.33: the mod drops a target only after CanShootAtAgent fails 4 times (checked every 0.1 s). It now also
        // "fails" when the target is beyond the reach, or when it is over 150 m away while an enemy stands within 100 m
        // of the gun, so the gun turns to the closer danger (and fires canister at it).
        private static int _retargetLogs;
        private static void CanShootPostfix(object __instance, Agent agent, ref bool __result)
        {
            if (!__result || agent == null) return;
            try
            {
                var w = _fAiBallista?.GetValue(__instance) as RangedSiegeWeapon;
                Mission m = Mission.Current;
                if (w == null || m == null || w.PilotAgent?.Team == null) return;
                Vec2 mz = w.ProjectileEntityCurrentGlobalPosition.AsVec2;
                float d = agent.Position.AsVec2.Distance(mz);
                string why = null;
                if (OutsideTraverse(w, agent.Position, out float offT)) why = "target " + offT.ToString("F0") + " deg off the gun, outside its traverse";
                if (why == null && _vacuumAim && _pShootingSpeed != null)
                {
                    float reach = MaxReach((float)_pShootingSpeed.GetValue(w, null)) * 0.97f;
                    if (reach > 30f && d > reach) why = "target " + d.ToString("F0") + " m is beyond the reach " + reach.ToString("F0") + " m";
                }
                if (why == null && d > 150f)
                {
                    Team team = w.PilotAgent.Team;
                    var near = new MBList<Agent>();
                    m.GetNearbyAgents(mz, 100f, near);
                    foreach (Agent a in near)
                        if (a != null && a.IsActive() && a.IsHuman && a.Team != null && a.Team.IsEnemyOf(team) && a.Position.AsVec2.Distance(mz) >= 3f)
                        { why = "target " + d.ToString("F0") + " m while an enemy is " + a.Position.AsVec2.Distance(mz).ToString("F0") + " m from the gun"; break; }
                }
                if (why == null) return;
                __result = false;
                if (_retargetLogs++ < 20) Log("cannon drops its target: " + why);
            }
            catch (Exception e) { if (_retargetLogs++ < 20) Log("cannon retarget error: " + e.Message); }
        }

        // v1.13.38: 08.12 05:17-05:20 log (the other player's PC): 18 balls aimed 471-480 m away landed 460-465 m short
        // and 480-497 m sideways: the target stood outside the gun's traverse. RangedSiegeWeapon.GiveExactInput clamps the
        // aim to DirectionRestriction and CheckIsTargetReached then reports "reached" at the clamp, so the gun fired
        // along its traverse limit into empty ground. Targets outside the traverse are now skipped, dropped and never fired at.
        private static MethodInfo _mLocalDir;
        private static int _arcLogs;
        internal static bool OutsideTraverse(RangedSiegeWeapon w, Vec3 target, out float offDeg)
        {
            offDeg = 0f;
            try
            {
                if (_mLocalDir == null) _mLocalDir = typeof(RangedSiegeWeapon).GetMethod("CalculateLocalDirectionAndLocalAngleToShootTarget", BindingFlags.Instance | BindingFlags.NonPublic);
                if (_mLocalDir == null || w == null) return false;
                object[] args = { target, 0f, 0f };
                _mLocalDir.Invoke(w, args);
                float d = (float)args[1];
                offDeg = Math.Abs(d) * 180f / (float)Math.PI;
                return w.DirectionRestriction / 2f - Math.Abs(d) < 0f;     // same test as RangedSiegeWeapon.CanShootAtPoint
            }
            catch { return false; }
        }

        private static bool GetTargetPrefix(object __instance, ref Agent __result)
        {
            try
            {
                var w = _fAiBallista.GetValue(__instance) as RangedSiegeWeapon;
                if (w == null || w.PilotAgent == null) return true;
                Team team = w.PilotAgent.Team;
                Mission m = Mission.Current;
                if (team == null || m == null) return true;
                float range = (float)_fAiRange.GetValue(__instance);
                if (_vacuumAim && _pShootingSpeed != null)
                {
                    float reach = MaxReach((float)_pShootingSpeed.GetValue(w, null)) * 0.95f;   // v1.13.30: no targets out of reach
                    if (reach > 30f && reach < range) range = reach;
                }
                Vec3 muzzle = w.ProjectileEntityCurrentGlobalPosition;
                Vec2 mz = muzzle.AsVec2;
                {   // v1.13.33: an enemy within 100 m of the gun -> only targets up to 150 m (same rule as CanShootPostfix)
                    var close = new MBList<Agent>();
                    m.GetNearbyAgents(mz, 100f, close);
                    foreach (Agent a in close)
                        if (a != null && a.IsActive() && a.IsHuman && a.Team != null && a.Team.IsEnemyOf(team) && a.Position.AsVec2.Distance(mz) >= 3f) { range = Math.Min(range, 150f); break; }
                }
                Formation best = null; float bestScore = 0f; float bestScoreDensity = 0f; Agent bestAgent = null; int bestCount = 0; int unreachable = 0; int tooClose = 0, friendBlocked = 0, arcBlocked = 0, outsideTraverse = 0;
                var inRange = new List<Agent>();
                foreach (Team t in m.Teams)
                {
                    if (t == null || !t.IsEnemyOf(team)) continue;
                    foreach (Formation f in t.FormationsIncludingEmpty)
                    {
                        if (f == null || f.CountOfUnits == 0) continue;
                        inRange.Clear();
                        int mounted = 0;
                        f.ApplyActionOnEachUnit(a =>
                        {
                            if (a == null || !a.IsActive() || !a.IsHuman) return;
                            float d = a.Position.AsVec2.Distance(mz);
                            if (d > range) return; if (d < 15f) { tooClose++; return; }
                            inRange.Add(a);
                            if (a.MountAgent != null) mounted++;
                        });
                        if (inRange.Count == 0) continue;
                        // v1.13.24: aim at the DENSEST spot of the group (most men within 6 m), not its centre: a line
                        // formation's centre is often an empty gap (07.12 02:15 log: balls landed 4-11 m from the nearest man).
                        // Closer groups score higher (the ball spreads less): x1.5 at the gun, x0.75 at full range.
                        Agent centre = null; float bestDensity = -1f;
                        int step = Math.Max(1, inRange.Count / 60);
                        for (int i = 0; i < inRange.Count; i += step)
                        {
                            Vec2 p = inRange[i].Position.AsVec2; float dens = 0f;
                            foreach (Agent a in inRange) if (a.Position.AsVec2.DistanceSquared(p) < 36f) dens += a.MountAgent != null ? 0.35f : 1f;
                            if (dens > bestDensity) { bestDensity = dens; centre = inRange[i]; }
                        }
                        if (centre == null) continue;
                        // v1.13.12: only groups the gun can actually reach (ballistic release angle within the prefab's
                        // elevation limit, TopReleaseAngleRestriction = 0.7 rad for ballista3_a)
                        // v1.13.48: Ballista AI keeps weapon GetTargetReleaseAngle (Havan HIGH is Trebuchet-only patch).
                        // Walls: ArcBlocked still skipped while MortarActiveNow (siege).
                        float ra = w.GetTargetReleaseAngle(centre.Position);
                        if (float.IsNaN(ra) || ra > w.TopReleaseAngleRestriction || ra < w.BottomReleaseAngleRestriction) { unreachable++; continue; }
                        if (OutsideTraverse(w, centre.Position, out _)) { outsideTraverse++; continue; }
                        int friends = m.GetNearbyAllyAgentsCount(centre.Position.AsVec2, 10f, team);
                        int enemiesNear = 0; foreach (Agent a in inRange) if (a.Position.AsVec2.DistanceSquared(centre.Position.AsVec2) < 100f) enemiesNear++;
                        if (friends > 0 && friends * 3 > enemiesNear) { friendBlocked++; continue; }   // too many of our own men there
                        if (_arcCheck && !MortarActiveNow() && ArcBlocked(w, muzzle, centre.Position, (int)f.FormationIndex * 7 + (int)t.Side))
                        { arcBlocked++; if (_arcBlockedLogs++ < 20) Log("cannon target: group " + f.FormationIndex + " (" + inRange.Count + " men) skipped, trees/hill in the line of fire"); continue; }
                        float dist = centre.Position.AsVec2.Distance(mz);
                        float score = bestDensity * (1.5f - 0.75f * Math.Min(1f, dist / Math.Max(1f, range)));
                        if (score > bestScore) { bestScore = score; best = f; bestAgent = centre; bestCount = inRange.Count; bestScoreDensity = bestDensity; }
                    }
                }
                if (bestAgent == null)
                {
                    // v1.13.33: 07.12 04:21-04:23 log: when no group was in reach the mod's own rule picked a man 628 m away
                    // (beyond the ~440 m reach). The gun could never aim there, stayed Idle and kept that target even when
                    // the player stood 42 m in front of it. Now: the nearest enemy within reach, or no target (try again).
                    // v1.13.35: 07.12 19:23-19:25 log: this fallback ignored the trees/hill check, so the guns fired the
                    // nearest man behind a crest or a tree line: 38 of 40 balls stopped 5-60 m in front of the gun.
                    // Now the nearest enemy whose flight path is clear (up to 12 checked).
                    var list = new List<KeyValuePair<Agent, float>>();
                    foreach (Agent a in m.Agents)
                    {
                        if (a == null || !a.IsActive() || !a.IsHuman || a.Team == null || !a.Team.IsEnemyOf(team)) continue;
                        float d = a.Position.AsVec2.Distance(mz);
                        if (d < 3f || d > range) continue;
                        if (OutsideTraverse(w, a.Position, out _)) { outsideTraverse++; continue; }
                        list.Add(new KeyValuePair<Agent, float>(a, d));
                    }
                    list.Sort((x, y) => x.Value.CompareTo(y.Value));
                    Agent near = null; float nd = 0f; int checkedN = 0, blockedN = 0;
                    foreach (var kv in list)
                    {
                        if (checkedN++ >= 12) break;
                        if (_arcCheck && !MortarActiveNow() && kv.Value > 60f && ArcBlocked(w, muzzle, kv.Key.Position, 100000 + kv.Key.Index)) { blockedN++; continue; }
                        near = kv.Key; nd = kv.Value; break;
                    }
                    if (near == null && blockedN > 0) arcBlocked += blockedN;
                    if (_targetLogCount++ < 40) Log("cannon target: no group (out of reach=" + unreachable + ", outside the traverse=" + outsideTraverse + ", friends there=" + friendBlocked + ", behind trees/hill=" + arcBlocked +
                        ", enemies under 15 m=" + tooClose + ") -> " + (near != null ? "nearest enemy " + nd.ToString("F0") + " m" : "no target in reach (" + range.ToString("F0") + " m), waiting"));
                    __result = near;
                    return false;
                }
                if (_targetLogCount++ < 40)
                    Log("cannon target: side=" + team.Side + " group=" + best.FormationIndex + " units in range=" + bestCount + " men within 6 m=" + bestScoreDensity.ToString("F0") +
                        " dist=" + bestAgent.Position.AsVec2.Distance(mz).ToString("F0") + " m" + (bestAgent.Character != null ? " (" + bestAgent.Character.StringId + ")" : ""));
                __result = bestAgent;
                return false;
            }
            catch (Exception e)
            {
                if (_targetLogCount++ < 20) Log("cannon targeting error: " + e.Message);
                return true;
            }
        }

        // ---------- cannon traverse + muzzle velocity (v1.13.12) ----------
        // Europe1700/config.xml MaxProjectileVelocity = 80 (MissionBallista3.BallistaCreate sets BallistaShootingSpeed to it;
        // game default 120) limits the range; Ballista.HorizontalDirectionRestriction = pi/2 (prefab does not set it)
        // limits the left/right traverse to +-45 deg. Both are public fields of TaleWorlds Ballista and are set here on
        // every field cannon (Ballista69) once it exists. Settings: top_mermi_hizi (m/s), top_yatay_aci (total degrees).
        private static float _cannonSpeed = 110f, _cannonArcDeg = 180f, _depressionDeg = 20f;
        private static FieldInfo _fRelCenter, _fRelAngle;
        // v1.13.43 â€” siege mortar mode (11.12 calc): field-gun 95â€“136 m/s high-arc solution is ~87Â° (outside ballista3 40Â°).
        // Real over-wall fire needs slow muzzle + steep elev. Same ammo/FX; aim uses HIGH ballistic solution.
        private static bool _mortarSiege = true;
        // v1.13.51: vacuum HIGH @48 + boulder drag kâ‰ˆ0.003 lands 30â€“60 m SHORT (rgl_20624). Aim with drag HIGH
        // land-match (no field-gun 1.24Ã—). Speed 55 keeps 80â€“150 m inside steep ~62â€“77Â°; bottom 52 rejects LOW skim.
        private static float _mortarSpeed = 55f, _mortarTopDeg = 82f, _mortarBottomDeg = 52f;
        private const float MortarBoulderDrag = 0.003f;
        private static int _mortarLogs, _mortarAimLogs, _havanImpactLogs;
        private static readonly Dictionary<int, Vec3> _havanShotStart = new Dictionary<int, Vec3>();
        private static readonly Dictionary<int, Vec3> _havanShotAim = new Dictionary<int, Vec3>();
        private static Vec3 _havanPendingAim;
        private static bool _havanPendingAimSet, _pendingHavanFire;
        private static bool MortarActiveNow()
        {
            Mission m = Mission.Current;
            return _mortarSiege && m != null && m.IsSiegeBattle;
        }

        internal sealed class CannonTuneLogic : MissionLogic
        {
            private readonly HashSet<RangedSiegeWeapon> _done = new HashSet<RangedSiegeWeapon>();
            private float _timer;
            private static Type _b69;
            private static int _logged;
            private float _diagTimer;
            private int _diagLines;
            private readonly Dictionary<RangedSiegeWeapon, string> _lastDiag = new Dictionary<RangedSiegeWeapon, string>();
            private static FieldInfo _fAiTarget;

            // v1.13.13 diagnostics: when an enemy is within 60 m of a field cannon, log every 2 s (only on change)
            // whether the cannon still has a crew, its weapon state, its AI target, hold-fire and the crew's order.
            private void Diagnose()
            {
                if (_diagLines >= 120) return;
                Mission m = Mission;
                var list = m.MissionObjects;
                for (int i = 0; i < list.Count; i++)
                {
                    var b = list[i] as RangedSiegeWeapon;
                    if (b == null || !_b69.IsInstanceOfType(b)) continue;
                    UsableMachine um = b;
                    if (um.IsDestroyed || um.IsDeactivated) continue;
                    Vec2 pos = b.GameEntity.GlobalPosition.AsVec2;
                    BattleSideEnum side = b.Side;
                    float nearest = float.MaxValue; int enemies60 = 0, allies15 = 0;
                    foreach (Agent a in m.Agents)
                    {
                        if (a == null || !a.IsActive() || !a.IsHuman || a.Team == null) continue;
                        float d = a.Position.AsVec2.Distance(pos);
                        if (a.Team.Side != side) { if (d < nearest) nearest = d; if (d < 60f) enemies60++; }
                        else if (d < 15f) allies15++;
                    }
                    if (nearest > 60f) continue;
                    Agent p = um.PilotAgent;
                    string crew = p == null ? "NO CREW" : ("crew ok" + (p.IsUsingGameObject ? "" : " (not using)") + (p.IsInBeingStruckAction ? " (being hit)" : "") +
                        (p.IsPlayerControlled ? " (player)" : ""));
                    string tgt = "-";
                    try
                    {
                        if (um.Ai != null)
                        {
                            if (_fAiTarget == null) _fAiTarget = um.Ai.GetType().GetField("_target", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                            var t = _fAiTarget?.GetValue(um.Ai) as Agent;
                            tgt = t == null ? "none" : (t.Position.AsVec2.Distance(pos).ToString("F0") + " m");
                        }
                    }
                    catch { }
                    string order = "-", fire = "-";
                    if (p != null && p.Formation != null)
                    {
                        order = p.Formation.GetReadonlyMovementOrderReference().OrderEnum.ToString();
                        fire = p.Formation.FiringOrder.OrderType.ToString();
                    }
                    string sig = crew + "|" + b.State + "|" + (tgt == "none" ? "none" : "set") + "|" + order + "|" + fire;
                    string last;
                    if (_lastDiag.TryGetValue(b, out last) && last == sig) continue;
                    _lastDiag[b] = sig;
                    Log("cannon close-combat check: side=" + side + " nearest enemy=" + nearest.ToString("F0") + " m, enemies<60m=" + enemies60 +
                        ", allies<15m=" + allies15 + ", " + crew + ", state=" + b.State + ", target=" + tgt + ", order=" + order + ", fire=" + fire +
                        ", users=" + um.UserCountIncludingInStruckAction);
                    if (++_diagLines >= 120) { Log("cannon close-combat check: log limit reached"); return; }
                }
            }

            public override void OnMissionTick(float dt)
            {
                _diagTimer -= dt;
                if (_diagTimer <= 0f && _b69 != null)
                {
                    _diagTimer = 2f;
                    try { Diagnose(); } catch (Exception e) { if (_diagLines++ < 125) Log("cannon close-combat check error: " + e.Message); }
                }
                _timer -= dt;
                if (_timer > 0f) return;
                _timer = 1f;
                try
                {
                    if (_b69 == null) _b69 = FindType("BattleArtilleryReworked.Ballista69", "BattleArtilleryReworked");
                    var list = Mission.MissionObjects;
                    if (_b69 != null)
                    for (int i = 0; i < list.Count; i++)
                    {
                        var b = list[i] as Ballista;
                        if (b == null || !_b69.IsInstanceOfType(b) || _done.Contains(b)) continue;
                        float oldSpeed = b.BallistaShootingSpeed, oldArc = b.HorizontalDirectionRestriction;
                        float oldBottom = b.BottomReleaseAngleRestriction, oldTop = b.TopReleaseAngleRestriction;
                        // v1.13.48: steep Havan window is Trebuchet-only (see TuneSiegeHavanTrebuchets).
                        // Ballista69 keeps field ballistics in siege too (CannonSync / 6-pounder), not 48 m/s 55..82.
                        if (_cannonSpeed > 0f) b.BallistaShootingSpeed = _cannonSpeed;
                        EnsureRelFields();
                        if (_depressionDeg > 0f && b.BottomReleaseAngleRestriction > -MBMath.ToRadians(_depressionDeg))
                        {
                            // v1.13.24: barrel depression on hills.
                            b.BottomReleaseAngleRestriction = -MBMath.ToRadians(_depressionDeg);
                            _fRelCenter?.SetValue(b, (b.TopReleaseAngleRestriction + b.BottomReleaseAngleRestriction) * 0.5f);
                            _fRelAngle?.SetValue(b, b.TopReleaseAngleRestriction - b.BottomReleaseAngleRestriction);
                        }
                        if (_cannonArcDeg > 0f) b.HorizontalDirectionRestriction = MBMath.ToRadians(_cannonArcDeg);
                        _done.Add(b);
                        if (_logged++ < 10)
                            Log("cannon tuned: speed " + oldSpeed.ToString("F0") + " -> " + b.BallistaShootingSpeed.ToString("F0") + " m/s, traverse " +
                                MBMath.ToDegrees(oldArc).ToString("F0") + " -> " + MBMath.ToDegrees(b.HorizontalDirectionRestriction).ToString("F0") + " deg, elevation up " +
                                MBMath.ToDegrees(oldTop).ToString("F0") + " -> " + MBMath.ToDegrees(b.TopReleaseAngleRestriction).ToString("F0") +
                                " deg, down " + MBMath.ToDegrees(oldBottom).ToString("F0") + " -> " + MBMath.ToDegrees(b.BottomReleaseAngleRestriction).ToString("F0") + " deg");
                    }
                    // Camp Havan = trebuchet / fire_trebuchet only (steep lob). Mangonel: mild elev, no Havan speed.
                    TuneSiegeHavanTrebuchets();
                }
                catch (Exception e) { if (_logged++ < 12) Log("cannon tune error: " + e.Message); }
            }

            private readonly HashSet<RangedSiegeWeapon> _havanDone = new HashSet<RangedSiegeWeapon>();
            private static FieldInfo _fTrebSpeed;
            private static FieldInfo _fTimeGap;
            private void TuneSiegeHavanTrebuchets()
            {
                if (!MortarActiveNow()) return;
                EnsureRelFields();
                var list = Mission.MissionObjects;
                for (int i = 0; i < list.Count; i++)
                {
                    var w = list[i] as RangedSiegeWeapon;
                    if (w == null || _havanDone.Contains(w)) continue;
                    string tn = w.GetType().Name ?? "";
                    bool treb = tn.IndexOf("Trebuchet", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool mang = tn.IndexOf("Mangonel", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!treb && !mang) continue;
                    float oldBottom = w.BottomReleaseAngleRestriction, oldTop = w.TopReleaseAngleRestriction;
                    // v1.13.48: steep 55..82 / 48 m/s = Havan (Trebuchet) only. Mangonel keeps a mild lob window.
                    float topDeg = treb ? _mortarTopDeg : 40f;
                    float botDeg = treb ? _mortarBottomDeg : 12f;
                    float top = MBMath.ToRadians(topDeg);
                    float bot = MBMath.ToRadians(botDeg);
                    if (top < bot + 0.05f) top = bot + 0.35f;
                    w.TopReleaseAngleRestriction = top;
                    w.BottomReleaseAngleRestriction = bot;
                    _fRelCenter?.SetValue(w, (top + bot) * 0.5f);
                    _fRelAngle?.SetValue(w, top - bot);
                    // Trebuchet.ProjectileSpeed is a public field (ShootingSpeed get-only).
                    if (treb && _mortarSpeed > 0f)
                    {
                        if (_fTrebSpeed == null || _fTrebSpeed.DeclaringType != w.GetType())
                            _fTrebSpeed = w.GetType().GetField("ProjectileSpeed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        _fTrebSpeed?.SetValue(w, _mortarSpeed);
                    }
                    // v1.13.49: Trebuchet.OnInit hardcodes TimeGap=1.6 (XML 0 ignored). Keep a short wait so
                    // UpdateProjectilePosition muzzle-snap runs before ShootProjectile.
                    if (treb)
                    {
                        if (_fTimeGap == null)
                            _fTimeGap = typeof(RangedSiegeWeapon).GetField("TimeGapBetweenShootActionAndProjectileLeaving", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        _fTimeGap?.SetValue(w, 0.05f);
                    }
                    _havanDone.Add(w);
                    if (_mortarLogs++ < 16)
                        Log("havan lob tuned: " + tn + " elev " + MBMath.ToDegrees(oldBottom).ToString("F0") + ".." + MBMath.ToDegrees(oldTop).ToString("F0") +
                            " -> " + MBMath.ToDegrees(bot).ToString("F0") + ".." + MBMath.ToDegrees(top).ToString("F0") + " deg" +
                            (treb ? (", speed=" + _mortarSpeed.ToString("F0")) : " (mangonel mild)"));
                }
            }

            private static void EnsureRelFields()
            {
                if (_fRelCenter != null) return;
                _fRelCenter = typeof(RangedSiegeWeapon).GetField("ReleaseAngleRestrictionCenter", BindingFlags.Instance | BindingFlags.NonPublic);
                _fRelAngle = typeof(RangedSiegeWeapon).GetField("ReleaseAngleRestrictionAngle", BindingFlags.Instance | BindingFlags.NonPublic);
            }
        }

        // High-arc release angle (rad) for siege mortar; NaN if unreachable at mortar/current speed.
        // v1.13.51: match land range with boulder drag (raw speed, no top_nisan_hiz_carpan). Prefer steep root.
        private static float MortarReleaseAngle(Vec3 start, Vec3 target, RangedSiegeWeapon w)
        {
            float speed = _mortarSpeed > 0f ? _mortarSpeed : 55f;
            try
            {
                if (_pShootingSpeed != null && w != null)
                {
                    float ws = (float)_pShootingSpeed.GetValue(w, null);
                    if (ws > 10f) speed = ws;
                }
            }
            catch { }
            float dx = (target.AsVec2 - start.AsVec2).Length, dy = target.z - start.z;
            float th = MortarDragHighAngle(dx, dy, speed);
            if (_mortarAimLogs++ < 24 && !float.IsNaN(th))
                Log("havan aim: dist=" + dx.ToString("F0") + " m dZ=" + dy.ToString("F1") + " elev=" + MBMath.ToDegrees(th).ToString("F1") +
                    " deg v=" + speed.ToString("F0") + " (drag HIGH)");
            return th;
        }

        // Steep angle whose drag arc passes through (dx, dy). Searches mortar elev window only (blocks LOW skim).
        private static float MortarDragHighAngle(float dx, float dy, float v)
        {
            if (dx < 1f || v <= 1f) return float.NaN;
            float thHi = MBMath.ToRadians(_mortarTopDeg);
            float thLo = MBMath.ToRadians(_mortarBottomDeg);
            if (thHi < thLo + 0.05f) thHi = thLo + 0.35f;
            float k = MortarBoulderDrag;
            float best = float.NaN, bestErr = float.MaxValue;
            float prevTh = thHi, prevH = SimHeightAt(prevTh, v, k, dx);
            for (float th = thHi - 0.015f; th >= thLo; th -= 0.015f)
            {
                float h = SimHeightAt(th, v, k, dx);
                if (!float.IsNaN(prevH) && !float.IsNaN(h) && prevH >= dy && h < dy)
                {
                    float lo = th, hi = prevTh;
                    for (int it = 0; it < 14; it++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        float hm = SimHeightAt(mid, v, k, dx);
                        if (!float.IsNaN(hm) && hm >= dy) hi = mid; else lo = mid;
                    }
                    return hi;
                }
                if (!float.IsNaN(h))
                {
                    float err = Math.Abs(h - dy);
                    if (err < bestErr) { bestErr = err; best = th; }
                }
                prevTh = th; prevH = h;
            }
            // Fallback: closest height in window if no exact cross (uneven walls).
            return bestErr < 8f ? best : float.NaN;
        }

        // ---------- grenade explosion effect (v1.5.0) ----------
        // Europe1700's grenade (bs_throwing_bomb) has no explosion code in any of its DLLs; the only visual comes from
        // the native engine. We add Europe's own explosion particle ("cla_explosion", used by the artillery mod for
        // cannonballs) at the grenade's first impact. Can be turned off with el_bombasi_patlama_efekti=0.
        private static bool _grenadeFx = true;
        private static bool _grenadeSound = true;
        private static string _grenadeSoundName = "eoe_bomba_patlama";
        private static FieldInfo _fMissiles;
        private static readonly Dictionary<int, object> _explodedMissiles = new Dictionary<int, object>();
        private static Mission _fxMission;
        private static bool _grenadeErrorReported;

        private static void ApplyGrenadePatch()
        {
            if (!_grenadeFx && !_grenadeSound && !_cannonImpactSound) { Log("grenade/cannon impact effects disabled in ayarlar.txt"); return; }
            MethodInfo hit = typeof(Mission).GetMethod("MissileHitCallback", BindingFlags.Instance | BindingFlags.NonPublic);
            _fMissiles = typeof(Mission).GetField("_missilesDictionary", BindingFlags.Instance | BindingFlags.NonPublic);
            if (hit == null || _fMissiles == null) { Log("grenade explosion: Mission members not found, not patched"); return; }
            var harmony = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.grenade");
            harmony.Patch(hit, prefix: typeof(SubModule).GetMethod(nameof(MissileHitPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            // v1.13.3: the grenade (bs_throwing_bomb) uses physics_material="burning_jar_small". Fire-pot type missiles
            // also go through Mission.MissileAreaDamageCallback (the engine's area/explosion path, which Co-op patches too).
            // Hook that path as well so the explosion sound/effect also plays when the grenade explodes there.
            MethodInfo area = typeof(Mission).GetMethod("MissileAreaDamageCallback", BindingFlags.Instance | BindingFlags.NonPublic);
            if (area != null) { harmony.Patch(area, prefix: typeof(SubModule).GetMethod(nameof(MissileAreaPrefix), BindingFlags.NonPublic | BindingFlags.Static)); Log("grenade area-explosion hook patched"); }
            else Log("grenade: MissileAreaDamageCallback not found");
            Log("missile impact hook patched (grenade fx=" + _grenadeFx + " sound=" + _grenadeSound + ", cannon impact sound=" + _cannonImpactSound + ", cannon ammo=" + string.Join(",", _cannonAmmoIds) + ")");
        }

        private static int _grenadeLogCount;
        private static int _boostLogged;

        // v1.13.11: log 05.12 17:54 - grenades 5-16 m from the player, already in the event's full-volume radius (12 m),
        // and the explosion was still quieter than the game's own hit sounds. A 3D event cannot go above full volume,
        // so for explosions close to the player we also play the same sound once as a 2D (non-positional) sound;
        // the two add up. Far explosions are unchanged.
        // v1.13.18: SoundEvent.PlaySound2D only works for sounds declared is_2d="true". Our explosion sounds are 3D, so every
        // 2D call failed (rgl log 06.12: "Could not start_oneshot_event_2d:1809/1811" + FMOD errors 74/30, 45 times) and
        // the near-boost layer was never heard. Play the matching "<name>_2d" copy from module_sounds.xml instead.
        private static readonly Dictionary<int, int> _twoD = new Dictionary<int, int>();
        private static int _twoDMissLogged;
        internal static void Play2D(int id)
        {
            if (id < 0) return;
            if (!_twoD.TryGetValue(id, out int id2))
            {
                id2 = -1;
                foreach (string n in new[] { _grenadeSoundName, "eoe_bomba_patlama", "eoe_top_carpma", "eoe_oldurme", "eoe_top_islik", "cla_cannon_1" })
                {
                    if (string.IsNullOrEmpty(n) || SoundId(n) != id) continue;
                    id2 = SoundId(n + "_2d");
                    if (id2 < 0 && _twoDMissLogged++ < 5) Log("2D copy '" + n + "_2d' not found in module_sounds.xml, 2D layer skipped");
                    break;
                }
                _twoD[id] = id2;
            }
            if (id2 < 0) return;
            // v1.13.21: SoundEvent.PlaySound2D looks the id up as an FMOD bank event; module sounds are not FMOD bank
            // events, so it failed every time (06.12 evening log: "Could not start_oneshot_event_2d:1810/1813" 128x,
            // FMOD 74 "event not found"). Module sounds are played with CreateEvent + Play (as module_sounds.xml says).
            var sc = Mission.Current?.Scene;
            if (sc == null) return;
            var ev = TaleWorlds.Engine.SoundEvent.CreateEvent(id2, sc);
            if (ev == null || ev.IsNullSoundEvent()) { if (_twoDMissLogged++ < 5) Log("2D copy " + id2 + ": CreateEvent gave no event"); return; }
            Agent me = Agent.Main;
            if (me != null) ev.SetPosition(me.Position);
            bool ok = ev.Play();
            GrenadeSoundLogic.Track(ev, ok, id2);
        }

        private static void NearBoost(int id, Vec3 pos, float radius, string what)
        {
            try
            {
                Agent me = Agent.Main;
                if (me == null || me.Position.Distance(pos) > radius) return;
                Play2D(id);
                if (_boostLogged++ < 6) Log(what + " near boost (2D layer), dist=" + me.Position.Distance(pos).ToString("F1"));
            }
            catch { }
        }

        private static void MissileAreaPrefix(Mission __instance, ref AttackCollisionData collisionDataInput, ref Blow blowInput, Agent alreadyDamagedAgent)
        {
            try { Explode(__instance, collisionDataInput.AffectorWeaponSlotOrMissileIndex, blowInput.GlobalPosition, "area", collisionDataInput.MissileVelocity, alreadyDamagedAgent); }
            catch (Exception e) { if (!_grenadeErrorReported) { _grenadeErrorReported = true; Log("grenade area error: " + e.Message); } }
        }

        private static void MissileHitPrefix(Mission __instance, ref AttackCollisionData collisionData, Vec3 missilePosition, Vec3 movementVelocity, Agent victim, TaleWorlds.Engine.GameEntity hitEntity)
        {
            try { Explode(__instance, collisionData.AffectorWeaponSlotOrMissileIndex, missilePosition, "hit", movementVelocity, victim, hitEntity); }
            catch (Exception e) { if (!_grenadeErrorReported) { _grenadeErrorReported = true; Log("grenade explosion error: " + e.Message); } }
        }

        private static void Explode(Mission __instance, int idx, Vec3 missilePosition, string path, Vec3 velocity, Agent direct, TaleWorlds.Engine.GameEntity hitEntity = null)
        {
            {
                var dict = (System.Collections.IDictionary)_fMissiles.GetValue(__instance);
                if (dict == null || !dict.Contains(idx)) return;
                var missile = dict[idx] as Mission.Missile;
                if (missile == null || missile.Weapon.Item == null) return;
                if (HavanOnMissileHit(__instance, idx, missile, missilePosition, direct, path, hitEntity)) return;   // v1.13.56 havan shell ("pot")
                string itemId = missile.Weapon.Item.StringId;
                bool isGrenade = itemId == "bs_throwing_bomb";
                bool isCannon = !isGrenade && IsCannonAmmo(itemId);
                if (!isGrenade && !isCannon) return;
                if (!ReferenceEquals(_fxMission, __instance)) { _fxMission = __instance; _explodedMissiles.Clear(); }
                bool already = _explodedMissiles.TryGetValue(idx, out object prev) && ReferenceEquals(prev, missile);
                if (isGrenade && _grenadeLogCount < 30)
                {
                    _grenadeLogCount++;
                    Agent me = Agent.Main;
                    string dist = me != null ? me.Position.Distance(missilePosition).ToString("F1") : "?";
                    Log("grenade " + path + " missile=" + idx + " pos=(" + missilePosition.x.ToString("F1") + "," + missilePosition.y.ToString("F1") + "," + missilePosition.z.ToString("F1") +
                        ") distToPlayer=" + dist + (already ? " (already exploded, skipped)" : " -> fx=" + _grenadeFx + " sound=" + _grenadeSound + " sound=" + _grenadeSoundName + " id=" + SoundId(_grenadeSoundName)));
                }
                if (already) return;   // only first impact
                _explodedMissiles[idx] = missile;
                if (isCannon)
                {
                    bool havanOwned = _havanShotStart.TryGetValue(idx, out Vec3 hStart);
                    bool siegeBoulder = MortarActiveNow() && itemId.IndexOf("boulder", StringComparison.OrdinalIgnoreCase) >= 0;
                    // v1.13.53: Co-op replica boulder â€” native/Co-op damage+FX only. No RoundShot lane, no our impact sound.
                    if (siegeBoulder && !havanOwned)
                    {
                        _havanShotAim.Remove(idx);
                        return;
                    }
                    if (havanOwned)
                    {
                        _havanShotStart.Remove(idx);
                        float nearEnemy = float.MaxValue;
                        Team st = missile.ShooterAgent?.Team;
                        if (st != null)
                        {
                            var near = new MBList<Agent>();
                            __instance.GetNearbyAgents(missilePosition.AsVec2, 25f, near);
                            foreach (Agent a in near)
                            {
                                if (a == null || !a.IsActive() || !a.IsHuman || a.Team == null || !a.Team.IsEnemyOf(st)) continue;
                                float d = a.Position.Distance(missilePosition);
                                if (d < nearEnemy) nearEnemy = d;
                            }
                        }
                        string err = "";
                        if (_havanShotAim.TryGetValue(idx, out Vec3 hAim))
                        {
                            Vec2 shotDir = hAim.AsVec2 - hStart.AsVec2; float aimDist = shotDir.Normalize();
                            Vec2 e = missilePosition.AsVec2 - hAim.AsVec2;
                            err = " | aim " + aimDist.ToString("F0") + " m, landed " + Vec2.DotProduct(e, shotDir).ToString("+0.0;-0.0") + " m long/short, " +
                                  (e.x * shotDir.y - e.y * shotDir.x).ToString("+0.0;-0.0") + " m sideways";
                            _havanShotAim.Remove(idx);
                        }
                        if (_havanImpactLogs++ < 40)
                            Log("havan impact: nearestEnemy=" + (nearEnemy < float.MaxValue ? nearEnemy.ToString("F1") + " m" : "none<25m") +
                                " pos=(" + missilePosition.x.ToString("F0") + "," + missilePosition.y.ToString("F0") + "," + missilePosition.z.ToString("F0") + ")" +
                                (direct != null ? " directHit" : "") + err);
                    }
                    CannonWhistleLogic.StopFor(missile);
                    try { RoundShot(__instance, missile, idx, missilePosition, velocity, direct); }
                    catch (Exception e) { if (_rsLogs++ < 5) Log("round shot damage error: " + e.Message); }
                    if (_cannonImpactSound && !siegeBoulder)
                    {
                        int cid = SoundId("eoe_top_carpma");
                        if (cid >= 0) { GrenadeSoundLogic.PlayAt(__instance, cid, missilePosition, 25f, 400f, "cannon impact"); NearBoost(cid, missilePosition, 40f, "cannon impact"); }
                    }
                    return;
                }
                if (_grenadeFx)
                {
                    MatrixFrame frame = MatrixFrame.Identity;
                    frame.origin = missilePosition;
                    __instance.AddParticleSystemBurstByName("cla_explosion", frame, false);
                }
                if (_grenadeSound)
                {
                    // v1.13.7 test: the sound name comes from ayarlar.txt (el_bombasi_ses_adi), default eoe_bomba_patlama.
                    int id = SoundId(_grenadeSoundName);
                    if (id < 0) id = SoundId("cla_cannon_1");
                    // v1.13.4: Mission.MakeSound was called for every grenade (log 05.12 15:21-15:22, 5-28 m from the
                    // player) and still nothing was heard. Play it as a SoundEvent instead (the same way as the cannon
                    // whistle) and check a moment later whether FMOD really plays it; GrenadeSoundLogic logs the result
                    // and falls back to a 2D sound if the 3D event is not playing.
                    if (id >= 0) { GrenadeSoundLogic.Play(__instance, id, missilePosition); NearBoost(id, missilePosition, 25f, "grenade"); }
                }
            }
        }

        // ---------- v1.13.23: round shot damage + low aim ----------
        // Verified 07.12: BattleArtilleryReworked only adds splash when the ball hits a soldier directly (MissionBallista3.
        // OnScoreHit: 2.25 m, at most 5 men); its ApplySplashDamage is never called, so a ball that lands on the ground
        // does nothing. The ammo ballista_projectile_burning (Europe1700 items.xml) has AffectsArea, which the engine
        // turns into a 1.2 m area (Mission.MissileAreaDamageCallback; AffectsAreaBig would be 2.8 m). In the 07.12 01:50
        // field battle 20+ shots on this PC made 0 hits. A real round shot hits the ground in front of the line and
        // bounces on through the ranks, so on the first impact of a cannon ball:
        //  * lane: every enemy within top_sekme_genislik of the ball's line, up to top_sekme_mesafe m further on,
        //    takes top_sekme_hasar (less towards the end of the lane), at most top_sekme_max men;
        //  * blast: enemies within top_patlama_yaricap m take up to top_patlama_hasar (less towards the edge).
        // Only on the PC that really fired the ball (a mirror ball of the other player's cannon does nothing extra),
        // so the damage is never applied twice. The cannons aim low (top_nisan_yer) so a ball that is a little short
        // grazes into the line instead of flying over heads.
        public static Func<MissionObject, bool> IsMirrorCannon;
        /// <summary>CannonSync sets this to SiegeMissionAuthorityGate.IsMachineSimulatedLocally. Null = solo / sync off.</summary>
        public static Func<MissionObject, bool> IsSiegeSimulatedHere;

        private static bool HavanAuthorityHere(RangedSiegeWeapon w)
        {
            if (w == null) return false;
            if (IsSiegeSimulatedHere == null) return true;
            try { return IsSiegeSimulatedHere(w); }
            catch { return true; }
        }
        [ThreadStatic] private static MissionObject _pendingShot;
        private static Mission _firedMission;
        private static readonly Dictionary<int, MissionObject> _firedBalls = new Dictionary<int, MissionObject>();

        private static void FiredMissilePostfix(Mission __instance, Mission.Missile __result, Agent shooterAgent, Vec3 position, Vec3 direction, float speed)
        {
            if (_pendingHavanFire && __result != null)
            {
                _pendingHavanFire = false;
                _havanShotStart[__result.Index] = position;
                if (_havanPendingAimSet) _havanShotAim[__result.Index] = _havanPendingAim;
                _havanPendingAimSet = false;
                try { HavanOnFired(__instance, __result, shooterAgent, position, direction, speed); }
                catch (Exception e) { if (_hfErrLogs++ < 10) Log("havan fire log error: " + e.Message); }
                if (_havanImpactLogs < 30)
                    Log("havan shot: missile=" + __result.Index + " muzzle=(" + position.x.ToString("F0") + "," + position.y.ToString("F0") + "," + position.z.ToString("F0") + ")" +
                        (_havanShotAim.ContainsKey(__result.Index) ? " aimDist=" + position.AsVec2.Distance(_havanShotAim[__result.Index].AsVec2).ToString("F0") + " m" : ""));
            }
            MissionObject w = _pendingShot;
            if (w == null) return;
            _pendingShot = null;
            bool can = _pendingCanister;
            _pendingCanister = false;
            if (__result == null) return;
            if (!ReferenceEquals(_firedMission, __instance)) { _firedMission = __instance; _firedBalls.Clear(); _ballAim.Clear(); _ballStart.Clear(); _lastAim.Clear(); }
            if (!can)
            {
                _firedBalls[__result.Index] = w;
                if (_lastAim.TryGetValue(w, out Vec3 aimP)) _ballAim[__result.Index] = aimP;
                _ballStart[__result.Index] = position;
                return;
            }
            // v1.13.28: canister shot. Damage = the cone rule below (unchanged). The round ball is replaced by
            // top_kartec_parca small visual balls with the round ball's smoke trail (visual only, no damage).
            try { Canister(__instance, shooterAgent, position, direction); }
            catch (Exception e) { if (_rsLogs++ < 5) Log("canister error: " + e.Message); }
            try { if (_canVisual) CanisterVisual(__instance, position, direction, speed); }
            catch (Exception e) { if (_rsLogs++ < 5) Log("canister visual error: " + e.Message); }
            if (_canRemoveBall) CanisterFxLogic.Current?.QueueRemoveMissile(__result.Index);
        }

        // ---------- v1.13.28: canister visual + Ottoman gunners ----------
        [ThreadStatic] private static bool _pendingCanister;
        private static readonly Dictionary<MissionObject, float> _canisterShots = new Dictionary<MissionObject, float>();
        private static int _canPellets = 41, _canSmokeEvery = 3, _ottoLogs;
        private static float _canPelletScale = 0.35f;
        private static bool _canVisual = true, _canRemoveBall = true;
        private static bool _otto = true;
        private static float _ottoDev = 0.4f, _ottoDmg = 1.3f, _ottoReload = 1.4f;
        private static int _ottoExact = 3;
        internal const string PelletMesh = "projectile_grapeshot_piece_a_fire", PelletTrail = "psys_game_burning_jar_trail";

        internal static bool IsOttomanGunner(Agent a)
        {
            if (!_otto || a == null) return false;
            string id = a.Character?.StringId;
            return id != null && id.StartsWith("artillery_ottoman", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>CannonSync: was the last shot of this cannon (within 1 s) a canister shot? Consumes the mark.</summary>
        public static bool WasCanisterShot(MissionObject w)
        {
            if (w == null || Mission.Current == null || !_canisterShots.TryGetValue(w, out float t)) return false;
            _canisterShots.Remove(w);
            return Mission.Current.CurrentTime - t < 1f;
        }

        /// <summary>Visual canister balls (also called by CannonSync on the other player's PC). No damage.</summary>
        public static void CanisterVisual(Mission m, Vec3 pos, Vec3 dir, float speed)
        {
            if (!_canVisual || m == null) return;
            CanisterFxLogic.Current?.Spawn(pos, dir, speed > 1f ? speed : 120f, _canPellets, Math.Max(_canAngleDeg, 1f), _canPelletScale, _canSmokeEvery);
        }

        private static bool _reloadPatched;
        private static void ApplyReloadPatch()
        {
            if (_reloadPatched || !_otto) return;
            object model = MissionGameModels.Current?.MissionSiegeEngineCalculationModel;
            if (model == null) return;
            _reloadPatched = true;
            MethodInfo mi = model.GetType().GetMethod("CalculateReloadSpeed", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Agent), typeof(float) }, null);
            if (mi == null) { Log("reload speed model method not found - Ottoman reload bonus off"); return; }
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.reload").Patch(mi, postfix: typeof(SubModule).GetMethod(nameof(ReloadPostfix), BindingFlags.NonPublic | BindingFlags.Static));
            Log("Ottoman gunner reload bonus patched on " + mi.DeclaringType.FullName + ".CalculateReloadSpeed (x" + _ottoReload.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + ")");
        }
        private static int _reloadLogs;
        private static void ReloadPostfix(Agent userAgent, ref float __result)
        {
            if (!IsOttomanGunner(userAgent)) return;
            __result *= _ottoReload;
            if (_reloadLogs++ < 3) Log("Ottoman gunner reload speed x" + _ottoReload.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " -> " + __result.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        }

        // v1.13.24: canister (kartec) at close range. 07.12 02:16 log: enemies 42-59 m from the guns and the guns idle or
        // still firing round shot at groups 240 m away. Real field guns switched to canister under ~100 m: a cone of
        // small balls from the muzzle. On every real shot of a field cannon on THIS PC: enemies inside a cone of
        // top_kartec_aci degrees around the shot direction and closer than top_kartec_menzil m are hit with a chance
        // that falls with distance (100% at 30 m -> 35% at the end), top_kartec_hasar damage, at most top_kartec_max men.
        private static float _canRange = 100f, _canAngleDeg = 6f, _canDmg = 90f;
        private static int _canMax = 12, _canLogs;
        private static List<KeyValuePair<Agent, float>> CanisterTargets(Mission m, Agent shooter, Vec3 pos, Vec3 dir)
        {
            var cand = new List<KeyValuePair<Agent, float>>();
            if (m == null || _canRange <= 0f || _canMax <= 0) return cand;
            Team st = shooter?.Team;
            if (st == null) return cand;
            Vec2 d2 = dir.AsVec2; if (d2.LengthSquared < 1e-6f) return cand; d2.Normalize();
            float cosMax = MathF.Cos(MBMath.ToRadians(_canAngleDeg));
            var near = new MBList<Agent>();
            m.GetNearbyAgents(pos.AsVec2 + d2 * (_canRange * 0.5f), _canRange * 0.5f + 2f, near);
            foreach (Agent a in near)
            {
                if (a == null || !a.IsActive() || a == shooter) continue;
                Team at = a.IsMount ? a.RiderAgent?.Team : a.Team;
                if (at == null || !at.IsEnemyOf(st)) continue;
                Vec2 rel = a.Position.AsVec2 - pos.AsVec2;
                float dist = rel.Length;
                if (dist < 3f || dist > _canRange) continue;
                if (Vec2.DotProduct(rel, d2) / dist < cosMax) continue;
                cand.Add(new KeyValuePair<Agent, float>(a, dist));
            }
            return cand;
        }

        private static void Canister(Mission m, Agent shooter, Vec3 pos, Vec3 dir)
        {
            if (_canRange <= 0f || _canMax <= 0) return;
            Vec2 d2 = dir.AsVec2; if (d2.LengthSquared < 1e-6f) return; d2.Normalize();
            var cand = CanisterTargets(m, shooter, pos, dir);
            if (cand.Count == 0) { if (_canLogs++ < 30) Log("canister shot: no enemy left in the cone when the shot left the barrel"); return; }
            cand.Sort((x, y) => x.Value.CompareTo(y.Value));
            int hits = 0, killed = 0;
            foreach (var kv in cand)
            {
                if (hits >= _canMax) break;
                float chance = kv.Value <= 30f ? 1f : 1f - 0.65f * (kv.Value - 30f) / Math.Max(1f, _canRange - 30f);
                if (MBRandom.RandomFloat > chance) continue;
                float dmg = _canDmg * (1f - 0.4f * kv.Value / _canRange);
                if (HitWithBall(kv.Key, shooter, dmg, new Vec3(d2, 0f, -1f), -1)) killed++;
                hits++;
            }
            if (_canLogs++ < 30) Log("canister shot: enemies in cone=" + cand.Count + " (nearest " + cand[0].Value.ToString("F0") + " m), hit=" + hits + ", down=" + killed);
        }
        private static float _laneLen = 25f, _laneDmg = 150f, _laneWidth = 1.2f, _blastR = 3f, _blastDmg = 80f, _aimShort = 2f, _aimHeight = 0.4f;
        private static int _laneMax = 6;
        private static float _laneHitNear = 0.6f, _laneHitFar = 0.25f, _sideDevDeg = 0.5f;
        private static bool _friendDmg, _aimLow = true;
        private static int _rsLogs;

        private static void RoundShot(Mission m, Mission.Missile missile, int idx, Vec3 pos, Vec3 vel, Agent direct)
        {
            if (_laneLen <= 0f && _blastR <= 0f) return;
            // only balls that a field cannon (BattleArtilleryReworked.Ballista69) really fired on THIS PC (marked in
            // SetupPrefix + AddCustomMissile postfix). Mirror balls of the other player's cannons and the game's own siege
            // engines (Co-op replicates those to every PC) are never marked, so no damage is applied twice.
            if (!ReferenceEquals(_firedMission, m) || !_firedBalls.TryGetValue(idx, out MissionObject src)) return;
            _firedBalls.Remove(idx);
            if (IsMirrorCannon != null && IsMirrorCannon(src)) return;
            Agent shooter = missile.ShooterAgent;
            Team st = shooter?.Team;
            Vec2 dir = vel.AsVec2;
            if (dir.LengthSquared < 0.01f && src != null) dir = (pos - src.GameEntity.GlobalPosition).AsVec2;
            if (dir.LengthSquared < 0.0001f) dir = new Vec2(0f, 1f);
            dir.Normalize();
            Vec2 p0 = pos.AsVec2;
            float search = Math.Max(_laneLen, _blastR) + 2f;
            var near = new MBList<Agent>();
            m.GetNearbyAgents(p0 + dir * (_laneLen * 0.5f), search, near);
            if (_blastR > 0f) { var nb = new MBList<Agent>(); m.GetNearbyAgents(p0, _blastR + 1f, nb); foreach (Agent a in nb) if (!near.Contains(a)) near.Add(a); }
            int lane = 0, blast = 0; float nearestEnemy = float.MaxValue;
            var hitList = new List<KeyValuePair<Agent, float>>();
            foreach (Agent a in near)
            {
                if (a == null || !a.IsActive() || a == shooter || a == direct) continue;
                Team at = a.IsMount ? a.RiderAgent?.Team : a.Team;
                if (!_friendDmg && st != null && at != null && at.IsFriendOf(st)) continue;
                if (at != null && st != null && at.IsEnemyOf(st)) nearestEnemy = Math.Min(nearestEnemy, a.Position.AsVec2.Distance(p0));
                Vec2 rel = a.Position.AsVec2 - p0;
                float along = Vec2.DotProduct(rel, dir);
                float side = Math.Abs(rel.x * dir.y - rel.y * dir.x);
                float dmg = 0f; bool isLane = false;
                // v1.13.32: 07.12 04:03 log: 40 balls downed 121 of 209 enemies in about a minute, 7 balls downed 8-10 men each,
                // because every man in the 25 m lane was hit for sure. A real ball grazes, rises and lands again, so men in
                // its path are hit only part of the time: chance top_sekme_isabet_yakin at the start of the lane falling to
                // top_sekme_isabet_uzak at its end; at most top_sekme_max men (default now 6).
                if (_laneLen > 0f && along >= -0.5f && along <= _laneLen && side <= _laneWidth + (a.IsMount ? 0.5f : 0f))
                {
                    float fr = Math.Max(0f, along) / _laneLen;
                    float chance = _laneHitNear + (_laneHitFar - _laneHitNear) * fr;
                    if (MBRandom.RandomFloat <= chance) { dmg = _laneDmg * (1f - 0.6f * fr); isLane = true; }
                }
                float r = rel.Length;
                if (_blastR > 0f && r <= _blastR)
                {
                    float bd = _blastDmg * (1f - 0.7f * r / _blastR);
                    if (bd > dmg) { dmg = bd; isLane = false; }
                }
                if (dmg <= 0f) continue;
                if (isLane) { if (lane >= _laneMax) continue; lane++; } else { if (blast >= _laneMax) continue; blast++; }
                hitList.Add(new KeyValuePair<Agent, float>(a, dmg));
            }
            int down = 0; foreach (var kv in hitList) if (HitWithBall(kv.Key, shooter, kv.Value, new Vec3(dir, 0f, -1f), idx)) down++;
            string err = "";
            if (_ballAim.TryGetValue(idx, out Vec3 ap) && _ballStart.TryGetValue(idx, out Vec3 sp))
            {
                Vec2 shotDir = ap.AsVec2 - sp.AsVec2; float aimDist = shotDir.Normalize();
                Vec2 e = pos.AsVec2 - ap.AsVec2;
                float fromGun = (pos.AsVec2 - sp.AsVec2).Length;
                err = " | aim " + aimDist.ToString("F0") + " m away, ball landed " + Vec2.DotProduct(e, shotDir).ToString("+0.0;-0.0") + " m long/short, " +
                      (e.x * shotDir.y - e.y * shotDir.x).ToString("+0.0;-0.0") + " m sideways, " + fromGun.ToString("F0") + " m from the gun" +
                      (fromGun < 15f && aimDist > 40f ? " [MUZZLE GROUND HIT - not a range error]" : "");
                _ballAim.Remove(idx); _ballStart.Remove(idx);
            }
            string dv = "";
            if (direct != null)
            {
                Team dt = direct.IsMount ? direct.RiderAgent?.Team : direct.Team;
                dv = " direct hit on " + (dt == null || st == null ? "?" : dt.IsFriendOf(st) ? "OUR OWN man" : "enemy") + (direct.IsMount ? " (horse)" : "") +
                     (src != null ? " " + direct.Position.Distance(src.GameEntity.GlobalPosition).ToString("F0") + " m from the gun" : "");
            }
            if (_rsLogs++ < 40)
                Log("round shot impact: lane hits=" + lane + " blast hits=" + blast + " down=" + down + (direct != null ? " (+ direct hit)" : "") +
                    " nearest enemy=" + (nearestEnemy < float.MaxValue ? nearestEnemy.ToString("F1") + " m" : "none within " + search.ToString("F0") + " m") +
                    " heightAboveGround=" + (pos.z - m.Scene.GetGroundHeightAtPosition(pos + new Vec3(0f, 0f, 0.5f, -1f))).ToString("F1") + dv + err);
        }

        private static bool HitWithBall(Agent v, Agent shooter, float dmg, Vec3 dir, int missileIdx)
        {
            if (v == null || !v.IsActive()) return false;
            if (IsOttomanGunner(shooter)) dmg *= _ottoDmg;   // v1.13.28
            float hpBefore = v.Health;
            var b = new Blow(shooter != null ? shooter.Index : -1);
            b.DamageType = DamageTypes.Blunt;
            b.StrikeType = StrikeType.Thrust;
            b.BoneIndex = v.Monster.ThoraxLookDirectionBoneIndex;
            b.VictimBodyPart = BoneBodyPartType.Chest;
            b.GlobalPosition = v.Position + new Vec3(0f, 0f, 1f, -1f);
            b.BaseMagnitude = dmg;
            b.InflictedDamage = (int)dmg;
            b.Direction = dir;
            b.SwingDirection = dir;
            b.DamageCalculated = true;
            if (!v.IsMount && v.MountAgent == null) b.BlowFlag |= BlowFlags.KnockDown;
            sbyte hand = v.Monster.MainHandItemBoneIndex;
            AttackCollisionData cd = AttackCollisionData.GetAttackCollisionDataForDebugPurpose(false, false, false, true, false, false, false, false, false, false, false, false,
                CombatCollisionResult.StrikeAgent, -1, 1, 2, b.BoneIndex, b.VictimBodyPart, hand, (Agent.UsageDirection)0, -1, CombatHitResultFlags.NormalHit,
                0.5f, 1f, 0f, 0f, 0f, 0f, 0f, 0f, Vec3.Up, dir, b.GlobalPosition, Vec3.Zero, Vec3.Zero, v.Velocity, Vec3.Up);
            v.RegisterBlow(b, in cd);
            if (_hpLogs++ < 12) Log("ball hit: damage " + (int)dmg + ", health " + hpBefore.ToString("F0") + " -> " + v.Health.ToString("F0") + (v.IsActive() ? "" : " (down)"));
            return !v.IsActive() || v.Health <= 0f;
        }
        private static int _hpLogs;

        // Ballista69.CalculateLocalDirectionAndLocalAngleToShootTarget (verified) with the aim point moved down to the
        // ground under the target (+ top_nisan_yukseklik) and top_nisan_kisa_m metres towards the gun.
        private static MethodInfo _mEstPoint, _mLocalAngles;
        private static PropertyInfo _pStart;
        private static int _aimErr;
        private static readonly Dictionary<object, Vec3> _lastAim = new Dictionary<object, Vec3>();
        private static readonly Dictionary<int, Vec3> _ballAim = new Dictionary<int, Vec3>();
        private static readonly Dictionary<int, Vec3> _ballStart = new Dictionary<int, Vec3>();
        private static void ApplyAimPatch()
        {
            if (!_aimLow) { Log("cannon low aim off (top_nisan_yer=0)"); return; }
            Type b = FindType("BattleArtilleryReworked.Ballista69", "BattleArtilleryReworked");
            const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            MethodInfo calc = b?.GetMethod("CalculateLocalDirectionAndLocalAngleToShootTarget", I | BindingFlags.DeclaredOnly);
            _mEstPoint = b?.GetMethod("GetEstimatedTargetGlobalPoint", I | BindingFlags.DeclaredOnly, null, new[] { typeof(Threat) }, null);
            _mLocalAngles = b?.GetMethod("CalculateLocalAnglesFromGlobalDirection", I | BindingFlags.DeclaredOnly);
            _pStart = typeof(RangedSiegeWeapon).GetProperty("MissileStartingGlobalPositionForSimulation", I);
            if (calc == null || _mEstPoint == null || _mLocalAngles == null || _pStart == null || _pShootingSpeed == null || _mGlobalVelocity == null)
            { Log("cannon low aim: members not found, mod aim kept"); return; }
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.lowaim").Patch(calc, prefix: typeof(SubModule).GetMethod(nameof(AimPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            MethodInfo aimAt = b.GetMethod("AimAtThreat", I | BindingFlags.DeclaredOnly, null, new[] { typeof(Threat) }, null);
            if (aimAt != null) { new HarmonyProxy("DedicatedServer.EOE1700CoopClient.holdfire").Patch(aimAt, postfix: typeof(SubModule).GetMethod(nameof(HoldFirePostfix), BindingFlags.NonPublic | BindingFlags.Static)); Log("hold fire while own men stand in front of the muzzle: " + _holdForFriends); }
            Log("cannon low aim patched: aim " + _aimHeight.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m above the ground, " +
                _aimShort.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m short of the target");
        }

        private static bool _mortarAnglePatched;
        private static FieldInfo _fMissileStartEnt;
        private static PropertyInfo _pProjectileObj;
        // v1.13.46/47: independent of top_nisan_yer. Havan native aim is LOW; steep elev window alone silences them.
        // v1.13.47: decompiled Trebuchet â€” ShootingDirection = RotationObject * (0,-1) pitched by release angle;
        // spawn = ProjectileEntity (sling bone). Aim sim = projectile_leaving_position under "clean".
        // EoE leaving was (0,0,0.5); native uses large -Y. Snap projectile to leaving in siege so ball leaves muzzle.
        private static void ApplyMortarAnglePatch()
        {
            if (_mortarAnglePatched) return;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            if (_pStart == null) _pStart = typeof(RangedSiegeWeapon).GetProperty("MissileStartingGlobalPositionForSimulation", I);
            MethodInfo gtra = typeof(RangedSiegeWeapon).GetMethod("GetTargetReleaseAngle", I, null, new[] { typeof(Vec3) }, null);
            if (gtra == null) { Log("siege mortar: GetTargetReleaseAngle not found, Havan may stay on native low aim"); return; }
            var harm = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.mortarangle");
            harm.Patch(gtra, prefix: typeof(SubModule).GetMethod(nameof(GetTargetReleaseAngleMortarPrefix), BindingFlags.NonPublic | BindingFlags.Static));
            _fMissileStartEnt = typeof(RangedSiegeWeapon).GetField("MissileStartingPositionEntityForSimulation", BindingFlags.Instance | BindingFlags.NonPublic);
            _pProjectileObj = typeof(RangedSiegeWeapon).GetProperty("Projectile", I);
            MethodInfo upd = typeof(Trebuchet).GetMethod("UpdateProjectilePosition", I | BindingFlags.DeclaredOnly);
            if (upd != null)
            {
                if (_fMissileStartEnt != null && _pProjectileObj != null)
                {
                    harm.Patch(upd, prefix: typeof(SubModule).GetMethod(nameof(TrebuchetUpdateProjectileMortarPrefix), BindingFlags.NonPublic | BindingFlags.Static));
                    Log("siege mortar: Trebuchet projectile snapped to projectile_leaving_position (muzzle)");
                }
                else Log("siege mortar: muzzle snap members missing (leave=" + (_fMissileStartEnt != null) + " proj=" + (_pProjectileObj != null) + ")");
            }
            else Log("siege mortar: Trebuchet.UpdateProjectilePosition not found");
            // v1.13.49: snap again immediately before AddCustomMissile (Waitingâ†’Shooting can skip parallel tick).
            MethodInfo shoot = typeof(RangedSiegeWeapon).GetMethod("ShootProjectile", I | BindingFlags.DeclaredOnly)
                ?? typeof(RangedSiegeWeapon).GetMethod("ShootProjectile", I);
            if (shoot != null && _fMissileStartEnt != null && _pProjectileObj != null)
            {
                harm.Patch(shoot, prefix: typeof(SubModule).GetMethod(nameof(ShootProjectileMortarMuzzlePrefix), BindingFlags.NonPublic | BindingFlags.Static),
                    postfix: typeof(SubModule).GetMethod(nameof(HavanShootProjectilePostfix), BindingFlags.NonPublic | BindingFlags.Static));
                Log("siege mortar: ShootProjectile muzzle snap armed");
                MethodInfo addMis = typeof(Mission).GetMethod("AddCustomMissile", BindingFlags.Instance | BindingFlags.Public);
                if (addMis != null)
                {
                    harm.Patch(addMis, prefix: typeof(SubModule).GetMethod(nameof(HavanAddMissileStartPrefix), BindingFlags.NonPublic | BindingFlags.Static));
                    Log("siege mortar: havan shell start = muzzle (AddCustomMissile prefix) armed");
                }
                else Log("siege mortar: AddCustomMissile not found, havan start fix OFF");
            }
            else Log("siege mortar: ShootProjectile not found for muzzle snap");
            try { ApplyHavanClusterTargetPatch(); }
            catch (Exception e) { Log("siege mortar: cluster target patch error: " + e.Message); }
            try { ApplyHavanFireControlPatch(); }
            catch (Exception e) { Log("havan fire control patch error: " + e.Message); }
            try
            {
                // v1.13.54: native CanShootAtAgent uses FLAT ray â€” wall defenders fail, open-ground men win.
                // Lob uses CanShootAtPoint (ballistic apex). Trebuchet-only in siege.
                MethodInfo canAg = typeof(RangedSiegeWeapon).GetMethod("CanShootAtAgent", I, null, new[] { typeof(Agent), typeof(int) }, null)
                    ?? typeof(RangedSiegeWeapon).GetMethod("CanShootAtAgent", I);
                if (canAg != null)
                {
                    harm.Patch(canAg, prefix: typeof(SubModule).GetMethod(nameof(CanShootAtAgentHavanPrefix), BindingFlags.NonPublic | BindingFlags.Static));
                    Log("siege mortar: CanShootAtAgent -> ballistic lob (wall clusters allowed)");
                }
                else Log("siege mortar: CanShootAtAgent not found");
            }
            catch (Exception e) { Log("siege mortar: CanShootAtAgent patch error: " + e.Message); }
            _mortarAnglePatched = true;
            Log("siege mortar: GetTargetReleaseAngle -> drag HIGH lob (Havan/Trebuchet only)");
        }

        // Native ThreatSeeker picks a random/near unit in the formation â€” often a gap. Prefer densest 6 m pocket.
        private static FieldInfo _fThreatSeekerWeapon;
        private static void ApplyHavanClusterTargetPatch()
        {
            Type seeker = typeof(RangedSiegeWeaponAi).GetNestedType("ThreatSeeker", BindingFlags.Public | BindingFlags.NonPublic);
            if (seeker == null) { Log("siege mortar: ThreatSeeker type missing"); return; }
            MethodInfo prep = seeker.GetMethod("PrepareTargetFromTask", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _fThreatSeekerWeapon = seeker.GetField("Weapon", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prep == null || _fThreatSeekerWeapon == null) { Log("siege mortar: ThreatSeeker.PrepareTargetFromTask missing"); return; }
            new HarmonyProxy("DedicatedServer.EOE1700CoopClient.havancluster").Patch(prep,
                postfix: typeof(SubModule).GetMethod(nameof(HavanClusterTargetPostfix), BindingFlags.NonPublic | BindingFlags.Static));
            Log("siege mortar: Havan aims densest pocket in defender formation");
        }

        // Flat ray from muzzle to capsule hits parapet; lob clears the wall â€” use ballistic CanShootAtPoint.
        private static bool CanShootAtAgentHavanPrefix(RangedSiegeWeapon __instance, Agent agent, ref bool __result)
        {
            try
            {
                if (!MortarActiveNow() || __instance == null || agent == null) return true;
                string tn = __instance.GetType().Name ?? "";
                if (tn.IndexOf("Trebuchet", StringComparison.OrdinalIgnoreCase) < 0) return true;
                __result = __instance.CanShootAtPoint(agent.CollisionCapsuleCenter);
                return false;
            }
            catch { return true; }
        }

        private static void HavanClusterTargetPostfix(object __instance, Threat __result)
        {
            try
            {
                if (!MortarActiveNow() || __result == null || __result.Formation == null) return;
                var w = _fThreatSeekerWeapon?.GetValue(__instance) as RangedSiegeWeapon;
                if (w == null || !HavanAuthorityHere(w)) return; // Co-op: only the simulating client mutates AI target
                string tn = w.GetType().Name ?? "";
                if (tn.IndexOf("Trebuchet", StringComparison.OrdinalIgnoreCase) < 0) return;
                Formation f = __result.Formation;
                var bag = new List<Agent>(64);
                var detached = new List<Agent>(32);
                f.ApplyActionOnEachUnit(a =>
                {
                    if (a == null || !a.IsActive() || !a.IsHuman) return;
                    bag.Add(a);
                    if (a.Detachment != null) detached.Add(a);
                });
                // Prefer wall/detached pocket when present (native often sticks to open-line nearest man).
                var pool = detached.Count >= 3 ? detached : bag;
                if (pool.Count == 0) return;
                Agent best = null; float bestDens = -1f;
                int step = Math.Max(1, pool.Count / 80);
                for (int i = 0; i < pool.Count; i += step)
                {
                    Vec2 p = pool[i].Position.AsVec2; float dens = 0f;
                    for (int j = 0; j < pool.Count; j++)
                        if (pool[j].Position.AsVec2.DistanceSquared(p) < 36f) dens += 1f;
                    if (dens <= bestDens) continue;
                    if (!w.CanShootAtPoint(pool[i].CollisionCapsuleCenter)) continue;
                    bestDens = dens; best = pool[i];
                }
                if (best == null) return;
                __result.Agent = best;
                if (_mortarLogs < 20)
                    Log("havan cluster: formation " + f.FormationIndex + " densest=" + bestDens.ToString("F0") + " men/6m"
                        + (detached.Count >= 3 ? " (wall/detached)" : ""));
            }
            catch { }
        }

        // Siege Havan only: drag HIGH lob in mortar elev window. Ballista69/Mangonel/field unchanged.
        private static bool GetTargetReleaseAngleMortarPrefix(RangedSiegeWeapon __instance, Vec3 target, ref float __result)
        {
            try
            {
                if (!MortarActiveNow() || __instance == null) return true;
                string tn = __instance.GetType().Name ?? "";
                if (tn.IndexOf("Trebuchet", StringComparison.OrdinalIgnoreCase) < 0) return true;
                Vec3 start = _pStart != null ? (Vec3)_pStart.GetValue(__instance, null) : __instance.ProjectileEntityCurrentGlobalPosition;
                float ra = MortarReleaseAngle(start, target, __instance);
                if (float.IsNaN(ra)) return true;
                if (ra > __instance.TopReleaseAngleRestriction || ra < __instance.BottomReleaseAngleRestriction) return true;
                _havanPendingAim = target;
                _havanPendingAimSet = true;
                __result = ra;
                return false;
            }
            catch { return true; }
        }

        // Siege only: keep pot at leaving/muzzle instead of invisible sling bone.
        private static bool TrebuchetUpdateProjectileMortarPrefix(object __instance)
        {
            try
            {
                if (!MortarActiveNow() || __instance == null) return true;
                if (!TrySnapProjectileToLeaving(__instance)) return true;
                return false;
            }
            catch { return true; }
        }

        // v1.13.49: last chance â€” ShootProjectile reads ProjectileEntityCurrentGlobalPosition for AddCustomMissile.
        // v1.13.52: mark shot for impact telemetry (rgl_20624 had zero havan hit/short lines).
        // v1.13.53: Co-op â€” only authority client marks fire (no double telemetry / FX on replica).
        private static void ShootProjectileMortarMuzzlePrefix(RangedSiegeWeapon __instance)
        {
            try
            {
                if (!MortarActiveNow() || __instance == null) return;
                string tn = __instance.GetType().Name ?? "";
                if (tn.IndexOf("Trebuchet", StringComparison.OrdinalIgnoreCase) < 0) return;
                TrySnapProjectileToLeaving(__instance);
                HavanPrepareStart(__instance);   // v1.13.60: real start fix (AddCustomMissile prefix), every PC
                if (HavanAuthorityHere(__instance)) { _pendingHavanFire = true; _havanFiringWeapon = __instance; }
            }
            catch { }
        }

        private static bool TrySnapProjectileToLeaving(object weapon)
        {
            if (_fMissileStartEnt == null || _pProjectileObj == null || weapon == null) return false;
            object leave = _fMissileStartEnt.GetValue(weapon);
            object projObj = _pProjectileObj.GetValue(weapon, null);
            if (leave == null || projObj == null) return false;
            PropertyInfo pGe = projObj.GetType().GetProperty("GameEntity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            object pe = pGe?.GetValue(projObj, null);
            if (pe == null) return false;
            MethodInfo getGf = leave.GetType().GetMethod("GetGlobalFrame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (getGf == null) return false;
            MatrixFrame gf = (MatrixFrame)getGf.Invoke(leave, null);
            MethodInfo setGf = pe.GetType().GetMethod("SetGlobalFrame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(MatrixFrame).MakeByRefType() }, null)
                ?? pe.GetType().GetMethod("SetGlobalFrame", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(MatrixFrame) }, null);
            if (setGf == null) return false;
            object[] args = { gf };
            setGf.Invoke(pe, args);
            return true;
        }

        // v1.13.30: 07.12 03:39 log: 6 balls hit OUR OWN men 2-6 m in front of the gun (the ball stops there, a wasted shot).
        // The mod fires as soon as the barrel is on target (FieldBallista3AI: AimAtThreat true -> Shoot). While one of our
        // men stands in the first 20 m of the shot line (within 1.2 m of it), AimAtThreat now answers "not yet".
        private static bool _holdForFriends = true;
        private static int _holdLogs;
        private static readonly Dictionary<object, float> _holdSince = new Dictionary<object, float>();
        // v1.13.37: rate of fire. 07.12 21:55 log: an Ottoman gun fired every ~6 s (#7: 21:55:05.46 -> 21:55:11.38), about
        // 10 shots a minute; drilled crews of the period managed 2-3 aimed shots a minute, 4-5 at most. A gun now waits at
        // least top_atis_arasi seconds after its last shot before the AI may fire again (Ottoman gunners: divided by
        // osmanli_dolum_hizi). The reload animation itself is unchanged; this only holds the "ready" answer.
        private static float _minShotInterval = 12f;
        private static readonly Dictionary<object, float> _lastShotAt = new Dictionary<object, float>();
        private static int _intervalLogs;
        private static Mission _intervalMission;
        internal static void NoteShot(object w, Agent pilot)
        {
            Mission m = Mission.Current; if (m == null || w == null) return;
            float now = m.CurrentTime;
            if (_lastShotAt.TryGetValue(w, out float last) && _intervalLogs++ < 30)
                Log("cannon shot interval " + (now - last).ToString("F1") + " s" + (IsOttomanGunner(pilot) ? " (Ottoman)" : ""));
            _lastShotAt[w] = now;
        }
        private static void HoldFirePostfix(object __instance, ref bool __result)
        {
            if (!__result) return;
            if (__instance is RangedSiegeWeapon rw0 && _lastAim.TryGetValue(rw0, out Vec3 aim0) && OutsideTraverse(rw0, aim0, out float off0))
            {
                __result = false;
                if (_arcLogs++ < 15) Log("cannon holds fire: target " + off0.ToString("F0") + " deg off the gun, outside its traverse (would fire into empty ground)");
                return;
            }
            if (_minShotInterval > 0f && Mission.Current != null && _lastShotAt.TryGetValue(__instance, out float lastShot))
            {
                Agent pl = (__instance as UsableMachine)?.PilotAgent;
                float need = _minShotInterval / (IsOttomanGunner(pl) ? Math.Max(0.2f, _ottoReload) : 1f);
                if (Mission.Current.CurrentTime - lastShot < need) { __result = false; return; }
            }
            if (_arcCheck && __instance is RangedSiegeWeapon rwm && Mission.Current != null && _lastAim.TryGetValue(rwm, out Vec3 aimM) && !MortarActiveNow())
            {
                float nowM = Mission.Current.CurrentTime;
                if (MuzzleBlocked(rwm, aimM, out float blockAt))
                {
                    // At most 10 s in a row, like the own-men hold, so a gun never stays silent for good; the AI re-picks meanwhile.
                    if (!_muzzleHoldSince.TryGetValue(rwm, out float since) || nowM - since > 25f) { _muzzleHoldSince[rwm] = nowM; since = nowM; }
                    if (nowM - since <= 10f)
                    {
                        __result = false;
                        if (_muzzleLogs++ < 20) Log("cannon holds fire: ground/obstacle " + blockAt.ToString("F1") + " m in front of the muzzle on the aimed arc (the ball would hit it)");
                        return;
                    }
                    if (_muzzleLogs++ < 20) Log("cannon muzzle hold expired after 10 s, firing anyway (obstacle " + blockAt.ToString("F1") + " m)");
                }
                else _muzzleHoldSince.Remove(rwm);
            }
            if (!_holdForFriends) return;
            try
            {
                var w = __instance as RangedSiegeWeapon;
                Mission m = Mission.Current;
                if (w == null || m == null || w.PilotAgent?.Team == null) return;
                if (!_lastAim.TryGetValue(w, out Vec3 aim)) return;
                Vec3 muzzle = w.ProjectileEntityCurrentGlobalPosition;
                Vec2 dir = aim.AsVec2 - muzzle.AsVec2; if (dir.Normalize() < 1f) return;
                var near = new MBList<Agent>();
                m.GetNearbyAgents(muzzle.AsVec2 + dir * 10f, 11f, near);
                Team team = w.PilotAgent.Team;
                foreach (Agent a in near)
                {
                    if (a == null || !a.IsActive() || a == w.PilotAgent || a.Team == null || !a.Team.IsFriendOf(team)) continue;
                    Vec2 rel = a.Position.AsVec2 - muzzle.AsVec2;
                    float along = Vec2.DotProduct(rel, dir);
                    if (along < 1.5f || along > 20f) continue;
                    float side = Math.Abs(rel.x * dir.y - rel.y * dir.x);
                    if (side > 1.2f) continue;
                    float now = m.CurrentTime;
                    if (!_holdSince.TryGetValue(w, out float since) || now - since > 30f) { _holdSince[w] = now; since = now; }
                    if (now - since > 8f) return;            // never block a gun for more than 8 s in a row
                    __result = false;
                    if (_holdLogs++ < 15) Log("cannon holds fire: own man " + along.ToString("F0") + " m in front of the muzzle");
                    return;
                }
                _holdSince.Remove(w);
            }
            catch (Exception e) { if (_holdLogs++ < 15) Log("hold fire check error: " + e.Message); }
        }

        private static bool _vacuumAim = true, _arcCheck = true;
        // v1.13.30: 07.12 03:39 log, 40 round shots aimed 440-523 m with the v1.13.27 vacuum angle: every ball landed
        // 170-240 m SHORT (sideways under 3 m). So the ball DOES lose speed in the air; the v1.13.27 conclusion (no air
        // friction) came from short shots and was wrong. Native managed_core_parameters.xml documents the drag as
        // speed -= k * speed^2 * dt (AirFrictionBoulder 0.003); fitting those 40 shots gives k = 0.0024 at 110 m/s.
        // The aim angle is now found by simulating that flight (top_hava_surtunmesi = k, 0 = vacuum). With that drag the
        // ball cannot go further than about 440 m, so groups beyond the reach are no longer chosen as targets.
        // v1.13.33: 07.12 04:22 log (40 shots with the 0.0024 model): 120-170 m +25..+36 m LONG, 230 m +14, 300 m 0,
        // 360 m -20, 430 m -43 SHORT. One flight model fits these AND the 03:39 shots (440-523 m) within a few metres:
        // drag 0.0039 with an effective launch speed 1.22 x the cannon's speed (134 instead of 110 m/s).
        private static float _airK = 0.0039f, _aimSpeedMul = 1.24f;
        // v1.13.34: the drag of a missile comes from WeaponData.AirFrictionConstant (MissionWeapon.GetWeaponData:
        // ItemObject.GetAirFrictionConstant(Boulder) = AirFrictionBoulder 0.003), so the reach of ~386 m is a game value,
        // not a law. Field cannon balls (fired by Ballista69, also the mirror balls on the other PC) now get
        // top_gulle_surtunme (default 0.001 -> about 740 m reach) through MissionWeapon.OnGetWeaponDataHandler. Siege
        // engines that use the same ammo keep 0.003 (their aim assumes it). The measured flight drag was 1.3 x the
        // nominal value (0.0039 for 0.003), so the aim model uses _ballDrag * 1.3.
        // v1.13.36: 07.12 19:57 log (38 shots with drag 0.001): aimed with 0.0013 the balls fell 31-58 m short at 360-430 m.
        // Fit of all three measured battles (03:39 drag 0.003 vacuum aim 23 shots, 04:22 drag 0.003 40 shots, 19:57 drag 0.001
        // 38 shots): launch speed 1.24 x (136 m/s), real drag 0.0040 for the game's 0.003 and 0.0019 for 0.001, i.e. the
        // game value + 0.00095 (rms 5 m and 12 m). The aim model now uses game value + DragOffset.
        private const float DragOffset = 0.00095f;
        private static float _ballDrag = 0.001f;
        [ThreadStatic] private static bool _lowDragShot;
        public static void BeginCannonSpawn() { _lowDragShot = true; }
        public static void EndCannonSpawn() { _lowDragShot = false; _spawnDrag = 0f; }
        private static bool _dragHooked; private static int _dragLogs;
        private static void HookBallDrag()
        {
            if (_dragHooked || _ballDrag <= 0f) return;
            _dragHooked = true;
            MissionWeapon.OnGetWeaponDataHandler += BallDragHandler;
            Log("field cannon ball drag " + _ballDrag.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + " (game 0.003), aim drag " +
                _airK.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + ", reach about " + MaxReach(110f).ToString("F0") + " m at 110 m/s");
        }
        private static void BallDragHandler(ref WeaponData weaponData, MissionWeapon weapon, bool isFemale, Banner banner, bool needBatchedVersion)
        {
            if (!_lowDragShot && _pendingShot == null) return;
            if (weapon.Item == null || !IsCannonAmmo(weapon.Item.StringId)) return;
            weaponData.AirFrictionConstant = (_lowDragShot && _spawnDrag > 0f) ? _spawnDrag : _ballDrag;   // v1.13.58: mirror uses the owner's drag
            if (_dragLogs++ < 3) Log("cannon ball drag set to " + _ballDrag.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + " for " + weapon.Item.StringId);
        }
        private static readonly Dictionary<long, float> _dragCache = new Dictionary<long, float>();
        private static readonly Dictionary<int, float> _reachCache = new Dictionary<int, float>();

        // height of the ball when it has flown dx metres horizontally (NaN if it never gets there / falls below -200 m)
        private static float SimHeightAt(float theta, float v, float k, float dx)
        {
            const float g = 9.806f, dt = 0.01f;
            float vx = v * (float)Math.Cos(theta), vz = v * (float)Math.Sin(theta), x = 0f, z = 0f;
            for (int i = 0; i < 3000; i++)
            {
                float s = (float)Math.Sqrt(vx * vx + vz * vz);
                float nvx = vx - k * s * vx * dt, nvz = vz - (g + k * s * vz) * dt;
                float nx = x + nvx * dt, nz = z + nvz * dt;
                if (nx >= dx) { float f = (dx - x) / Math.Max(1e-4f, nx - x); return z + (nz - z) * f; }
                if (nz < -200f || nvx < 0.5f) return float.NaN;
                vx = nvx; vz = nvz; x = nx; z = nz;
            }
            return float.NaN;
        }

        internal static float MaxReach(float v)
        {
            v *= _aimSpeedMul;
            if (_airK <= 0f) return v * v / 9.806f;
            int key = (int)(v * 10f);
            if (_reachCache.TryGetValue(key, out float r)) return r;
            float best = 0f;
            for (float th = 0.05f; th < 0.8f; th += 0.02f)
            {
                // largest flat distance at which the ball is still above ground
                float lo = 0f, hi = 3000f;
                for (int it = 0; it < 18; it++) { float mid = (lo + hi) * 0.5f; float h = SimHeightAt(th, v, _airK, mid); if (!float.IsNaN(h) && h >= 0f) lo = mid; else hi = mid; }
                if (lo > best) best = lo;
            }
            _reachCache[key] = best;
            return best;
        }

        // tan of the LOW launch angle that reaches target from start with air drag (NaN if out of reach)
        internal static float DragTan(Vec3 start, Vec3 target, float v) => DragTanSolve(start, target, v, high: false);
        // v1.13.43: HIGH (lob / mortar) solution â€” second root; preferred in siege mortar mode.
        internal static float DragTanHigh(Vec3 start, Vec3 target, float v) => DragTanSolve(start, target, v, high: true);
        private static float DragTanSolve(Vec3 start, Vec3 target, float v, bool high)
        {
            if (_airK <= 0f) return VacuumTan(start, target, v, high);
            v *= _aimSpeedMul;
            float dx = (target.AsVec2 - start.AsVec2).Length, dy = target.z - start.z;
            if (dx < 1f || v <= 1f) return float.NaN;
            long key = ((long)(high ? 1 : 0) << 62) ^ ((long)(int)(v * 2f) << 40) ^ ((long)(int)(dx * 2f) << 16) ^ (long)(uint)(int)((dy + 500f) * 4f);
            if (_dragCache.TryGetValue(key, out float c)) return c;
            if (_dragCache.Count > 20000) _dragCache.Clear();
            float res = float.NaN;
            float thMax = high ? 1.15f : 0.8f;
            float prevTh = high ? 1.15f : -0.6f, prevH = SimHeightAt(prevTh, v, _airK, dx);
            float step = high ? -0.02f : 0.02f;
            for (float th = prevTh + step; high ? th >= 0.05f : th <= thMax; th += step)
            {
                float h = SimHeightAt(th, v, _airK, dx);
                if (!float.IsNaN(prevH) && !float.IsNaN(h))
                {
                    bool cross = high
                        ? (prevH >= dy && h < dy)          // descending through target height
                        : (prevH < dy && h >= dy);         // rising through target height
                    if (cross)
                    {
                        float lo = high ? th : prevTh, hi = high ? prevTh : th;
                        for (int it = 0; it < 14; it++)
                        {
                            float mid = (lo + hi) * 0.5f;
                            float hm = SimHeightAt(mid, v, _airK, dx);
                            if (high)
                            {
                                if (!float.IsNaN(hm) && hm >= dy) hi = mid; else lo = mid;
                            }
                            else
                            {
                                if (!float.IsNaN(hm) && hm >= dy) hi = mid; else lo = mid;
                            }
                        }
                        res = (float)Math.Tan(hi);
                        break;
                    }
                }
                prevTh = th; prevH = h;
            }
            _dragCache[key] = res;
            return res;
        }
        internal static float VacuumTan(Vec3 start, Vec3 target, float v) => VacuumTan(start, target, v, high: false);
        internal static float VacuumTan(Vec3 start, Vec3 target, float v, bool high)
        {
            const float g = 9.806f;
            float dx = (target.AsVec2 - start.AsVec2).Length, dy = target.z - start.z;
            if (dx < 1f || v <= 1f) return float.NaN;
            float v2 = v * v, disc = v2 * v2 - g * (g * dx * dx + 2f * dy * v2);
            if (disc < 0f) return float.NaN;
            float root = (float)Math.Sqrt(disc);
            return high ? (v2 + root) / (g * dx) : (v2 - root) / (g * dx);
        }

        // v1.13.27: 07.12 02:57 log: about 1 ball in 4 hit something 50-130 m in front of the gun at 2-18 m height (trees),
        // never reaching the target. Before a group is chosen, its ballistic arc is checked with ray casts; a group behind
        // trees (or a hill) is skipped. Results are cached for 1.5 s per gun and group.
        private static readonly Dictionary<long, KeyValuePair<float, bool>> _arcCache = new Dictionary<long, KeyValuePair<float, bool>>();
        private static Mission _arcMission;
        private static int _arcBlockedLogs;
        // v1.13.55: is the aimed arc blocked within the first 25 m (at most 30 % of the distance) in front of the muzzle?
        // Same flight model as AimPrefix/ArcBlocked; the gun's own entity is ignored. Cached 1 s per gun.
        private static int _muzzleLogs;
        private static readonly Dictionary<RangedSiegeWeapon, KeyValuePair<float, float>> _muzzleCache = new Dictionary<RangedSiegeWeapon, KeyValuePair<float, float>>();
        private static readonly Dictionary<RangedSiegeWeapon, Vec3> _muzzleCacheAim = new Dictionary<RangedSiegeWeapon, Vec3>();
        private static readonly Dictionary<RangedSiegeWeapon, float> _muzzleHoldSince = new Dictionary<RangedSiegeWeapon, float>();
        private static Mission _muzzleMission;
        // Like RangedSiegeWeapon's own check: a hit on a child entity of the gun (barrel, carriage, limber) is not an obstacle.
        private static bool IsOwnGunPart(RangedSiegeWeapon w, TaleWorlds.Engine.GameEntity hit)
        {
            try { return hit != null && w?.GameEntity != null && hit.Root == w.GameEntity.Root; } catch { return false; }
        }

        private static bool MuzzleBlocked(RangedSiegeWeapon w, Vec3 target, out float blockAt)
        {
            blockAt = -1f;
            try
            {
                Mission m = Mission.Current;
                if (m == null || w == null || _pStart == null || _pShootingSpeed == null) return false;
                if (!ReferenceEquals(_muzzleMission, m)) { _muzzleMission = m; _muzzleCache.Clear(); _muzzleCacheAim.Clear(); _muzzleHoldSince.Clear(); }
                float now = m.CurrentTime;
                if (_muzzleCache.TryGetValue(w, out var c) && now - c.Key < 1f && _muzzleCacheAim.TryGetValue(w, out Vec3 ca) && ca.Distance(target) < 3f)
                { blockAt = c.Value; return blockAt >= 0f; }
                Vec3 start = (Vec3)_pStart.GetValue(w, null);
                float speed = (float)_pShootingSpeed.GetValue(w, null);
                Vec2 d = target.AsVec2 - start.AsVec2; float dx = d.Normalize();
                float res = -1f;
                if (dx > 8f)
                {
                    float tanA = DragTan(start, target, speed);
                    if (!float.IsNaN(tanA))
                    {
                        float theta = (float)Math.Atan(tanA);
                        float span = Math.Min(25f, dx * 0.3f);
                        const int N = 5;
                        float x0 = 1.5f;
                        float h0 = SimHeightAt(theta, speed * _aimSpeedMul, Math.Max(0f, _airK), x0);
                        if (!float.IsNaN(h0))
                        {
                            Vec3 prev = new Vec3(start.AsVec2 + d * x0, start.z + h0, -1f);
                            for (int i = 1; i <= N; i++)
                            {
                                float x = x0 + (span - x0) * i / N;
                                float hz = SimHeightAt(theta, speed * _aimSpeedMul, Math.Max(0f, _airK), x); if (float.IsNaN(hz)) break;
                                Vec3 p = new Vec3(start.AsVec2 + d * x, start.z + hz, -1f);
                                if (m.Scene.RayCastForClosestEntityOrTerrainIgnoreEntity(in prev, in p, w.GameEntity.Root, out float hitDist, out TaleWorlds.Engine.GameEntity hitEnt, 0.15f)
                                    && !IsOwnGunPart(w, hitEnt))
                                { res = (prev.AsVec2 - start.AsVec2).Length + hitDist; break; }
                                prev = p;
                            }
                        }
                    }
                }
                _muzzleCache[w] = new KeyValuePair<float, float>(now, res);
                _muzzleCacheAim[w] = target;
                blockAt = res;
                return res >= 0f;
            }
            catch (Exception e) { if (_muzzleLogs++ < 20) Log("muzzle check error: " + e.Message); return false; }
        }

        private static bool ArcBlocked(RangedSiegeWeapon w, Vec3 start, Vec3 target, int formationKey)
        {
            Mission m = Mission.Current;
            if (!ReferenceEquals(_arcMission, m)) { _arcMission = m; _arcCache.Clear(); }
            long key = ((long)w.Id.Id << 20) ^ (uint)formationKey;
            float now = m.CurrentTime;
            if (_arcCache.TryGetValue(key, out var c) && now - c.Key < 1.5f) return c.Value;
            bool blocked = false;
            float speed = _pShootingSpeed != null ? (float)_pShootingSpeed.GetValue(w, null) : 110f;
            float tanA = DragTan(start, target, speed);
            if (!float.IsNaN(tanA))
            {
                Vec2 d = target.AsVec2 - start.AsVec2; float dx = d.Normalize();
                float theta = (float)Math.Atan(tanA);
                // v1.13.55: the first segment (up to dx/10, 13-29 m for 130-290 m shots) used to be skipped. 11.12 20:24-22:39
                // log (rgl_log_12928): about 22 of 38 field balls hit the ground 3-10 m in front of the muzzle 0.1 s after the
                // shot (sideways exactly 0) - guns behind a crest fired into it. Now checked from 1.5 m in front of the muzzle.
                float x0 = Math.Min(1.5f, dx * 0.05f);
                float hz0 = SimHeightAt(theta, speed * _aimSpeedMul, Math.Max(0f, _airK), x0);
                Vec3 prev = float.IsNaN(hz0) ? start : new Vec3(start.AsVec2 + d * x0, start.z + hz0, -1f);
                const int N = 10;
                for (int i = 1; i <= N && !blocked; i++)
                {
                    float x = dx * i / N; if (i == N) break;                       // last segment ends in the target area
                    float hz = SimHeightAt(theta, speed * _aimSpeedMul, Math.Max(0f, _airK), x); if (float.IsNaN(hz)) break;
                    Vec3 p = new Vec3(start.AsVec2 + d * x, start.z + hz, -1f);
                    if (m.Scene.RayCastForClosestEntityOrTerrainIgnoreEntity(in prev, in p, w.GameEntity.Root, out float hitDist, out TaleWorlds.Engine.GameEntity arcHit, 0.15f)
                        && !IsOwnGunPart(w, arcHit))
                    {
                        float along = (prev.AsVec2 - start.AsVec2).Length + hitDist;
                        if (along < dx * 0.85f) blocked = true;
                    }
                    prev = p;
                }
            }
            _arcCache[key] = new KeyValuePair<float, bool>(now, blocked);
            return blocked;
        }

        private static bool AimPrefix(object __instance, Threat target, ref float localTargetDirection, ref float localTargetAngle)
        {
            try
            {
                var w = __instance as RangedSiegeWeapon;
                Mission m = Mission.Current;
                if (w == null || m == null || target == null) return true;
                Vec3 est = (Vec3)_mEstPoint.Invoke(__instance, new object[] { target });
                Vec3 start = (Vec3)_pStart.GetValue(__instance, null);
                float ground = m.Scene.GetGroundHeightAtPosition(est + new Vec3(0f, 0f, 0.5f, -1f));
                Vec3 aim = est;
                // Field + siege Ballista69: low skim (v1.13.48 â€” steep HIGH lob is Trebuchet/Havan only).
                if (ground <= est.z + 0.5f && ground >= est.z - 3f) aim.z = ground + _aimHeight;
                Vec2 back = start.AsVec2 - est.AsVec2;
                float d = back.Normalize();
                if (d > _aimShort * 4f) aim += new Vec3(back * _aimShort, 0f, -1f);
                float speed = (float)_pShootingSpeed.GetValue(__instance, null);
                float tanA = DragTan(start, aim, speed);
                bool vac = !float.IsNaN(tanA) && _vacuumAim;
                float ra = vac ? (float)Math.Atan(tanA) : w.GetTargetReleaseAngle(aim);
                if (float.IsNaN(ra) || ra > (float)Math.PI / 2f) return true;           // out of reach: let the mod decide
                _lastAim[w] = aim;
                Vec3 flat = aim - start; flat = new Vec3(flat.AsVec2, 0f, -1f);
                Vec3 v = flat.NormalizedCopy();
                v += new Vec3(0f, 0f, vac ? tanA : MathF.Sin(ra), -1f);
                v.Normalize();
                Vec3 gv = (Vec3)_mGlobalVelocity.Invoke(__instance, null);
                v *= speed;
                v -= new Vec3(gv.AsVec2, 0f, -1f);
                v.Normalize();
                object[] args = { v, 0f, 0f };
                _mLocalAngles.Invoke(__instance, args);
                localTargetDirection = (float)args[1];
                localTargetAngle = (float)args[2];
                return false;
            }
            catch (Exception e)
            {
                if (_aimErr++ < 3) Log("cannon low aim error, mod aim used: " + (e.InnerException ?? e).Message);
                return true;
            }
        }

        internal sealed class GrenadeSoundLogic : MissionLogic
        {
            private sealed class Pending { public TaleWorlds.Engine.SoundEvent Ev; public float T; public bool Checked; public Vec3 Pos; public int Id; public bool PlayOk; public string What; }
            private static GrenadeSoundLogic _current;
            private readonly List<Pending> _list = new List<Pending>();
            private static int _logged;
            private static readonly Dictionary<string, int> _checksPerType = new Dictionary<string, int>();

            public override void AfterStart() { _current = this; }

            // v1.13.5: log 05.12 16:18-16:20: every grenade event reported Play()=True and IsPlaying()=True but
            // GetEventMinMaxDistance()=(-1,-1). Our own module_sounds (eoe_*) are declared is_2d="false" and, unlike
            // the FMOD events we override (event:/voice/...), they have no 3D distance range, so they play at zero
            // volume. Europe1700's own sounds that are heard (cla_cannon_1, muskets) are not declared is_2d="false".
            // Fix: give each 3D one-shot an explicit min/max distance before Play(); if the engine still reports no
            // range, play it as a 2D sound so it is heard.
            internal static void Play(Mission m, int id, Vec3 pos) { PlayAt(m, id, pos, 12f, 250f, "grenade"); }   // v1.13.9: full volume within 12 m (was 3 m)

            private static int _twoDChecks;
            internal static void Track(TaleWorlds.Engine.SoundEvent ev, bool ok, int id)
            {
                var self = _current;
                if (self == null || self.Mission == null) { try { ev.Release(); } catch { } return; }
                // Checked=false only for the first few so the log shows whether the 2D copy is really playing; never re-played.
                self._list.Add(new Pending { Ev = ev, T = self.Mission.CurrentTime, Pos = Agent.Main != null ? Agent.Main.Position : Vec3.Zero, Id = -1, PlayOk = ok, What = "2D layer", Checked = _twoDChecks++ >= 6 });
            }

            internal static void PlayAt(Mission m, int id, Vec3 pos, float minDist, float maxDist, string what)
            {
                var self = _current;
                if (self == null || self.Mission != m) { Play2D(id); if (_logged++ < 3) Log(what + " sound: logic missing, 2D used"); return; }
                var ev = TaleWorlds.Engine.SoundEvent.CreateEvent(id, m.Scene);
                if (ev == null || ev.IsNullSoundEvent()) { if (_logged++ < 10) Log(what + " sound: CreateEvent(" + id + ") gave no event, 2D fallback"); Play2D(id); return; }
                ev.SetPosition(pos);
                ev.SetEventMinMaxDistance(new Vec3(minDist, maxDist, 0f));
                Vec3 mm = ev.GetEventMinMaxDistance();
                if (mm.y <= 0f)
                {
                    if (_logged++ < 15) Log(what + " sound: no 3D range after SetEventMinMaxDistance (" + mm + "), 2D used");
                    ev.Release();
                    Play2D(id);
                    return;
                }
                bool ok = ev.Play();
                self._list.Add(new Pending { Ev = ev, T = m.CurrentTime, Pos = pos, Id = id, PlayOk = ok, What = what });
            }

            public override void OnMissionTick(float dt)
            {
                float now = Mission.CurrentTime;
                for (int i = _list.Count - 1; i >= 0; i--)
                {
                    var p = _list[i];
                    try
                    {
                        if (!p.Checked && now - p.T >= 0.15f)
                        {
                            p.Checked = true;
                            bool playing = p.Ev.IsPlaying();
                            Agent me = Agent.Main;
                            _checksPerType.TryGetValue(p.What ?? "?", out int nlog); _checksPerType[p.What ?? "?"] = nlog + 1;
                            if (nlog < 8)
                                Log(p.What + " sound check: Play()=" + p.PlayOk + " playing=" + playing + " minmax=" + p.Ev.GetEventMinMaxDistance() +
                                    " dist=" + (me != null ? me.Position.Distance(p.Pos).ToString("F1") : "?"));
                            if (!playing && p.Id >= 0) Play2D(p.Id);
                        }
                        if (now - p.T > 6f) { p.Ev.Stop(); p.Ev.Release(); _list.RemoveAt(i); }
                    }
                    catch { _list.RemoveAt(i); }
                }
            }

            public override void OnRemoveBehavior()
            {
                foreach (var p in _list) { try { p.Ev.Stop(); p.Ev.Release(); } catch { } }
                _list.Clear();
                if (ReferenceEquals(_current, this)) _current = null;
                base.OnRemoveBehavior();
            }
        }

        // ---------- cannon sounds (v1.9.0) ----------
        private static bool _cannonImpactSound = true;
        private static bool _cannonWhistle = true;
        private static string[] _cannonAmmoIds = new[] { "ballista_projectile_burning", "bs_cannon_ammo", "boulder", "grapeshot_fire_stack" };
        private static readonly Dictionary<string, int> _soundIds = new Dictionary<string, int>();
        private static readonly HashSet<string> _loggedAmmo = new HashSet<string>();

        private static int SoundId(string name)
        {
            if (!_soundIds.TryGetValue(name, out int id)) { id = TaleWorlds.Engine.SoundEvent.GetEventIdFromString(name); _soundIds[name] = id; Log("sound event " + name + " -> " + id); }
            return id;
        }

        private static bool IsCannonAmmo(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return false;
            foreach (string a in _cannonAmmoIds) if (a == itemId) return true;
            if (itemId.IndexOf("cannon", StringComparison.OrdinalIgnoreCase) >= 0 && _loggedAmmo.Add(itemId))
                Log("note: missile '" + itemId + "' looks like cannon ammo but is not in top_mermi_idleri");
            return false;
        }

        // v1.13.17 diagnostics: every cannonball hit on this PC (who was hit, damage, health left) and cannon kills.
        // Compared between both players' logs this shows whether the other player's cannonballs do damage.
        internal sealed class CannonHitLogic : MissionLogic
        {
            private int _lines, _hits, _kills, _myHits, _myKills;
            private float _damage;
            private float _summaryTimer = 30f;
            private readonly HashSet<Agent> _cannonVictims = new HashSet<Agent>();

            public override void OnAgentHit(Agent affectedAgent, Agent affectorAgent, in MissionWeapon affectorWeapon, in Blow blow, in AttackCollisionData attackCollisionData)
            {
                try
                {
                    string id = affectorWeapon.Item?.StringId;
                    if (!IsCannonAmmo(id) || affectedAgent == null) return;
                    _hits++; _damage += blow.InflictedDamage;
                    bool mine = Agent.Main != null && affectedAgent.Team != null && affectedAgent.Team.IsFriendOf(Agent.Main.Team);
                    if (mine) _myHits++;
                    if (affectedAgent.IsHuman) _cannonVictims.Add(affectedAgent);
                    if (_lines++ < 30)
                        Log("cannon hit: " + (affectedAgent.IsHuman ? "soldier" : "horse") + " of " + (mine ? "MY side" : "enemy side") +
                            " damage=" + blow.InflictedDamage + " health left=" + affectedAgent.Health.ToString("F0") +
                            " shooter side=" + (affectorAgent?.Team != null ? affectorAgent.Team.Side.ToString() : "?") + " ammo=" + id);
                }
                catch (Exception e) { if (_lines++ < 32) Log("cannon hit log error: " + e.Message); }
            }

            public override void OnAgentRemoved(Agent affectedAgent, Agent affectorAgent, AgentState agentState, KillingBlow blow)
            {
                if (affectedAgent == null || !_cannonVictims.Remove(affectedAgent)) return;
                if (agentState == AgentState.Killed || agentState == AgentState.Unconscious)
                {
                    _kills++;
                    if (Agent.Main != null && affectedAgent.Team != null && affectedAgent.Team.IsFriendOf(Agent.Main.Team)) _myKills++;
                }
            }

            public override void OnMissionTick(float dt)
            {
                _summaryTimer -= dt;
                if (_summaryTimer > 0f) return;
                _summaryTimer = 30f;
                Summary();
            }

            public override void OnRemoveBehavior()
            {
                Summary();
                base.OnRemoveBehavior();
            }

            private void Summary()
            {
                if (_hits > 0) Log("cannon hits so far on this PC: " + _hits + " hits (" + _myHits + " on my side), total damage " + _damage.ToString("F0") +
                                   ", soldiers down after a cannon hit: " + _kills + " (" + _myKills + " on my side)");
            }
        }

        internal sealed class CannonWhistleLogic : MissionLogic
        {
            private static CannonWhistleLogic _current;
            private readonly Dictionary<Mission.Missile, TaleWorlds.Engine.SoundEvent> _active = new Dictionary<Mission.Missile, TaleWorlds.Engine.SoundEvent>();
            private readonly HashSet<Mission.Missile> _done = new HashSet<Mission.Missile>();
            private readonly List<Mission.Missile> _tmp = new List<Mission.Missile>();
            private bool _failed;

            public override void AfterStart() { _current = this; }

            internal static void StopFor(Mission.Missile m)
            {
                var c = _current;
                if (c == null) return;
                c._done.Add(m);
                if (c._active.TryGetValue(m, out var ev)) { c._active.Remove(m); Kill(ev); }
            }

            private static void Kill(TaleWorlds.Engine.SoundEvent ev)
            {
                try { if (ev != null) { ev.Stop(); ev.Release(); } } catch { }
            }

            public override void OnMissionTick(float dt)
            {
                if (_failed) return;
                try
                {
                    Mission m = Mission;
                    if (m == null || m.Scene == null) return;
                    _current = this;
                    var list = m.MissilesList;
                    for (int i = 0; i < list.Count; i++)
                    {
                        Mission.Missile mi = list[i];
                        if (mi == null || _done.Contains(mi)) continue;
                        if (_active.TryGetValue(mi, out var ev))
                        {
                            ev.SetPosition(mi.GetPosition());
                            ev.SetVelocity(mi.GetVelocity());
                            continue;
                        }
                        if (mi.Weapon.Item == null || !IsCannonAmmo(mi.Weapon.Item.StringId)) { _done.Add(mi); continue; }
                        int id = SoundId("eoe_top_islik");
                        if (id < 0) { _done.Add(mi); continue; }
                        var nev = TaleWorlds.Engine.SoundEvent.CreateEvent(id, m.Scene);
                        if (nev == null) { _done.Add(mi); continue; }
                        nev.SetPosition(mi.GetPosition());
                        nev.SetVelocity(mi.GetVelocity());
                        nev.SetEventMinMaxDistance(new Vec3(5f, 200f, 0f));
                        nev.Play();
                        _active[mi] = nev;
                    }
                    // missiles that left the list
                    if (_active.Count > 0)
                    {
                        _tmp.Clear();
                        foreach (var kv in _active) if (!ContainsRef(list, kv.Key)) _tmp.Add(kv.Key);
                        foreach (var gone in _tmp) { Kill(_active[gone]); _active.Remove(gone); }
                    }
                    if (_done.Count > 512) _done.RemoveWhere(x => !ContainsRef(list, x));
                }
                catch (Exception e) { _failed = true; Log("cannon whistle disabled after error: " + e.Message); StopAll(); }
            }

            private static bool ContainsRef(MBReadOnlyList<Mission.Missile> list, Mission.Missile x)
            {
                for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], x)) return true;
                return false;
            }

            private void StopAll()
            {
                foreach (var ev in _active.Values) Kill(ev);
                _active.Clear();
            }

            public override void OnRemoveBehavior() { StopAll(); if (ReferenceEquals(_current, this)) _current = null; base.OnRemoveBehavior(); }
        }

        private static void ReadSettings()
        {
            try
            {
                string dir = System.IO.Path.GetDirectoryName(typeof(SubModule).Assembly.Location);   // .../bin/Win64_Shipping_Client
                string file = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, "..", "..", "ModuleData", "ayarlar.txt"));
                if (!System.IO.File.Exists(file)) { Log("settings file not found, using default: " + file); return; }
                try { SettingsHash = ComputeSettingsHash(System.IO.File.ReadAllLines(file)); Log("settings hash " + SettingsHash); } catch (Exception he) { Log("settings hash error: " + he.Message); }
                foreach (string line in System.IO.File.ReadAllLines(file))
                {
                    string l = line.Trim();
                    if (l.Length == 0 || l.StartsWith("#")) continue;
                    int eq = l.IndexOf('=');
                    if (eq > 0 && l.Substring(0, eq).Trim() == "el_bombasi_patlama_efekti") { _grenadeFx = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_mermi_hizi") { if (float.TryParse(l.Substring(eq + 1).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sp) && sp >= 0f) _cannonSpeed = sp; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_yatay_aci") { if (float.TryParse(l.Substring(eq + 1).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ya) && ya >= 0f) _cannonArcDeg = Math.Min(ya, 359f); continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_tam_isabet_her") { if (int.TryParse(l.Substring(eq + 1).Trim(), out int te) && te >= 0) _exactEvery = te; continue; }
                    if (eq > 0)
                    {
                        string key = l.Substring(0, eq).Trim(), val = l.Substring(eq + 1).Trim().Replace(',', '.');
                        bool okf = float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fv) && fv >= 0f;
                        bool known = true;
                        switch (key)
                        {
                            case "top_sekme_mesafe": if (okf) _laneLen = Math.Min(fv, 60f); break;
                            case "top_sekme_hasar": if (okf) _laneDmg = Math.Min(fv, 1000f); break;
                            case "top_sekme_genislik": if (okf) _laneWidth = Math.Min(fv, 3f); break;
                            case "top_sekme_max": if (okf) _laneMax = (int)Math.Min(fv, 40f); break;
                            case "top_sekme_isabet_yakin": if (okf) _laneHitNear = Math.Min(fv, 1f); break;
                            case "top_sekme_isabet_uzak": if (okf) _laneHitFar = Math.Min(fv, 1f); break;
                            case "top_yan_sapma_derece": if (okf) _sideDevDeg = Math.Min(fv, 5f); break;
                            case "top_patlama_yaricap": if (okf) _blastR = Math.Min(fv, 10f); break;
                            case "top_patlama_hasar": if (okf) _blastDmg = Math.Min(fv, 1000f); break;
                            case "top_dost_hasar": _friendDmg = val != "0"; break;
                            case "top_nisan_yer": _aimLow = val != "0"; break;
                            case "top_nisan_kisa_m": if (okf) _aimShort = Math.Min(fv, 15f); break;
                            case "top_nisan_yukseklik": if (okf) _aimHeight = Math.Min(fv, 2f); break;
                            case "top_surtunmesiz_nisan": _vacuumAim = val != "0"; break;
                            case "top_hava_surtunmesi": if (okf) { _airK = Math.Min(fv, 0.02f); _dragCache.Clear(); _reachCache.Clear(); } break;
                            case "top_gulle_surtunme": if (okf) _ballDrag = Math.Min(fv, 0.02f); break;
                            case "top_nisan_hiz_carpan": if (okf && fv > 0.3f) { _aimSpeedMul = Math.Min(fv, 3f); _dragCache.Clear(); _reachCache.Clear(); } break;
                            case "top_onunde_dost_bekle": _holdForFriends = val != "0"; break;
                            case "top_atis_arasi": if (okf) _minShotInterval = Math.Min(fv, 120f); break;
                            case "top_atis_hatti_kontrol": _arcCheck = val != "0"; break;
                            case "top_asagi_aci": if (okf) _depressionDeg = Math.Min(fv, 45f); break;
                            case "top_havan_kusatma": _mortarSiege = val != "0"; break;
                            case "top_havan_hiz": if (okf) _mortarSpeed = Math.Max(30f, Math.Min(fv, 120f)); break;
                            case "top_havan_yukari_aci": if (okf) _mortarTopDeg = Math.Max(50f, Math.Min(fv, 85f)); break;
                            case "top_havan_asagi_aci": if (okf) _mortarBottomDeg = Math.Max(25f, Math.Min(fv, 70f)); break;
                            case "havan_atis_kontrol": _havanFC = val != "0"; break;
                            case "havan_hedef": if (okf) _havanMode = (int)Math.Min(fv, 2f); break;
                            case "havan_patlama_yaricap": if (okf) _havanBlastR = Math.Min(fv, 15f); break;
                            case "havan_patlama_hasar": if (okf) _havanBlastDmg = Math.Min(fv, 1000f); break;
                            case "havan_patlama_max": if (okf) _havanBlastMax = (int)Math.Min(fv, 30f); break;
                            case "havan_duzeltme": _havanAdjust = val != "0"; break;
                            case "havan_dost_mesafe": if (okf) _havanFriendR = Math.Min(fv, 60f); break;
                            case "havan_min_menzil": if (okf) _havanMinRange = Math.Min(fv, 150f); break;
                            case "top_kartec_menzil": if (okf) _canRange = Math.Min(fv, 200f); break;
                            case "top_kartec_aci": if (okf) _canAngleDeg = Math.Min(fv, 30f); break;
                            case "top_kartec_hasar": if (okf) _canDmg = Math.Min(fv, 1000f); break;
                            case "top_kartec_max": if (okf) _canMax = (int)Math.Min(fv, 40f); break;
                            case "top_kartec_parca": if (okf) _canPellets = (int)Math.Min(fv, 100f); break;
                            case "top_kartec_parca_boyut": if (okf) _canPelletScale = Math.Max(0.05f, Math.Min(fv, 2f)); break;
                            case "top_kartec_duman_her": if (okf) _canSmokeEvery = (int)Math.Min(fv, 100f); break;
                            case "top_kartec_gorsel": _canVisual = val != "0"; break;
                            case "top_lord_basina": _perLord = val != "0"; break;
                            case "top_lord_basina_top": if (okf) _perLordMax = (int)Math.Max(1f, Math.Min(fv, 12f)); break;
                            case "top_taraf_max_top": if (okf) _sideMax = (int)Math.Max(1f, Math.Min(fv, 12f)); break;
                            case "top_kartec_gulle_sil": _canRemoveBall = val != "0"; break;
                            case "osmanli_topcu": _otto = val != "0"; break;
                            case "osmanli_sapma_carpan": if (okf) _ottoDev = Math.Min(fv, 2f); break;
                            case "osmanli_tam_isabet_her": if (okf) _ottoExact = (int)Math.Min(fv, 50f); break;
                            case "osmanli_hasar_carpan": if (okf) _ottoDmg = Math.Min(fv, 3f); break;
                            case "osmanli_dolum_hizi": if (okf) _ottoReload = Math.Max(0.2f, Math.Min(fv, 3f)); break;
                            default: known = false; break;
                        }
                        if (known) continue;
                    }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_hedef_secimi") { _crowdTargeting = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "el_bombasi_ses_adi") { string gs = l.Substring(eq + 1).Trim(); if (gs.Length > 0) _grenadeSoundName = gs; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "el_bombasi_patlama_sesi") { _grenadeSound = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "turkce_emir_sesleri") { _turkishOrders = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_coop_senkron") { _cannonSyncEnabled = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "savas_muzigi") { _battleMusic = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_carpma_sesi") { _cannonImpactSound = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_ucus_sesi") { _cannonWhistle = l.Substring(eq + 1).Trim() != "0"; continue; }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "top_mermi_idleri")
                    {
                        var ids = new List<string>();
                        foreach (string part in l.Substring(eq + 1).Split(',')) { string t = part.Trim(); if (t.Length > 0) ids.Add(t); }
                        if (ids.Count > 0) _cannonAmmoIds = ids.ToArray();
                        continue;
                    }
                    if (eq > 0 && l.Substring(0, eq).Trim() == "oldurme_sesi_yuzde")
                    {
                        if (float.TryParse(l.Substring(eq + 1).Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float kv) && kv >= 0f && kv <= 100f) _killVoiceChance = kv / 100f;
                        else Log("bad oldurme_sesi_yuzde value, using default");
                        continue;
                    }
                    if (eq <= 0 || l.Substring(0, eq).Trim() != "top_max_sapma_derece") continue;
                    if (float.TryParse(l.Substring(eq + 1).Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) && v >= 0f && v <= 5f)
                        _maxDeviationDeg = v;
                    else Log("bad top_max_sapma_derece value in " + file + ", using default");
                }
                if (_ballDrag > 0f) { _airK = _ballDrag + DragOffset; _dragCache.Clear(); _reachCache.Clear(); }
            }
            catch (Exception e) { Log("settings read error: " + e.Message); }
        }

        // Same as Ballista69.SetupProjectileToShoot (BattleArtilleryReworked), only the random tilt is scaled.
        private static bool SetupPrefix(object __instance, bool randomizeMissileSpeed, out Vec3 direction, out Mat3 orientation, out float missileBaseSpeed, out float missileShootingSpeed)
        {
            direction = default; orientation = Mat3.Identity; missileBaseSpeed = 0f; missileShootingSpeed = 0f;
            try
            {
                Vec3 globalVelocity = (Vec3)_mGlobalVelocity.Invoke(__instance, null);
                Vec3 shootDir = (Vec3)_pShootingDirection.GetValue(__instance, null);
                float speed = (float)_pShootingSpeed.GetValue(__instance, null);
                Mat3 m = new Mat3 { f = shootDir, u = Vec3.Up };
                m.Orthonormalize();
                m.RotateAboutForward(MBRandom.RandomFloat * ((float)Math.PI * 2f));
                // v1.13.10: every N-th shot of each cannon (top_tam_isabet_her, default 5) flies with no random tilt,
                // i.e. exactly where the mod's ballistic aim points (target position + movement lead).
                // v1.13.28: Ottoman gunners (troop ids artillery_ottoman_*) are the best: less random tilt, more exact shots.
                Agent pilot = (__instance as UsableMachine)?.PilotAgent;
                bool otto = IsOttomanGunner(pilot);
                try { if (!ReferenceEquals(_intervalMission, Mission.Current)) { _intervalMission = Mission.Current; _lastShotAt.Clear(); } NoteShot(__instance, pilot); } catch { }
                int exactEvery = otto && _ottoExact > 0 ? (_exactEvery > 0 ? Math.Min(_exactEvery, _ottoExact) : _ottoExact) : _exactEvery;
                bool exact = false;
                if (exactEvery > 0)
                {
                    if (!ReferenceEquals(_shotMission, Mission.Current)) { _shotMission = Mission.Current; _shotCounts.Clear(); }
                    _shotCounts.TryGetValue(__instance, out int n); n++; _shotCounts[__instance] = n;
                    exact = n % exactEvery == 0;
                    if (exact && _exactLogged++ < 10) Log("cannon exact shot (shot #" + n + " of this cannon, every " + exactEvery + (otto ? ", Ottoman gunner" : "") + ")");
                }
                if (!exact) m.RotateAboutSide(MBMath.ToRadians(MBRandom.RandomFloat * _maxDeviationDeg * (otto ? _ottoDev : 1f)));
                // v1.13.32: sideways scatter (04:03 log: under 1 m at 300 m, too exact for a smoothbore). Normal spread with
                // sigma top_yan_sapma_derece (0.5 deg = about 2.6 m at 300 m); Ottoman gunners x0.6. Exact shots stay exact.
                if (!exact && _sideDevDeg > 0f)
                {
                    float u1 = Math.Max(1e-6f, MBRandom.RandomFloat), u2 = MBRandom.RandomFloat;
                    float gauss = (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
                    gauss = Math.Max(-2.5f, Math.Min(2.5f, gauss));
                    m.RotateAboutUp(MBMath.ToRadians(gauss * _sideDevDeg * (otto ? 0.6f : 1f)));
                }
                if (otto && _ottoLogs++ < 5) Log("Ottoman gunner " + pilot.Character.StringId + " fires: tilt x" + _ottoDev.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + ", exact every " + exactEvery);
                orientation.f = m.f;
                orientation.Orthonormalize();
                direction = speed * orientation.f + globalVelocity;
                missileShootingSpeed = direction.Normalize();
                missileBaseSpeed = speed;
                _pendingShot = __instance as MissionObject;   // v1.13.23: the next AddCustomMissile is this cannon's ball
                // v1.13.28: decide canister BEFORE the ball exists, so Co-op's own AddCustomMissile postfix (which
                // publishes the shot to the other player) already sees the decision through WasCanisterShot.
                _pendingCanister = false;
                try
                {
                    var rw = __instance as RangedSiegeWeapon;
                    if (rw != null && _canRange > 0f && _canMax > 0)
                    {
                        Vec3 muzzle = rw.ProjectileEntityCurrentGlobalPosition;
                        if (CanisterTargets(Mission.Current, pilot, muzzle, direction).Count > 0)
                        {
                            _pendingCanister = true;
                            _canisterShots[rw] = Mission.Current.CurrentTime;
                        }
                    }
                }
                catch (Exception ce) { if (_rsLogs++ < 5) Log("canister decision error: " + ce.Message); }
                return false;
            }
            catch (Exception e)
            {
                if (!_accErrorReported) { _accErrorReported = true; Log("cannon accuracy error, falling back to the mod's own code: " + e); }
                return true;
            }
        }

        private static void TickPostfix(object __instance)
        {
            try
            {
                Mission mission = Mission.Current;
                if (mission == null || mission.IsSiegeBattle || mission.IsNavalBattle || mission.IsNavalRaidBattle) return;
                object session = _pSession.GetValue(__instance, null);
                if (session == null) return;
                if (_pHasInstance == null)
                {
                    Type st = session.GetType();
                    _pHasInstance = st.GetProperty("HasInstance");
                    _pIsLocalHost = st.GetProperty("IsLocalHost");
                    _pHostId = st.GetProperty("HostControllerId");
                }
                if (!(bool)_pHasInstance.GetValue(session, null)) return;
                bool isHost = (bool)_pIsLocalHost.GetValue(session, null);
                bool known = _pHostId.GetValue(session, null) != null;
                _fLocalAuthority.SetValue(null, isHost);
                _fAuthorityKnown.SetValue(null, known);
                if (known && !ReferenceEquals(_reportedMission, mission))
                {
                    _reportedMission = mission;
                    Log("field battle: siege-weapon authority set (localHost=" + isHost + ")");
                    if (isHost)
                        InformationManager.DisplayMessage(new InformationMessage("EOE1700 Co-op fix: topcular bu bilgisayarda calisiyor (host)."));
                }
            }
            catch (Exception e)
            {
                if (!_errorReported) { _errorReported = true; Log("ERROR in tick postfix: " + e); }
            }
        }
    }

    public sealed class HarmonyProxy
    {
        private readonly object _harmony;
        private readonly MethodInfo _patch;
        private readonly Type _hm;

        public HarmonyProxy(string id)
        {
            Type harmonyType = null;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != "0Harmony") continue;
                harmonyType = a.GetType("HarmonyLib.Harmony", false);
                _hm = a.GetType("HarmonyLib.HarmonyMethod", false);
                if (harmonyType != null && _hm != null) break;
            }
            if (harmonyType == null || _hm == null) throw new InvalidOperationException("0Harmony is not loaded");
            _harmony = Activator.CreateInstance(harmonyType, id);
            _patch = harmonyType.GetMethods().First(m =>
            {
                if (m.Name != "Patch") return false;
                ParameterInfo[] ps = m.GetParameters();
                return ps.Length >= 5 && ps[0].ParameterType == typeof(MethodBase) && ps.Skip(1).All(p => p.ParameterType == _hm);
            });
        }

        public void Patch(MethodBase original, MethodInfo prefix = null, MethodInfo postfix = null, MethodInfo finalizer = null)
        {
            // HarmonyLib.Harmony.Patch(original, prefix, postfix, transpiler, finalizer, ...)
            ParameterInfo[] ps = _patch.GetParameters();
            var args = new object[ps.Length];
            args[0] = original;
            for (int i = 1; i < ps.Length; i++)
            {
                string n = (ps[i].Name ?? "").ToLowerInvariant();
                MethodInfo m = null;
                if (n == "prefix" || (n.Length == 0 && i == 1)) m = prefix;
                else if (n == "postfix" || (n.Length == 0 && i == 2)) m = postfix;
                else if (n == "finalizer" || (n.Length == 0 && i == 4)) m = finalizer;
                args[i] = m == null ? null : Activator.CreateInstance(_hm, m);
            }
            _patch.Invoke(_harmony, args);
        }
    }
}
