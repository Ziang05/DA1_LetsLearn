using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using LetsLearn.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace LetsLearn.API.Controllers
{
    [ApiController]
    [Route("[controller]")]
    [Authorize]
    public class NotificationController : ControllerBase
    {
        private readonly INotificationService _service;
        private readonly LetsLearnContext _db;

        public NotificationController(INotificationService service, LetsLearnContext db)
        {
            _service = service;
            _db = db;
        }

        private Guid GetUserId()
        {
            var idStr = User.Claims.First(c => c.Type == "userID").Value;
            return Guid.Parse(idStr);
        }

        // GET: /notification
        [HttpGet]
        public async Task<ActionResult<List<NotificationDto>>> GetNotifications(CancellationToken ct)
        {
            var userId = GetUserId();
            var list = await _service.GetNotificationsAsync(userId, ct);
            return Ok(list);
        }

        // PATCH: /notification/{id}/read
        [HttpPatch("{id:guid}/read")]
        public async Task<ActionResult<NotificationDto>> SetRead(
            Guid id,
            [FromBody] SetReadRequest request,
            CancellationToken ct)
        {
            var ownerId = await _db.Notifications.AsNoTracking().Where(item => item.Id == id).Select(item => (Guid?)item.UserId).SingleOrDefaultAsync(ct);
            if (!ownerId.HasValue) return NotFound();
            if (ownerId.Value != GetUserId()) return Forbid();
            var dto = await _service.MarkAsReadAsync(id, request.IsRead, ct);
            return Ok(dto);
        }

        // DELETE: /notification/{id}
        [HttpDelete("{id:guid}")]
        public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        {
            var ownerId = await _db.Notifications.AsNoTracking().Where(item => item.Id == id).Select(item => (Guid?)item.UserId).SingleOrDefaultAsync(ct);
            if (!ownerId.HasValue) return NotFound();
            if (ownerId.Value != GetUserId()) return Forbid();
            await _service.DeleteNotificationAsync(id, ct);
            return NoContent();
        }

        // POST: /notification
        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<ActionResult<NotificationDto>> Create(
            [FromBody] CreateNotificationRequest request,
            CancellationToken ct)
        {
            var dto = await _service.CreateNotificationAsync(request.UserId, request.Title, request.Message, ct);
            return CreatedAtAction(nameof(GetNotifications), new { }, dto);
        }
    }
}

