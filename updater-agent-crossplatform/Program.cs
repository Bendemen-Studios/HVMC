using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

internal static class Program
{
    private const string Api = "https://accounts.hvmc.nl/v1/launcher/releases/launcher/current";
    private const string Release = "https://github.com/Bendemen-Studios/HVMC/releases/download/";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };
    private static string Target = "", Root = "", LogFile = "";
    private static string? RestartAfterTag;
    private sealed record Approved(Version Version, string Tag, string? PublishedAt, bool AllowDowngrade);

    private static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return 2;
        try
        {
            if (args.Contains("--self-test")) return SelfTest();
            var index = Array.IndexOf(args, "--target");
            if (index < 0 || index + 1 >= args.Length) return 2;
            Target = Installation.Canonical(args[index + 1]);
            if (Target.Any(char.IsControl) || (OperatingSystem.IsMacOS() &&
                 (!Target.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || Target.StartsWith("/Volumes/", StringComparison.Ordinal)))) return 2;
            Root = Installation.StateDirectory(Target);
            Directory.CreateDirectory(Root);
            File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            LogFile = Path.Combine(Root, "agent.log");
            if (args.Contains("--install"))
            {
                InstallStartup();
                return 0;
            }
            using var singleton = TryLock("agent.lock");
            if (singleton is null) return 0;
            Log("Agent gestart voor " + Target);
            while (true)
            {
                try { await CheckAsync(); }
                catch (Exception ex) { Installation.ReportProgress(Root, "error"); Log("Updatecontrole mislukt: " + ex.Message); }
                await Task.Delay(RestartAfterTag == null ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(10));
            }
        }
        catch (Exception ex) { Log("Fatale fout: " + ex.Message); return 1; }
    }

    private static FileStream? TryLock(string name)
    {
        try { return Installation.OpenLock(Root, name); }
        catch (IOException) { return null; }
    }

    private static void InstallStartup()
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("Agentpad onbekend.");
        var stable = Path.Combine(Root, "HVMC.UpdateAgent");
        bool changed = !File.Exists(stable) || !SameFile(self, stable);
        if (changed)
        {
            var temp = stable + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.Copy(self, temp);
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.Move(temp, stable, true);
            }
            finally { TryDelete(temp); }
        }
        var name = "nl.bendemen.hvmc.update-agent." + Path.GetFileName(Root);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var dir = Path.Combine(home, "Library", "LaunchAgents");
                Directory.CreateDirectory(dir);
                var plist = Path.Combine(dir, name + ".plist");
                var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null),
                    new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
                    new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
                        new XElement("key", "Label"), new XElement("string", name),
                        new XElement("key", "ProgramArguments"), new XElement("array", new XElement("string", stable), new XElement("string", "--target"), new XElement("string", Target)),
                        new XElement("key", "RunAtLoad"), new XElement("true"), new XElement("key", "KeepAlive"), new XElement("true"))));
                var oldPlist = Path.Combine(dir, "nl.bendemen.hvmc.update-agent.plist");
                var existed = File.Exists(plist);
                Installation.WriteAtomic(plist, doc.ToString());
                var domain = "gui/" + RunCapture("/usr/bin/id", "-u").Trim();
                if (File.Exists(oldPlist))
                {
                    Run(false, "/bin/launchctl", "bootout", domain, oldPlist);
                    File.Delete(oldPlist);
                }
                if (existed && changed) Run(false, "/bin/launchctl", "bootout", domain, plist);
                if (!Run(false, "/bin/launchctl", "print", domain + "/" + name))
                    Run(true, "/bin/launchctl", "bootstrap", domain, plist);
            }
            else
            {
                var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                var dir = Path.Combine(string.IsNullOrEmpty(config) ? Path.Combine(home, ".config") : config, "systemd", "user");
                Directory.CreateDirectory(dir);
                var unit = name + ".service";
                var data = "[Unit]\nDescription=HVMC update agent\nAfter=network-online.target\n[Service]\nExecStart=" +
                    UnitArg(stable) + " --target " + UnitArg(Target) + "\nRestart=on-failure\nRestartSec=30\n[Install]\nWantedBy=default.target\n";
                Installation.WriteAtomic(Path.Combine(dir, unit), data);
                var oldUnit = Path.Combine(dir, "hvmc-update-agent.service");
                if (File.Exists(oldUnit))
                {
                    Run(true, "systemctl", "--user", "disable", "--now", "hvmc-update-agent.service");
                    File.Delete(oldUnit);
                }
                Run(true, "systemctl", "--user", "daemon-reload");
                Run(true, "systemctl", "--user", "enable", "--now", unit);
                if (changed) Run(true, "systemctl", "--user", "restart", unit);
            }
            Log("Automatisch starten bij aanmelden ingesteld.");
        }
        catch (Exception ex)
        {
            // ChromeOS containers may lack a systemd user session. Keep updating
            // during this login via a per-installation detached agent instead.
            Log("Automatische registratie niet beschikbaar: " + ex.Message);
            Start(stable, "--target", Target).Dispose();
        }
    }

    private static string UnitArg(string s)
    {
        if (s.Any(char.IsControl)) throw new InvalidDataException("Ongeldig pad.");
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%").Replace("$", "$$") + "\"";
    }
    private static bool SameFile(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var first = File.OpenRead(a);
        using var second = File.OpenRead(b);
        return SHA256.HashData(first).SequenceEqual(SHA256.HashData(second));
    }
    private static async Task<Approved?> Selected()
    {
        using var response = await Http.GetAsync(Api + "?check=" + Guid.NewGuid().ToString("N"));
        if (!response.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var version = Installation.ParseVersion(root.GetProperty("version").GetString());
        var tag = root.GetProperty("sourceRef").GetString();
        if (version == null || version < new Version(3,81) || tag != "v" + version.ToString(2)) return null;
        return new(version, tag, root.TryGetProperty("publishedAt", out var date) ? date.GetString() : null,
            root.TryGetProperty("allowDowngrade", out var flag) && flag.ValueKind == JsonValueKind.True);
    }
    private static bool Allowed(Version local, Approved approved) =>
        approved.Version > local || (approved.Version < local && approved.AllowDowngrade);

    private static async Task CheckAsync()
    {
        if (!File.Exists(Target) && !Directory.Exists(Target))
        {
            // Recover a macOS swap interrupted between the two directory moves.
            if (OperatingSystem.IsMacOS() && Directory.Exists(Target + ".previous"))
            {
                using var recovery = TryLock("launcher.lock");
                if (recovery != null && !Directory.Exists(Target) && !IsRunning())
                    Directory.Move(Target + ".previous", Target);
            }
            return;
        }
        Installation.ReportProgress(Root, "checking");
        var local = Installation.ReadVersion(Target, Root);
        if (local == null) { Log("Onbekende geïnstalleerde versie. Start de launcher eenmaal."); return; }
        var approved = await Selected();
        if (approved == null || !Allowed(local, approved)) { RestartAfterTag = null; Installation.ReportProgress(Root, approved == null ? "unavailable" : "idle"); return; }
        if (RestartAfterTag != approved.Tag) RestartAfterTag = null;
        if (IsRunning()) RestartAfterTag = approved.Tag;
        var asset = Asset();
        var staged = Path.Combine(Root, approved.Tag + "-" + asset);
        var retry = staged + ".retry";
        var partial = staged + ".part";
        var applied = staged + ".applied";
        var selectionKey = approved.Tag + "|" + approved.PublishedAt;
        // An incorrectly labelled package must not create another download loop
        // if the newly started launcher reports a different embedded version.
        if (File.Exists(applied) && File.ReadAllText(applied) == selectionKey && DateTime.UtcNow - File.GetLastWriteTimeUtc(applied) < TimeSpan.FromHours(6))
        {
            RestartAfterTag = null;
            Installation.ReportProgress(Root, "error", approved.Tag);
            Log("Herhaalde installatie van dezelfde release uitgesteld.");
            return;
        }
        // Require an official checksum before downloading. A missing platform
        // asset is normal while the platform-specific build is still running.
        var expected = await Checksum(approved.Tag, asset);
        if (expected == null) { RestartAfterTag = null; Installation.ReportProgress(Root, "unavailable", approved.Tag); return; }
        if (!File.Exists(staged) || !await Verified(staged, expected))
        {
            if (File.Exists(retry) && DateTime.UtcNow - File.GetLastWriteTimeUtc(retry) < TimeSpan.FromMinutes(30)) { Installation.ReportProgress(Root, "error", approved.Tag); return; }
            Installation.WriteAtomic(retry, approved.Tag);
            TryDelete(staged); TryDelete(partial);
            try
            {
                using var response = await Http.GetAsync(Release + approved.Tag + "/" + asset, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                long total = response.Content.Headers.ContentLength ?? -1, bytes = 0;
                var clock = Stopwatch.StartNew();
                Installation.ReportProgress(Root, "downloading", approved.Tag, bytes, total);
                await using (var input = await response.Content.ReadAsStreamAsync(timeout.Token))
                await using (var output = File.Create(partial))
                {
                    var buffer = new byte[128 * 1024];
                    int count;
                    while ((count = await input.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                        bytes += count;
                        if (clock.ElapsedMilliseconds >= 250)
                        {
                            Installation.ReportProgress(Root, "downloading", approved.Tag, bytes, total);
                            clock.Restart();
                        }
                    }
                }
                Installation.ReportProgress(Root, "verifying", approved.Tag);
                if (!await Verified(partial, expected)) throw new InvalidDataException("SHA-256-controle mislukt.");
                File.Move(partial, staged, true);
                TryDelete(retry);
            }
            finally { TryDelete(partial); }
        }
        if (IsRunning()) { RestartAfterTag = approved.Tag; Installation.ReportProgress(Root, "pending", approved.Tag); return; }
        // Hold the same lock as the launcher for the whole swap.
        using (var guard = TryLock("launcher.lock"))
        {
            if (guard == null || IsRunning() || Installation.ReadVersion(Target, Root) != local) return;
            if (await Selected() != approved || !await Verified(staged, expected) || IsRunning()) return;
            Installation.ReportProgress(Root, "installing", approved.Tag);
            Apply(staged, approved.Version);
            Installation.WriteAtomic(applied, selectionKey);
            TryDelete(staged);
        }
        var restart = RestartAfterTag == approved.Tag;
        RestartAfterTag = null;
        Installation.ReportProgress(Root, "updated", approved.Tag);
        Log("Update toegepast: " + approved.Tag);
        if (restart && !IsRunning())
        {
            if (OperatingSystem.IsMacOS()) Start("/usr/bin/open", Target).Dispose();
            else if (Chromebook) Start(Target, "--appimage-extract-and-run").Dispose();
            else Start(Target).Dispose();
        }
    }
    private static bool Chromebook => OperatingSystem.IsLinux() && File.Exists(Path.Combine(Root, "chromeos"));
    private static string Asset() => OperatingSystem.IsMacOS()
        ? RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "HVMC-macos-apple-silicon.zip" : "HVMC-macos-intel.zip"
        : RuntimeInformation.ProcessArchitecture == Architecture.X64 ? (Chromebook ? "HVMC-chromeos-x86_64.AppImage" : "HVMC-linux-x86_64.AppImage") : throw new PlatformNotSupportedException("Linux x64 vereist.");
    private static async Task<string?> Checksum(string tag, string asset)
    {
        foreach (var manifest in new[] { asset + ".sha256", "HVMC-SHA256SUMS.txt" })
        {
            using var response = await Http.GetAsync(Release + tag + "/" + manifest);
            if (response.StatusCode == HttpStatusCode.NotFound) continue;
            response.EnsureSuccessStatusCode();
            var value = ParseChecksum(await response.Content.ReadAsStringAsync(), asset);
            if (value != null) return value;
        }
        return null;
    }
    private static string? ParseChecksum(string input, string asset) => input.Split('\n')
        .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        .FirstOrDefault(parts => parts.Length == 2 && parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit) && parts[1].TrimStart('*') == asset)?[0];
    private static async Task<bool> Verified(string path, string checksum)
    {
        if (!File.Exists(path) || new FileInfo(path).Length < 1_000_000) return false;
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).Equals(checksum, StringComparison.OrdinalIgnoreCase);
    }
    private static bool IsRunning()
    {
        // AppImage execution paths are inside a private mount, so check the
        // process name as well as the per-installation lock. Fail safe if unsure.
        foreach (var process in Process.GetProcessesByName("HVMC"))
        {
            using (process)
            {
                try
                {
                    if (OperatingSystem.IsLinux()) return true;
                    if ((process.MainModule?.FileName ?? "").StartsWith(Target + "/Contents/MacOS/", StringComparison.Ordinal)) return true;
                }
                catch { return true; }
            }
        }
        return false;
    }
    private static void Apply(string staged, Version version)
    {
        var parent = Path.GetDirectoryName(Target)!;
        var swap = Path.Combine(parent, ".hvmc-update-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsLinux())
        {
            var backup = Target + ".previous";
            try
            {
                File.Copy(staged, swap);
                using (var stream = File.OpenRead(swap))
                {
                    var header = new byte[11];
                    stream.ReadExactly(header);
                    if (header[0] != 0x7f || header[1] != 'E' || header[2] != 'L' || header[3] != 'F' ||
                        header[8] != 'A' || header[9] != 'I' || header[10] != 2) throw new InvalidDataException("Ongeldige AppImage.");
                }
                File.SetUnixFileMode(swap, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.Copy(Target, backup, true);
                File.Move(swap, Target, true);
                try { Installation.RecordVersion(Target, Root, version); }
                catch { File.Move(backup, Target, true); throw; }
                TryDelete(backup);
            }
            finally { TryDelete(swap); }
        }
        else
        {
            Directory.CreateDirectory(swap);
            var backup = Target + ".previous";
            try
            {
                Run(true, "/usr/bin/ditto", "-x", "-k", staged, swap);
                var apps = Directory.GetDirectories(swap, "*.app", SearchOption.TopDirectoryOnly);
                if (apps.Length != 1 || Installation.BundleVersion(apps[0]) != version ||
                    !File.Exists(Path.Combine(apps[0], "Contents", "MacOS", "HVMC")))
                    throw new InvalidDataException("Ongeldig macOS-pakket of versienummer.");
                if (Directory.Exists(backup)) throw new IOException("Vorige herstelkopie bestaat nog: " + backup);
                Directory.Move(Target, backup);
                try { Directory.Move(apps[0], Target); }
                catch { Directory.Move(backup, Target); throw; }
                try { Directory.Delete(backup, true); } catch { Log("Herstelkopie behouden: " + backup); }
            }
            finally { try { Directory.Delete(swap, true); } catch { } }
        }
    }
    private static Process Start(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        // Do not leak stale AppImage mount variables into new installations.
        info.Environment.Remove("APPIMAGE"); info.Environment.Remove("APPDIR");
        return Process.Start(info) ?? throw new InvalidOperationException(file + " kon niet starten.");
    }
    private static bool Run(bool required, string file, params string[] args)
    {
        using var process = Start(file, args);
        if (!process.WaitForExit(30000)) { process.Kill(); throw new TimeoutException(file); }
        if (required && process.ExitCode != 0) throw new InvalidOperationException(file + " gaf exitcode " + process.ExitCode);
        return process.ExitCode == 0;
    }
    private static string RunCapture(string file, params string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var p = Process.Start(info) ?? throw new InvalidOperationException(file);
        var result = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(5000) || p.ExitCode != 0) throw new InvalidOperationException(file);
        return result;
    }
    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
    private static void Log(string text)
    {
        try
        {
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 2_000_000) File.Move(LogFile, LogFile + ".old", true);
            File.AppendAllText(LogFile, $"[{DateTime.UtcNow:O}] {text}\n");
        }
        catch { }
    }
    private static int SelfTest()
    {
        var current = new Version(3, 100);
        if (Allowed(current, new(new Version(3,99),"v3.99",null,false)) ||
            !Allowed(current, new(new Version(3,99),"v3.99",null,true)) ||
            Allowed(current, new(current,"v3.100",null,true)) ||
            !Allowed(current, new(new Version(3,101),"v3.101",null,false))) return 1;
        var hash = new string('a',64);
        if (ParseChecksum(hash+"  HVMC.AppImage","HVMC.AppImage") != hash ||
            ParseChecksum(hash+"  wrong","HVMC.AppImage") != null) return 1;
        var directory = Path.Combine(Path.GetTempPath(), "hvmc-agent-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Installation.ReportProgress(directory, "downloading", "v3.101", 512, 1024);
            var progress = Installation.ReadProgress(directory);
            if (progress is null || progress.Phase != "downloading" || progress.Version != "v3.101" ||
                progress.Bytes != 512 || progress.Total != 1024) return 1;
            Installation.ReportProgress(directory, "pending", "v3.101");
            if (Installation.ReadProgress(directory)?.Phase != "pending") return 1;
            var target = Path.Combine(directory, "test.AppImage");
            File.WriteAllText(target, "test executable");
            if (OperatingSystem.IsLinux())
            {
                Installation.RecordVersion(target, directory, current);
                if (Installation.ReadVersion(target, directory) != current) return 1;
                File.AppendAllText(target, "new");
                if (Installation.ReadVersion(target, directory) != null) return 1;
            }
            using var guard = Installation.OpenLock(directory, "launcher.lock");
            try { using var other = Installation.OpenLock(directory, "launcher.lock"); return 1; }
            catch (IOException) { }
        }
        finally { Directory.Delete(directory, true); }
        Console.WriteLine("Cross-platform update agent self-test passed.");
        return 0;
    }
}
