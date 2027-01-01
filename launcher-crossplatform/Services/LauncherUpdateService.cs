using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Net.Http.Json;

namespace HVMCLauncher.CrossPlatform.Services;

public sealed class LauncherUpdateService
{
    private const string Repo = "Bendemen-Studios/HVMC";
    private readonly HttpClient _http;
    private readonly LauncherLogger _log;

    public LauncherUpdateService(HttpClient http, LauncherLogger log)
    {
        _http = http;
        _log = log;
    }

    private const string ReleaseApi = "https://accounts.hvmc.nl/v1/launcher/releases/launcher/current";

    private sealed record ApprovedRelease(string Version, string SourceRef, string Notes, string? PublishedAt, bool AllowDowngrade);

    internal async Task<bool> CheckAndScheduleAsync(CancellationToken ct = default, Func<bool>? tryBeginApply = null, Action<Installation.UpdateProgress>? progress = null)
    {
        void Report(string phase, string version = "", long bytes = 0, long total = -1) => progress?.Invoke(new(phase, version, bytes, total, DateTimeOffset.UtcNow));
        var currentPath = Environment.ProcessPath;
        if (OperatingSystem.IsLinux())
        {
            var appImagePath = Environment.GetEnvironmentVariable("APPIMAGE");
            if (!string.IsNullOrWhiteSpace(appImagePath) && File.Exists(appImagePath)) currentPath = appImagePath;
            else { _log.Info("Automatische Linux-update vereist starten via het officiële AppImage; handmatige installatie blijft beschikbaar."); return false; }
        }
        if (string.IsNullOrWhiteSpace(currentPath) || !File.Exists(currentPath))
            return false;

        if (!Version.TryParse(App.AppVersion, out var current))
            return false;

        ApprovedRelease? approved;
        try
        {
            using var response = await _http.GetAsync(ReleaseApi + "?check=" + Guid.NewGuid().ToString("N"), ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _log.Info("Geen goedgekeurde HVMC-launcherrelease beschikbaar; automatische GitHub-updates zijn uitgeschakeld.");
                return false;
            }
            if (!response.IsSuccessStatusCode)
            {
                _log.Info($"Goedgekeurde launcherreleasecontrole overgeslagen: HTTP {(int)response.StatusCode}.");
                return false;
            }

            approved = await response.Content.ReadFromJsonAsync<ApprovedRelease>(cancellationToken: ct);
            if (approved is null ||
                !Version.TryParse(approved.Version, out var parsed) ||
                approved.SourceRef != $"v{parsed.Major}.{parsed.Minor}" ||
                !Version.TryParse(approved.SourceRef.TrimStart('v'), out _))
            {
                _log.Error("De HVMC-server retourneerde een ongeldige goedgekeurde launcherrelease.");
                return false;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Info($"Goedgekeurde launcherreleasecontrole overgeslagen: {ex.Message}");
            return false;
        }

        if (!Version.TryParse(approved.Version, out var remote))
            return false;
        if (CompareReleaseVersion(remote, new Version(3, 81)) < 0)
        {
            _log.Info("Legacy launcher geweigerd: centrale updatecontrole vereist v3.81 of hoger.");
            return false;
        }

        // The account-server current release is the administrator-selected version.
        // Follow that selection in either direction; equal versions need no update.
        var comparison = CompareReleaseVersion(remote, current);
        if (comparison == 0)
            return false;

        if (comparison < 0 && !approved.AllowDowngrade)
        {
            _log.Info("Downgrade geweigerd: geen expliciete toestemming.");
            return false;
        }
        if (comparison < 0)
            _log.Info($"Door beheerder geselecteerde downgrade: v{current} -> v{remote}.");
        else
            _log.Info($"Launcher-update beschikbaar: v{current} -> v{remote}.");

        if (OperatingSystem.IsMacOS())
        {
            _log.Info("Automatische macOS-downgrades vereisen installatie van het geselecteerde DMG-pakket; download dit handmatig vanaf GitHub.");
            return false;
        }
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            _log.Info("Automatische Linux-updates zijn momenteel alleen beschikbaar voor x86_64.");
            return false;
        }

        var tag = approved.SourceRef;
        var asset = GetAssetName();
        var url = $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(tag)}/{asset}";
        var temp = Path.Combine(
            HvmcPaths.Root,
            $"HVMC-update-{Guid.NewGuid():N}{GetArchiveExtension()}");

        try
        {
            Directory.CreateDirectory(HvmcPaths.Root);

            using var response = await _http.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                ct);

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _log.Info($"Goedgekeurde HVMC-release {tag} heeft nog geen asset {asset}.");
                return false;
            }

            if (!response.IsSuccessStatusCode)
            {
                _log.Info($"HVMC {tag} release-download gaf HTTP {(int)response.StatusCode}.");
                return false;
            }

            long total = response.Content.Headers.ContentLength ?? -1, received = 0;
            var timer = Stopwatch.StartNew();
            Report("downloading", tag, received, total);
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = File.Create(temp))
            {
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = await source.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, count), ct);
                    received += count;
                    if (timer.ElapsedMilliseconds >= 250) { Report("downloading", tag, received, total); timer.Restart(); }
                }
                await target.FlushAsync(ct);
            }

            Report("verifying", tag);
            var size = new FileInfo(temp).Length;
            if (size < 1_000_000)
                throw new InvalidOperationException("Nieuwe launcher is te klein of ongeldig.");

            await VerifyReleaseChecksumAsync(tag, asset, temp, ct);

            // Current GitHub releases publish native executables/AppImages.
            using var confirmation = await _http.GetAsync(ReleaseApi + "?check=" + Guid.NewGuid().ToString("N"), ct);
            confirmation.EnsureSuccessStatusCode();
            var fresh = await confirmation.Content.ReadFromJsonAsync<ApprovedRelease>(cancellationToken: ct);
            if (fresh is null || fresh.SourceRef != tag || fresh.PublishedAt != approved.PublishedAt ||
                (comparison < 0 && !fresh.AllowDowngrade))
                throw new InvalidOperationException("Geselecteerde release gewijzigd; update afgebroken.");
            if (tryBeginApply is not null && !tryBeginApply())
            {
                File.Delete(temp);
                Report("idle", tag);
                _log.Info("Launcher-update uitgesteld: er wordt gespeeld of de pc is geblokkeerd.");
                return false;
            }
            var replacement = temp;
            Report("installing", tag);
            await ScheduleReplacementAsync(replacement, currentPath);
            return true;
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            Report("error", tag);
            _log.Error($"Launcher-update {tag} mislukt: {ex}");
            return false;
        }
    }

    private static int CompareReleaseVersion(Version left, Version right)
    {
        // Release channels use major.minor versions; ignore file/build metadata.
        var major = left.Major.CompareTo(right.Major);
        return major != 0 ? major : left.Minor.CompareTo(right.Minor);
    }

    private static string GetAssetName()
    {
        if (OperatingSystem.IsWindows())
            return "HVMC-windows-x64.exe";

        if (OperatingSystem.IsLinux())
            return "HVMC-linux-x86_64.AppImage";

        throw new PlatformNotSupportedException("Voor dit platform is geen automatische launcher-update beschikbaar.");
    }

    private static string GetArchiveExtension()
    {
        return OperatingSystem.IsWindows() ? ".exe" : ".AppImage";
    }

    private async Task VerifyReleaseChecksumAsync(
        string tag, string asset, string filePath, CancellationToken ct)
    {
        var baseUrl = $"https://github.com/{Repo}/releases/download/{tag}/";
        using var response = await _http.GetAsync(baseUrl + asset + ".sha256", ct);
        string lines;
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            using var legacy = await _http.GetAsync(baseUrl + "HVMC-SHA256SUMS.txt", ct);
            legacy.EnsureSuccessStatusCode();
            lines = await legacy.Content.ReadAsStringAsync(ct);
        }
        else
        {
            response.EnsureSuccessStatusCode();
            lines = await response.Content.ReadAsStringAsync(ct);
        }
        var expected = lines.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(parts => parts.Length >= 2 &&
                string.Equals(parts[^1].TrimStart('*'), asset, StringComparison.Ordinal));

        if (expected is null || expected.Length < 2 ||
            expected[0].Length != 64 || !expected[0].All(Uri.IsHexDigit))
            throw new InvalidOperationException($"SHA-256-checksum ontbreekt voor {asset}.");

        await using var stream = File.OpenRead(filePath);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        if (!actual.Equals(expected[0], StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SHA-256-controle mislukt voor {asset}.");
    }

    private static void ExtractArchive(string archive, string destination)
    {
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(archive, destination, true);
            return;
        }

        if (archive.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            var psi = new ProcessStartInfo
            {
                FileName = "tar",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };

            psi.ArgumentList.Add("-xzf");
            psi.ArgumentList.Add(archive);
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(destination);

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("tar kon niet worden gestart.");

            process.WaitForExit();
            var error = process.StandardError.ReadToEnd();

            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"Uitpakken van launcher-update mislukt: {error}");

            return;
        }

        throw new InvalidOperationException(
            $"Onbekend launcher-updateformaat: {archive}");
    }

    private static string? FindReplacement(string extracted)
    {
        if (OperatingSystem.IsWindows())
            return Directory.EnumerateFiles(extracted, "HVMC.exe", SearchOption.AllDirectories)
                .FirstOrDefault();

        if (OperatingSystem.IsMacOS())
        {
            return Directory.EnumerateFiles(extracted, "HVMC", SearchOption.AllDirectories)
                .FirstOrDefault(path =>
                    path.Contains(
                        $"{Path.DirectorySeparatorChar}Contents{Path.DirectorySeparatorChar}MacOS{Path.DirectorySeparatorChar}HVMC",
                        StringComparison.Ordinal))
                ?? Directory.EnumerateFiles(
                    extracted, "HVMC", SearchOption.AllDirectories).FirstOrDefault();
        }

        return Directory.EnumerateFiles(
            extracted, "HVMC", SearchOption.AllDirectories).FirstOrDefault();
    }

    private static async Task ScheduleReplacementAsync(
        string source,
        string target,
        string? cleanupDirectory = null)
    {
        var pid = Environment.ProcessId;

        if (OperatingSystem.IsWindows())
        {
            var backup = target + ".update-backup";
            var scriptPath = Path.Combine(
                Path.GetDirectoryName(target) ?? AppContext.BaseDirectory,
                $"HVMC-update-{Guid.NewGuid():N}.ps1");

            var script = string.Join(Environment.NewLine, new[]
            {
                "$ErrorActionPreference = 'Stop'",
                "$replaced = $false",
                $"$LauncherPid = {pid}",
                $"$SourcePath = {Ps(source)}",
                $"$TargetPath = {Ps(target)}",
                $"$BackupPath = {Ps(backup)}",
                $"$ScriptPath = {Ps(scriptPath)}",
                "$WorkingDirectory = Split-Path -Parent $TargetPath",
                "try {",
                "  Start-Sleep -Milliseconds 1000",
                "  $deadline = (Get-Date).AddSeconds(30)",
                "  while ((Get-Date) -lt $deadline -and (Get-Process -Id $LauncherPid -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 250 }",
                "  if (Get-Process -Id $LauncherPid -ErrorAction SilentlyContinue) { throw 'De oude HVMC-launcher is na 30 seconden nog actief.' }",
                "  if (Test-Path -LiteralPath $BackupPath) { Remove-Item -LiteralPath $BackupPath -Force -ErrorAction Stop }",
                "  if (Test-Path -LiteralPath $TargetPath) { Move-Item -LiteralPath $TargetPath -Destination $BackupPath -Force -ErrorAction Stop }",
                "  Move-Item -LiteralPath $SourcePath -Destination $TargetPath -Force -ErrorAction Stop",
                "  if (-not (Test-Path -LiteralPath $TargetPath)) { throw 'Nieuwe HVMC-launcher is na vervangen niet gevonden.' }",
                "  $replaced = $true",
                "  Remove-Item -LiteralPath $BackupPath -Force -ErrorAction SilentlyContinue",
                "  Start-Process -FilePath $TargetPath -WorkingDirectory $WorkingDirectory",
                "} catch {",
                "  try { if (-not (Test-Path -LiteralPath $TargetPath) -and (Test-Path -LiteralPath $BackupPath)) { Move-Item -LiteralPath $BackupPath -Destination $TargetPath -Force -ErrorAction SilentlyContinue } } catch {}",
                "  try { if (Test-Path -LiteralPath $TargetPath) { Start-Process -FilePath $TargetPath -WorkingDirectory $WorkingDirectory } } catch {}",
                "} finally {",
                "  try { if (Test-Path -LiteralPath $SourcePath) { Remove-Item -LiteralPath $SourcePath -Force -ErrorAction SilentlyContinue } } catch {}",
                "  Start-Sleep -Milliseconds 300",
                "  try { Remove-Item -LiteralPath $ScriptPath -Force -ErrorAction SilentlyContinue } catch {}",
                "}"
            });

            await File.WriteAllTextAsync(
                scriptPath,
                script,
                new UTF8Encoding(false));

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList =
                {
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy", "Bypass",
                    "-File", scriptPath
                }
            });
        }
        else
        {
            var scriptPath = Path.Combine(
                Path.GetDirectoryName(source) ?? HvmcPaths.Root,
                $"update-{Guid.NewGuid():N}.sh");

            var cleanup = string.IsNullOrWhiteSpace(cleanupDirectory)
                ? string.Empty
                : $"rm -rf -- {EscapeShell(cleanupDirectory)}";

            var script = string.Join(Environment.NewLine, new[]
            {
                "#!/bin/sh",
                "set -u",
                $"PID={pid}",
                $"SRC='{EscapeShell(source)}'",
                $"DST='{EscapeShell(target)}'",
                "sleep 1",
                "deadline=$(( $(date +%s) + 30 ))",
                @"while kill -0 ""$PID"" 2>/dev/null && [ $(date +%s) -lt $deadline ]; do sleep 0.2; done",
                @"if kill -0 ""$PID"" 2>/dev/null; then exit 1; fi",
                @"if ! mv -f -- ""$SRC"" ""$DST""; then exit 1; fi",
                @"chmod +x -- ""$DST""",
                cleanup,
                @"rm -f -- ""$0""",
                @"cd ""$(dirname ""$DST"")""",
                @"nohup ""$DST"" >/dev/null 2>&1 &"
            }) + Environment.NewLine;

            await File.WriteAllTextAsync(
                scriptPath,
                script,
                new UTF8Encoding(false));

            try
            {
                File.SetUnixFileMode(
                    scriptPath,
                    UnixFileMode.UserRead |
                    UnixFileMode.UserWrite |
                    UnixFileMode.UserExecute);
            }
            catch { }

            Process.Start(new ProcessStartInfo
            {
                FileName = "/bin/sh",
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { scriptPath }
            });
        }

        await Task.Delay(250);
        Environment.Exit(0);
    }

    private static string Ps(string value) =>
        "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string EscapeShell(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
