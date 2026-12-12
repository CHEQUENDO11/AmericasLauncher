// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// Vodka (github.com/skuza-oss/vodka): built from source, then run as vodka.exe with the launcher.
/// Its runtime files (D3D12, DLSS, Streamline, MFG, ...) are downloaded next to vodka.exe with the
/// repository's own scripts/get-runtimes.ps1, which checks every file's SHA-256 before it is kept.
/// </summary>
public partial class MainWindow
{
    private sealed record VodkaRuntime(string Key, string Label, string Marker);

    // The -Components names of scripts/get-runtimes.ps1, with a file that shows the component is there.
    private static readonly VodkaRuntime[] VodkaRuntimes =
    [
        new("D3D12", "Direct3D 12 Agility SDK 1.620.2", @"D3D12\D3D12Core.dll"),
        new("SDL3", "SDL3 3.4.20", "SDL3.dll"),
        new("DLSS", "NVIDIA DLSS 310.9.16", @"dlss\nvngx_dlss.dll"),
        new("DLSSRR", "NVIDIA DLSS Ray Reconstruction 310.9.16 (optional)", @"dlss\nvngx_dlssd.dll"),
        new("DLSSINT8", "DLSS INT8 Accelerator 0.4.3-bugfix2 (optional)", @"dlss-int8\dlssg_sm86.dll"),
        new("Streamline", "NVIDIA Streamline 2.14.16", @"streamline\sl.interposer.dll"),
        new("MFG", "Universal MFG-Unlocker 1.7.3", @"mfg\MFGUnlocker.dll"),
        new("FSR", "AMD FidelityFX SDK 2.4.0", @"fsr\amd_fidelityfx_loader_dx12.dll"),
        new("XeSS", "Intel XeSS SDK 3.0.2", @"xess\libxess.dll"),
    ];

    private static bool IsVodka(RunnerProfile? profile) => profile?.Id == "vodka";

    /// <summary>
    /// The Install / Update source, Build and Runtime buttons. Vodka gets its own labels; other runners keep
    /// the normal buttons (Update Source and Build only with "Review Before Build").
    /// </summary>
    private void ApplyActionButtons(RunnerProfile? profile)
    {
        VodkaConsolePanel.Visibility = IsVodka(profile) ? Visibility.Visible : Visibility.Collapsed;
        UpdateRuntimeButtonColor(profile);
        if (IsVodka(profile))
        {
            VodkaSeriesSButton.IsChecked = ConsoleModeFor(profile!) != "x";
            VodkaSeriesXButton.IsChecked = ConsoleModeFor(profile!) == "x";
            var saved = _config.Resolution.GetValueOrDefault("vodka", "default");
            VodkaResolutionBox.SelectedItem = VodkaResolutionBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, saved, StringComparison.OrdinalIgnoreCase))
                ?? VodkaResolutionBox.Items[0];
            RuntimeButton.Visibility = Visibility.Visible;
            VodkaNoteBorder.Visibility = Visibility.Collapsed;
            VodkaFirstLaunchCard.Visibility = Visibility.Visible;
            ApplyVodkaSourceButtons(profile!);
            return;
        }

        if (RunnerService.IsChannelRunner(profile))
        {
            RuntimeButton.Visibility = Visibility.Collapsed;
            VodkaNoteBorder.Visibility = Visibility.Collapsed;
            VodkaFirstLaunchCard.Visibility = Visibility.Collapsed;
            ApplyVodkaSourceButtons(profile!);
            return;
        }

        var review = _config.ReviewBeforeBuild;
        RuntimeButton.Visibility = Visibility.Collapsed;
        VodkaNoteBorder.Visibility = Visibility.Collapsed;
        VodkaFirstLaunchCard.Visibility = Visibility.Collapsed;
        UpdateSourceButton.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
        UpdateSourceButton.Content = "↻  Update Source";
        UpdateSourceButton.ToolTip = "Download or update the runner's source with git. Nothing is built or run.";
        InstallButton.Content = review ? "⚙  Build" : "Install / Update";
        InstallButton.ClearValue(OpacityProperty);   // Vodka greys it out when there is nothing to build
        InstallButton.ClearValue(Control.BackgroundProperty);   // ... and makes it blue with the yellow dot while a build is pending
        InstallButton.ClearValue(Control.ForegroundProperty);
        VodkaBuildDot.Visibility = Visibility.Collapsed;
        InstallButton.ToolTip = review ? "Build the source that is already downloaded. The source is not updated." : null;
    }

    /// <summary>
    /// Vodka: "Install" (no source yet) or "Update" opens the Stable / Experimental menu. Build is grey when there is
    /// nothing new to build, and green with a yellow dot once a source is downloaded or updated and not built yet.
    /// </summary>
    private void ApplyVodkaSourceButtons(RunnerProfile profile)
    {
        var dir = RunnerService.SourceDir(profile);
        var has = RunnerService.HasSource(profile);
        var state = VodkaSource.ReadState(dir);
        // Also pending when the source is there but the exe is not (failed or deleted build): Install_Click builds then too.
        var pending = VodkaBuildPending(profile) || (has && !_runners.IsInstalled(profile));

        UpdateSourceButton.Visibility = Visibility.Visible;
        UpdateSourceButton.Content = has ? "Update Source ▾" : "Install Source ▾";
        UpdateSourceButton.ToolTip = has
            ? (state.Channel == VodkaSource.Experimental
                ? "Installed: Experimental (latest commit). Update to the latest Stable or Experimental."
                : $"Installed: Stable {state.Tag}. Update to the latest Stable or Experimental.")
            : "Download the source: Stable (latest release) or Experimental (latest commit). Nothing is built.";
        VodkaSourceStableButton.Content = has ? "Update Stable" : "Install Stable";
        VodkaSourceVersionButton.Content = "Select Version";

        // A string, so the dock button shows its icon (Tag) and the word "Build"; a panel as Content would show only the icon.
        InstallButton.Content = "⚙  Build";
        InstallButton.Tag = "\uE90F";   // the wrench: a page runner selected before leaves its download icon here
        VodkaBuildDot.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        InstallButton.ToolTip = !has ? "Install the source first."
            : pending ? "New source is downloaded. Build it to get vodka.exe."
            : "Already built. Update the source to build a newer version.";
        InstallButton.Opacity = pending ? 1 : 0.6;
        // Build is blue with the yellow dot once a new source is downloaded; otherwise the normal dock colour.
        if (pending)
        {
            InstallButton.Background = Themed("Accent.Blue");
            InstallButton.Foreground = Themed("Text.OnAccent");
        }
        else
        {
            InstallButton.ClearValue(Control.BackgroundProperty);
            InstallButton.ClearValue(Control.ForegroundProperty);
        }
    }

    /// <summary>True when the downloaded Vodka source has not been built yet.</summary>
    private static bool VodkaBuildPending(RunnerProfile profile)
    {
        if (!RunnerService.HasSource(profile)) return false;
        var state = VodkaSource.ReadState(RunnerService.SourceDir(profile));
        return state.Head != "" && state.Head != state.Built;
    }

    /// <summary>Vodka's Stable / Experimental menu buttons: download or update the source, nothing is built.</summary>
    private async void VodkaSource_Click(object sender, RoutedEventArgs e)
    {
        VodkaSourceMenu.IsOpen = false;
        if (Selected is not { } profile) return;
        await RunVodkaSourceAsync(profile, VodkaSource.Stable, null);
    }

    /// <summary>Select Version: lists the GitHub releases (pre-releases included) and downloads the one picked.</summary>
    private async void VodkaSourceVersion_Click(object sender, RoutedEventArgs e)
    {
        VodkaSourceMenu.IsOpen = false;
        if (Selected is not { } profile) return;
        IReadOnlyList<VodkaSource.ReleaseTag> tags;
        try
        {
            tags = await VodkaSource.ReleaseTagsAsync(profile.GitUrl);
        }
        catch (Exception ex)
        {
            Log("[!!] Could not read the releases from GitHub: " + ex.Message);
            return;
        }
        if (tags.Count == 0)
        {
            Log("[!!] Vodka has no published release yet.");
            return;
        }
        var picked = PickVodkaVersion(tags, VodkaSource.ReadState(RunnerService.SourceDir(profile)).Tag);
        if (picked is null) return;
        await RunVodkaSourceAsync(profile, VodkaSource.Version, picked);
    }

    /// <summary>Small list window: the releases, newest first. Returns the picked tag, or null when cancelled.</summary>
    private string? PickVodkaVersion(IReadOnlyList<VodkaSource.ReleaseTag> tags, string current)
    {
        string? result = null;
        var list = new ListBox
        {
            MinHeight = 200, MaxHeight = 360, Margin = new Thickness(0, 0, 0, 12),
            Background = Themed("Surface.Input"), Foreground = Themed("Text.Body"), BorderBrush = Themed("Border.Input")
        };
        foreach (var t in tags)
        {
            var text = t.Tag + (t.PreRelease ? "   (pre-release)" : "   (release)")
                       + (string.Equals(t.Tag, current, StringComparison.OrdinalIgnoreCase) ? "   • installed" : "");
            list.Items.Add(new ListBoxItem { Content = text, Tag = t.Tag });
        }
        list.SelectedIndex = 0;

        var select = new Button { Content = "Select", Padding = new Thickness(20, 6, 20, 6), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(20, 6, 20, 6), IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(select);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = "Pick a release. Its commit is downloaded and built. Pre-releases are included.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), Foreground = Themed("Text.BodyMuted")
        });
        panel.Children.Add(list);
        panel.Children.Add(buttons);

        var win = new Window
        {
            Title = "Select Version", Owner = this, Width = 420, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Themed("Surface.Card"), Content = panel
        };
        select.Click += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: string tag })
            {
                result = tag;
                win.DialogResult = true;
            }
        };
        return win.ShowDialog() == true ? result : null;
    }

    private async Task RunVodkaSourceAsync(RunnerProfile profile, string channel, string? version)
    {
        var state = VodkaSource.ReadState(RunnerService.SourceDir(profile));
        if (channel == VodkaSource.Version && RunnerService.HasSource(profile)
            && state.Channel == VodkaSource.Version
            && string.Equals(state.Tag, version, StringComparison.OrdinalIgnoreCase))
        {
            // Same release already on disk: nothing to download. A newer release still shows up as an update.
            Log($"No update: {version} is already the selected version.");
            return;
        }
        SetBusy(true);
        try
        {
            var ok = await _runners.UpdateVodkaSourceAsync(profile, channel, Log, version: version);
            _config.SelectedRunnerId = profile.Id;
            _configService.Save(_config);
            if (!ok) Log("Source update did not finish. Check the messages above.");

            await RefreshVersionAsync();
            await CheckAllRunnersHealthAsync();
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex.Message);
        }
        finally
        {
            SetBusy(false);
            ApplyActionButtons(profile);
            UpdateCnfCards();
        }
    }

    /// <summary>The LARP_RESOLUTION Vodka starts with: "default" leaves the game's own saved size.</summary>
    private string ResolutionFor(RunnerProfile profile) =>
        IsVodka(profile) ? _config.Resolution.GetValueOrDefault("vodka", "default") : "default";

    private void VodkaResolution_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (VodkaResolutionBox.SelectedItem is not ComboBoxItem item || item.Tag is not string value) return;
        if (_config is null) return;
        // Selecting a runner also selects its saved value: only a real change is saved and logged.
        if (_config.Resolution.GetValueOrDefault("vodka", "default") == value) return;
        _config.Resolution["vodka"] = value;
        _configService.Save(_config);
        Log($"Vodka resolution: {(value == "default" ? "the game's saved setting" : value)}. It applies from the next launch.");
    }

    /// <summary>Remembers the console Vodka starts with. Series S is the default.</summary>
    private void VodkaConsole_Click(object sender, RoutedEventArgs e)
    {
        var mode = ReferenceEquals(sender, VodkaSeriesXButton) ? "x" : "s";
        _config.ConsoleMode["vodka"] = mode;
        _configService.Save(_config);
        Log($"Vodka console: {(mode == "x" ? "Xbox Series X" : "Xbox Series S")}. It applies from the next launch.");
    }

    /// <summary>Gold while no runtime file is downloaded yet, the normal grey once at least one is.</summary>
    private void UpdateRuntimeButtonColor(RunnerProfile? profile)
    {
        var dir = profile != null && IsVodka(profile) ? VodkaOutputDir(profile) : null;
        var anyInstalled = dir != null && VodkaRuntimes.Any(r => File.Exists(Path.Combine(dir, r.Marker)));
        if (anyInstalled)
        {
            RuntimeButton.ClearValue(Control.BackgroundProperty);
            RuntimeButton.ClearValue(Control.ForegroundProperty);
            RuntimeButton.ClearValue(Control.BorderBrushProperty);
            return;
        }
        RuntimeButton.Background = Themed("Badge.AttentionSurface");
        RuntimeButton.Foreground = Themed("Status.AttentionStrong");
        RuntimeButton.BorderBrush = Themed("Accent.Gold");
    }

    private void Runtime_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } mini && IsMiniXs(mini)) { ShowMiniXsRuntimeDialog(); return; }
        if (Selected is not { } profile || !IsVodka(profile)) return;
        ShowVodkaRuntimeDialog(profile);
    }

    /// <summary>
    /// The folder where the runtime files go: the folder of vodka.exe, which is target\release. It is used even
    /// before the build succeeds (cargo creates it), so a failed build does not block the Runtime downloads.
    /// Null only when the source is not downloaded.
    /// </summary>
    private static string? VodkaOutputDir(RunnerProfile profile)
    {
        var exe = RunnerService.ExePath(profile);
        if (File.Exists(exe)) return Path.GetDirectoryName(exe);
        var source = RunnerService.SourceDir(profile);
        if (!Directory.Exists(source)) return null;
        var dir = Path.Combine(source, "target", "release");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private void ShowVodkaRuntimeDialog(RunnerProfile profile)
    {
        var win = NewDialog("Runtime - Vodka", 580, 600);
        var rows = new StackPanel();
        var status = Txt("", 12, "Text.BodyMuted");
        var busy = false;

        var downloadAll = new Button
        {
            Content = "Download all", Style = (Style)FindResource("PatriotBlueButton"),
            Padding = new Thickness(18, 8, 18, 8), Margin = new Thickness(0, 0, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var close = new Button
        {
            Content = "Close", Style = (Style)FindResource("SecondaryButton"),
            Padding = new Thickness(18, 8, 18, 8), IsCancel = true
        };

        async Task RunAsync(string[] keys)
        {
            busy = true;
            Refresh();
            status.Text = "Downloading...";
            try
            {
                var ok = await DownloadVodkaRuntimesAsync(profile, keys, line =>
                    win.Dispatcher.BeginInvoke(new Action(() => status.Text = line)));
                status.Text = ok ? "Done. The runtime files are next to vodka.exe." : "Did not finish. Check the log.";
            }
            catch (Exception ex)
            {
                Log("ERROR: " + ex.Message);
                status.Text = ex.Message;
            }
            finally
            {
                busy = false;
                Refresh();
            }
        }

        void Refresh()
        {
            rows.Children.Clear();
            var dir = VodkaOutputDir(profile);
            downloadAll.IsEnabled = !busy;
            foreach (var runtime in VodkaRuntimes)
            {
                var installed = dir != null && File.Exists(Path.Combine(dir, runtime.Marker));
                var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                grid.Children.Add(new TextBlock
                {
                    Text = runtime.Label, FontSize = 12.5, Foreground = Themed("Text.Body"),
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
                });
                var state = new TextBlock
                {
                    Text = installed ? "Installed" : "Missing", FontSize = 12, FontWeight = FontWeights.SemiBold,
                    Foreground = Themed(installed ? "Status.Success" : "Status.Attention"),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0)
                };
                Grid.SetColumn(state, 1);
                grid.Children.Add(state);

                var install = new Button
                {
                    Content = installed ? "Reinstall" : "Install",
                    Style = (Style)FindResource("SecondaryButton"),
                    Padding = new Thickness(12, 4, 12, 4),
                    IsEnabled = !busy
                };
                var key = runtime.Key;
                install.Click += async (_, _) => await RunAsync(new[] { key });
                Grid.SetColumn(install, 2);
                grid.Children.Add(install);

                rows.Children.Add(grid);
            }
        }

        downloadAll.Click += async (_, _) => await RunAsync(VodkaRuntimes.Select(r => r.Key).ToArray());

        Refresh();
        win.Content = DialogLayout(new UIElement[]
        {
            Txt("Download the runtime files that Vodka uses. \"Download all\" puts every file next to vodka.exe. " +
                "Each file is checked against its SHA-256 before it is kept.", 13, "Text.Heading"),
            downloadAll,
            new ScrollViewer { Content = rows, Height = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            status
        }, close);
        win.ShowDialog();
        UpdateRuntimeButtonColor(profile);
    }

    /// <summary>Runs the repository's get-runtimes.ps1 for the given components, into the folder of vodka.exe.</summary>
    private async Task<bool> DownloadVodkaRuntimesAsync(RunnerProfile profile, string[] keys, Action<string> log, string? destination = null)
    {
        var source = RunnerService.SourceDir(profile);
        var script = Path.Combine(source, "scripts", "get-runtimes.ps1");
        if (!File.Exists(script))
        {
            log("[!!] Vodka's source is not downloaded. Pick 'Install Stable' in the 'Install Source' menu first.");
            return false;
        }

        var dir = destination ?? VodkaOutputDir(profile);
        if (dir == null)
        {
            log("[!!] Vodka's source is not downloaded. Pick 'Install Stable' in the 'Install Source' menu first.");
            return false;
        }

        log($"=== Runtime: {string.Join(", ", keys)} into {dir} ===");
        // -Command gives a real PowerShell array for -Components ('A','B'); -File does not split values.
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var components = string.Join(",", keys.Select(Q));
        var command = $"& {Q(script)} -Destination {Q(dir)} -Components {components}";
        var args = $"-NoProfile -ExecutionPolicy Bypass -Command \"{command}\"";
        // Windows' curl (schannel) fails on PCs that cannot reach the certificate revocation servers
        // ("the revocation function was unable to check revocation"). Approved for these downloads only:
        // revocation checking is off for this one curl run, via a config file in CURL_HOME. Every file
        // is still checked against its pinned SHA-256 by the script, and nothing else is changed.
        var curlHome = Path.Combine(Path.GetTempPath(), "AmericasLauncher-curl");
        Directory.CreateDirectory(curlHome);
        await File.WriteAllTextAsync(Path.Combine(curlHome, "_curlrc"), "ssl-no-revoke\n", CancellationToken.None);
        // PSModulePath is removed: one inherited from PowerShell 7 (a pwsh or VS Code terminal) lists PS7's module
        // folders first, and Windows PowerShell 5.1 then cannot find Get-FileHash, which the script uses to check
        // every file. Without it, powershell.exe uses its own default module folders.
        var env = new Dictionary<string, string?> { ["CURL_HOME"] = curlHome, ["PSModulePath"] = null };

        var code = await ProcessRunner.RunAsync("powershell.exe", args, source,
            line => { Log(line); log(line); }, CancellationToken.None, env);
        if (code != 0)
        {
            log($"[!!] The runtime download did not finish (exit code {code}). Check the messages above.");
            return false;
        }

        log(destination == null ? "[ok] Runtime files are next to vodka.exe." : "[ok] Downloaded and verified.");
        return true;
    }
}
