using LetsLearn.API.Middleware;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using LetsLearn.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Security.Claims;
using System.Threading.Tasks;

namespace LetsLearn.API.Hubs
{
    // ─── Contract (shared interface between FE & BE) ──────────────────────────
    // FE sẽ nhận sự kiện "ReceiveMessage" với payload ChatMessageDto
    // FE sẽ gọi hub method "JoinConversation" và "SendMessage"

    /// <summary>
    /// DTO gửi qua SignalR — cả BE và FE đều dùng cùng cấu trúc này.
    /// </summary>
    public class ChatMessageDto
    {
        public Guid Id { get; set; }
        public Guid ConversationId { get; set; }
        public Guid SenderId { get; set; }
        public string SenderName { get; set; } = string.Empty;
        public string SenderAvatar { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string? ImageUrl { get; set; }
        public string? FileUrl { get; set; }
        public string? FileName { get; set; }
        public DateTime Timestamp { get; set; }
    }

    // ─── Hub ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// ChatHub xử lý real-time messaging qua SignalR.
    /// Dùng lại IMessageService và IConversationService sẵn có.
    /// </summary>
    [Authorize]
    public class ChatHub : Hub
    {
        private readonly IMessageService _messageService;
        private readonly IUserService _userService;
        private readonly LetsLearnContext _db;
        private readonly IServiceScopeFactory _scopeFactory;

        public ChatHub(IMessageService messageService, IUserService userService, LetsLearnContext db, IServiceScopeFactory scopeFactory)
        {
            _messageService = messageService;
            _userService = userService;
            _db = db;
            _scopeFactory = scopeFactory;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        /// <summary>Lấy userId từ JWT claim được inject bởi JwtAuthMiddleware.</summary>
        private Guid GetUserId()
        {
            var raw = Context.GetHttpContext()?.User?.FindFirst("userID")?.Value;
            if (string.IsNullOrEmpty(raw) || !Guid.TryParse(raw, out var id))
                throw new HubException("Unauthorized: invalid token or session expired.");
            return id;
        }

        // ── Hub Methods (FE → BE) ─────────────────────────────────────────────

        /// <summary>
        /// Bước 1: FE gọi để tham gia vào group SignalR tương ứng với conversationId.
        /// Chỉ cho phép nếu user thực sự là thành viên của conversation (kiểm tra DB).
        /// </summary>
        public async Task JoinConversation(string conversationId)
        {
            try
            {
                var userId = GetUserId();

                if (!Guid.TryParse(conversationId, out var convGuid))
                    throw new HubException("Invalid conversationId.");

                // Tái dụng logic kiểm tra quyền truy cập từ MessageService
                var hasAccess = await _messageService.IsUserInConversationAsync(userId, convGuid);
                if (!hasAccess)
                    throw new HubException("Access denied: you are not part of this conversation.");

                // Thêm connection hiện tại vào SignalR group
                await Groups.AddToGroupAsync(Context.ConnectionId, conversationId);

                // Thông báo cho chính client biết join thành công
                await Clients.Caller.SendAsync("Joined", conversationId);
            }
            catch (HubException) { throw; }
            catch (Exception ex)
            {
                throw new HubException($"Failed to join conversation: {ex.Message}");
            }
        }

        /// <summary>
        /// Bước 2: FE gọi để gửi tin nhắn.
        /// BE lưu vào DB (tái dùng MessageService) rồi broadcast tới tất cả thành viên trong group.
        /// </summary>
        public async Task SendMessage(string conversationId, string content, string? imageUrl = null, string? fileUrl = null, string? fileName = null)
        {
            try
            {
                var userId = GetUserId();

                if (!Guid.TryParse(conversationId, out var convGuid))
                    throw new HubException("Invalid conversationId.");

                if (string.IsNullOrWhiteSpace(content) && string.IsNullOrEmpty(imageUrl) && string.IsNullOrEmpty(fileUrl))
                    throw new HubException("Message content cannot be empty.");

                // Kiểm tra quyền
                var hasAccess = await _messageService.IsUserInConversationAsync(userId, convGuid);
                if (!hasAccess)
                    throw new HubException("Access denied.");

                // Lưu vào database — tái dùng MessageService sẵn có
                var request = new CreateMessageRequest
                {
                    ConversationId = convGuid,
                    Content = content?.Trim() ?? string.Empty,
                    ImageUrl = imageUrl,
                    FileUrl = fileUrl,
                    FileName = fileName
                };
                var savedMessageId = await _messageService.CreateMessageAsync(request, userId);

                // Lấy thông tin sender để gửi kèm cho FE
                var sender = await _userService.GetByIdAsync(userId);

                var payload = new ChatMessageDto
                {
                    Id = savedMessageId, // ✅ Dùng ID thật từ DB, không tạo Guid giả
                    ConversationId = convGuid,
                    SenderId = userId,
                    SenderName = sender.Username ?? "Unknown",
                    SenderAvatar = sender.Avatar ?? "",
                    Content = content?.Trim() ?? string.Empty,
                    ImageUrl = imageUrl,
                    FileUrl = fileUrl,
                    FileName = fileName,
                    Timestamp = DateTime.UtcNow
                };

                // Broadcast tới TẤT CẢ thành viên trong group (kể cả người gửi)
                await Clients.Group(conversationId).SendAsync("ReceiveMessage", payload);
                try
                {
                    var recipients = await GetOtherParticipantsAsync(convGuid, userId);
                    await Task.WhenAll(recipients.Select(recipient => DispatchChatPushAsync(
                        recipient, sender.Username ?? "Someone", convGuid)));
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Push notification for chat message could not be queued: {ex.Message}");
                }
            }
            catch (HubException) { throw; }
            catch (Exception ex)
            {
                throw new HubException($"Failed to send message: {ex.Message}");
            }
        }

        private async Task DispatchChatPushAsync(Guid recipientId, string senderName, Guid conversationId)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var dispatcher = scope.ServiceProvider.GetRequiredService<IPushNotificationDispatcher>();
            await dispatcher.DispatchAsync(recipientId, "New message", $"{senderName} sent you a message.", "CHAT_MESSAGE", conversationId);
        }

        private async Task<List<Guid>> GetOtherParticipantsAsync(Guid conversationId, Guid senderId)
        {
            var conversation = await _db.Conversations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == conversationId);
            if (conversation is not null && conversation.User2Id != Guid.Empty && conversation.User2Id != conversation.Id)
                return new[] { conversation.User1Id, conversation.User2Id }.Where(id => id != senderId).Distinct().ToList();

            var courseId = conversation?.Id.ToString() ?? conversationId.ToString();
            var course = await _db.Courses.AsNoTracking().SingleOrDefaultAsync(item => item.Id == courseId);
            if (course is null) return new List<Guid>();

            var students = await _db.Enrollments.AsNoTracking()
                .Where(enrollment => enrollment.CourseId == courseId)
                .Select(enrollment => enrollment.StudentId)
                .ToListAsync();
            return students.Append(course.CreatorId).Where(id => id != senderId).Distinct().ToList();
        }

        /// <summary>Rời khỏi group khi ngắt kết nối.</summary>
        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            // SignalR tự dọn dẹp group membership khi disconnect — không cần làm gì thêm
            await base.OnDisconnectedAsync(exception);
        }
    }
}
