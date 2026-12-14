using System.Security.Claims;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LetsLearn.API.Controllers;

[ApiController]
[Authorize]
[Route("courses/{courseId}/final-exam")]
public sealed class CourseFinalExamController : ControllerBase
{
    private readonly ICourseFinalExamService _service;
    public CourseFinalExamController(ICourseFinalExamService service) => _service = service;

    [HttpGet]
    public async Task<ActionResult<CourseFinalExamStatusDto>> Get(string courseId, CancellationToken ct)
    {
        try { return Ok(await _service.GetStatusAsync(courseId, GetUserId(), GetRole(), ct)); }
        catch (UnauthorizedAccessException ex) { return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message }); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    [HttpPut]
    [Authorize(Roles = "Teacher,Admin")]
    public async Task<ActionResult<CourseFinalExamStatusDto>> Configure(string courseId, ConfigureCourseFinalExamRequest request, CancellationToken ct)
    {
        try { return Ok(await _service.ConfigureAsync(courseId, GetUserId(), GetRole(), request, ct)); }
        catch (UnauthorizedAccessException ex) { return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message }); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    [HttpPost("submit")]
    public async Task<ActionResult<FinalExamSubmissionResultDto>> Submit(string courseId, SubmitFinalExamRequest request, CancellationToken ct)
    {
        try { return Ok(await _service.SubmitAsync(courseId, GetUserId(), request, ct)); }
        catch (UnauthorizedAccessException ex) { return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message }); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    private Guid GetUserId()
    {
        var value = User.FindFirstValue("userID") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(value, out var id) ? id : Guid.Empty;
    }
    private string? GetRole() => User.FindFirstValue(ClaimTypes.Role) ?? User.FindFirstValue("role");
}

[ApiController]
[Route("certificates")]
public sealed class CourseCertificateController : ControllerBase
{
    private readonly ICourseFinalExamService _service;
    public CourseCertificateController(ICourseFinalExamService service) => _service = service;

    [HttpGet("me")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<CourseCertificateDto>>> GetMine(CancellationToken ct) =>
        Ok(await _service.GetMyCertificatesAsync(GetUserId(), ct));

    [HttpGet("/courses/{courseId}/certificates")]
    [Authorize(Roles = "Teacher,Admin")]
    public async Task<ActionResult<IReadOnlyList<CourseCertificateDto>>> GetCourseCertificates(string courseId, CancellationToken ct)
    {
        try { return Ok(await _service.GetCourseCertificatesAsync(courseId, GetUserId(), GetRole(), ct)); }
        catch (UnauthorizedAccessException ex) { return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message }); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
    }

    [HttpGet("verify/{code}")]
    [AllowAnonymous]
    public async Task<ActionResult<CertificateVerificationDto>> Verify(string code, CancellationToken ct) =>
        Ok(await _service.VerifyCertificateAsync(code, ct));

    [HttpPost("{certificateId:guid}/revoke")]
    [Authorize(Roles = "Teacher,Admin")]
    public async Task<ActionResult<CourseCertificateDto>> Revoke(Guid certificateId, RevokeCertificateRequest request, CancellationToken ct)
    {
        try { return Ok(await _service.RevokeCertificateAsync(certificateId, GetUserId(), GetRole(), request.Reason, ct)); }
        catch (UnauthorizedAccessException ex) { return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message }); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    private Guid GetUserId()
    {
        var value = User.FindFirstValue("userID") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(value, out var id) ? id : Guid.Empty;
    }
    private string? GetRole() => User.FindFirstValue(ClaimTypes.Role) ?? User.FindFirstValue("role");
}
