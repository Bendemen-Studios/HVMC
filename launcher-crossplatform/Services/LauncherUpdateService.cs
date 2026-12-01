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

    private sealed record ApprovedRelease(string Version, string SourceRef, string Notes);

    public async Task<bool> CheckAndScheduleAsync(CancellationToken ct = default)
    {
        var currentPath = Environment.ProcessPath;
        if (OperatingSystem.IsLinux() && RuntimeInformation.OSArchitecture == Architecture.X64)
        {
            var appImagePath = Environment.GetEnvironmentVariable("APPIMAGE");
            if (!string.IsNullOrWhiteSpace(appImagePath) && File.Exists(appImagePath)) currentPath = appImagePath;
            else { _log.Info("Automatische Linux x64-update vereist starten via het officiële AppImage; handmatige installatie blijft beschikbaar."); return false; }
        }
        if (string.IsNullOrWhiteSpace(currentPath) || !File.Exists(currentPath))
            return false;

        if (!Version.TryParse(App.AppVersion, out var current))
            return false;

        ApprovedRelease? approved;
        try
        {
            using var response = await _http.GetAsync(ReleaseApi, ct);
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
        if (remote.Major == current.Major && remote.Minor == current.Minor)
            return false;

        var isDowngrade = remote.Major < current.Major ||
            (remote.Major == current.Major && remote.Minor < current.Minor);
        if (isDowngrade)
            _log.Info($"Goedgekeurde downgrade geselecteerd: v{current} -> v{remote}. De launcher wordt na vervanging automatisch opnieuw gestart.");
        else
            _log.Info($"Launcher-update beschikbaar: v{current} -> v{remote}.");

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

            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = File.Create(temp))
            {
                await source.CopyToAsync(target, ct);
                await target.FlushAsync(ct);
            }

            var size = new FileInfo(temp).Length;
            if (size < 1_000_000)
                throw new InvalidOperationException("Nieuwe launcher is te klein of ongeldig.");

            await VerifyReleaseChecksumAsync(tag, asset, temp, ct);

            if (OperatingSystem.IsMacOS())
            {
                await PrepareAndScheduleMacOsUpdateAsync(temp, currentPath, ct);
                return true;
            }

            if (OperatingSystem.IsLinux() && RuntimeInformation.OSArchitecture == Architecture.Arm64)
            {
                var extractDirectory = Path.Combine(HvmcPaths.Root, $"HVMC-arm64-update-{Guid.NewGuid():N}");
                Directory.CreateDirectory(extractDirectory);
                ExtractArchive(temp, extractDirectory);
                var replacement = Directory.GetFiles(extractDirectory, "HVMC", SearchOption.AllDirectories).FirstOrDefault();
                if (replacement is null)
                    throw new InvalidOperationException("De Linux ARM64-release bevat geen HVMC-uitvoerbaar bestand.");
                File.Delete(temp);
                await ScheduleReplacementAsync(replacement, currentPath, extractDirectory);
                return true;
            }

            // Windows and Linux x64 releases publish native executables/AppImages.
            await ScheduleReplacementAsync(temp, currentPath);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            _log.Error($"Launcher-update {tag} mislukt: {ex}");
            return false;
        }
    }

    private static string GetAssetName()
    {
        if (OperatingSystem.IsWindows())
            return "HVMC-windows-x64.exe";

        if (OperatingSystem.IsLinux())
            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? "HVMC-linux-aarch64.tar.gz"
                : "HVMC-linux-x86_64.AppImage";

        if (OperatingSystem.IsMacOS())
            return RuntimeInformation.OSArchitecture == Architecture.Arm64
                ? "HVMC-macos-apple-silicon.dmg"
                : "HVMC-macos-intel.dmg";

        throw new PlatformNotSupportedException("Voor dit platform is geen automatische launcher-update beschikbaar.");
    }

    private static string GetArchiveExtension()
    {
        if (OperatingSystem.IsWindows()) return ".exe";
        if (OperatingSystem.IsMacOS()) return ".dmg";
        if (OperatingSystem.IsLinux() && RuntimeInformation.OSArchitecture == Architecture.Arm64) return ".tar.gz";
        return ".AppImage";
    }

    private async Task VerifyReleaseChecksumAsync(
        string tag, string asset, string filePath, CancellationToken ct)
    {
        var checksumUrl = $"https://github.com/{Repo}/releases/download/{tag}/HVMC-SHA256SUMS.txt";
        using var response = await _http.GetAsync(checksumUrl, ct);
        response.EnsureSuccessStatusCode();

        var lines = await response.Content.ReadAsStringAsync(ct);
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
                $"SRC={EscapeShell(source)}",
                $"DST={EscapeShell(target)}",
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


    private async Task PrepareAndScheduleMacOsUpdateAsync(
        string dmgPath, string currentExecutable, CancellationToken ct)
    {
        var appBundle = new DirectoryInfo(Path.GetDirectoryName(currentExecutable) ?? string.Empty);
        while (appBundle is not null && !appBundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            appBundle = appBundle.Parent;

        if (appBundle is null || !appBundle.Exists)
            throw new InvalidOperationException("De launcher draait niet vanuit een herkenbare .app-bundel. Installeer HVMC eerst vanuit het officiële DMG-bestand.");

        var parent = appBundle.Parent?.FullName
            ?? throw new InvalidOperationException("De map van de macOS-app kon niet worden bepaald.");
        var id = Guid.NewGuid().ToString("N");
        var mountPoint = Path.Combine(HvmcPaths.Root, $"HVMC-mount-{id}");
        var stagedBundle = Path.Combine(HvmcPaths.Root, $".HVMC-update-{id}.app");

        Directory.CreateDirectory(HvmcPaths.Root);
        Directory.CreateDirectory(mountPoint);

        try
        {
            await RunMacProcessAsync("hdiutil",
                new[] { "attach", "-nobrowse", "-readonly", "-mountpoint", mountPoint, dmgPath }, ct);

            var candidates = Directory.GetDirectories(mountPoint, "*.app", SearchOption.TopDirectoryOnly);
            if (candidates.Length != 1)
                throw new InvalidOperationException("Het macOS-DMG-bestand bevat niet precies één HVMC-app.");

            await RunMacProcessAsync("ditto", new[] { candidates[0], stagedBundle }, ct);
            await RunMacProcessAsync("hdiutil", new[] { "detach", mountPoint, "-force" }, ct);
            Directory.Delete(mountPoint, true);
            File.Delete(dmgPath);

            await ScheduleMacOsBundleReplacementAsync(stagedBundle, appBundle.FullName);
        }
        catch
        {
            try { await RunMacProcessAsync("hdiutil", new[] { "detach", mountPoint, "-force" }, CancellationToken.None); } catch { }
            try { if (Directory.Exists(mountPoint)) Directory.Delete(mountPoint, true); } catch { }
            try { if (Directory.Exists(stagedBundle)) Directory.Delete(stagedBundle, true); } catch { }
            throw;
        }
    }

    private static async Task RunMacProcessAsync(string fileName, IEnumerable<string> arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Kon macOS-hulpprogramma {fileName} niet starten.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var error = await stderr;
        _ = await stdout;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{fileName} is mislukt: {error}");
    }

    private async Task ScheduleMacOsBundleReplacementAsync(string sourceBundle, string targetBundle)
    {
        var pid = Environment.ProcessId;
        var id = Guid.NewGuid().ToString("N");
        var scriptPath = Path.Combine(HvmcPaths.Root, $"hvmc-macos-update-{id}.sh");
        var privilegedPath = Path.Combine(HvmcPaths.Root, $"hvmc-macos-replace-{id}.sh");
        var backupBundle = targetBundle + ".update-backup";

        var privilegedScript = string.Join("\n", new[]
        {
            "#!/bin/sh",
            "set -eu",
            $"SRC={EscapeShell(sourceBundle)}",
            $"DST={EscapeShell(targetBundle)}",
            $"BACKUP={EscapeShell(backupBundle)}",
            "case \"$1\" in",
            "  rollback) rm -rf -- \"$DST\"; if [ -e \"$BACKUP\" ]; then mv -- \"$BACKUP\" \"$DST\"; fi ;;",
            "  cleanup) rm -rf -- \"$BACKUP\" ;;",
            "  replace) if [ -e \"$BACKUP\" ]; then rm -rf -- \"$BACKUP\"; fi; mv -- \"$DST\" \"$BACKUP\"; if ! mv -- \"$SRC\" \"$DST\"; then mv -- \"$BACKUP\" \"$DST\"; exit 1; fi ;;",
            "  *) exit 2 ;;",
            "esac"
        }) + "\n";
        await File.WriteAllTextAsync(privilegedPath, privilegedScript, new UTF8Encoding(false));
        File.SetUnixFileMode(privilegedPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        string AppleCommand(string action) =>
            $"do shell script {AppleScriptQuote("/bin/sh " + AppleScriptQuote(privilegedPath) + " " + action)} with administrator privileges";

        var appleReplace = AppleCommand("replace");
        var appleRollback = AppleCommand("rollback");
        var appleCleanup = AppleCommand("cleanup");
        var script = string.Join("\n", new[]
        {
            "#!/bin/sh",
            "set -u",
            $"PID={EscapeShell(pid.ToString())}",
            $"DST={EscapeShell(targetBundle)}",
            $"PRIV={EscapeShell(privilegedPath)}",
            $"APPLE_REPLACE={EscapeShell(appleReplace)}",
            $"APPLE_ROLLBACK={EscapeShell(appleRollback)}",
            $"APPLE_CLEANUP={EscapeShell(appleCleanup)}",
            "sleep 1",
            "deadline=$(( $(date +%s) + 60 ))",
            "while kill -0 \"$PID\" 2>/dev/null && [ \"$(date +%s)\" -lt \"$deadline\" ]; do sleep 0.25; done",
            "if kill -0 \"$PID\" 2>/dev/null; then exit 1; fi",
            "if [ -w \"$(dirname \"$DST\")\" ]; then /bin/sh \"$PRIV\" replace || exit 1; else /usr/bin/osascript -e \"$APPLE_REPLACE\" || exit 1; fi",
            "if ! open -a \"$DST\"; then",
            "  if [ -w \"$(dirname \"$DST\")\" ]; then /bin/sh \"$PRIV\" rollback; else /usr/bin/osascript -e \"$APPLE_ROLLBACK\" >/dev/null 2>&1 || true; fi",
            "  open -a \"$DST\" || true",
            "  exit 1",
            "fi",
            "if [ -w \"$(dirname \"$DST\")\" ]; then /bin/sh \"$PRIV\" cleanup; else /usr/bin/osascript -e \"$APPLE_CLEANUP\" >/dev/null 2>&1 || true; fi",
            "rm -f -- \"$PRIV\" \"$0\""
        }) + "\n";

        await File.WriteAllTextAsync(scriptPath, script, new UTF8Encoding(false));
        File.SetUnixFileMode(scriptPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        Process.Start(new ProcessStartInfo
        {
            FileName = "/bin/sh",
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { scriptPath }
        });

        _log.Info("macOS-update gedownload en checksum-gecontroleerd. Voor een installatie in Programma's kan macOS om beheerdersrechten vragen.");
        await Task.Delay(250);
        Environment.Exit(0);
    }

    private static string AppleScriptQuote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string Ps(string value) =>
        "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string EscapeShell(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}