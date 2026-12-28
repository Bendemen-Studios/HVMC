using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    private const string ReleaseEndpoint = "https://accounts.hvmc.nl/v1/launcher/releases/launcher/current";
    private const string ReleaseBase = "https://github.com/Bendemen-Studios/HVMC/releases/download/";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static string Target = "";
    private static string Root = "";
    private static string LogPath = "";
    private static string? RestartAfterTag;

    private static async Task<int> Main(string[] args)
    {
        // This agent replaces a Windows PE executable, not AppImages or macOS bundles.
        if (!OperatingSystem.IsWindows()) return 0;
        try
        {
            var targetArg = Array.FindIndex(args, x => x.Equals("--target", StringComparison.OrdinalIgnoreCase));
            if (targetArg < 0 || targetArg + 1 >= args.Length)
                return 2;

            Target = Path.GetFullPath(args[targetArg + 1]);
            Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bendemen", "HVMC", "UpdateAgent");
            Directory.CreateDirectory(Root);
            LogPath = Path.Combine(Root, "agent.log");

            using var mutex = new Mutex(true, "Local\\Bendemen.HVMC.UpdateAgent", out var ownsMutex);
            if (!ownsMutex) return 0;

            Log($"Update Agent gestart. Doelbestand: {Target}");
            while (true)
            {
                try { await CheckAndStageAsync(); }
                catch (Exception ex) { Log($"Controle mislukt: {ex}"); }
                await Task.Delay(RestartAfterTag is null ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(5));
            }
        }
        catch { return 1; }
    }

    private static async Task VerifyChecksumAsync(string tag, string path)
    {
        using var response = await Http.GetAsync($"{ReleaseBase}{tag}/HVMC-SHA256SUMS.txt");
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Existing approved releases may predate the checksum manifest.
            Log($"Release {tag} heeft geen SHA-256-manifest; bestandsversiecontrole blijft actief.");
            return;
        }
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync();
        var entry = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(parts => parts.Length >= 2 && parts[^1].TrimStart('*') == "HVMC.exe");
        if (entry is null || entry[0].Length != 64 || !entry[0].All(Uri.IsHexDigit))
            throw new InvalidDataException("Ongeldig SHA-256-manifest voor HVMC.exe.");
        await using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        if (!actual.Equals(entry[0], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256-controle van de updater is mislukt.");
    }

    private static async Task CheckAndStageAsync()
    {
        if (!File.Exists(Target))
        {
            Log("HVMC.exe nog niet gevonden; volgende controle probeert opnieuw.");
            return;
        }

        using var response = await Http.GetAsync(ReleaseEndpoint + "?check=" + Guid.NewGuid().ToString("N"));
        if (!response.IsSuccessStatusCode)
        {
            Log($"Releasecontrole HTTP {(int)response.StatusCode}.");
            return;
        }

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var remoteText = root.GetProperty("version").GetString() ?? "";
        var tag = root.GetProperty("sourceRef").GetString() ?? "";
        var publishedAt = root.GetProperty("publishedAt").GetString();
        var allowDowngrade = root.TryGetProperty("allowDowngrade", out var flag) && flag.ValueKind == JsonValueKind.True;
        if (!Version.TryParse(remoteText, out var remote) ||
            !string.Equals(tag, $"v{remote.Major}.{remote.Minor}", StringComparison.Ordinal))
        {
            Log("Accountserver gaf een ongeldige goedgekeurde versie terug.");
            return;
        }

        // v3.80 and earlier read GitHub main/version.txt, ignoring the
        // approved release. Installing them would start an endless update loop.
        if (CompareReleaseVersion(remote, new Version(3, 81)) < 0)
        {
            RestartAfterTag = null;
            Log("Legacy launcher geweigerd: centrale updatecontrole vereist v3.81 of hoger.");
            return;
        }

        var local = ReadExecutableVersion(Target);
        var localText = File.GetLastWriteTimeUtc(Target);
        if (local is null)
        {
            Log("Geïnstalleerde launcher heeft geen leesbare bestandsversie; handmatige reparatie vereist.");
            return;
        }

        var versionComparison = CompareReleaseVersion(remote, local);
        if (versionComparison == 0)
        {
            RestartAfterTag = null;
            Log($"Launcher is actueel ({local}); geen download.");
            TryDelete(Path.Combine(Root, $"HVMC-{remote.Major}.{remote.Minor}.pending.exe"));
            TryDelete(Path.Combine(Root, $"HVMC-{remote.Major}.{remote.Minor}.pending.exe.version"));
            TryDelete(Path.Combine(Root, $"HVMC-{remote.Major}.{remote.Minor}.portable.exe"));
            return;
        }
        if (versionComparison < 0 && !allowDowngrade)
        {
            RestartAfterTag = null;
            Log("Downgrade geweigerd: geen expliciete toestemming.");
            return;
        }
        if (versionComparison < 0)
            Log($"Door beheerder geselecteerde downgrade: v{local} -> v{remote}.");

        // Reopen only when this update was offered while the launcher was in use.
        // Silent maintenance while the launcher is already closed stays silent.
        if (RestartAfterTag != tag) RestartAfterTag = null;
        if (IsTargetRunning()) RestartAfterTag = tag;

        var staged = Path.Combine(Root, $"HVMC-{remote.Major}.{remote.Minor}.pending.exe");
        var marker = staged + ".version";
        if (File.Exists(staged) && File.Exists(marker) &&
            (await File.ReadAllTextAsync(marker)).Trim() == remote.ToString(2) &&
            IsValidExecutable(staged, remote))
        {
            Log($"Versie {remote} staat al klaar.");
        }
        else
        {
            var portable = Path.Combine(Root, $"HVMC-{remote.Major}.{remote.Minor}.portable.exe");
            if (IsValidExecutable(portable, remote))
            {
                File.Copy(portable, staged, true);
                await File.WriteAllTextAsync(marker, remote.ToString(2));
                TryDelete(portable);
                Log($"Reeds gedownloade portable {remote} hergebruikt.");
            }
            else
            {
                var retryMarker = staged + ".retry";
                if (File.Exists(retryMarker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(retryMarker) < TimeSpan.FromMinutes(30))
                {
                    Log($"Download van {tag} tijdelijk uitgesteld na een mislukte poging.");
                    return;
                }
                // Persist across restarts: a broken release or interrupted download
                // must not repeatedly download hundreds of MB on every startup.
                await File.WriteAllTextAsync(retryMarker, tag);
                TryDelete(staged);
                TryDelete(marker);
                var url = $"{ReleaseBase}{tag}/HVMC.exe";
                Log($"Versie {local} -> {remote}: downloaden op de achtergrond.");
                using var download = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                if (download.StatusCode == HttpStatusCode.NotFound)
                {
                    Log($"Releasebestand voor {tag} is nog niet beschikbaar.");
                    return;
                }
                download.EnsureSuccessStatusCode();
                await using (var input = await download.Content.ReadAsStreamAsync())
                await using (var output = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None))
                    await input.CopyToAsync(output);

                if (!IsValidExecutable(staged, remote))
                {
                    TryDelete(staged);
                    throw new InvalidDataException($"Gedownloade launcher is ongeldig of heeft niet versie {remote}.");
                }
                await File.WriteAllTextAsync(marker, remote.ToString(2));
                TryDelete(retryMarker);
                Log($"Versie {remote} volledig gedownload en gecontroleerd.");
            }
        }

        if (IsTargetRunning())
        {
            RestartAfterTag = tag;
            Log("HVMC draait nog; installatie wacht op afsluiten en herstart daarna automatisch.");
            // Do not kill the application or a Minecraft session. While a
            // pending update is ready, check closure promptly rather than
            // waiting another five minutes.
            for (var i = 0; i < 60 && IsTargetRunning(); i++)
                await Task.Delay(TimeSpan.FromSeconds(1));
            if (IsTargetRunning()) return;
        }

        // Reconfirm the selected release after downloading, immediately before replacement.
        using var confirmation = await Http.GetAsync(ReleaseEndpoint + "?check=" + Guid.NewGuid().ToString("N"));
        if (!confirmation.IsSuccessStatusCode) return;
        using var fresh = JsonDocument.Parse(await confirmation.Content.ReadAsStringAsync());
        var selected = fresh.RootElement;
        if (selected.GetProperty("sourceRef").GetString() != tag ||
            selected.GetProperty("publishedAt").GetString() != publishedAt ||
            (versionComparison < 0 && (!selected.TryGetProperty("allowDowngrade", out var freshFlag) || freshFlag.ValueKind != JsonValueKind.True)))
        {
            RestartAfterTag = null;
            Log("Geselecteerde release is gewijzigd; installatie afgebroken.");
            return;
        }
        // Verify even cached/staged files: a version resource alone does not establish integrity.
        try
        {
            await VerifyChecksumAsync(tag, staged);
        }
        catch
        {
            TryDelete(staged);
            TryDelete(marker);
            await File.WriteAllTextAsync(staged + ".retry", tag);
            throw;
        }
        // The installed file may have been replaced by another installer while downloading.
        if (ReadExecutableVersion(Target) != local || File.GetLastWriteTimeUtc(Target) != localText || IsTargetRunning()) return;
        var restart = RestartAfterTag == tag;
        ApplyUpdate(staged, remote);
        RestartAfterTag = null;
        if (restart && !IsTargetRunning())
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Target,
                    WorkingDirectory = Path.GetDirectoryName(Target)!,
                    UseShellExecute = true
                });
                Log("HVMC is na de update automatisch opnieuw gestart.");
            }
            catch (Exception ex)
            {
                // A restart error must not roll back a successful installation.
                Log($"Automatisch herstarten mislukt: {ex.Message}. Start HVMC via de snelkoppeling.");
            }
        }
    }

    private static int CompareReleaseVersion(Version left, Version right)
    {
        // Release channels use major.minor versions; ignore file/build metadata.
        var major = left.Major.CompareTo(right.Major);
        return major != 0 ? major : left.Minor.CompareTo(right.Minor);
    }

    private static Version? ReadExecutableVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.FileMajorPart > 0 && info.FileMinorPart >= 0
                ? new Version(info.FileMajorPart, info.FileMinorPart) : null;
        }
        catch { return null; }
    }

    private static bool IsValidExecutable(string path, Version expected)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 1_000_000) return false;
            using var stream = File.OpenRead(path);
            if (stream.ReadByte() != 0x4D || stream.ReadByte() != 0x5A) return false;
            var version = ReadExecutableVersion(path);
            return version is not null && CompareReleaseVersion(version, expected) == 0;
        }
        catch { return false; }
    }

    private static bool IsTargetRunning()
    {
        var processName = Path.GetFileNameWithoutExtension(Target);
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(Path.GetFullPath(process.MainModule!.FileName!), Target, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch
                {
                    // If Windows denies access to process details, fail safe: do not replace.
                    return true;
                }
            }
        }
        return false;
    }

    private static void ApplyUpdate(string staged, Version version)
    {
        var backup = Target + ".previous";
        var swap = Target + ".new";
        TryDelete(swap);
        File.Copy(staged, swap, true);
        if (!IsValidExecutable(swap, version))
            throw new InvalidDataException("Controle van tijdelijk vervangbestand mislukt.");

        var replaced = false;
        try
        {
            if (File.Exists(backup)) File.Delete(backup);
            // Same-directory atomic replacement: no interval in which the
            // shortcut points to a missing executable.
            File.Replace(swap, Target, backup);
            replaced = true;
            if (!IsValidExecutable(Target, version))
                throw new InvalidDataException("De geplaatste launcher heeft niet de verwachte versie.");
            TryDelete(backup);
            TryDelete(staged);
            TryDelete(staged + ".version");
            Log($"HVMC succesvol bijgewerkt naar {version}.");
        }
        catch
        {
            // If replacement itself failed, leave the original EXE untouched.
            if (replaced && File.Exists(backup))
                File.Replace(backup, Target, null);
            throw;
        }
        finally { TryDelete(swap); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch { }
    }
}

