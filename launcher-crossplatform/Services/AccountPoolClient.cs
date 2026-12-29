using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HVMCLauncher.CrossPlatform.Services;

public sealed class DeviceBlockedException : Exception
{
    public DeviceBlockedException() : base("Deze pc is geblokkeerd.") { }
}

public sealed class LeaseEndedException : Exception
{
    public LeaseEndedException() : base("Minecraft-sessie is niet meer actief.") { }
}

public sealed record PcRegistrationResponse(string DeviceToken);
public sealed record LeaseResponse(string LeaseId, string Username, string MinecraftAccessToken, string Uuid, string? Xuid, string AccountName, int? LeaseTtlSeconds = null);

public sealed class AccountPoolClient : IDisposable
{
    private const string Api = "https://accounts.hvmc.nl";
    private readonly HttpClient _http;
    private readonly LauncherLogger _log;
    private CancellationTokenSource? _pcHeartbeatCts;
    private CancellationTokenSource? _leaseHeartbeatCts;

    private readonly object _leaseState = new();
    private DateTimeOffset _leaseDeadline;
    private long _leaseMonotonicDeadline;
    private bool _leaseEnded;

    public event Action? DeviceBlocked;
    public event Action<string>? LeaseEnded;

    public string ClientId { get; }
    public string? DeviceToken { get; private set; }
    public string? LeaseId { get; private set; }

    public AccountPoolClient(HttpClient http, LauncherLogger log)
    {
        _http = http;
        _log = log;
        HvmcPaths.Ensure();
        ClientId = LoadClientId();
        DeviceToken = LoadDeviceToken();
    }

    public async Task<bool> EnsureAuthorizedAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"{Api}/v1/launcher/pc/status?clientId={Uri.EscapeDataString(ClientId)}");
        AddDeviceHeaders(request);

        using var response = await _http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);

        if (response.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(DeviceToken))
            return true;

        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            throw new DeviceBlockedException();

        if (response.StatusCode is not System.Net.HttpStatusCode.NotFound
            and not System.Net.HttpStatusCode.Unauthorized)
            throw new InvalidOperationException(GetError(json));

        return false;
    }

    public async Task AuthorizeAsync(string code, CancellationToken ct = default)
    {
        code = code.Trim();
        if (Uri.TryCreate(code, UriKind.Absolute, out var activationUri) &&
            activationUri.Scheme == Uri.UriSchemeHttps && activationUri.IsDefaultPort &&
            activationUri.Host.Equals("accounts.hvmc.nl", StringComparison.OrdinalIgnoreCase) &&
            activationUri.AbsolutePath.Equals("/activate.html", StringComparison.Ordinal))
            code = activationUri.Fragment.TrimStart('#');
        code = code.ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9]{10}$"))
            throw new InvalidOperationException("Vul de 10-karakter HVMC licentiecode of activatielink in.");

        using var content = JsonContent.Create(new
        {
            clientId = ClientId,
            code,
            name = Environment.MachineName
        });

        using var response = await _http.PostAsync($"{Api}/v1/launcher/pc/register", content, ct);
        var json = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(GetError(json));

        var result = JsonSerializer.Deserialize<PcRegistrationResponse>(json, JsonOptions)
            ?? throw new InvalidOperationException("Ongeldige pc-autorisatie-response.");

        if (!IsValidHeaderValue(result.DeviceToken) || result.DeviceToken.Trim().Length < 20)
            throw new InvalidOperationException("De accountserver gaf een ongeldige pc-token terug.");

        DeviceToken = result.DeviceToken.Trim();
        SaveDeviceToken(DeviceToken);
        await SendPcHeartbeatAsync(ct);
    }

    public void StartPcHeartbeat()
    {
        _pcHeartbeatCts?.Cancel();
        _pcHeartbeatCts = new CancellationTokenSource();
        _ = PcHeartbeatLoopAsync(_pcHeartbeatCts.Token);
    }

    private async Task PcHeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                if (ct.IsCancellationRequested) break;
                await SendPcHeartbeatAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (DeviceBlockedException)
            {
                _log.Error("PC heartbeat meldt dat deze pc is geblokkeerd.");
                DeviceBlocked?.Invoke();
                break;
            }
            catch (Exception ex)
            {
                _log.Error($"PC heartbeat mislukt: {ex.Message}");
            }
        }
    }

    private async Task SendPcHeartbeatAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(DeviceToken))
            return;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/v1/launcher/pc/heartbeat");
        request.Headers.Add("x-hvmc-client-id", ClientId);
        request.Headers.Add("x-hvmc-device-token", DeviceToken);
        request.Content = JsonContent.Create(new
        {
            clientId = ClientId,
            osVersion = Environment.OSVersion.VersionString,
            launcherVersion = App.AppVersion
        });

        using var response = await _http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);

        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden || IsBlocked(json))
            throw new DeviceBlockedException();

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(GetError(json));
    }

    public async Task<LeaseResponse> AcquireLeaseAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(DeviceToken))
            throw new InvalidOperationException("Deze pc is niet geautoriseerd.");

        Exception? last = null;

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/v1/launcher/lease/acquire");
                AddDeviceHeaders(request);
                request.Headers.Accept.ParseAdd("application/json");
                request.Content = JsonContent.Create(new { clientId = ClientId });

                using var response = await _http.SendAsync(request, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.StatusCode == System.Net.HttpStatusCode.Forbidden && IsBlocked(body))
                    throw new DeviceBlockedException();

                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException(GetError(body));

                if (string.IsNullOrWhiteSpace(body))
                    throw new InvalidOperationException("De accountserver gaf een lege response terug.");

                LeaseResponse? lease;
                try
                {
                    lease = JsonSerializer.Deserialize<LeaseResponse>(body, JsonOptions);
                }
                catch (JsonException ex)
                {
                    throw new InvalidOperationException("Ongeldige JSON van de accountserver.", ex);
                }

                if (lease is null)
                    throw new InvalidOperationException("De accountserver gaf geen accountgegevens terug.");

                if (string.IsNullOrWhiteSpace(lease.LeaseId)
                    || string.IsNullOrWhiteSpace(lease.Username)
                    || string.IsNullOrWhiteSpace(lease.MinecraftAccessToken))
                    throw new InvalidOperationException("De accountserver gaf onvolledige accountgegevens terug.");

                lock (_leaseState)
                {
                    LeaseId = lease.LeaseId;
                    _leaseEnded = false;
                    SetLeaseDeadline(DateTimeOffset.UtcNow, Environment.TickCount64, lease.LeaseTtlSeconds);
                }
                return lease;
            }
            catch (DeviceBlockedException) { throw; }
            catch (Exception ex)
            {
                last = ex;
                if (attempt < 2)
                {
                    _log.Info($"Accountlease poging {attempt}/2 mislukt; opnieuw proberen.");
                    await Task.Delay(1200, ct);
                }
            }
        }

        throw new InvalidOperationException(
            last?.Message ?? "Onbekende fout bij het ophalen van een Minecraft-account.",
            last);
    }

    private void SetLeaseDeadline(DateTimeOffset started, long monotonicStarted, int? ttl)
    {
        var seconds = Math.Clamp(ttl ?? 15, 15, 60) - 2;
        _leaseDeadline = started.AddSeconds(seconds);
        _leaseMonotonicDeadline = monotonicStarted + seconds * 1000L;
    }

    private bool DeadlineValid() =>
        DateTimeOffset.UtcNow < _leaseDeadline && Environment.TickCount64 < _leaseMonotonicDeadline;

    public bool IsLeaseActive(string leaseId)
    {
        lock (_leaseState)
            return LeaseId == leaseId && !_leaseEnded && DeadlineValid();
    }

    private bool EndLease(string leaseId, CancellationToken ct)
    {
        lock (_leaseState)
        {
            if (ct.IsCancellationRequested || LeaseId != leaseId || _leaseEnded) return false;
            _leaseEnded = true;
        }
        LeaseEnded?.Invoke(leaseId);
        return true;
    }

    public void StartLeaseHeartbeat()
    {
        if (string.IsNullOrWhiteSpace(LeaseId) || string.IsNullOrWhiteSpace(DeviceToken))
            return;

        _leaseHeartbeatCts?.Cancel();
        _leaseHeartbeatCts = new CancellationTokenSource();
        var leaseId = LeaseId;
        var ct = _leaseHeartbeatCts.Token;
        _ = Task.Run(() => LeaseHeartbeatLoopAsync(leaseId, ct));
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(500, ct);
                    if (!IsLeaseActive(leaseId))
                    {
                        EndLease(leaseId, ct);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private async Task LeaseHeartbeatLoopAsync(string leaseId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && IsLeaseActive(leaseId))
        {
            try
            {
                await SendLeaseHeartbeatAsync(leaseId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (DeviceBlockedException)
            {
                if (EndLease(leaseId, ct))
                    DeviceBlocked?.Invoke();
                break;
            }
            catch (LeaseEndedException)
            {
                EndLease(leaseId, ct);
                break;
            }
            catch (Exception ex)
            {
                _log.Error($"Lease heartbeat mislukt: {ex.Message}");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(4), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task SendLeaseHeartbeatAsync(string leaseId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/v1/launcher/lease/heartbeat");
        AddDeviceHeaders(request);
        request.Content = JsonContent.Create(new { clientId = ClientId, leaseId });

        var started = DateTimeOffset.UtcNow;
        var monotonicStarted = Environment.TickCount64;
        using var response = await _http.SendAsync(request, ct);
        var json = await response.Content.ReadAsStringAsync(ct);

        // Older servers also report blocked:true for an expired Minecraft lease.
        if (IsLeaseEnded(json))
            throw new LeaseEndedException();
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden && IsBlocked(json))
            throw new DeviceBlockedException();
        if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
            throw new LeaseEndedException();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(GetError(json));

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("Ongeldige lease-heartbeat.");
        int? ttl = doc.RootElement.TryGetProperty("leaseTtlSeconds", out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var seconds) ? seconds : null;
        lock (_leaseState)
        {
            if (!ct.IsCancellationRequested && LeaseId == leaseId && !_leaseEnded && DeadlineValid())
                SetLeaseDeadline(started, monotonicStarted, ttl);
        }
    }

    private static bool IsLeaseEnded(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return (root.TryGetProperty("leaseEnded", out var ended) && ended.ValueKind == JsonValueKind.True)
                || (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
                    && error.GetString() == "Minecraft-sessie is niet meer actief.");
        }
        catch (JsonException) { return false; }
    }

    // If the process could not be stopped, do not immediately re-lend its account.
    // Stop extending the lease and let the server expiry handle recovery.
    public void AbandonLease()
    {
        lock (_leaseState)
        {
            LeaseId = null;
            _leaseEnded = true;
            _leaseHeartbeatCts?.Cancel();
        }
    }

    public async Task ReleaseLeaseAsync()
    {
        var lease = LeaseId;
        if (string.IsNullOrWhiteSpace(lease) || string.IsNullOrWhiteSpace(DeviceToken))
            return;

        lock (_leaseState)
        {
            LeaseId = null;
            _leaseEnded = true;
            _leaseHeartbeatCts?.Cancel();
        }

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/v1/launcher/lease/release");
                AddDeviceHeaders(request);
                request.Content = JsonContent.Create(new { clientId = ClientId, leaseId = lease });

                using var response = await _http.SendAsync(request);
                if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return;

                if (attempt == 3)
                    _log.Error($"Account vrijgeven mislukt: HTTP {(int)response.StatusCode}.");
            }
            catch (Exception ex)
            {
                if (attempt == 3)
                    _log.Error($"Account vrijgeven mislukt: {ex.Message}");
            }

            if (attempt < 3)
                await Task.Delay(500 * attempt);
        }
    }

    private void AddDeviceHeaders(HttpRequestMessage request)
    {
        request.Headers.Add("x-hvmc-client-id", ClientId);
        if (!string.IsNullOrWhiteSpace(DeviceToken))
            request.Headers.Add("x-hvmc-device-token", DeviceToken);
    }

    private static string LoadClientId()
    {
        try
        {
            var value = File.Exists(HvmcPaths.ClientId)
                ? File.ReadAllText(HvmcPaths.ClientId).Trim()
                : "";

            if (value.Length == 64 && value.All(Uri.IsHexDigit))
                return value.ToLowerInvariant();
        }
        catch { }

        var id = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(Environment.MachineName.Trim())))
            .ToLowerInvariant();

        try { File.WriteAllText(HvmcPaths.ClientId, id); } catch { }
        return id;
    }

    private static string? LoadDeviceToken()
    {
        var candidates = new[]
        {
            HvmcPaths.DeviceToken,
            Path.Combine(HvmcPaths.Root, "device-token.txt"),
            Path.Combine(HvmcPaths.Root, "device-token.dat")
        };

        foreach (var path in candidates)
        {
            try
            {
                if (!File.Exists(path)) continue;

                var value = File.ReadAllText(path).Trim();
                if (value.Length < 20 || !IsValidHeaderValue(value))
                    continue;

                if (!string.Equals(path, HvmcPaths.DeviceToken, StringComparison.OrdinalIgnoreCase))
                {
                    try { SaveDeviceToken(value); } catch { }
                }

                return value;
            }
            catch { }
        }

        return null;
    }

    private static void SaveDeviceToken(string token)
    {
        File.WriteAllText(HvmcPaths.DeviceToken, token);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(
                    HvmcPaths.DeviceToken,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (PlatformNotSupportedException) { }
        }
    }

    private static bool IsValidHeaderValue(string? value) =>
        !string.IsNullOrEmpty(value) &&
        value.IndexOfAny(['\r', '\n', '\0']) < 0;

    private static bool IsBlocked(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            return ContainsBlockedValue(document.RootElement)
                || (document.RootElement.TryGetProperty("licenseRevoked", out var revoked)
                    && revoked.ValueKind == JsonValueKind.True);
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

                if (ContainsBlockedValue(property.Value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (ContainsBlockedValue(item))
                    return true;
        }

        return false;
    }

    private static string GetError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var error))
                return error.GetString() ?? "Onbekende serverfout.";
            if (doc.RootElement.TryGetProperty("message", out var message))
                return message.GetString() ?? "Onbekende serverfout.";
        }
        catch { }

        return string.IsNullOrWhiteSpace(json) ? "Onbekende serverfout." : json;
    }

    public void Dispose()
    {
        _pcHeartbeatCts?.Cancel();
        _leaseHeartbeatCts?.Cancel();
    }

    private static readonly JsonSerializerOptions JsonOptions =
        new() { PropertyNameCaseInsensitive = true };
}
