using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LetsLearn.Core.Entities;
namespace LetsLearn.Core.Interfaces
{
    public interface IUnitOfWork : IAsyncDisposable
    {
        IRepository<WeatherForecast> WeatherForecasts { get; }
        ICourseRepository Course { get; }
        IRepository<CloudinaryFile> CloudinaryFiles { get; }
        IUserRepository Users { get; }
        IRefreshTokenRepository RefreshTokens { get; }
        IMessageRepository Messages { get; }
        IConversationRepository Conversations { get; }
        IQuestionRepository Questions { get; }
        IQuestionChoiceRepository QuestionChoices { get; }
        ICommentRepository Comments { get; }
        IAssignmentResponseRepository AssignmentResponses { get; }
        IQuizResponseRepository QuizResponses { get; }
        IQuizResponseAnswerRepository QuizResponseAnswers { get; }
        ISectionRepository Sections { get; }
        ITopicRepository Topics { get; }
        ITopicPageRepository TopicPages { get; }
        ITopicFileRepository TopicFiles { get; }
        ITopicLinkRepository TopicLinks { get; }
        ITopicQuizRepository TopicQuizzes { get; }
        ITopicAssignmentRepository TopicAssignments { get; }
        ITopicMeetingRepository TopicMeetings { get; }
        IRepository<TopicMeetingHistory> TopicMeetingHistories { get; }
        IRepository<TopicQuizQuestion> TopicQuizQuestions { get; }
        IRepository<TopicQuizQuestionChoice> TopicQuizQuestionChoices { get; }
        IEnrollmentRepository Enrollments { get; }
        INotificationRepository Notifications { get; }
        IRepository<Payment> Payments { get; }
        IRepository<LectureDocument> LectureDocuments { get; }
        IRepository<LectureChunk> LectureChunks { get; }
        IRepository<AiQuestionGenerationJob> AiQuestionGenerationJobs { get; }
        IRepository<AiGeneratedQuestion> AiGeneratedQuestions { get; }
        IRepository<AiEvaluationResult> AiEvaluationResults { get; }
        ILearningProgressRepository LearningProgresses { get; }
        ITopicProgressRepository TopicProgresses { get; }
        IRepository<LearningActivityLog> LearningActivityLogs { get; }
        IRepository<CourseFinalExam> CourseFinalExams { get; }
        IRepository<CourseCertificate> CourseCertificates { get; }
        IAssignmentRubricRepository AssignmentRubrics { get; }
        IAiAssignmentGradingRepository AiAssignmentGradingJobs { get; }
        IAiAssignmentGradeDraftRepository AiAssignmentGradeDrafts { get; }
        Task<int> CommitAsync();
        Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default);
    }
}
