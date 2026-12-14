using System.Net.Http.Json;
using System.Text.Json;
using LetsLearn.Core.Entities;
using LetsLearn.Infrastructure.Data;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.EntityFrameworkCore;

namespace LetsLearn.API.Services;

public sealed class ExpoPushNotificationDispatcher : IPushNotificationDispatcher
{
    private const string ExpoEndpoint = "https://exp.host/--/api/v2/push/send";
    private readonly LetsLearnContext _db;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ExpoPushNotificationDispatcher> _logger;

    public ExpoPushNotificationDispatcher(LetsLearnContext db, IHttpClientFactory httpClientFactory, ILogger<ExpoPushNotificationDispatcher> logger)
    {
        _db = db;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task DispatchAsync(Guid userId, string title, string message, string? type, Guid? entityId, CancellationToken cancellationToken = default)
    {
        var preference = await _db.NotificationPreferences.AsNoTracking().SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (!IsEnabled(preference, type)) return;

        var devices = await _db.PushDevices.Where(device => device.UserId == userId).ToListAsync(cancellationToken);
        if (devices.Count == 0) return;

        var client = _httpClientFactory.CreateClient(nameof(ExpoPushNotificationDispatcher));
        client.Timeout = TimeSpan.FromSeconds(8);
        var messages = devices.Select(device => new
        {
            to = device.ExpoPushToken,
            title,
            body = message,
            sound = "default",
            data = new { type, entityId, notificationRoute = "/notifications" },
            priority = "high"
        }).ToArray();

        var offset = 0;
        foreach (var batch in messages.Chunk(100))
        {
            try
            {
                using var response = await client.PostAsJsonAsync(ExpoEndpoint, batch, cancellationToken);
                var payload = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                    _logger.LogWarning("Expo push send failed with status {StatusCode}: {Response}", (int)response.StatusCode, payload);

                using var document = JsonDocument.Parse(payload);
                if (document.RootElement.TryGetProperty("data", out var tickets) && tickets.ValueKind == JsonValueKind.Array)
                {
                    var ticketIndex = 0;
                    foreach (var ticket in tickets.EnumerateArray())
                    {
                        if (offset + ticketIndex >= devices.Count) break;
                        var device = devices[offset + ticketIndex++];
                        if (ticket.TryGetProperty("status", out var status) && status.GetString() == "error" &&
                            ticket.TryGetProperty("details", out var details) && details.TryGetProperty("error", out var error) &&
                            error.GetString() == "DeviceNotRegistered")
                            _db.PushDevices.Remove(device);
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _logger.LogWarning(ex, "Could not deliver push notification to a registered device.");
            }
            offset += batch.Length;
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    private static bool IsEnabled(NotificationPreference? preference, string? type)
    {
        if (preference is null) return true;
        var value = type ?? string.Empty;
        if (value.Contains("MESSAGE", StringComparison.OrdinalIgnoreCase) || value.Contains("CHAT", StringComparison.OrdinalIgnoreCase)) return preference.Messages;
        if (value.Contains("REMINDER", StringComparison.OrdinalIgnoreCase) || value.Contains("DEADLINE", StringComparison.OrdinalIgnoreCase)) return preference.Reminders;
        return preference.Learning;
    }
}
