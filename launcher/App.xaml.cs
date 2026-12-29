using HVMCLauncher.Localization;
using System.IO;
using Microsoft.Win32;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using WpfMessageBox = System.Windows.MessageBox;

namespace HVMCLauncher;

public partial class App : System.Windows.Application
{
    private const string AppName = "HVMC School Launcher";
    private const string Publisher = "Bendemen Studios";

    public static string AppVersion => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Bendemen", "HVMC");

    private static readonly string InstallDir = Path.Combine(Root, "App");
    private static readonly string InstalledExe = Path.Combine(InstallDir, "HVMC.exe");
    private static readonly string InstalledAgent = Path.Combine(InstallDir, "HVMC.UpdateAgent.exe");
    private const string AgentResource = "HVMC.BundledUpdateAgent.exe";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AgentRunValue = "HVMC Update Agent";
    internal static bool UpdateAgentAvailable { get; private set; }
    private FileStream? _instanceLock;

    protected override void OnExit(ExitEventArgs e)
    {
        _instanceLock?.Dispose();
        base.OnExit(e);
    }

    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        try
        {
            // CI smoke test of the actual published single-file artifact;
            // this mode never touches the user's installation or registry.
            if (e.Args.Any(a => string.Equals(a, "--verify-update-gate", StringComparison.OrdinalIgnoreCase)))
            {
                Shutdown(LauncherUpdateGate.SelfTest() ? 0 : 1);
                return;
            }

            if (e.Args.Any(a => string.Equals(a, "--verify-bundled-agent", StringComparison.OrdinalIgnoreCase)))
            {
                Shutdown(VerifyBundledAgent() ? 0 : 1);
                return;
            }

            if (e.Args.Any(a => string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)))
            {
                Uninstall();
                Shutdown();
                return;
            }

            Directory.CreateDirectory(Root);

            var currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
                throw new InvalidOperationException("HVMC kan het huidige uitvoerbare bestand niet vinden.");

            var currentPath = Path.GetFullPath(currentExe);
            var installedPath = Path.GetFullPath(InstalledExe);

            if (!string.Equals(currentPath, installedPath, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(InstallDir);

                // A downloaded portable EXE is an installer only on first run.
                // Never overwrite an existing canonical installation, even with
                // a newer portable version: the account pool may have explicitly
                // selected a downgrade. Only Setup/the update agent replaces it.
                if (!File.Exists(InstalledExe))
                {
                    try { File.Copy(currentPath, InstalledExe, overwrite: false); }
                    catch (IOException) when (File.Exists(InstalledExe)) { }
                }

                // A legacy updater may have already downloaded this exact new
                // release outside App. Do not send it straight back to an old
                // canonical EXE and force another full download.
                await PromoteApprovedPortableAsync(currentPath);
                CreateShortcuts();

                Process.Start(new ProcessStartInfo
                {
                    FileName = InstalledExe,
                    WorkingDirectory = InstallDir,
                    UseShellExecute = true
                });

                Shutdown();
                return;
            }

            // Only one canonical launcher may download/update at a time.
            try
            {
                _instanceLock = new FileStream(Path.Combine(Root, "launcher.instance.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                Shutdown();
                return;
            }

            // Old v3.78 clients download HVMC.exe directly, not the Setup.
            // Bootstrap their persistent updater locally from the trusted bundle
            // before MainWindow chooses between agent and legacy update flows.
            EnsureBundledUpdateAgent();

            // Do not block the first WPF frame on a network release check.
            // MainWindow performs the launcher update check once it is visible.

            // Show the launcher immediately. Registry/shortcut maintenance is
            // non-critical work and must not delay the first visible frame.
            var window = new MainWindow();
            MainWindow = window;
            window.Show();

            _ = Task.Run(() =>
            {
                try { RegisterWindowsApp(); } catch { }
                try { CreateShortcuts(); } catch { }
            });
        }
        catch (Exception ex)
        {
            ShowErrorDialog("HVMC starten mislukt", ex, null);
            Shutdown(1);
        }
    }

    private static async Task PromoteApprovedPortableAsync(string source)
    {
        if (!Version.TryParse(AppVersion, out var candidate) ||
            !TryAgentVersion(InstalledExe, out var installed) ||
            CompareRelease(candidate, installed) <= 0) return;

        string? staged = null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            using var response = await http.GetAsync(
                "https://accounts.hvmc.nl/v1/launcher/releases/launcher/current?check=" + Guid.NewGuid().ToString("N"));
            if (!response.IsSuccessStatusCode) return;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (!Version.TryParse(doc.RootElement.GetProperty("version").GetString(), out var approved) ||
                CompareRelease(approved, candidate) != 0 ||
                doc.RootElement.GetProperty("sourceRef").GetString() != $"v{candidate.Major}.{candidate.Minor}") return;

            // Copy to a separate, verified local candidate. If the installed
            // EXE is in use, the agent can reuse it once the process exits.
            var updateRoot = Path.Combine(Root, "UpdateAgent");
            Directory.CreateDirectory(updateRoot);
            staged = Path.Combine(updateRoot, $"HVMC-portable-{candidate.Major}.{candidate.Minor}-{Guid.NewGuid():N}.exe");
            File.Copy(source, staged);
            if (!TryAgentVersion(staged, out var copied) || CompareRelease(copied, candidate) != 0)
                throw new IOException("Gedownloade launcher heeft een afwijkende versie.");
            var candidatePath = Path.Combine(updateRoot, $"HVMC-{candidate.Major}.{candidate.Minor}.portable.exe");
            File.Move(staged, candidatePath, overwrite: true);
            // Do not race a live update agent. If no one owns the updater
            // mutex, the downloaded approved EXE can be installed immediately.
            using var mutex = new Mutex(false, @"Local\Bendemen.HVMC.UpdateAgent");
            var owned = false;
            try
            {
                try { owned = mutex.WaitOne(0); } catch (AbandonedMutexException) { owned = true; }
                if (owned && !CanonicalLauncherRunning() &&
                    TryAgentVersion(InstalledExe, out var fresh) && CompareRelease(candidate, fresh) > 0)
                {
                    var swap = Path.Combine(InstallDir, $"HVMC-portable-{Guid.NewGuid():N}.new");
                    try
                    {
                        File.Copy(candidatePath, swap);
                        File.Replace(swap, InstalledExe, null);
                        File.Delete(candidatePath);
                    }
                    finally { try { File.Delete(swap); } catch { } }
                }
            }
            finally { if (owned) mutex.ReleaseMutex(); }
        }
        catch (Exception ex) { LogAgentMigration(ex); }
        finally
        {
            if (staged is not null) { try { File.Delete(staged); } catch { } }
            // Even if replacement was blocked by the old process, install
            // the bundled agent so it can consume the verified local copy.
            if (staged is not null) EnsureBundledUpdateAgent();
        }
    }

    private static bool CanonicalLauncherRunning()
    {
        foreach (var process in Process.GetProcessesByName("HVMC"))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId) continue;
                try
                {
                    if (string.Equals(process.MainModule?.FileName, InstalledExe, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { return true; }
            }
        }
        return false;
    }

    private static bool TryAgentVersion(string file, out Version version)
    {
        version = new Version(0, 0);
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length < 1_000_000) return false;
            using var stream = File.OpenRead(file);
            if (stream.ReadByte() != 0x4D || stream.ReadByte() != 0x5A) return false;
            var info = FileVersionInfo.GetVersionInfo(file);
            if (info.FileMajorPart <= 0 || info.FileMinorPart < 0) return false;
            version = new Version(info.FileMajorPart, info.FileMinorPart);
            return true;
        }
        catch { return false; }
    }

    private static int CompareRelease(Version a, Version b)
    {
        var major = a.Major.CompareTo(b.Major);
        return major == 0 ? a.Minor.CompareTo(b.Minor) : major;
    }

    private static bool ExtractBundledAgent(string path, Version expected)
    {
        using var resource = typeof(App).Assembly.GetManifestResourceStream(AgentResource);
        if (resource is null) return false;
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            resource.CopyTo(output);
        return TryAgentVersion(path, out var extracted) && CompareRelease(extracted, expected) == 0;
    }

    private static bool VerifyBundledAgent()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"HVMC-agent-probe-{Guid.NewGuid():N}.exe");
        try
        {
            return Version.TryParse(AppVersion, out var expected) &&
                TryAgentVersion(Environment.ProcessPath!, out var native) &&
                CompareRelease(native, expected) == 0 &&
                CompareRelease(new Version(3, 100), new Version(3, 99)) > 0 &&
                CompareRelease(new Version(3, 100), new Version(3, 100, 0, 0)) == 0 &&
                CompareRelease(new Version(3, 78), new Version(3, 100)) < 0 &&
                ExtractBundledAgent(temp, expected);
        }
        catch { return false; }
        finally { try { File.Delete(temp); } catch { } }
    }

    private static void StopInstalledAgent()
    {
        foreach (var process in Process.GetProcessesByName("HVMC.UpdateAgent"))
        {
            using (process)
            {
                string? processPath;
                try { processPath = process.MainModule?.FileName; }
                catch { continue; } // Another account or an already exited process.
                if (!string.Equals(processPath, InstalledAgent, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    // Stop only this installation's updater, not Minecraft or
                    // another user's processes. The launcher is currently live.
                    process.Kill();
                    if (!process.WaitForExit(5000)) throw new IOException("HVMC Update Agent is nog actief.");
                }
                catch (InvalidOperationException) { } // Already exited.
            }
        }
    }

    private static void LogAgentMigration(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(Root, "launcher.log"), $"[{DateTime.Now:O}] Update Agent migratie: {ex.Message}{Environment.NewLine}"); } catch { }
    }

    internal static bool IsInstalledAgentRunning()
    {
        foreach (var process in Process.GetProcessesByName("HVMC.UpdateAgent"))
        {
            using (process)
            {
                try { if (!process.HasExited && string.Equals(process.MainModule?.FileName, InstalledAgent, StringComparison.OrdinalIgnoreCase)) return true; }
                catch { }
            }
        }
        return false;
    }

    internal static void EnsureBundledUpdateAgent()
    {
        var temp = Path.Combine(InstallDir, $"HVMC-agent-{Guid.NewGuid():N}.new.exe");
        try
        {
            if (!Version.TryParse(AppVersion, out var expected)) return;
            if (!TryAgentVersion(InstalledAgent, out var installed) || CompareRelease(installed, expected) < 0)
            {
                // Dev builds without an embedded agent still use the existing
                // fallback updater. Never remove an existing agent on failure.
                if (ExtractBundledAgent(temp, expected))
                {
                    StopInstalledAgent();
                    File.Move(temp, InstalledAgent, overwrite: true);
                }
            }
        }
        catch (Exception ex) { LogAgentMigration(ex); }
        finally { try { File.Delete(temp); } catch { } }

        // Even if extraction/replacement failed, restart an existing valid
        // updater. If none exists MainWindow uses its regular fallback.
        // Never downgrade an already newer agent during a launcher rollback.
        if (!TryAgentVersion(InstalledAgent, out _)) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            key?.SetValue(AgentRunValue, $"\"{InstalledAgent}\" --target \"{InstalledExe}\"");
        }
        catch (Exception ex) { LogAgentMigration(ex); }

        try
        {
            if (IsInstalledAgentRunning()) { UpdateAgentAvailable = true; return; }
            // The updater owns a per-user mutex; starting an extra instance is
            // harmless if another is already active. No elevation is required.
            using var started = Process.Start(new ProcessStartInfo
            {
                FileName = InstalledAgent,
                WorkingDirectory = InstallDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "--target", InstalledExe }
            });
            UpdateAgentAvailable = started is not null;
        }
        catch (Exception ex) { LogAgentMigration(ex); }
    }

    private static bool ShowErrorDialog(string title, Exception ex, string? retryText)
    {
        var dialog = new Window
        {
            Title = LauncherLanguage.T(title),
            Width = 760,
            Height = 520,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.CanResize,
            Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(247, 244, 236))
        };

        var grid = new Grid { Margin = new Thickness(22) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new System.Windows.Controls.TextBlock
        {
            Text = LauncherLanguage.T(title),
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(39, 36, 30)),
            Margin = new Thickness(0, 0, 0, 12)
        };
        Grid.SetRow(heading, 0);
        grid.Children.Add(heading);

        var details = new System.Windows.Controls.TextBlock
        {
            Text = LauncherLanguage.T(ex.Message),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 15,
            Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(39, 36, 30))
        };

        var scrollViewer = new System.Windows.Controls.ScrollViewer
        {
            Content = details,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = true,
            MaxHeight = 360
        };

        var detailsBorder = new System.Windows.Controls.Border
        {
            BorderBrush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(214, 205, 185)),
            BorderThickness = new Thickness(1),
            Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(255, 253, 248)),
            Padding = new Thickness(12),
            Child = scrollViewer
        };
        Grid.SetRow(detailsBorder, 1);
        grid.Children.Add(detailsBorder);

        var buttonPanel = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        var close = new System.Windows.Controls.Button
        {
            Content = LauncherLanguage.T("AFSLUITEN"),
            Width = 110,
            Height = 40,
            Margin = new Thickness(0, 14, 0, 0),
            IsDefault = true
        };
        close.Click += (_, _) => dialog.Close();
        buttonPanel.Children.Add(close);

        if (!string.IsNullOrWhiteSpace(retryText))
        {
            var retry = new System.Windows.Controls.Button
            {
                Content = LauncherLanguage.T(retryText),
                Width = 190,
                Height = 40,
                Margin = new Thickness(0, 14, 10, 0),
                FontWeight = FontWeights.SemiBold
            };
            retry.Click += (_, _) =>
            {
                dialog.DialogResult = true;
                dialog.Close();
            };
            buttonPanel.Children.Insert(0, retry);
        }

        Grid.SetRow(buttonPanel, 2);
        grid.Children.Add(buttonPanel);

        dialog.Content = grid;
        return dialog.ShowDialog() == true;
    }

    private static void RegisterWindowsApp()
    {
        try
        {
            using var uninstall = Registry.CurrentUser.CreateSubKey(
                @"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\HVMC", true);

            if (uninstall is null) return;

            uninstall.SetValue("DisplayName", AppName);
            uninstall.SetValue("DisplayVersion", AppVersion);
            uninstall.SetValue("Publisher", Publisher);
            uninstall.SetValue("InstallLocation", InstallDir);
            uninstall.SetValue("DisplayIcon", InstalledExe);
            uninstall.SetValue("NoModify", 1, RegistryValueKind.DWord);
            uninstall.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            uninstall.SetValue(
                "UninstallString",
                $"\"{InstalledExe}\" --uninstall");
        }
        catch { }
    }

    private static void Uninstall()
    {
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey, true);
            run?.DeleteValue(AgentRunValue, false);
            StopInstalledAgent();
        }
        catch { }

        try
        {
            var startMenuShortcut = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                "Programs", "HVMC School Launcher",
                "HVMC School Launcher.lnk");

            var desktopShortcut = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "HVMC School Launcher.lnk");

            File.Delete(startMenuShortcut);
            File.Delete(desktopShortcut);
            Directory.Delete(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                    "Programs", "HVMC School Launcher"),
                true);
        }
        catch { }

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(
                @"SoftwareMicrosoftWindowsCurrentVersionUninstallHVMC",
                false);
        }
        catch { }

        try
        {
            if (string.IsNullOrWhiteSpace(Environment.ProcessPath)) return;

            var pid = Environment.ProcessId;
            var script =
                "$pid=" + pid +
                ";$path=" + Ps(InstallDir) +
                ";Start-Sleep -Milliseconds 700;" +
                "while(Get-Process -Id $pid -ErrorAction SilentlyContinue){" +
                    "Start-Sleep -Milliseconds 200" +
                "};" +
                "if(Test-Path -LiteralPath $path){" +
                    "Remove-Item -LiteralPath $path -Recurse -Force" +
                "}";

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList =
                {
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy", "Bypass",
                    "-Command", script
                }
            });
        }
        catch { }
    }

    private static void CreateShortcuts()
    {
        try
        {
            var startMenuDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                "Programs", "HVMC School Launcher");

            Directory.CreateDirectory(startMenuDir);

            WriteShortcut(Path.Combine(
                startMenuDir,
                "HVMC School Launcher.lnk"));

            WriteShortcut(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "HVMC School Launcher.lnk"));
        }
        catch { }
    }

    private static void WriteShortcut(string shortcutPath)
    {
        var target = Ps(InstalledExe);
        var workingDir = Ps(InstallDir);
        var link = Ps(shortcutPath);
        var description = Ps("HVMC School Launcher - Hero's Vault MC");

        var script =
            "$shell=New-Object -ComObject WScript.Shell;" +
            $"$shortcut=$shell.CreateShortcut({link});" +
            $"$shortcut.TargetPath={target};" +
            $"$shortcut.WorkingDirectory={workingDir};" +
            $"$shortcut.Description={description};" +
            $"$shortcut.IconLocation={Ps(InstalledExe + ",0")};" +
            "$shortcut.Save();";

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList =
            {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy", "Bypass",
                "-Command", script
            }
        });

        process?.WaitForExit(5000);
    }

    private static string Ps(string value) =>
        "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

}

