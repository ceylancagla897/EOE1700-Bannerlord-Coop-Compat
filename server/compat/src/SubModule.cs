// DedicatedServer.EOE1700Compat
// Server-only compatibility shim: Bannerlord Co-op dedicated server + Empires of Europe 1700.
//
// What it fixes (each item verified against the decompiled server code, Coop build ecd4c479):
//  1. The server's map scene (DedicatedServer.Core, obfuscated class A.G) reads "Main_map" without a module
//     id, so it gets the stripped vanilla map shipped in DedicatedServer.Windows. The game client instead
//     reads Main_map from the LAST active module that has SceneObj/Main_map/scene.xscene (SandBox.MapScene.
//     GetMainMapModule). We redirect the server's read to that same module, ignoring DedicatedServer.* modules.
//  2. A.G.Load hardcodes the vanilla Calradia map bounds: min (62,30), max (790,640), max height 620,
//     terrain 848x848. The client reads them from the scene: entities "border_min"/"border_max" and
//     Scene.GetTerrainData. We re-read them the client way after the server's Load.
//  3. A.G picks the FIRST active module with ModuleData/DistanceCaches/settlements_distance_cache_Default.bin;
//     the client (SandBox.View SettlementPositionScript) picks the LAST one. We make the server pick the last.
//
// The name starts with "DedicatedServer." on purpose: Coop's ModuleValidator skips such modules, so
// players do not need this module installed.
//
// Harmony is used only through reflection, so this DLL has no compile-time dependency on a Harmony version.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Path = System.IO.Path;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Map;
using TaleWorlds.CampaignSystem.Map.DistanceCache;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine;
using TaleWorlds.Library;
using TaleWorlds.ModuleManager;
using TaleWorlds.MountAndBlade;

namespace DedicatedServer.EOE1700Compat
{
    public class SubModule : MBSubModuleBase
    {
        private const string Tag = "[EOE1700Compat] ";
        private const string MapSceneName = "Main_map";
        private const string DsPrefix = "DedicatedServer.";


        private static FieldInfo _fScene, _fMin, _fMax, _fMaxHeight, _fTerrainSize;
        private static MethodInfo _distanceCacheMethod;

        static SubModule()
        {
            // The engine creates each submodule object right after loading its DLL (Module.AddSubModule ->
            // constructor.Invoke) and does not catch errors there. Bannerlord.EOEPatches creates a Harmony
            // instance in a field initializer, but on the dedicated server 0Harmony is only resolvable after
            // Coop's resolver is installed, which happens when DedicatedServer.Windows (the last module) loads.
            // This module must therefore be listed BEFORE Europe1700: our static constructor runs at our turn
            // and makes Coop's server-side copies of those assemblies resolvable for the modules after us.
            try
            {
                string own = Path.GetDirectoryName(typeof(SubModule).Assembly.Location);   // .../Modules/<this>/bin/Win64_Shipping_Server
                _coopBin = Path.GetFullPath(Path.Combine(own, "..", "..", "..", "Coop", "bin", "Win64_Shipping_Server"));
                AppDomain.CurrentDomain.AssemblyResolve += ResolveFromCoopBin;
                Log("assembly resolver installed -> " + _coopBin + (Directory.Exists(_coopBin) ? "" : "  (FOLDER NOT FOUND)"));
            }
            catch (Exception e)
            {
                Log("ERROR installing assembly resolver: " + e);
            }
        }

        private static string _coopBin;

        private static Assembly ResolveFromCoopBin(object sender, ResolveEventArgs args)
        {
            try
            {
                string name = new AssemblyName(args.Name).Name;
                Assembly loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
                if (loaded != null) return loaded;
                string file = Path.Combine(_coopBin, name + ".dll");
                if (!File.Exists(file)) return null;
                Log("resolving " + name + " from Coop bin");
                return Assembly.LoadFrom(file);
            }
            catch (Exception e)
            {
                Log("resolver failed for " + args.Name + ": " + e.Message);
                return null;
            }
        }

        private static void Log(string msg)
        {
            // The Coop dedicated server copies stdout into logs\coop-server-*.log
            Console.WriteLine(Tag + msg);
        }

        // v0.5.2 diagnostics: party census every 10 minutes (real time). The 06.12 session grew from 2708 to 4071 map
        // parties in 3 hours and clients stutter on the campaign map; this shows which kind of party it is.
        private float _censusTimer = 60f;
        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            if (!_scenePatchDone) { _scenePatchTimer -= dt; if (_scenePatchTimer <= 0f) { _scenePatchTimer = 5f; TrySceneChoicePatch(); } }
            _censusTimer -= dt;
            if (_censusTimer > 0f) return;
            _censusTimer = 600f;
            try
            {
                if (Campaign.Current == null) return;
                int all = 0, bandit = 0, caravan = 0, villager = 0, lord = 0, militia = 0, garrison = 0, patrol = 0, custom = 0, other = 0, inactive = 0, deserter = 0, men = 0;
                var byClan = new Dictionary<string, int>();
                foreach (MobileParty p in MobileParty.All)
                {
                    if (p == null) continue;
                    all++;
                    if (!p.IsActive) inactive++;
                    men += p.MemberRoster != null ? p.MemberRoster.TotalManCount : 0;
                    string id = p.StringId ?? "";
                    if (id.IndexOf("deserter", StringComparison.OrdinalIgnoreCase) >= 0) deserter++;
                    if (p.IsBandit) { bandit++; string c = p.ActualClan?.StringId ?? "?"; byClan.TryGetValue(c, out int n); byClan[c] = n + 1; }
                    else if (p.IsCaravan) caravan++;
                    else if (p.IsVillager) villager++;
                    else if (p.IsLordParty) lord++;
                    else if (p.IsMilitia) militia++;
                    else if (p.IsGarrison) garrison++;
                    else if (p.IsPatrolParty) patrol++;
                    else if (p.IsCustomParty) custom++;
                    else other++;
                }
                Log("party census: total=" + all + " men=" + men + " bandit=" + bandit + " caravan=" + caravan + " villager=" + villager + " lord=" + lord +
                    " militia=" + militia + " garrison=" + garrison + " patrol=" + patrol + " custom=" + custom + " other=" + other +
                    " (inactive=" + inactive + ", id contains 'deserter'=" + deserter + ")");
                Log("party census bandits by clan: " + string.Join(", ", byClan.OrderByDescending(kv => kv.Value).Take(12).Select(kv => kv.Key + "=" + kv.Value)));
            }
            catch (Exception e) { Log("party census error: " + e.Message); }
        }

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            Log("loaded (v0.6.0)");
            try
            {
                // v0.6.0: the server map scene class is obfuscated and its name changes between Co-op builds
                // (0.1.7: A.G, 0.1.8: A.g). Found by what it is: the DedicatedServer.Core class derived from
                // SandBox.MapScene with a public Load(). Without it only the map patches are skipped, not the rest.
                Type g = FindMapSceneType();
                if (g == null) Log("ERROR: server map scene class (SandBox.MapScene subclass in DedicatedServer.Core) not found - map patches skipped");
                else Log("server map scene class: " + g.FullName);

                MethodInfo load = g?.GetMethod("Load", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                MethodInfo cache = g?.GetMethod("a", BindingFlags.Static | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                MethodInfo read = typeof(Scene).GetMethod("Read", new[] { typeof(string), typeof(SceneInitializationData).MakeByRefType(), typeof(string) });

                Type mapScene = typeof(SandBox.MapScene);
                const BindingFlags inst = BindingFlags.Instance | BindingFlags.NonPublic;
                _fScene = mapScene.GetField("_scene", inst);
                _fMin = mapScene.GetField("_minimumPositionCache", inst);
                _fMax = mapScene.GetField("_maximumPositionCache", inst);
                _fMaxHeight = mapScene.GetField("_maximumHeightCache", inst);
                _fTerrainSize = mapScene.GetField("_terrainSize", inst);

                Log($"targets: map.Load={(load != null)} map.a={(cache != null)} Scene.Read={(read != null)} " +
                    $"fields={_fScene != null},{_fMin != null},{_fMax != null},{_fMaxHeight != null},{_fTerrainSize != null}");
                bool mapOk = !(load == null || cache == null || read == null || _fScene == null || _fMin == null || _fMax == null || _fMaxHeight == null || _fTerrainSize == null);
                if (!mapOk) Log("ERROR: a map patch target is missing - Europe1700 map NOT loaded on the server (other patches still applied)");

                var h = new HarmonyProxy("eoe1700.coop.dedicatedserver.compat");
                // Scene.Read is a one-line method that the JIT inlines into A.G.Load, so a patch on Scene.Read never
                // fires (v0.2.2 log: Main_map navmesh CRC stayed the vanilla 1465536726). A.G.Load is therefore
                // replaced as a whole by LoadReplacement, which follows the server's own steps in the same order.
                // v0.6.0: Co-op 0.1.8's own distance cache code already takes the LAST active module's file (Europe1700's),
                // so it is no longer replaced; LoadReplacement still calls it at the same step.
                _distanceCacheMethod = cache;
                if (mapOk) h.Patch(load, prefix: M(nameof(LoadReplacement)));

                // 4. UI-only startup hooks of Europe1700 / EOEPatches. On the server they must not run:
                //    Europe1700.SubModule only shows "Welcome Emperor!", EOEPatches.SubModule shows its status text
                //    and calls MBMusicManager.Current.PauseMusicManagerSystem() - the server has no music system.
                foreach (var t in new[] { ("Europe1700.SubModule", "Europe1700"), ("Bannerlord.EOEPatches.SubModule", "Bannerlord.EOEPatches") })
                {
                    Type st = FindType(t.Item1, t.Item2);
                    MethodInfo m = st?.GetMethod("OnBeforeInitialModuleScreenSetAsRoot", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
                    if (m == null || m.DeclaringType != st) { Log("WARNING: " + t.Item1 + ".OnBeforeInitialModuleScreenSetAsRoot not found"); continue; }
                    h.Patch(m, prefix: M(nameof(SkipUiStartupPrefix)));
                    Log("will skip " + t.Item1 + ".OnBeforeInitialModuleScreenSetAsRoot on the server");
                }
                // 5. Diagnostics (no behaviour change): the server's engine error log fills with
                //    "Path finding target is not valid" (MobileParty.ComputePath). Log which parties/targets cause it.
                MethodInfo computePath = typeof(MobileParty).GetMethod("ComputePath", BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new[] { typeof(CampaignVec2), typeof(MobileParty.NavigationType), typeof(bool) }, null);
                if (computePath != null) { h.Patch(computePath, prefix: M(nameof(ComputePathDiagPrefix))); Log("path diagnostics on"); }
                else Log("WARNING: MobileParty.ComputePath not found - path diagnostics off");
                // 8. Battle scene selection: A.G returns an empty map patch, so every field battle gets a random scene.
                // Both the explicit IMapScene.GetMapPatchAtPosition (interface call, never inlined) and the inner A() it calls.
                var patchMethods = g == null ? new List<MethodInfo>() : g.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(mi => mi.ReturnType == typeof(TaleWorlds.CampaignSystem.Map.MapPatchData) && mi.GetParameters().Length == 1
                                 && mi.GetParameters()[0].ParameterType == typeof(CampaignVec2).MakeByRefType()).ToList();
                foreach (MethodInfo pm in patchMethods) { h.Patch(pm, prefix: M(nameof(MapPatchPrefix))); Log("map patch lookup patched (" + pm.Name + ")"); }
                if (patchMethods.Count == 0) Log("WARNING: A.G map patch method not found - battle scenes stay random");
                _computePath = computePath;
                // 6. Load-time target repair (see AfterLoadPrefix/Postfix).
                MethodInfo afterLoad = typeof(MobileParty).GetMethod("ComputePathAfterLoad", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (afterLoad != null) { h.Patch(afterLoad, prefix: M(nameof(AfterLoadPrefix)), postfix: M(nameof(AfterLoadPostfix))); Log("load-time path target repair on"); }
                else Log("WARNING: MobileParty.ComputePathAfterLoad not found - repair off");
                // 7. Diagnostics: which workshop output categories have no producible items ("Workshop produces empty items").
                Type wcb = typeof(Campaign).Assembly.GetType("TaleWorlds.CampaignSystem.CampaignBehaviors.WorkshopsCampaignBehavior", false);
                MethodInfo fill = wcb?.GetMethod("FillItemsInAllCategories", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (fill != null) { h.Patch(fill, postfix: M(nameof(WorkshopDiagPostfix))); Log("workshop diagnostics on"); }
                else Log("WARNING: WorkshopsCampaignBehavior.FillItemsInAllCategories not found - workshop diagnostics off");
                Log("patches applied");
            }
            catch (Exception e)
            {
                Log("ERROR while patching: " + e);
            }
        }

        private static MethodInfo M(string name) => typeof(SubModule).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);

        private static Type FindMapSceneType()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != "DedicatedServer.Core") continue;
                Type[] types;
                try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                foreach (Type t in types)
                    if (t != typeof(SandBox.MapScene) && typeof(SandBox.MapScene).IsAssignableFrom(t)
                        && t.GetMethod("Load", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null) != null)
                        return t;
            }
            return null;
        }

        private static Type FindType(string fullName, string assemblyName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != assemblyName) continue;
                Type t = a.GetType(fullName, false);
                if (t != null) return t;
            }
            return null;
        }

        private const string OwnId = "DedicatedServer.EOE1700Compat";

        // This module ships a server-only Main_map built from Europe1700's map the same way Coop stripped the
        // vanilla one in DedicatedServer.Windows: <entities> emptied, <terrain> removed, Paths/levels/environment
        // kept, plus Europe1700's navmesh.bin and terrain.bin. The full Europe scene cannot be used on the
        // server: it references ~12k meshes and prefabs that the server's asset packages do not contain.
        private static string FindMainMapModuleId()
        {
            string own = ModuleHelper.GetModuleFullPath(OwnId);
            if (File.Exists(Path.Combine(own, "SceneObj", MapSceneName, "scene.xscene"))) return OwnId;
            return null;
        }

        private static readonly HashSet<string> _skippedOnce = new HashSet<string>();

        // The server calls OnBeforeInitialModuleScreenSetAsRoot on every tick; log only the first skip per type.
        private static bool SkipUiStartupPrefix(object __instance)
        {
            string n = __instance.GetType().FullName;
            if (_skippedOnce.Add(n)) Log("skipping " + n + ".OnBeforeInitialModuleScreenSetAsRoot on every call (UI/music only)");
            return false;
        }

        // ---------- 1+2. server map scene: full replacement of A.G.Load ----------
        // Original A.G.Load (DedicatedServer.Core, decompiled; strings decrypted), step by step:
        //   Scene.CreateNewScene(false, true, DecalAtlasGroup 1, "MapScene"); MapScene._scene = scene
        //   SceneInitializationData(true) { UsePhysicsMaterials=false, EnableFloraPhysics=false,
        //                                   UseTerrainMeshBlending=false, CreateOros=false }
        //   scene.SetFetchCrcInfoOfScene(true)
        //   scene.SetNavMeshRegionMap(SandBoxHelpers.MapSceneHelper.GetRegionMapping(PartyNavigationModel))
        //   scene.Read("Main_map", ref data, "")                              <- here: Read("Main_map", OwnId, ...)
        //   MapScene.DisableUnwalkableNavigationMeshes()
        //   _minimumPositionCache=(62,30) _maximumPositionCache=(790,640) _maximumHeightCache=620  <- here: from file
        //   _terrainSize=(848,848)                                                                 <- here: from file
        //   A.G.a()  (settlement distance cache)
        //   Campaign.Current.DefaultWeatherNodeDimension = 32; MapWeatherModel.InitializeCaches()
        //   scene.Tick(0.1f)
        private static bool LoadReplacement(object __instance)
        {
            if (FindMainMapModuleId() == null)
            {
                Log("this module has no SceneObj/Main_map - running the server's own map load");
                return true;
            }
            Log("server map load replaced: reading Main_map from module '" + OwnId + "'");

            Scene scene = Scene.CreateNewScene(false, true, (DecalAtlasGroup)1, "MapScene");
            _fScene.SetValue(__instance, scene);
            var data = new SceneInitializationData(true);
            data.UsePhysicsMaterials = false;
            data.EnableFloraPhysics = false;
            data.UseTerrainMeshBlending = false;
            data.CreateOros = false;
            scene.SetFetchCrcInfoOfScene(true);
            scene.SetNavMeshRegionMap(SandBox.SandBoxHelpers.MapSceneHelper.GetRegionMapping(Campaign.Current.Models.PartyNavigationModel));
            scene.Read(MapSceneName, OwnId, ref data, "");
            Log("Main_map read OK from '" + OwnId + "', navmesh CRC=" + scene.GetNavigationMeshCRC());

            typeof(SandBox.MapScene).GetMethod("DisableUnwalkableNavigationMeshes", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Invoke(__instance, null);

            SetBoundsFromFile(__instance);
            LoadBattleTerrainIndexMap(__instance);

            _distanceCacheMethod.Invoke(null, null);   // A.G.a(), itself replaced by DistanceCachePrefix

            Campaign.Current.DefaultWeatherNodeDimension = 32;
            Campaign.Current.Models.MapWeatherModel.InitializeCaches();
            Log("weather caches initialized; ticking map scene for first initialization");
            scene.Tick(0.1f);
            Log("server map load complete");
            return false;
        }

        // ---------- 8. battle terrain index map ----------
        private static bool _btimLoaded;
        private static bool _btimMissLogged;
        private static DateTime _btimNextTry = DateTime.MinValue;
        private static readonly object _btimLock = new object();

        // v0.4.9: the file is looked for in this module's ModuleData first, then where the client fix exports it
        // (Documents\Mount and Blade II Bannerlord\EOE1700_battle_terrain_index_map.bin, same PC as the server).
        private static string FindBattleTerrainIndexMapFile()
        {
            string a = Path.Combine(ModuleHelper.GetModuleFullPath(OwnId), "ModuleData", "battle_terrain_index_map.bin");
            if (File.Exists(a)) return a;
            try
            {
                string b = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "EOE1700_battle_terrain_index_map.bin");
                if (File.Exists(b)) return b;
            }
            catch { }
            return null;
        }

        private static void LoadBattleTerrainIndexMap(object mapScene)
        {
            _btimLoaded = false;
            try
            {
                string file = FindBattleTerrainIndexMapFile();
                if (file == null)
                {
                    if (!_btimMissLogged) { _btimMissLogged = true; Log("battle terrain index map not found yet - battle scenes stay random until the client exports it (checked again before battles)"); }
                    return;
                }
                using (var br = new System.IO.BinaryReader(File.OpenRead(file)))
                {
                    string magic = System.Text.Encoding.ASCII.GetString(br.ReadBytes(8));
                    if (magic != "EOEBTIM1") { Log("battle terrain index map: bad header"); return; }
                    int w = br.ReadInt32(), hgt = br.ReadInt32(); float tx = br.ReadSingle(), ty = br.ReadSingle(); int len = br.ReadInt32();
                    byte[] data = br.ReadBytes(len);
                    if (data.Length != len || len != w * hgt * 2) { Log($"battle terrain index map: size mismatch ({w}x{hgt}, {data.Length}/{len})"); return; }
                    Type ms = typeof(SandBox.MapScene);
                    ms.GetField("_battleTerrainIndexMap", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(mapScene, data);
                    ms.GetField("_battleTerrainIndexMapWidth", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(mapScene, w);
                    ms.GetField("_battleTerrainIndexMapHeight", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(mapScene, hgt);
                    Vec2 ts = (Vec2)_fTerrainSize.GetValue(mapScene);
                    _btimLoaded = true;
                    Log($"battle terrain index map loaded from {file}: {w}x{hgt} (client terrain {tx}x{ty}, server terrain {ts.x}x{ts.y})");
                }
            }
            catch (Exception e) { Log("battle terrain index map load error: " + e.Message); }
        }

        private static bool MapPatchPrefix(object __instance, ref CampaignVec2 position, ref TaleWorlds.CampaignSystem.Map.MapPatchData __result)
        {
            if (!_btimLoaded)
            {
                // late load: the client may export the file after the server has started
                if (DateTime.UtcNow < _btimNextTry) return true;
                lock (_btimLock)
                {
                    if (!_btimLoaded && DateTime.UtcNow >= _btimNextTry)
                    {
                        _btimNextTry = DateTime.UtcNow.AddSeconds(15);
                        if (__instance is SandBox.MapScene) LoadBattleTerrainIndexMap(__instance);
                    }
                }
                if (!_btimLoaded) return true;
            }
            try
            {
                __result = ((SandBox.MapScene)__instance).GetMapPatchAtPosition(in position);
                return false;
            }
            catch { return true; }
        }

        // ---------- 9. battle scene choice by terrain (v0.5.3) ----------
        // Verified 07.12: Co-op's GameInterface.Services.MapEvents.FieldBattleMissionInitializer.Create picks the scene
        // with GetBattleSceneForMapPatch: all scenes whose map_indices contain the map patch index, then a RANDOM one.
        // Europe1700's sp_battle_scenes.xml gives every region 7-39 scenes, all marked terrain="Plain"
        // forest_density="Medium", so a bare, hilly spot could get a dense-forest scene. After Create, this postfix
        // picks again among the SAME region candidates, scoring each scene against the map terrain around the battle
        // (navmesh face terrain types of 25 points) with the profile in ModuleData/eoe_scene_profiles.txt (measured
        // from the scene files: height range, tree flora density, SandBox terrain/water/mountain tags). A random scene
        // among the best ones keeps variety. Setting file missing or anything unexpected -> Co-op's own choice stays.
        private static bool _scenePatchDone;
        private static float _scenePatchTimer = 5f;
        private static int _scenePatchTries;
        private sealed class SceneProfile { public string Base; public float Relief, Trees, TreeObjects; public bool Water, Mountain; }
        private static Dictionary<string, SceneProfile> _profiles;

        private static void TrySceneChoicePatch()
        {
            try
            {
                Type fi = FindType("GameInterface.Services.MapEvents.FieldBattleMissionInitializer", "GameInterface");
                if (fi == null) { if (++_scenePatchTries == 60) Log("WARNING: FieldBattleMissionInitializer not found after 5 min - battle scenes stay random"); return; }
                _scenePatchDone = true;
                MethodInfo create = fi.GetMethod("Create", BindingFlags.Instance | BindingFlags.Public);
                if (create == null || create.ReturnType != typeof(TaleWorlds.Core.MissionInitializerRecord)) { Log("WARNING: FieldBattleMissionInitializer.Create not found - battle scenes stay random"); return; }
                LoadSceneProfiles();
                if (_profiles == null || _profiles.Count == 0) { Log("WARNING: scene profiles missing - battle scenes stay random"); return; }
                new HarmonyProxy("eoe1700.coop.dedicatedserver.compat.scene").Patch(create, postfix: M(nameof(SceneChoicePostfix)));
                Log("battle scene choice by map terrain on (" + _profiles.Count + " scene profiles)");
            }
            catch (Exception e) { _scenePatchDone = true; Log("scene choice patch error: " + e.Message); }
        }

        private static void LoadSceneProfiles()
        {
            string file = Path.Combine(ModuleHelper.GetModuleFullPath(OwnId), "ModuleData", "eoe_scene_profiles.txt");
            if (!File.Exists(file)) { Log("scene profiles not found: " + file); return; }
            var d = new Dictionary<string, SceneProfile>(StringComparer.OrdinalIgnoreCase);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string line in File.ReadAllLines(file))
            {
                string l = line.Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                string[] p = l.Split(';');
                if (p.Length < 6) continue;
                d[p[0].Trim()] = new SceneProfile { Base = p[1].Trim(), Relief = float.Parse(p[2], ci), Trees = float.Parse(p[3], ci), Water = p[4].Trim() == "1", Mountain = p[5].Trim() == "1",
                                                    TreeObjects = p.Length > 6 ? float.Parse(p[6], ci) : 0f };
            }
            _profiles = d;
        }

        private static readonly Random _sceneRnd = new Random();

        // Documents\Mount and Blade II Bannerlord\EOE1700_scene_forest.txt, written by the client (v1.13.31) on the host PC:
        // "scene;blocked ray share;rays;date" - the newest line per scene counts.
        private static Dictionary<string, float> ReadMeasuredForest()
        {
            var d = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mount and Blade II Bannerlord", "EOE1700_scene_forest.txt");
                if (!File.Exists(f)) return d;
                foreach (string line in File.ReadAllLines(f))
                {
                    string[] p = line.Split(';');
                    if (p.Length >= 2 && float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) d[p[0].Trim()] = v;
                }
            }
            catch (Exception e) { Log("measured forest file read error: " + e.Message); }
            return d;
        }
        private static int _sceneLogs;

        private static void SceneChoicePostfix(TaleWorlds.CampaignSystem.MapEvents.MapEvent battle, ref TaleWorlds.Core.MissionInitializerRecord __result)
        {
            try
            {
                if (battle == null || battle.IsNavalMapEvent || _profiles == null) return;
                CampaignVec2 pos = battle.Position;
                IMapScene ms = Campaign.Current.MapSceneWrapper;
                var patch = ms.GetMapPatchAtPosition(in pos);
                var cands = new List<string>();
                foreach (var s in TaleWorlds.CampaignSystem.GameSceneDataManager.Instance.SingleplayerBattleScenes)
                    if (!s.IsNaval && s.MapIndices != null && s.MapIndices.Contains(patch.sceneIndex) && !cands.Contains(s.SceneID)) cands.Add(s.SceneID);
                string old = __result.SceneName;
                // v0.5.6: 07.12 19:20 and 19:29 the battle was on map patch 94, which has no scene in Europe1700's list.
                // Co-op then draws from ALL scenes (its fallback; Europe1700 marks every scene "Plain", so its terrain
                // filter finds nothing) and this postfix returned without a word. Now the same "all scenes" list is scored.
                bool fallback = false;
                if (cands.Count == 0)
                {
                    foreach (var s in TaleWorlds.CampaignSystem.GameSceneDataManager.Instance.SingleplayerBattleScenes)
                        if (!s.IsNaval && !cands.Contains(s.SceneID)) cands.Add(s.SceneID);
                    fallback = true;
                }
                if (cands.Count < 2 || !cands.Contains(old)) { if (_sceneLogs++ < 200) Log("battle scene: map patch " + patch.sceneIndex + ", " + cands.Count + " candidates, Co-op's pick " + old + " kept"); return; }

                // map terrain around the battle: 25 navmesh faces (centre + 8 directions x 3 rings)
                var count = new Dictionary<TaleWorlds.Core.TerrainType, int>();
                int samples = 0;
                Vec2 c = pos.ToVec2();
                foreach (float r in new[] { 0f, 0.75f, 1.5f, 2.5f })
                {
                    int dirs = r == 0f ? 1 : 8;
                    for (int i = 0; i < dirs; i++)
                    {
                        float a = (float)(Math.PI * 2.0 * i / 8.0);
                        var p = new CampaignVec2(c + new Vec2((float)Math.Cos(a) * r, (float)Math.Sin(a) * r), pos.IsOnLand);
                        var face = p.Face;
                        if (!face.IsValid()) continue;
                        var tt = ms.GetFaceTerrainType(face);
                        count.TryGetValue(tt, out int n); count[tt] = n + 1; samples++;
                    }
                }
                if (samples == 0) return;
                Func<TaleWorlds.Core.TerrainType[], float> frac = ts => ts.Sum(x => count.TryGetValue(x, out int n) ? n : 0) / (float)samples;
                float fForest = frac(new[] { TaleWorlds.Core.TerrainType.Forest });
                float fMount = frac(new[] { TaleWorlds.Core.TerrainType.Mountain, TaleWorlds.Core.TerrainType.Canyon, TaleWorlds.Core.TerrainType.Cliff, TaleWorlds.Core.TerrainType.Snow });
                float fWater = frac(new[] { TaleWorlds.Core.TerrainType.River, TaleWorlds.Core.TerrainType.Lake, TaleWorlds.Core.TerrainType.Water, TaleWorlds.Core.TerrainType.Fording, TaleWorlds.Core.TerrainType.Bridge, TaleWorlds.Core.TerrainType.CoastalSea, TaleWorlds.Core.TerrainType.Beach });
                float fDesert = frac(new[] { TaleWorlds.Core.TerrainType.Desert, TaleWorlds.Core.TerrainType.Dune });
                float fSteppe = frac(new[] { TaleWorlds.Core.TerrainType.Steppe });
                float fSwamp = frac(new[] { TaleWorlds.Core.TerrainType.Swamp });
                string mapBase = fDesert >= 0.3f ? "Desert" : fSteppe >= 0.3f ? "Steppe" : fSwamp >= 0.3f ? "Swamp" : "Plain";
                float tForest = fForest >= 0.25f ? 0.8f : fForest >= 0.08f ? 0.4f : 0f;
                float tRelief = fMount >= 0.25f ? 0.9f : fMount >= 0.08f ? 0.55f : 0.25f;
                float tWater = fWater >= 0.1f ? 1f : 0f;

                var measuredForest = ReadMeasuredForest();
                var scored = new List<KeyValuePair<string, float>>();
                foreach (string id in cands)
                {
                    if (!_profiles.TryGetValue(id, out SceneProfile sp)) { scored.Add(new KeyValuePair<string, float>(id, -5f)); continue; }
                    // v0.5.5: placed tree objects (battle_terrain_v: 196 = dense forest, 07.12 03:38) + a little of the flora
                    // layer setting; a scene measured in a battle (client v1.13.31) overrides both.
                    float forest = Math.Min(1f, sp.TreeObjects / 100f + 0.3f * Math.Min(1f, sp.Trees / 100f));
                    bool measured = measuredForest.TryGetValue(id, out float mf);
                    if (measured) forest = Math.Min(1f, mf / 0.25f);
                    float relief = Math.Min(1f, sp.Relief / 450f);
                    if (sp.Mountain) relief = Math.Max(relief, 0.6f);
                    float s = -2f * Math.Abs(forest - tForest) - 1.2f * Math.Abs(relief - tRelief) - 0.6f * Math.Abs((sp.Water ? 1f : 0f) - tWater)
                              + (string.Equals(sp.Base, mapBase, StringComparison.OrdinalIgnoreCase) ? 0.8f : 0f);
                    scored.Add(new KeyValuePair<string, float>(id, s));
                }
                float best = scored.Max(kv => kv.Value);
                // v0.5.4: 07.12 03:37 the map around the battle was all Plain, so one scene (battle_terrain_v) was the only
                // "best" one and would be chosen every time. The best 3 (and all within 0.6 of the best) are now drawn from.
                var ordered = scored.OrderByDescending(kv => kv.Value).ToList();
                var top = ordered.Where((kv, i) => i < 3 || kv.Value >= best - 0.6f).Select(kv => kv.Key).ToList();
                string pick = top[_sceneRnd.Next(top.Count)];
                __result.SceneName = pick;
                if (_sceneLogs++ < 200)
                {
                    string terr = string.Join(" ", count.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + "=" + kv.Value));
                    Log("battle scene: map patch " + patch.sceneIndex + (fallback ? " (no scene listed for it, all scenes)" : "") + " at (" + c.x.ToString("F1") + "," + c.y.ToString("F1") + "), map terrain [" + terr + "] of " + samples +
                        " -> wanted forest " + tForest.ToString("0.0") + " hills " + tRelief.ToString("0.00") + " water " + tWater.ToString("0") + " base " + mapBase +
                        " | Co-op's random pick " + old + " -> chosen " + pick + " (" + top.Count + " of " + cands.Count + " candidates in the best group: " + string.Join(", ", top) + ")" +
                        (measuredForest.Count > 0 ? " | measured scenes: " + string.Join(", ", cands.Where(measuredForest.ContainsKey).Select(x => x + "=" + measuredForest[x].ToString("0.00"))) : ""));
                }
            }
            catch (Exception e) { if (_sceneLogs++ < 20) Log("scene choice error (Co-op's pick kept): " + e.Message); }
        }

        private static void SetBoundsFromFile(object mapScene)
        {
            string file = Path.Combine(ModuleHelper.GetModuleFullPath(OwnId), "ModuleData", "eoe_map_bounds.txt");
            var v = new Dictionary<string, float>();
            foreach (string line in File.ReadAllLines(file))
            {
                string l = line.Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                int eq = l.IndexOf('=');
                if (eq > 0) v[l.Substring(0, eq).Trim()] = float.Parse(l.Substring(eq + 1).Trim(), System.Globalization.CultureInfo.InvariantCulture);
            }
            var min = new Vec2(v["min_x"], v["min_y"]);
            var max = new Vec2(v["max_x"], v["max_y"]);
            var terrain = new Vec2(v["terrain_x"], v["terrain_y"]);
            _fMin.SetValue(mapScene, min);
            _fMax.SetValue(mapScene, max);
            _fMaxHeight.SetValue(mapScene, v["max_height"]);
            _fTerrainSize.SetValue(mapScene, terrain);
            Log($"map bounds set from {file}: min=({min.x},{min.y}) max=({max.x},{max.y}) maxHeight={v["max_height"]} terrain={terrain.x}x{terrain.y}");
        }

        // ---------- 5. path diagnostics ----------
        private static long _invalidTargets;
        private static readonly HashSet<string> _loggedParties = new HashSet<string>();

        private static void ComputePathDiagPrefix(MobileParty __instance, ref CampaignVec2 newTargetPosition, MobileParty.NavigationType navigationType)
        {
            try
            {
                if (newTargetPosition.IsValid()) return;
                // v0.5.1: v0.5.0 could hand out NaN targets (see TryNearestValidFix) and the save from that run may
                // still hold them. Replace a NaN land target with the target settlement's gate, else the party's own position.
                if (__instance != null && (float.IsNaN(newTargetPosition.X) || float.IsNaN(newTargetPosition.Y)) && !__instance.IsCurrentlyAtSea)
                {
                    Settlement ts = __instance.TargetSettlement;
                    CampaignVec2 repl = (ts != null && ts.GatePosition.IsOnLand && ts.GatePosition.IsValid()) ? ts.GatePosition : __instance.Position;
                    if (repl.IsValid())
                    {
                        if (float.IsNaN(__instance.MoveTargetPoint.X) || float.IsNaN(__instance.MoveTargetPoint.Y)) __instance.MoveTargetPoint = repl;
                        lock (_diagLock) { if (_nanFixed.Add(__instance)) Log($"NaN target repaired party={__instance.StringId} -> ({repl.X:F2},{repl.Y:F2}) settlement={ts?.StringId ?? "-"}"); }
                        newTargetPosition = repl;
                        return;
                    }
                }
                // Repair (v0.4.3): the save holds land targets whose IsOnLand flag was flipped to false by the early
                // server runs on the vanilla navmesh (verified: no flip happens at load anymore, the targets arrive
                // already flipped from the save). For a land party, if the same x/y with IsOnLand=true is a valid
                // target, use that. Nothing is changed when the corrected point is not valid.
                if (__instance != null && TryLandFix(__instance, newTargetPosition, out CampaignVec2 fixedTarget))
                {
                    if (Math.Abs(__instance.MoveTargetPoint.X - newTargetPosition.X) < 0.001f && Math.Abs(__instance.MoveTargetPoint.Y - newTargetPosition.Y) < 0.001f)
                        __instance.MoveTargetPoint = fixedTarget;
                    newTargetPosition = fixedTarget;
                    return;
                }
                // v0.4.6: a land target near the party's target settlement that sits on an unusable navmesh face
                // (seen: patrol points around castle_soimos_hunyad on face group 0). The party retries it every tick.
                // If the settlement gate is a valid target close by, use the gate instead.
                if (__instance != null && TryGateFix(__instance, newTargetPosition, out CampaignVec2 gateTarget))
                {
                    if (Math.Abs(__instance.MoveTargetPoint.X - newTargetPosition.X) < 0.001f && Math.Abs(__instance.MoveTargetPoint.Y - newTargetPosition.Y) < 0.001f)
                        __instance.MoveTargetPoint = gateTarget;
                    newTargetPosition = gateTarget;
                    return;
                }
                // v0.5.0: land target on a face whose terrain is not walkable (seen 05.12: patrol/engage points around
                // hideout_hun_11 and town_gyulafehervar, face group 0, gate 16-31 units away -> TryGateFix refused).
                // Vanilla asserts "Path finding target is not valid" and the party retries every tick (266k asserts in
                // 38 min). Use the nearest valid land point on the party's own face group, searched outward to 30 units.
                if (__instance != null && TryNearestValidFix(__instance, newTargetPosition, out CampaignVec2 nearTarget))
                {
                    if (Math.Abs(__instance.MoveTargetPoint.X - newTargetPosition.X) < 0.001f && Math.Abs(__instance.MoveTargetPoint.Y - newTargetPosition.Y) < 0.001f)
                        __instance.MoveTargetPoint = nearTarget;
                    newTargetPosition = nearTarget;
                    return;
                }
                lock (_diagLock) DiagLogLocked(__instance, newTargetPosition, navigationType);
            }
            catch (Exception e)
            {
                lock (_diagLock) { if (_loggedParties.Add("__error__")) Log("path diagnostics error: " + e.Message); }
            }
        }

        private static readonly object _diagLock = new object();
        private static readonly HashSet<MobileParty> _nanFixed = new HashSet<MobileParty>();

        private static void DiagLogLocked(MobileParty __instance, CampaignVec2 newTargetPosition, MobileParty.NavigationType navigationType)
        {
            try
            {
                long n = ++_invalidTargets;
                if (n % 50000 == 0)
                {
                    Log("path diagnostics: " + n + " invalid path targets so far (now: party=" + (__instance?.StringId ?? "?") +
                        " target=(" + newTargetPosition.X.ToString("F2") + "," + newTargetPosition.Y.ToString("F2") + ",land=" + newTargetPosition.IsOnLand + "))");
                    if (n <= 200000) Log("   sampled caller: " + CallerChain(7));
                }
                string id = __instance?.StringId ?? "?";
                if (_loggedParties.Count >= 40 || !_loggedParties.Add(id)) return;
                CampaignVec2 pos = __instance.Position;
                PathFaceRecord pf = pos.Face, tf = newTargetPosition.Face;
                Log($"INVALID PATH TARGET party={id} behavior={__instance.DefaultBehavior} atSea={__instance.IsCurrentlyAtSea} navCap={__instance.NavigationCapability} navReq={navigationType} " +
                    $"pos=({pos.X:F2},{pos.Y:F2},land={pos.IsOnLand}) posFace={pf.FaceIndex}/g{pf.FaceGroupIndex} " +
                    $"target=({newTargetPosition.X:F2},{newTargetPosition.Y:F2},land={newTargetPosition.IsOnLand}) targetFace={tf.FaceIndex}/g{tf.FaceGroupIndex} " +
                    $"targetSettlement={__instance.TargetSettlement?.StringId ?? "-"} targetParty={__instance.TargetParty?.StringId ?? "-"}");
                Settlement ts = __instance.TargetSettlement;
                CampaignVec2 mt = __instance.MoveTargetPoint;
                string tsInfo = ts == null ? "-" :
                    $"gate=({ts.GatePosition.X:F2},{ts.GatePosition.Y:F2},land={ts.GatePosition.IsOnLand},valid={ts.GatePosition.IsValid()}) " +
                    $"port=({ts.PortPosition.X:F2},{ts.PortPosition.Y:F2},land={ts.PortPosition.IsOnLand}) hasPort={ts.HasPort}";
                Log($"   detail party={id} isTargetingPort={__instance.IsTargetingPort} desiredNav={__instance.DesiredAiNavigationType} " +
                    $"moveTarget=({mt.X:F2},{mt.Y:F2},land={mt.IsOnLand}) currentSettlement={__instance.CurrentSettlement?.StringId ?? "-"} " +
                    $"shortTermBehavior={__instance.ShortTermBehavior} {tsInfo}");
                if (_loggedParties.Count <= 8)
                {
                    Log("   caller party=" + id + ": " + CallerChain(7));
                }
            }
            catch (Exception e)
            {
                if (_loggedParties.Add("__error__")) Log("path diagnostics error: " + e.Message);
            }
        }

        private static string CallerChain(int max)
        {
            var st = new System.Diagnostics.StackTrace(2, false);
            var names = new List<string>();
            for (int i = 0; i < st.FrameCount && names.Count < max; i++)
            {
                MethodBase m = st.GetFrame(i)?.GetMethod();
                if (m != null) names.Add((m.DeclaringType?.Name ?? "?") + "." + m.Name);
            }
            return string.Join(" <- ", names);
        }

        // ---------- 6. load-time path target repair ----------
        // Verified in the v0.4.1 log: every invalid target comes from MobileParty.ComputePathAfterLoad (called from
        // PreAfterLoad while the save loads). There, when MoveTargetPoint.Face is not valid, vanilla flips the
        // target's IsOnLand flag. For bandits sitting in their hideout this turns a valid land target (the hideout
        // gate) into an invalid "sea" point, and the party then retries the path forever.
        // Repair, only when provably correct: if the flag was flipped AND the original target (same x/y, original
        // IsOnLand) is valid when looked up fresh now, restore the original target and compute the path again.
        private static MethodInfo _computePath, _isFleeing;
        private static int _afterLoadFlipped, _afterLoadRepaired, _afterLoadLogged, _deferredRepaired;
        private static readonly Dictionary<MobileParty, CampaignVec2> _pendingOriginal = new Dictionary<MobileParty, CampaignVec2>();

        private static void AfterLoadPrefix(MobileParty __instance, out CampaignVec2 __state)
        {
            try
            {
                if (!__instance.MoveTargetPoint.IsValid() && TryLandFix(__instance, __instance.MoveTargetPoint, out CampaignVec2 f))
                    __instance.MoveTargetPoint = f;
            }
            catch (Exception e) { if (_afterLoadLogged++ < 20) Log("after-load prefix error: " + e.Message); }
            __state = __instance.MoveTargetPoint;
        }

        private static readonly HashSet<MobileParty> _gateFixedParties = new HashSet<MobileParty>();
        private static long _gateFixes;

        private static bool TryGateFix(MobileParty party, CampaignVec2 target, out CampaignVec2 fixedTarget)
        {
            fixedTarget = target;
            if (!target.IsOnLand || party.IsCurrentlyAtSea || party.DesiredAiNavigationType == MobileParty.NavigationType.Naval) return false;
            Settlement s = party.TargetSettlement;
            if (s == null) return false;
            CampaignVec2 gate = s.GatePosition;
            if (!gate.IsOnLand || !gate.IsValid()) return false;
            if (gate.ToVec2().Distance(target.ToVec2()) > 15f) return false;
            fixedTarget = gate;
            lock (_diagLock)
            {
                _gateFixes++;
                if (_gateFixedParties.Add(party) && (_gateFixedParties.Count <= 10 || _gateFixedParties.Count % 100 == 0))
                    Log($"gate-target fix #{_gateFixedParties.Count} party={party.StringId} target=({target.X:F2},{target.Y:F2}) -> gate of {s.StringId} ({gate.X:F2},{gate.Y:F2}) (total fixes {_gateFixes})");
                else if (_gateFixes % 1000 == 0)
                    Log($"gate-target fix: {_gateFixes} fixes, {_gateFixedParties.Count} parties");
            }
            return true;
        }

        // ---------- v0.5.0 nearest valid land point ----------
        // v0.5.1: Vec2.Invalid is (NaN,NaN) and NaN == NaN is false, so v0.5.0's "found == Vec2.Invalid" checks never
        // matched: the search loop did not run and the party got a NaN target. Now an explicit bool is used.
        private struct NearResult { public bool Found; public Vec2 P; }
        private static readonly Dictionary<long, NearResult> _nearCache = new Dictionary<long, NearResult>();
        private static readonly HashSet<MobileParty> _nearFixedParties = new HashSet<MobileParty>();
        private static long _nearFixes, _nearSearches, _nearMisses;

        private static bool TryNearestValidFix(MobileParty party, CampaignVec2 target, out CampaignVec2 fixedTarget)
        {
            fixedTarget = target;
            Vec2 t = target.ToVec2();
            if (!target.IsOnLand || float.IsNaN(t.X) || float.IsNaN(t.Y) || float.IsInfinity(t.X) || float.IsInfinity(t.Y)) return false;
            if (party.IsCurrentlyAtSea || party.DesiredAiNavigationType == MobileParty.NavigationType.Naval) return false;
            int group = party.Position.Face.FaceGroupIndex;
            long key = ((long)Math.Round(t.X * 10f) << 32) ^ ((long)Math.Round(t.Y * 10f) & 0xffffffffL) ^ ((long)group << 56);
            NearResult res;
            bool cached;
            lock (_diagLock) cached = _nearCache.TryGetValue(key, out res);
            if (!cached)
            {
                res = new NearResult();
                for (float r = 0.75f; r <= 30f && !res.Found; r += 0.75f)
                {
                    int steps = Math.Max(8, (int)(r * 4f));
                    for (int i = 0; i < steps; i++)
                    {
                        float a = (float)(i * 2.0 * Math.PI / steps);
                        var c = new CampaignVec2(new Vec2(t.X + r * (float)Math.Cos(a), t.Y + r * (float)Math.Sin(a)), true);
                        if (c.IsValid() && c.Face.FaceGroupIndex == group) { res.Found = true; res.P = c.ToVec2(); break; }
                    }
                }
                lock (_diagLock)
                {
                    _nearSearches++;
                    if (!res.Found) _nearMisses++;
                    if (_nearCache.Count > 20000) _nearCache.Clear();
                    _nearCache[key] = res;
                }
            }
            if (!res.Found) return false;
            Vec2 found = res.P;
            fixedTarget = new CampaignVec2(found, true);
            lock (_diagLock)
            {
                _nearFixes++;
                if (_nearFixedParties.Add(party) && (_nearFixedParties.Count <= 10 || _nearFixedParties.Count % 100 == 0))
                    Log($"nearest-valid fix #{_nearFixedParties.Count} party={party.StringId} target=({t.X:F2},{t.Y:F2}) -> ({found.X:F2},{found.Y:F2}) " +
                        $"dist={t.Distance(found):F2} group={group} settlement={party.TargetSettlement?.StringId ?? "-"} (searches {_nearSearches}, misses {_nearMisses})");
                else if (_nearFixes % 5000 == 0)
                    Log($"nearest-valid fix: {_nearFixes} fixes, {_nearFixedParties.Count} parties, {_nearSearches} searches, {_nearMisses} misses");
            }
            return true;
        }

        private static readonly HashSet<MobileParty> _landFixedParties = new HashSet<MobileParty>();
        private static long _landFixes;

        private static bool TryLandFix(MobileParty party, CampaignVec2 target, out CampaignVec2 fixedTarget)
        {
            fixedTarget = target;
            if (target.IsOnLand || target.ToVec2() == Vec2.Invalid) return false;
            if (party.IsCurrentlyAtSea || party.DesiredAiNavigationType == MobileParty.NavigationType.Naval) return false;
            var land = new CampaignVec2(target.ToVec2(), true);
            if (!land.IsValid()) return false;
            fixedTarget = land;
            lock (_diagLock)   // parties tick in parallel (ParallelTickMovingParties)
            {
                _landFixes++;
                if (_landFixedParties.Add(party))
                {
                    int c = _landFixedParties.Count;
                    if (c <= 10 || c % 100 == 0)
                        Log($"land-target fix #{c} party={party.StringId} target=({target.X:F2},{target.Y:F2}) land False->True (total fixes {_landFixes})");
                }
                else if (_landFixes % 1000 == 0)
                    Log($"land-target fix: {_landFixes} fixes, {_landFixedParties.Count} parties (repeat fixes = the AI keeps producing such targets)");
            }
            return true;
        }

        private static void AfterLoadPostfix(MobileParty __instance, CampaignVec2 __state)
        {
            try
            {
                CampaignVec2 now = __instance.MoveTargetPoint;
                if (now.IsOnLand == __state.IsOnLand) return;
                _afterLoadFlipped++;
                var original = new CampaignVec2(__state.ToVec2(), __state.IsOnLand);   // fresh copy, no cached face
                PathFaceRecord of = original.Face;
                bool ok = original.IsValid();
                if (_afterLoadLogged < 15)
                {
                    _afterLoadLogged++;
                    Log($"after-load target flip party={__instance.StringId} target=({__state.X:F2},{__state.Y:F2}) land {__state.IsOnLand}->{now.IsOnLand} " +
                        $"originalFaceNow={of.FaceIndex}/g{of.FaceGroupIndex} originalValidNow={ok} flippedValid={now.IsValid()} -> {(ok ? "restoring" : "left as is")}");
                }
                if (!ok) { _pendingOriginal[__instance] = original; return; }
                __instance.MoveTargetPoint = original;
                if (_isFleeing == null) _isFleeing = typeof(MobileParty).GetMethod("IsFleeing", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                bool flee = _isFleeing != null && (bool)_isFleeing.Invoke(__instance, null);
                _computePath?.Invoke(__instance, new object[] { original, __instance.DesiredAiNavigationType, !flee });
                _afterLoadRepaired++;
                if (_afterLoadRepaired % 50 == 0) Log("after-load repair: " + _afterLoadRepaired + " restored / " + _afterLoadFlipped + " flipped so far");
            }
            catch (Exception e)
            {
                if (_afterLoadLogged++ < 20) Log("after-load repair error: " + e.Message);
            }
        }

        // ---------- 7. workshop diagnostics ----------
        private static bool _workshopDiagDone;
        private static void WorkshopDiagPostfix(object __instance)
        {
            if (_workshopDiagDone) return;
            _workshopDiagDone = true;
            try
            {
                var dict = (System.Collections.IDictionary)__instance.GetType().GetField("_itemsInCategory", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(__instance);
                var allItems = TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObjectTypeList<TaleWorlds.Core.ItemObject>();
                var missing = new Dictionary<string, List<string>>();
                int outputs = 0;
                foreach (TaleWorlds.CampaignSystem.Settlements.Workshops.WorkshopType wt in TaleWorlds.CampaignSystem.Settlements.Workshops.WorkshopType.All)
                    foreach (var prod in wt.Productions)
                        foreach (var o in prod.Outputs)
                        {
                            outputs++;
                            TaleWorlds.Core.ItemCategory cat = o.Item1;
                            var list = dict.Contains(cat) ? (System.Collections.IList)dict[cat] : null;
                            if (list != null && list.Count > 0) continue;
                            string key = cat?.StringId ?? "(null)";
                            if (!missing.TryGetValue(key, out var w)) missing[key] = w = new List<string>();
                            if (!w.Contains(wt.StringId)) w.Add(wt.StringId);
                        }
                Log($"workshop diagnostics: {WorkshopTypeCount()} workshop types, {outputs} outputs, {missing.Count} output categories with NO producible item");
                foreach (var kv in missing)
                {
                    int any = 0, notMerch = 0;
                    foreach (var it in allItems)
                        if (it.ItemCategory != null && it.ItemCategory.StringId == kv.Key) { any++; if (it.NotMerchandise) notMerch++; }
                    Log($"   empty category {kv.Key}: used by [{string.Join(",", kv.Value)}]; items with this category in game: {any} (not merchandise: {notMerch})");
                }
            }
            catch (Exception e) { Log("workshop diagnostics error: " + e.Message); }
        }
        private static int WorkshopTypeCount() { int n = 0; foreach (var _ in TaleWorlds.CampaignSystem.Settlements.Workshops.WorkshopType.All) n++; return n; }

        // ---------- 3. distance cache ----------
        // Replaces A.G.a(): same work, but the LAST module with the cache file wins, like the client.
        private static bool DistanceCachePrefix()
        {
            try
            {
                string path = null, owner = null;
                foreach (ModuleInfo m in ModuleHelper.GetActiveModules())
                {
                    string p = Path.Combine(ModuleHelper.GetModuleFullPath(m.Id), "ModuleData", "DistanceCaches", "settlements_distance_cache_Default.bin");
                    if (File.Exists(p)) { path = p; owner = m.Id; }
                }
                var cache = new SandBoxNavigationCache(MobileParty.NavigationType.Default);
                if (path != null)
                {
                    Log("settlement distance cache from '" + owner + "': " + path);
                    cache.Deserialize(path);
                }
                else
                {
                    Log("no settlement distance cache file found; generating (slow)");
                    cache.GenerateCacheData();
                }
                Campaign.Current.Models.MapDistanceModel.RegisterDistanceCache(MobileParty.NavigationType.Default, cache);
                return false;
            }
            catch (Exception e)
            {
                Log("ERROR in distance cache override, falling back to the server's own code: " + e);
                return true;
            }
        }
    }

    // Minimal reflection wrapper around HarmonyLib.Harmony (whatever version is loaded).
    internal sealed class HarmonyProxy
    {
        private readonly object _harmony;
        private readonly MethodInfo _patch;
        private readonly Type _hm;

        public HarmonyProxy(string id)
        {
            Type harmonyType = null;
            if (!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "0Harmony"))
            {
                try { Assembly.Load(new AssemblyName("0Harmony")); } catch { /* reported below */ }
            }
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
            ParameterInfo[] ps = _patch.GetParameters();
            var args = new object[ps.Length];
            args[0] = original;
            args[1] = prefix == null ? null : Activator.CreateInstance(_hm, prefix);
            args[2] = postfix == null ? null : Activator.CreateInstance(_hm, postfix);
            // args[3] = transpiler (unused)
            args[4] = finalizer == null ? null : Activator.CreateInstance(_hm, finalizer);
            _patch.Invoke(_harmony, args);
        }
    }
}
