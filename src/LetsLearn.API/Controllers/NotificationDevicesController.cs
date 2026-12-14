using System.Security.Claims;
using LetsLearn.Core.Entities;
using LetsLearn.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LetsLearn.API.Controllers;

[ApiController]
[Route("notification")]
[Authorize]
public sealed class NotificationDevicesController : ControllerBase
{
    private readonly LetsLearnContext _db;

    public NotificationDevicesController(LetsLearnContext db) => _db = db;

    private Guid UserId => Guid.Parse(User.FindFirstValue("userID")!);

    [HttpPut("devices")]
    public async Task<IActionResult> RegisterDevice([FromBody] RegisterPushDeviceRequest request, CancellationToken ct)
    {
        var token = request.ExpoPushToken?.Trim();
        if (string.IsNullOrWhiteSpace(token) || token.Length > 255 ||
            !(token.StartsWith("ExponentPushToken[", StringComparison.Ordinal) || token.StartsWith("ExpoPushToken[", StringComparison.Ordinal)))
            return BadRequest(new { message = "A valid Expo push token is required." });
        if (request.Platform is not ("ios" or "android"))
            return BadRequest(new { message = "Platform must be ios or android." });

        var device = await _db.PushDevices.SingleOrDefaultAsync(item => item.ExpoPushToken == token, ct);
        if (device is null)
        {
            device = new PushDevice { Id = Guid.NewGuid(), ExpoPushToken = token, CreatedAt = DateTime.UtcNow };
            _db.PushDevices.Add(device);
        }

        // A token is unique to an app installation; reassign it on account switch.
        device.UserId = UserId;
        device.Platform = request.Platform;
        device.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("devices")]
    public async Task<IActionResult> UnregisterDevice([FromBody] UnregisterPushDeviceRequest request, CancellationToken ct)
    {
        var token = request.ExpoPushToken?.Trim();
        if (string.IsNullOrWhiteSpace(token)) return BadRequest(new { message = "A push token is required." });
        await _db.PushDevices.Where(device => device.UserId == UserId && device.ExpoPushToken == token).ExecuteDeleteAsync(ct);
        return NoContent();
    }

    [HttpGet("preferences")]
    public async Task<ActionResult<NotificationPreferencesResponse>> GetPreferences(CancellationToken ct)
    {
        var userId = UserId;
        var preferences = await _db.NotificationPreferences.AsNoTracking().SingleOrDefaultAsync(item => item.UserId == userId, ct);
        return Ok(preferences is null
            ? new NotificationPreferencesResponse(true, true, true)
            : new NotificationPreferencesResponse(preferences.Learning, preferences.Messages, preferences.Reminders));
    }

    [HttpPut("preferences")]
    public async Task<IActionResult> UpdatePreferences([FromBody] UpdateNotificationPreferencesRequest request, CancellationToken ct)
    {
        var userId = UserId;
        var preferences = await _db.NotificationPreferences.SingleOrDefaultAsync(item => item.UserId == userId, ct);
        if (preferences is null)
        {
            preferences = new NotificationPreference { UserId = userId };
            _db.NotificationPreferences.Add(preferences);
        }
        preferences.Learning = request.Learning;
        preferences.Messages = request.Messages;
        preferences.Reminders = request.Reminders;
        preferences.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }
}

public sealed record RegisterPushDeviceRequest(string ExpoPushToken, string Platform);
public sealed record UnregisterPushDeviceRequest(string ExpoPushToken);
public sealed record UpdateNotificationPreferencesRequest(bool Learning, bool Messages, bool Reminders);
public sealed record NotificationPreferencesResponse(bool Learning, bool Messages, bool Reminders);
