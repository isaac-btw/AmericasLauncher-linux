// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// PengVIn on Launch Game (Linux only). Install opens a terminal for the first install and runs "pengvin update"
/// after that; Launch Game runs "pengvin run" with the Game Folder; the gear opens PengVIn's own window.
/// </summary>
public partial class MainWindow
{
    private void PengVInLog(string message) => _runnerLogs.Get(RunnerIds.PengVIn).Write(message);

    private bool _pengBusy;
    private bool _pengRunning;
    private bool _pengInstallRunning;             // installer at work: the primary button turns into Stop installation
    private CancellationTokenSource? _pengCts;
    private CancellationTokenSource? _pengInstallCts;
    private int _pengInstallPid;                  // the terminal flow's installer, so Stop can end it too
    private string _pengStatus = "";

    private const string PengVInAbout = "Native Linux runner. For AMD Radeon RX 6000, 7000 and 9000 cards, NVIDIA GTX 16 and RTX 20 to 50, and Intel Arc (experimental).";

    private PageRunnerActions PengVInActions() => new(
        IsInstalled: () => PengVInService.IsInstalled,
        IsBusy: () => _pengBusy,
        IsRunning: () => _pengRunning || _pengInstallRunning,
        GetExecutablePath: () => PengVInService.Exe,
        GetVersionTag: PengVInService.InstalledCommit,
        CheckInstalledVersionAsync: _ => PengVInService.CheckAsync(PengVInLog),
        ShowStatus: _ => RunnerColorLegendText.Text = _pengStatus.Length > 0 ? _pengStatus : Localizer.T(PengVInAbout),
        Install: PengVInInstallOrMenuAsync,
        CheckForUpdatesAsync: CheckPengVInAsync,
        Play: PengVInPlay_Click,
        OpenSettings: _ => OpenPengVInSettings(),
        Stop: PengVInStop_Click,
        StopLabel: () => _pengInstallRunning ? "■  Stop installation" : null,
        ReleasesUrl: PengVInService.Page)
    {
        PlayLabel = "▶  Launch Game",
        InstallToolTip = "Opens a menu: install with PengVIn's own installer, the Nightly preview channel, or a source build in a terminal.",
        Remove = UninstallPengVIn,
    };

    private void UninstallPengVIn()
    {
        if (_pengBusy || _pengRunning || !PengVInService.IsInstalled) return;
        if (LocBox.Show(
                $"Uninstall PengVIn?\n\nThis removes the program, its source and build files and its menu entries from {PengVInService.DataDir}.\n\nYour saves, mods and settings are kept. Radicle, Rust and the other tools it uses stay.",
                BuiltInRunners.PengVIn.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            PengVInService.Uninstall();
            _pengStatus = "Uninstalled. Your saves, mods and settings were kept.";
            if (_runnerRegistry.FindProfile(RunnerIds.PengVIn) is { } profile) SetPageUpdate(profile, false);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _pengStatus = "Could not uninstall PengVIn: " + ex.Message;
        }
        PengVInLog(_pengStatus);
        SyncPageRunnerStates();
        RefreshLocationBars();
        UpdatePageRunnerUi();
    }

    /// <summary>PengVIn calls its Intel Arc support experimental (tested on an Arc B570 only), so an Arc player is told each time.</summary>
    private static bool HasIntelArc => HardwareDetect.Current.Gpu.ArchLabel.StartsWith("Intel Arc", StringComparison.Ordinal);

    private bool AcceptPengVInRisk() => !HasIntelArc || LocBox.Show(
        "PengVIn's Intel Arc support is experimental and only tested on an Arc B570; it may fail or misrender.\n\nContinue?",
        BuiltInRunners.PengVIn.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    /// <summary>
    /// The recommended path is PengVIn's own installer script over its own downloader, in the card's log:
    /// no extra window. When installed, the menu also switches the channel or the way the files arrive.
    /// </summary>
    private void PengVInInstallOrMenuAsync()
    {
        if (_pengBusy || _pengRunning) return;
        var installed = PengVInService.IsInstalled;
        var nightly = installed && PengVInService.Unstable;   // PengVIn's own channel file says what is installed
        // The first entry always updates on the channel you are on; the other one switches.
        PengVInMenuCli.Content = installed ? (nightly ? "Update to the latest Nightly" : "Update to the latest version") : "Install the latest version";
        PengVInMenuNightly.Content = installed ? (nightly ? "Switch to the stable channel" : "Switch to Nightly (preview channel)") : "Install Nightly (preview channel)";
        PengVInMenuSource.IsVisible = !installed;   // the terminal is for first installs; updates run in the card
        PengVInInstallMenu.IsOpen = true;
    }

    private async void PengVInMenuCli_Click(object sender, RoutedEventArgs e)
    {
        PengVInInstallMenu.IsOpen = false;
        await PengVInCliAsync(installed: PengVInService.IsInstalled, unstable: PengVInService.IsInstalled && PengVInService.Unstable);
    }

    private async void PengVInMenuNightly_Click(object sender, RoutedEventArgs e)
    {
        PengVInInstallMenu.IsOpen = false;
        await PengVInCliAsync(installed: PengVInService.IsInstalled, unstable: !(PengVInService.IsInstalled && PengVInService.Unstable));
    }

    private async void PengVInInstallSource_Click(object sender, RoutedEventArgs e)
    {
        PengVInInstallMenu.IsOpen = false;
        await PengVInInstallAsync();
    }

    /// <summary>
    /// Everything in this window's log: PengVIn's own install.sh brings the release from its git host over plain
    /// HTTPS and builds it. Nothing is opened; after the setup's own report the card says which stage the build is in.
    /// </summary>
    private async Task PengVInCliAsync(bool installed, bool unstable)
    {
        if (_pengBusy || _pengRunning || !AcceptPengVInRisk()) return;
        _pengBusy = true;
        _pengInstallRunning = true;
        var cts = _pengInstallCts = new CancellationTokenSource();
        UpdatePageRunnerUi();
        bool toTerminal = false;
        try
        {
            _pengStatus = "Fetching PengVIn's installer...";
            PengVInLog(_pengStatus);
            UpdatePageRunnerUi();
            var script = await PengVInService.DownloadInstallerScriptAsync(PengVInLog, cts.Token);
            if (script == null)
            {
                if (cts.IsCancellationRequested) _pengStatus = "Installation stopped.";
                else
                {
                    // The node is not there: the source install in a terminal fetches its own copy.
                    // The finally below writes it to the log once.
                    _pengStatus = "PengVIn's installer could not be fetched. Installing from source in a terminal instead.";
                    toTerminal = true;
                }
            }
            else
            {
                _pengStatus = unstable ? "PengVIn: setting up Nightly..." : "PengVIn: setting up...";
                PengVInLog(_pengStatus);
                if (HasIntelArc) PengVInLog("[!!] PengVIn: Intel Arc support is experimental; upstream has only tested an Arc B570.");
                else if (unstable && Proton.HasNvidia) PengVInLog("PengVIn: NVIDIA runs on the stable channel too; Nightly is only where new changes land first.");
                UpdatePageRunnerUi();

                var args = new List<string> { script };
                args.Add(installed ? "--update" : "install");
                if (unstable) args.Add("--unstable");
                // Nightly comes from the mirror: the node publishes no unstable branch over plain HTTPS.
                var host = unstable ? await PengVInService.NightlyMirrorAsync(PengVInLog, cts.Token) ?? PengVInService.HostUrl : PengVInService.HostUrl;
                args.Add($"--host={host}");   // plain HTTPS
                var code = await ProcessRunner.RunInteractiveAsync("bash", "", Path.GetDirectoryName(script),
                    PengVInInstallLine, _ => { }, cts.Token, closeInput: true, argumentList: args);
                if (code == 0)
                {
                    PengVInService.RemoveApplicationShortcuts(PengVInLog);   // the player decides about the menu entry
                    _pengStatus = $"{(installed ? "Updated" : "Installed")} ({PengVInService.InstalledCommit()}).";
                }
                else _pengStatus = PengVInService.UpdateProblem(code);
            }
        }
        catch (OperationCanceledException)
        {
            _pengStatus = "Installation stopped. What was fetched stays; another try continues where it stopped.";
        }
        catch (Exception ex)
        {
            _pengStatus = "Installation failed: " + ex.Message;
        }
        finally
        {
            _pengBusy = false;
            _pengInstallRunning = false;
            _pengInstallCts = null; cts.Dispose();
            PengVInLog(_pengStatus);
            SyncPageRunnerStates();
            RefreshLocationBars();
            UpdatePageRunnerUi();
        }
        // A stopped install must not slide into the terminal fallback on its way out.
        if (toTerminal && !cts.IsCancellationRequested) await PengVInInstallAsync();
    }

    // install.sh marks each stage of its work with '==>'. The log is elsewhere on the page, so the card's status line follows along.
    private void PengVInInstallLine(string line)
    {
        PengVInLog(line);
        if (!line.StartsWith("==> ", StringComparison.Ordinal)) return;
        _pengStatus = line[4..];
        Dispatcher.UIThread.Post(UpdatePageRunnerUi);
    }

    private async Task PengVInInstallAsync()
    {
        if (_pengBusy || _pengRunning || !AcceptPengVInRisk()) return;
        _pengBusy = true;
        _pengStatus = "Installing PengVIn in a terminal window...";
        PengVInLog(_pengStatus);
        UpdatePageRunnerUi();
        try
        {
            await InstallPengVInInTerminalAsync();
        }
        catch (Exception ex)
        {
            _pengStatus = "Installation failed: " + ex.Message;
        }
        finally
        {
            _pengBusy = false;
            PengVInLog(_pengStatus);
            SyncPageRunnerStates();
            RefreshLocationBars();
            UpdatePageRunnerUi();
        }
    }

    private async Task InstallPengVInInTerminalAsync()
    {
        _pengInstallRunning = true;   // the primary button can end the terminal's installer too
        try
        {
            await InstallPengVInInTerminalBodyAsync();
        }
        finally
        {
            _pengInstallRunning = false;
            _pengInstallPid = 0;
        }
    }

    private async Task InstallPengVInInTerminalBodyAsync()
    {
        if (!PengVInService.StartInstall(out var script, out var statusFile, out var pidFile))
        {
            _pengStatus = $"No terminal program was found. Run this in a terminal: bash \"{script}\" \"{System.IO.Path.GetDirectoryName(script)}\"";
            return;
        }
        // Many terminals hand the command to an already running window and return at once, so the script itself
        // says when it is done (its status file), and whether it is still there (its process id).
        var started = DateTime.UtcNow;
        while (!System.IO.File.Exists(statusFile))
        {
            await Task.Delay(1500);
            if (System.IO.File.Exists(pidFile))
            {
                var pid = System.IO.File.ReadAllText(pidFile).Trim();
                if (int.TryParse(pid, out var number)) _pengInstallPid = number;
                if (pid.Length > 0 && !System.IO.Directory.Exists("/proc/" + pid)) break;
            }
            else if (DateTime.UtcNow - started > TimeSpan.FromSeconds(30))
            {
                _pengStatus = $"The terminal did not start. Run this in a terminal: bash \"{script}\" \"{System.IO.Path.GetDirectoryName(script)}\"";
                return;
            }
        }
        _pengStatus = PengVInService.IsInstalled
            ? $"Installed ({PengVInService.InstalledCommit()})."
            : "PengVIn was not installed. The terminal window says why.";
        if (PengVInService.IsInstalled) PengVInService.RemoveApplicationShortcuts(PengVInLog);   // the player decides about the menu entry
    }

    private async Task CheckPengVInAsync()
    {
        if (_pengBusy || _pengRunning) return;
        if (!PengVInService.IsInstalled)
        {
            _pengStatus = "Not installed. Click Install.";
            UpdatePageRunnerUi();
            return;
        }
        _pengBusy = true;
        _pengStatus = "Checking for updates...";
        UpdatePageRunnerUi();
        try
        {
            var status = await PengVInService.CheckAsync(PengVInLog);
            if (_runnerRegistry.FindProfile(RunnerIds.PengVIn) is { } profile)
                SetPageUpdate(profile, status == UpdateStatus.UpdateAvailable);
            _pengStatus = status switch
            {
                UpdateStatus.UpdateAvailable => "A newer PengVIn release is available. Press Update.",
                UpdateStatus.UpToDate => $"Up to date ({PengVInService.InstalledCommit()}).",
                _ => "Could not check for updates. The log says why."
            };
        }
        catch (Exception ex)
        {
            _pengStatus = "Could not check for updates: " + ex.Message;
        }
        finally
        {
            _pengBusy = false;
            PengVInLog(_pengStatus);
            UpdatePageRunnerUi();
        }
    }

    private void OpenPengVInSettings()
    {
        if (!PengVInService.IsInstalled)
        {
            _pengStatus = "Not installed. Click Install.";
            UpdatePageRunnerUi();
            return;
        }
        try { PengVInService.OpenSettings(); }
        catch (Exception ex) { PengVInLog("ERROR: Could not open PengVIn's window: " + ex.Message); }
    }

    private async void PengVInPlay_Click(object sender, RoutedEventArgs e)
    {
        if (!PengVInService.IsInstalled || _pengRunning || _pengBusy || BlockedByRunningGame()) return;
        var folder = !string.IsNullOrWhiteSpace(_config.GameFolder) ? _config.GameFolder
            : System.IO.Path.GetDirectoryName(_config.GameExe) ?? "";
        if (PengVInService.GameFolderProblem(folder) is { } problem)
        {
            LocBox.Show(problem, BuiltInRunners.PengVIn.Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!AcceptPengVInRisk() || !BeginSharedPlay(BuiltInRunners.PengVIn)) return;

        var cts = new CancellationTokenSource();
        _pengCts = cts;
        _pengRunning = true;
        _pengStatus = "Running...";
        UpdatePageRunnerUi();
        DiscordRpcService.SetBuild(BuiltInRunners.PengVIn.Title);
        PlayTimeStart(BuiltInRunners.PengVIn);
        HideRunProblem();
        PengVInLog($"> \"{PengVInService.Exe}\" run --game \"{folder}\"");
        IDisposable? awake = null;
        try
        {
            awake = await IdleInhibit.HoldAsync("A game is running", PengVInLog);
            var code = await PengVInService.RunAsync(folder, PengVInLog, cts.Token);
            PengVInLog($"PengVIn exited with code {code}.");
            if (PengVInService.RunProblemText(code) is { } why) PengVInLog("[!!] " + why);
        }
        catch (OperationCanceledException)
        {
            PengVInLog("Stopped.");
        }
        catch (Exception ex)
        {
            PengVInLog("ERROR: " + ex.Message);
        }
        finally
        {
            awake?.Dispose();
            _pengCts = null;
            cts.Dispose();
            _pengRunning = false;
            _pengStatus = "";
            UpdatePageRunnerUi();
            DiscordRpcService.ClearBuild();
            EndSharedPlay(RunnerIds.PengVIn);
            if (PlayTimeStop(RunnerIds.PengVIn) is { } played) PengVInLog(played);
        }
    }

    private void PengVInStop_Click(object sender, RoutedEventArgs e)
    {
        // The one Stop button serves both: it ends the installer, or the game, never both at once.
        if (_pengInstallRunning)
        {
            _pengInstallCts?.Cancel();
            if (_pengInstallPid > 0)
                try { System.Diagnostics.Process.GetProcessById(_pengInstallPid).Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            return;
        }
        PengVInStop();
    }

    private void PengVInStop() => _pengCts?.Cancel();
}
