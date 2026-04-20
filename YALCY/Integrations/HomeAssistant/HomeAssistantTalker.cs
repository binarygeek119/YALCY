using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using YALCY.Integrations.StageKit;
using YALCY.Usb;
using YALCY.ViewModels;
using YALCY.Views.Components;

namespace YALCY.Integrations.HomeAssistant;

public sealed class HomeAssistantTalker : IDisposable
{
    private readonly HttpClient _httpClient = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, (bool IsOn, int R, int G, int B)> _lastStates = new();
    private readonly ConcurrentDictionary<string, string> _preferredColorMode = new();
    private MainWindowViewModel? _mainViewModel;
    private string _baseUrl = string.Empty;
    private string _token = string.Empty;
    private List<string> _entityIds = new();

    public async Task EnableHomeAssistantAsync(
        bool isEnabled,
        string? homeAssistantUrl,
        string? homeAssistantToken,
        string? lightEntityIds,
        MainWindowViewModel? viewModel = null)
    {
        if (viewModel != null)
        {
            _mainViewModel = viewModel;
        }

        if (_mainViewModel == null)
        {
            return;
        }

        if (!isEnabled)
        {
            UsbDeviceMonitor.OnStageKitCommand -= SendRequest;
            _lastStates.Clear();
            _mainViewModel.HomeAssistantStatus = "Home Assistant status: Disabled.";
            StatusFooter.UpdateStatus("Home Assistant", IntegrationStatus.Off);
            return;
        }

        StatusFooter.UpdateStatus("Home Assistant", IntegrationStatus.Connecting);
        _mainViewModel.HomeAssistantStatus = "Home Assistant status: Validating connection...";
        _mainViewModel.HomeAssistantMessage = string.Empty;

        var normalizedUrl = (homeAssistantUrl ?? string.Empty).Trim().TrimEnd('/');
        var normalizedToken = (homeAssistantToken ?? string.Empty).Trim();
        var entities = ParseEntityIds(lightEntityIds);

        if (string.IsNullOrWhiteSpace(normalizedUrl) || string.IsNullOrWhiteSpace(normalizedToken))
        {
            _mainViewModel.HomeAssistantMessage = "Enter Home Assistant URL and long-lived token.";
            StatusFooter.UpdateStatus("Home Assistant", IntegrationStatus.Error);
            return;
        }

        if (entities.Count == 0)
        {
            _mainViewModel.HomeAssistantMessage = "Provide one or more Home Assistant entity ids, e.g. light.living_room or switch.accent_lamp.";
            StatusFooter.UpdateStatus("Home Assistant", IntegrationStatus.Error);
            return;
        }

        _baseUrl = normalizedUrl;
        _token = normalizedToken;
        _entityIds = entities;

        var ok = await ValidateConnectionAsync();
        if (!ok)
        {
            StatusFooter.UpdateStatus("Home Assistant", IntegrationStatus.Error);
            return;
        }

        UsbDeviceMonitor.OnStageKitCommand -= SendRequest;
        UsbDeviceMonitor.OnStageKitCommand += SendRequest;
        StatusFooter.UpdateStatus("Home Assistant", IntegrationStatus.Connected);
        _mainViewModel.HomeAssistantStatus = $"Home Assistant status: Connected ({_entityIds.Count} light(s) mapped).";
    }

    public async Task ValidateHomeAssistantAsync(
        string? homeAssistantUrl,
        string? homeAssistantToken,
        string? lightEntityIds,
        MainWindowViewModel? viewModel = null)
    {
        if (viewModel != null)
        {
            _mainViewModel = viewModel;
        }

        if (_mainViewModel == null)
        {
            return;
        }

        _baseUrl = (homeAssistantUrl ?? string.Empty).Trim().TrimEnd('/');
        _token = (homeAssistantToken ?? string.Empty).Trim();
        _entityIds = ParseEntityIds(lightEntityIds);
        await ValidateConnectionAsync();
    }

    private async Task<bool> ValidateConnectionAsync()
    {
        if (_mainViewModel == null)
        {
            return false;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/api/");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            using var response = await _httpClient.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                _mainViewModel.HomeAssistantStatus = "Home Assistant status: Authentication failed.";
                _mainViewModel.HomeAssistantMessage =
                    $"HA returned {(int)response.StatusCode} ({response.ReasonPhrase}).";
                return false;
            }

            _mainViewModel.HomeAssistantStatus = "Home Assistant status: API reachable.";
            _mainViewModel.HomeAssistantMessage = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            _mainViewModel.HomeAssistantStatus = "Home Assistant status: Unable to reach API.";
            _mainViewModel.HomeAssistantMessage = ex.Message;
            return false;
        }
    }

    private static List<string> ParseEntityIds(string? raw)
    {
        return (raw ?? string.Empty)
            .Split(new[] { ',', '\n', '\r', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Contains('.', StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
    }

    private void SendRequest(StageKitTalker.CommandId commandId, byte parameter)
    {
        if (_entityIds.Count == 0 || string.IsNullOrWhiteSpace(_baseUrl) || string.IsNullOrWhiteSpace(_token))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await _sendLock.WaitAsync();
            try
            {
                var (r, g, b) = ToRgb(commandId);
                var colorName = ToColorName(commandId);
                var hsColor = ToHsColor(commandId);

                for (var i = 0; i < _entityIds.Count; i++)
                {
                    var entityId = _entityIds[i];
                    var isOn = (parameter & (1 << i)) != 0;
                    var state = (isOn, r, g, b);

                    if (_lastStates.TryGetValue(entityId, out var previous) && previous == state)
                    {
                        continue;
                    }

                    var domain = entityId.Split('.', 2)[0].Trim().ToLowerInvariant();
                    var endpoint = isOn ? "turn_on" : "turn_off";
                    var serviceDomain = IsDomainColorCapable(domain) ? domain : "homeassistant";
                    var success = await SendStateWithFallbackAsync(entityId, serviceDomain, endpoint, isOn, r, g, b, hsColor, colorName);
                    if (success)
                    {
                        _lastStates[entityId] = state;
                    }
                }
            }
            catch (Exception ex)
            {
                if (_mainViewModel != null)
                {
                    _mainViewModel.HomeAssistantMessage = $"Home Assistant send error: {ex.Message}";
                    StatusFooter.UpdateStatus("Home Assistant", IntegrationStatus.Error);
                }
            }
            finally
            {
                _sendLock.Release();
            }
        });
    }

    private static (int R, int G, int B) ToRgb(StageKitTalker.CommandId commandId)
    {
        return commandId switch
        {
            StageKitTalker.CommandId.BlueLeds => (0, 0, 255),
            StageKitTalker.CommandId.GreenLeds => (0, 255, 0),
            StageKitTalker.CommandId.RedLeds => (255, 0, 0),
            StageKitTalker.CommandId.YellowLeds => (255, 255, 0),
            _ => (0, 0, 0)
        };
    }

    private static string ToColorName(StageKitTalker.CommandId commandId)
    {
        return commandId switch
        {
            StageKitTalker.CommandId.BlueLeds => "blue",
            StageKitTalker.CommandId.GreenLeds => "green",
            StageKitTalker.CommandId.RedLeds => "red",
            StageKitTalker.CommandId.YellowLeds => "yellow",
            _ => "white"
        };
    }

    private static int[] ToHsColor(StageKitTalker.CommandId commandId)
    {
        return commandId switch
        {
            StageKitTalker.CommandId.BlueLeds => new[] { 240, 100 },
            StageKitTalker.CommandId.GreenLeds => new[] { 120, 100 },
            StageKitTalker.CommandId.RedLeds => new[] { 0, 100 },
            StageKitTalker.CommandId.YellowLeds => new[] { 60, 100 },
            _ => new[] { 0, 0 }
        };
    }

    private static bool IsDomainColorCapable(string domain)
    {
        return domain == "light";
    }

    private async Task<bool> SendStateWithFallbackAsync(
        string entityId,
        string serviceDomain,
        string endpoint,
        bool isOn,
        int r,
        int g,
        int b,
        int[] hsColor,
        string colorName)
    {
        if (!isOn)
        {
            return await SendServiceCallAsync(serviceDomain, endpoint, JsonSerializer.Serialize(new { entity_id = entityId }), entityId);
        }

        if (serviceDomain != "light")
        {
            return await SendServiceCallAsync(serviceDomain, endpoint, JsonSerializer.Serialize(new { entity_id = entityId }), entityId);
        }

        var modes = BuildModeOrder(entityId);
        foreach (var mode in modes)
        {
            string payload = mode switch
            {
                "rgb" => JsonSerializer.Serialize(new
                {
                    entity_id = entityId,
                    rgb_color = new[] { r, g, b },
                    brightness_pct = 100,
                    transition = 0
                }),
                "hs" => JsonSerializer.Serialize(new
                {
                    entity_id = entityId,
                    hs_color = hsColor,
                    brightness_pct = 100,
                    transition = 0
                }),
                "name" => JsonSerializer.Serialize(new
                {
                    entity_id = entityId,
                    color_name = colorName,
                    brightness_pct = 100,
                    transition = 0
                }),
                _ => JsonSerializer.Serialize(new
                {
                    entity_id = entityId,
                    brightness_pct = 100,
                    transition = 0
                })
            };

            var success = await SendServiceCallAsync(serviceDomain, endpoint, payload, entityId, mode);
            if (success)
            {
                _preferredColorMode[entityId] = mode;
                return true;
            }
        }

        return false;
    }

    private string[] BuildModeOrder(string entityId)
    {
        if (_preferredColorMode.TryGetValue(entityId, out var preferred))
        {
            return preferred switch
            {
                "rgb" => new[] { "rgb", "hs", "name", "plain" },
                "hs" => new[] { "hs", "rgb", "name", "plain" },
                "name" => new[] { "name", "hs", "rgb", "plain" },
                _ => new[] { "plain", "rgb", "hs", "name" }
            };
        }

        return new[] { "rgb", "hs", "name", "plain" };
    }

    private async Task<bool> SendServiceCallAsync(
        string serviceDomain,
        string endpoint,
        string payload,
        string entityId,
        string mode = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/api/services/{serviceDomain}/{endpoint}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        if (_mainViewModel != null)
        {
            var responseBody = await response.Content.ReadAsStringAsync();
            var parsedMessage = ParseHomeAssistantErrorMessage(responseBody);
            var modeSuffix = string.IsNullOrWhiteSpace(mode) ? string.Empty : $" [{mode}]";
            _mainViewModel.HomeAssistantMessage =
                $"Home Assistant send failed for {entityId}{modeSuffix}: {(int)response.StatusCode} {response.ReasonPhrase} {parsedMessage}";
        }

        return false;
    }

    private static string ParseHomeAssistantErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            var parsed = JToken.Parse(body);
            var message = parsed["message"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(message))
            {
                return message;
            }
        }
        catch
        {
            // keep original body if parsing fails
        }

        return body;
    }

    public void Dispose()
    {
        UsbDeviceMonitor.OnStageKitCommand -= SendRequest;
        _sendLock.Dispose();
        _httpClient.Dispose();
    }
}
