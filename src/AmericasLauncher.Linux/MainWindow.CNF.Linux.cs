// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Linux: configuring and starting CNF packages. Kept out of the shared MainWindow.CNF.cs, which calls in here, so that
// bringing that file up to date with the Windows launcher cannot take these away again.
public partial class MainWindow
{
    /// <summary>
    /// Larpcity's Linux build is installed, so Play runs its linux/run.sh: the script is there, and the last package
    /// Install put there was not a Windows one.
    /// </summary>
    private bool CnfLinuxBuild => CnfActive == CnfRunner.Community && File.Exists(Path.Combine(CnfFolderPath, "linux", "run.sh"))
        && (CnfActiveTag is "" or "manual" || _config.CnfCommunityLinux != false);

    /// <summary>configure.cmd: names the game's folder. The other choices stay in options.ini.</summary>
    private bool ConfigureCnfLinux(Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(_config.GameFolder) || !Directory.Exists(_config.GameFolder))
        {
            CnfShowBigWarning("Set the Game Folder in Settings first.");
            return false;
        }
        CnfLinux.WriteGameDir(CnfFolderPath, _config.GameFolder);
        log($"Game folder: {_config.GameFolder}");
        LoadCnfSettings();
        return true;
    }

    /// <summary>What series-x.cmd, series-s.cmd or play.cmd would do. The output goes to the log.</summary>
    private async Task<int> RunCnfLinuxAsync(string script, Action<string> line, CancellationToken ct)
    {
        var here = CnfFolderPath;
        var gimzzy = CnfActive == CnfRunner.Gimzzy;
        var choice = gimzzy ? ReadGimzzyChoice() : default;
        var seriesS = gimzzy ? choice.Console == 1 : script == "series-s.cmd";
        if (CnfLinuxBuild) return await RunCnfLinuxBuildAsync(here, seriesS, line, ct);

        // Original CNF's configure.cmd fetches DLSS, Streamline and FSR; the other packages ship what they need.
        if (CnfActive == CnfRunner.Original) await CnfLibraries.FetchMissingAsync(Path.Combine(here, "bin"), line, ct);
        var start = CnfLinux.Plan(here, script, seriesS, _config.GameFolder, line, gimzzy ? choice.Size : null);
        // Settings > Launch Options of Larp-AMD, as on Windows: the player's variables win.
        if (CnfLaunchEnvironment(null) is { } own)
            foreach (var (key, value) in own) start.Env[key] = value;

        line($"game: {start.Title}, as an Xbox Series {(seriesS ? "S" : "X")}");
        line($"log:  {start.Log}");
        await using var playLog = new StreamWriter(start.Log, append: false) { AutoFlush = true };
        var gate = new object();
        void Both(string text)
        {
            lock (gate) playLog.WriteLine(text);
            line(text);
        }
        var code = await ProcessRunner.RunInteractiveAsync(start.Exe, start.Arguments, here, Both,
            send => _cnfSend = send, ct, start.Env);
        line($"exit {code}");
        return code;
    }

    /// <summary>
    /// Larpcity's Linux build: linux/setup.sh (its own Proton prefix, Microsoft's d3dcompiler_47 through winetricks),
    /// then linux/run.sh, which picks the Proton and the GPU's switches itself.
    /// </summary>
    private async Task<int> RunCnfLinuxBuildAsync(string here, bool seriesS, Action<string> line, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_config.GameFolder))
            throw new InvalidOperationException("No game folder. Set the Game Folder in Settings.");
        var title = Path.Combine(_config.GameFolder, CnfLinux.TitleExe);
        if (!File.Exists(title)) throw new InvalidOperationException($"No game at {title}. Set the Game Folder in Settings.");

        // umu-run, and a GE-Proton for a computer without Steam's.
        await Proton.EnsureAsync(line, ct);
        var env = CnfLinux.ScriptEnv(here);
        if (Tools.Find("umu-run") == null && Proton.UmuRun is { } umu)
            env["PATH"] = Path.GetDirectoryName(umu) + ":" + Environment.GetEnvironmentVariable("PATH");
        var linux = Path.Combine(here, "linux");
        List<string> setup = [Path.Combine(linux, "setup.sh")];
        if (Tools.Find("winetricks") == null
            && !await Tools.EnsureAsync(new Models.Dependency { Name = "winetricks", Check = "command:winetricks" }, line, ct))
        {
            line("Without winetricks, Microsoft's d3dcompiler_47 is left out: host ray tracing stays off.");
            setup.Add("--skip-d3dcompiler");
        }
        var code = await ProcessRunner.RunInteractiveAsync("bash", "", here, line, _ => { }, ct, env, closeInput: true, argumentList: setup);
        if (code != 0) line($"linux/setup.sh ended with code {code}.");
        // What follows the second "--" goes to the game.
        List<string> run = [Path.Combine(linux, "run.sh"), title];
        if (seriesS) run.AddRange(["--console", "series-s"]);
        run.AddRange(["--", "--", "-skipToIIS"]);
        code = await ProcessRunner.RunInteractiveAsync("bash", "", here, line, send => _cnfSend = send, ct, env,
            argumentList: run, limitMemory: true);
        line($"exit {code}");
        return code;
    }
}
