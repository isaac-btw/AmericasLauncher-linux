// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

/// <summary>
/// One layout on Linux: every build the launcher installs has its folder, saves and mods in ~/.local/share/&lt;build&gt;
/// (the same names as %LOCALAPPDATA% on Windows). Only what a Windows program writes by itself is inside the Proton
/// prefix, and AppData-Local in the launcher's folder links there.
/// Earlier versions put some things elsewhere. They are moved into place and a link stays behind at the old path.
/// Nothing is deleted or overwritten.
/// </summary>
public static class LinuxFolders
{
    public const string AppDataLink = "AppData-Local";

    private static string HostData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Puts older versions' folders where this one reads them. Returns a line for each thing done or left.</summary>
    public static (List<string> Moved, List<string> Left) Arrange(AppConfig config)
    {
        var moved = new List<string>();
        var left = new List<string>();
        if (!OperatingSystem.IsLinux()) return (moved, left);
        var windows = Paths.GameLocalAppData;

        // v0.1.7 and earlier installed the CNF packages inside the prefix.
        foreach (var (name, parent) in new[]
                 {
                     ("CNF-Larp", Paths.DataHome), ("CNF-Larp-Community", Paths.DataHome), ("CNF-Larp-AMD", Paths.DataHome),
                     ("gimzzylarp", HostData)
                 })
            Try(left, () => Adopt(Path.Combine(windows, name), Path.Combine(parent, name), moved, left));

        // v0.1.7 and earlier left Vodka to save where it would on Windows: %LOCALAPPDATA%\larp\data in the prefix.
        if (!Paths.IsPortable && string.IsNullOrWhiteSpace(config.VodkaRoot))
            Try(left, () => AdoptData(Path.Combine(windows, "larp", "data"), VodkaData(config), moved, left));

        // Darner and the Victory based runners are Windows programs that read their mods inside the prefix. The launcher's
        // own buttons pointed outside it for a while, so what was put there is brought in.
        foreach (var name in new[] { "darner", "victory" })
            Try(left, () => MergeInto(Path.Combine(HostData, name, "mods"), Path.Combine(windows, name, "mods"), moved, left));

        // A short way to the folder Windows programs write into.
        Try(left, () =>
        {
            var link = Path.Combine(Paths.Root, AppDataLink);
            if (Directory.Exists(windows) && !Directory.Exists(link) && !File.Exists(link))
                Directory.CreateSymbolicLink(link, Path.GetRelativePath(Paths.Root, windows));
        });
        return (moved, left);
    }

    /// <summary>Keeps what was moved, or left where it was, in logs/folders.log.</summary>
    public static void Record(List<string> moved, List<string> left)
    {
        if (moved.Count + left.Count == 0) return;
        try
        {
            var log = Path.Combine(Paths.Root, "logs", "folders.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.AppendAllLines(log, moved.Concat(left).Select(line => $"[{DateTime.Now:yyyy-MM-dd HH:mm}] {line}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Larpcity has its own Linux build: the default platform, once, and only while it is not installed.</summary>
    public static void DefaultPlatform(AppConfig config)
    {
        if (!OperatingSystem.IsLinux() || config.CnfLinuxPlatformSet) return;
        var folder = string.IsNullOrWhiteSpace(config.CnfCommunityFolder)
            ? Path.Combine(Paths.DataHome, "CNF-Larp-Community") : config.CnfCommunityFolder;
        if (!File.Exists(Path.Combine(folder, "bin", "larp.exe"))
            && (string.IsNullOrWhiteSpace(config.CnfCommunityPlatform) || config.CnfCommunityPlatform == "Windows-Nvidia"))
            config.CnfCommunityPlatform = "Linux";
        config.CnfLinuxPlatformSet = true;
        new ConfigService().Save(config);
    }

    private static string VodkaData(AppConfig config)
    {
        var release = string.IsNullOrWhiteSpace(config.VodkaInstallDir) ? Path.Combine(HostData, "vodka") : config.VodkaInstallDir;
        var legacy = Path.Combine(Paths.DataHome, "larp", "data");
        return VodkaFolderMigration.EffectiveDataRoot(legacy, Path.Combine(release, "data"));
    }

    private static bool IsLink(string path) => new DirectoryInfo(path).LinkTarget != null;

    /// <summary>A "saves" folder with something in it, up to two folders down.</summary>
    internal static bool HasSaves(string data) => Directory.Exists(data)
        && Directory.EnumerateDirectories(data, "saves", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 })
            .Any(dir => Directory.EnumerateFileSystemEntries(dir).Any());

    private static void Try(List<string> left, Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left.Add(ex.Message); }
    }

    /// <summary>Moves a whole install folder into place; when one is already there, only saves it lacks.</summary>
    private static void Adopt(string old, string target, List<string> moved, List<string> left)
    {
        if (!Directory.Exists(old) || IsLink(old)) return;
        if (!Directory.Exists(target) && !File.Exists(target))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Move(old, target, moved);
            return;
        }
        AdoptData(Path.Combine(old, "data"), Path.Combine(target, "data"), moved, left);
    }

    private static void AdoptData(string old, string target, List<string> moved, List<string> left)
    {
        if (!Directory.Exists(old) || IsLink(old) || !HasSaves(old)) return;
        if (Path.GetFullPath(old) == Path.GetFullPath(target)) return;
        if (HasSaves(target))
        {
            left.Add($"Saves are in both {target} (used) and {old} (older, left as it is).");
            return;
        }
        if (Directory.Exists(target))
        {
            // A new start has already written settings here: kept under another name, never merged or removed.
            var aside = target + ".before-restore";
            for (var n = 2; Directory.Exists(aside) || File.Exists(aside); n++) aside = target + ".before-restore-" + n;
            Directory.Move(target, aside);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Move(old, target, moved);
    }

    // The link left at the old path keeps anything that still looks there working. Where the two are on different
    // drives, a folder cannot be moved: the new path links to it instead.
    private static void Move(string old, string target, List<string> moved)
    {
        try
        {
            Directory.Move(old, target);
        }
        catch (IOException) when (!Directory.Exists(target))
        {
            Directory.CreateSymbolicLink(target, old);
            moved.Add($"{target} links to {old}");
            return;
        }
        Directory.CreateSymbolicLink(old, Path.GetRelativePath(Path.GetDirectoryName(old)!, target));
        moved.Add($"{old} moved to {target}");
    }

    private static void MergeInto(string from, string to, List<string> moved, List<string> left)
    {
        if (!Directory.Exists(from) || IsLink(from) || Path.GetFullPath(from) == Path.GetFullPath(to)) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(from).ToList())
        {
            var target = Path.Combine(to, Path.GetFileName(entry));
            if (File.Exists(target) || Directory.Exists(target))
            {
                left.Add($"{entry} was left: {target} is already there.");
                continue;
            }
            Directory.CreateDirectory(to);
            if (Directory.Exists(entry)) Directory.Move(entry, target);
            else File.Move(entry, target);
            moved.Add($"{entry} moved to {target}");
        }
    }
}
