using HVMCLauncher.Localization;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.ProcessBuilder;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace HVMCLauncher;

public partial class MainWindow : Window
{
    private sealed class ResilientHttpHandler : DelegatingHandler
    {
        private readonly string _logPath;

        public ResilientHttpHandler(string logPath)
        {
            _logPath = logPath;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Exception? lastException = null;
            var method = request.Method.Method;
            var url = request.RequestUri?.ToString() ?? "<onbekende URL>";

            for (var attempt = 1; attempt <= 4; attempt++)
            {
                try
                {
                    WriteLog($"HTTP download poging {attempt}/4: {method} {url}");
                    var response = await base.SendAsync(request, cancellationToken);
                    WriteLog($"HTTP response poging {attempt}/4: {(int)response.StatusCode} {response.ReasonPhrase} — {method} {url}");

                    if ((int)response.StatusCode >= 500 && attempt < 4)
                    {
                        WriteLog($"HTTP serverfout {(int)response.StatusCode}; opnieuw proberen over {attempt} sec.");
                        response.Dispose();
                        await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                        continue;
                    }

                    return response;
                }
                catch (HttpRequestException ex) when (attempt < 4)
                {
                    lastException = ex;
                    WriteLog($"HTTP exception poging {attempt}/4 — {method} {url}: {ex}");
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
                catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested && attempt < 4)
                {
                    lastException = ex;
                    WriteLog($"HTTP timeout poging {attempt}/4 — {method} {url}: {ex}");
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
            }

            WriteLog($"HTTP download definitief mislukt — {method} {url}: {lastException}");
            throw lastException ?? new HttpRequestException("Minecraft-download mislukt.");
        }

        private void WriteLog(string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
                File.AppendAllText(
                    _logPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
            catch
            {
                // Logging must never break Minecraft downloading.
            }
        }
    }

    private const string PoolApi = "https://accounts.hvmc.nl";
    private string _minecraftVersion = "26.2";
    private string _fabricVersion = "0.19.3";
    private string _fabricProfile = "fabric-loader-0.19.3-26.2";
    private static readonly string LauncherVersion = App.AppVersion;
    private const int MaximumRamMb = 4096;
    private const int PcHeartbeatSeconds = 5;
    private const int LeaseHeartbeatSeconds = 5;

    private readonly string _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bendemen", "HVMC");
    private readonly string _launcherLogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bendemen", "HVMC", "launcher.log");
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly TimeSpan LauncherVersionCheckTimeout = TimeSpan.FromSeconds(10);
    private readonly HttpClient _minecraftHttp = CreateMinecraftHttpClient();
    private string? _clientId;
    private string? _deviceToken;
    private string? _leaseId;
    private CancellationTokenSource? _leaseHeartbeatCts;
    private CancellationTokenSource? _pcHeartbeatCts;
    private bool _contentUpdateFailed;
    private bool _deviceBlocked;
    private bool _playInProgress;
    private bool _launcherUpdateScheduled;
    private bool _launcherVersionReady;
    private bool _versionCheckInProgress;
    private bool _pcAuthorized;
    private bool _startupInProgress;
    private Task<bool>? _startupVersionCheckTask;
    private string _versionGateStatus = "Versie controleren...";
    private string? _requiredLauncherRelease;
    private DateTimeOffset _versionGateStartedAt;
    private Process? _minecraftProcess;
    private readonly System.Windows.Threading.DispatcherTimer _updaterStatusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private bool _fallbackProgressActive;
    private static string L(string nl, string en) => LauncherLanguage.IsEnglish ? en : nl;

    private string _statusSource = "Versie controleren...";
    private string _loadingSource = "Controleren op updates...";
    private string _playSource = "SPELEN";

    private void ApplyLanguage()
    {
        AuthorizationHeading.Text = LauncherLanguage.T("LICENTIE ACTIVEREN");
        AuthorizationHint.Text = LauncherLanguage.T("Plak de licentiecode of activatielink van je beheerder.");
        AuthorizeButton.Content = LauncherLanguage.T("LICENTIE ACTIVEREN");
        ExitButton.Content = LauncherLanguage.T("AFSLUITEN");
        PlayButton.Content = LauncherLanguage.T(_playSource);
        StatusText.Text = LauncherLanguage.T(_statusSource);
        LoadingText.Text = LauncherLanguage.T(_loadingSource);
        RefreshVersionDisplay();
        UpdateCheckButton.Content = LauncherLanguage.IsEnglish ? "Check for updates" : "Updates controleren";
        RefreshUpdaterStatus();
    }

    private void RefreshUpdaterStatus()
    {
        bool progressVisible = false;
        try
        {
            if (!App.IsInstalledAgentRunning())
            {
                UpdaterStatusText.Text = L("Achtergrond-updater niet actief", "Background updater not running");
                return;
            }
            var path = Path.Combine(_root, "UpdateAgent", "status.json");
            if (!File.Exists(path))
            {
                UpdaterStatusText.Text = L("Updater wacht op de eerste controle", "Updater waiting for its first check");
                return;
            }
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var status = doc.RootElement;
            var state = status.GetProperty("state").GetString();
            var approved = status.GetProperty("approvedVersion").GetString() ?? "-";
            var label = state switch
            {
                "checking" => L("Controleren", "Checking"),
                "current" => L("Actueel", "Up to date"),
                "downloading" => L("Downloaden", "Downloading"),
                "verifying" => L("Bestand controleren", "Verifying file"),
                "pending" => L("Klaar; wacht op afsluiten", "Ready; waiting for exit"),
                "installing" => L("Installeren", "Installing"),
                "updated" => L("Bijgewerkt", "Updated"),
                "retry" => L("Nieuwe poging later", "Retry later"),
                "blocked_downgrade" => L("Downgrade geweigerd", "Downgrade blocked"),
                "no_release" => L("Geen goedgekeurde release", "No approved release"),
                "error" => L("Controle mislukt", "Check failed"),
                _ => L("Onbekend", "Unknown")
            };
            var updatedAt = status.GetProperty("updatedAt").GetDateTimeOffset();
            var stale = DateTimeOffset.UtcNow - updatedAt > TimeSpan.FromMinutes(15);
            if (stale) label = L("Laatste status verouderd", "Last status is stale");
            // The running launcher's version is already shown in VersionText.
            // Only display the approved release if its major/minor differs.
            var differentRelease = Version.TryParse(approved, out var approvedRelease) &&
                (!Version.TryParse(App.AppVersion, out var runningRelease) ||
                 approvedRelease.Major != runningRelease.Major ||
                 approvedRelease.Minor != runningRelease.Minor);
            UpdaterStatusText.Text = differentRelease
                ? $"{L("Goedgekeurd", "Approved")}: v{approvedRelease!.Major}.{approvedRelease.Minor} · {label}"
                : label;
            if (!_fallbackProgressActive && !_playInProgress && !stale &&
                _requiredLauncherRelease is not null && approved == _requiredLauncherRelease &&
                state is "downloading" or "verifying" or "pending" or "installing")
            {
                long? total = status.TryGetProperty("totalBytes", out var totalField) &&
                    totalField.ValueKind == JsonValueKind.Number && totalField.TryGetInt64(out var length) && length > 0 ? length : null;
                long received = status.TryGetProperty("downloadedBytes", out var bytesField) &&
                    bytesField.ValueKind == JsonValueKind.Number && bytesField.TryGetInt64(out var bytes) ? Math.Max(0, bytes) : 0;
                SetLauncherUpdateProgress(state, received, total);
                progressVisible = true;
            }
            // Only close an idle, authorized homepage for the exact freshly
            // approved, staged release. The agent reconfirms it before replacing
            // the executable and restarts the launcher; never interrupt gameplay.
            if (state == "pending" && !_launcherVersionReady && !_versionCheckInProgress &&
                !_startupInProgress && !_playInProgress && !_launcherUpdateScheduled &&
                !_deviceBlocked && _pcAuthorized && _leaseId is null && _minecraftProcess is null &&
                !AuthorizationPanel.IsVisible && ExitButton.IsEnabled &&
                _requiredLauncherRelease is not null && approved == _requiredLauncherRelease &&
                status.GetProperty("updatedAt").GetDateTimeOffset() >= _versionGateStartedAt)
            {
                var staged = Path.Combine(_root, "UpdateAgent", $"HVMC-{approved}.pending.exe");
                if (File.Exists(staged) && File.Exists(staged + ".version") &&
                    File.ReadAllText(staged + ".version").Trim() == approved)
                {
                    _launcherUpdateScheduled = true;
                    RefreshPlayAvailability();
                    UpdateCheckButton.IsEnabled = false;
                    SetStatus("Update gereed. Launcher wordt opnieuw gestart...");
                    Close();
                }
            }
        }
        catch { UpdaterStatusText.Text = L("Updaterstatus nog niet beschikbaar", "Updater status not available yet"); }
        finally
        {
            if (!progressVisible && !_fallbackProgressActive)
                LauncherUpdateProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void SetLauncherUpdateProgress(string state, long received = 0, long? total = null)
    {
        LauncherUpdateProgressPanel.Visibility = Visibility.Visible;
        if (state == "downloading")
        {
            var percent = LauncherUpdateGate.DownloadPercentage(received, total);
            LauncherUpdateProgress.IsIndeterminate = percent is null;
            if (LauncherUpdateProgress.IsIndeterminate)
            {
                LauncherUpdateProgressText.Text = $"{L("Downloaden", "Downloading")} · {received / 1048576d:0.0} MB";
            }
            else
            {
                LauncherUpdateProgress.Value = percent!.Value;
                LauncherUpdateProgressText.Text = $"{percent.Value:0}% · {received / 1048576d:0.0} / {total!.Value / 1048576d:0.0} MB";
            }
        }
        else
        {
            // Verification and installation do not expose measurable byte totals.
            LauncherUpdateProgress.IsIndeterminate = state != "pending";
            if (state == "pending") LauncherUpdateProgress.Value = 100;
            LauncherUpdateProgressText.Text = state switch
            {
                "verifying" => L("Download voltooid · bestand controleren", "Download complete · verifying file"),
                "pending" => L("100% · update gereed, wacht op afsluiten", "100% · update ready, waiting for exit"),
                "installing" => L("Update installeren...", "Installing update..."),
                _ => L("Update voorbereiden...", "Preparing update...")
            };
        }
    }

    private async void UpdateCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_playInProgress || _launcherUpdateScheduled || _versionCheckInProgress || _startupInProgress) return;
        if (!_pcAuthorized && !string.IsNullOrWhiteSpace(_deviceToken))
            await InitializeStartupChecksAsync();
        else
            await RunVersionGateAsync();
        RefreshUpdaterStatus();
    }

    private bool CanPlay() => _pcAuthorized && _launcherVersionReady &&
        !_versionCheckInProgress && !_startupInProgress && !_playInProgress &&
        !_deviceBlocked && !_launcherUpdateScheduled && !AuthorizationPanel.IsVisible &&
        !LoadingOverlay.IsVisible;

    private void RefreshPlayAvailability() => PlayButton.IsEnabled = CanPlay();

    private void RequestAgentCheck()
    {
        var dir = Path.Combine(_root, "UpdateAgent");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "check-now.request"), "");
    }

    private async Task<bool> RunVersionGateAsync()
    {
        if (_versionCheckInProgress)
            return _startupVersionCheckTask is not null && await _startupVersionCheckTask;
        _versionCheckInProgress = true;
        _launcherVersionReady = false;
        _requiredLauncherRelease = null;
        _versionGateStartedAt = DateTimeOffset.UtcNow;
        _versionGateStatus = "Versie controleren...";
        UpdateCheckButton.IsEnabled = false;
        RefreshPlayAvailability();
        if (!AuthorizationPanel.IsVisible) SetStatus(_versionGateStatus);
        try
        {
            _startupVersionCheckTask = VerifyApprovedLauncherAsync();
            _launcherVersionReady = await _startupVersionCheckTask;
            return _launcherVersionReady;
        }
        finally
        {
            _versionCheckInProgress = false;
            UpdateCheckButton.IsEnabled = !_launcherUpdateScheduled;
            RefreshPlayAvailability();
            if (!AuthorizationPanel.IsVisible && !_deviceBlocked && !_launcherUpdateScheduled)
                SetStatus(_launcherVersionReady && _pcAuthorized ? "Klaar om te spelen." : _versionGateStatus);
        }
    }

    private async Task<bool> VerifyApprovedLauncherAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(LauncherVersionCheckTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"{PoolApi}/v1/launcher/releases/launcher/current?check={Guid.NewGuid():N}");
            request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };
            using var response = await _http.SendAsync(request, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            var release = document.RootElement;
            var decision = LauncherUpdateGate.Evaluate(LauncherVersion,
                release.GetProperty("version").GetString(),
                release.GetProperty("sourceRef").GetString(),
                release.TryGetProperty("allowDowngrade", out var flag) && flag.ValueKind == JsonValueKind.True);
            if (decision == LauncherUpdateGate.Decision.Invalid)
                throw new InvalidOperationException("Ongeldige of niet-ondersteunde goedgekeurde versie.");

            // Refresh the background agent immediately instead of waiting for its normal polling interval.
            try
            {
                if (!App.IsInstalledAgentRunning()) App.EnsureBundledUpdateAgent();
                if (App.IsInstalledAgentRunning()) RequestAgentCheck();
            }
            catch (Exception ex) { WriteLauncherLog($"Updater starten/verzoeken mislukt: {ex.Message}"); }

            if (decision == LauncherUpdateGate.Decision.Ready)
            {
                _versionGateStatus = "Launcherversie gecontroleerd.";
                return true;
            }

            _requiredLauncherRelease = Version.Parse(release.GetProperty("version").GetString()!).ToString(2);
            if (decision == LauncherUpdateGate.Decision.DowngradeBlocked)
            {
                _versionGateStatus = L("Downgrade geweigerd. Vraag de beheerder om de gekozen versie af te dwingen.", "Downgrade blocked. Ask your administrator to enforce the selected version.");
                return false;
            }
            _versionGateStatus = "Update vereist. Wacht tot de updater klaar is en de launcher opnieuw start.";
            if (!AuthorizationPanel.IsVisible) SetStatus(_versionGateStatus);
            if (!App.IsInstalledAgentRunning())
            {
                // Older installations retain the existing safe download/replacement flow.
                if (!await CheckForLauncherUpdateAsync())
                    _versionGateStatus = "Update vereist. Klik op Updates controleren om opnieuw te proberen.";
            }
            return false;
        }
        catch (Exception ex)
        {
            WriteLauncherLog($"Verplichte launcherversiecontrole mislukt: {ex.Message}");
            _versionGateStatus = "Versiecontrole mislukt. Controleer je internetverbinding en klik op Updates controleren.";
            return false;
        }
    }

    private void LanguageSwitch_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageSwitch.SelectedIndex < 0) return;
        var language = LanguageSwitch.SelectedIndex == 1 ? "en" : "nl";
        if (!LauncherLanguage.TrySet(language))
        {
            LanguageSwitch.SelectedIndex = LauncherLanguage.IsEnglish ? 1 : 0;
            System.Windows.MessageBox.Show(this, LauncherLanguage.T("Taal kon niet worden opgeslagen."), "HVMC");
            return;
        }
        ApplyLanguage();
    }

    private void SetPlayLabel(string source)
    {
        _playSource = source;
        PlayButton.Content = LauncherLanguage.T(source);
    }

    public MainWindow()
    {
        InitializeComponent();

        // The release workflow uses major.minor versions (for example 3.57).
        // App.AppVersion is the assembly version (for example 3.57.0), so show
        // the actual release number without the implicit .0 build component.
        LanguageSwitch.SelectedIndex = LauncherLanguage.IsEnglish ? 1 : 0;
        LanguageSwitch.SelectionChanged += LanguageSwitch_SelectionChanged;
        ApplyLanguage();

        Directory.CreateDirectory(_root);
        WriteLauncherLog("Launcher gestart.");
        Loaded += MainWindow_Loaded;
        _updaterStatusTimer.Tick += (_, _) => RefreshUpdaterStatus();
        _updaterStatusTimer.Start();
        Closed += (_, _) =>
        {
            _updaterStatusTimer.Stop();
            _leaseHeartbeatCts?.Cancel();
            _pcHeartbeatCts?.Cancel();
            _http.Dispose();
            _minecraftHttp.Dispose();
        };
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        // Never make the first visible launcher frame wait for network traffic.
        // The launcher can safely open immediately; PlayButton performs the
        // authoritative authorization check again before Minecraft starts.
        _clientId = GetStableClientId();
        _deviceToken = GetDeviceToken();

        ExitButton.IsEnabled = true;
        HideLoading();

        if (string.IsNullOrWhiteSpace(_deviceToken))
        {
            AuthorizationPanel.Visibility = Visibility.Visible;
            PlayButton.IsEnabled = false;
            SetStatus("Activeer eenmalig de licentie voor deze pc.");
        }
        else
        {
            AuthorizationPanel.Visibility = Visibility.Collapsed;
            PlayButton.IsEnabled = false;
            SetStatus("Versie controleren...");
        }

        WriteLauncherLog($"Launcher versie {LauncherVersion}, Minecraft {_minecraftVersion}, Fabric {_fabricVersion}.");

        // Start all network checks after the first frame is visible.
        // Keep the homepage responsive while the authoritative release and
        // authorization checks run. Play remains disabled until both succeed.
        _ = InitializeStartupChecksAsync();
    }

    private async Task InitializeStartupChecksAsync()
    {
        if (_startupInProgress) return;
        _startupInProgress = true;
        RefreshPlayAvailability();
        var versionCheck = RunVersionGateAsync();
        try
        {
            if (!string.IsNullOrWhiteSpace(_deviceToken))
            {
                _pcAuthorized = await EnsurePcAuthorizedAsync();
                if (_pcAuthorized)
                {
                    await SendPcHeartbeatAsync();
                    StartPcHeartbeat();
                }
            }
        }
        catch (DeviceBlockedException)
        {
            _pcAuthorized = false;
            await HandleDeviceBlockedAsync();
        }
        catch (Exception ex)
        {
            _pcAuthorized = false;
            WriteLauncherLog($"Achtergrond-startupcontrole mislukt: {ex.Message}");
        }
        finally
        {
            await versionCheck;
            _startupInProgress = false;
            RefreshPlayAvailability();
            if (!AuthorizationPanel.IsVisible && !_deviceBlocked && !_launcherUpdateScheduled)
                SetStatus(!_launcherVersionReady ? _versionGateStatus :
                    _pcAuthorized ? "Klaar om te spelen." : "Pc-autorisatie mislukt. Klik op Updates controleren om opnieuw te proberen.");
        }
    }

    private async Task<bool> EnsurePcAuthorizedAsync()
    {
        if (string.IsNullOrWhiteSpace(_clientId)) return false;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{PoolApi}/v1/launcher/pc/status?clientId={Uri.EscapeDataString(_clientId)}");
        if (!string.IsNullOrWhiteSpace(_deviceToken)) request.Headers.Add("x-hvmc-device-token", _deviceToken);
        using var response = await _http.SendAsync(request);
        var json = await response.Content.ReadAsStringAsync();
        if (response.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(_deviceToken)) return true;
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden) throw new DeviceBlockedException();
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound && response.StatusCode != System.Net.HttpStatusCode.Unauthorized && response.StatusCode != System.Net.HttpStatusCode.Forbidden) throw new InvalidOperationException(GetError(json));
        AuthorizationPanel.Visibility = Visibility.Visible;
        AuthorizationCodeBox.Focus();
        SetStatus("Activeer eenmalig de licentie voor deze pc.");
        return false;
    }

    private async void AuthorizeButton_Click(object sender, RoutedEventArgs e)
    {
        AuthorizeButton.IsEnabled = false;
        try
        {
            var code = AuthorizationCodeBox.Text.Trim();
            if (Uri.TryCreate(code, UriKind.Absolute, out var activationUri) &&
                activationUri.Scheme == Uri.UriSchemeHttps && activationUri.IsDefaultPort &&
                activationUri.Host.Equals("accounts.hvmc.nl", StringComparison.OrdinalIgnoreCase) &&
                activationUri.AbsolutePath.Equals("/activate.html", StringComparison.Ordinal))
                code = activationUri.Fragment.TrimStart('#');
            code = code.ToUpperInvariant();
            if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9]{10}$")) throw new InvalidOperationException("Vul de 10-karakter HVMC licentiecode of activatielink in.");
            _clientId ??= GetStableClientId();
            var name = Environment.MachineName;
            using var content = new StringContent(JsonSerializer.Serialize(new { clientId = _clientId, code, name }), Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync($"{PoolApi}/v1/launcher/pc/register", content);
            var json = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException(GetError(json));
            var result = JsonSerializer.Deserialize<PcRegistrationResponse>(json, JsonOptions) ?? throw new InvalidOperationException("Ongeldige pc-autorisatie-response.");
            if (string.IsNullOrWhiteSpace(result.DeviceToken)) throw new InvalidOperationException("De server gaf geen pc-token terug.");
            var deviceToken = result.DeviceToken?.Trim();
            if (!IsValidHeaderValue(deviceToken)) throw new InvalidOperationException("De accountserver gaf een ongeldige pc-token terug.");
            _deviceToken = deviceToken;
            SaveDeviceToken(deviceToken!);
            AuthorizationPanel.Visibility = Visibility.Collapsed;
            await SendPcHeartbeatAsync();
            StartPcHeartbeat();
            _pcAuthorized = true;

            // Registration does not bypass the update requirement.
            await RunVersionGateAsync();
            RefreshPlayAvailability();
        }
        catch (Exception ex) { _pcAuthorized = false; RefreshPlayAvailability(); SetStatus("Pc-autorisatie mislukt."); ShowError("Pc-autorisatie mislukt", ex); }
        finally { AuthorizeButton.IsEnabled = true; }
    }

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanPlay()) return;

        // A release may have been approved while the homepage was open.
        // Lock Play immediately and revalidate before acquiring any Minecraft account.
        if (!await RunVersionGateAsync() || !CanPlay()) return;

        _playInProgress = true;
        PlayButton.IsEnabled = false;
        ExitButton.IsEnabled = false;
        try
        {
            // Never allow a second launch while the previous Minecraft process
            // is still attached to the launcher. Process.HasExited only reflects
            // the associated process, so we explicitly close/dispose the handle
            // before creating a fresh CmlLib process.
            await EnsurePreviousMinecraftProcessStoppedAsync();

            _pcAuthorized = await EnsurePcAuthorizedAsync();
            if (!_pcAuthorized) { ExitButton.IsEnabled = true; return; }
            var minecraftPath = new MinecraftPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft"));
            _contentUpdateFailed = false;
            SetStatus("HVMC content synchroniseren...");
            WriteLauncherLog("HVMC content-updater starten.");
            await RunUpdaterAsync();
            LoadModpackRuntimeState();
            WriteLauncherLog("HVMC content-updater voltooid.");
            SetStatus("Minecraft voorbereiden...");
            WriteLauncherLog("Minecraft-bestanden controleren/downloaden.");
            var minecraftLauncher = new MinecraftLauncher(
                MinecraftLauncherParameters.CreateDefault(minecraftPath, _minecraftHttp));
            await InstallMinecraftWithRetryAsync(minecraftLauncher);
            _clientId ??= GetStableClientId();
            _deviceToken ??= GetDeviceToken();
            if (string.IsNullOrWhiteSpace(_deviceToken)) throw new InvalidOperationException("Deze pc is niet geautoriseerd.");
            SetStatus("Vrij Minecraft-account zoeken...");
            var lease = await AcquireLeaseAsync(_clientId, _deviceToken);
            _leaseId = lease.LeaseId;
            SetStatus($"{lease.AccountName} geselecteerd.");
            var session = new MSession { Username = lease.Username, AccessToken = lease.MinecraftAccessToken, UUID = lease.Uuid, Xuid = lease.Xuid ?? string.Empty };
            var display = Forms.Screen.PrimaryScreen?.Bounds;
            var width = display?.Width ?? 1920;
            var height = display?.Height ?? 1080;
            var fabricProfile = _fabricProfile;
            var fabricProfilePath = Path.Combine(minecraftPath.BasePath, "versions", fabricProfile, $"{fabricProfile}.json");
            if (!File.Exists(fabricProfilePath)) throw new InvalidOperationException($"Gebundelde Fabric ontbreekt: {fabricProfilePath}");
            SetStatus($"Fabric {_fabricVersion} / Minecraft {_minecraftVersion} controleren...");
            var process = await minecraftLauncher.InstallAndBuildProcessAsync(fabricProfile, new MLaunchOption
            {
                Session = session,
                MaximumRamMb = MaximumRamMb,
                GameLauncherName = "HVMC School Launcher",
                FullScreen = true,
                ScreenWidth = width,
                ScreenHeight = height
            });
            _minecraftProcess = process;
            var launchLogPath = Path.Combine(_root, "minecraft-launch.log");
            Directory.CreateDirectory(_root);
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
            process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
            process.EnableRaisingEvents = true;

            using var launchLog = new StreamWriter(launchLogPath, append: false, Encoding.UTF8);
            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                    try { launchLog.WriteLine(args.Data); launchLog.Flush(); } catch { }
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                    try { launchLog.WriteLine(args.Data); launchLog.Flush(); } catch { }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            HideLoading();

            // Minecraft is now actually running. Keep the play button visibly
            // disabled so users cannot mistake an active session for another
            // launch action.
            SetPlayLabel("MINECRAFT DRAAIT");
            PlayButton.IsEnabled = false;
            SetStatus("Minecraft draait.");
            await SendLeaseHeartbeatAsync(_clientId, _deviceToken, _leaseId);
            StartLeaseHeartbeat(_clientId, _deviceToken, _leaseId);
            await process.WaitForExitAsync();
            var exitCode = process.ExitCode;

            await WaitForMinecraftShutdownAsync(process);

            if (exitCode != 0)
                throw new InvalidOperationException(
                    $"Minecraft is direct afgesloten (exitcode {exitCode}). Bekijk het logbestand: {launchLogPath}");

            process.Close();
            _minecraftProcess = null;
        }
        catch (DeviceBlockedException)
        {
            await HandleDeviceBlockedAsync();
        }
        catch (Exception ex)
        {
            WriteLauncherLog($"Fout tijdens Minecraft-start: {ex}");
            if (!_deviceBlocked)
            {
                SetStatus("Minecraft is gestopt of kon niet starten.");
                ShowError("Minecraft starten mislukt", ex);
            }
        }
        finally
        {
            HideLoading();
            // Minecraft has returned to the launcher (normally or after a crash).
            // Always stop the heartbeat, release the account and dispose the
            // Process object before allowing another launch.
            _leaseHeartbeatCts?.Cancel();
            await ReleaseLeaseSafeAsync();
            await EnsurePreviousMinecraftProcessStoppedAsync();
            _playInProgress = false;
            SetPlayLabel("SPELEN");
            RefreshPlayAvailability();
            ExitButton.IsEnabled = true;
            // Do not overwrite an error status with "Klaar om te spelen".
            if (CanPlay()
                && !_statusSource.StartsWith("Minecraft is gestopt", StringComparison.OrdinalIgnoreCase))
                SetStatus("Klaar om te spelen.");
        }
    }

    private async Task EnsurePreviousMinecraftProcessStoppedAsync()
    {
        var process = _minecraftProcess;
        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
            {
                SetStatus("Vorige Minecraft-sessie wordt afgesloten...");
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
        catch (TimeoutException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { }

            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { }
        }
        catch (InvalidOperationException)
        {
            // The Process object is no longer associated with a live process.
        }
        catch { }
        finally
        {
            try { process.Close(); } catch { }
            if (ReferenceEquals(_minecraftProcess, process))
                _minecraftProcess = null;
        }
    }

    private static async Task WaitForMinecraftShutdownAsync(Process process)
    {
        // HasExited/WaitForExit only tracks the associated process, not its
        // descendants. Give the Java process tree a small grace period to settle
        // before the launcher becomes launchable again.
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

    private async Task InstallMinecraftWithRetryAsync(MinecraftLauncher launcher)
    {
        Exception? lastException = null;
        var logPath = Path.Combine(_root, "minecraft-download.log");

        WriteMinecraftDownloadLog($"=== Minecraft download/install gestart: {_minecraftVersion} ===");

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                SetLoadingText(attempt == 1
                    ? "Minecraft-bestanden controleren..."
                    : $"Minecraft-download opnieuw proberen ({attempt}/3)...");
                SetStatus(attempt == 1
                    ? "Minecraft voorbereiden..."
                    : $"Minecraft-download opnieuw proberen ({attempt}/3)...");

                WriteMinecraftDownloadLog($"InstallAsync poging {attempt}/3 gestart.");
                await launcher.InstallAsync(_minecraftVersion);
                WriteMinecraftDownloadLog($"InstallAsync poging {attempt}/3 succesvol afgerond.");
                WriteLauncherLog("Minecraft-bestanden zijn succesvol gecontroleerd/gedownload.");
                return;
            }
            catch (Exception ex)
            {
                lastException = ex;
                WriteMinecraftDownloadLog($"InstallAsync poging {attempt}/3 mislukt.");
                WriteMinecraftDownloadLog($"Exception: {ex}");
                WriteMinecraftDownloadLog($"Base exception: {ex.GetBaseException()}");

                if (attempt < 3)
                {
                    WriteMinecraftDownloadLog($"Nieuwe volledige installatiepoging over {attempt * 2} seconden.");
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
                }
            }
        }

        WriteMinecraftDownloadLog("=== Minecraft download/install definitief mislukt ===");
        WriteLauncherLog($"Minecraft-download definitief mislukt. Zie {logPath}");

        throw new InvalidOperationException(
            $"Minecraft kon niet worden gedownload. Details staan in: {logPath}",
            lastException);
    }

    private static HttpClient CreateMinecraftHttpClient()
    {
        var logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Bendemen",
            "HVMC",
            "minecraft-download.log");

        var handler = new ResilientHttpHandler(logPath)
        {
            InnerHandler = new HttpClientHandler()
        };

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(180)
        };
    }

    private void WriteLauncherLog(string message)
    {
        try
        {
            Directory.CreateDirectory(_root);
            File.AppendAllText(
                _launcherLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never break the launcher.
        }
    }

    private void WriteMinecraftDownloadLog(string message)
    {
        try
        {
            Directory.CreateDirectory(_root);
            File.AppendAllText(
                Path.Combine(_root, "minecraft-download.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never break Minecraft downloading.
        }
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e) => Close();

    private void StartPcHeartbeat()
    {
        _pcHeartbeatCts?.Cancel();
        _pcHeartbeatCts = new CancellationTokenSource();
        var token = _pcHeartbeatCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(PcHeartbeatSeconds), token);
                    if (token.IsCancellationRequested) break;
                    await SendPcHeartbeatAsync(token);
                }
                catch (OperationCanceledException) { break; }
                catch (DeviceBlockedException)
                {
                    await HandleDeviceBlockedAsync();
                    break;
                }
                catch
                {
                    try { Dispatcher.Invoke(() => SetStatus("Verbinding met HVMC-server tijdelijk verloren; opnieuw proberen...")); } catch { }
                }
            }
        }, token);
    }

    private async Task SendPcHeartbeatAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_clientId) || string.IsNullOrWhiteSpace(_deviceToken)) return;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{PoolApi}/v1/launcher/pc/heartbeat");
        request.Headers.Add("x-hvmc-client-id", _clientId);
        request.Headers.Add("x-hvmc-device-token", _deviceToken);
        request.Content = new StringContent(JsonSerializer.Serialize(new { clientId = _clientId, osVersion = Environment.OSVersion.VersionString, launcherVersion = LauncherVersion }), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden || IsBlockedResponse(json))
            throw new DeviceBlockedException();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(GetError(json));
    }

    private static bool IsBlockedResponse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;

        if (json.Contains("geblokkeerd", StringComparison.OrdinalIgnoreCase)
            || json.Contains("blocked", StringComparison.OrdinalIgnoreCase)
            || json.Contains("device_blocked", StringComparison.OrdinalIgnoreCase)
            || json.Contains("deviceBlocked", StringComparison.OrdinalIgnoreCase))
            return true;

        try
        {
            using var document = JsonDocument.Parse(json);
            return ContainsBlockedValue(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool ContainsBlockedValue(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals("blocked", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Equals("deviceBlocked", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Equals("device_blocked", StringComparison.OrdinalIgnoreCase)
                    || property.Name.Equals("isBlocked", StringComparison.OrdinalIgnoreCase))
                {
                    if (property.Value.ValueKind == JsonValueKind.True)
                        return true;
                    if (property.Value.ValueKind == JsonValueKind.String
                        && property.Value.GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true)
                        return true;
                }

                if (ContainsBlockedValue(property.Value)) return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (ContainsBlockedValue(item)) return true;
        }

        return false;
    }

    private async Task HandleDeviceBlockedAsync()
    {
        if (_deviceBlocked) return;
        _deviceBlocked = true;
        _pcAuthorized = false;
        RefreshPlayAvailability();
        _leaseHeartbeatCts?.Cancel();
        _pcHeartbeatCts?.Cancel();

        try
        {
            var process = _minecraftProcess;
            if (process is not null && !process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch { try { process.Kill(); } catch { } }
                try { await process.WaitForExitAsync(); } catch { }
            }
        }
        catch { }
        finally
        {
            _minecraftProcess = null;
            await Dispatcher.InvokeAsync(() =>
            {
                System.Windows.MessageBox.Show(
                    this,
                    LauncherLanguage.T("Je bent geblokkeerd, Neem contact op met info@bendemen.nl voor meer informatie."),
                    "HVMC",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Close();
            });
        }
    }

    private void ShowLoading(string message)
    {
        Dispatcher.Invoke(() =>
        {
            _loadingSource = message;
            LoadingText.Text = LauncherLanguage.T(message);
            LoadingOverlay.Visibility = Visibility.Visible;
            PlayButton.IsEnabled = false;
        });
    }

    private void SetLoadingText(string message)
    {
        Dispatcher.Invoke(() => { _loadingSource = message; LoadingText.Text = LauncherLanguage.T(message); });
    }

    private void HideLoading()
    {
        Dispatcher.Invoke(() => LoadingOverlay.Visibility = Visibility.Collapsed);
    }

    private Version GetInstalledLauncherVersion()
    {
        // The executable/assembly is the authoritative installed version.
        // launcher-version.txt is bookkeeping only and must never be used to
        // decide whether this executable needs an update. A stale file from an
        // older launcher could otherwise make v3.76 look like v3.74/v3.75 and
        // trigger a pointless self-update loop.
        if (!Version.TryParse(LauncherVersion, out var assemblyVersion))
            throw new InvalidOperationException($"Ongeldige launcher-versie: {LauncherVersion}");

        return assemblyVersion;
    }

    private void SaveInstalledLauncherVersion(Version version)
    {
        try
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(
                Path.Combine(_root, "launcher-version.txt"),
                version.ToString(3));
        }
        catch (Exception ex)
        {
            WriteLauncherLog($"Lokale launcherversie kon niet worden opgeslagen: {ex.Message}");
        }
    }

    private async Task<bool> CheckForLauncherUpdateAsync()
    {
        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe)) return false;

        // Once the per-user background agent is installed, it owns launcher
        // updates and downgrades. Avoid racing it with the legacy in-process
        // replacement flow; older installations still bootstrap themselves.
        if (App.UpdateAgentAvailable)
        {
            WriteLauncherLog("Achtergrond Update Agent is geïnstalleerd; launcherupdates worden buiten het launcherproces afgehandeld.");
            return false;
        }

        var currentVersion = GetInstalledLauncherVersion();
        SaveInstalledLauncherVersion(currentVersion);

        // Do NOT use api.github.com here. This code runs on every installed
        // launcher and unauthenticated GitHub REST API calls are rate-limited.
        // A 403 from the API must never make the launcher update dialog fail.
        //
        // version.txt is the release source of truth in this repository. The
        // release workflow creates the matching vX.Y tag/release and publishes
        // HVMC.exe under the predictable GitHub release-download URL.
        Version? remoteVersion = null;
        var localVersionPath = Path.Combine(_root, "launcher-version.txt");

        // Keep the installed version available locally as a simple major.minor
        // value. The actual update decision still uses the fresh remote value.
        try
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(localVersionPath, $"{currentVersion.Major}.{currentVersion.Minor}");
        }
        catch
        {
            // Local version bookkeeping must never block startup.
        }

        string? approvedTag = null;
        string? publishedAt = null;
        bool allowDowngrade = false;
        try
        {
            using var versionCts = new CancellationTokenSource(LauncherVersionCheckTimeout);
            using var versionResponse = await _http.GetAsync(
                "https://accounts.hvmc.nl/v1/launcher/releases/launcher/current?check=" + Guid.NewGuid().ToString("N"),
                versionCts.Token);

            if (versionResponse.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                WriteLauncherLog("Geen goedgekeurde HVMC-launcherrelease beschikbaar; GitHub-versies worden niet automatisch uitgerold.");
                return false;
            }
            if (!versionResponse.IsSuccessStatusCode)
            {
                WriteLauncherLog($"Goedgekeurde launcherreleasecontrole overgeslagen: HTTP {(int)versionResponse.StatusCode}.");
                return false;
            }

            using var releaseJson = JsonDocument.Parse(await versionResponse.Content.ReadAsStringAsync());
            var root = releaseJson.RootElement;
            var remoteText = root.GetProperty("version").GetString() ?? "";
            approvedTag = root.GetProperty("sourceRef").GetString();
            publishedAt = root.GetProperty("publishedAt").GetString();
            allowDowngrade = root.TryGetProperty("allowDowngrade", out var flag) && flag.ValueKind == JsonValueKind.True;
            if (!Version.TryParse(remoteText, out var parsedRemoteVersion) ||
                approvedTag != $"v{parsedRemoteVersion.Major}.{parsedRemoteVersion.Minor}")
            {
                WriteLauncherLog("De HVMC-server retourneerde een ongeldige goedgekeurde launcherrelease.");
                return false;
            }

            remoteVersion = parsedRemoteVersion;
            WriteLauncherLog($"Goedgekeurde launcherversies vergeleken: lokaal {currentVersion} / remote {remoteVersion}.");
        }
        catch (Exception ex)
        {
            WriteLauncherLog($"Goedgekeurde launcherreleasecontrole kon niet worden uitgevoerd: {ex.Message}");
            return false;
        }

        if (remoteVersion < new Version(3, 81))
        {
            WriteLauncherLog("Legacy launcher geweigerd: centrale updatecontrole vereist v3.81 of hoger.");
            return false;
        }

        if (remoteVersion.Major == currentVersion.Major && remoteVersion.Minor == currentVersion.Minor)
        {
            // Keep the local version file synchronized with the version that
            // is actually installed, but never downgrade it from a newer
            // local build.
            SaveInstalledLauncherVersion(currentVersion);
            return false;
        }

        if (remoteVersion < currentVersion && !allowDowngrade)
        {
            WriteLauncherLog("Downgrade geweigerd: geen expliciete toestemming van het releasebeheer.");
            return false;
        }
        if (remoteVersion < currentVersion)
            WriteLauncherLog($"Goedgekeurde launcher-downgrade geselecteerd: {currentVersion} -> {remoteVersion}.");

        var tag = approvedTag!;
        // Windows releases currently publish HVMC.exe. Keep the former
        // platform-specific name as a fallback for older/future release assets.
        const string assetName = "HVMC.exe";
        var assetUrl = $"https://github.com/Bendemen-Studios/HVMC/releases/download/{tag}/{assetName}";

        var cache = Path.Combine(_root, "UpdateAgent");
        Directory.CreateDirectory(cache);
        var temp = Path.Combine(cache, $"HVMC-{remoteVersion.Major}.{remoteVersion.Minor}.fallback.exe");
        var marker = temp + ".verified";
        var retry = temp + ".retry";
        var alreadyVerified = File.Exists(temp) && File.Exists(marker) &&
            File.ReadAllText(marker).Trim() == tag && HasReleaseFileVersion(temp, remoteVersion);
        if (File.Exists(retry) &&
            DateTime.UtcNow - File.GetLastWriteTimeUtc(retry) < TimeSpan.FromMinutes(30))
        {
            WriteLauncherLog($"Download {tag} tijdelijk uitgesteld na mislukte poging.");
            return false;
        }
        try
        {
            if (!alreadyVerified)
            {
                _fallbackProgressActive = true;
                SetLauncherUpdateProgress("downloading");
                SetLoadingText($"Nieuwe HVMC-versie {tag} gevonden. Update wordt gedownload...");
                SetStatus($"HVMC {tag} wordt automatisch bijgewerkt...");
                File.WriteAllText(retry, tag);
                File.Delete(marker);
                // Large self-contained Windows builds can exceed 190 MB. Use an
                // explicit download deadline and report progress so a slow network
                // never looks like a frozen launcher.
                using (var downloadCts = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                using (var dl = await _http.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead, downloadCts.Token))
                {
                    // The release workflow can bump version.txt before GitHub has
                    // finished publishing the matching release. Treat that short
                    // window as "update not ready yet" instead of showing an error.
                    if (dl.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        WriteLauncherLog($"HVMC {tag} staat nog niet als releasebestand klaar. Update wordt bij de volgende start opnieuw gecontroleerd.");
                        return false;
                    }

                    if (!dl.IsSuccessStatusCode)
                    {
                        WriteLauncherLog($"HVMC release-download gaf HTTP {(int)dl.StatusCode} {dl.ReasonPhrase}.");
                        return false;
                    }

                    var totalBytes = dl.Content.Headers.ContentLength;
                    long downloadedBytes = 0;
                    var buffer = new byte[1024 * 128];
                    var lastReportedMb = -1L;
                    await using var source = await dl.Content.ReadAsStreamAsync(downloadCts.Token);
                    await using var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true);
                    while (true)
                    {
                        var count = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), downloadCts.Token);
                        if (count == 0) break;
                        await target.WriteAsync(buffer.AsMemory(0, count), downloadCts.Token);
                        downloadedBytes += count;

                        var downloadedMb = downloadedBytes / (1024 * 1024);
                        if (downloadedMb != lastReportedMb)
                        {
                            lastReportedMb = downloadedMb;
                            var downloadedText = downloadedMb.ToString("N0");
                            var totalText = totalBytes.HasValue
                                ? (totalBytes.Value / (1024d * 1024d)).ToString("N0")
                                : "?";
                            SetLauncherUpdateProgress("downloading", downloadedBytes, totalBytes);
                            SetStatus($"HVMC {tag} downloaden... {downloadedText} / {totalText} MB");
                            if (downloadedMb % 10 == 0)
                                WriteLauncherLog($"HVMC {tag} downloadvoortgang: {downloadedText} / {totalText} MB.");
                        }
                    }
                    await target.FlushAsync(downloadCts.Token);
                    if (totalBytes.HasValue && downloadedBytes != totalBytes.Value)
                        throw new InvalidOperationException($"Download onvolledig: {downloadedBytes} van {totalBytes.Value} bytes ontvangen.");
                }

                SetLauncherUpdateProgress("verifying");
                var downloaded = new FileInfo(temp);
                if (downloaded.Length < 1_000_000)
                    throw new InvalidOperationException("De gedownloade HVMC-launcher lijkt ongeldig of te klein.");

                // Older published releases contain HVMC.exe but no checksum manifest.
                // Verify a checksum when one is published; otherwise validate the PE
                // executable header and minimum size before scheduling replacement.
                var checksumUrl = $"https://github.com/Bendemen-Studios/HVMC/releases/download/{tag}/HVMC-SHA256SUMS.txt";
                using (var checksumResponse = await _http.GetAsync(checksumUrl))
                {
                    if (checksumResponse.IsSuccessStatusCode)
                    {
                        var checksumText = await checksumResponse.Content.ReadAsStringAsync();
                        var checksumLine = checksumText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            .FirstOrDefault(parts => parts.Length >= 2 &&
                                string.Equals(parts[^1].TrimStart('*'), assetName, StringComparison.Ordinal));
                        if (checksumLine is null || checksumLine[0].Length != 64 || !checksumLine[0].All(Uri.IsHexDigit))
                            throw new InvalidOperationException("SHA-256-checksum ontbreekt of is ongeldig voor de Windows-launcher.");
                        await using var checksumStream = File.OpenRead(temp);
                        var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(checksumStream));
                        if (!actualHash.Equals(checksumLine[0], StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("SHA-256-controle van de Windows-launcher is mislukt.");
                    }
                    else if (checksumResponse.StatusCode != System.Net.HttpStatusCode.NotFound)
                    {
                        throw new InvalidOperationException($"SHA-256-manifest kon niet worden gecontroleerd (HTTP {(int)checksumResponse.StatusCode}).");
                    }
                    else
                    {
                        WriteLauncherLog($"Release {tag} heeft nog geen SHA-256-manifest; PE-header en bestandsgrootte worden gebruikt.");
                    }
                }

                await using (var executable = File.OpenRead(temp))
                {
                    var header = new byte[2];
                    if (await executable.ReadAsync(header) != 2 || header[0] != 0x4D || header[1] != 0x5A)
                        throw new InvalidOperationException("De gedownloade Windows-launcher heeft geen geldige EXE-header.");
                }

                // Never install an asset whose embedded version differs from the
                // centrally pinned release. This prevents downgrade/upgrade loops
                // when a GitHub tag accidentally points at a stale executable.
                // The Windows launcher is published as a .NET single-file executable.
                // AssemblyName.GetAssemblyName cannot read managed metadata from the
                // native single-file host and throws "PE image does not have metadata".
                // Read the embedded Windows version resource instead; it is populated
                // from FileVersion in the launcher project and works for single-file EXEs.
                if (!HasReleaseFileVersion(temp, remoteVersion))
                    throw new InvalidOperationException($"Release {tag} heeft een afwijkende bestandsversie. De bestaande launcher blijft behouden.");
                File.WriteAllText(marker, tag);
                File.Delete(retry);
            }
            else
                WriteLauncherLog($"Eerder gecontroleerde download {tag} hergebruikt.");

            using (var confirmation = await _http.GetAsync("https://accounts.hvmc.nl/v1/launcher/releases/launcher/current?check=" + Guid.NewGuid().ToString("N")))
            {
                confirmation.EnsureSuccessStatusCode();
                using var fresh = JsonDocument.Parse(await confirmation.Content.ReadAsStringAsync());
                var selected = fresh.RootElement;
                if (selected.GetProperty("sourceRef").GetString() != tag ||
                    selected.GetProperty("publishedAt").GetString() != publishedAt ||
                    (remoteVersion < currentVersion && (!selected.TryGetProperty("allowDowngrade", out var freshFlag) || freshFlag.ValueKind != JsonValueKind.True)))
                    throw new InvalidOperationException("Geselecteerde release is gewijzigd; update afgebroken.");
            }
            WriteLauncherLog($"Geselecteerde release bevestigd: {currentVersion.Major}.{currentVersion.Minor} -> {remoteVersion.Major}.{remoteVersion.Minor}.");
            SetStatus($"HVMC {tag} is gedownload. Launcher wordt stil bijgewerkt...");
            if (_playInProgress)
            {
                WriteLauncherLog("Launcher-update overgeslagen omdat Minecraft al wordt gestart; download bewaard.");
                return false;
            }

            // From this point the current process must only perform the
            // launcher replacement/restart. It must never continue into the
            // Minecraft launch flow.
            _launcherUpdateScheduled = true;
            PlayButton.IsEnabled = false;
            ExitButton.IsEnabled = false;
            SetStatus($"HVMC {tag} wordt opnieuw gestart...");
            _fallbackProgressActive = true;
            SetLauncherUpdateProgress("pending");
            ScheduleSilentLauncherReplacement(temp, currentExe);
            return true;
        }
        catch (Exception ex)
        {
            if (!File.Exists(marker)) { try { File.Delete(temp); } catch { } }
            _launcherUpdateScheduled = false;
            ExitButton.IsEnabled = true;
            WriteLauncherLog($"Launcher-update van {tag} mislukt: {ex.Message}");
            return false;
        }
        finally
        {
            if (!_launcherUpdateScheduled)
            {
                _fallbackProgressActive = false;
                LauncherUpdateProgressPanel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static bool HasReleaseFileVersion(string path, Version expected)
    {
        try
        {
            if (new FileInfo(path).Length < 1_000_000) return false;
            using var stream = File.OpenRead(path);
            if (stream.ReadByte() != 0x4D || stream.ReadByte() != 0x5A) return false;
            var info = FileVersionInfo.GetVersionInfo(path);
            return info.FileMajorPart == expected.Major && info.FileMinorPart == expected.Minor;
        }
        catch { return false; }
    }

    private static void ScheduleSilentLauncherReplacement(string downloadedExe, string currentExe)
    {
        var pid = Environment.ProcessId;
        var root = Path.GetDirectoryName(currentExe) ?? AppContext.BaseDirectory;
        var scriptPath = Path.Combine(root, $"HVMC-launcher-replace-{Guid.NewGuid():N}.ps1");
        var backupPath = currentExe + ".update-backup";

        static string Ps(string value) =>
            "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

        // Use a real .ps1 file so Windows paths with spaces cannot break
        // PowerShell command-line quoting during a self-update.
        var script = string.Join(Environment.NewLine, new[]
        {
            "$ErrorActionPreference = 'Stop'",
            "$replaced = $false",
            "try {",
            "  Start-Sleep -Milliseconds 1000",
            "  $deadline = (Get-Date).AddSeconds(30)",
            "  while ((Get-Date) -lt $deadline -and (Get-Process -Id $LauncherPid -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 250 }",
            "  if (Get-Process -Id $LauncherPid -ErrorAction SilentlyContinue) { throw 'De oude HVMC-launcher is na 30 seconden nog actief.' }",
            "  $deadline = (Get-Date).AddSeconds(30)",
            "  while ((Get-Date) -lt $deadline -and -not $replaced) {",
            "    try {",
            "      if (Test-Path -LiteralPath $BackupPath) { Remove-Item -LiteralPath $BackupPath -Force -ErrorAction Stop }",
            "      Copy-Item -LiteralPath $SourcePath -Destination ($TargetPath + '.new') -Force",
            "      [IO.File]::Replace(($TargetPath + '.new'), $TargetPath, $BackupPath)",
            "      if (-not (Test-Path -LiteralPath $TargetPath)) { throw 'Nieuwe HVMC.exe is na vervangen niet gevonden.' }",
            "      $replaced = $true",
            "    } catch {",
            "      try { if (-not (Test-Path -LiteralPath $TargetPath) -and (Test-Path -LiteralPath $BackupPath)) { Move-Item -LiteralPath $BackupPath -Destination $TargetPath -Force -ErrorAction SilentlyContinue } } catch {}",
            "      Start-Sleep -Milliseconds 500",
            "    }",
            "  }",
            "  if (-not $replaced) { throw 'HVMC.exe kon niet binnen 30 seconden worden vervangen.' }",
            "  Remove-Item -LiteralPath $BackupPath -Force -ErrorAction SilentlyContinue",
            "  Start-Process -FilePath $TargetPath -WorkingDirectory $WorkingDirectory",
            "} catch {",
            "  try { if (-not (Test-Path -LiteralPath $TargetPath) -and (Test-Path -LiteralPath $BackupPath)) { Move-Item -LiteralPath $BackupPath -Destination $TargetPath -Force -ErrorAction SilentlyContinue } } catch {}",
            "  try { Add-Content -LiteralPath $LogPath -Value (('Update replacement failed: ') + $_.Exception.Message) } catch {}",
            "  try { if (-not $replaced) { Set-Content -LiteralPath ($SourcePath + '.retry') -Value 'replacement failed' } } catch {}",
            "  try { if (Test-Path -LiteralPath $TargetPath) { Start-Process -FilePath $TargetPath -WorkingDirectory $WorkingDirectory } } catch {}",
            "} finally {",
            "  if ($replaced) { try { Remove-Item -LiteralPath $SourcePath, ($SourcePath + '.verified') -Force -ErrorAction SilentlyContinue } catch {} }",
            "  try { Remove-Item -LiteralPath ($TargetPath + '.new') -Force -ErrorAction SilentlyContinue } catch {}",
            "  Start-Sleep -Milliseconds 300",
            "  try { Remove-Item -LiteralPath $ScriptPath -Force -ErrorAction SilentlyContinue } catch {}",
            "}"
        });

        File.WriteAllText(scriptPath,
            "$LauncherPid = " + pid + Environment.NewLine +
            "$SourcePath = " + Ps(downloadedExe) + Environment.NewLine +
            "$TargetPath = " + Ps(currentExe) + Environment.NewLine +
            "$BackupPath = " + Ps(backupPath) + Environment.NewLine +
            "$ScriptPath = " + Ps(scriptPath) + Environment.NewLine +
            "$LogPath = " + Ps(Path.Combine(Path.GetDirectoryName(root) ?? root, "launcher.log")) + Environment.NewLine +
            "$WorkingDirectory = " + Ps(Path.GetDirectoryName(currentExe) ?? AppContext.BaseDirectory) + Environment.NewLine + script,
            new UTF8Encoding(false));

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
                "-File", scriptPath
            }
        });

        // The helper owns the replacement from this point. The old launcher
        // must exit before HVMC.exe can be renamed/replaced.
        Environment.Exit(0);
    }
    private void RefreshVersionDisplay()
    {
        var launcherText = Version.TryParse(App.AppVersion, out var releaseVersion)
            ? $"Launcher v{releaseVersion.Major}.{releaseVersion.Minor}"
            : $"Launcher v{App.AppVersion}";

        var statePath = Path.Combine(_root, "state.json");
        if (!File.Exists(statePath))
        {
            VersionText.Text = $"{launcherText} | {LauncherLanguage.T("Modpack nog niet geïnstalleerd")}";
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(statePath));
            var root = document.RootElement;
            var installedVersion = root.TryGetProperty("installedVersion", out var installedElement)
                ? installedElement.GetString()
                : null;
            var minecraftVersion = root.TryGetProperty("minecraftVersion", out var minecraftElement)
                ? minecraftElement.GetString()
                : null;
            var channel = root.TryGetProperty("contentFolder", out var channelElement)
                ? channelElement.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(minecraftVersion))
            {
                VersionText.Text = $"{launcherText} | {LauncherLanguage.T("Modpackstatus onbekend")}";
                return;
            }

            // A numeric content folder often has the same name as Minecraft.
            // Preserve a distinct channel (e.g. experimental), not a duplicate.
            var channelText = string.IsNullOrWhiteSpace(channel) ||
                string.Equals(channel.Trim(), minecraftVersion.Trim(), StringComparison.OrdinalIgnoreCase)
                ? "" : $" [{channel}]";
            var packText = string.IsNullOrWhiteSpace(installedVersion)
                ? $"Minecraft {minecraftVersion}"
                : $"Modpack {installedVersion} · Minecraft {minecraftVersion}";
            VersionText.Text = $"{launcherText} | {packText}{channelText}";
        }
        catch (Exception ex)
        {
            WriteLauncherLog($"Lokale modpackversie kon niet worden weergegeven: {ex.Message}");
            VersionText.Text = $"{launcherText} | {LauncherLanguage.T("Modpackstatus niet leesbaar")}";
        }
    }

    private void LoadModpackRuntimeState()
    {
        var statePath = Path.Combine(_root, "state.json");
        if (!File.Exists(statePath))
        {
            WriteLauncherLog("Geen eerdere modpackruntime gevonden; compatibele standaardruntime Minecraft 26.2 wordt gebruikt.");
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(statePath));
        var root = document.RootElement;
        if (!root.TryGetProperty("minecraftVersion", out var minecraftElement) ||
            !root.TryGetProperty("fabricProfile", out var profileElement))
        {
            WriteLauncherLog("Oude modpackstatus bevat geen versiegegevens; compatibele standaardruntime Minecraft 26.2 wordt gebruikt.");
            return;
        }
        var minecraftVersion = minecraftElement.GetString();
        var fabricProfile = profileElement.GetString();
        if (string.IsNullOrWhiteSpace(minecraftVersion) || string.IsNullOrWhiteSpace(fabricProfile) ||
            !fabricProfile.StartsWith("fabric-loader-", StringComparison.Ordinal) ||
            !fabricProfile.EndsWith("-" + minecraftVersion, StringComparison.Ordinal))
            throw new InvalidOperationException("De goedgekeurde modpack bevat ongeldige Minecraft/Fabric-versiegegevens.");

        var prefix = "fabric-loader-";
        _minecraftVersion = minecraftVersion;
        _fabricProfile = fabricProfile;
        _fabricVersion = fabricProfile.Substring(prefix.Length, fabricProfile.Length - prefix.Length - minecraftVersion.Length - 1);
        if (string.IsNullOrWhiteSpace(_fabricVersion))
            throw new InvalidOperationException("De Fabric-versie kon niet uit het goedgekeurde profiel worden gelezen.");
        RefreshVersionDisplay();
        WriteLauncherLog($"Goedgekeurde modpack runtime: Minecraft {_minecraftVersion}, Fabric {_fabricVersion}.");
    }

    private async Task RunUpdaterAsync(bool forceRedownload = false)
    {
        ShowLoading(forceRedownload
            ? "HVMC-bestanden opnieuw downloaden..."
            : "HVMC-bestanden controleren en bijwerken...");
        var updater = Path.Combine(_root, "HVMCUpdater.ps1");

        // Use the updater bundled with this exact launcher release. GitHub main
        // is development code, not an approved runtime update source. The
        // bundled script itself obtains its modpack selection from the pool.
        var assembly = System.Reflection.Assembly.GetExecutingAssembly();
        var resourceName = assembly.GetManifestResourceNames().FirstOrDefault(x => x.EndsWith("HVMCUpdater.ps1", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(resourceName)) throw new InvalidOperationException("De ingebouwde HVMC updater ontbreekt in deze launcher-build.");
        await using (var resource = assembly.GetManifestResourceStream(resourceName) ?? throw new InvalidOperationException("De ingebouwde HVMC updater kon niet worden geopend."))
        await using (var target = File.Create(updater))
        {
            await resource.CopyToAsync(target);
        }
        WriteLauncherLog("Ingebouwde HVMCUpdater.ps1 van de geïnstalleerde launcher gebruikt.");
        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy", "Bypass",
                "-File", updater
            }
        };
        if (forceRedownload)
            startInfo.ArgumentList.Add("-ForceRedownload");

        using var p = Process.Start(startInfo)
            ?? throw new InvalidOperationException("HVMC updater kon niet worden gestart.");
        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (p.ExitCode == 10)
        {
            // The updater has downloaded a newer launcher and scheduled the
            // replacement process. This launcher must exit now so the updater
            // can replace HVMC.exe and start the new version.
            SetStatus("Nieuwe launcher gedownload. Launcher wordt bijgewerkt...");
            Environment.Exit(0);
            return;
        }

        if (p.ExitCode == 2)
        {
            // Explicit exception: the updater itself could not reach GitHub
            // before a sync started. Existing local content may be used.
            SetStatus("Updater is offline. Bestaande versie wordt gebruikt.");
            return;
        }

        if (p.ExitCode != 0)
        {
            _contentUpdateFailed = true;
            var details = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr + (string.IsNullOrWhiteSpace(stdout) ? string.Empty : $"{Environment.NewLine}{Environment.NewLine}{stdout}");
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(details)
                    ? $"HVMC content-update is mislukt (foutcode {p.ExitCode}). Minecraft wordt niet gestart."
                    : details.Trim());
        }
    }

    private async Task<LeaseResponse> AcquireLeaseAsync(string clientId, string deviceToken)
    {
        const int maxAttempts = 2;
        string? lastError = null;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{PoolApi}/v1/launcher/lease/acquire");
                request.Headers.Add("x-hvmc-client-id", clientId);
                request.Headers.Add("x-hvmc-device-token", deviceToken);
                request.Headers.Accept.ParseAdd("application/json");
                request.Content = new StringContent(JsonSerializer.Serialize(new { clientId }), Encoding.UTF8, "application/json");
                using var response = await _http.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (string.IsNullOrWhiteSpace(body)) lastError = $"De accountserver gaf een lege response terug (HTTP {(int)response.StatusCode} {response.StatusCode}).";
                else if (!response.IsSuccessStatusCode) lastError = GetError(body);
                else
                {
                    try
                    {
                        var lease = JsonSerializer.Deserialize<LeaseResponse>(body, JsonOptions);
                        if (lease is null) throw new InvalidOperationException("De accountserver gaf geen accountgegevens terug.");
                        if (string.IsNullOrWhiteSpace(lease.LeaseId) || string.IsNullOrWhiteSpace(lease.Username) || string.IsNullOrWhiteSpace(lease.MinecraftAccessToken)) throw new InvalidOperationException("De accountserver gaf onvolledige accountgegevens terug.");
                        return lease;
                    }
                    catch (JsonException)
                    {
                        var preview = body.Length > 500 ? body[..500] + "..." : body;
                        throw new InvalidOperationException($"Ongeldige JSON van de accountserver (HTTP {(int)response.StatusCode}, {contentType}). Response: {preview}");
                    }
                }
            }
            catch (HttpRequestException ex) { lastError = $"Accountserver niet bereikbaar: {ex.Message}"; }
            catch (TaskCanceledException ex) { lastError = $"Time-out bij de accountserver: {ex.Message}"; }
            catch (InvalidOperationException ex) { lastError = ex.Message; }
            if (attempt < maxAttempts) { SetStatus("Accountserver reageerde niet goed. Opnieuw proberen..."); await Task.Delay(1200); }
        }
        throw new InvalidOperationException(lastError ?? "Onbekende fout bij het ophalen van een Minecraft-account.");
    }

    private async Task SendLeaseHeartbeatAsync(string clientId, string deviceToken, string leaseId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{PoolApi}/v1/launcher/lease/heartbeat");
        request.Headers.Add("x-hvmc-client-id", clientId);
        request.Headers.Add("x-hvmc-device-token", deviceToken);
        request.Content = new StringContent(JsonSerializer.Serialize(new { clientId, leaseId }), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden && IsBlockedResponse(json))
            throw new DeviceBlockedException();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException(GetError(json));
    }

    private void StartLeaseHeartbeat(string clientId, string deviceToken, string leaseId)
    {
        _leaseHeartbeatCts?.Cancel();
        _leaseHeartbeatCts = new CancellationTokenSource();
        var token = _leaseHeartbeatCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(LeaseHeartbeatSeconds), token);
                    if (token.IsCancellationRequested) break;
                    await SendLeaseHeartbeatAsync(clientId, deviceToken, leaseId, token);
                }
                catch (OperationCanceledException) { break; }
                catch (DeviceBlockedException)
                {
                    await HandleDeviceBlockedAsync();
                    break;
                }
                catch { }
            }
        }, token);
    }

    private async Task ReleaseLeaseSafeAsync()
    {
        if (string.IsNullOrWhiteSpace(_leaseId) || string.IsNullOrWhiteSpace(_clientId) || string.IsNullOrWhiteSpace(_deviceToken)) return;

        var leaseId = _leaseId;
        var clientId = _clientId;
        var deviceToken = _deviceToken;

        // Clear the local lease immediately so multiple cleanup paths cannot
        // accidentally release the same lease more than once.
        _leaseId = null;
        _leaseHeartbeatCts?.Cancel();

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{PoolApi}/v1/launcher/lease/release");
                request.Headers.Add("x-hvmc-client-id", clientId);
                request.Headers.Add("x-hvmc-device-token", deviceToken);
                request.Content = new StringContent(
                    JsonSerializer.Serialize(new { clientId, leaseId }),
                    Encoding.UTF8,
                    "application/json");

                using var response = await _http.SendAsync(request);
                if (response.IsSuccessStatusCode)
                    return;

                var body = await response.Content.ReadAsStringAsync();
                if (attempt == 3)
                    SetStatus($"Account vrijgeven mislukt (HTTP {(int)response.StatusCode}).");
            }
            catch
            {
                if (attempt == 3)
                    SetStatus("Account kon niet automatisch worden vrijgegeven.");
            }

            if (attempt < 3)
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt));
        }
    }

    private string GetStableClientId()
    {
        var path = Path.Combine(_root, "client-id.txt");
        try
        {
            if (File.Exists(path))
            {
                var saved = File.ReadAllText(path).Trim();
                if (saved.Length == 64 && saved.All(Uri.IsHexDigit)) return saved.ToLowerInvariant();
            }
        }
        catch { }

        var value = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName.Trim()))).ToLowerInvariant();
        try { File.WriteAllText(path, value); } catch { }
        return value;
    }

    private string? GetDeviceToken()
    {
        var candidates = new[]
        {
            Path.Combine(_root, "device.token"),
            Path.Combine(_root, "device-token.txt"),
            Path.Combine(_root, "device-token.dat")
        };

        foreach (var path in candidates)
        {
            try
            {
                if (!File.Exists(path)) continue;
                var token = File.ReadAllText(path).Trim();
                if (token.Length < 20 || !IsValidHeaderValue(token)) continue;
                if (!string.Equals(path, candidates[0], StringComparison.OrdinalIgnoreCase))
                {
                    try { File.WriteAllText(candidates[0], token); } catch { }
                }
                return token;
            }
            catch { }
        }
        return null;
    }

    private void SaveDeviceToken(string token)
    {
        token = token.Trim();
        if (!IsValidHeaderValue(token)) throw new InvalidOperationException("De pc-token bevat ongeldige tekens.");
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "device.token"), token);
    }

    private static bool IsValidHeaderValue(string? value)
        => !string.IsNullOrEmpty(value) && value.IndexOfAny(new[] { '\r', '\n', '\0' }) < 0;

    private static string GetError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var error)) return error.GetString() ?? "Onbekende serverfout.";
            if (doc.RootElement.TryGetProperty("message", out var message)) return message.GetString() ?? "Onbekende serverfout.";
        }
        catch { }
        return string.IsNullOrWhiteSpace(json) ? "Onbekende serverfout." : json;
    }

    private void SetStatus(string text) => Dispatcher.Invoke(() => { _statusSource = text; StatusText.Text = LauncherLanguage.T(text); });

    private static string GetFriendlyError(Exception ex)
    {
        if (ex is HttpRequestException) return "De accountserver is niet bereikbaar. Controleer je internetverbinding en probeer het opnieuw.";
        if (ex is TaskCanceledException) return "De verbinding met de accountserver duurde te lang. Probeer het opnieuw.";
        if (ex is JsonException) return "De accountserver stuurde een ongeldig antwoord. Probeer het opnieuw.";
        if (ex is UnauthorizedAccessException) return "HVMC heeft geen toegang tot de benodigde bestanden. Start de launcher opnieuw of controleer de bestandsrechten.";
        if (ex is IOException) return "HVMC kon een bestand niet lezen of schrijven. Controleer of de launcher toegang heeft tot de map.";
        if (ex is InvalidOperationException) return ex.Message;
        return string.IsNullOrWhiteSpace(ex.Message) ? "Er is een onverwachte fout opgetreden." : ex.Message;
    }

    private async Task RetryContentDownloadAsync()
    {
        PlayButton.IsEnabled = false;
        ExitButton.IsEnabled = false;
        _contentUpdateFailed = false;
        try
        {
            SetStatus("HVMC content opnieuw downloaden...");
            await RunUpdaterAsync(forceRedownload: true);
            SetStatus(_launcherVersionReady ? "HVMC content is bijgewerkt. Klaar om te spelen." : _versionGateStatus);
            RefreshPlayAvailability();
        }
        catch (Exception ex)
        {
            _contentUpdateFailed = true;
            SetStatus("Opnieuw downloaden mislukt.");
            ShowError("Opnieuw downloaden mislukt", ex);
        }
        finally
        {
            ExitButton.IsEnabled = true;
            if (!_contentUpdateFailed)
                RefreshPlayAvailability();
        }
    }

    private void ShowError(string title, Exception ex)
    {
        var message = LauncherLanguage.T(GetFriendlyError(ex));

        if (_contentUpdateFailed)
        {
            var detail = string.IsNullOrWhiteSpace(message) ? LauncherLanguage.T("Geen aanvullende foutdetails beschikbaar.") : message;
            var retry = System.Windows.MessageBox.Show(
                this,
                LauncherLanguage.T("HVMC kon de benodigde bestanden niet bijwerken.") + "\n\n" + LauncherLanguage.T("Oorzaak:") + "\n" + detail + "\n\n" + LauncherLanguage.T("Het volledige logbestand staat hier:") + "\n" + Path.Combine(_root, "bootstrapper.log") + "\n\n" + LauncherLanguage.T("Wil je het opnieuw proberen?"),
                LauncherLanguage.T(title),
                MessageBoxButton.YesNo,
                MessageBoxImage.Error);

            if (retry == MessageBoxResult.Yes)
            {
                _ = RetryContentDownloadAsync();
            }

            return;
        }

        System.Windows.MessageBox.Show(
            this,
            message,
            LauncherLanguage.T(title),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private sealed class DeviceBlockedException : Exception { }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private sealed record PcRegistrationResponse(string DeviceToken);
    private sealed record LeaseResponse(string LeaseId, string Username, string MinecraftAccessToken, string Uuid, string? Xuid, string AccountName);
}

