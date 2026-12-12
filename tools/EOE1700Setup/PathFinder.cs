using Microsoft.Win32;

namespace EOE1700Setup;

public sealed class DetectedPaths
{
    public string? GameDir { get; set; }
    public string? KitDir { get; set; }
    public string? CoopClientDir { get; set; }
    public string? HarmonyGameDir { get; set; }
    public string? Europe1700GameDir { get; set; }
    public string? DataDir { get; set; }

    public string Modules => GameDir is null ? "" : Path.Combine(GameDir, "Modules");
    public string KitModules => KitDir is null ? "" : Path.Combine(KitDir, "engine", "Modules");
}

public static class PathFinder
{
    public static DetectedPaths Scan()
    {
        var d = new DetectedPaths
        {
            GameDir = FindGameDir(),
            KitDir = FindKitDir(),
            DataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Mount and Blade II Bannerlord", "CoopData", "DedicatedServer")
        };

        if (d.GameDir is not null)
        {
            d.CoopClientDir = Path.Combine(d.Modules, "Coop");
            d.HarmonyGameDir = Path.Combine(d.Modules, "Bannerlord.Harmony");
            d.Europe1700GameDir = Path.Combine(d.Modules, "Europe1700");
            if (!Directory.Exists(d.CoopClientDir)) d.CoopClientDir = null;
            if (!Directory.Exists(d.HarmonyGameDir)) d.HarmonyGameDir = null;
            if (!Directory.Exists(d.Europe1700GameDir)) d.Europe1700GameDir = null;
        }

        return d;
    }

    public static string? FindGameDir()
    {
        foreach (var p in CandidateGameDirs())
        {
            if (IsGameDir(p)) return p;
        }
        return null;
    }

    public static string? FindKitDir()
    {
        foreach (var p in CandidateKitDirs())
        {
            if (IsKitDir(p)) return p;
        }
        return null;
    }

    public static IEnumerable<string> CandidateGameDirs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        void Push(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            p = Path.GetFullPath(p.TrimEnd('\\', '/'));
            if (seen.Add(p)) list.Add(p);
        }

        // Steam registry
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steam = k?.GetValue("SteamPath") as string;
            if (!string.IsNullOrEmpty(steam))
            {
                Push(Path.Combine(steam.Replace('/', '\\'), "steamapps", "common", "Mount & Blade II Bannerlord"));
                foreach (var lib in ReadSteamLibraries(steam.Replace('/', '\\')))
                    Push(Path.Combine(lib, "steamapps", "common", "Mount & Blade II Bannerlord"));
            }
        }
        catch { /* ignore */ }

        Push(@"C:\Program Files (x86)\Steam\steamapps\common\Mount & Blade II Bannerlord");
        Push(@"C:\Program Files\Steam\steamapps\common\Mount & Blade II Bannerlord");
        Push(@"D:\SteamLibrary\steamapps\common\Mount & Blade II Bannerlord");
        Push(@"E:\SteamLibrary\steamapps\common\Mount & Blade II Bannerlord");

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads))
        {
            foreach (var dir in Directory.EnumerateDirectories(downloads, "*Bannerlord*", SearchOption.TopDirectoryOnly))
                Push(dir);
        }

        return list;
    }

    public static IEnumerable<string> CandidateKitDirs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        void Push(string? p)
        {
            if (string.IsNullOrWhiteSpace(p) || !Directory.Exists(p)) return;
            p = Path.GetFullPath(p);
            if (seen.Add(p)) list.Add(p);
        }

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop"),
            @"C:\Games",
            @"D:\Games",
        };

        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(root, "BannerlordCoop-DedicatedServer*", SearchOption.TopDirectoryOnly))
                    Push(dir);
            }
            catch { /* ignore */ }
        }

        // Also one level under Downloads extractions
        var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(dl))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(dl, "BannerlordCoop-DedicatedServer*", SearchOption.AllDirectories)
                             .Take(20))
                    Push(dir);
            }
            catch { /* ignore */ }
        }

        return list;
    }

    public static bool IsGameDir(string path) =>
        Directory.Exists(path)
        && File.Exists(Path.Combine(path, "bin", "Win64_Shipping_Client", "Bannerlord.exe"));

    public static bool IsKitDir(string path) =>
        Directory.Exists(path)
        && Directory.Exists(Path.Combine(path, "engine", "Modules", "Coop"))
        && (File.Exists(Path.Combine(path, "BannerlordCoopServer.exe"))
            || File.Exists(Path.Combine(path, "BannerlordCoopServerManager.exe"))
            || Directory.Exists(Path.Combine(path, "engine", "bin", "Win64_Shipping_Server")));

    private static IEnumerable<string> ReadSteamLibraries(string steamPath)
    {
        var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;
        foreach (var line in File.ReadLines(vdf))
        {
            var t = line.Trim();
            // "path"		"D:\\SteamLibrary"
            if (!t.Contains("\"path\"", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = t.Split('"');
            if (parts.Length < 4) continue;
            var p = parts[^2].Replace(@"\\", @"\");
            if (Directory.Exists(p)) yield return p;
        }
    }
}
