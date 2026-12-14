namespace LetsLearn.Core.Entities;

public class PushDevice
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string ExpoPushToken { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class NotificationPreference
{
    public Guid UserId { get; set; }
    public bool Learning { get; set; } = true;
    public bool Messages { get; set; } = true;
    public bool Reminders { get; set; } = true;
    public DateTime UpdatedAt { get; set; }
}
