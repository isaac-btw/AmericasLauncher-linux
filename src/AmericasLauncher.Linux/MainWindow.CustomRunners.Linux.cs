// SPDX-License-Identifier: GPL-2.0-only
// A Custom Runner can build from a local source folder instead of a GitHub URL (Saurabh Bhoir, #16).
using System.IO;

namespace AmericasLauncher;

public partial class MainWindow
{
    /// <summary>Picks a local source folder for a Custom Runner and fills its box.</summary>
    private void CustomRunnerLocalBrowse_Click(object sender, RoutedEventArgs e)
    {
        var id = (sender as FrameworkElement)?.Tag as string ?? Models.RunnerIds.Custom;
        var current = CustomLocal(id);
        if (PickFolder("Select the local source folder", current.Length > 0 && Directory.Exists(current) ? current : "") is not { Length: > 0 } folder)
            return;
        var (box, _) = CustomUi(id);
        if (box == null) return;
        box.Text = folder;
        SaveCustomUrl(id);
    }
}
