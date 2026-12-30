// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Services;

namespace AmericasLauncher;

public partial class MainWindow
{
    /// <summary>
    /// VIctory - Bogdy's AMD package on Linux. PLAY.cmd runs PowerShell, which Proton does not have; the package's own
    /// linux/play.sh starts the game through umu-launcher. Saves, logs, shaders and the script's Proton prefix stay in
    /// the package's folder, where an update leaves them.
    /// </summary>
    private async Task BogdyLinuxLaunchAsync(bool seriesX, CancellationToken ct)
    {
        var root = BogdyPackage.Root;
        var play = Path.Combine(root, "linux", "play.sh");
        if (!File.Exists(play))
        {
            BogdyLog($"[!!] linux/play.sh is not in {root}. Click Install / Update to get a package that has it.");
            return;
        }
        var game = _config.GameFolder;
        if (string.IsNullOrWhiteSpace(game) || !File.Exists(Path.Combine(game, CnfLinux.TitleExe)))
        {
            BogdyLog($"[!!] {CnfLinux.TitleExe} was not found. Set the Game Folder in Settings.");
            return;
        }

        // umu-run, and a Proton for a computer that has none: play.sh looks for both.
        await Proton.EnsureAsync(BogdyLog, ct);
        var mode = BogdyPackage.PictureMode(!seriesX);
        BogdyPackage.SaveConsole(mode);
        var environment = new Dictionary<string, string?>
        {
            ["VICTORY_PICTURE_MODE"] = mode,
            ["VICTORY_LINUX_DATA"] = root,
            ["VICTORY_LINUX_CACHE"] = root,
            ["VICTORY_LINUX_LOGS"] = Path.Combine(root, "logs"),
        };
        if (Tools.Find("umu-run") == null && Proton.UmuRun is { } umu)
            environment["PATH"] = Path.GetDirectoryName(umu) + ":" + Environment.GetEnvironmentVariable("PATH");

        async Task<int> Bash(List<string> arguments, bool isGame) =>
            await ProcessRunner.RunInteractiveAsync("bash", "", root, BogdyLog, _ => { }, ct, environment,
                closeInput: true, argumentList: arguments, limitMemory: isGame);

        // Microsoft's D3DCompiler_47, which the package may not ship itself: its setup script downloads and checks it.
        var setup = Path.Combine(root, "linux", "setup.sh");
        if (File.Exists(setup) && !File.Exists(Path.Combine(root, "d3dcompiler_47.dll")))
        {
            var installed = await Bash([setup, "--install-compiler"], isGame: false);
            if (installed != 0) BogdyLog($"linux/setup.sh ended with code {installed}; it needs curl, cabextract and sha256sum.");
        }

        BogdyLog($"=== Running linux/play.sh ({mode}) ===");
        var code = await Bash([play, "--console", mode, game], isGame: true);
        BogdyLog($"linux/play.sh exited with code {code}.");
    }
}
