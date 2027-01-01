using System;

namespace HVMCLauncher;

// Compare major/minor exactly as the Windows background updater does. A valid
// approved response is required even if the updater already exists locally.
internal static class LauncherUpdateGate
{
    internal enum Decision { Invalid, Ready, UpdateRequired, DowngradeBlocked }

    internal static Decision Evaluate(string? installed, string? approved, string? tag, bool allowDowngrade)
    {
        if (!Version.TryParse(installed, out var local) ||
            !Version.TryParse(approved, out var remote) ||
            !string.Equals(tag, $"v{remote.Major}.{remote.Minor}", StringComparison.Ordinal))
            return Decision.Invalid;

        var localRelease = new Version(local.Major, local.Minor);
        var remoteRelease = new Version(remote.Major, remote.Minor);
        if (remoteRelease < new Version(3, 81)) return Decision.Invalid;

        var comparison = remoteRelease.CompareTo(localRelease);
        if (comparison == 0) return Decision.Ready;
        if (comparison < 0 && !allowDowngrade) return Decision.DowngradeBlocked;
        return Decision.UpdateRequired;
    }

    internal static double? DownloadPercentage(long received, long? total) =>
        total is > 0 ? Math.Clamp(100d * received / total.Value, 0d, 100d) : null;

    // Executed from the published binary by the release workflow, without
    // touching the launcher installation or reaching the account server.
    internal static bool SelfTest() =>
        DownloadPercentage(25, 100) == 25 &&
        DownloadPercentage(100, 100) == 100 &&
        DownloadPercentage(120, 100) == 100 &&
        DownloadPercentage(-1, 100) == 0 &&
        DownloadPercentage(100, null) is null &&
        DownloadPercentage(100, 0) is null &&
        Evaluate("3.109.0", "3.109", "v3.109", false) == Decision.Ready &&
        Evaluate("3.99.0", "3.109", "v3.109", false) == Decision.UpdateRequired &&
        Evaluate("3.110.0", "3.109", "v3.109", false) == Decision.DowngradeBlocked &&
        Evaluate("3.110.0", "3.110", "v3.110", true) == Decision.Ready &&
        Evaluate("3.111.0", "3.110", "v3.110", true) == Decision.UpdateRequired &&
        Evaluate("3.111.0", "3.110", "v3.110", false) == Decision.DowngradeBlocked &&
        Evaluate("3.110.0", "3.109", "v3.109", true) == Decision.UpdateRequired &&
        Evaluate("3.110.0", "3.78", "v3.78", true) == Decision.Invalid &&
        Evaluate("3.109.0", "3.110", "v3.109", false) == Decision.Invalid &&
        Evaluate("3.109.0", null, null, false) == Decision.Invalid &&
        Evaluate("invalid", "3.109", "v3.109", false) == Decision.Invalid;
}
