// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

/// <summary>
/// What a CNF package's configure and start scripts do. Both are PowerShell, which Proton does not have, so the launcher
/// does the same work itself: it reads the package's own start script for its defaults and the switches it knows.
/// </summary>
public static class CnfLinux
{
    public const string TitleExe = "game_scarlett_master.exe";

    /// <summary>A start of bin\larp.exe: its command line, and the environment to change (null removes a variable).</summary>
    public sealed record Start(string Exe, string Arguments, Dictionary<string, string?> Env, string Title, string Log);

    /// <summary>
    /// configure.cmd: writes the game's folder where the package reads it, as Proton sees it (Z:\...). options.ini's
    /// game_dir line when it has one (an older package refuses the key), and game-dir.txt.
    /// </summary>
    public static void WriteGameDir(string dir, string gameFolder)
    {
        var path = Proton.WinPath(gameFolder);
        File.WriteAllText(Path.Combine(dir, "game-dir.txt"), path);
        var ini = Path.Combine(dir, "options.ini");
        if (!File.Exists(ini)) return;
        var lines = File.ReadAllLines(ini).ToList();
        var at = lines.FindLastIndex(l => Regex.IsMatch(l, @"^\s*game_dir\s*="));
        if (at < 0) return;
        lines[at] = "game_dir = " + path;
        File.WriteAllLines(ini, lines, new System.Text.UTF8Encoding(true));
    }

    /// <summary>The bin\*.ps1 that series-x.cmd, series-s.cmd or play.cmd starts, or null when there is none.</summary>
    public static string? ScriptFor(string here, string cmd)
    {
        var bin = Path.Combine(here, "bin");
        var file = Path.Combine(here, cmd);
        if (File.Exists(file)
            && Regex.Match(File.ReadAllText(file), @"bin\\([\w.-]+\.ps1)", RegexOptions.IgnoreCase) is { Success: true } m
            && File.Exists(Path.Combine(bin, m.Groups[1].Value)))
            return Path.Combine(bin, m.Groups[1].Value);
        return new[] { "launch2.ps1", "launch.ps1" }.Select(n => Path.Combine(bin, n)).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Works out the start of bin\larp.exe from the package's files. <paramref name="script"/> is series-x.cmd,
    /// series-s.cmd or play.cmd. A value in options.ini this launcher does not know is reported and left to the game.
    /// </summary>
    public static Start Plan(string here, string script, bool seriesS, string? gameFolder, Action<string> log, string? resolution = null)
    {
        var bin = Path.Combine(here, "bin");
        var exe = Path.Combine(bin, "larp.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("bin/larp.exe is not in the install folder. Install it again.");
        var ps1 = ScriptFor(here, script);
        var text = ps1 == null ? "" : File.ReadAllText(ps1);

        // The script's own defaults, then options.ini over them.
        var opt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Regex.Match(text, @"\$opt\s*=\s*@\{(?<body>[^}]*)\}") is { Success: true } table)
            foreach (Match pair in Regex.Matches(table.Groups["body"].Value, @"(\w+)\s*=\s*'([^']*)'"))
                opt[pair.Groups[1].Value] = pair.Groups[2].Value;
        var ini = Path.Combine(here, "options.ini");
        if (File.Exists(ini))
            foreach (var raw in File.ReadLines(ini))
            {
                var t = raw.Trim();
                if (t.Length == 0 || t[0] is ';' or '#') continue;
                var kv = t.Split('=', 2);
                if (kv.Length < 2) { log($"options.ini: not an option, passed over: {t}"); continue; }
                var key = kv[0].Trim().ToLowerInvariant();
                // The game's folder is the rest of its line as written; any other value ends at a comment.
                opt[key] = key == "game_dir" ? kv[1].Trim().Trim('"') : Regex.Replace(kv[1], "[;#].*$", "").Trim().ToLowerInvariant();
            }

        var gameDir = opt.GetValueOrDefault("game_dir", "");
        var gameFile = Path.Combine(here, "game-dir.txt");
        if (gameDir == "" && File.Exists(gameFile)) gameDir = (File.ReadLines(gameFile).FirstOrDefault() ?? "").Trim().Trim('"');
        // A package put there by hand has not been configured: the Game Folder of Settings is what configure would ask for.
        if (gameDir == "") gameDir = gameFolder ?? "";
        if (gameDir == "") throw new InvalidOperationException("No game folder. Set the Game Folder in Settings.");
        var title = Path.Combine(Proton.UnixPath(gameDir), TitleExe);
        if (!File.Exists(title)) throw new InvalidOperationException($"No game at {title}. Set the Game Folder in Settings.");

        // launcher.ini holds the Windows launcher window's own options; only newer scripts read it.
        var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (text.Contains("launcher.ini", StringComparison.Ordinal))
        {
            if (Regex.Match(text, @"\$mine\s*=\s*@\{(?<body>[^}]*)\}") is { Success: true } defaults)
                foreach (Match pair in Regex.Matches(defaults.Groups["body"].Value, @"(\w+)\s*=\s*'([^']*)'"))
                    own[pair.Groups[1].Value] = pair.Groups[2].Value;
            var launcherIni = Path.Combine(here, "launcher.ini");
            if (File.Exists(launcherIni))
                foreach (var line in File.ReadLines(launcherIni).Skip(1))
                    if (Regex.Match(line, @"^\s*([a-z_]+)\s*=\s*(.*?)\s*$") is { Success: true } m && own.ContainsKey(m.Groups[1].Value))
                        own[m.Groups[1].Value] = m.Groups[2].Value;
        }

        // Only these switches: none taken over from the environment the launcher was started in.
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string name && name.StartsWith("LARP_", StringComparison.Ordinal)) env[name] = null;

        // A switch the package's script never names is not this package's: it is not set.
        var known = Regex.Matches(text, @"env:(LARP_\w+)").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        void Set(string name, string value)
        {
            if (known.Count == 0 || known.Contains(name)) env[name] = value;
        }
        string? Get(string key) => opt.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
        // The value, when it is one the key takes and differs from the one that sets nothing.
        string? Valid(string key, string pattern, string neutral)
        {
            var v = Get(key);
            if (v == null || v == neutral) return null;
            if (Regex.IsMatch(v, "^(" + pattern + ")$")) return v;
            log($"options.ini: {key} = {v} is not a value this launcher knows; it is left out.");
            return null;
        }
        const string Hashes = "[0-9a-f]{16}(,[0-9a-f]{16})*";

        var cache = own.GetValueOrDefault("cache_dir", "default");
        cache = cache is "default" or "" ? Path.Combine(here, "cache") : Proton.UnixPath(cache);
        var data = Path.Combine(here, "data");
        env["LARP_CACHE_DIR"] = Proton.WinPath(cache);
        env["LARP_DATA_DIR"] = Proton.WinPath(data);
        env["LARP_DLSS_PATH"] = Proton.WinPath(Path.Combine(bin, "dlss"));
        env["LARP_FSR_PATH"] = Proton.WinPath(Path.Combine(bin, "fsr"));

        if (Valid("frame_rate", "30|40|60", "default") is { } rate) Set("LARP_FRAME_RATE", rate);
        var size = resolution ?? Valid("resolution", @"\d{3,5}x\d{3,5}", "default");
        if (size != null) Set("LARP_RESOLUTION", size);
        if (Valid("wave_lanes", "32|64", "default") is { } wave) Set("LARP_HOST_MAX_WAVE", wave);
        if (Get("darner_mouse") == "on") Set("LARP_MNK", "1");
        var fsr = Valid("fsr_fg_version", @"3\.1|4\.0", "default");
        if (fsr == null && Get("fg_proxy") == "on") fsr = "3.1";
        if (fsr != null) Set("LARP_FSR_FG_VERSION", fsr);
        if (Get("gpu_debug") == "on") Set("LARP_D3D12_DRED", "1");
        if (Valid("pipeline_wait", "[1-9][0-9]?", "full") is { } wait) Set("LARP_PIPELINE_WAIT_MS", wait);
        if (Valid("cpu_cores", "free|title", "fast") is { } cores) Set("LARP_CORES", cores);
        if (Valid("compile_threads", "low|medium|high|max|[1-9]|[12][0-9]|3[0-2]", "default") is { } threads) Set("LARP_PRELOAD_THREADS", threads);
        if (Valid("leave_out", Hashes, "none") is { } leave) Set("LARP_LEAVE_OUT", leave);
        if (Get("fg_hudless") == "off") Set("LARP_FG_HUDLESS", "0");
        if (Valid("heap_nonuniform", "off|on|(default,)?" + Hashes, "default") is { } heap) Set("LARP_HEAP_NONUNIFORM", heap);
        if (Get("mesh_counts") == "exact") Set("LARP_MESH_COUNTS", "exact");
        if (Valid("no_live_quads", "off|all|" + Hashes, "default") is { } quads) Set("LARP_NO_LIVE_QUADS", quads == "off" ? "0" : quads);
        if (Valid("amd_leave_out", "off|on|((default|on),)?" + Hashes, "default") is { } amd) Set("LARP_AMD_LEAVE_OUT", amd);
        if (Get("defer_discards") == "on") Set("LARP_DEFER_DISCARDS", "1");
        if (Get("pipeline_hold") == "drawn") Set("LARP_PIPELINE_HOLD", "drawn");
        if (Get("fg_proxy") == "on") Set("LARP_FSR_FG_PROXY", "1");
        if (Get("game_taa") == "keep") Set("LARP_KEEP_GAME_TAA", "1");
        if (Get("antilag2") is "on" or "off") Set("LARP_ANTILAG2", Get("antilag2") == "on" ? "1" : "0");
        if (Get("heap_first_lane") is "on" or "off") Set("LARP_HEAP_FIRST_LANE", Get("heap_first_lane") == "on" ? "1" : "0");
        if (Valid("audio_gain", @"[0-4](\.[0-9]+)?", "default") is { } gain) Set("LARP_DSP_GAIN", gain);
        if (Get("audio_reverb") == "off") Set("LARP_DSP_CONVOLVE", "0");
        if (Get("byte_views") == "off") Set("LARP_BYTE_VIEWS", "0");
        if (Valid("prompts", "keys|playstation|xbox", "auto") is { } prompts) Set("LARP_PROMPTS", prompts);
        if (Get("bindings_only") == "on") Set("LARP_BINDINGS_ONLY", "1");
        if (Get("fg_record") == "on") Set("LARP_FG_RECORD", Proton.WinPath(Path.Combine(here, "logs", "fg-record")));
        if (Get("fg_car_fix") == "off") Set("LARP_FG_CAR_FIX", "0");
        if (Get("fg_edge_fix") == "off") Set("LARP_FG_EDGE_FIX", "0");
        if (Valid("record_priority", "off|on|all|key", "") is { } record) Set("LARP_RECORD_PRIORITY", record);
        if (Valid("join_wake", "report|on|all", "off") is { } wake) Set("LARP_JOIN_WAKE", wake == "on" ? "1" : wake);
        // Original CNF: the add-ons it is told the player owns, and mouse and keyboard from bindings.ini.
        if (Get("licenses") is { } licenses && licenses != "none")
        {
            var ids = new Dictionary<string, string> { ["ultimate"] = "9PN4LLBR8RCH", ["vcp"] = "9PLVSSH8849X" };
            var names = licenses == "all" ? ids.Keys.ToList() : licenses.Split(',').Select(n => n.Trim()).Where(ids.ContainsKey).ToList();
            if (names.Count > 0) Set("LARP_OWNED", string.Join(',', names.Select(n => ids[n])));
        }
        var bindings = Path.Combine(here, "bindings.ini");
        if (File.Exists(bindings) && known.Contains("LARP_MNK_BINDINGS")) Set("LARP_MNK_BINDINGS", Proton.WinPath(bindings));
        // Intel's XeSS files are downloaded by the Windows script; here they are used when they are already there.
        if (Valid("xess_fg", "2|3|4", "off") is { } xess)
        {
            var xessDir = Path.Combine(bin, "xess");
            if (File.Exists(Path.Combine(xessDir, "libxess_fg.dll")))
            {
                Set("LARP_XESS_FG", xess);
                Set("LARP_XESS_PATH", Proton.WinPath(xessDir));
            }
            else log("options.ini: xess_fg needs Intel's XeSS files in bin/xess; this start runs without XeSS frame generation.");
        }
        if (Get("shader_replace") == "off")
        {
            var none = Path.Combine(bin, "shader-replace-none");
            Directory.CreateDirectory(none);
            Set("LARP_SHADER_REPLACE", Proton.WinPath(none));
        }

        if (own.GetValueOrDefault("perf_overlay") is "on" or "large") Set("LARP_PERF_OVERLAY", "1");
        if (own.GetValueOrDefault("perf_overlay") == "small") Set("LARP_PERF_OVERLAY", "mini");
        if (own.GetValueOrDefault("defer_lists") == "on") Set("LARP_DEFER_LISTS", "1");
        if (own.GetValueOrDefault("hdr") == "on")
        {
            Set("LARP_HDR", "1");
            if (own.GetValueOrDefault("hdr_paper_white") is { } white && white != "default") Set("LARP_HDR_PAPER_WHITE", white);
        }
        if (own.GetValueOrDefault("list_priority") is { } priority && priority is "normal" or "highest") Set("LARP_THIN_PRIORITY", priority);
        if (own.GetValueOrDefault("unpack_threads") is { } unpack && unpack != "default") Set("LARP_DSTORAGE_WORKERS", unpack);

        // Fixed switches the script always sets ($env:LARP_TRAINER = '1' on a line of its own).
        foreach (Match m in Regex.Matches(text, @"(?m)^\$env:(LARP_\w+)\s*=\s*'([^']*)'\s*\r?$"))
            if (env.GetValueOrDefault(m.Groups[1].Value) == null) env[m.Groups[1].Value] = m.Groups[2].Value;

        // The player's own switches win over all of the above.
        if (own.GetValueOrDefault("advanced") is { } advanced && advanced != "none")
            foreach (var pair in advanced.Split(';'))
                if (Regex.Match(pair, @"^\s*(?:LARP_)?([A-Za-z0-9_]+)\s*=\s*(.*?)\s*$") is { Success: true } m)
                    env["LARP_" + m.Groups[1].Value.ToUpperInvariant()] = m.Groups[2].Value;

        var logs = Path.Combine(here, "logs");
        foreach (var dir in new[] { cache, data, logs }) Directory.CreateDirectory(dir);

        // Series S: the script picks "medium" global illumination once, since "low" flickers in dark patches.
        if (seriesS && text.Contains("global_illumination_quality", StringComparison.Ordinal))
        {
            var settings = Path.Combine(data, "7952987A", "settings.ini");
            var current = File.Exists(settings) ? File.ReadAllText(settings) : "[picture]\r\n";
            if (!Regex.IsMatch(current, @"(?m)^\s*global_illumination_quality\s*="))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
                File.WriteAllText(settings, current.TrimEnd() + "\r\nglobal_illumination_quality = medium\r\n");
            }
        }

        var args = $"run \"{Proton.WinPath(title)}\" --execute";
        if (seriesS) args += " --console series-s";
        if (Valid("stream_budget", "[1-9][0-9]{0,6}", "default") is { } budget) args += " --stream-budget " + budget;
        args += " -- -skipToIIS";
        return new Start(exe, args, env, title, Path.Combine(logs, "play.log"));
    }

    /// <summary>
    /// The environment for a Linux build's linux/run.sh. It reads its own linux.env, launch.ini and options.ini, so only
    /// the save and cache folders are named, to keep them in the install folder, unless linux.env names its own.
    /// </summary>
    public static Dictionary<string, string?> ScriptEnv(string here)
    {
        var config = Environment.GetEnvironmentVariable("LARP_LINUX_CONFIG");
        if (string.IsNullOrEmpty(config))
        {
            var home = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            config = Path.Combine(home, "larp", "linux.env");
        }
        var user = File.Exists(config)
            ? string.Join("\n", File.ReadLines(config).Where(l => !l.TrimStart().StartsWith('#')))
            : "";
        bool Named(params string[] names) => names.Any(n => Environment.GetEnvironmentVariable(n) != null
            || Regex.IsMatch(user, @"\b" + n + @"="));

        var env = new Dictionary<string, string?> { ["LARP_LINUX_LOG"] = Path.Combine(here, "logs", "play.log") };
        if (!Named("LARP_DATA_DIR", "LARP_LINUX_DATA")) env["LARP_DATA_DIR"] = Proton.WinPath(Path.Combine(here, "data"));
        if (!Named("LARP_CACHE_DIR", "LARP_LINUX_CACHE")) env["LARP_CACHE_DIR"] = Proton.WinPath(Path.Combine(here, "cache"));
        foreach (var dir in new[] { "data", "cache", "logs" }) Directory.CreateDirectory(Path.Combine(here, dir));
        return env;
    }
}
