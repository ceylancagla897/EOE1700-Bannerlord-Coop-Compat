namespace EOE1700Setup;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(a => a.Equals("--friend-install", StringComparison.OrdinalIgnoreCase)
                          || a.Equals("--full-install", StringComparison.OrdinalIgnoreCase)
                          || a.Equals("--server", StringComparison.OrdinalIgnoreCase)))
        {
            RunInstallCli(args);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }

    private static void RunInstallCli(string[] args)
    {
        string? GetOpt(string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            return null;
        }

        var full = args.Any(a => a.Equals("--full-install", StringComparison.OrdinalIgnoreCase));
        var doFriend = full || args.Any(a => a.Equals("--friend-install", StringComparison.OrdinalIgnoreCase));
        // full = tum tikler: friend + server + tr + sound + europe refresh
        var doServer = full || args.Any(a => a.Equals("--server", StringComparison.OrdinalIgnoreCase));
        var tr = full || args.Any(a => a.Equals("--tr", StringComparison.OrdinalIgnoreCase));
        var sound = full || args.Any(a => a.Equals("--sound", StringComparison.OrdinalIgnoreCase));
        var refreshEoe = full || args.Any(a => a.Equals("--refresh-eoe", StringComparison.OrdinalIgnoreCase));

        var game = GetOpt("--game")
                   ?? PathFinder.FindGameDir()
                   ?? throw new InvalidOperationException("--game gerekli");
        var pack = GetOpt("--pack")
                   ?? throw new InvalidOperationException("--pack gerekli");
        var logPath = GetOpt("--log")
                      ?? Path.Combine(pack, "install_test_log.txt");

        void Log(string m)
        {
            var line = $"[{DateTime.Now:HH:mm:ss}] {m}";
            Console.WriteLine(line);
            File.AppendAllText(logPath, line + Environment.NewLine);
        }

        if (File.Exists(logPath)) File.Delete(logPath);

        Log(full ? "CLI full-install basladi (tum tikler)" : "CLI friend-install basladi");
        Log($"flags friend={doFriend} server={doServer} tr={tr} sound={sound} refreshEoe={refreshEoe}");
        Log("game=" + game);
        Log("pack=" + pack);

        if (!PathFinder.IsGameDir(game))
            throw new InvalidOperationException("Gecersiz oyun klasoru: " + game);

        var paths = new DetectedPaths
        {
            GameDir = game,
            DataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Mount and Blade II Bannerlord", "CoopData", "DedicatedServer")
        };

        var packs = PackageScanner.Scan(pack, Log);
        foreach (var p in packs.All)
            Log($"paket: {p.Kind} | {(p.IsDirectory ? "dir" : "file")} | {p.Label}");

        var report = Installer.Check(paths, packs);
        foreach (var (name, ok, detail) in report.Items)
            Log($"{(ok ? "OK" : "EKSIK")} {name} — {detail}");

        if (doFriend && !report.FriendReady)
            throw new InvalidOperationException("FriendReady=false — eksik paket var");
        if (doServer && !report.ServerReady && !doFriend)
            throw new InvalidOperationException("ServerReady=false — once arkadas veya Modules lazim");

        var progress = new ProgressHub();
        progress.Start("CLI kurulum");

        var cts = new CancellationTokenSource();
        var ticker = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                Log($"ilerleme %{progress.Fraction * 100:0} | {progress.Status} | eta={progress.Eta}");
                try { await Task.Delay(5000, cts.Token); } catch { break; }
            }
        });

        try
        {
            if (doFriend)
            {
                Log("--- ARKADAS ---");
                Installer.InstallFriendStack(paths, packs, Log, tr, sound, progress);
            }
            else
            {
                if (tr)
                    Installer.InstallEmbeddedModuleZip("EOE1700_TR_coop.zip", paths.Modules, Installer.TrModuleId, Log, progress);
                if (sound)
                    Installer.InstallEmbeddedModuleZip("EOE1700_Sound_coop.zip", paths.Modules, Installer.SoundModuleId, Log, progress);
            }

            if (doServer)
            {
                Log("--- SUNUCU ---");
                paths.Europe1700GameDir = Path.Combine(paths.Modules, "Europe1700");
                paths.HarmonyGameDir = Path.Combine(paths.Modules, "Bannerlord.Harmony");
                // Friend bittikten sonra ServerReady artik dogru olmali
                progress.Start("Sunucu kurulumu basliyor...");
                Installer.InstallServer(paths, packs, Log, refreshEoe, progress: progress);
            }

            progress.Complete("BASARILI");
            Log("BITTI — BASARILI");
            Environment.ExitCode = 0;
        }
        catch (Exception ex)
        {
            progress.Fail(ex.Message);
            Log("BITTI — BASARISIZ: " + ex);
            Environment.ExitCode = 1;
        }
        finally
        {
            cts.Cancel();
            try { ticker.Wait(1000); } catch { /* ignore */ }
        }
    }
}
