// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

/// <summary>
/// PengVIn: a native Linux runner (it is not a Windows program and does not use Proton). Its own installer brings
/// the release from its git host over plain HTTPS, builds and installs it in ~/.local/share/PengVIn.
/// The launcher drives those and keeps no copy of PengVIn's code. A copy the player installed by hand is found in the same place.
/// </summary>
internal static class PengVInService
{
    public const string Page = "https://radicle.network/nodes/oak.radicle.garden/rad%3Az2K8fticzSEZb5PF9YDFk2GHY3V3b";

    /// <summary>The Radicle id of PengVIn's source; its node serves raw files and plain git-over-HTTPS.</summary>
    private const string Repo = "rad:z2K8fticzSEZb5PF9YDFk2GHY3V3b";
    private const string Node = "https://oak.radicle.garden";

    /// <summary>The source as a plain HTTPS git host: install.sh's --host</summary>
    public static string HostUrl => $"{Node}/{Repo}";

    /// <summary>The files PengVIn's --game folder must hold.</summary>
    private static readonly string[] GameFiles = ["game_scarlett_master.exe", "shaders.rpf"];

    public static string DataDir => Path.Combine(LinuxDesktop.DataHome, "PengVIn");

    /// <summary>The link PengVIn points at the installed build.</summary>
    private static string Current => Path.Combine(DataDir, "current");

    public static string Exe => Path.Combine(Current, "pengvin");
    public static bool IsInstalled => File.Exists(Exe);

    private static string ToolsDir => Path.Combine(Paths.Root, "tools", "pengvin");

    /// <summary>
    /// Removes what PengVIn's installer made, and nothing else: its data folder also holds saves, mods and caches, so
    /// only the folders named here go. Its settings are in ~/.config/PengVIn and are not touched.
    /// </summary>
    public static void Uninstall()
    {
        // The link first: from then on PengVIn counts as not installed, even if a later step fails.
        if (new FileInfo(Current).LinkTarget != null) File.Delete(Current);
        foreach (var folder in new[] { "current", "versions", "src", "staging", "mirrors" })
        {
            var path = Path.Combine(DataDir, folder);
            if (new FileInfo(path).LinkTarget != null) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        File.Delete(Path.Combine(DataDir, "update.lock"));

        // Its menu entries and icons, which would start a program that is gone.
        foreach (var name in new[] { "pengvin", "pengvin-title" })
        {
            var files = new[]
            {
                Path.Combine(LinuxDesktop.MenuFolder, name + ".desktop"),
                Path.Combine(LinuxDesktop.DataHome, "icons", "hicolor", "256x256", "apps", name + ".png"),
                Path.Combine(LinuxDesktop.DataHome, "icons", "hicolor", "512x512", "apps", name + ".png")
            };
            foreach (var file in files)
                if (File.Exists(file)) File.Delete(file);
        }
    }

    /// <summary>The installed build's commit (short), from the folder "current" points at: "&lt;commit&gt;-...". Empty when unknown.</summary>
    public static string InstalledCommit()
    {
        try
        {
            if (!Directory.Exists(Current)) return "";
            var folder = new DirectoryInfo(Current);
            var name = (folder.ResolveLinkTarget(returnFinalTarget: true)?.Name ?? folder.Name).Split('-')[0];
            return Regex.IsMatch(name, "^[0-9a-f]{7,40}$") ? name : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>Whether the installed build came from PengVIn's unstable channel (its "channel" file: branch and commit).</summary>
    public static bool Unstable
    {
        get
        {
            try { return File.ReadAllText(Path.Combine(Current, "channel")).StartsWith("unstable ", StringComparison.Ordinal); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>Why <paramref name="folder"/> cannot be given to PengVIn as the game folder, or null when it can.</summary>
    public static string? GameFolderProblem(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return "Set your Game Folder in Settings first.";
        var missing = GameFiles.Where(file => !File.Exists(Path.Combine(folder, file))).ToArray();
        return missing.Length == 0 ? null
            : $"PengVIn needs {string.Join(" and ", missing)} in the Game Folder ({folder}).";
    }

    /// <summary>
    /// Whether a newer release is out. Runs the installer of the installed build with --check --refresh:
    /// --refresh fetches the host's current branches over HTTPS, which is the only honest view of "latest".
    /// </summary>
    public static async Task<UpdateStatus> CheckAsync(Action<string> log, CancellationToken ct = default)
    {
        if (!IsInstalled) return UpdateStatus.NotInstalled;
        var installed = InstalledCommit();
        if (installed.Length == 0 || Tools.Find("git") is not { } git) return UpdateStatus.Unknown;

        // The installer of the build that is installed: it came with a release PengVIn verified.
        var script = await ProcessRunner.RunAndCaptureAsync(git, $"-C \"{Path.Combine(DataDir, "src")}\" show {installed}:install.sh", null, ct);
        if (script.Length == 0)
        {
            log("Could not read PengVIn's installer from its source folder. Open PengVIn's settings to check for updates there.");
            return UpdateStatus.Unknown;
        }

        // Given to bash as text, the way PengVIn runs it itself: nothing is written to disk. --host keeps the
        // check on HTTPS (older installers without the flag say so in the log); without --refresh a host-based
        // install's first check would find no fetched branches and fail. Nightly checks read the mirror: the
        // node publishes no unstable branch over plain HTTPS.
        var host = Unstable ? await NightlyMirrorAsync(log, ct) ?? HostUrl : HostUrl;
        var args = new List<string> { "-c", script.Replace("\r\n", "\n"), "install.sh", "--check", $"--host={host}", "--refresh" };
        if (Unstable) args.Add("--unstable");
        var output = new List<string>();
        var code = await ProcessRunner.RunInteractiveAsync("bash", "", DataDir,
            line => { lock (output) output.Add(line); }, _ => { }, ct, closeInput: true, argumentList: args);

        string[] lines;
        lock (output) lines = output.ToArray();
        var latest = lines.Select(l => l.Trim()).LastOrDefault(l => Regex.IsMatch(l, "^[0-9a-f]{40}$"));
        if (code != 0 || latest == null)
        {
            foreach (var line in lines.Where(l => l.Trim().Length > 0)) log(line);
            return UpdateStatus.Unknown;
        }
        return latest.StartsWith(installed, StringComparison.Ordinal) ? UpdateStatus.UpToDate : UpdateStatus.UpdateAvailable;
    }

    /// <summary>"pengvin run": the game, with the settings profile last picked in PengVIn's own window.</summary>
    public static Task<int> RunAsync(string gameFolder, Action<string> log, CancellationToken ct) =>
        ProcessRunner.RunInteractiveAsync(Exe, "", DataDir, log, _ => { }, ct, closeInput: true,
            argumentList: ["run", "--game", gameFolder]);

    /// <summary>PengVIn's own window: its settings, profiles, mods, graphics components and updates.</summary>
    public static void OpenSettings()
    {
        var start = new ProcessStartInfo(Exe) { UseShellExecute = false, WorkingDirectory = DataDir };
        start.ArgumentList.Add("gui");
        using var process = Process.Start(start);
    }

    /// <summary>What "pengvin update" and the installer mean by their exit codes.</summary>
    public static string UpdateProblem(int code) => code switch
    {
        12 => "Something PengVIn needs is not installed. The message above says what.",
        14 => "Another PengVIn update is already running.",
        20 => "PengVIn could not be downloaded. Check your connection.",
        30 => "PengVIn's source folder could not be prepared. The message above says why.",
        40 => "PengVIn did not build. The lines above say why.",
        _ => $"The update stopped with code {code}."
    };

    /// <summary>What "pengvin run" means by its exit codes; null when the code is the game's own.</summary>
    public static string? RunProblemText(int code) => code switch
    {
        2 => "PengVIn's settings have an error. Open PengVIn's settings to fix it.",
        10 => "A tool PengVIn uses failed. The lines above say which.",
        11 => "PengVIn could not use the graphics driver. In PengVIn's settings, check Graphics Components.",
        13 => "PengVIn could not use the game files.",
        14 => "PengVIn is already running.",
        _ => null
    };

    // ---- First install ----------------------------------------------------------------------------------------

    /// <summary>
    /// The source install may ask for a password for packages, so it runs in a terminal window the player sees.
    /// Returns false when no terminal program is found; <paramref name="script"/> is then the script to run by hand.
    /// </summary>
    public static bool StartInstall(out string script, out string statusFile, out string pidFile)
    {
        Directory.CreateDirectory(ToolsDir);
        script = Path.Combine(ToolsDir, "get-pengvin.sh");
        statusFile = Path.Combine(ToolsDir, "install.status");
        pidFile = Path.Combine(ToolsDir, "install.pid");
        File.Delete(statusFile);
        File.Delete(pidFile);
        File.WriteAllText(script, InstallScript.Replace("\r\n", "\n"));

        if (FindTerminal() is not { } terminal) return false;
        var start = new ProcessStartInfo(terminal.Program) { UseShellExecute = false };
        foreach (var arg in terminal.Args) start.ArgumentList.Add(arg);
        foreach (var arg in new[] { "bash", script, ToolsDir }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
        return true;
    }

    // ---- First install with PengVIn's own installer script ----------------------------------------------------

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    /// <summary>The commit Radicle's node has at the tip of main; null when it does not answer.</summary>
    internal static string? ReleaseTip(string lsRemoteOutput) =>
        lsRemoteOutput.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(part => Regex.IsMatch(part, "^[0-9a-f]{40}$"));

    /// <summary>
    /// install.sh's --host mode expects an ordinary git host: it fetches refs/heads/&lt;branch&gt;.
    /// A Radicle node publishes only its default branch that way over plain HTTPS - unstable lives
    /// inside the node's author namespaces, which no --host fetch reaches. This mirror copies the
    /// node's own branches out of its default namespace into a local bare repository as real
    /// branches, so Nightly is fetched over HTTPS exactly like everything else here. Returns the
    /// mirror's path, or null when the node itself does not expose them; callers then fall back to
    /// the plain host and install.sh's own error message speaks.
    /// </summary>
    public static async Task<string?> NightlyMirrorAsync(Action<string> log, CancellationToken ct = default)
    {
        if (Tools.Find("git") is not { } git) return null;
        var mirror = Path.Combine(ToolsDir, "nightly-host");

        var remote = await ProcessRunner.RunAndCaptureAsync(git, $"ls-remote \"{HostUrl}\"", null, ct);
        var refs = new Dictionary<string, string>();
        foreach (var line in remote.Split('\n'))
        {
            var tab = line.IndexOf('\t');
            if (tab > 0) refs[line[(tab + 1)..].Trim()] = line[..tab].Trim();
        }
        if (!refs.TryGetValue("refs/heads/main", out var main)) return null;   // node unreachable: the caller's host error says it

        // The node's default namespace is the one whose main equals the published main.
        var ns = refs.Keys.FirstOrDefault(r => r.StartsWith("refs/namespaces/", StringComparison.Ordinal)
                                            && r.EndsWith("/refs/heads/main", StringComparison.Ordinal) && refs[r] == main);
        if (ns is null || !refs.ContainsKey(ns[..^"/main".Length] + "/unstable"))
        {
            log("PengVIn's node does not publish an unstable branch over HTTPS.");
            return null;
        }
        await ProcessRunner.RunAndCaptureAsync(git, $"init --bare \"{mirror}\"", null, ct);   // re-init is a no-op
        var code = await ProcessRunner.RunInteractiveAsync(git, "", null, _ => { }, _ => { }, ct, closeInput: true,
            argumentList: ["-C", mirror, "fetch", "--prune", "--no-tags", HostUrl,
                ns + ":refs/heads/main", ns[..^"/main".Length] + "/unstable:refs/heads/unstable"]);
        if (code != 0) log("PengVIn's node could not be mirrored for Nightly; trying the plain host instead.");
        return code == 0 ? mirror : null;
    }

    private static async Task<string?> TipAsync(Action<string> log, CancellationToken ct)
    {
        if (Tools.Find("git") is not { } git) return null;
        // RunInteractive, not RunAndCapture: when the node hiccups, git's own complaint is the only
        // message anyone will ever get, and RunAndCapture drops stderr.
        var lines = new List<string>();
        await ProcessRunner.RunInteractiveAsync(git, "", null, l => lines.Add(l), _ => { }, ct, closeInput: true,
            argumentList: ["ls-remote", HostUrl, "refs/heads/main"]);
        var tip = ReleaseTip(string.Join("\n", lines));
        if (tip == null && lines.LastOrDefault(l => l.Trim().Length > 0) is { } why) log("git: " + why.Trim());
        return tip;
    }

    /// <summary>
    /// PengVIn's own installer script at the tip of main, downloaded fresh for every install: it is what fetches
    /// and verifies the signed release. Null when the node does not answer.
    /// </summary>
    public static async Task<string?> DownloadInstallerScriptAsync(Action<string> log, CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolsDir);
        var tip = await TipAsync(log, ct);
        if (tip == null)
        {
            log("PengVIn's node did not answer. The source install in a terminal works the same without it.");
            return null;
        }
        var path = Path.Combine(ToolsDir, "install.sh");
        try
        {
            File.WriteAllText(path, (await Http.GetStringAsync($"{Node}/raw/{Repo}/{tip}/install.sh", ct)).Replace("\r\n", "\n"));
            return path;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            log("Fetching the installer script failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// PengVIn's own setup always adds the application-menu entries. Players decide that themselves: the launcher
    /// moves them out to ~/.local/share/PengVIn/shortcuts.
    /// </summary>
    public static void RemoveApplicationShortcuts(Action<string> log)
    {
        var keep = Path.Combine(DataDir, "shortcuts");
        foreach (var name in new[] { "pengvin.desktop", "pengvin-title.desktop" })
        {
            var file = Path.Combine(LinuxDesktop.MenuFolder, name);
            if (!File.Exists(file)) continue;
            try
            {
                Directory.CreateDirectory(keep);
                File.Move(file, Path.Combine(keep, name), true);
                log($"The menu entry {name} was moved to {keep}. Move it back to {LinuxDesktop.MenuFolder} if you want it.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { log("Could not remove the menu entry " + name + ": " + ex.Message); }
        }
    }

    /// <summary>A terminal program and the arguments before the command it is to run: the desktop's own first.</summary>
    private static (string Program, string[] Args)? FindTerminal()
    {
        (string Name, string[] Args)[] kde = [("konsole", ["-e"])];
        (string Name, string[] Args)[] gnome = [("ptyxis", ["--"]), ("kgx", ["--"]), ("gnome-terminal", ["--"])];
        (string Name, string[] Args)[] others =
        [
            ("xfce4-terminal", ["-x"]), ("alacritty", ["-e"]), ("kitty", []), ("foot", []), ("ghostty", ["-e"]),
            ("wezterm", ["start", "--"]), ("x-terminal-emulator", ["-e"]), ("xterm", ["-e"])
        ];
        var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
        var list = desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase)
            ? gnome.Concat(kde).Concat(others)
            : kde.Concat(gnome).Concat(others);
        foreach (var (name, args) in list)
            if (Tools.Find(name) is { } program) return (program, args);
        return null;
    }

    // The steps of PengVIn's README, each asked for before anything outside PengVIn is installed.
    internal const string InstallScript = """
        #!/bin/bash
        # Written by Americas Launcher. Installs PengVIn the way its README describes: a copy of its source,
        # then PengVIn's own installer, which builds it from that very copy.
        set -uo pipefail

        work=$1
        rid=rad:z2K8fticzSEZb5PF9YDFk2GHY3V3b
        export PATH="$HOME/.cargo/bin:$PATH"
        echo $$ >"$work/install.pid"

        finish() {
          local code=$?
          echo
          if ((code == 0)); then
            echo "Done. Close this window and press Launch Game in Americas Launcher."
          else
            echo "PengVIn was not installed (code $code). The message above says why."
          fi
          echo "$code" >"$work/install.status"
          read -r -p "Press Enter to close. " _ || :
        }
        trap finish EXIT

        ask() {
          local answer
          read -r -p "$1 [y/N] " answer && [[ $answer == [yY]* ]]
        }

        distro_has() {
          local id
          for id in $(. /etc/os-release && echo "${ID:-} ${ID_LIKE:-}"); do
            [[ " $* " == *" $id "* ]] && return 0
          done
          return 1
        }

        # On SteamOS and Fedora Atomic, PengVIn's installer builds in a Distrobox of its own with its own tools.
        atomic=false
        if [[ -e /run/ostree-booted ]] || distro_has steamos; then atomic=true; fi

        missing=()
        command -v git >/dev/null || missing+=(git)
        if ! $atomic; then
          command -v cc >/dev/null || missing+=(gcc)
          command -v glslangValidator >/dev/null || missing+=(glslang)
        fi
        if ((${#missing[@]})); then
          echo "PengVIn needs: ${missing[*]}"
          if distro_has arch cachyos; then
            install=(sudo pacman -S --needed "${missing[@]}")
          elif distro_has fedora; then
            install=(sudo dnf install "${missing[@]}")
          elif distro_has debian ubuntu; then
            install=(sudo apt install "${missing[@]/glslang/glslang-tools}")
          else
            echo "Install them with your package manager, then press Install again."
            exit 12
          fi
          echo "Command: ${install[*]}"
          ask "Run it now?" || exit 12
          "${install[@]}" || exit 12
        fi

        if ! $atomic && { ! command -v rustup >/dev/null || ! command -v cargo >/dev/null; }; then
          echo
          echo "PengVIn is built with Rust, installed by rustup (https://rustup.rs), into your home folder."
          ask "Install rustup now?" || exit 12
          curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y --default-toolchain none || exit 12
        fi

        echo
        echo "Downloading PengVIn's source..."
        source=$work/PengVIn
        rm -rf -- "$source"
        # The Radicle node answers plain git-over-HTTPS, and --host makes this copy the source of everything:
        # nothing is fetched over BitTorrent, nothing asks for Radicle.
        git clone --quiet --single-branch "https://oak.radicle.garden/$rid" "$source" || exit 20

        echo
        echo "Building and installing PengVIn. This takes a while."
        bash "$source/install.sh" --host="$source" || exit $?
        """;
}
