using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using LetsLearn.Infrastructure.Repository;
using LetsLearn.Infrastructure.Data;
using Microsoft.Extensions.Logging;
namespace LetsLearn.Infrastructure.UnitOfWork
{
    public class UnitOfWork : IUnitOfWork
    {
        private readonly LetsLearnContext _context;

        public IRepository<WeatherForecast> WeatherForecasts { get; private set; }

        public ICourseRepository Course { get; private set; }

        public IRepository<CloudinaryFile> CloudinaryFiles { get; private set; }
        public IUserRepository Users { get; private set; }
        public IRefreshTokenRepository RefreshTokens { get; private set; }
        public IMessageRepository Messages { get; private set; }
        public IConversationRepository Conversations { get; private set; }
        public IQuestionRepository Questions { get; }
        public IQuestionChoiceRepository QuestionChoices { get; }
        public ICommentRepository Comments { get; private set; }
        public IAssignmentResponseRepository AssignmentResponses { get; private set; }
        public IQuizResponseRepository QuizResponses { get; private set; }
        public IQuizResponseAnswerRepository QuizResponseAnswers { get; private set; }

        public ISectionRepository Sections { get; private set; }
        public ITopicRepository Topics { get; private set; }
        public ITopicPageRepository TopicPages { get; private set; }
        public ITopicFileRepository TopicFiles { get; private set; }
        public ITopicLinkRepository TopicLinks { get; private set; }
        public ITopicQuizRepository TopicQuizzes { get; private set; }
        public ITopicAssignmentRepository TopicAssignments { get; private set; }
        public ITopicMeetingRepository TopicMeetings { get; private set; }
        public IRepository<TopicMeetingHistory> TopicMeetingHistories { get; private set; }
        public IRepository<TopicQuizQuestion> TopicQuizQuestions { get; private set; }
        public IRepository<TopicQuizQuestionChoice> TopicQuizQuestionChoices { get; private set; }
        public IEnrollmentRepository Enrollments { get; private set; }
        public INotificationRepository Notifications { get; }
        public IRepository<Payment> Payments { get; private set; }
        public IRepository<LectureDocument> LectureDocuments { get; private set; }
        public IRepository<LectureChunk> LectureChunks { get; private set; }
        public IRepository<AiQuestionGenerationJob> AiQuestionGenerationJobs { get; private set; }
        public IRepository<AiGeneratedQuestion> AiGeneratedQuestions { get; private set; }
        public IRepository<AiEvaluationResult> AiEvaluationResults { get; private set; }
        public ILearningProgressRepository LearningProgresses { get; private set; }
        public ITopicProgressRepository TopicProgresses { get; private set; }
        public IRepository<LearningActivityLog> LearningActivityLogs { get; private set; }
        public IRepository<CourseFinalExam> CourseFinalExams { get; private set; }
        public IRepository<CourseCertificate> CourseCertificates { get; private set; }
        public IAssignmentRubricRepository AssignmentRubrics { get; private set; }
        public IAiAssignmentGradingRepository AiAssignmentGradingJobs { get; private set; }
        public IAiAssignmentGradeDraftRepository AiAssignmentGradeDrafts { get; private set; }
        public UnitOfWork(LetsLearnContext context, ILogger<QuestionRepository> questionLogger)
        {
            _context = context;
            WeatherForecasts = new GenericRepository<WeatherForecast>(_context);
            Course = new CourseRepository(_context);
            CloudinaryFiles = new GenericRepository<CloudinaryFile>(_context);
            Users = new UserRepository(_context);
            RefreshTokens = new RefreshTokenRepository(_context);
            Messages = new MessageRepository(_context);
            Conversations = new ConversationRepository(_context);
            Sections = new SectionRepository(_context);
            Topics = new TopicRepository(_context);
            TopicPages = new TopicPageRepository(_context);
            TopicFiles = new TopicFileRepository(_context);
            TopicLinks = new TopicLinkRepository(_context);
            TopicQuizzes = new TopicQuizRepository(_context);
            TopicAssignments = new TopicAssignmentRepository(_context);
            TopicMeetings = new TopicMeetingRepository(_context);
            TopicMeetingHistories = new GenericRepository<TopicMeetingHistory>(_context);
            Questions = new QuestionRepository(_context, questionLogger);
            QuestionChoices = new QuestionChoiceRepository(_context);
            Comments = new CommentRepository(context);
            AssignmentResponses = new AssignmentResponseRepository(_context);
            QuizResponses = new QuizResponseRepository(_context);
            QuizResponseAnswers = new QuizResponseAnswerRepository(_context);
            Enrollments = new EnrollmentRepository(_context);
            TopicQuizQuestions = new TopicQuizQuestionRepository(_context);
            TopicQuizQuestionChoices = new TopicQuizQuestionChoiceRepository(_context);
            Notifications = new NotificationRepository(_context);
            Payments = new GenericRepository<Payment>(_context);
            LectureDocuments = new GenericRepository<LectureDocument>(_context);
            LectureChunks = new GenericRepository<LectureChunk>(_context);
            AiQuestionGenerationJobs = new GenericRepository<AiQuestionGenerationJob>(_context);
            AiGeneratedQuestions = new GenericRepository<AiGeneratedQuestion>(_context);
            AiEvaluationResults = new GenericRepository<AiEvaluationResult>(_context);
            LearningProgresses = new LearningProgressRepository(_context);
            TopicProgresses = new TopicProgressRepository(_context);
            LearningActivityLogs = new GenericRepository<LearningActivityLog>(_context);
            CourseFinalExams = new GenericRepository<CourseFinalExam>(_context);
            CourseCertificates = new GenericRepository<CourseCertificate>(_context);
            AssignmentRubrics = new AssignmentRubricRepository(_context);
            AiAssignmentGradingJobs = new AiAssignmentGradingRepository(_context);
            AiAssignmentGradeDrafts = new AiAssignmentGradeDraftRepository(_context);
        }

        public async Task<int> CommitAsync() =>
            await _context.SaveChangesAsync();

        public async Task<T> ExecuteInTransactionAsync<T>(
            Func<CancellationToken, Task<T>> operation,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(operation);
            await using var transaction = await _context.Database.BeginTransactionAsync(ct);
            try
            {
                var result = await operation(ct);
                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(ct);
                throw;
            }
        }

        public async ValueTask DisposeAsync() =>
            await _context.DisposeAsync();
    }
}
