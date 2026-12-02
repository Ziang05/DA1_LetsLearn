using System;
using LetsLearn.UseCases.ServiceInterfaces;
using LetsLearn.UseCases.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using LetsLearn.UseCases.Services.Auth;
using LetsLearn.Core.Shared;

namespace LetsLearn.API.Controllers
{
    [ApiController]
    [Route("auth")]

    public class AuthController : ControllerBase
    {
        private readonly IAuthService _authService;

        public AuthController(IAuthService authService)
        {
            _authService = authService;
        }

        [HttpPost("signup")]
        public async Task<IActionResult> Register([FromBody] SignUpRequest request)
        {
            try
            {
                // Public self-registration must never allow client-controlled privilege assignment.
                request.Role = AppRoles.Student;
                await _authService.RegisterAsync(request, HttpContext);
                return Ok(new { message = "Successfully registered" });
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Email has been registered"))
            {
                return Conflict(new { message = "Email already in use" });
            }
            catch (InvalidOperationException)
            {
                return StatusCode(500, new { message = "Something went wrong. Please try again later." });
            }
        }

        [HttpPost("login")]
        public async Task<IActionResult> Login([FromBody] AuthRequest request)
        {
            try
            {
                var response = await _authService.LoginAsync(request, HttpContext);
                return Ok(new { message = "Login successful", data = response });
            }
            catch (KeyNotFoundException)
            {
                return Unauthorized(new { message = "Invalid email or password" });
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Invalid email or password" });
            }
            catch
            {
                return StatusCode(500, new { message = "Something went wrong. Please try again later." });
            }
        }

        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh()
        {
            try
            {
                var tokens = await _authService.RefreshAsync(HttpContext);
                return Ok(new { message = "Access token refreshed", data = tokens });
            }
            catch (Exception ex)
            {
                return Unauthorized(new { message = ex.Message });
            }
        }

        [HttpPost("refresh/token")]
        public async Task<IActionResult> RefreshWithToken([FromBody] RefreshTokenRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.RefreshToken))
                return Unauthorized(new { message = "Refresh token is missing." });

            try
            {
                var tokens = await _authService.RefreshAsync(HttpContext, request.RefreshToken);
                return Ok(new { message = "Access token refreshed", data = tokens });
            }
            catch (Exception ex)
            {
                return Unauthorized(new { message = ex.Message });
            }
        }

        [HttpPost("logout")]
        [Authorize]
        public IActionResult Logout()
        {
            try
            {
                _authService.Logout(HttpContext);
                return Ok(new { message = "Logged out successfully" });
            }
            catch
            {
                return StatusCode(500, new { message = "Something went wrong. Please try again later." });
            }
        }

        [HttpPatch("me/password")]
        [Authorize]
        public async Task<IActionResult> UpdatePassword([FromBody] UpdatePassword request)
        {
            try
            {
                var userId = Guid.Parse(User.Claims.First(c => c.Type == "userID").Value);
                await _authService.UpdatePasswordAsync(request, userId);
                return Ok(new { message = "Password updated successfully" });
            }
            catch (KeyNotFoundException)
            {
                return NotFound(new { message = "User not found" });
            }
            catch (UnauthorizedAccessException)
            {
                return Unauthorized(new { message = "Current password is incorrect" });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch
            {
                return StatusCode(500, new { message = "Something went wrong. Please try again later." });
            }
        }

        [HttpPost("forgot-password")]
        public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request)
        {
            try
            {
                await _authService.SendForgotPasswordOtpAsync(request);
                return Ok(new { message = "Verification code has been sent to your email." });
            }
            catch (KeyNotFoundException)
            {
                return NotFound(new { message = "Email not found" });
            }
            catch (Exception)
            {
                return StatusCode(500, new { message = "Something went wrong. Please try again later." });
            }
        }

        [HttpPost("reset-password")]
        public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request)
        {
            try
            {
                await _authService.ResetPasswordWithOtpAsync(request);
                return Ok(new { message = "Password has been reset successfully." });
            }
            catch (KeyNotFoundException)
            {
                return NotFound(new { message = "Email not found" });
            }
            catch (UnauthorizedAccessException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception)
            {
                return StatusCode(500, new { message = "Something went wrong. Please try again later." });
            }
        }
    }
}
