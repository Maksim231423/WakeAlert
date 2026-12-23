using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using WakeAlertApp.Models;

namespace WakeAlertApp.Services;

public interface ICloudAlertClient
{
    Task<bool> RegisterDeviceAsync(CancellationToken ct = default);
    Task<(int? ServerRuleId, string? Error)> CreateRuleAsync(AlertRule rule, CloudRuleConfig config, CancellationToken ct = default);
    Task<bool> SetRuleEnabledAsync(int serverRuleId, bool isEnabled, CancellationToken ct = default);
    Task<bool> DeleteRuleAsync(int serverRuleId, CancellationToken ct = default);
}

public sealed class CloudAlertClient : ICloudAlertClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public async Task<bool> RegisterDeviceAsync(CancellationToken ct = default)
    {
        try
        {
            var payload = new
            {
                DeviceId = AppSettings.DeviceId,
                FcmToken = AppSettings.FcmToken,
                IsPro = AppSettings.IsPro,
                Platform = "android"
            };

            using var resp = await _http.PostAsJsonAsync(
                $"{AppSettings.ServerBaseUrl}/api/devices/register",
                payload,
                JsonOptions,
                ct);

            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert Cloud] Register error: {ex.Message}");
            return false;
        }
    }

    public async Task<(int? ServerRuleId, string? Error)> CreateRuleAsync(
        AlertRule rule,
        CloudRuleConfig config,
        CancellationToken ct = default)
    {
        try
        {
            // Гарантируем, что устройство зарегистрировано на сервере
            await RegisterDeviceAsync(ct);

            var payload = new
            {
                DeviceId = AppSettings.DeviceId,
                Name = rule.Name,
                AlertType = config.AlertType,
                Exchange = config.Exchange,
                Market = config.Market,
                SideFilter = config.SideFilter,
                Symbol = config.Symbol,
                TargetValue = config.TargetValue,
                TargetPrice = config.TargetPrice,
                WindowMinutes = config.WindowMinutes,
                WalletAddress = config.WalletAddress,
                CooldownSeconds = rule.CooldownSeconds
            };

            using var resp = await _http.PostAsJsonAsync(
                $"{AppSettings.ServerBaseUrl}/api/rules",
                payload,
                JsonOptions,
                ct);

            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                return (null, $"HTTP {(int)resp.StatusCode}: {err}");
            }

            var created = await resp.Content.ReadFromJsonAsync<CreatedRuleResponse>(JsonOptions, ct);
            return (created?.Id, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    public async Task<bool> SetRuleEnabledAsync(int serverRuleId, bool isEnabled, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.PostAsync(
                $"{AppSettings.ServerBaseUrl}/api/rules/{serverRuleId}/enabled/{isEnabled.ToString().ToLowerInvariant()}",
                content: null,
                ct);

            if (!resp.IsSuccessStatusCode)
                System.Diagnostics.Debug.WriteLine($"[WakeAlert Cloud] SetRuleEnabled HTTP {(int)resp.StatusCode}");

            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WakeAlert Cloud] SetRuleEnabled error: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> DeleteRuleAsync(int serverRuleId, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.DeleteAsync(
                $"{AppSettings.ServerBaseUrl}/api/rules/{serverRuleId}",
                ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private sealed record CreatedRuleResponse(int Id);
}