// SPDX-License-Identifier: GPL-2.0-only
using System.IO;

namespace AmericasLauncher.Services;

/// <summary>Puts a finished folder in place of another one, so that a failure never leaves neither of the two.</summary>
public static class FolderSwap
{
    /// <summary>
    /// Moves <paramref name="ready"/> to <paramref name="target"/>. The folder that is at the target is moved aside first
    /// (to the target's name plus <paramref name="asideSuffix"/>) and moved back when the new one cannot be put there.
    /// With <paramref name="keepAside"/> the old folder stays under that name; otherwise it is deleted at the end.
    /// Both folders must be on the same drive.
    /// </summary>
    public static void Replace(string ready, string target, string asideSuffix, bool keepAside)
    {
        var aside = target + asideSuffix;
        var hadOld = Directory.Exists(target);
        if (hadOld)
        {
            if (Directory.Exists(aside)) RunnerService.DeleteDirectorySafe(aside);
            Directory.Move(target, aside);
        }
        try
        {
            Directory.Move(ready, target);
        }
        catch
        {
            if (hadOld && !Directory.Exists(target)) Directory.Move(aside, target);
            throw;
        }
        if (!hadOld || keepAside) return;
        try { RunnerService.DeleteDirectorySafe(aside); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the new folder is in place; the old copy stays */ }
    }
}
