using System.Diagnostics;

namespace HVMCLauncher.CrossPlatform.Services;

internal static class BackgroundUpdateAgent
{
    // Keep this handle alive until the process exits, including asynchronous
    // Minecraft shutdown. The agent must never replace a running installation.
    private static FileStream? _runningLock;

    internal static bool Start(LauncherLogger log)
    {
        try
        {
            var target = Installation.Target();
            if (target == null) return false;
            if (OperatingSystem.IsMacOS() && target.StartsWith("/Volumes/", StringComparison.Ordinal))
            {
                log.Info("Installeer HVMC eerst in Applications om automatische updates te gebruiken.");
                return false;
            }
            var binary = Path.Combine(AppContext.BaseDirectory, "HVMC.UpdateAgent");
            if (OperatingSystem.IsLinux() && !File.Exists(binary))
            {
                var appDir = Environment.GetEnvironmentVariable("APPDIR");
                if (!string.IsNullOrEmpty(appDir)) binary = Path.Combine(appDir, "usr", "bin", "HVMC.UpdateAgent");
            }
            if (!File.Exists(binary)) return false;
            var root = Installation.StateDirectory(target);
            Directory.CreateDirectory(root);
            try { _runningLock = Installation.OpenLock(root, "launcher.lock"); }
            catch (IOException)
            {
                log.Info("Een andere HVMC-instantie of updater gebruikt deze installatie.");
                return true; // Never fall back to a second updater.
            }
            var version = Installation.ParseVersion(App.AppVersion);
            if (version == null) return true;
            Installation.RecordVersion(target, root, version);
            if (OperatingSystem.IsLinux() &&
                (Path.GetFileName(target).StartsWith("HVMC-chromeos", StringComparison.OrdinalIgnoreCase) ||
                 Environment.GetEnvironmentVariable("HVMC_CHROMEOS") == "1"))
                Installation.WriteAtomic(Path.Combine(root, "chromeos"), "1");
            // Copy the packaged agent out of the transient AppImage mount before
            // starting it, so it remains accessible when the launcher closes.
            var installer = Path.Combine(root, "install-" + Guid.NewGuid().ToString("N"));
            File.Copy(binary, installer);
            File.SetUnixFileMode(installer, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var info = new ProcessStartInfo(installer) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("--install");
            info.ArgumentList.Add("--target");
            info.ArgumentList.Add(target);
            info.Environment.Remove("APPIMAGE");
            info.Environment.Remove("APPDIR");
            var child = Process.Start(info) ?? throw new InvalidOperationException("Agent kon niet starten.");
            _ = Task.Run(async () =>
            {
                using (child)
                {
                    try { await child.WaitForExitAsync(); if (child.ExitCode != 0) log.Error("Update-agent registratie mislukt."); }
                    catch (Exception ex) { log.Error("Update-agent registratie: " + ex.Message); }
                    finally { try { File.Delete(installer); } catch { } }
                }
            });
            return true;
        }
        catch (Exception ex)
        {
            log.Error("Cross-platform update-agent starten mislukt: " + ex.Message);
            return _runningLock != null; // No parallel updater if registration already owns the lock.
        }
    }
}
