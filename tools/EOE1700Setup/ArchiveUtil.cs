using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace EOE1700Setup;

public static class ArchiveUtil
{
    public static void Extract(string archivePath, string destDir, Action<string>? log = null, Action<double, string>? onProgress = null)
    {
        Directory.CreateDirectory(destDir);
        var ext = Path.GetExtension(archivePath).ToLowerInvariant();
        log?.Invoke("Aciliyor: " + Path.GetFileName(archivePath) + " -> " + destDir);

        if (ext == ".zip")
        {
            ExtractZipWithProgress(archivePath, destDir, onProgress);
            return;
        }

        // .7z/.rar: SharpCompress binlerce dosyada cok yavas. WinRAR/7-Zip varsa onu kullan.
        if (TryExtractExternal(archivePath, destDir, log, onProgress))
            return;

        // Dis arac yoksa VEYA exit kodu hatali ama klasor bos — SharpCompress (yavas)
        log?.Invoke("UYARI: Hizli acici yok/basarisiz — SharpCompress (uzun surebilir)");
        using var archive = ArchiveFactory.Open(archivePath);
        var entries = archive.Entries.Where(e => !e.IsDirectory).ToList();
        long total = entries.Sum(e => e.Size > 0 ? e.Size : 1);
        long done = 0;
        int i = 0;
        foreach (var entry in entries)
        {
            entry.WriteToDirectory(destDir, new ExtractionOptions
            {
                ExtractFullPath = true,
                Overwrite = true
            });
            done += entry.Size > 0 ? entry.Size : 1;
            i++;
            if (i == 1 || i % 20 == 0 || i == entries.Count)
            {
                var local = total > 0 ? (double)done / total : (double)i / Math.Max(entries.Count, 1);
                onProgress?.Invoke(local, $"Aciliyor ({i}/{entries.Count}): {Path.GetFileName(entry.Key)}");
            }
        }
    }

    private static bool TryExtractExternal(string archivePath, string destDir, Action<string>? log, Action<double, string>? onProgress)
    {
        var seven = FindTool(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip", "7z.exe"));
        if (seven != null)
        {
            log?.Invoke("Hizli acma: 7-Zip");
            onProgress?.Invoke(0.05, "7-Zip ile aciliyor...");
            // e = extract with paths, -y yes, -o dest
            var code = RunHidden(seven, $"x -y -bsp1 \"{archivePath}\" \"-o{destDir}\"", log);
            onProgress?.Invoke(1, "7-Zip bitti");
            // 7-Zip: 0=OK, 1=uyari (ornegin kilitli dosya)
            var okEnough = code <= 1 && (PathFinder.IsKitDir(destDir) || FindKitUnder(destDir) != null
                                         || Directory.EnumerateFileSystemEntries(destDir).Any());
            if (!okEnough)
                log?.Invoke("7-Zip yetersiz (exit=" + code + ")");
            return okEnough;
        }

        var winrar = FindTool(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR", "WinRAR.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WinRAR", "WinRAR.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR", "UnRAR.exe"));
        if (winrar != null)
        {
            log?.Invoke("Hizli acma: WinRAR");
            onProgress?.Invoke(0.05, "WinRAR ile aciliyor...");
            Directory.CreateDirectory(destDir);
            // x = extract with path, -y yes, -ibck background/no UI
            var args = winrar.EndsWith("UnRAR.exe", StringComparison.OrdinalIgnoreCase)
                ? $"x -y \"{archivePath}\" \"{destDir.TrimEnd('\\')}\\\""
                : $"x -y -ibck \"{archivePath}\" \"{destDir.TrimEnd('\\')}\\\"";
            var code = RunHidden(winrar, args, log);
            onProgress?.Invoke(1, "WinRAR bitti");
            // WinRAR: 0=OK, 1=uyari, 2=fatal, 3=CRC — cogu zaman klasor yine kullanilabilir
            var okEnough = code <= 3 && (PathFinder.IsKitDir(destDir) || FindKitUnder(destDir) != null
                                         || Directory.EnumerateFileSystemEntries(destDir).Any());
            if (!okEnough)
                log?.Invoke("WinRAR yetersiz (exit=" + code + ")");
            return okEnough;
        }

        return false;
    }

    private static string? FindTool(params string[] candidates)
    {
        foreach (var c in candidates)
            if (!string.IsNullOrWhiteSpace(c) && File.Exists(c)) return c;
        return null;
    }

    private static int RunHidden(string fileName, string args, Action<string>? log)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = System.Diagnostics.Process.Start(psi)
                      ?? throw new InvalidOperationException("Process baslatilamadi: " + fileName);
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) log?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) log?.Invoke(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        p.WaitForExit();
        log?.Invoke($"{Path.GetFileName(fileName)} exit={p.ExitCode}");
        return p.ExitCode;
    }

    private static void ExtractZipWithProgress(string archivePath, string destDir, Action<double, string>? onProgress)
    {
        using var fs = File.OpenRead(archivePath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var entries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
        long total = entries.Sum(e => e.Length > 0 ? e.Length : 1);
        long done = 0;
        var lastLog = DateTime.UtcNow;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var outPath = Path.Combine(destDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            entry.ExtractToFile(outPath, overwrite: true);
            done += entry.Length > 0 ? entry.Length : 1;
            var now = DateTime.UtcNow;
            if (i == 0 || i + 1 == entries.Count || i % 50 == 0 || (now - lastLog).TotalSeconds >= 2)
            {
                lastLog = now;
                var local = total > 0 ? (double)done / total : (double)(i + 1) / entries.Count;
                onProgress?.Invoke(local, $"Aciliyor ({i + 1}/{entries.Count}): {entry.Name}");
            }
        }
    }

    public static string? FindModuleRoot(string extractRoot, params string[] preferredFolderNames)
    {
        foreach (var name in preferredFolderNames)
        {
            var direct = Path.Combine(extractRoot, name);
            if (File.Exists(Path.Combine(direct, "SubModule.xml")))
                return direct;
        }

        foreach (var name in preferredFolderNames)
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(extractRoot, name, SearchOption.AllDirectories).Take(5))
                {
                    if (File.Exists(Path.Combine(dir, "SubModule.xml")))
                        return dir;
                }
            }
            catch { /* ignore */ }
        }

        try
        {
            foreach (var sm in Directory.EnumerateFiles(extractRoot, "SubModule.xml", SearchOption.AllDirectories).Take(20))
            {
                var dir = Path.GetDirectoryName(sm)!;
                var rel = Path.GetRelativePath(extractRoot, dir);
                if (rel.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar) <= 2)
                    return dir;
            }
        }
        catch { /* ignore */ }

        return null;
    }

    public static string EnsureExtractedModule(FoundPackage pack, string workRoot, Action<string> log, Action<double, string>? onProgress = null, params string[] preferredNames)
    {
        if (pack.IsDirectory)
        {
            if (File.Exists(Path.Combine(pack.Path, "SubModule.xml")))
                return pack.Path;
            var nested = FindModuleRoot(pack.Path, preferredNames);
            if (nested != null) return nested;
            throw new InvalidOperationException("Klasorde SubModule.xml yok: " + pack.Path);
        }

        var dest = Path.Combine(workRoot, Guid.NewGuid().ToString("N"));
        Extract(pack.Path, dest, log, onProgress);
        var root = FindModuleRoot(dest, preferredNames);
        if (root == null)
            throw new InvalidOperationException("Arsivde modul klasoru bulunamadi: " + pack.Label);
        return root;
    }

    public static string EnsureExtractedKit(FoundPackage pack, string workRoot, Action<string> log, ProgressHub? progress = null)
    {
        _ = workRoot;
        if (pack.IsDirectory)
        {
            if (PathFinder.IsKitDir(pack.Path)) return pack.Path;
            foreach (var dir in Directory.EnumerateDirectories(pack.Path, "BannerlordCoop-DedicatedServer*", SearchOption.AllDirectories).Take(5))
            {
                if (PathFinder.IsKitDir(dir)) return dir;
            }
            throw new InvalidOperationException("Klasor dedicated kit degil: " + pack.Path);
        }

        // .7z ile ayni klasorde (ornegin Desktop\eoe1700\BannerlordCoop-...) ac —
        // Coop Manager oradan acilsin. Ham .7z'yi tekrar elle ayiklama; kurulum zaten acar + yamar.
        var leaf = Path.GetFileNameWithoutExtension(pack.Path);
        if (string.IsNullOrWhiteSpace(leaf)) leaf = "BannerlordCoop-DedicatedServer-Win64-v0.1.8";
        var parent = Path.GetDirectoryName(pack.Path)
                     ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "eoe1700");
        var dest = Path.Combine(parent, leaf);

        if (PathFinder.IsKitDir(dest))
        {
            log("Kit zaten acik (paket klasoru): " + dest);
            return dest;
        }
        var nestedExisting = FindKitUnder(dest);
        if (nestedExisting != null)
        {
            log("Kit zaten acik (paket klasoru): " + nestedExisting);
            return nestedExisting;
        }

        log("Dedicated kit paket klasorune aciliyor: " + dest);
        if (Directory.Exists(dest))
        {
            try { Directory.Delete(dest, true); } catch { /* ignore */ }
        }
        Extract(pack.Path, dest, log, (f, s) => progress?.PhaseProgress(f, s));
        if (PathFinder.IsKitDir(dest)) return dest;
        var found = FindKitUnder(dest);
        if (found != null) return found;
        throw new InvalidOperationException("Dedicated kit klasoru taninamadi: " + pack.Path);
    }

    private static string? FindKitUnder(string root)
    {
        if (!Directory.Exists(root)) return null;
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.TopDirectoryOnly))
        {
            if (PathFinder.IsKitDir(dir)) return dir;
        }
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, "BannerlordCoop-DedicatedServer*", SearchOption.AllDirectories).Take(8))
            {
                if (PathFinder.IsKitDir(dir)) return dir;
            }
        }
        catch { /* ignore */ }
        return null;
    }
}
