using System.Linq.Expressions;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using LetsLearn.UseCases.Services.ConversationService;
using Moq;

namespace LetsLearn.Test.Services;

public class ConversationMetadataTests
{
    [Fact]
    public async Task MarksCourseSentinelAsGroupAndDirectConversationAsDirect()
    {
        var userId = Guid.NewGuid();
        var courseId = Guid.NewGuid();
        var directId = Guid.NewGuid();
        var userRepository = new Mock<IUserRepository>();
        userRepository.Setup(repository => repository.ExistsAsync(It.IsAny<Expression<Func<User, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var conversationRepository = new Mock<IConversationRepository>();
        conversationRepository.Setup(repository => repository.FindAllByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Conversation>
            {
                new() { Id = courseId, User1Id = Guid.NewGuid(), User2Id = courseId },
                new() { Id = directId, User1Id = userId, User2Id = Guid.NewGuid() },
            });

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.SetupGet(value => value.Users).Returns(userRepository.Object);
        unitOfWork.SetupGet(value => value.Conversations).Returns(conversationRepository.Object);
        var service = new ConversationService(unitOfWork.Object);

        var result = (await service.GetAllByUserIdAsync(userId)).ToDictionary(item => item.Id);

        Assert.Equal("Group", result[courseId].Type);
        Assert.Equal(courseId.ToString(), result[courseId].CourseId);
        Assert.Equal("Direct", result[directId].Type);
        Assert.Null(result[directId].CourseId);
    }
}
