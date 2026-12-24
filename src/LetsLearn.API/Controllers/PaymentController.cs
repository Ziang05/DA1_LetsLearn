using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LetsLearn.API.Services;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LetsLearn.API.Controllers
{
    [ApiController]
    [Route("payments")]
    public class PaymentController : ControllerBase
    {
        private readonly IPaymentService _paymentService;
        private readonly IUnitOfWork _uow;
        private readonly IConfiguration _configuration;
        private readonly VnpayCallbackProcessor _callbackProcessor;
        private readonly ILogger<PaymentController> _logger;

        public PaymentController(IPaymentService paymentService, IUnitOfWork uow, IConfiguration configuration,
            VnpayCallbackProcessor callbackProcessor, ILogger<PaymentController> logger)
        {
            _paymentService = paymentService;
            _uow = uow;
            _configuration = configuration;
            _callbackProcessor = callbackProcessor;
            _logger = logger;
        }

        [HttpGet("create-url")]
        [Authorize]
        public async Task<IActionResult> CreatePaymentUrl([FromQuery] string courseId)
        {
            var userIdStr = User.FindFirst("userID")?.Value;
            if (string.IsNullOrEmpty(userIdStr) || !Guid.TryParse(userIdStr, out var userId))
                return Unauthorized();

            var course = await _uow.Course.GetByIdAsync(courseId);
            if (course == null) return NotFound("Course not found");

            if (!course.Price.HasValue || course.Price.Value <= 0)
                return BadRequest("This course is free and does not require payment.");

            // Check if already paid
            var existingPayment = (await _uow.Payments.FindAsync(p => 
                p.UserId == userId && 
                p.CourseId == courseId && 
                p.Status == "Success")).FirstOrDefault();
            
            if (existingPayment != null)
                return BadRequest("You have already paid for this course.");

            var orderId = Guid.NewGuid().ToString("N");
            var payment = new Payment
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                CourseId = courseId,
                Amount = course.Price.Value,
                OrderId = orderId,
                Status = "Pending",
                Description = $"Payment for course {course.Title}",
                CreatedAt = DateTime.UtcNow
            };

            await _uow.Payments.AddAsync(payment);
            await _uow.CommitAsync();

            var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
            var paymentUrl = _paymentService.CreatePaymentUrl(ipAddress, payment);
            return Ok(new { url = paymentUrl });
        }

        [HttpGet("vnpay-return")]
        public async Task<IActionResult> VnpayReturn()
        {
            var result = await _callbackProcessor.ProcessAsync(ReadCallbackData(), HttpContext.RequestAborted);
            if (result.ResponseCode is not ("00" or "02") || result.PaymentStatus is null || result.CourseId is null)
                return BadRequest(result.Message);

            var mobileReturnUrl = _configuration["Payment:MobileReturnUrl"] ?? "letslearn://payment-result";
            var separator = mobileReturnUrl.Contains('?') ? "&" : "?";
            return Redirect($"{mobileReturnUrl}{separator}paymentStatus={Uri.EscapeDataString(result.PaymentStatus)}&courseId={Uri.EscapeDataString(result.CourseId)}");
        }

        [HttpGet("vnpay-ipn")]
        [AllowAnonymous]
        public async Task<IActionResult> VnpayIpn()
        {
            try
            {
                var result = await _callbackProcessor.ProcessAsync(ReadCallbackData(), HttpContext.RequestAborted);
                return Ok(new { RspCode = result.ResponseCode, Message = result.Message });
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "VNPay IPN processing failed.");
                return Ok(new { RspCode = "99", Message = "Unknown error." });
            }
        }

        private IDictionary<string, string> ReadCallbackData() => Request.Query
            .Where(item => item.Key.StartsWith("vnp_", StringComparison.Ordinal))
            .ToDictionary(item => item.Key, item => item.Value.ToString(), StringComparer.Ordinal);
    }
}
