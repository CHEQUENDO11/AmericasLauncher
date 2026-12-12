using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// The Runtime page: one expander per runner. The dot says how much of the runner's runtime is downloaded:
/// black = runner not downloaded, yellow = none of its runtime files, half yellow / half green = some,
/// green = all of them (each file matched by its SHA-256). Folders come from the Folders page.
/// </summary>
public partial class MainWindow
{
    private sealed record RuntimeRunner(string Id, string Name, Func<string?> Folder, string InstalledFile);

    private List<RuntimeRunner> RuntimeRunners() =>
    [
        new("original", "Original CNF", () => CnfOriginalFolder, @"bin\larp.exe"),
        new("larpcity", "Larpcity (Community)", () => CnfCommunityFolder, @"bin\larp.exe"),
        new("amd", "Larp-AMD", () => CnfAmdFolder, @"bin\larp.exe"),
        new("gimzzy", "Gimzzy", () => CnfGimzzyFolder, @"bin\launch.ps1"),
        new("vodka", "Vodka", () => { var p = _profiles.FirstOrDefault(IsVodka); return p == null ? null : VodkaOutputDir(p); }, "vodka.exe"),
    ];

    private async Task RefreshRuntimePageAsync()
    {
        if (RuntimePanel == null) return;
        var manifest = RuntimeCheck.Manifest();
        RuntimePanel.Children.Clear();

        foreach (var runner in RuntimeRunners())
        {
            var folder = runner.Folder();
            bool installed = folder != null && File.Exists(Path.Combine(folder, runner.InstalledFile));

            var status = new TextBlock { FontSize = 13, Foreground = Themed("Text.Muted"), Text = "Checking..." };
            var dotHost = new Grid { Width = 14, Height = 14, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(dotHost);
            header.Children.Add(new TextBlock { Text = runner.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Themed("Text.Heading"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) });
            header.Children.Add(status);

            var body = new StackPanel { Margin = new Thickness(24, 8, 0, 8) };
            var expander = new Expander { Header = header, Margin = new Thickness(0, 0, 0, 10), Foreground = Themed("Text.Body") };
            expander.Content = body;
            RuntimePanel.Children.Add(expander);

            if (!installed)
            {
                SetRuntimeDot(dotHost, "black");
                status.Text = "Runner not downloaded";
                body.Children.Add(new TextBlock { Text = "Download the runner first (Folders / Install).", Foreground = Themed("Text.Muted"), TextWrapping = TextWrapping.Wrap });
                continue;
            }

            if (runner.Id == "vodka")
            {
                // Vodka's files are checked by their markers only; its SHA-256 list is in its own repository script.
                var present = folder != null ? VodkaRuntimes.Where(r => File.Exists(Path.Combine(folder, r.Marker))).Select(r => r.Label).ToList() : new List<string>();
                ShowRuntimeResult(dotHost, status, body, present.Count, VodkaRuntimes.Length,
                    VodkaRuntimes.Where(r => folder == null || !File.Exists(Path.Combine(folder, r.Marker))).Select(r => r.Label).ToList());
                continue;
            }

            if (!manifest.TryGetValue(runner.Id, out var set))
            {
                SetRuntimeDot(dotHost, "gray");
                status.Text = "No runtime list yet";
                continue;
            }

            // The runtime files are in the runner's bin folder; the paths in the manifest are relative to it.
            var result = await RuntimeCheck.VerifyAsync(set, Path.Combine(folder!, "bin"));
            ShowRuntimeResult(dotHost, status, body, result.Ok, result.Total, result.Missing);
        }
    }

    private void ShowRuntimeResult(Grid dotHost, TextBlock status, StackPanel body, int ok, int total, List<string> missing)
    {
        if (total > 0 && ok == total)
        {
            SetRuntimeDot(dotHost, "green");
            status.Text = $"All {total} runtime files downloaded";
        }
        else if (ok == 0)
        {
            SetRuntimeDot(dotHost, "yellow");
            status.Text = "No runtime file downloaded";
        }
        else
        {
            SetRuntimeDot(dotHost, "half");
            status.Text = $"{ok} of {total} runtime files downloaded";
        }
        foreach (var file in missing)
            body.Children.Add(new TextBlock { Text = "Missing: " + file, Foreground = Themed("Text.Muted"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
    }

    private void SetRuntimeDot(Grid host, string state)
    {
        host.Children.Clear();
        switch (state)
        {
            case "half":
                host.Children.Add(new System.Windows.Shapes.Ellipse { Width = 14, Height = 14, Fill = Themed("Status.Warning"), Clip = new RectangleGeometry(new Rect(0, 0, 7, 14)) });
                host.Children.Add(new System.Windows.Shapes.Ellipse { Width = 14, Height = 14, Fill = Themed("Status.Success"), Clip = new RectangleGeometry(new Rect(7, 0, 7, 14)) });
                break;
            default:
                host.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 14, Height = 14,
                    Fill = state switch
                    {
                        "black" => Brushes.Black,
                        "yellow" => Themed("Status.Warning"),
                        "green" => Themed("Status.Success"),
                        _ => Themed("Text.Muted"),
                    },
                    Stroke = state == "black" ? Themed("Text.Muted") : Brushes.Transparent,
                    StrokeThickness = 1,
                });
                break;
        }
    }
}
