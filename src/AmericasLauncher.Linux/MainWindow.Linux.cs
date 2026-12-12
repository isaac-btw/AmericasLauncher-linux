// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Linux-only MainWindow parts: the window chrome WPF's WindowChrome gives, and WPF event semantics.
public partial class MainWindow
{
    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1) BeginMoveDrag(e);
    }

    private void TitleBar_DoubleTapped(object? sender, TappedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void ResizeGrip_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState == WindowState.Normal && sender is Control { Tag: string edge } && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(Enum.Parse<WindowEdge>(edge), e);
    }

    // WPF's Checked: Avalonia also raises this on uncheck, and before the group unchecks the previous page.
    private void Nav_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { IsChecked: true } b)
            Dispatcher.UIThread.Post(() => { if (b.IsChecked == true) Nav_Checked(b, e); }, DispatcherPriority.Send);
    }

    // The Game Folder / Game Exe boxes take a typed or pasted path too, for when no file chooser opens.
    private void GamePathBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { GamePathBox_Commit(sender, e); e.Handled = true; }
        else if (e.Key == Key.Escape && sender is TextBox box)
        {
            box.Text = box == GameFolderBox ? _config.GameFolder : _config.GameExe;
            e.Handled = true;
        }
    }

    private void GamePathBox_Commit(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        var isFolder = box == GameFolderBox;
        var current = isFolder ? _config.GameFolder : _config.GameExe;
        var text = (box.Text ?? "").Trim().Trim('"', '\'');
        if (text.StartsWith("file://", StringComparison.Ordinal)) text = Uri.UnescapeDataString(new Uri(text).LocalPath);
        if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal))
            text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + text[1..];
        if (text.Length > 0) text = Path.GetFullPath(text);
        if (isFolder && text.Length > 1) text = text.TrimEnd('/');
        if (text == current) { box.Text = current; return; }

        if (text.Length > 0 && !(isFolder ? Directory.Exists(text) : File.Exists(text)))
        {
            LocBox.Show(string.Format(Localizer.T(isFolder ? "The game folder does not exist: {0}" : "The game exe does not exist: {0}"), text),
                "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            box.Text = current;
            return;
        }

        if (isFolder) _config.GameFolder = text;
        else
        {
            _config.GameExe = text;
            // Same convenience as the picker: no folder yet, use the exe's folder.
            if (text.Length > 0 && string.IsNullOrWhiteSpace(_config.GameFolder))
                GameFolderBox.Text = _config.GameFolder = Path.GetDirectoryName(text) ?? "";
        }
        box.Text = text;
        _configService.Save(_config);
        UpdateMissingPathsBanner();
    }

    // The runner pages show the cover art the launcher was built with (assets/covers), else the game's own splash
    // (xbs_splash.png in the Game Folder), as the Windows build does.
    private string? _launchArtFile;
    private Avalonia.Media.Imaging.Bitmap? _coverArt;
    private Avalonia.Media.Imaging.Bitmap? CoverArt => _coverArt ??= LoadCoverArt();

    private Control[] LaunchArtViews => [LaunchView, CnfView, NvidiaView, FoxHoundView, ReVIctoryView];

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        LaunchArtImage.Source = CoverArt;
        if (CoverArt != null) LaunchArtImage.Stretch = Stretch.Uniform;   // the whole picture, never cropped
        foreach (var view in LaunchArtViews)
            view.PropertyChanged += (_, change) => { if (change.Property == IsVisibleProperty) UpdateLaunchArt(); };
        UpdateLaunchArt();
    }

    private void UpdateLaunchArt()
    {
        var show = LaunchArtViews.Any(v => v.IsVisible);
        // Read again only when another file is found (the Game Folder is changed on another page).
        if (show && _coverArt == null && FindSplash(_config.GameFolder) is var file && file != _launchArtFile)
        {
            _launchArtFile = file;
            var old = LaunchArtImage.Source as IDisposable;
            LaunchArtImage.Source = LoadSplash(file);
            old?.Dispose();
        }
        LaunchArt.IsVisible = show && LaunchArtImage.Source != null;
    }

    private static Avalonia.Media.Imaging.Bitmap? LoadCoverArt()
    {
        var assembly = typeof(MainWindow).Assembly;
        var name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.StartsWith("covers/cover.", StringComparison.OrdinalIgnoreCase));
        if (name == null) return null;
        try
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            return new Avalonia.Media.Imaging.Bitmap(stream);
        }
        catch (Exception) { return null; }   // not a picture: the game's splash is used
    }

    // Linux file names are case sensitive, and a game dump may not spell it as Windows does.
    private static string? FindSplash(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "xbs_splash.png", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault()
            : null;

    private static Avalonia.Media.Imaging.Bitmap? LoadSplash(string? file)
    {
        if (file == null) return null;
        try { return new Avalonia.Media.Imaging.Bitmap(file); }
        catch (Exception) { return null; }   // a broken picture leaves the plain background
    }

    // No WindowChrome overhang to pad when maximized.
    protected override void OnStateChanged()
    {
        RootGrid.Margin = default;
        ResizeGrips.IsVisible = WindowState == WindowState.Normal;
    }
}
