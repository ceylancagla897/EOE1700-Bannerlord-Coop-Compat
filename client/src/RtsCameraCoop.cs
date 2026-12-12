// v1.13.57: RTS Camera (MIT, Li Zhenhuan - see RTSCamera_LICENSE.txt) runs as a 2nd SubModule inside this module.
// Co-op unsafe parts of it are switched off here with Harmony prefixes; RTSCamera.dll itself is not modified.
//  - mission time (slow motion, pause, fast forward, hideout fast forward): every PC runs its own clock -> desync
//  - control another soldier (after death / E on a troop): changes Agent.Main and Co-op agent authority
//  - invulnerable cheat, switch team cheat
//  - campaign side: skill XP, skill effects objects, campaign behaviours (save data / "command the battle" menu)
// Allowed: free camera (F10), camera movement, giving orders from the camera, following a formation,
// taking back control of your OWN hero.
using System;
using System.Reflection;
using TaleWorlds.MountAndBlade;

namespace DedicatedServer.EOE1700CoopClient
{
    public partial class SubModule
    {
        private static bool _rtsPatched;
        private static Assembly _rtsAsm;
        private static int _rtsBlockMsgCount;

        private static Assembly RtsAssembly()
        {
            if (_rtsAsm != null) return _rtsAsm;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "RTSCamera") { _rtsAsm = a; break; }
            return _rtsAsm;
        }

        private static void ApplyRtsCameraCoopPatches()
        {
            if (_rtsPatched) return;
            _rtsPatched = true;
            Assembly asm = RtsAssembly();
            if (asm == null) { Log("rts camera: RTSCamera.dll not loaded, nothing to patch"); return; }
            var h = new HarmonyProxy("DedicatedServer.EOE1700CoopClient.rtscoop");
            MethodInfo blockVoid = typeof(SubModule).GetMethod(nameof(RtsBlockVoid), BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo blockBool = typeof(SubModule).GetMethod(nameof(RtsBlockBool), BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo allowOriginal = typeof(SubModule).GetMethod(nameof(RtsAllowOriginal), BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo forceControl = typeof(SubModule).GetMethod(nameof(RtsForceControlPrefix), BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo setToMain = typeof(SubModule).GetMethod(nameof(RtsSetToMainAgentPrefix), BindingFlags.NonPublic | BindingFlags.Static);

            int ok = 0, miss = 0;
            Action<string, string, Type[], MethodInfo> patch = (typeName, method, args, prefix) =>
            {
                try
                {
                    Type t = asm.GetType(typeName, false);
                    MethodInfo m = null;
                    if (t != null)
                    {
                        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                        m = args == null ? t.GetMethod(method, all) : t.GetMethod(method, all, null, args, null);
                    }
                    if (m == null) { miss++; Log("rts camera: NOT FOUND " + typeName + "." + method); return; }
                    h.Patch(m, prefix: prefix);
                    ok++;
                }
                catch (Exception ex) { miss++; Log("rts camera: patch error " + typeName + "." + method + ": " + ex.Message); }
            };

            // mission time
            const string speed = "RTSCamera.Logic.SubLogic.MissionSpeedLogic";
            patch(speed, "AfterStart", Type.EmptyTypes, blockVoid);
            patch(speed, "OnToggleFreeCamera", null, blockVoid);
            patch(speed, "OnMissionTick", null, blockVoid);
            patch(speed, "TogglePause", null, blockVoid);
            patch(speed, "SetSlowMotionMode", null, blockVoid);
            patch(speed, "SetFastForwardMode", null, blockVoid);
            patch("RTSCamera.Patch.Patch_Mission", "Prefix_UpdateSceneTimeSpeed", null, allowOriginal);

            // control of other soldiers (own hero stays allowed)
            const string ctl = "RTSCamera.Logic.SubLogic.ControlTroopLogic";
            patch(ctl, "SetToMainAgent", new[] { typeof(Agent) }, setToMain);
            patch(ctl, "ForceControlAgent", new[] { typeof(Agent) }, forceControl);

            // cheats
            patch("RTSCamera.Logic.SubLogic.DisableDeathLogic", "SetDisableDeath", null, blockVoid);
            patch("RTSCamera.Logic.SubLogic.SwitchTeamLogic", "SwapTeam", null, blockVoid);

            // campaign side
            const string skill = "RTSCamera.Logic.SubLogic.CampaignSkillLogic";
            patch(skill, "ShouldGainSkillXp", null, blockBool);
            patch(skill, "GiveXpForScouting", null, blockVoid);
            patch(skill, "GiveXpForTactics", null, blockVoid);
            patch("RTSCamera.RTSCameraSubModule", "AddCampaignBehavior", null, blockVoid);
            patch("RTSCamera.RTSCameraSubModule", "RegisterSubModuleObjects", null, blockVoid);

            Log("rts camera: co-op guard active (" + ok + " patches, " + miss + " missing)");
        }

        // Every mission: force the config switches that touch time / control / campaign to off
        // (the player may have turned them on in the L menu; the file on disk is left as it is).
        private static void RtsForceSafeConfig()
        {
            try
            {
                Assembly asm = RtsAssembly();
                if (asm == null) return;
                Type cfgT = asm.GetType("RTSCamera.Config.RTSCameraConfig", false);
                if (cfgT == null) return;
                MethodInfo get = null;
                for (Type b = cfgT.BaseType; b != null && get == null; b = b.BaseType)
                    get = b.GetMethod("Get", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                object cfg = get != null ? get.Invoke(null, null) : null;
                if (cfg == null) return;
                int n = 0;
                foreach (string f in new[] { "SlowMotionMode", "SlowMotionOnRtsView", "OverrideFastForwardSpeed", "ControlAllyAfterDeath",
                                             "LimitCameraDistance", "DisableDeathHotkeyEnabled", "SwitchTeamHotkeyEnabled" })
                {
                    FieldInfo fi = cfgT.GetField(f, BindingFlags.Public | BindingFlags.Instance);
                    if (fi != null && fi.FieldType == typeof(bool) && (bool)fi.GetValue(cfg)) { fi.SetValue(cfg, false); n++; }
                }
                FieldInfo ff = cfgT.GetField("FastForwardHideout", BindingFlags.Public | BindingFlags.Instance);
                if (ff != null && ff.FieldType.IsEnum && Convert.ToInt32(ff.GetValue(cfg)) != 0) { ff.SetValue(cfg, Enum.ToObject(ff.FieldType, 0)); n++; }
                if (n > 0) Log("rts camera: " + n + " co-op unsafe option(s) forced off for this battle");
            }
            catch (Exception ex) { Log("rts camera: config guard error " + ex.Message); }
        }

        private static bool RtsBlockVoid() { return false; }

        private static bool RtsBlockBool(ref bool __result) { __result = false; return false; }

        // their prefix returns true = run the original Mission.UpdateSceneTimeSpeed untouched
        private static bool RtsAllowOriginal(ref bool __result) { __result = true; return false; }

        private static bool RtsSetToMainAgentPrefix(Agent agent, ref bool __result)
        {
            Mission m = Mission.Current;
            if (agent == null || (m != null && agent == m.MainAgent)) return true;
            RtsBlockedMessage();
            __result = false;
            return false;
        }

        private static bool RtsForceControlPrefix(Agent agent, ref bool __result)
        {
            Mission m = Mission.Current;
            if (agent == null || (m != null && agent == m.MainAgent)) return true;   // taking back your own hero is fine
            RtsBlockedMessage();
            __result = false;
            return false;
        }

        private static void RtsBlockedMessage()
        {
            if (_rtsBlockMsgCount++ % 5 != 0) return;
            try { TaleWorlds.Library.InformationManager.DisplayMessage(new TaleWorlds.Library.InformationMessage("Co-op: baska askeri kontrol etmek kapali (RTS kamera sadece izler / emir verir)")); } catch { }
            Log("rts camera: blocked control of another soldier");
        }
    }
}
