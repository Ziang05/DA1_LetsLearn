namespace LetsLearn.UseCases.ServiceInterfaces;

public interface IPushNotificationDispatcher
{
    Task DispatchAsync(Guid userId, string title, string message, string? type, Guid? entityId, CancellationToken cancellationToken = default);
}
