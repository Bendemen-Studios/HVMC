using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    private const string Api = "https://accounts.hvmc.nl/v1/launcher/releases/launcher/current";
    private const string Release = "https://github.com/Bendemen-Studios/HVMC/releases/download/";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };
    private static string Target = "";
    private static string Root = "";
    private static string LogFile = "";

    private static async Task<int> Main(string[] args)
    {
        try
        {
            var install = Array.IndexOf(args, "--install");
            var targetIndex = Array.IndexOf(args, "--target");
            var versionIndex = Array.IndexOf(args, "--version");
            if (targetIndex < 0 || targetIndex + 1 >= args.Length) return 2;
            Target = Path.GetFullPath(args[targetIndex + 1]);
            Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Bendemen", "HVMC", "UpdateAgent");
            if (string.IsNullOrWhiteSpace(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)))
                Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Bendemen", "HVMC", "UpdateAgent");
            Directory.CreateDirectory(Root);
            LogFile = Path.Combine(Root, "agent.log");

            if (install >= 0)
            {
                if (versionIndex >= 0 && versionIndex + 1 < args.Length)
                    await File.WriteAllTextAsync(Path.Combine(Root, "local-version.txt"), args[versionIndex + 1]);
                InstallStartup(Target);
                return 0;
            }

            using var mutex = new Mutex(true, "Bendemen.HVMC.CrossPlatform.UpdateAgent", out var owns);
            if (!owns) return 0;
            Log("Agent gestart voor " + Target);
            while (true)
            {
                try { await CheckAsync(); }
                catch (Exception ex) { Log("Updatecontrole mislukt: " + ex); }
                await Task.Delay(TimeSpan.FromMinutes(5));
            }
        }
        catch (Exception ex) { try { Log("Fatale fout: " + ex); } catch { } return 1; }
    }

    private static void InstallStartup(string target)
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("Agentpad onbekend.");
        var stable = Path.Combine(Root, OperatingSystem.IsWindows() ? "HVMC.UpdateAgent.exe" : "HVMC.UpdateAgent");
        if (!Path.GetFullPath(self).Equals(Path.GetFullPath(stable), StringComparison.OrdinalIgnoreCase))
            File.Copy(self, stable, true);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(stable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            var quote = ((char)34).ToString();
            key.SetValue("HVMC Update Agent", $"{quote}{stable}{quote} --target {quote}{target}{quote}");
        }
        else if (OperatingSystem.IsMacOS())
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
            Directory.CreateDirectory(dir);
            var plist = Path.Combine(dir, "nl.bendemen.hvmc.update-agent.plist");
            var xml = $"""<?xml version="1.0" encoding="UTF-8"?><!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd"><plist version="1.0"><dict><key>Label</key><string>nl.bendemen.hvmc.update-agent</string><key>ProgramArguments</key><array><string>{Xml(stable)}</string><string>--target</string><string>{Xml(target)}</string></array><key>RunAtLoad</key><true/><key>KeepAlive</key><true/></dict></plist>""";
            File.WriteAllText(plist, xml);
            Run("launchctl", "load", "-w", plist);
        }
        else if (OperatingSystem.IsLinux())
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "systemd", "user");
            Directory.CreateDirectory(dir);
            var unit = Path.Combine(dir, "hvmc-update-agent.service");
            var quote = ((char)34).ToString();
            File.WriteAllText(unit, $"[Unit]{Environment.NewLine}Description=HVMC background update agent{Environment.NewLine}After=network-online.target{Environment.NewLine}{Environment.NewLine}[Service]{Environment.NewLine}ExecStart={quote}{stable}{quote} --target {quote}{target}{quote}{Environment.NewLine}Restart=always{Environment.NewLine}RestartSec=30{Environment.NewLine}{Environment.NewLine}[Install]{Environment.NewLine}WantedBy=default.target{Environment.NewLine}");
            Run("systemctl", "--user", "daemon-reload");
            Run("systemctl", "--user", "enable", "--now", "hvmc-update-agent.service");
        }
        Log("Automatische start bij aanmelden ingesteld.");
    }

    private static async Task CheckAsync()
    {
        if (!(File.Exists(Target) || (OperatingSystem.IsMacOS() && Directory.Exists(Target)))) { Log("Doelbestand bestaat niet: " + Target); return; }
        using var response = await Http.GetAsync(Api);
        if (!response.IsSuccessStatusCode) { Log($"Release API HTTP {(int)response.StatusCode}"); return; }
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var versionText = root.GetProperty("version").GetString() ?? "";
        var tag = root.GetProperty("sourceRef").GetString() ?? "";
        if (!Version.TryParse(versionText, out var remote) || tag != $"v{remote.Major}.{remote.Minor}")
        { Log("Ongeldige goedgekeurde release."); return; }

        var local = GetLocalVersion();
        var versionComparison = CompareReleaseVersion(remote, local);
        if (versionComparison == 0) return;
        if (versionComparison < 0)
        {
            Log($"Verouderde goedkeuring genegeerd: server v{remote}, lokaal v{local}. Automatische downgrade is geblokkeerd.");
            return;
        }

        var asset = GetAsset();
        var staged = Path.Combine(Root, "HVMC.pending" + Path.GetExtension(asset));
        var marker = staged + ".version";
        if (!File.Exists(staged) || !File.Exists(marker) ||
            (await File.ReadAllTextAsync(marker)).Trim() != remote.ToString(2))
        {
            TryDelete(staged);
            var url = $"{Release}{tag}/{asset}";
            Log($"Download {local} -> {remote}: {asset}");
            using var download = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if (download.StatusCode == HttpStatusCode.NotFound) { Log("Release asset ontbreekt: " + asset); return; }
            download.EnsureSuccessStatusCode();
            await using (var input = await download.Content.ReadAsStreamAsync())
            await using (var output = File.Create(staged)) await input.CopyToAsync(output);
            if (new FileInfo(staged).Length < 1_000_000) throw new InvalidDataException("Releasebestand te klein.");
            await VerifyChecksum(tag, asset, staged);
            await File.WriteAllTextAsync(marker, remote.ToString(2));
            Log($"Versie {remote} gedownload en SHA256 gecontroleerd.");
        }
        if (IsRunning()) { Log("Launcher actief; update wacht tot afsluiten."); return; }
        Apply(staged, asset, remote);
    }

    private static int CompareReleaseVersion(Version left, Version right)
    {
        // Release channels use major.minor versions; ignore file/build metadata.
        var major = left.Major.CompareTo(right.Major);
        return major != 0 ? major : left.Minor.CompareTo(right.Minor);
    }

    private static Version GetLocalVersion()
    {
        if (OperatingSystem.IsWindows())
        {
            var v = FileVersionInfo.GetVersionInfo(Target).FileVersion;
            if (Version.TryParse(v, out var parsed)) return parsed;
        }
        var marker = Path.Combine(Root, "local-version.txt");
        if (File.Exists(marker) && Version.TryParse(File.ReadAllText(marker).Trim(), out var version)) return version;
        return new Version(0, 0);
    }

    private static string GetAsset()
    {
        if (OperatingSystem.IsMacOS())
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "HVMC-macos-apple-silicon.zip" : "HVMC-macos-intel.zip";
        if (OperatingSystem.IsLinux())
            return RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "HVMC-linux-arm64.AppImage" : "HVMC-linux-x86_64.AppImage";
        throw new PlatformNotSupportedException("Dit agentpakket is bedoeld voor macOS en Linux.");
    }

    private static async Task VerifyChecksum(string tag, string asset, string file)
    {
        using var response = await Http.GetAsync($"{Release}{tag}/HVMC-SHA256SUMS.txt");
        response.EnsureSuccessStatusCode();
        var lines = await response.Content.ReadAsStringAsync();
        var row = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(x => x.Length >= 2 && x[^1].TrimStart('*') == asset);
        if (row is null || row[0].Length != 64) throw new InvalidDataException("SHA256 ontbreekt voor " + asset);
        await using var stream = File.OpenRead(file);
        var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream));
        if (!actual.Equals(row[0], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA256-controle mislukt.");
    }

    private static bool IsRunning()
    {
        var name = "HVMC";
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                try {
                    var runningPath = Path.GetFullPath(p.MainModule!.FileName!);
                    if (runningPath.Equals(Target, StringComparison.OrdinalIgnoreCase)) return true;
                    if (OperatingSystem.IsLinux() || (OperatingSystem.IsMacOS() && runningPath.StartsWith(Path.Combine(Target, "Contents", "MacOS") + Path.DirectorySeparatorChar, StringComparison.Ordinal))) return true;
                }
                catch { return true; }
            }
        }
        return false;
    }


    private static void Apply(string staged, string asset, Version version)
    {
        if (OperatingSystem.IsLinux())
        {
            var swap = Target + ".new";
            File.Copy(staged, swap, true);
            File.Move(swap, Target, true);
            File.SetUnixFileMode(Target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else
        {
            var app = Target;
            var extract = Path.Combine(Root, "macos-update");
            if (Directory.Exists(extract)) Directory.Delete(extract, true);
            Directory.CreateDirectory(extract);
            Run("unzip", "-q", staged, "-d", extract);
            var replacement = Directory.GetDirectories(extract, "*.app", SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidDataException("Geen .app in macOS update.");
            var backup = app + ".previous";
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            Directory.Move(app, backup);
            try { Directory.Move(replacement, app); Directory.Delete(backup, true); }
            catch { if (!Directory.Exists(app)) Directory.Move(backup, app); throw; }
        }
        TryDelete(staged); TryDelete(staged + ".version");
        File.WriteAllText(Path.Combine(Root, "local-version.txt"), version.ToString(2));
        Log($"Update naar {version} toegepast. Start HVMC opnieuw.");
    }

    private static void Run(string file, params string[] args)
    {
        var p = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) p.ArgumentList.Add(arg);
        using var process = Process.Start(p) ?? throw new InvalidOperationException(file + " kon niet starten.");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException(file + " gaf exitcode " + process.ExitCode);
    }

    private static string Xml(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
    private static void Log(string s) { try { File.AppendAllText(LogFile, $"[{DateTime.Now:O}] {s}{Environment.NewLine}"); } catch { } }
}