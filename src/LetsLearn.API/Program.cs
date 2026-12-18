using LetsLearn.API.BackgroundServices;
using LetsLearn.API.Middleware;
using LetsLearn.Core.Interfaces;
using LetsLearn.Infrastructure.Data;
using LetsLearn.Infrastructure.Redis;
using LetsLearn.Infrastructure.Repository;
using LetsLearn.Infrastructure.UnitOfWork;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using LetsLearn.UseCases.Services;
using LetsLearn.UseCases.Services.Auth;
using LetsLearn.UseCases.Services.AssignmentResponseService;
using LetsLearn.UseCases.Services.CommentService;
using LetsLearn.UseCases.Services.ConversationService;
using LetsLearn.UseCases.Services.CourseClone;
using LetsLearn.UseCases.Services.CourseSer;
using LetsLearn.UseCases.Services.MessageService;
using LetsLearn.UseCases.Services.QuestionSer;
using LetsLearn.UseCases.Services.QuizResponseService;
using LetsLearn.UseCases.Services.SectionSer;
using LetsLearn.UseCases.Services.UserSer;
using LetsLearn.UseCases.Services.AiQuestionGeneration;
using LetsLearn.UseCases.Services.AiAssignmentGrading;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;
using System.Text;
using LetsLearn.API.Hubs;
using LetsLearn.API.Services;
using LetsLearn.API.DevData;


var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddHttpContextAccessor();
// SignalR — cho phép real-time messaging
builder.Services.AddSignalR();
builder.Services.AddScoped<QuizBattleService>();
builder.Services.AddScoped<VnpayCallbackProcessor>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHostedService<QuizBattleCompletionWorker>();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "LetsLearn.API",
        Version = "v1"
    });

    c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Enter Access Token here"
    });

    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] {}
        }
    });
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings:DefaultConnection must be configured.");

builder.Services.AddDbContext<LetsLearnContext>(options =>
        options.UseNpgsql(connectionString));

builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = builder.Configuration.GetConnectionString("Redis");
    options.InstanceName = "LetsLearn";
});
builder.Services.AddScoped(typeof(IRepository<>), typeof(GenericRepository<>));
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
builder.Services.AddScoped<IRedisCacheService, RedisCacheService>();

// DI for custom repositories
builder.Services.AddScoped<ICourseRepository, CourseRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IConversationRepository, ConversationRepository>();
builder.Services.AddScoped<IMessageRepository, MessageRepository>();
builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
builder.Services.AddScoped<IQuestionRepository, QuestionRepository>();
builder.Services.AddScoped<ICommentRepository, CommentRepository>();
builder.Services.AddScoped<IAssignmentResponseRepository, AssignmentResponseRepository>();
builder.Services.AddScoped<IQuizResponseRepository, QuizResponseRepository>();
builder.Services.AddScoped<IQuizResponseAnswerRepository, QuizResponseAnswerRepository>();
builder.Services.AddScoped<IEnrollmentRepository, EnrollmentRepository>();
builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
builder.Services.AddScoped<ILearningProgressRepository, LearningProgressRepository>();
builder.Services.AddScoped<ITopicProgressRepository, TopicProgressRepository>();

//DI for custom services
builder.Services.AddSingleton<ITokenService, TokenService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IConversationService, ConversationService>();
builder.Services.AddScoped<IMessageService, MessageService>();
builder.Services.AddScoped<IRefreshTokenService, RefreshTokenService>();
builder.Services.AddScoped<IQuestionService, QuestionService>();
builder.Services.AddScoped<ICourseService, CourseService>();
builder.Services.AddScoped<ICommentService, CommentService>();
builder.Services.AddScoped<IAssignmentResponseService, AssignmentResponseService>();
builder.Services.AddScoped<IQuizResponseService, QuizResponseService>();
builder.Services.AddScoped<ICourseFinalExamService, CourseFinalExamService>();
builder.Services.AddScoped<ISectionService, SectionService>();
builder.Services.AddScoped<ITopicService, TopicService>();
builder.Services.AddScoped<INotificationService, NotificationService>();
builder.Services.AddScoped<IPushNotificationDispatcher, ExpoPushNotificationDispatcher>();
builder.Services.AddScoped<ILearningProgressService, LearningProgressService>();
builder.Services.AddScoped<ILearningRecommendationService, LearningRecommendationService>();
builder.Services.AddScoped<ICourseCloneService, CourseCloneService>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddScoped<IMediaService, MediaService>();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddScoped<IDocumentTextExtractor, DocumentTextExtractor>();
builder.Services.AddSingleton<IAssignmentPdfOcrProvider, TesseractAssignmentPdfOcrProvider>();
builder.Services.AddHttpClient("AssignmentSubmissionStorage")
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = false
    });
builder.Services.AddHttpClient(nameof(ExpoPushNotificationDispatcher));
builder.Services.AddScoped<IAssignmentSubmissionExtractor, AssignmentSubmissionExtractor>();
builder.Services.AddScoped<AssignmentGradingPromptBuilder>();
builder.Services.AddScoped<AssignmentGradingResultValidator>();
builder.Services.AddScoped<IAssignmentGradingService, AssignmentGradingService>();
builder.Services.AddScoped<IAiAssignmentGradingJobService, AiAssignmentGradingJobService>();
builder.Services.AddScoped<IAiAssignmentGradingJobProcessor, AiAssignmentGradingJobProcessor>();
builder.Services.AddScoped<IAiAssignmentGradingReviewService, AiAssignmentGradingReviewService>();
builder.Services.AddScoped<IDocumentChunkingService, DocumentChunkingService>();
builder.Services.AddScoped<IAiLlmClient, AiLlmClient>();
builder.Services.AddScoped<IAiEmbeddingClient, AiEmbeddingClient>();
builder.Services.AddScoped<IAiVectorStore, PgvectorAiVectorStore>();
builder.Services.AddSingleton<IAiQuotaService, AiQuotaService>();
builder.Services.AddSingleton<IAiQuestionGenerationJobQueue, AiQuestionGenerationJobQueue>();
builder.Services.AddSingleton<IAiAssignmentGradingJobQueue, AiAssignmentGradingJobQueue>();
builder.Services.AddSingleton<IEmailQueue, EmailQueue>();
builder.Services.AddScoped<IAiQuestionGenerationService, AiQuestionGenerationService>();
builder.Services.AddScoped<IAiChatService, AiChatService>();

builder.Services.AddHostedService<DeadlineReminderBackgroundService>();
builder.Services.AddHostedService<AiQuestionGenerationBackgroundService>();
builder.Services.AddHostedService<AiAssignmentGradingBackgroundService>();
builder.Services.AddHostedService<EmailSendingBackgroundService>();

builder.Services.AddSingleton<CourseFactory>();

var jwtSecret = builder.Configuration["Jwt:Secret"];
if (string.IsNullOrWhiteSpace(jwtSecret) || Encoding.UTF8.GetByteCount(jwtSecret) < 32)
    throw new InvalidOperationException("Jwt:Secret must be configured with at least 32 bytes. Use a secret manager or environment variable.");
if (string.IsNullOrWhiteSpace(builder.Configuration["Jwt:Issuer"]))
    throw new InvalidOperationException("Jwt:Issuer must be configured.");

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = "ManualJwt";
    options.DefaultChallengeScheme = "ManualJwt";
    options.DefaultForbidScheme = "ManualJwt";
})
.AddScheme<AuthenticationSchemeOptions, JwtAuthHandler>("ManualJwt", null);

builder.Services.AddAuthorization();

builder.Services.AddCors(options =>
{
    var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
    options.AddPolicy("AllowFrontend",
        policy => policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()); // AllowCredentials bắt buộc cho SignalR WebSocket
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
// Apply migrations and optional development fixtures only in Development. Production schema
// changes should be run explicitly by the deployment pipeline.
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var services = scope.ServiceProvider;
    var dbContext = services.GetRequiredService<LetsLearnContext>();
    await dbContext.Database.MigrateAsync();
    if (builder.Configuration.GetValue<bool>("DemoData:Enabled"))
        await DemoDataSeeder.SeedAsync(services, app.Logger);
}

app.UseCors("AllowFrontend");

app.UseStaticFiles(); // Enable local file serving for uploads

app.UseAuthentication();

app.UseJwtAuth();

app.UseAuthorization();

app.MapControllers();

// Map SignalR Hub — FE kết nối tới "/hubs/chat"
app.MapHub<ChatHub>("/hubs/chat");
app.MapHub<QuizBattleHub>("/hubs/quiz-battle");

app.Run();
