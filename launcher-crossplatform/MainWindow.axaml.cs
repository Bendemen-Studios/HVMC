using HVMCLauncher.Localization;
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HVMCLauncher.CrossPlatform.Services;

namespace HVMCLauncher.CrossPlatform;

public partial class MainWindow : Window
{
    private readonly LauncherLogger _log = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(180) };
    private readonly AccountPoolClient _accounts;
    private readonly ContentSyncService _content;
    private readonly MinecraftService _minecraft;
    private readonly LauncherUpdateService _updates;
    private Process? _minecraftProcess;
    private bool _playing;
    private bool _updateApplying;
    private bool _managedByAgent;
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Installation.UpdateProgress? _fallbackProgress;
    private bool _blocked;
    private bool _contentUpdateFailed;

    private string _statusSource = "Klaar om te spelen.";
    private string _playSource = "SPELEN";

    private void ApplyLanguage()
    {
        AuthorizationHeading.Text = LauncherLanguage.T("LICENTIE ACTIVEREN");
        AuthorizationHint.Text = LauncherLanguage.T("Plak de licentiecode of activatielink van je beheerder.");
        AuthorizeButton.Content = LauncherLanguage.T("LICENTIE ACTIVEREN");
        ExitButton.Content = LauncherLanguage.T("AFSLUITEN");
        PlayButton.Content = LauncherLanguage.T(_playSource);
        StatusText.Text = LauncherLanguage.T(_statusSource);
        var version = Version.TryParse(App.AppVersion, out var releaseVersion)
            ? $"v{releaseVersion.Major}.{releaseVersion.Minor}" : $"v{App.AppVersion}";
        VersionText.Text = LauncherLanguage.T("Versie:") + " " + version;
    }

    private async void LanguageSwitch_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageSwitch.SelectedIndex < 0) return;
        var language = LanguageSwitch.SelectedIndex == 1 ? "en" : "nl";
        if (!LauncherLanguage.TrySet(language))
        {
            LanguageSwitch.SelectedIndex = LauncherLanguage.IsEnglish ? 1 : 0;
            await ShowErrorAsync("HVMC", "Taal kon niet worden opgeslagen.");
            return;
        }
        ApplyLanguage();
        RefreshUpdateProgress();
    }

    private void SetPlayLabel(string source)
    {
        _playSource = source;
        PlayButton.Content = LauncherLanguage.T(source);
    }

    public MainWindow()
    {
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        HvmcPaths.Ensure();

        _accounts = new AccountPoolClient(_http, _log);
        _accounts.LeaseEnded += leaseId => Dispatcher.UIThread.Post(() =>
        {
            if (_accounts.LeaseId != leaseId) return;
            try
            {
                if (_minecraftProcess is { } process && !process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            catch (Exception ex) { _log.Error($"Minecraft stoppen mislukt: {ex.Message}"); }
            SetStatus("Minecraft is gestopt. Start opnieuw om een account te lenen.");
        });
        _accounts.DeviceBlocked += () => Dispatcher.UIThread.Post(async () => await BlockDeviceAsync());
        _content = new ContentSyncService(_http, _log);
        _minecraft = new MinecraftService(_http, _log);
        _updates = new LauncherUpdateService(_http, _log);

        LanguageSwitch.SelectedIndex = LauncherLanguage.IsEnglish ? 1 : 0;
        LanguageSwitch.SelectionChanged += LanguageSwitch_SelectionChanged;
        ApplyLanguage();

        Opened += async (_, _) => await InitializeAsync();
        Closed += async (_, _) =>
        {
            _progressTimer.Stop();
            try { await StopMinecraftAsync(); } catch { }
            _accounts.Dispose();
            _http.Dispose();
        };
    }


    private async Task InitializeAsync()
    {
        // The launcher must become usable before network maintenance starts.
        PlayButton.IsEnabled = !string.IsNullOrWhiteSpace(_accounts.DeviceToken);
        AuthorizationPanel.IsVisible = string.IsNullOrWhiteSpace(_accounts.DeviceToken);
        SetStatus(AuthorizationPanel.IsVisible
            ? "Activeer eenmalig de licentie voor deze pc."
            : "Klaar om te spelen.");

        // Native packages use the persistent agent, not a second in-app downloader.
        _managedByAgent = BackgroundUpdateAgent.Start(_log);
        _progressTimer.Tick += (_, _) => RefreshUpdateProgress();
        _progressTimer.Start();
        _ = InitializeStartupChecksAsync();
    }

    private void RefreshUpdateProgress()
    {
        var target = _managedByAgent ? Installation.Target() : null;
        var progress = target != null ? Installation.ReadProgress(Installation.StateDirectory(target)) : _fallbackProgress;
        if (progress == null || DateTimeOffset.UtcNow - progress.UpdatedAt > TimeSpan.FromMinutes(20) ||
            progress.Phase is "idle" or "unavailable" or "updated")
        {
            UpdateProgressPanel.IsVisible = false;
            return;
        }
        bool en = LauncherLanguage.IsEnglish;
        string label = progress.Phase switch {
            "checking" => en ? "Checking for updates…" : "Updates controleren…",
            "downloading" => en ? "Downloading update…" : "Update downloaden…",
            "verifying" => en ? "Verifying update…" : "Update controleren…",
            "pending" => en ? "Ready. Close the launcher to install." : "Gereed. Sluit de launcher om te installeren.",
            "installing" => en ? "Installing update…" : "Update installeren…",
            "error" => en ? "Update failed; retry later." : "Update mislukt; later opnieuw proberen.",
            _ => ""
        };
        bool known = progress.Phase == "downloading" && progress.Total > 0;
        var percent = known ? Math.Clamp(progress.Bytes * 100.0 / progress.Total, 0, 100) : 0;
        if (progress.Phase == "downloading")
            label += $" {progress.Bytes / 1048576.0:F1} MB" + (known ? $" / {progress.Total / 1048576.0:F1} MB ({percent:F0}%)" : "");
        UpdateProgressText.Text = (string.IsNullOrEmpty(progress.Version) ? "" : progress.Version + " · ") + label;
        UpdateProgressBar.IsVisible = progress.Phase != "error";
        UpdateProgressBar.IsIndeterminate = !known && progress.Phase != "pending";
        UpdateProgressBar.Value = progress.Phase == "pending" ? 100 : percent;
        UpdateProgressPanel.IsVisible = !string.IsNullOrEmpty(label);
    }

    private async Task InitializeStartupChecksAsync()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_accounts.DeviceToken))
            {
                var authorized = await _accounts.EnsureAuthorizedAsync();
                if (!authorized)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        AuthorizationPanel.IsVisible = true;
                        PlayButton.IsEnabled = false;
                        SetStatus("Activeer eenmalig de licentie voor deze pc.");
                    });
                    return;
                }

                _accounts.StartPcHeartbeat();
                SetStatus("Klaar om te spelen.");
                PlayButton.IsEnabled = true;
            }

            if (!_managedByAgent && ShouldCheckLauncherUpdate())
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                if (_playing || _blocked || !ShouldCheckLauncherUpdate())
                    return;

                try
                {
                    var updated = await _updates.CheckAndScheduleAsync(tryBeginApply: () =>
                    {
                        if (_playing || _blocked) return false;
                        _updateApplying = true;
                        PlayButton.IsEnabled = false;
                        return true;
                    }, progress: p => { _fallbackProgress = p; RefreshUpdateProgress(); });
                    if (!updated && !_playing && !_blocked)
                        SaveLauncherUpdateCheck();
                }
                finally
                {
                    if (_updateApplying)
                    {
                        _updateApplying = false;
                        PlayButton.IsEnabled = !_playing && !_blocked && !AuthorizationPanel.IsVisible;
                    }
                }
            }
        }
        catch (DeviceBlockedException)
        {
            await BlockDeviceAsync();
        }
        catch (Exception ex)
        {
            // Startup maintenance must never make the launcher unusable.
            _log.Error($"Achtergrond-startupcontrole mislukt: {ex}");
            if (!_blocked)
            {
                SetStatus("Klaar om te spelen.");
                PlayButton.IsEnabled = !AuthorizationPanel.IsVisible;
            }
        }
    }

    private static bool ShouldCheckLauncherUpdate()
    {
        // The approved release can intentionally move backwards when an admin
        // selects an older stable version. Check on every start so rollbacks do
        // not wait for the former six-hour update throttle.
        return true;
    }

    private static void SaveLauncherUpdateCheck()
    {
        try
        {
            File.WriteAllText(
                HvmcPaths.LauncherUpdateCheck,
                DateTimeOffset.UtcNow.ToString("O"));
        }
        catch { }
    }

    private async void AuthorizeButton_Click(object? sender, RoutedEventArgs e)
    {
        AuthorizeButton.IsEnabled = false;
        try
        {
            await _accounts.AuthorizeAsync(AuthorizationCodeBox.Text ?? "");
            AuthorizationPanel.IsVisible = false;
            PlayButton.IsEnabled = true;
            _accounts.StartPcHeartbeat();
            SetStatus("PC-licentie geactiveerd. Klaar om te spelen.");
        }
        catch (DeviceBlockedException)
        {
            await BlockDeviceAsync();
        }
        catch (Exception ex)
        {
            SetStatus("Pc-autorisatie mislukt.");
            _log.Error($"Pc-autorisatie mislukt: {ex}");
            await ShowErrorAsync("Pc-autorisatie mislukt", FriendlyError(ex));
        }
        finally
        {
            AuthorizeButton.IsEnabled = true;
        }
    }

    private async void PlayButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_playing || _blocked || _updateApplying) return;

        _playing = true;
        PlayButton.IsEnabled = false;
        ExitButton.IsEnabled = false;

        try
        {
            if (!await StopMinecraftAsync()) throw new InvalidOperationException("Vorige Minecraft-sessie wordt afgesloten...");

            if (!await _accounts.EnsureAuthorizedAsync())
            {
                AuthorizationPanel.IsVisible = true;
                SetStatus("Activeer eenmalig de licentie voor deze pc.");
                return;
            }

            _contentUpdateFailed = false;
            SetStatus("HVMC content synchroniseren...");
            try
            {
                await _content.SyncAsync();
            }
            catch
            {
                _contentUpdateFailed = true;
                throw;
            }

            SetStatus("Minecraft voorbereiden...");
            var lease = await _accounts.AcquireLeaseAsync();

            try
            {
                _accounts.StartLeaseHeartbeat();
                SetStatus($"{lease.AccountName} geselecteerd.");

                var screen = Screens.Primary;
                var width = screen is null ? 1920 : Math.Max(1280, (int)screen.Bounds.Width);
                var height = screen is null ? 1080 : Math.Max(720, (int)screen.Bounds.Height);

                SetStatus("Minecraft starten...");
                _minecraftProcess = await _minecraft.PrepareAndBuildAsync(
                    lease,
                    _content.FabricProfile,
                    _content.MinecraftVersion,
                    width,
                    height);

                if (!_accounts.IsLeaseActive(lease.LeaseId)) throw new LeaseEndedException();
                AttachMinecraftLogging(_minecraftProcess);
                _minecraftProcess.Start();
                _minecraftProcess.BeginOutputReadLine();
                _minecraftProcess.BeginErrorReadLine();

                // Keep the play button visibly disabled while Minecraft is running,
                // so users cannot mistake an active session for another launch action.
                PlayButton.IsEnabled = false;
                SetPlayLabel("MINECRAFT DRAAIT");
                SetStatus("Minecraft draait.");

                await _minecraftProcess.WaitForExitAsync();
                var exitCode = _minecraftProcess.ExitCode;

                await WaitForMinecraftShutdownAsync(_minecraftProcess);

                if (!_accounts.IsLeaseActive(lease.LeaseId)) throw new LeaseEndedException();

                if (exitCode != 0)
                    throw new InvalidOperationException(
                        $"Minecraft is direct afgesloten (exitcode {exitCode}). Bekijk het logbestand: {HvmcPaths.MinecraftLog}");
            }
            finally
            {
                if (await StopMinecraftAsync()) await _accounts.ReleaseLeaseAsync();
                else _accounts.AbandonLease();
            }
        }
        catch (DeviceBlockedException)
        {
            await BlockDeviceAsync();
        }
        catch (LeaseEndedException)
        {
            SetStatus("Minecraft is gestopt. Start opnieuw om een account te lenen.");
        }
        catch (Exception ex)
        {
            _log.Error($"Minecraft starten mislukt: {ex}");
            SetStatus("Minecraft is gestopt of kon niet starten.");
            await ShowErrorAsync(
                "Minecraft starten mislukt",
                FriendlyError(ex),
                allowContentRetry: _contentUpdateFailed);
        }
        finally
        {
            await StopMinecraftAsync();
            _playing = false;

            if (!_blocked)
            {
                SetPlayLabel("SPELEN");
                PlayButton.IsEnabled = !AuthorizationPanel.IsVisible;
                ExitButton.IsEnabled = true;

                if (!AuthorizationPanel.IsVisible &&
                    !_statusSource.StartsWith("Minecraft is gestopt", StringComparison.OrdinalIgnoreCase))
                    SetStatus("Klaar om te spelen.");
            }
        }
    }

    private async Task WaitForMinecraftShutdownAsync(Process process)
    {
        for (var i = 0; i < 20; i++)
        {
            try
            {
                if (process.HasExited)
                    return;
            }
            catch (InvalidOperationException)
            {
                return;
            }

            await Task.Delay(250);
        }
    }

    private void AttachMinecraftLogging(Process process)
    {
        try
        {
            Directory.CreateDirectory(HvmcPaths.Root);
            var writer = new StreamWriter(HvmcPaths.MinecraftLog, false, Encoding.UTF8)
            {
                AutoFlush = true
            };

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                try { writer.WriteLine(e.Data); } catch { }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                try { writer.WriteLine(e.Data); } catch { }
            };
            process.Exited += (_, _) =>
            {
                try { writer.Dispose(); } catch { }
            };
        }
        catch (Exception ex)
        {
            _log.Error($"Minecraft logging kon niet worden gestart: {ex.Message}");
        }
    }

    private async Task<bool> StopMinecraftAsync()
    {
        var process = _minecraftProcess;
        if (process is null) return true;

        var stopped = false;
        try
        {
            if (!process.HasExited)
            {
                SetStatus("Vorige Minecraft-sessie wordt afgesloten...");
                try
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (TimeoutException)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
                }
            }
            stopped = process.HasExited;
        }
        catch (InvalidOperationException) { stopped = true; }
        catch (Exception ex)
        {
            _log.Error($"Minecraft cleanup mislukt: {ex.Message}");
        }
        finally
        {
            if (stopped)
            {
                try { process.Close(); } catch { }
                try { process.Dispose(); } catch { }
                _minecraftProcess = null;
            }
        }
        return stopped;
    }

    private async Task BlockDeviceAsync()
    {
        if (_blocked) return;
        _blocked = true;
        PlayButton.IsEnabled = false;
        ExitButton.IsEnabled = false;

        try { await StopMinecraftAsync(); } catch { }

        SetStatus("Deze pc is geblokkeerd.");
        await ShowErrorAsync(
            "HVMC",
            "Je bent geblokkeerd. Neem contact op met info@bendemen.nl voor meer informatie.");
        Close();
    }

    private async Task ShowErrorAsync(string title, string message, bool allowContentRetry = false)
    {
        var dialog = new Window
        {
            Title = LauncherLanguage.T(title),
            Width = 620,
            Height = allowContentRetry ? 360 : 320,
            MinWidth = 520,
            MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true
        };

        var panel = new StackPanel { Margin = new Avalonia.Thickness(24), Spacing = 18 };
        panel.Children.Add(new TextBlock
        {
            Text = LauncherLanguage.T(message),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 10
        };

        if (allowContentRetry)
        {
            var retry = new Button { Content = LauncherLanguage.T("OPNIEUW DOWNLOADEN"), Width = 190 };
            retry.Click += async (_, _) =>
            {
                dialog.Close();
                await RetryContentDownloadAsync();
            };
            buttons.Children.Add(retry);
        }

        var ok = new Button { Content = "OK", Width = 100 };
        ok.Click += (_, _) => dialog.Close();
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);

        dialog.Content = panel;
        await dialog.ShowDialog(this);
    }

    private async Task RetryContentDownloadAsync()
    {
        PlayButton.IsEnabled = false;
        ExitButton.IsEnabled = false;
        _contentUpdateFailed = false;

        try
        {
            SetStatus("HVMC content opnieuw downloaden...");
            await _content.SyncAsync(forceRedownload: true);
            SetStatus("HVMC content is bijgewerkt. Klaar om te spelen.");
            PlayButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _contentUpdateFailed = true;
            SetStatus("Opnieuw downloaden mislukt.");
            _log.Error($"Content opnieuw downloaden mislukt: {ex}");
            await ShowErrorAsync("Opnieuw downloaden mislukt", FriendlyError(ex), allowContentRetry: true);
        }
        finally
        {
            ExitButton.IsEnabled = true;
            if (!_contentUpdateFailed)
                PlayButton.IsEnabled = true;
        }
    }

    private static string FriendlyError(Exception ex)
    {
        if (ex is HttpRequestException)
            return "De accountserver of downloadserver is niet bereikbaar. Controleer je internetverbinding en probeer het opnieuw.";
        if (ex is TaskCanceledException)
            return "De verbinding duurde te lang. Probeer het opnieuw.";
        if (ex is UnauthorizedAccessException)
            return "HVMC heeft geen toegang tot de benodigde bestanden.";
        if (ex is IOException)
            return "HVMC kon een bestand niet lezen of schrijven. Controleer de bestandsrechten.";
        return string.IsNullOrWhiteSpace(ex.Message)
            ? "Er is een onverwachte fout opgetreden."
            : ex.Message;
    }

    private void ExitButton_Click(object? sender, RoutedEventArgs e) => Close();

    private void SetStatus(string text)
    {
        void Apply() { _statusSource = text; StatusText.Text = LauncherLanguage.T(text); }
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }
}

