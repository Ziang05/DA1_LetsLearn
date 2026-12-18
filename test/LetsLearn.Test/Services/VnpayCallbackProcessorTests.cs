using System.Linq.Expressions;
using LetsLearn.API.Services;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using Moq;

namespace LetsLearn.Test.Services;

public class VnpayCallbackProcessorTests
{
    [Fact]
    public async Task InvalidSignatureDoesNotLookUpOrMutatePayment()
    {
        var (processor, unitOfWork, paymentService) = CreateProcessor();
        paymentService.Setup(service => service.ValidateCallback(It.IsAny<IDictionary<string, string>>())).Returns(false);

        var result = await processor.ProcessAsync(Callback());

        Assert.Equal("97", result.ResponseCode);
        unitOfWork.VerifyGet(value => value.Payments, Times.Never);
    }

    [Fact]
    public async Task UnknownOrderReturnsNotFound()
    {
        var (processor, unitOfWork, paymentService) = CreateProcessor();
        paymentService.Setup(service => service.ValidateCallback(It.IsAny<IDictionary<string, string>>())).Returns(true);
        var paymentRepository = new Mock<IRepository<Payment>>();
        paymentRepository.Setup(repository => repository.FindAsync(It.IsAny<Expression<Func<Payment, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<Payment?>());
        unitOfWork.SetupGet(value => value.Payments).Returns(paymentRepository.Object);

        var result = await processor.ProcessAsync(Callback());

        Assert.Equal("01", result.ResponseCode);
    }

    [Fact]
    public async Task AmountMismatchDoesNotChangePayment()
    {
        var payment = NewPayment();
        var (processor, unitOfWork, paymentService) = CreateProcessor(payment);
        paymentService.Setup(service => service.ValidateCallback(It.IsAny<IDictionary<string, string>>())).Returns(true);

        var result = await processor.ProcessAsync(Callback(("vnp_Amount", "50")));

        Assert.Equal("04", result.ResponseCode);
        Assert.Equal("Pending", payment.Status);
        unitOfWork.Verify(value => value.CommitAsync(), Times.Never);
        unitOfWork.Verify(value => value.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task<bool>>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SuccessfulPaymentEnrollsOnceAndStoresTransactionId()
    {
        var payment = NewPayment();
        var enrollmentRepository = new Mock<IEnrollmentRepository>();
        enrollmentRepository.Setup(repository => repository.ExistsAsync(It.IsAny<Expression<Func<Enrollment, bool>>>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var course = new Course { Id = payment.CourseId, TotalJoined = 5 };
        var courseRepository = new Mock<ICourseRepository>();
        courseRepository.Setup(repository => repository.GetByIdAsync(payment.CourseId, It.IsAny<CancellationToken>())).ReturnsAsync(course);
        var (processor, unitOfWork, paymentService) = CreateProcessor(payment, enrollmentRepository, courseRepository.Object);
        paymentService.Setup(service => service.ValidateCallback(It.IsAny<IDictionary<string, string>>())).Returns(true);
        unitOfWork.Setup(value => value.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task<bool>>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<bool>> operation, CancellationToken ct) => operation(ct));

        var result = await processor.ProcessAsync(Callback());

        Assert.Equal("00", result.ResponseCode);
        Assert.Equal("Success", payment.Status);
        Assert.Equal("vnp-transaction-1", payment.TransactionId);
        Assert.NotNull(payment.PaidAt);
        Assert.Equal(6, course.TotalJoined);
        enrollmentRepository.Verify(repository => repository.AddAsync(It.Is<Enrollment>(item => item.StudentId == payment.UserId && item.CourseId == payment.CourseId)), Times.Once);
    }

    [Fact]
    public async Task DuplicateCallbackDoesNotSettleTwice()
    {
        var payment = NewPayment();
        payment.Status = "Success";
        var (processor, unitOfWork, paymentService) = CreateProcessor(payment);
        paymentService.Setup(service => service.ValidateCallback(It.IsAny<IDictionary<string, string>>())).Returns(true);

        var result = await processor.ProcessAsync(Callback());

        Assert.Equal("02", result.ResponseCode);
        unitOfWork.Verify(value => value.ExecuteInTransactionAsync(It.IsAny<Func<CancellationToken, Task<bool>>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static (VnpayCallbackProcessor Processor, Mock<IUnitOfWork> UnitOfWork, Mock<IPaymentService> PaymentService)
        CreateProcessor(Payment? payment = null, Mock<IEnrollmentRepository>? enrollmentRepository = null, ICourseRepository? courseRepository = null)
    {
        payment ??= NewPayment();
        var paymentRepository = new Mock<IRepository<Payment>>();
        paymentRepository.Setup(repository => repository.FindAsync(It.IsAny<Expression<Func<Payment, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Payment?[] { payment });
        enrollmentRepository ??= new Mock<IEnrollmentRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.SetupGet(value => value.Payments).Returns(paymentRepository.Object);
        unitOfWork.SetupGet(value => value.Enrollments).Returns(enrollmentRepository.Object);
        if (courseRepository is not null) unitOfWork.SetupGet(value => value.Course).Returns(courseRepository);
        var paymentService = new Mock<IPaymentService>();
        return (new VnpayCallbackProcessor(paymentService.Object, unitOfWork.Object), unitOfWork, paymentService);
    }

    private static Payment NewPayment() => new()
    {
        Id = Guid.NewGuid(),
        UserId = Guid.NewGuid(),
        CourseId = "course-1",
        OrderId = "order-1",
        Amount = 1m,
        Status = "Pending"
    };

    private static Dictionary<string, string> Callback(params (string Key, string Value)[] overrides)
    {
        var values = new Dictionary<string, string>
        {
            ["vnp_TxnRef"] = "order-1",
            ["vnp_Amount"] = "100",
            ["vnp_ResponseCode"] = "00",
            ["vnp_TransactionStatus"] = "00",
            ["vnp_TransactionNo"] = "vnp-transaction-1"
        };
        foreach (var (key, value) in overrides) values[key] = value;
        return values;
    }
}
