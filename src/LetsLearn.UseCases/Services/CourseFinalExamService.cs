using System.Security.Cryptography;
using System.Text.Json;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.EntityFrameworkCore;

namespace LetsLearn.UseCases.Services;

public sealed class CourseFinalExamService : ICourseFinalExamService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILearningProgressService _progressService;

    public CourseFinalExamService(IUnitOfWork unitOfWork, ILearningProgressService progressService)
    {
        _unitOfWork = unitOfWork;
        _progressService = progressService;
    }

    public async Task<CourseFinalExamStatusDto> GetStatusAsync(string courseId, Guid requesterId, string? role, CancellationToken ct = default)
    {
        var course = await _unitOfWork.Course.GetByIdAsync(courseId, ct) ?? throw new KeyNotFoundException("Course not found.");
        var config = await _unitOfWork.CourseFinalExams.FirstOrDefaultAsync(x => x.CourseId == courseId, ct);
        if (config == null) return new CourseFinalExamStatusDto { CourseId = courseId, CourseTitle = course.Title };

        var isStaff = role is "Teacher" or "Admin";
        if (role == "Teacher" && course.CreatorId != requesterId) throw new UnauthorizedAccessException("You do not own this course.");
        var enrollment = await _unitOfWork.Enrollments.FirstOrDefaultAsync(x => x.CourseId == courseId && x.StudentId == requesterId, ct);
        if (!isStaff && enrollment == null) throw new UnauthorizedAccessException("You must be enrolled in this course.");

        var eligible = isStaff || await IsCourseContentCompleteAsync(courseId, config.TopicId, requesterId, ct);
        var attempts = isStaff ? new List<QuizResponse>() : (await _unitOfWork.QuizResponses.FindByTopicIdAndStudentIdWithAnswersAsync(config.TopicId, requesterId, ct)).ToList();
        var latest = attempts.Where(x => string.Equals(x.Status, "Finished", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.CompletedAt).FirstOrDefault();
        decimal? latestScore = latest == null ? null : CalculateScorePercent(latest);
        var cert = isStaff ? null : await _unitOfWork.CourseCertificates.FirstOrDefaultAsync(x => x.CourseId == courseId && x.StudentId == requesterId, ct);
        if (!isStaff && cert == null && latest != null && latestScore >= config.PassingScorePercent)
        {
            await OnAttemptSubmittedAsync(latest, ct);
            cert = await _unitOfWork.CourseCertificates.FirstOrDefaultAsync(x => x.CourseId == courseId && x.StudentId == requesterId, ct);
        }
        var quiz = eligible ? await _unitOfWork.TopicQuizzes.GetWithQuestionsAsync(config.TopicId) : null;

        IReadOnlyList<FinalExamQuestionDto> questions = quiz?.Questions.OrderBy(x => x.QuestionName).Select(MapQuestion).ToList()
            ?? (IReadOnlyList<FinalExamQuestionDto>)Array.Empty<FinalExamQuestionDto>();
        return new CourseFinalExamStatusDto
        {
            CourseId = courseId,
            Configured = true,
            Unlocked = eligible,
            LockedReason = eligible ? null : "Complete every course lesson before starting the final exam.",
            TopicId = config.TopicId,
            CourseTitle = course.Title,
            CertificateTitle = config.CertificateTitle,
            IssuerName = config.IssuerName,
            PassingScorePercent = config.PassingScorePercent,
            AttemptLimit = config.AttemptLimit,
            AttemptsUsed = attempts.Count,
            LatestScorePercent = latestScore,
            Certificate = cert == null ? null : MapCertificate(cert),
            Questions = questions
        };
    }

    public async Task<CourseFinalExamStatusDto> ConfigureAsync(string courseId, Guid requesterId, string? role, ConfigureCourseFinalExamRequest request, CancellationToken ct = default)
    {
        var course = await _unitOfWork.Course.GetByIdAsync(courseId, ct) ?? throw new KeyNotFoundException("Course not found.");
        EnsureCourseManager(course, requesterId, role);
        if (request.PassingScorePercent is < 1 or > 100) throw new ArgumentException("Passing score must be between 1 and 100 percent.");
        if (request.AttemptLimit is < 1 or > 20) throw new ArgumentException("Attempt limit must be between 1 and 20.");
        if (string.IsNullOrWhiteSpace(request.CertificateTitle) || request.CertificateTitle.Trim().Length > 160) throw new ArgumentException("Certificate title is required and must be at most 160 characters.");
        if (string.IsNullOrWhiteSpace(request.IssuerName) || request.IssuerName.Trim().Length > 160) throw new ArgumentException("Issuer name is required and must be at most 160 characters.");

        var topic = await _unitOfWork.Topics.GetByIdAsync(request.TopicId, ct) ?? throw new KeyNotFoundException("Final exam topic not found.");
        var section = await _unitOfWork.Sections.GetByIdAsync(topic.SectionId, ct) ?? throw new KeyNotFoundException("Topic section not found.");
        if (section.CourseId != courseId) throw new ArgumentException("Final exam must belong to this course.");
        if (!string.Equals(topic.Type, "quiz", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Final exam must use a quiz topic.");
        var quiz = await _unitOfWork.TopicQuizzes.GetWithQuestionsAsync(topic.Id) ?? throw new ArgumentException("The selected quiz has no quiz data.");
        if (quiz.Questions.Count == 0) throw new ArgumentException("The final exam must contain at least one question.");
        if (quiz.Questions.Any(q => q.DefaultMark is null or <= 0)) throw new ArgumentException("Every final exam question must have a positive mark.");
        if (await _unitOfWork.QuizResponses.ExistsAsync(x => x.TopicId == topic.Id, ct))
            throw new InvalidOperationException("Choose a quiz that has not been attempted yet so earlier practice attempts do not count toward the final exam.");
        if (await _unitOfWork.CourseFinalExams.ExistsAsync(x => x.TopicId == topic.Id && x.CourseId != courseId, ct))
            throw new InvalidOperationException("This quiz is already configured as another course's final exam.");

        var current = await _unitOfWork.CourseFinalExams.GetByIdAsync(courseId, ct);
        var isNew = current == null;
        if (current != null && current.TopicId != request.TopicId)
        {
            var attempts = await _unitOfWork.QuizResponses.FindAsync(x => x.TopicId == current.TopicId, ct);
            if (attempts.Any()) throw new InvalidOperationException("The final exam cannot be replaced after a learner has started it.");
            current.TopicId = request.TopicId;
        }
        current ??= new CourseFinalExam { CourseId = courseId };
        current.TopicId = request.TopicId;
        current.PassingScorePercent = request.PassingScorePercent;
        current.AttemptLimit = request.AttemptLimit;
        current.CertificateTitle = request.CertificateTitle.Trim();
        current.IssuerName = request.IssuerName.Trim();
        current.UpdatedAt = DateTime.UtcNow;
        if (isNew) await _unitOfWork.CourseFinalExams.AddAsync(current!);
        await _unitOfWork.CommitAsync();
        await _progressService.RecalculateCourseProgressAsync(courseId, requesterId, ct);
        return await GetStatusAsync(courseId, requesterId, role, ct);
    }

    public async Task<FinalExamSubmissionResultDto> SubmitAsync(string courseId, Guid studentId, SubmitFinalExamRequest request, CancellationToken ct = default)
    {
        var config = await _unitOfWork.CourseFinalExams.GetByIdAsync(courseId, ct) ?? throw new KeyNotFoundException("This course does not have a final exam.");
        var requestId = request.RequestId?.Trim();
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 80)
            throw new ArgumentException("A valid requestId is required to submit the final exam.");

        var priorAttempts = await _unitOfWork.QuizResponses.FindByTopicIdAndStudentIdWithAnswersAsync(config.TopicId, studentId, ct);
        var previousResponse = priorAttempts.FirstOrDefault(x => string.Equals(x.IdempotencyKey, requestId, StringComparison.Ordinal));
        if (previousResponse != null)
        {
            await OnAttemptSubmittedAsync(previousResponse, ct);
            return await BuildSubmissionResultAsync(previousResponse, config, studentId, ct);
        }

        await EnsureCanAttemptAsync(config.TopicId, studentId, ct);
        var quiz = await _unitOfWork.TopicQuizzes.GetWithQuestionsAsync(config.TopicId) ?? throw new KeyNotFoundException("Final exam quiz not found.");
        if (request.Answers.Count != quiz.Questions.Count || request.Answers.Select(x => x.TopicQuizQuestionId).Distinct().Count() != quiz.Questions.Count)
            throw new ArgumentException("Answer every final exam question exactly once.");

        var response = new QuizResponse
        {
            Id = Guid.NewGuid(), StudentId = studentId, TopicId = config.TopicId,
            IdempotencyKey = requestId,
            Status = "Finished", StartedAt = DateTime.UtcNow, CompletedAt = DateTime.UtcNow,
            Answers = new List<QuizResponseAnswer>()
        };
        foreach (var input in request.Answers)
        {
            var topicQuestion = quiz.Questions.FirstOrDefault(x => x.Id == input.TopicQuizQuestionId)
                ?? throw new ArgumentException("An answer refers to a question outside this final exam.");
            var snapshot = CreateQuestionSnapshot(topicQuestion);
            var mark = QuizAnswerScorer.CalculateMark(snapshot, input.Answer);
            if (mark == null) throw new ArgumentException("A final exam answer has an invalid format.");
            response.Answers.Add(new QuizResponseAnswer
            {
                Id = Guid.NewGuid(), QuizResponseId = response.Id,
                Question = JsonSerializer.Serialize(snapshot), Answer = input.Answer, Mark = mark
            });
        }

        await _unitOfWork.QuizResponses.AddAsync(response);
        await _unitOfWork.LearningActivityLogs.AddAsync(new LearningActivityLog
        {
            Id = Guid.NewGuid(), UserId = studentId, CourseId = courseId, TopicId = config.TopicId,
            EventType = "final_exam_submitted", EventSource = "course_final_exam",
            Metadata = JsonSerializer.Serialize(new { response.Id, submittedAt = response.CompletedAt }),
            OccurredAt = DateTime.UtcNow
        });
        try
        {
            await _unitOfWork.CommitAsync();
        }
        catch (DbUpdateException)
        {
            // Another request with the same key may have won the unique-index race.
            var duplicate = (await _unitOfWork.QuizResponses.FindByTopicIdAndStudentIdWithAnswersAsync(config.TopicId, studentId, ct))
                .FirstOrDefault(x => string.Equals(x.IdempotencyKey, requestId, StringComparison.Ordinal));
            if (duplicate == null) throw;
            await OnAttemptSubmittedAsync(duplicate, ct);
            return await BuildSubmissionResultAsync(duplicate, config, studentId, ct);
        }

        await OnAttemptSubmittedAsync(response, ct);
        return await BuildSubmissionResultAsync(response, config, studentId, ct);
    }

    public async Task<IReadOnlyList<CourseCertificateDto>> GetCourseCertificatesAsync(string courseId, Guid requesterId, string? role, CancellationToken ct = default)
    {
        var course = await _unitOfWork.Course.GetByIdAsync(courseId, ct) ?? throw new KeyNotFoundException("Course not found.");
        EnsureCourseManager(course, requesterId, role);
        var certificates = (await _unitOfWork.CourseCertificates.FindAsync(x => x.CourseId == courseId, ct))
            .Where(x => x != null).Cast<CourseCertificate>().OrderByDescending(x => x.IssuedAt).ToList();
        return certificates.Select(MapCertificate).ToList();
    }

    public async Task<IReadOnlyList<CourseCertificateDto>> GetMyCertificatesAsync(Guid studentId, CancellationToken ct = default)
    {
        var records = (await _unitOfWork.CourseCertificates.FindAsync(x => x.StudentId == studentId, ct))
            .Where(x => x != null).Cast<CourseCertificate>().OrderByDescending(x => x.IssuedAt).ToList();
        return records.Select(MapCertificate).ToList();
    }

    public async Task<CertificateVerificationDto> VerifyCertificateAsync(string code, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 64) return new CertificateVerificationDto();
        var cert = await _unitOfWork.CourseCertificates.FirstOrDefaultAsync(x => x.VerificationCode == code, ct);
        if (cert == null) return new CertificateVerificationDto();
        return new CertificateVerificationDto
        {
            Found = true,
            IsValid = cert.RevokedAt == null,
            CourseTitle = cert.CourseTitle,
            StudentName = cert.StudentName,
            IssuerName = cert.IssuerName,
            ScorePercent = cert.ScorePercent,
            IssuedAt = cert.IssuedAt,
            RevokedAt = cert.RevokedAt
        };
    }

    public async Task<CourseCertificateDto> RevokeCertificateAsync(Guid certificateId, Guid requesterId, string? role, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500) throw new ArgumentException("A revocation reason of at most 500 characters is required.");
        var cert = await _unitOfWork.CourseCertificates.GetByIdAsync(certificateId, ct) ?? throw new KeyNotFoundException("Certificate not found.");
        var course = await _unitOfWork.Course.GetByIdAsync(cert.CourseId, ct) ?? throw new KeyNotFoundException("Course not found.");
        EnsureCourseManager(course, requesterId, role);
        if (cert.RevokedAt == null)
        {
            cert.RevokedAt = DateTime.UtcNow;
            cert.RevocationReason = reason.Trim();
            await _unitOfWork.CommitAsync();
        }
        return MapCertificate(cert);
    }

    public async Task EnsureCanAttemptAsync(Guid topicId, Guid studentId, CancellationToken ct = default)
    {
        var config = await _unitOfWork.CourseFinalExams.FirstOrDefaultAsync(x => x.TopicId == topicId, ct);
        if (config == null) return;
        if (!await IsCourseContentCompleteAsync(config.CourseId, topicId, studentId, ct))
            throw new UnauthorizedAccessException("Complete every course lesson before starting the final exam.");
        var cert = await _unitOfWork.CourseCertificates.FirstOrDefaultAsync(x => x.CourseId == config.CourseId && x.StudentId == studentId, ct);
        if (cert != null) throw new ArgumentException("You have already earned this course certificate.");
        var attempts = (await _unitOfWork.QuizResponses.FindAsync(x => x.TopicId == topicId && x.StudentId == studentId, ct)).Count();
        if (attempts >= config.AttemptLimit) throw new ArgumentException("You have used all final exam attempts.");
    }

    public async Task OnAttemptSubmittedAsync(QuizResponse response, CancellationToken ct = default)
    {
        var config = await _unitOfWork.CourseFinalExams.FirstOrDefaultAsync(x => x.TopicId == response.TopicId, ct);
        if (config == null || !string.Equals(response.Status, "Finished", StringComparison.OrdinalIgnoreCase)) return;
        if (!await IsCourseContentCompleteAsync(config.CourseId, config.TopicId, response.StudentId, ct))
            throw new UnauthorizedAccessException("Course completion is required before the final exam can be submitted.");
        var score = CalculateScorePercent(response);
        if (score < config.PassingScorePercent) return;
        var existing = await _unitOfWork.CourseCertificates.FirstOrDefaultAsync(x => x.CourseId == config.CourseId && x.StudentId == response.StudentId, ct);
        if (existing != null) return;

        var course = await _unitOfWork.Course.GetByIdAsync(config.CourseId, ct) ?? throw new KeyNotFoundException("Course not found.");
        var student = await _unitOfWork.Users.GetByIdAsync(response.StudentId, ct) ?? throw new KeyNotFoundException("Student not found.");
        var cert = new CourseCertificate
        {
            Id = Guid.NewGuid(),
            CourseId = config.CourseId,
            StudentId = response.StudentId,
            FinalQuizResponseId = response.Id,
            VerificationCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(),
            CourseTitle = course.Title,
            CertificateTitle = config.CertificateTitle,
            StudentName = student.Username,
            IssuerName = config.IssuerName,
            ScorePercent = score,
            IssuedAt = DateTime.UtcNow
        };
        await _unitOfWork.CourseCertificates.AddAsync(cert);
        try
        {
            await _unitOfWork.CommitAsync();
        }
        catch (DbUpdateException)
        {
            // The unique student/course index makes concurrent certificate issuance safe.
            // Treat the losing request as successful when the winner's certificate exists.
            var winner = await _unitOfWork.CourseCertificates.FirstOrDefaultAsync(
                x => x.CourseId == config.CourseId && x.StudentId == response.StudentId, ct);
            if (winner == null) throw;
        }
    }

    public async Task<bool> IsFinalExamTopicAsync(Guid topicId, CancellationToken ct = default) =>
        await _unitOfWork.CourseFinalExams.ExistsAsync(x => x.TopicId == topicId, ct);

    private async Task<bool> IsCourseContentCompleteAsync(string courseId, Guid examTopicId, Guid studentId, CancellationToken ct)
    {
        var sections = (await _unitOfWork.Sections.FindAsync(x => x.CourseId == courseId, ct)).Where(x => x != null).Cast<Section>().ToList();
        var topics = sections.Count == 0 ? new List<Topic>() : (await _unitOfWork.Topics.GetAllBySectionIdsAsync(sections.Select(x => x.Id).ToList(), ct)).ToList();
        var requiredIds = topics.Where(x => x.Id != examTopicId).Select(x => x.Id).ToHashSet();
        if (requiredIds.Count == 0) return false;
        var completed = await _unitOfWork.TopicProgresses.GetByStudentAndCourseAsync(studentId, courseId, ct);
        return requiredIds.All(id => completed.Any(p => p.TopicId == id && string.Equals(p.Status, "completed", StringComparison.OrdinalIgnoreCase)));
    }

    private static decimal CalculateScorePercent(QuizResponse response)
    {
        decimal total = 0m;
        decimal earned = 0m;
        foreach (var answer in response.Answers)
        {
            if (string.IsNullOrWhiteSpace(answer.Question)) continue;
            var snapshot = JsonSerializer.Deserialize<Question>(answer.Question);
            if (snapshot?.DefaultMark is not > 0) continue;
            total += snapshot.DefaultMark.Value;
            earned += Math.Clamp(answer.Mark ?? 0m, 0m, snapshot.DefaultMark.Value);
        }
        return total <= 0m ? 0m : Math.Round(earned / total * 100m, 2, MidpointRounding.AwayFromZero);
    }

    private async Task<FinalExamSubmissionResultDto> BuildSubmissionResultAsync(QuizResponse response, CourseFinalExam config, Guid studentId, CancellationToken ct)
    {
        var score = CalculateScorePercent(response);
        var certificate = await _unitOfWork.CourseCertificates.FirstOrDefaultAsync(x => x.CourseId == config.CourseId && x.StudentId == studentId, ct);
        var attemptsUsed = (await _unitOfWork.QuizResponses.FindAsync(x => x.TopicId == config.TopicId && x.StudentId == studentId, ct)).Count();
        return new FinalExamSubmissionResultDto
        {
            ScorePercent = score,
            PassingScorePercent = config.PassingScorePercent,
            Passed = score >= config.PassingScorePercent,
            AttemptsUsed = attemptsUsed,
            AttemptLimit = config.AttemptLimit,
            Certificate = certificate == null ? null : MapCertificate(certificate)
        };
    }

    private static FinalExamQuestionDto MapQuestion(TopicQuizQuestion question) => new()
    {
        Id = question.Id,
        Type = question.Type,
        QuestionText = question.QuestionText,
        DefaultMark = question.DefaultMark,
        Multiple = question.Multiple ?? false,
        Choices = question.Choices.Select(x => new FinalExamChoiceDto { Id = x.Id.ToString(), Text = x.Text }).ToList()
    };

    private static Question CreateQuestionSnapshot(TopicQuizQuestion topicQuestion) => new()
    {
        Id = topicQuestion.Id,
        QuestionName = topicQuestion.QuestionName,
        QuestionText = topicQuestion.QuestionText,
        Type = topicQuestion.Type,
        DefaultMark = topicQuestion.DefaultMark,
        FeedbackOfTrue = topicQuestion.FeedbackOfTrue,
        FeedbackOfFalse = topicQuestion.FeedbackOfFalse,
        CorrectAnswer = topicQuestion.CorrectAnswer ?? false,
        Multiple = topicQuestion.Multiple ?? false,
        Choices = topicQuestion.Choices.Select(choice => new QuestionChoice
        {
            Id = choice.Id, QuestionId = topicQuestion.Id, Text = choice.Text,
            GradePercent = choice.GradePercent, Feedback = choice.Feedback
        }).ToList()
    };

    private static CourseCertificateDto MapCertificate(CourseCertificate cert) => new()
    {
        Id = cert.Id,
        VerificationCode = cert.VerificationCode,
        CourseId = cert.CourseId,
        CourseTitle = cert.CourseTitle,
        CertificateTitle = cert.CertificateTitle,
        StudentName = cert.StudentName,
        IssuerName = cert.IssuerName,
        ScorePercent = cert.ScorePercent,
        IssuedAt = cert.IssuedAt,
        RevokedAt = cert.RevokedAt,
        RevocationReason = cert.RevocationReason
    };

    private static void EnsureCourseManager(Course course, Guid requesterId, string? role)
    {
        if (role == "Admin") return;
        if (role != "Teacher" || course.CreatorId != requesterId) throw new UnauthorizedAccessException("Only the course owner or an Admin can perform this action.");
    }
}
