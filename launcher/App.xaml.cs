using System.IO;
using Microsoft.Win32;
using System.Diagnostics;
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

    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        try
        {
            // CI smoke test of the actual published single-file artifact;
            // this mode never touches the user's installation or registry.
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

    private static bool TryAgentVersion(string file, out Version version)
    {
        version = new Version(0, 0);
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length < 1_000_000) return false;
            using var stream = File.OpenRead(file);
            if (stream.ReadByte() != 0x4D || stream.ReadByte() != 0x5A) return false;
            if (!Version.TryParse(FileVersionInfo.GetVersionInfo(file).FileVersion, out var parsed)) return false;
            version = parsed;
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
        try { return Version.TryParse(AppVersion, out var expected) && ExtractBundledAgent(temp, expected); }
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

    private static void EnsureBundledUpdateAgent()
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
            // The updater owns a per-user mutex; starting an extra instance is
            // harmless if another is already active. No elevation is required.
            Process.Start(new ProcessStartInfo
            {
                FileName = InstalledAgent,
                WorkingDirectory = InstallDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "--target", InstalledExe }
            })?.Dispose();
        }
        catch (Exception ex) { LogAgentMigration(ex); }
    }

    private static bool ShowErrorDialog(string title, Exception ex, string? retryText)
    {
        var dialog = new Window
        {
            Title = title,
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
            Text = title,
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
            Text = ex.Message,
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
            Content = "AFSLUITEN",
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
                Content = retryText,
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

