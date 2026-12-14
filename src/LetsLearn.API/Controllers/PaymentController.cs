using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Threading.Tasks;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace LetsLearn.API.Controllers
{
    [ApiController]
    [Route("payments")]
    public class PaymentController : ControllerBase
    {
        private readonly IPaymentService _paymentService;
        private readonly IUnitOfWork _uow;
        private readonly IConfiguration _configuration;

        public PaymentController(IPaymentService paymentService, IUnitOfWork uow, IConfiguration configuration)
        {
            _paymentService = paymentService;
            _uow = uow;
            _configuration = configuration;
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

            var orderId = DateTime.Now.Ticks.ToString();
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
            if (Request.Query.Count > 0)
            {
                var vnpayData = Request.Query.ToDictionary(x => x.Key, x => x.Value.ToString());
                var orderId = vnpayData.GetValueOrDefault("vnp_TxnRef");
                var vnp_TransactionNo = vnpayData.GetValueOrDefault("vnp_TransactionNo");
                var vnp_ResponseCode = vnpayData.GetValueOrDefault("vnp_ResponseCode");
                var vnp_TransactionStatus = vnpayData.GetValueOrDefault("vnp_TransactionStatus");
                var vnp_Amount = vnpayData.GetValueOrDefault("vnp_Amount");

                bool isValidSignature = _paymentService.ValidateCallback(vnpayData);

                if (isValidSignature)
                {
                    var payment = (await _uow.Payments.FindAsync(p => p.OrderId == orderId)).FirstOrDefault();
                    if (payment != null && payment.Status == "Pending")
                    {
                        if (vnp_ResponseCode == "00" && vnp_TransactionStatus == "00")
                        {
                            // VNPay signs the callback, but also bind it to the amount stored for this order.
                            var expectedAmount = (long)(payment.Amount * 100m);
                            if (!long.TryParse(vnp_Amount, NumberStyles.None, CultureInfo.InvariantCulture, out var callbackAmount) || callbackAmount != expectedAmount)
                                return BadRequest("Payment amount does not match the order.");

                            payment.Status = "Success";
                            payment.TransactionId = vnp_TransactionNo;
                            payment.PaidAt = DateTime.UtcNow;

                            // Persist payment, enrollment, and course count together. If enrollment fails,
                            // the payment must remain pending so the callback can be safely retried.
                            await _uow.ExecuteInTransactionAsync(async ct =>
                            {
                                var enrollmentExists = await _uow.Enrollments.ExistsAsync(e => e.CourseId == payment.CourseId && e.StudentId == payment.UserId);
                                if (!enrollmentExists)
                                {
                                    await _uow.Enrollments.AddAsync(new Enrollment
                                    {
                                        StudentId = payment.UserId,
                                        CourseId = payment.CourseId,
                                        JoinDate = DateTime.UtcNow
                                    });

                                    var course = await _uow.Course.GetByIdAsync(payment.CourseId, ct);
                                    if (course != null) course.TotalJoined += 1;
                                }
                                return true;
                            });
                        }
                        else
                        {
                            payment.Status = "Failed";
                            await _uow.CommitAsync();
                        }
                        
                        var mobileReturnUrl = _configuration["Payment:MobileReturnUrl"] ?? "letslearn://payment-result";
                        var separator = mobileReturnUrl.Contains('?') ? "&" : "?";
                        return Redirect($"{mobileReturnUrl}{separator}paymentStatus={Uri.EscapeDataString(payment.Status)}&courseId={Uri.EscapeDataString(payment.CourseId)}");
                    }
                }
            }

            return BadRequest("Invalid payment callback");
        }
    }
}
