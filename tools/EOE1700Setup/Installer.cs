using System.IO.Compression;
using System.Reflection;

namespace EOE1700Setup;

public sealed class RequirementReport
{
    public List<(string Name, bool Ok, string Detail)> Items { get; } = new();
    public void Add(string name, bool ok, string detail) => Items.Add((name, ok, detail));
    public bool FriendReady { get; set; }
    public bool ServerReady { get; set; }
}

public static class Installer
{
    public const string ClientModuleId = "DedicatedServer.EOE1700CoopClient";
    public const string CompatModuleId = "DedicatedServer.EOE1700Compat";
    public const string TrModuleId = "DedicatedServer.EoE1700TR";
    public const string SoundModuleId = "DedicatedServer.1700SoundOverhaul";
    public const string HavanMeshModuleId = "EOE1700HavanMesh";

    public static RequirementReport Check(DetectedPaths paths, PackageScanResult packs)
    {
        var r = new RequirementReport();

        r.Add("Bannerlord 1.5.7 oyunu", paths.GameDir is not null,
            paths.GameDir ?? "Bulunamadi");

        var harm = packs.Harmony;
        r.Add("Harmony zip/klasor (1.5.7 uyumlu)", harm is not null,
            FormatPack(harm) ?? "Indirilenler / paket klasorunde yok");

        var eoe = packs.Eoe1571;
        r.Add("EoE 1700 1.5.7.1 zip/klasor", eoe is not null,
            FormatPack(eoe) ?? "Isminde 1.5.7.1 gecen EoE paketi yok");

        var otherEoe = packs.Best(PackageKind.Europe1700_Other);
        if (eoe is null && otherEoe is not null)
            r.Add("Uyari: baska EoE surumu", false, otherEoe.Label + " — 1.5.7.1 lazim");

        var coop = packs.Coop018;
        r.Add("Co-op 0.1.8 zip/klasor", coop is not null,
            FormatPack(coop) ?? "BannerlordCoop 0.1.8 yok (0.1.9 sayilmaz)");

        var kit = packs.Kit018;
        r.Add("Dedicated kit 0.1.8", kit is not null,
            FormatPack(kit) ?? "BannerlordCoop-DedicatedServer ...0.1.8 yok");

        r.Add("Gomulu: arkadas client", HasEmbedded("EOE1700_Coop_client.zip"), "v1.13.60 Co-op guvenli (HavanMesh yok, pack3 mesh var)");
        r.Add("Gomulu: sunucu paketi", HasEmbedded("EOE1700_Coop_server.zip"), "v0.6.0");
        r.Add("Gomulu: TR yama (coop)", HasEmbedded("EOE1700_TR_coop.zip"), "DedicatedServer.EoE1700TR");
        r.Add("Gomulu: ses yamasi (coop)", HasEmbedded("EOE1700_Sound_coop.zip"), "DedicatedServer.1700SoundOverhaul");

        var modulesAlreadyOk = paths.GameDir is not null
            && Directory.Exists(Path.Combine(paths.Modules, "Europe1700"))
            && Directory.Exists(Path.Combine(paths.Modules, "Bannerlord.Harmony"))
            && Directory.Exists(Path.Combine(paths.Modules, "Coop"));

        r.FriendReady = paths.GameDir is not null && harm is not null && eoe is not null && coop is not null
                        && HasEmbedded("EOE1700_Coop_client.zip");
        // Sunucu: kit + gomulu server + (arkadas paketleri HAZIR veya oyun Modules zaten dolu)
        r.ServerReady = paths.GameDir is not null && kit is not null && HasEmbedded("EOE1700_Coop_server.zip")
                        && (r.FriendReady || modulesAlreadyOk);
        if (modulesAlreadyOk)
            r.Add("Oyun Modules (EoE/Harmony/Coop)", true, paths.Modules);
        return r;
    }

    private static string? FormatPack(FoundPackage? p) =>
        p is null ? null : $"{(p.IsDirectory ? "klasor" : "arsiv")}: {p.Path}";

    /// <summary>
    /// Zip kokleri farkli olabilir:
    /// - ModName/...
    /// - Modules/ModName/...  (Nexus Harmony)
    /// </summary>
    private static string? FindExtractedModule(string modulesDir, string[] names)
    {
        foreach (var name in names)
        {
            var candidates = new[]
            {
                Path.Combine(modulesDir, name),
                Path.Combine(modulesDir, "Modules", name),
            };
            foreach (var c in candidates)
            {
                if (File.Exists(Path.Combine(c, "SubModule.xml")))
                    return c;
            }
        }

        // Sadece tercih edilen isimle, derin arama (BirthAndDeath vs. eski cokmeler)
        foreach (var name in names)
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(modulesDir, name, SearchOption.AllDirectories).Take(10))
                {
                    // Resmi modul icindeki eski yuvalanmis kopyayi alma
                    var rel = Path.GetRelativePath(modulesDir, dir);
                    if (rel.StartsWith("BirthAndDeath", StringComparison.OrdinalIgnoreCase)
                        || rel.StartsWith("SandBox", StringComparison.OrdinalIgnoreCase)
                        || rel.StartsWith("StoryMode", StringComparison.OrdinalIgnoreCase)
                        || rel.StartsWith("CustomBattle", StringComparison.OrdinalIgnoreCase)
                        || rel.StartsWith("Native", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (File.Exists(Path.Combine(dir, "SubModule.xml")))
                        return dir;
                }
            }
            catch { /* ignore */ }
        }
        return null;
    }

    public static void InstallFriendStack(
        DetectedPaths paths,
        PackageScanResult packs,
        Action<string> log,
        bool installTr,
        bool installSound,
        ProgressHub? progress = null)
    {
        if (paths.GameDir is null) throw new InvalidOperationException("Bannerlord oyun klasoru yok");
        var harm = packs.Harmony ?? throw new InvalidOperationException("Harmony paketi yok");
        var eoe = packs.Eoe1571 ?? throw new InvalidOperationException("EoE 1.5.7.1 paketi yok");
        var coop = packs.Coop018 ?? throw new InvalidOperationException("Co-op 0.1.8 paketi yok");

        var modules = paths.Modules;
        Directory.CreateDirectory(modules);
        var work = Path.Combine(Path.GetTempPath(), "EOE1700_friend_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            // Weights: Harmony 8%, EoE 55%, Coop 12%, client 8%, TR 5%, Sound 8%, finish 4%
            log("=== 1/5 Harmony ===");
            progress?.BeginPhase(0.00, 0.08, "Harmony kuruluyor...");
            InstallModuleFromPackage(harm, modules, "Bannerlord.Harmony", work, log, progress, "Bannerlord.Harmony");

            log("=== 2/5 Europe1700 (1.5.7.1) ===");
            log("UYARI: EoE zip buyuk (~5 GB). Acma+kopyalama 10-40 dk surebilir. Pencereyi KAPATMA; hata degil, calisiyor.");
            progress?.BeginPhase(0.08, 0.63, "EoE 1.5.7.1 kuruluyor (10-40 dk surebilir, bekleyin)...");
            InstallModuleFromPackage(eoe, modules, "Europe1700", work, log, progress, "Europe1700");

            log("=== 3/5 Co-op 0.1.8 ===");
            progress?.BeginPhase(0.63, 0.75, "Co-op 0.1.8 kuruluyor...");
            InstallModuleFromPackage(coop, modules, "Coop", work, log, progress, "Coop");

            log("=== 4/5 Arkadas client (gomulu) ===");
            progress?.BeginPhase(0.75, 0.83, "Arkadas client kuruluyor...");
            InstallClient(paths, log, progress: progress);

            if (installTr)
            {
                log("=== TR yama (gomulu coop-uyumlu) ===");
                progress?.BeginPhase(0.83, 0.88, "TR yama kuruluyor...");
                InstallEmbeddedModuleZip("EOE1700_TR_coop.zip", modules, TrModuleId, log, progress);
            }
            if (installSound)
            {
                log("=== Ses yamasi (gomulu coop-uyumlu) ===");
                progress?.BeginPhase(installTr ? 0.88 : 0.83, 0.96, "Ses yamasi kuruluyor...");
                InstallEmbeddedModuleZip("EOE1700_Sound_coop.zip", modules, SoundModuleId, log, progress);
            }

            progress?.BeginPhase(0.96, 1.0, "DLL engelleri kaldiriliyor + dogrulama...");
            // Kaynak arsivler + kurulan moduller
            UnblockFile(harm.Path, log);
            UnblockFile(eoe.Path, log);
            UnblockFile(coop.Path, log);
            var toUnblock = new List<string> { "Bannerlord.Harmony", "Europe1700", "Coop", ClientModuleId };
            if (installTr) toUnblock.Add(TrModuleId);
            if (installSound) toUnblock.Add(SoundModuleId);
            foreach (var mod in toUnblock)
            {
                var p = Path.Combine(modules, mod);
                UnblockTree(p, log);
                UnblockTreePowerShell(p, log);
            }
            // Emniyet: Modules altinda kalan Mark of the Web
            UnblockTreePowerShell(modules, log);

            VerifyFriendInstall(modules, installTr, installSound, log);
            progress?.PhaseProgress(1, "Arkadas kurulumu tamam — dogrulandi");
            log("ARKADAS KURULUMU TAMAM (dogrulama OK).");
            log("Launcher: Harmony, Coop, Europe1700, " + ClientModuleId
                + (installTr ? ", " + TrModuleId : "")
                + (installSound ? ", " + SoundModuleId : "")
                + " ACIK; EOE1700HavanMesh KAPALI (mesh Europe1700 pack3'te; acmak Co-op girisi bozar)."
                + " War Sails / BirthAndDeath / FastMode KAPALI. Her iki PC ayni client surumu.");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* ignore */ }
        }
    }

    public static void InstallModuleFromPackage(
        FoundPackage pack,
        string modulesDir,
        string targetModuleFolder,
        string workRoot,
        Action<string> log,
        ProgressHub? progress = null,
        params string[] preferredNames)
    {
        var dest = Path.Combine(modulesDir, targetModuleFolder);
        BackupThenReplace(dest, log);

        if (pack.IsDirectory)
        {
            // Klasor paket: tek kopya yeterli
            var src = ArchiveUtil.EnsureExtractedModule(pack, workRoot, log, preferredNames: preferredNames);
            if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            {
                log("Klasorden kopyalaniyor -> " + dest);
                progress?.PhaseProgress(0, "Kopyalaniyor: " + targetModuleFolder);
                CopyDirectory(src, dest, progress, 0, 1, targetModuleFolder);
            }
        }
        else
        {
            // Zip/7z: dogrudan Modules altina ac (temp'e ac + tekrar kopya YOK → ~2x daha hizli)
            log("Dogrudan Modules'e aciliyor (tek gecis): " + pack.Label);
            progress?.PhaseProgress(0, "Aciliyor -> Modules\\" + targetModuleFolder);
            ArchiveUtil.Extract(
                pack.Path,
                modulesDir,
                log,
                (f, s) => progress?.PhaseProgress(f, s));

            // Sadece hedef modul adina bak (baska modulleri yanlislikla secme)
            var names = preferredNames.Length > 0 ? preferredNames : new[] { targetModuleFolder };
            string? root = FindExtractedModule(modulesDir, names);
            if (root is null || !File.Exists(Path.Combine(root, "SubModule.xml")))
                throw new InvalidOperationException("Arsiv Modules altina acildi ama " + targetModuleFolder + " bulunamadi");

            if (!string.Equals(Path.GetFullPath(root), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
            {
                log("Modul klasoru tasiniyor: " + root + " -> " + dest);
                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                Directory.Move(root, dest);
            }

            // Nexus Harmony zip "Modules/Bannerlord.Harmony/..." acinca bos Modules\Modules kalabilir
            var stray = Path.Combine(modulesDir, "Modules");
            if (Directory.Exists(stray) && !Directory.EnumerateFileSystemEntries(stray).Any())
            {
                try { Directory.Delete(stray); } catch { /* ignore */ }
            }

            progress?.PhaseProgress(1, "Modules\\" + targetModuleFolder + " hazir");
        }

        if (!Directory.Exists(dest) || !File.Exists(Path.Combine(dest, "SubModule.xml")))
            throw new InvalidOperationException("Kurulum basarisiz: " + dest);
        UnblockFile(pack.Path, log);
        UnblockTree(dest, log);
        UnblockTreePowerShell(dest, log);
        log("Kuruldu: " + dest);
    }

    public static void InstallEmbeddedModuleZip(string logicalName, string modulesDir, string moduleId, Action<string> log, ProgressHub? progress = null)
    {
        using var zip = OpenEmbedded(logicalName);
        var dest = Path.Combine(modulesDir, moduleId);
        BackupThenReplace(dest, log);
        progress?.PhaseProgress(0.2, "Gomulu paket: " + moduleId);
        ExtractZipRootModule(zip, modulesDir, moduleId, log);
        progress?.PhaseProgress(0.9, "Kuruldu: " + moduleId);
        UnblockTree(dest, log);
        UnblockTreePowerShell(dest, log);
        log("Kuruldu: " + dest);
    }

    public static void InstallClient(DetectedPaths paths, Action<string> log, bool unblock = true, ProgressHub? progress = null)
    {
        if (paths.GameDir is null) throw new InvalidOperationException("Oyun klasoru yok");
        var modules = paths.Modules;
        Directory.CreateDirectory(modules);

        using var zip = OpenEmbedded("EOE1700_Coop_client.zip");
        var dest = Path.Combine(modules, ClientModuleId);
        BackupThenReplace(dest, log);

        log("Client paketi aciliyor (v1.13.60 havan + pack3 mesh, Co-op guvenli)...");
        progress?.PhaseProgress(0.25, "Client paketi yaziliyor...");
        ExtractZipRootModule(zip, modules, ClientModuleId, log);

        // Prefab + AssetPackages/pack3 only — NEVER install EOE1700HavanMesh (breaks Co-op module list).
        // pack3 = eoe_havan_a mesh; prefab without pack3 → native Main_map ACCESS_VIOLATION (friend 11.12 18:30).
        zip.Position = 0;
        progress?.PhaseProgress(0.55, "Europe1700 havan prefab+pack3...");
        InstallEurope1700HavanOverlayFromClientZip(zip, modules, log);
        DisableHavanMeshModuleIfPresent(modules, log);

        var coopMf = Path.Combine(modules, "Coop", "ModuleData", "coop_minor_factions.xml");
        if (Directory.Exists(Path.Combine(modules, "Coop", "ModuleData")))
            TryWriteMinorFactionsFromServerPack(coopMf, log);

        if (unblock)
        {
            UnblockTree(dest, log);
            UnblockTreePowerShell(dest, log);
        }
        progress?.PhaseProgress(1, "Client kuruldu");
        log("CLIENT KURULDU: " + dest);
        log("Launcher: " + ClientModuleId + " ACIK. EOE1700HavanMesh YOK/KAPALI (mesh = Europe1700\\AssetPackages\\pack3.tpac).");
    }

    /// <summary>
    /// Prefab + pack3 overlay. Mesh must be Europe1700/AssetPackages/pack3 — separate HavanMesh module breaks Co-op join.
    /// </summary>
    private static void InstallEurope1700HavanOverlayFromClientZip(Stream zipStream, string modulesDir, Action<string> log)
    {
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        bool prefabs = false;
        bool pack3 = false;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")))
                continue;
            var name = entry.FullName.Replace('/', '\\');
            if (!name.StartsWith("Europe1700_overlay\\", StringComparison.OrdinalIgnoreCase)) continue;
            var rel = name.Substring("Europe1700_overlay\\".Length);
            if (string.IsNullOrEmpty(rel)) continue;
            var outPath = Path.Combine(modulesDir, "Europe1700", rel);
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(outPath);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            if (File.Exists(outPath) && !File.Exists(outPath + ".pre_havan_yedek"))
                File.Copy(outPath, outPath + ".pre_havan_yedek", true);
            entry.ExtractToFile(outPath, true);
            if (rel.StartsWith("Prefabs\\", StringComparison.OrdinalIgnoreCase)) prefabs = true;
            if (rel.EndsWith("pack3.tpac", StringComparison.OrdinalIgnoreCase)) pack3 = true;
        }
        if (prefabs) log("Europe1700 havan prefab yamasi yazildi");
        else log("Uyari: zip icinde Europe1700_overlay Prefabs yok");
        if (pack3) log("Europe1700 AssetPackages\\pack3.tpac yazildi (eoe_havan_a mesh)");
        else log("HATA riski: zip icinde pack3.tpac yok — Main_map native crash olabilir");
    }

    /// <summary>
    /// Move any EOE1700HavanMesh folder (live or an old "_DISABLED_coop" rename) OUT of Modules.
    /// The launcher finds modules by the &lt;Id&gt; in SubModule.xml, not by folder name, so a renamed folder inside
    /// Modules is still listed and can be ticked by mistake (dedicated ModuleValidation then REJECTs the join, 11.12 18:15).
    /// Target: &lt;game&gt;\_EOE1700_disabled_modules\&lt;folder&gt;_&lt;timestamp&gt; (nothing is deleted).
    /// </summary>
    private static void DisableHavanMeshModuleIfPresent(string modulesDir, Action<string> log)
    {
        var parking = Path.Combine(Path.GetDirectoryName(modulesDir.TrimEnd('\\', '/')) ?? modulesDir, "_EOE1700_disabled_modules");
        foreach (var name in new[] { HavanMeshModuleId, HavanMeshModuleId + "_DISABLED_coop" })
        {
            var dir = Path.Combine(modulesDir, name);
            if (!Directory.Exists(dir)) continue;
            try
            {
                Directory.CreateDirectory(parking);
                var dst = Path.Combine(parking, name + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.Move(dir, dst);
                log(name + " Modules disina tasindi -> " + dst + " (Launcher artik gostermez, Co-op girisi bozulmaz)");
            }
            catch (Exception ex)
            {
                log("HavanMesh tasima uyarisi (" + name + "): " + ex.Message + " — klasoru Modules disina elle tasi");
            }
        }
    }

    public static void InstallServer(DetectedPaths paths, PackageScanResult packs, Action<string> log, bool refreshEurope, bool unblock = true, ProgressHub? progress = null)
    {
        if (paths.GameDir is null) throw new InvalidOperationException("Oyun klasoru yok");
        var kitPack = packs.Kit018 ?? throw new InvalidOperationException("Dedicated kit 0.1.8 yok");

        // Ensure game modules exist for copy source
        paths.Europe1700GameDir = Path.Combine(paths.Modules, "Europe1700");
        paths.HarmonyGameDir = Path.Combine(paths.Modules, "Bannerlord.Harmony");
        if (!Directory.Exists(paths.Europe1700GameDir))
            throw new InvalidOperationException("Once arkadas kurulumunu yap (Europe1700 oyunda yok)");
        if (!Directory.Exists(paths.HarmonyGameDir))
            throw new InvalidOperationException("Once arkadas kurulumunu yap (Harmony oyunda yok)");

        var work = Path.Combine(Path.GetTempPath(), "EOE1700_server_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            log("Dedicated kit hazirlaniyor...");
            progress?.BeginPhase(0.0, 0.45, "Dedicated kit hazirlaniyor...");
            var kitDir = ArchiveUtil.EnsureExtractedKit(kitPack, work, log, progress);
            paths.KitDir = kitDir;
            log("Kit: " + kitDir);

            var sm = paths.KitModules;
            Directory.CreateDirectory(sm);

            progress?.BeginPhase(0.45, 0.55, "Sunucu paketi aciliyor...");
            using var zip = OpenEmbedded("EOE1700_Coop_server.zip");
            var packWork = Path.Combine(work, "serverpack");
            Directory.CreateDirectory(packWork);
            ZipFile.ExtractToDirectory(zip, packWork);

            var packCompat = Path.Combine(packWork, CompatModuleId);
            var packShim = Path.Combine(packWork, "EOE1700ServerShim.dll");
            var packMf = Path.Combine(packWork, "coop_minor_factions.xml");
            if (!Directory.Exists(packCompat)) throw new DirectoryNotFoundException("Pakette compat yok");
            if (!File.Exists(packShim)) throw new FileNotFoundException("Pakette shim yok", packShim);

            var harmDst = Path.Combine(sm, "Bannerlord.Harmony");
            if (!Directory.Exists(harmDst))
            {
                log("Kit'e Harmony kopyalaniyor...");
                progress?.BeginPhase(0.55, 0.62, "Kit'e Harmony kopyalaniyor...");
                CopyDirectory(paths.HarmonyGameDir, harmDst, progress);
            }
            else log("Kit Harmony zaten var");

            // 11.12: pin 0Harmony/Mono* into engine\bin\Win64_Shipping_Server (MessageBox spam fix).
            // Do NOT load Bannerlord.Harmony.dll on dedicated — it references System.Windows.Forms and kills the server
            // (friend panel 11.12 10:49: OnSubModuleLoad failed … System.Windows.Forms).
            EnsureKitHarmonyServerDependencies(kitDir, harmDst, sm, log);

            var eoeDst = Path.Combine(sm, "Europe1700");
            if (Directory.Exists(eoeDst) && refreshEurope)
            {
                var bak = eoeDst + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
                log("Eski kit Europe1700 yedek: " + bak);
                Directory.Move(eoeDst, bak);
            }
            if (!Directory.Exists(eoeDst))
            {
                log("Kit'e Europe1700 kopyalaniyor (uzun surebilir)...");
                progress?.BeginPhase(0.62, 0.92, "Kit'e Europe1700 kopyalaniyor...");
                CopyDirectory(paths.Europe1700GameDir, eoeDst, progress);
            }
            else log("Kit Europe1700 zaten var");

            progress?.BeginPhase(0.92, 0.98, "Europe1700 sunucu yamasi...");
            log("Europe1700 sunucu yamasi...");
            EuropePatcher.Patch(eoeDst, packShim, log);

            var compatDst = Path.Combine(sm, CompatModuleId);
            BackupThenReplace(compatDst, log);
            log("Compat modul kopyalaniyor...");
            progress?.BeginPhase(0.98, 1.0, "Compat modul kopyalaniyor...");
            CopyDirectory(packCompat, compatDst, progress);

            var kitMf = Path.Combine(sm, "Coop", "ModuleData", "coop_minor_factions.xml");
            if (File.Exists(packMf) && Directory.Exists(Path.GetDirectoryName(kitMf)!))
            {
                if (File.Exists(kitMf))
                    File.Copy(kitMf, kitMf + ".orijinal_yedek", true);
                File.Copy(packMf, kitMf, true);
                log("coop_minor_factions.xml (kit) yazildi");
            }

            var gameMf = Path.Combine(paths.Modules, "Coop", "ModuleData", "coop_minor_factions.xml");
            if (File.Exists(packMf) && Directory.Exists(Path.GetDirectoryName(gameMf)!))
            {
                if (File.Exists(gameMf) && !File.Exists(gameMf + ".orijinal_yedek"))
                    File.Copy(gameMf, gameMf + ".orijinal_yedek", true);
                File.Copy(packMf, gameMf, true);
            }

            var data = paths.DataDir!;
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(Path.Combine(data, "Game Saves"));
            var sampleSrc = Path.Combine(packWork, "ornek_server-config.json");
            var cfg = Path.Combine(data, "server-config.json");
            if (!File.Exists(cfg) && File.Exists(sampleSrc))
            {
                File.Copy(sampleSrc, cfg);
                log("ornek server-config.json yazildi: " + cfg);
            }
            else if (File.Exists(cfg))
                log("server-config.json zaten var (dokunulmadi)");

            if (unblock) UnblockTree(sm, log);

            VerifyServerHarmonyBin(kitDir, log);

            log("SUNUCU UYUMLULUK KURULDU. Kit: " + kitDir);
            log("Kalan: New Game kaydet -> DATA\\Game Saves\\ ; Steam acik sunucuyu baslat.");
            log("BannerlordCoopServerManager Save Mods KULLANMA.");
            progress?.PhaseProgress(1, "Sunucu kurulumu tamam");
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// Friend 11.12 morning: Cannot load 0Harmony/Mono.* from kit engine\bin\Win64_Shipping_Server (MessageBox spam; shim OK).
    /// Friend 11.12 10:49 after Client→Server mirror: Bannerlord.Harmony.dll OnSubModuleLoad → System.Windows.Forms missing → server dies.
    /// Dedicated needs the dependency DLLs only; Coop/compat bootstraps Harmony. Do not load Bannerlord.Harmony.dll (WinForms UI module).
    /// </summary>
    private static readonly string[] HarmonyServerDependencyDlls =
    {
        "0Harmony.dll",
        "Mono.Cecil.dll",
        "Mono.Cecil.Mdb.dll",
        "Mono.Cecil.Pdb.dll",
        "Mono.Cecil.Rocks.dll",
        "MonoMod.Core.dll",
        "MonoMod.Backports.dll",
        "MonoMod.Iced.dll",
        "MonoMod.ILHelpers.dll",
        "MonoMod.Utils.dll",
        "MonoMod.RuntimeDetour.dll",
    };

    private static void EnsureKitHarmonyServerDependencies(string kitDir, string harmModuleDst, string kitModules, Action<string> log)
    {
        var serverBin = Path.Combine(kitDir, "engine", "bin", "Win64_Shipping_Server");
        Directory.CreateDirectory(serverBin);

        // Prefer Client dep folder for source files; never treat Bannerlord.Harmony.dll as a dep.
        var harmClient = Path.Combine(harmModuleDst, "bin", "Win64_Shipping_Client");
        if (!Directory.Exists(harmClient))
            harmClient = Path.Combine(harmModuleDst, "bin", "Win64_Shipping_Server");
        var coopServer = Path.Combine(kitModules, "Coop", "bin", "Win64_Shipping_Server");

        int copied = 0;
        foreach (var name in HarmonyServerDependencyDlls)
        {
            var src = ResolveDepSource(name, Directory.Exists(harmClient) ? harmClient : null, coopServer);
            if (src is null) continue;
            File.Copy(src, Path.Combine(serverBin, name), true);
            copied++;
        }
        log("Kit server bin Harmony bagimliliklari: " + copied + " DLL -> " + serverBin);

        // Module Server bin: deps only (so Assemblies= resolve). Strip Bannerlord.Harmony.dll (WinForms).
        var harmServer = Path.Combine(harmModuleDst, "bin", "Win64_Shipping_Server");
        Directory.CreateDirectory(harmServer);
        int hm = 0;
        foreach (var name in HarmonyServerDependencyDlls)
        {
            var src = ResolveDepSource(name, Directory.Exists(harmClient) ? harmClient : null, coopServer);
            if (src is null) continue;
            File.Copy(src, Path.Combine(harmServer, name), true);
            hm++;
        }
        var uiDll = Path.Combine(harmServer, "Bannerlord.Harmony.dll");
        if (File.Exists(uiDll))
        {
            var bak = uiDll + ".winforms_yedek_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            File.Move(uiDll, bak);
            log("Kit Harmony Server: Bannerlord.Harmony.dll kaldirildi (WinForms) -> " + Path.GetFileName(bak));
        }
        // Neutralize SubModule load of Bannerlord.Harmony.dll on dedicated (Coop bootstraps 0Harmony).
        NeutralizeHarmonySubModuleXml(harmModuleDst, log);
        log("Kit Harmony Win64_Shipping_Server: " + hm + " dep DLL (Bannerlord.Harmony.dll yok)");
    }

    /// <summary>
    /// Keep module Id/order for Co-op, but do not instantiate Bannerlord.Harmony.SubModule (WinForms).
    /// </summary>
    private static void NeutralizeHarmonySubModuleXml(string harmModuleDst, Action<string> log)
    {
        var xmlPath = Path.Combine(harmModuleDst, "SubModule.xml");
        if (!File.Exists(xmlPath)) return;
        var text = File.ReadAllText(xmlPath);
        if (text.Contains("EOE1700_DEDICATED_HARMONY_DEPS_ONLY", StringComparison.Ordinal))
        {
            log("Kit Harmony SubModule.xml zaten dedicated-safe");
            return;
        }
        if (!text.Contains("<DLLName value=\"Bannerlord.Harmony.dll\"", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("<DLLName value='Bannerlord.Harmony.dll'", StringComparison.OrdinalIgnoreCase))
        {
            log("Kit Harmony SubModule.xml: Bannerlord.Harmony.dll yok (dokunulmadi)");
            return;
        }

        var bak = xmlPath + ".orijinal_yedek";
        if (!File.Exists(bak))
            File.Copy(xmlPath, bak);

        // Replace SubModules block with empty + marker comment.
        var replaced = System.Text.RegularExpressions.Regex.Replace(
            text,
            @"<SubModules>[\s\S]*?</SubModules>",
            "<!-- EOE1700_DEDICATED_HARMONY_DEPS_ONLY: Bannerlord.Harmony.dll uses System.Windows.Forms; dedicated loads 0Harmony via Coop/compat. Deps are in bin/Win64_Shipping_Server + engine/bin. -->\n  <SubModules>\n  </SubModules>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        if (ReferenceEquals(replaced, text) || replaced == text)
        {
            log("Kit Harmony SubModule.xml: SubModules blogu degistirilemedi");
            return;
        }
        File.WriteAllText(xmlPath, replaced);
        log("Kit Harmony SubModule.xml: SubModules bosaltildi (dedicated WinForms crash onlemi)");
    }

    private static string? FirstExistingDir(params string[] candidates)
    {
        foreach (var c in candidates)
            if (!string.IsNullOrEmpty(c) && Directory.Exists(c)) return c;
        return null;
    }

    private static string? ResolveDepSource(string name, string? harmClient, string coopServer)
    {
        if (harmClient != null)
        {
            var p = Path.Combine(harmClient, name);
            if (File.Exists(p)) return p;
        }
        if (Directory.Exists(coopServer))
        {
            var p = Path.Combine(coopServer, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    public static void VerifyServerHarmonyBin(string kitDir, Action<string> log)
    {
        var serverBin = Path.Combine(kitDir, "engine", "bin", "Win64_Shipping_Server");
        var missing = new List<string>();
        foreach (var name in HarmonyServerDependencyDlls)
        {
            // RuntimeDetour is optional on some Harmony packs; require the set friend MessageBox listed.
            if (name == "MonoMod.RuntimeDetour.dll") continue;
            if (!File.Exists(Path.Combine(serverBin, name)))
                missing.Add(name);
        }
        if (missing.Count > 0)
            throw new InvalidOperationException(
                "Kit engine\\bin\\Win64_Shipping_Server Harmony DLL eksik: " + string.Join(", ", missing)
                + " (arkadas 11.12 MessageBox). Kit Harmony/Coop bin kaynaklarini kontrol et.");
        log("Dogrulama: kit Win64_Shipping_Server Harmony DLL'leri mevcut.");
    }

    private static void BackupThenReplace(string dest, Action<string> log)
    {
        if (!Directory.Exists(dest)) return;
        var bak = dest + ".bak_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
        log("Yedek: " + bak);
        Directory.Move(dest, bak);
    }

    private static void TryWriteMinorFactionsFromServerPack(string destMf, Action<string> log)
    {
        try
        {
            using var zip = OpenEmbedded("EOE1700_Coop_server.zip");
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            var e = archive.GetEntry("coop_minor_factions.xml");
            if (e is null) return;
            if (File.Exists(destMf) && !File.Exists(destMf + ".orijinal_yedek"))
                File.Copy(destMf, destMf + ".orijinal_yedek", true);
            e.ExtractToFile(destMf, true);
            log("coop_minor_factions.xml (oyun Coop) guncellendi");
        }
        catch (Exception ex)
        {
            log("minor factions atlandi: " + ex.Message);
        }
    }

    private static void ExtractZipRootModule(Stream zipStream, string modulesDir, string moduleId, Action<string> log)
    {
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")))
                continue;
            var name = entry.FullName.Replace('/', '\\');
            if (name.StartsWith(moduleId + "\\", StringComparison.OrdinalIgnoreCase)
                || name.Equals(moduleId, StringComparison.OrdinalIgnoreCase))
            {
                var outPath = Path.Combine(modulesDir, name);
                if (string.IsNullOrEmpty(entry.Name))
                {
                    Directory.CreateDirectory(outPath);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                entry.ExtractToFile(outPath, true);
            }
        }
        if (!Directory.Exists(Path.Combine(modulesDir, moduleId)))
            throw new InvalidOperationException("Zip icinde " + moduleId + " klasoru bulunamadi");
        log("Modul cikarildi: " + moduleId);
    }

    private static Stream OpenEmbedded(string logicalName)
    {
        var asm = Assembly.GetExecutingAssembly();
        var s = asm.GetManifestResourceStream(logicalName);
        if (s is null)
        {
            var names = string.Join(", ", asm.GetManifestResourceNames());
            throw new FileNotFoundException("Gomulu kaynak yok: " + logicalName + " | mevcut: " + names);
        }
        var ms = new MemoryStream();
        s.CopyTo(ms);
        ms.Position = 0;
        return ms;
    }

    private static bool HasEmbedded(string logicalName)
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceStream(logicalName) is not null
               || asm.GetManifestResourceNames().Any(n => n.EndsWith(logicalName, StringComparison.Ordinal));
    }

    public static void CopyDirectory(
        string src,
        string dst,
        ProgressHub? progress = null,
        double phaseLocalStart = 0,
        double phaseLocalEnd = 1,
        string? label = null)
    {
        src = Path.GetFullPath(src).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        dst = Path.GetFullPath(dst).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Directory.CreateDirectory(dst);
        foreach (var dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, dir);
            Directory.CreateDirectory(Path.Combine(dst, rel));
        }

        var files = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).ToList();
        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var rel = Path.GetRelativePath(src, file);
            var target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
            if (progress != null && files.Count > 0 && (i % 25 == 0 || i + 1 == files.Count))
            {
                var local = phaseLocalStart + (phaseLocalEnd - phaseLocalStart) * ((i + 1.0) / files.Count);
                progress.PhaseProgress(local, $"Kopyalaniyor {label ?? Path.GetFileName(dst)} ({i + 1}/{files.Count})");
            }
        }
    }

    public static void UnblockFile(string path, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) && !Directory.Exists(path)) return;
        try
        {
            // ADS sil (File.Exists ADS'de guvenilmez — her zaman dene)
            if (File.Exists(path))
            {
                try { File.Delete(path + ":Zone.Identifier"); } catch { /* yoksa normal */ }
            }
            UnblockTreePowerShell(path, log);
        }
        catch (Exception ex)
        {
            log("Unblock uyarisi (" + path + "): " + ex.Message);
        }
    }

    public static void UnblockTree(string root, Action<string> log)
    {
        if (!Directory.Exists(root)) return;
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                // Exists kontrolu yapma — ADS bazen Exists=false doner
                File.Delete(f + ":Zone.Identifier");
                n++;
            }
            catch
            {
                // ADS yok veya erisim yok
            }
        }
        log($"Unblock ADS denemesi: {n} dosya tarandi ({root})");
    }

    /// <summary>PowerShell Unblock-File — Bannerlord "DLL could not be loaded" icin en guvenilir yol.</summary>
    public static void UnblockTreePowerShell(string path, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(path) || (!File.Exists(path) && !Directory.Exists(path))) return;
        try
        {
            var ps = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments =
                    "-NoProfile -ExecutionPolicy Bypass -Command " +
                    "\"Get-ChildItem -LiteralPath '" + path.Replace("'", "''") +
                    "' -Recurse -Force -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (ps != null)
            {
                ps.WaitForExit(120_000);
                log("Unblock-File OK: " + path);
            }
        }
        catch (Exception ex)
        {
            log("Unblock-File uyarisi: " + ex.Message);
        }
    }

    public static void VerifyFriendInstall(string modules, bool tr, bool sound, Action<string> log)
    {
        void NeedFile(string rel)
        {
            var p = Path.Combine(modules, rel);
            if (!File.Exists(p))
                throw new InvalidOperationException("Eksik dosya (kurulum yarim): " + p);
        }
        void NeedDir(string rel)
        {
            var p = Path.Combine(modules, rel);
            if (!Directory.Exists(p))
                throw new InvalidOperationException("Eksik klasor (kurulum yarim): " + p);
        }

        NeedFile(@"Bannerlord.Harmony\SubModule.xml");
        NeedFile(@"Europe1700\SubModule.xml");
        NeedFile(@"Europe1700\bin\Win64_Shipping_Client\Europe1700.dll");
        NeedFile(@"Coop\SubModule.xml");
        NeedFile(@"Coop\bin\Win64_Shipping_Client\Coop.dll");
        NeedFile(@"Coop\ModuleData\coop_minor_factions.xml");
        NeedFile(ClientModuleId + @"\SubModule.xml");
        NeedFile(ClientModuleId + @"\bin\Win64_Shipping_Client\DedicatedServer.EOE1700CoopClient.dll");
        NeedFile(ClientModuleId + @"\bin\Win64_Shipping_Client\EOE1700CoopClient.CannonSync.dll");
        NeedFile(ClientModuleId + @"\bin\Win64_Shipping_Client\RTSCamera.dll");
        NeedFile(ClientModuleId + @"\bin\Win64_Shipping_Client\MissionLibrary.dll");
        NeedFile(ClientModuleId + @"\ModuleData\ayarlar.txt");
        NeedFile(@"Europe1700\Prefabs\props_siege_trebuchets.xml");
        NeedFile(@"Europe1700\AssetPackages\pack3.tpac");
        var ayar = File.ReadAllText(Path.Combine(modules, ClientModuleId, "ModuleData", "ayarlar.txt"));
        if (!ayar.Contains("top_havan_hiz=", StringComparison.Ordinal))
            throw new InvalidOperationException("ayarlar.txt havan anahtarlari eksik (top_havan_hiz)");
        var sm = File.ReadAllText(Path.Combine(modules, ClientModuleId, "SubModule.xml"));
        if (!sm.Contains("v1.13.5", StringComparison.Ordinal))
            log("Uyari: SubModule.xml surumu v1.13.5x degil");

        // minor factions duzeltmesi
        var mf = File.ReadAllText(Path.Combine(modules, "Coop", "ModuleData", "coop_minor_factions.xml"));
        if (!mf.Contains("town_sigtuna", StringComparison.OrdinalIgnoreCase)
            && mf.Contains("town_S1", StringComparison.Ordinal))
            throw new InvalidOperationException("coop_minor_factions.xml hala bozuk (town_S1). Client adimi minor factions yazamadi.");

        if (tr)
        {
            NeedDir(TrModuleId);
            NeedFile(TrModuleId + @"\SubModule.xml");
        }
        if (sound)
        {
            NeedDir(SoundModuleId);
            NeedFile(SoundModuleId + @"\SubModule.xml");
        }

        log("Dogrulama: zorunlu DLL/XML dosyalari mevcut.");
    }
}
