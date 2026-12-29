using System;

namespace HVMCLauncher;

// Compare major/minor exactly as the Windows background updater does. A valid
// approved response is required even if the updater already exists locally.
internal static class LauncherUpdateGate
{
    internal enum Decision { Invalid, Ready, UpdateRequired }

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
        return comparison > 0 || (comparison < 0 && allowDowngrade)
            ? Decision.UpdateRequired
            : Decision.Ready;
    }

    // Executed from the published binary by the release workflow, without
    // touching the launcher installation or reaching the account server.
    internal static bool SelfTest() =>
        Evaluate("3.109.0", "3.109", "v3.109", false) == Decision.Ready &&
        Evaluate("3.99.0", "3.109", "v3.109", false) == Decision.UpdateRequired &&
        Evaluate("3.110.0", "3.109", "v3.109", false) == Decision.Ready &&
        Evaluate("3.110.0", "3.109", "v3.109", true) == Decision.UpdateRequired &&
        Evaluate("3.110.0", "3.78", "v3.78", true) == Decision.Invalid &&
        Evaluate("3.109.0", "3.110", "v3.109", false) == Decision.Invalid &&
        Evaluate("3.109.0", null, null, false) == Decision.Invalid &&
        Evaluate("invalid", "3.109", "v3.109", false) == Decision.Invalid;
}
