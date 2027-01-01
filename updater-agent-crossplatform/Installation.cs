using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

// Shared by the launcher and the agent. State is isolated per installation path.
internal static class Installation
{
    internal sealed record UpdateProgress(string Phase, string Version, long Bytes, long Total, DateTimeOffset UpdatedAt);
    internal static void ReportProgress(string root, string phase, string version = "", long bytes = 0, long total = -1)
    {
        try { WriteAtomic(Path.Combine(root, "progress.json"), JsonSerializer.Serialize(new UpdateProgress(phase, version, bytes, total, DateTimeOffset.UtcNow))); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    internal static UpdateProgress? ReadProgress(string root)
    {
        try { return JsonSerializer.Deserialize<UpdateProgress>(File.ReadAllText(Path.Combine(root, "progress.json"))); }
        catch { return null; }
    }
    internal sealed record InstalledVersion(string Version, long Size, long Modified);
    internal static string? Target()
    {
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            var path = Environment.GetEnvironmentVariable("APPIMAGE");
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) return Canonical(path);
        }
        if (OperatingSystem.IsMacOS())
        {
            var path = Environment.ProcessPath ?? "";
            var index = path.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal);
            if (index >= 0) return Canonical(path[..(index + 4)]);
        }
        return null;
    }
    internal static string Canonical(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full) && !Directory.Exists(full)) return full;
        FileSystemInfo file = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
        return file.ResolveLinkTarget(true)?.FullName ?? full;
    }
    internal static string StateDirectory(string target)
    {
        var basePath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(basePath)) basePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target))).ToLowerInvariant()[..24];
        return Path.Combine(basePath, "Bendemen", "HVMC", "CrossPlatformUpdateAgent", key);
    }
    internal static Version? ParseVersion(string? value) =>
        Version.TryParse(value, out var version) ? new Version(version.Major, version.Minor) : null;
    internal static Version? BundleVersion(string path)
    {
        var document = XDocument.Load(Path.Combine(path, "Contents", "Info.plist"));
        var elements = document.Root?.Element("dict")?.Elements().ToArray() ?? [];
        for (var i = 0; i + 1 < elements.Length; i++)
            if (elements[i].Name == "key" && elements[i].Value == "CFBundleShortVersionString")
                return ParseVersion(elements[i+1].Value);
        return null;
    }
    internal static void RecordVersion(string target, string root, Version version)
    {
        if (!OperatingSystem.IsLinux()) return;
        var file = new FileInfo(target);
        var data = new InstalledVersion(version.ToString(2), file.Length, file.LastWriteTimeUtc.Ticks);
        WriteAtomic(Path.Combine(root, "installed.json"), JsonSerializer.Serialize(data));
    }
    internal static Version? ReadVersion(string target, string root)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) return BundleVersion(target);
            var file = new FileInfo(target);
            var record = JsonSerializer.Deserialize<InstalledVersion>(File.ReadAllText(Path.Combine(root, "installed.json")));
            return record != null && record.Size == file.Length && record.Modified == file.LastWriteTimeUtc.Ticks
                ? ParseVersion(record.Version) : null;
        }
        catch { return null; }
    }
    internal static void WriteAtomic(string path, string value)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp, value); File.Move(tmp, path, true); }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    internal static FileStream OpenLock(string root, string name) =>
        new(Path.Combine(root, name), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
