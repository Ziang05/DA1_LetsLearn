using System.Globalization;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using LetsLearn.UseCases.ServiceInterfaces;

namespace LetsLearn.API.Services;

public sealed record VnpayCallbackResult(string ResponseCode, string Message, string? PaymentStatus = null, string? CourseId = null);

/// <summary>
/// Verifies and applies both the browser return and server-to-server VNPay IPN.
/// Payment state changes only after signature, order, and amount validation.
/// </summary>
public sealed class VnpayCallbackProcessor(IPaymentService paymentService, IUnitOfWork unitOfWork)
{
    public async Task<VnpayCallbackResult> ProcessAsync(
        IDictionary<string, string> callback,
        CancellationToken cancellationToken = default)
    {
        if (!paymentService.ValidateCallback(callback))
            return new("97", "Invalid signature.");

        var orderId = GetValue(callback, "vnp_TxnRef");
        if (string.IsNullOrWhiteSpace(orderId))
            return new("01", "Order not found.");

        var payment = (await unitOfWork.Payments.FindAsync(
            item => item.OrderId == orderId,
            cancellationToken)).FirstOrDefault();
        if (payment is null)
            return new("01", "Order not found.");

        var expectedAmount = (long)(payment.Amount * 100m);
        if (!long.TryParse(GetValue(callback, "vnp_Amount"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var callbackAmount) || callbackAmount != expectedAmount)
            return new("04", "Payment amount does not match the order.", payment.Status, payment.CourseId);

        if (!string.Equals(payment.Status, "Pending", StringComparison.OrdinalIgnoreCase))
            return new("02", "Order was already processed.", payment.Status, payment.CourseId);

        var succeeded = GetValue(callback, "vnp_ResponseCode") == "00"
            && GetValue(callback, "vnp_TransactionStatus") == "00";

        if (!succeeded)
        {
            payment.Status = "Failed";
            await unitOfWork.CommitAsync();
            return new("00", "Payment result recorded.", payment.Status, payment.CourseId);
        }

        var transactionId = GetValue(callback, "vnp_TransactionNo");
        if (string.IsNullOrWhiteSpace(transactionId))
            return new("99", "VNPay transaction number is missing.", payment.Status, payment.CourseId);

        payment.Status = "Success";
        payment.TransactionId = transactionId;
        payment.PaidAt = DateTime.UtcNow;

        await unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var enrollmentExists = await unitOfWork.Enrollments.ExistsAsync(
                enrollment => enrollment.CourseId == payment.CourseId && enrollment.StudentId == payment.UserId, ct);
            if (!enrollmentExists)
            {
                var course = await unitOfWork.Course.GetByIdAsync(payment.CourseId, ct)
                    ?? throw new InvalidOperationException("The paid course no longer exists.");
                await unitOfWork.Enrollments.AddAsync(new Enrollment
                {
                    StudentId = payment.UserId,
                    CourseId = payment.CourseId,
                    JoinDate = DateTime.UtcNow
                });
                course.TotalJoined += 1;
            }
            return true;
        }, cancellationToken);

        return new("00", "Payment result recorded.", payment.Status, payment.CourseId);
    }

    private static string? GetValue(IDictionary<string, string> callback, string key)
        => callback.TryGetValue(key, out var value) ? value : null;
}
