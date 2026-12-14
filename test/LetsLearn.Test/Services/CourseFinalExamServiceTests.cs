using System.Linq.Expressions;
using System.Text.Json;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using LetsLearn.UseCases.Services;
using Moq;

namespace LetsLearn.Test.Services;

public sealed class CourseFinalExamServiceTests
{
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IRepository<CourseFinalExam>> _finalExams = new();
    private readonly Mock<IRepository<CourseCertificate>> _certificates = new();
    private readonly Mock<IQuizResponseRepository> _responses = new();
    private readonly Mock<ISectionRepository> _sections = new();
    private readonly Mock<ITopicRepository> _topics = new();
    private readonly Mock<ITopicProgressRepository> _topicProgress = new();
    private readonly Mock<ICourseRepository> _courses = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly Mock<ILearningProgressService> _progress = new();
    private readonly string _courseId = "english-101";
    private readonly Guid _studentId = Guid.NewGuid();
    private readonly Guid _examTopicId = Guid.NewGuid();
    private readonly Guid _lessonId = Guid.NewGuid();

    public CourseFinalExamServiceTests()
    {
        _unitOfWork.SetupGet(x => x.CourseFinalExams).Returns(_finalExams.Object);
        _unitOfWork.SetupGet(x => x.CourseCertificates).Returns(_certificates.Object);
        _unitOfWork.SetupGet(x => x.QuizResponses).Returns(_responses.Object);
        _unitOfWork.SetupGet(x => x.Sections).Returns(_sections.Object);
        _unitOfWork.SetupGet(x => x.Topics).Returns(_topics.Object);
        _unitOfWork.SetupGet(x => x.TopicProgresses).Returns(_topicProgress.Object);
        _unitOfWork.SetupGet(x => x.Course).Returns(_courses.Object);
        _unitOfWork.SetupGet(x => x.Users).Returns(_users.Object);
        _unitOfWork.Setup(x => x.CommitAsync()).ReturnsAsync(1);

        _finalExams.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<CourseFinalExam, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CourseFinalExam { CourseId = _courseId, TopicId = _examTopicId, PassingScorePercent = 70, IssuerName = "Let's Learn", CertificateTitle = "Course Certificate" });
        _certificates.Setup(x => x.FirstOrDefaultAsync(It.IsAny<Expression<Func<CourseCertificate, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CourseCertificate?)null);
        _sections.Setup(x => x.FindAsync(It.IsAny<Expression<Func<Section, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new Section { Id = Guid.NewGuid(), CourseId = _courseId } });
        _topics.Setup(x => x.GetAllBySectionIdsAsync(It.IsAny<List<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<Topic>)new[] { new Topic { Id = _lessonId } });
        _topicProgress.Setup(x => x.GetByStudentAndCourseAsync(_studentId, _courseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<TopicProgress> { new() { TopicId = _lessonId, Status = "completed" } });
    }

    [Fact]
    public async Task PassingFinalExamIssuesOneCertificateWithCourseSnapshot()
    {
        CourseCertificate? issued = null;
        _certificates.Setup(x => x.AddAsync(It.IsAny<CourseCertificate>()))
            .Callback<CourseCertificate>(certificate => issued = certificate).Returns(Task.CompletedTask);
        _courses.Setup(x => x.GetByIdAsync(_courseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Course { Id = _courseId, Title = "English Foundations" });
        _users.Setup(x => x.GetByIdAsync(_studentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new User { Id = _studentId, Username = "Learner One" });

        var service = new CourseFinalExamService(_unitOfWork.Object, _progress.Object);
        await service.OnAttemptSubmittedAsync(FinishedAttempt(score: 8m));

        Assert.NotNull(issued);
        Assert.Equal("English Foundations", issued.CourseTitle);
        Assert.Equal("Learner One", issued.StudentName);
        Assert.Equal("Course Certificate", issued.CertificateTitle);
        Assert.Equal(80m, issued.ScorePercent);
        Assert.Equal(32, issued.VerificationCode.Length);
        _certificates.Verify(x => x.AddAsync(It.IsAny<CourseCertificate>()), Times.Once);
    }

    [Fact]
    public async Task FailingFinalExamDoesNotIssueCertificate()
    {
        var service = new CourseFinalExamService(_unitOfWork.Object, _progress.Object);
        await service.OnAttemptSubmittedAsync(FinishedAttempt(score: 6.9m));

        _certificates.Verify(x => x.AddAsync(It.IsAny<CourseCertificate>()), Times.Never);
        _unitOfWork.Verify(x => x.CommitAsync(), Times.Never);
    }

    [Fact]
    public async Task RepeatedFinalExamRequestReturnsOriginalAttemptWithoutSpendingAnotherAttempt()
    {
        const string requestId = "same-request-retried-after-timeout";
        var original = FinishedAttempt(score: 5m);
        original.IdempotencyKey = requestId;
        var config = new CourseFinalExam { CourseId = _courseId, TopicId = _examTopicId, PassingScorePercent = 70, AttemptLimit = 1 };
        _finalExams.Setup(x => x.GetByIdAsync(_courseId, It.IsAny<CancellationToken>())).ReturnsAsync(config);
        _responses.Setup(x => x.FindByTopicIdAndStudentIdWithAnswersAsync(_examTopicId, _studentId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<QuizResponse> { original });
        _responses.Setup(x => x.FindAsync(It.IsAny<Expression<Func<QuizResponse, bool>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QuizResponse?[] { original });

        var service = new CourseFinalExamService(_unitOfWork.Object, _progress.Object);
        var result = await service.SubmitAsync(_courseId, _studentId, new SubmitFinalExamRequest { RequestId = requestId });

        Assert.False(result.Passed);
        Assert.Equal(50m, result.ScorePercent);
        Assert.Equal(1, result.AttemptsUsed);
        _responses.Verify(x => x.AddAsync(It.IsAny<QuizResponse>()), Times.Never);
    }

    [Fact]
    public async Task CourseOwnerCanRevokeCertificateAndVerificationBecomesInvalid()
    {
        var teacherId = Guid.NewGuid();
        var certificate = new CourseCertificate { Id = Guid.NewGuid(), CourseId = _courseId, StudentId = _studentId };
        _certificates.Setup(x => x.GetByIdAsync(certificate.Id, It.IsAny<CancellationToken>())).ReturnsAsync(certificate);
        _courses.Setup(x => x.GetByIdAsync(_courseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Course { Id = _courseId, CreatorId = teacherId, Title = "English Foundations" });

        var service = new CourseFinalExamService(_unitOfWork.Object, _progress.Object);
        var result = await service.RevokeCertificateAsync(certificate.Id, teacherId, "Teacher", "Exam result was invalidated");

        Assert.False(result.IsValid);
        Assert.Equal("Exam result was invalidated", result.RevocationReason);
        Assert.NotNull(certificate.RevokedAt);
        _unitOfWork.Verify(x => x.CommitAsync(), Times.Once);
    }

    private QuizResponse FinishedAttempt(decimal score)
    {
        var question = new Question { Id = Guid.NewGuid(), DefaultMark = 10m, Type = "Multiple Choice" };
        return new QuizResponse
        {
            Id = Guid.NewGuid(), TopicId = _examTopicId, StudentId = _studentId, Status = "Finished",
            Answers = new List<QuizResponseAnswer>
            {
                new() { Question = JsonSerializer.Serialize(question), Mark = score }
            }
        };
    }
}
