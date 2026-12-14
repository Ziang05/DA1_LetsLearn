namespace LetsLearn.UseCases.DTOs;

public sealed class ConfigureCourseFinalExamRequest
{
    public Guid TopicId { get; set; }
    public decimal PassingScorePercent { get; set; } = 70m;
    public int AttemptLimit { get; set; } = 3;
    public string CertificateTitle { get; set; } = "Certificate of Completion";
    public string IssuerName { get; set; } = "Let's Learn";
}

public sealed class FinalExamQuestionDto
{
    public Guid Id { get; set; }
    public string? Type { get; set; }
    public string? QuestionText { get; set; }
    public decimal? DefaultMark { get; set; }
    public bool Multiple { get; set; }
    public IReadOnlyList<FinalExamChoiceDto> Choices { get; set; } = Array.Empty<FinalExamChoiceDto>();
}

public sealed class FinalExamChoiceDto
{
    public string Id { get; set; } = string.Empty;
    public string? Text { get; set; }
}

public sealed class CourseFinalExamStatusDto
{
    public string CourseId { get; set; } = string.Empty;
    public bool Configured { get; set; }
    public bool Unlocked { get; set; }
    public string? LockedReason { get; set; }
    public Guid? TopicId { get; set; }
    public string? CourseTitle { get; set; }
    public string? CertificateTitle { get; set; }
    public string? IssuerName { get; set; }
    public decimal PassingScorePercent { get; set; }
    public int AttemptLimit { get; set; }
    public int AttemptsUsed { get; set; }
    public decimal? LatestScorePercent { get; set; }
    public CourseCertificateDto? Certificate { get; set; }
    public IReadOnlyList<FinalExamQuestionDto> Questions { get; set; } = Array.Empty<FinalExamQuestionDto>();
}

public sealed class CourseCertificateDto
{
    public Guid Id { get; set; }
    public string VerificationCode { get; set; } = string.Empty;
    public string CourseId { get; set; } = string.Empty;
    public string CourseTitle { get; set; } = string.Empty;
    public string CertificateTitle { get; set; } = "Certificate of Completion";
    public string StudentName { get; set; } = string.Empty;
    public string IssuerName { get; set; } = string.Empty;
    public decimal ScorePercent { get; set; }
    public DateTime IssuedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevocationReason { get; set; }
    public bool IsValid => RevokedAt == null;
}

public sealed class CertificateVerificationDto
{
    public bool Found { get; set; }
    public bool IsValid { get; set; }
    public string? CourseTitle { get; set; }
    public string? StudentName { get; set; }
    public string? IssuerName { get; set; }
    public decimal? ScorePercent { get; set; }
    public DateTime? IssuedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

public sealed class RevokeCertificateRequest
{
    public string Reason { get; set; } = string.Empty;
}

public sealed class FinalExamAnswerInput
{
    public Guid TopicQuizQuestionId { get; set; }
    public string? Answer { get; set; }
}

public sealed class SubmitFinalExamRequest
{
    public string RequestId { get; set; } = string.Empty;
    public List<FinalExamAnswerInput> Answers { get; set; } = new();
}

public sealed class FinalExamSubmissionResultDto
{
    public decimal ScorePercent { get; set; }
    public decimal PassingScorePercent { get; set; }
    public bool Passed { get; set; }
    public int AttemptsUsed { get; set; }
    public int AttemptLimit { get; set; }
    public CourseCertificateDto? Certificate { get; set; }
}
