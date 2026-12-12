namespace EOE1700Setup;

public enum PackageKind
{
    Europe1700_1571,
    Europe1700_Other,
    Coop018,
    CoopOther,
    Harmony,
    DedicatedKit018,
    DedicatedKitOther,
    TrYama,
    SoundOverhaul,
    OurClient,
    OurServer,
    Unknown
}

public sealed class FoundPackage
{
    public PackageKind Kind { get; init; }
    public string Path { get; init; } = "";
    public bool IsDirectory { get; init; }
    public string Label { get; init; } = "";
    public long SizeBytes { get; init; }
}

public sealed class PackageScanResult
{
    public List<FoundPackage> All { get; } = new();

    public FoundPackage? Best(PackageKind kind) =>
        All.Where(p => p.Kind == kind && !IsBackupPath(p.Path))
           // Zip/7z once, klasor sonra; surum skoru (Harmony 2.4.3 > 2.4.2)
           .OrderBy(p => p.IsDirectory ? 1 : 0)
           .ThenByDescending(VersionScore)
           .ThenByDescending(p => p.SizeBytes)
           .FirstOrDefault();

    /// <summary>Pack klasoru verildiyse once oradaki (kok) paketleri tercih et.</summary>
    public FoundPackage? BestInPack(PackageKind kind, string? packFolder)
    {
        if (string.IsNullOrWhiteSpace(packFolder) || !Directory.Exists(packFolder))
            return Best(kind);
        var packFull = Path.GetFullPath(packFolder);
        var inPack = All.Where(p => p.Kind == kind
                                    && Path.GetFullPath(p.Path).StartsWith(packFull, StringComparison.OrdinalIgnoreCase)
                                    && !IsBackupPath(p.Path))
            .OrderBy(p => p.IsDirectory ? 1 : 0)
            .ThenBy(p => Path.GetDirectoryName(p.Path)?.Length ?? 0) // daha sığ = paket kökü
            .ThenByDescending(VersionScore)
            .ThenByDescending(p => p.SizeBytes)
            .FirstOrDefault();
        return inPack ?? Best(kind);
    }

    /// <summary>Dosya adindaki en yuksek x.y.z[.w] surumunu skorlar (yoksa 0).</summary>
    private static long VersionScore(FoundPackage p)
    {
        long best = 0;
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(p.Label, @"\d+\.\d+\.\d+(?:\.\d+)?"))
        {
            var parts = m.Value.Split('.');
            if (parts.Length < 3) continue;
            if (!int.TryParse(parts[0], out var a)) continue;
            if (!int.TryParse(parts[1], out var b)) continue;
            if (!int.TryParse(parts[2], out var c)) continue;
            var d = parts.Length > 3 && int.TryParse(parts[3], out var dd) ? dd : 0;
            var score = ((long)a << 48) | ((long)b << 32) | ((long)c << 16) | (uint)d;
            if (score > best) best = score;
        }
        return best;
    }

    public static bool IsBackupPath(string path)
    {
        var n = path.Replace('/', '\\');
        return n.Contains("\\_vanilla_backup", StringComparison.OrdinalIgnoreCase)
               || n.Contains("\\_backup", StringComparison.OrdinalIgnoreCase)
               || n.Contains("_yedek", StringComparison.OrdinalIgnoreCase)
               || n.Contains(".bak_", StringComparison.OrdinalIgnoreCase);
    }

    public string? PreferredPackFolder { get; set; }

    public FoundPackage? Eoe1571 => BestInPack(PackageKind.Europe1700_1571, PreferredPackFolder);
    public FoundPackage? Harmony => BestInPack(PackageKind.Harmony, PreferredPackFolder);
    public FoundPackage? Coop018 => BestInPack(PackageKind.Coop018, PreferredPackFolder);
    public FoundPackage? Kit018 => BestInPack(PackageKind.DedicatedKit018, PreferredPackFolder);
}

public static class PackageScanner
{
    public static IEnumerable<string> DefaultSearchRoots(string? extraFolder = null)
    {
        var list = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p) || !Directory.Exists(p)) return;
            p = Path.GetFullPath(p);
            if (!list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
        }

        Add(extraFolder);
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
        try
        {
            Add(AppContext.BaseDirectory);
            Add(Path.GetDirectoryName(Environment.ProcessPath));
        }
        catch { /* ignore */ }

        return list;
    }

    public static PackageScanResult Scan(string? packFolder = null, Action<string>? log = null)
    {
        var result = new PackageScanResult { PreferredPackFolder = packFolder };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in DefaultSearchRoots(packFolder))
        {
            log?.Invoke("Taranıyor: " + root);
            try
            {
                foreach (var file in Directory.EnumerateFiles(root))
                    ConsiderFile(file, result, seen);
                foreach (var dir in Directory.EnumerateDirectories(root))
                {
                    if (PackageScanResult.IsBackupPath(dir)) continue;
                    ConsiderDirectory(dir, result, seen);
                }

                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    if (PackageScanResult.IsBackupPath(sub)) continue;
                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(sub))
                            ConsiderFile(file, result, seen);
                        foreach (var dir in Directory.EnumerateDirectories(sub))
                        {
                            if (PackageScanResult.IsBackupPath(dir)) continue;
                            ConsiderDirectory(dir, result, seen);
                        }
                    }
                    catch { /* ignore */ }
                }
            }
            catch (Exception ex)
            {
                log?.Invoke("Tarama atlandi (" + root + "): " + ex.Message);
            }
        }

        return result;
    }

    private static void ConsiderFile(string path, PackageScanResult result, HashSet<string> seen)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".zip" or ".7z" or ".rar")) return;
        if (!seen.Add(path)) return;

        var name = Path.GetFileName(path);
        var kind = ClassifyName(name);
        if (kind == PackageKind.Unknown) return;

        long size = 0;
        try { size = new FileInfo(path).Length; } catch { /* ignore */ }
        result.All.Add(new FoundPackage
        {
            Kind = kind,
            Path = path,
            IsDirectory = false,
            Label = name,
            SizeBytes = size
        });
    }

    private static void ConsiderDirectory(string path, PackageScanResult result, HashSet<string> seen)
    {
        if (!seen.Add(path)) return;
        var name = Path.GetFileName(path);

        if (PathFinder.IsKitDir(path))
        {
            var kitKind = name.Contains("0.1.8", StringComparison.OrdinalIgnoreCase)
                ? PackageKind.DedicatedKit018
                : name.Contains("0.1.9", StringComparison.OrdinalIgnoreCase)
                    ? PackageKind.DedicatedKitOther
                    : PackageKind.DedicatedKit018;
            result.All.Add(new FoundPackage
            {
                Kind = kitKind,
                Path = path,
                IsDirectory = true,
                Label = name,
                SizeBytes = 0
            });
            return;
        }

        var sm = Path.Combine(path, "SubModule.xml");
        if (!File.Exists(sm)) return;

        var kind = ClassifyName(name);
        if (kind == PackageKind.Unknown)
        {
            try
            {
                var text = File.ReadAllText(sm);
                // Id attribute'una bak — bagimlilik satirlarindaki isimleri yakalama
                if (HasModuleId(text, "Europe1700")
                    || text.Contains("Empires of Europe", StringComparison.OrdinalIgnoreCase))
                {
                    kind = text.Contains("1.5.7.1") || name.Contains("1.5.7.1", StringComparison.OrdinalIgnoreCase)
                        ? PackageKind.Europe1700_1571
                        : PackageKind.Europe1700_Other;
                }
                else if (HasModuleId(text, "Coop"))
                    kind = text.Contains("0.1.8") || text.Contains("v0.1.8") ? PackageKind.Coop018 : PackageKind.CoopOther;
                else if (HasModuleId(text, "Bannerlord.Harmony"))
                    kind = PackageKind.Harmony;
                else if (HasModuleId(text, "DedicatedServer.EoE1700TR") || HasModuleId(text, "EoE1700TR"))
                    kind = PackageKind.TrYama;
                else if (HasModuleId(text, "DedicatedServer.1700SoundOverhaul")
                         || HasModuleId(text, "1700SoundOverhaul"))
                    kind = PackageKind.SoundOverhaul;
                else if (HasModuleId(text, "DedicatedServer.EOE1700CoopClient"))
                    kind = PackageKind.OurClient;
            }
            catch { /* ignore */ }
        }

        if (kind == PackageKind.Unknown) return;
        result.All.Add(new FoundPackage
        {
            Kind = kind,
            Path = path,
            IsDirectory = true,
            Label = name,
            SizeBytes = 0
        });
    }

    public static PackageKind ClassifyName(string name)
    {
        var n = name;

        if (ContainsAny(n, "EOE1700_Coop_client", "EOE1700_Client_v")) return PackageKind.OurClient;
        if (ContainsAny(n, "EOE1700_Coop_server", "EOE1700Compat")) return PackageKind.OurServer;

        if (ContainsAny(n, "BannerlordCoop-DedicatedServer", "BannerlordCoopDedicatedServer"))
        {
            if (n.Contains("0.1.8", StringComparison.OrdinalIgnoreCase)) return PackageKind.DedicatedKit018;
            return PackageKind.DedicatedKitOther;
        }

        if ((ContainsAny(n, "BannerlordCoop-v0.1.8", "BannerlordCoop-0.1.8")
             || (ContainsAny(n, "BannerlordCoop") && n.Contains("0.1.8", StringComparison.OrdinalIgnoreCase)))
            && !n.Contains("Dedicated", StringComparison.OrdinalIgnoreCase))
            return PackageKind.Coop018;

        if (ContainsAny(n, "BannerlordCoop") && !n.Contains("Dedicated", StringComparison.OrdinalIgnoreCase))
            return PackageKind.CoopOther;

        if (ContainsAny(n, "Harmony") && ContainsAny(n, "2.4.2", "2006", "Bannerlord.Harmony", "1.5.7"))
            return PackageKind.Harmony;
        if (string.Equals(n, "Bannerlord.Harmony", StringComparison.OrdinalIgnoreCase))
            return PackageKind.Harmony;
        if (ContainsAny(n, "Harmony") && !ContainsAny(n, "0Harmony", "Coop"))
            return PackageKind.Harmony;

        if (ContainsAny(n, "EOE1700TR", "EoE1700TR", "EOE1700_TR", "TR Yama", "TR_coop"))
            return PackageKind.TrYama;

        if (ContainsAny(n, "Sound Overhaul", "1700SoundOverhaul", "1700 Sound", "Sound_coop"))
            return PackageKind.SoundOverhaul;

        if (ContainsAny(n, "EoE 1700", "EoE1700", "Europe1700", "Empires of Europe")
            && !ContainsAny(n, "TR", "Sound", "Coop", "Compat", "Kurulum", "1100"))
        {
            if (n.Contains("1.5.7.1", StringComparison.OrdinalIgnoreCase))
                return PackageKind.Europe1700_1571;
            return PackageKind.Europe1700_Other;
        }

        if (string.Equals(n, "Europe1700", StringComparison.OrdinalIgnoreCase))
            return PackageKind.Europe1700_Other;

        if (string.Equals(n, "Coop", StringComparison.OrdinalIgnoreCase))
            return PackageKind.Coop018;

        return PackageKind.Unknown;
    }

    private static bool ContainsAny(string hay, params string[] needles) =>
        needles.Any(n => hay.Contains(n, StringComparison.OrdinalIgnoreCase));

    private static bool HasModuleId(string subModuleXml, string id) =>
        subModuleXml.Contains($"Id value=\"{id}\"", StringComparison.OrdinalIgnoreCase)
        || subModuleXml.Contains($"Id value='{id}'", StringComparison.OrdinalIgnoreCase);
}
