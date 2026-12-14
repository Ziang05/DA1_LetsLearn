namespace LetsLearn.Core.Entities;

public sealed class CourseFinalExam
{
    public string CourseId { get; set; } = string.Empty;
    public Guid TopicId { get; set; }
    public decimal PassingScorePercent { get; set; } = 70m;
    public int AttemptLimit { get; set; } = 3;
    public string CertificateTitle { get; set; } = "Certificate of Completion";
    public string IssuerName { get; set; } = "Let's Learn";
    public DateTime UpdatedAt { get; set; }
}

public sealed class CourseCertificate
{
    public Guid Id { get; set; }
    public string CourseId { get; set; } = string.Empty;
    public Guid StudentId { get; set; }
    public Guid FinalQuizResponseId { get; set; }
    public string VerificationCode { get; set; } = string.Empty;
    public string CourseTitle { get; set; } = string.Empty;
    public string CertificateTitle { get; set; } = "Certificate of Completion";
    public string StudentName { get; set; } = string.Empty;
    public string IssuerName { get; set; } = string.Empty;
    public decimal ScorePercent { get; set; }
    public DateTime IssuedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevocationReason { get; set; }
}
