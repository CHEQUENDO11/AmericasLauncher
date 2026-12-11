// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Gimzzy: after configure.ps1, its own shader cache question (bin\launch.ps1 -ChooseCache) is answered with 1,
// which keeps the shader cache in the Gimzzy folder's cache\ folder. Read-Host is replaced so the answer is
// written to the log and never waits for a key.
public partial class MainWindow
{
    private async Task GimzzyChooseCacheAsync()
    {
        var folder = CnfFolderPath;
        var launch = Path.Combine(folder, "bin", "launch.ps1");
        if (!File.Exists(launch))
        {
            CnfLog("bin\\launch.ps1 is not in the Gimzzy folder, so the shader cache was not set.");
            return;
        }

        var wrapper = Path.Combine(Path.GetTempPath(), "AmericasLauncher-gimzzy-cache.ps1");
        // ASCII only, for Windows PowerShell 5.1. The path is passed as an argument.
        File.WriteAllText(wrapper,
            "param([string]$LaunchPath)\r\n" +
            "$ErrorActionPreference = 'Stop'\r\n" +
            "function Read-Host {\r\n" +
            "    param([Parameter(Position = 0)][string]$Prompt, [switch]$AsSecureString)\r\n" +
            "    Write-Host \"$Prompt 1\"\r\n" +
            "    return '1'\r\n" +
            "}\r\n" +
            "& $LaunchPath -ChooseCache\r\n" +
            "if (-not $?) { exit 1 }\r\n");
        var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{wrapper}\" -LaunchPath \"{launch}\"";
        CnfLog("> shader cache: answer 1 (the cache folder inside the Gimzzy folder)");
        try
        {
            var code = await ProcessRunner.RunInteractiveAsync("powershell.exe", args, folder, CnfLog,
                _ => { }, CancellationToken.None, closeInput: true);
            CnfLog($"shader cache step finished with code {code}.");
        }
        catch (Exception ex)
        {
            CnfLog("ERROR: " + ex.Message);
        }
    }

    // The package reads the Xbox, resolution and ultrawide choice from %APPDATA%\GimzzyLarp\last-choice.txt
    // ("console;size;ultrawide"). The launcher's pickers write the same file, so play.cmd starts with them.
    private bool _gimzzyChoiceLoading;

    private static string GimzzyChoicePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GimzzyLarp", "last-choice.txt");

    /// <summary>Shows the saved Xbox and resolution in the pickers (Gimzzy only); the default is Series X at 1920x1080.</summary>
    private void SyncGimzzyChoiceBoxes()
    {
        if (CnfGimzzyConsoleBox == null || CnfGimzzyResolutionBox == null) return;
        var gimzzy = CnfActive == CnfRunner.Gimzzy;
        CnfGimzzyConsoleBox.Visibility = gimzzy ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        CnfGimzzyResolutionBox.Visibility = gimzzy ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (!gimzzy) return;

        var (console, size, _) = ReadGimzzyChoice();
        _gimzzyChoiceLoading = true;
        try
        {
            CnfGimzzyConsoleBox.SelectedIndex = console == 1 ? 1 : 0;
            CnfGimzzyResolutionBox.SelectedItem = CnfGimzzyResolutionBox.Items.Cast<System.Windows.Controls.ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Content?.ToString(), size, StringComparison.OrdinalIgnoreCase))
                ?? CnfGimzzyResolutionBox.Items.Cast<System.Windows.Controls.ComboBoxItem>()
                    .First(i => string.Equals(i.Content?.ToString(), "1920x1080", StringComparison.OrdinalIgnoreCase));
        }
        finally { _gimzzyChoiceLoading = false; }
    }

    /// <summary>Reads last-choice.txt: console (0 = Series X, 1 = Series S), resolution, ultrawide (0 = on, 1 = off). Defaults when missing.</summary>
    private static (int Console, string Size, int Ultrawide) ReadGimzzyChoice()
    {
        try
        {
            var parts = (File.ReadLines(GimzzyChoicePath).FirstOrDefault() ?? "").Split(';');
            if (parts.Length == 3 && int.TryParse(parts[0], out var console) && int.TryParse(parts[2], out var uw)
                && parts[1].Length > 0)
                return (console, parts[1], uw);
        }
        catch { /* no file yet */ }
        return (0, "1920x1080", 1);
    }

    /// <summary>Writes the picked Xbox and resolution to last-choice.txt, keeping the ultrawide setting already there.</summary>
    private void CnfGimzzyChoice_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_gimzzyChoiceLoading || CnfActive != CnfRunner.Gimzzy) return;
        if (CnfGimzzyConsoleBox?.SelectedItem is not System.Windows.Controls.ComboBoxItem console) return;
        if (CnfGimzzyResolutionBox?.SelectedItem is not System.Windows.Controls.ComboBoxItem resolution) return;
        var (_, _, uw) = ReadGimzzyChoice();
        var value = $"{(console.Tag as string) ?? "0"};{resolution.Content};{uw}";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(GimzzyChoicePath)!);
            File.WriteAllText(GimzzyChoicePath, value + "\r\n", System.Text.Encoding.ASCII);
            CnfLog($"Gimzzy start settings saved: {(console.Content)}, {resolution.Content}");
        }
        catch (Exception ex)
        {
            CnfLog("Could not save the Gimzzy start settings: " + ex.Message);
        }
    }
}
