using LetsLearn.Core.Entities;
using LetsLearn.UseCases.DTOs;

namespace LetsLearn.UseCases.ServiceInterfaces;

public interface ICourseFinalExamService
{
    Task<CourseFinalExamStatusDto> GetStatusAsync(string courseId, Guid requesterId, string? role, CancellationToken ct = default);
    Task<CourseFinalExamStatusDto> ConfigureAsync(string courseId, Guid requesterId, string? role, ConfigureCourseFinalExamRequest request, CancellationToken ct = default);
    Task<FinalExamSubmissionResultDto> SubmitAsync(string courseId, Guid studentId, SubmitFinalExamRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<CourseCertificateDto>> GetMyCertificatesAsync(Guid studentId, CancellationToken ct = default);
    Task<IReadOnlyList<CourseCertificateDto>> GetCourseCertificatesAsync(string courseId, Guid requesterId, string? role, CancellationToken ct = default);
    Task<CertificateVerificationDto> VerifyCertificateAsync(string code, CancellationToken ct = default);
    Task<CourseCertificateDto> RevokeCertificateAsync(Guid certificateId, Guid requesterId, string? role, string reason, CancellationToken ct = default);
    Task EnsureCanAttemptAsync(Guid topicId, Guid studentId, CancellationToken ct = default);
    Task<bool> IsFinalExamTopicAsync(Guid topicId, CancellationToken ct = default);
    Task OnAttemptSubmittedAsync(QuizResponse response, CancellationToken ct = default);
}
