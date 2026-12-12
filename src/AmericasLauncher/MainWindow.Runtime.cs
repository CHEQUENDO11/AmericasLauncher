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
/// The Runtime page, laid out like the Folders page: one row per runner with a status dot, its name, a badge and
/// the folder. The dot and badge say how much of the runner's runtime is downloaded (each file matched by SHA-256):
/// black = not installed, yellow = none of the runtime files, half yellow / half green = some, green = all.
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

        var runners = RuntimeRunners();
        for (int i = 0; i < runners.Count; i++)
        {
            var runner = runners[i];
            var folder = runner.Folder();
            bool installed = folder != null && File.Exists(Path.Combine(folder, runner.InstalledFile));
            bool exists = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder);

            string state, badge;
            string tip = "";
            if (!installed)
            {
                state = "black"; badge = "Not installed";
            }
            else if (runner.Id == "vodka")
            {
                // Vodka's files are checked by their markers only; its SHA-256 list is in its own repository script.
                var missing = VodkaRuntimes.Where(r => folder == null || !File.Exists(Path.Combine(folder, r.Marker))).Select(r => r.Label).ToList();
                (state, badge) = Summarize(VodkaRuntimes.Length - missing.Count, VodkaRuntimes.Length);
                tip = string.Join("\n", missing.Select(m => "Missing: " + m));
            }
            else if (!manifest.TryGetValue(runner.Id, out var set))
            {
                state = "gray"; badge = "No list yet";
            }
            else
            {
                // The runtime files are in the runner's bin folder; the paths in the manifest are relative to it.
                var result = await RuntimeCheck.VerifyAsync(set, Path.Combine(folder!, "bin"));
                (state, badge) = Summarize(result.Ok, result.Total);
                tip = string.Join("\n", result.Missing.Select(m => "Missing: " + m));
            }

            RuntimePanel.Children.Add(RuntimeRow(runner.Name, folder, exists, state, badge, tip));
            if (i < runners.Count - 1)
                RuntimePanel.Children.Add(new Border { Height = 1, Background = ThemeBrushes.Get("Surface.Elevated"), Margin = new Thickness(18, 0, 18, 0) });
        }
    }

    private static (string State, string Badge) Summarize(int ok, int total)
    {
        if (total > 0 && ok == total) return ("green", $"All {total} files");
        if (ok == 0) return ("yellow", "No runtime");
        return ("half", $"{ok} of {total} files");
    }

    private UIElement RuntimeRow(string name, string? folder, bool exists, string state, string badge, string tip)
    {
        var grid = new Grid { Margin = new Thickness(18, 14, 18, 14), ToolTip = string.IsNullOrEmpty(tip) ? null : tip };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dotHost = new Grid { Width = 10, Height = 10, Margin = new Thickness(0, 6, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        SetRuntimeDot(dotHost, state);
        grid.Children.Add(dotHost);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrushes.Get("Text.Heading") });
        text.Children.Add(head);
        if (!exists || folder == null)
            text.Children.Add(new TextBlock { Text = "Folder not found", FontSize = 12, Foreground = ThemeBrushes.Get("Status.Attention"), Margin = new Thickness(0, 4, 0, 0) });
        else
            text.Children.Add(new TextBlock { Text = folder, FontSize = 12, FontFamily = new FontFamily("Consolas"), Foreground = ThemeBrushes.Get("Text.Muted"), Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var pill = new Border
        {
            Background = ThemeBrushes.Get("Surface.Elevated"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 3),
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = badge, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = ThemeBrushes.Get("Text.Secondary") },
        };
        Grid.SetColumn(pill, 2);
        grid.Children.Add(pill);
        return grid;
    }

    private void SetRuntimeDot(Grid host, string state)
    {
        host.Children.Clear();
        if (state == "half")
        {
            host.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = ThemeBrushes.Get("Status.Attention"), Clip = new RectangleGeometry(new Rect(0, 0, 5, 10)) });
            host.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = ThemeBrushes.Get("Status.Success"), Clip = new RectangleGeometry(new Rect(5, 0, 5, 10)) });
            return;
        }
        host.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 10, Height = 10,
            Fill = state switch
            {
                "black" => Brushes.Black,
                "yellow" => ThemeBrushes.Get("Status.Attention"),
                "green" => ThemeBrushes.Get("Status.Success"),
                _ => ThemeBrushes.Get("Text.Muted"),
            },
            Stroke = state == "black" ? ThemeBrushes.Get("Text.Muted") : Brushes.Transparent,
            StrokeThickness = 1,
        });
    }
}
