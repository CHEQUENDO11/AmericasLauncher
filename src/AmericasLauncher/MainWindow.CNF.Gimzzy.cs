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
}
