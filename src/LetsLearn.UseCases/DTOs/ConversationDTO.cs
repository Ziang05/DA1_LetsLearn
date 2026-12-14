using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LetsLearn.UseCases.DTOs
{
    public class ConversationDTO
    {
        public Guid Id { get; set; }
        public Guid User1Id { get; set; }
        public Guid User2Id { get; set; }
        public DateTime? UpdatedAt { get; set; }
        // Additive metadata: older clients can ignore these fields. Course group chats
        // reuse the course ID as Conversation.Id and a sentinel in User2Id.
        public string Type { get; set; } = "Direct";
        public string? CourseId { get; set; }
    }
}
