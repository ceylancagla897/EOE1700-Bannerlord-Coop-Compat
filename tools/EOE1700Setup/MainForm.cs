namespace EOE1700Setup;

public sealed class MainForm : Form
{
    private readonly TextBox _game = new() { Width = 500 };
    private readonly TextBox _pack = new() { Width = 500 };
    private readonly ListBox _reqs = new() { Width = 720, Height = 170 };
    private readonly CheckBox _doFriend = new()
    {
        Text = "Arkadas / client kurulumu (Harmony + EoE 1.5.7.1 + Co-op 0.1.8 + bizim client)",
        Checked = true, AutoSize = true
    };
    private readonly CheckBox _doServer = new()
    {
        Text = "Sunucu paketi kur (dedicated kit 0.1.8 + compat v0.6.0)",
        Checked = false, AutoSize = true
    };
    private readonly CheckBox _doTr = new()
    {
        Text = "TR yama kur (bizim coop-uyumlu)",
        Checked = false, AutoSize = true
    };
    private readonly CheckBox _doSound = new()
    {
        Text = "Ses yamasi kur (bizim coop-uyumlu Sound Overhaul)",
        Checked = false, AutoSize = true
    };
    private readonly CheckBox _refreshEoe = new()
    {
        Text = "Sunucuda Europe1700'u oyundan yeniden kopyala",
        Checked = false, AutoSize = true
    };
    private readonly GreenBar _bar = new() { Width = 720, Height = 24 };
    private readonly Label _status = new()
    {
        AutoSize = false, Width = 720, Height = 40,
        Font = new Font("Segoe UI", 9f, FontStyle.Bold)
    };
    private readonly TextBox _log = new()
    {
        Multiline = true, ScrollBars = ScrollBars.Vertical, ReadOnly = true,
        Width = 720, Height = 160, Font = new Font("Consolas", 9f)
    };
    private readonly Button _scan = new() { Text = "Gereklilikleri tara", Width = 160 };
    private readonly Button _install = new() { Text = "Kurulumu baslat", Width = 160 };

    private DetectedPaths _paths = new();
    private PackageScanResult _packs = new();
    private ProgressHub? _progress;
    private System.Windows.Forms.Timer? _uiTimer;
    private string _lastLoggedStatus = "";

    public MainForm()
    {
        Text = "EOE1700 Co-op Kurulum 1.3.8 (v1.13.60, RTS kamera, pack3 mesh, HavanMesh yok)";
        Width = 780;
        Height = 780;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;

        var y = 10;
        Controls.Add(LabelAt("Bannerlord 1.5.7 oyun klasoru:", 12, y)); y += 20;
        _game.Left = 12; _game.Top = y;
        var browseGame = new Button { Text = "...", Left = 520, Top = y, Width = 36 };
        var autoGame = new Button { Text = "Otomatik", Left = 560, Top = y, Width = 80 };
        Controls.Add(_game); Controls.Add(browseGame); Controls.Add(autoGame);
        y += 30;

        Controls.Add(LabelAt("Paket klasoru (bos = Indirilenler + Desktop + EXE yani):", 12, y)); y += 20;
        _pack.Left = 12; _pack.Top = y;
        var browsePack = new Button { Text = "...", Left = 520, Top = y, Width = 36 };
        Controls.Add(_pack); Controls.Add(browsePack);
        y += 32;

        _reqs.Left = 12; _reqs.Top = y; Controls.Add(_reqs); y += 180;

        _doFriend.Left = 12; _doFriend.Top = y; Controls.Add(_doFriend); y += 22;
        _doServer.Left = 12; _doServer.Top = y; Controls.Add(_doServer); y += 22;
        _refreshEoe.Left = 28; _refreshEoe.Top = y; Controls.Add(_refreshEoe); y += 22;
        _doTr.Left = 12; _doTr.Top = y; Controls.Add(_doTr); y += 22;
        _doSound.Left = 12; _doSound.Top = y; Controls.Add(_doSound); y += 28;

        _scan.Left = 12; _scan.Top = y;
        _install.Left = 190; _install.Top = y;
        Controls.Add(_scan); Controls.Add(_install);
        y += 34;

        Controls.Add(LabelAt("Ilerleme:", 12, y)); y += 18;
        _bar.Left = 12; _bar.Top = y; Controls.Add(_bar); y += 28;
        _status.Left = 12; _status.Top = y;
        _status.Text = "Hazir. Kurulum baslamadi.";
        _status.ForeColor = Color.DimGray;
        Controls.Add(_status); y += 44;

        _log.Left = 12; _log.Top = y; Controls.Add(_log);

        browseGame.Click += (_, _) => BrowseFolder(_game);
        browsePack.Click += (_, _) => BrowseFolder(_pack);
        autoGame.Click += (_, _) =>
        {
            var g = PathFinder.FindGameDir();
            if (g != null) _game.Text = g; else Log("Oyun bulunamadi");
        };
        _scan.Click += (_, _) => DoScan();
        _install.Click += async (_, _) => await DoInstallAsync();

        Shown += (_, _) =>
        {
            _paths = PathFinder.Scan();
            if (_paths.GameDir != null) _game.Text = _paths.GameDir;
            // Once Desktop\eoe1700 (arkadas paket klasoru), yoksa Downloads
            var deskPack = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "eoe1700");
            var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            _pack.Text = Directory.Exists(deskPack) ? deskPack : dl;
            DoScan();
        };
    }

    private static Label LabelAt(string t, int x, int y) => new() { Text = t, Left = x, Top = y, AutoSize = true };

    private void BrowseFolder(TextBox box)
    {
        using var d = new FolderBrowserDialog();
        if (!string.IsNullOrWhiteSpace(box.Text) && Directory.Exists(box.Text))
            d.SelectedPath = box.Text;
        if (d.ShowDialog(this) == DialogResult.OK)
            box.Text = d.SelectedPath;
    }

    private void ApplyUi()
    {
        _paths = PathFinder.Scan();
        if (!string.IsNullOrWhiteSpace(_game.Text) && PathFinder.IsGameDir(_game.Text.Trim()))
            _paths.GameDir = _game.Text.Trim();

        var packFolder = string.IsNullOrWhiteSpace(_pack.Text) ? null : _pack.Text.Trim();
        _packs = PackageScanner.Scan(packFolder, msg => Log(msg));

        if (_packs.Kit018 is not null && PathFinder.IsKitDir(_packs.Kit018.Path))
            _paths.KitDir = _packs.Kit018.Path;
    }

    private void DoScan()
    {
        ApplyUi();
        _reqs.Items.Clear();
        var report = Installer.Check(_paths, _packs);
        foreach (var (name, ok, detail) in report.Items)
            _reqs.Items.Add($"{(ok ? "[OK]" : "[EKSIK]")} {name} — {detail}");

        _reqs.Items.Add(report.FriendReady
            ? "[OK] Arkadas kurulumu icin hazir"
            : "[EKSIK] Arkadas kurulumu icin eksik var");
        _reqs.Items.Add(report.ServerReady
            ? "[OK] Sunucu kurulumu icin hazir"
            : "[EKSIK] Sunucu icin kit + arkadas gereksinimleri lazim");

        Log("Tarama bitti.");
    }

    private void RefreshProgressUi()
    {
        if (_progress is null) return;
        _bar.Value = _progress.Fraction;
        var eta = _progress.Eta;
        var etaText = eta is null
            ? (_progress.IsRunning ? "hesaplaniyor..." : "-")
            : FormatEta(eta.Value);

        if (_progress.Failed)
        {
            _status.ForeColor = Color.DarkRed;
            _status.Text = "BASARISIZ — " + (_progress.Error ?? _progress.Status);
        }
        else if (!_progress.IsRunning && _progress.Fraction >= 0.999)
        {
            _status.ForeColor = Color.DarkGreen;
            _status.Text = "BASARILI — Kurulum tamamlandi.";
        }
        else if (_progress.IsRunning)
        {
            _status.ForeColor = Color.DarkBlue;
            _status.Text = $"Devam ediyor — {_progress.Status}\r\nTahmini kalan: {etaText}  |  %{_progress.Fraction * 100:0}";
        }
        else
        {
            _status.ForeColor = Color.DimGray;
            _status.Text = _progress.Status;
        }

        // Log'a da yaz ki "hicbir sey olmuyor" hissi olmasin
        if (_progress.IsRunning && _progress.Status != _lastLoggedStatus)
        {
            _lastLoggedStatus = _progress.Status;
            _log.AppendText($"[{DateTime.Now:HH:mm:ss}] %{_progress.Fraction * 100:0} {_progress.Status}\r\n");
        }
    }

    private static string FormatEta(TimeSpan t)
    {
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} sa {t.Minutes} dk";
        if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes} dk {t.Seconds} sn";
        return $"{Math.Max(1, (int)t.TotalSeconds)} sn";
    }

    private async Task DoInstallAsync()
    {
        ApplyUi();
        if (!_doFriend.Checked && !_doServer.Checked && !_doTr.Checked && !_doSound.Checked)
        {
            MessageBox.Show(this, "En az bir secenek isaretle.", "EOE1700", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var report = Installer.Check(_paths, _packs);
        if (_doFriend.Checked && !report.FriendReady)
        {
            MessageBox.Show(this,
                "Arkadas kurulumu icin Bannerlord + Harmony + EoE 1.5.7.1 + Co-op 0.1.8 gerekli.\nTaramaya bak.",
                "Eksik paket", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_doServer.Checked && !report.ServerReady)
        {
            MessageBox.Show(this,
                "Sunucu icin dedicated kit 0.1.8 + (arkadas paketleri veya oyunda EoE/Harmony/Coop) lazim.",
                "Eksik paket", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if ((_doTr.Checked || _doSound.Checked || _doServer.Checked) && _paths.GameDir is null)
        {
            MessageBox.Show(this, "Bannerlord oyun klasoru gerekli.", "Eksik", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _install.Enabled = false;
        _scan.Enabled = false;
        _progress = new ProgressHub();
        _progress.Changed += () => { /* timer refreshes */ };
        _progress.Start("Kurulum basliyor...");
        _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _uiTimer.Tick += (_, _) => RefreshProgressUi();
        _uiTimer.Start();
        RefreshProgressUi();

        try
        {
            var progress = _progress;
            var doFriend = _doFriend.Checked;
            var doServer = _doServer.Checked;
            var doTr = _doTr.Checked;
            var doSound = _doSound.Checked;
            var refresh = _refreshEoe.Checked;
            var paths = _paths;
            var packs = _packs;

            await Task.Run(() =>
            {
                if (doFriend)
                {
                    Log("--- ARKADAS ---");
                    // Friend alone: 0-100. Friend+server: 0-70 then server 70-100
                    if (doServer)
                    {
                        // remap via nested phases inside InstallFriendStack uses 0-1; scale by wrapping hub?
                        // Simpler: friend uses full hub then server BeginPhase on same hub overwriting — 
                        // Use friend 0-0.7 by scaling inside a wrapper ProgressHub is hard.
                        // Instead: InstallFriendStack as-is (0-1), then for server reset phases 0-1 again.
                        // UI will show server as new progress — OK for clarity.
                    }
                    Installer.InstallFriendStack(paths, packs, Log, doTr, doSound, progress);
                }
                else
                {
                    if (doTr)
                    {
                        progress.BeginPhase(0, doSound ? 0.5 : 1, "TR yama...");
                        Installer.InstallEmbeddedModuleZip("EOE1700_TR_coop.zip", paths.Modules, Installer.TrModuleId, Log, progress);
                    }
                    if (doSound)
                    {
                        progress.BeginPhase(doTr ? 0.5 : 0, 1, "Ses yamasi...");
                        Installer.InstallEmbeddedModuleZip("EOE1700_Sound_coop.zip", paths.Modules, Installer.SoundModuleId, Log, progress);
                    }
                }

                if (doServer)
                {
                    Log("--- SUNUCU ---");
                    paths.Europe1700GameDir = Path.Combine(paths.Modules, "Europe1700");
                    paths.HarmonyGameDir = Path.Combine(paths.Modules, "Bannerlord.Harmony");
                    progress.Start("Sunucu kurulumu basliyor...");
                    Installer.InstallServer(paths, packs, Log, refresh, progress: progress);
                }
            });

            progress.Complete("BASARILI — Kurulum tamamlandi.");
            RefreshProgressUi();
            Log("BITTI — BASARILI.");
            MessageBox.Show(this,
                "Kurulum BASARILI tamamlandi.",
                "EOE1700 — Basarili",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            DoScan();
        }
        catch (Exception ex)
        {
            _progress?.Fail(ex.Message);
            RefreshProgressUi();
            Log("HATA / BASARISIZ: " + ex);
            MessageBox.Show(this,
                "Kurulum BASARISIZ.\r\n\r\n" + ex.Message,
                "EOE1700 — Hata",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            _uiTimer?.Stop();
            _uiTimer?.Dispose();
            _uiTimer = null;
            _install.Enabled = true;
            _scan.Enabled = true;
            RefreshProgressUi();
        }
    }

    private void Log(string msg)
    {
        if (InvokeRequired) { BeginInvoke(() => Log(msg)); return; }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
    }
}
