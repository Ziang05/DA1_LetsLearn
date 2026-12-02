using System.Linq.Expressions;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using LetsLearn.UseCases.Services.MessageService;
using Moq;

namespace LetsLearn.Test.Services;

public class CourseGroupChatAuthorizationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CourseGroupAccessRequiresEnrollmentUnlessUserOwnsCourse(bool isEnrolled)
    {
        var courseId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var studentId = Guid.NewGuid();
        var conversationRepository = new Mock<IConversationRepository>();
        conversationRepository.Setup(repository => repository.GetByIdAsync(courseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Conversation { Id = courseId, User1Id = ownerId, User2Id = courseId });

        var enrollmentRepository = new Mock<IEnrollmentRepository>();
        enrollmentRepository.Setup(repository => repository.ExistsAsync(It.IsAny<Expression<Func<Enrollment, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Expression<Func<Enrollment, bool>> filter, CancellationToken _) => filter.Compile()(new Enrollment
            {
                CourseId = courseId.ToString(),
                StudentId = isEnrolled ? studentId : Guid.NewGuid()
            }));

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.SetupGet(value => value.Conversations).Returns(conversationRepository.Object);
        unitOfWork.SetupGet(value => value.Enrollments).Returns(enrollmentRepository.Object);
        var service = new MessageService(unitOfWork.Object);

        Assert.Equal(isEnrolled, await service.IsUserInConversationAsync(studentId, courseId));
        Assert.True(await service.IsUserInConversationAsync(ownerId, courseId));
    }
}
