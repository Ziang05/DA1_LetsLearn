using LetsLearn.API.Controllers;
using LetsLearn.Core.Shared;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace LetsLearn.Test.Controllers;

public class AuthControllerTests
{
    [Fact]
    public async Task PublicSignupAlwaysAssignsStudentRole()
    {
        SignUpRequest? received = null;
        var authService = new Mock<IAuthService>();
        authService.Setup(service => service.RegisterAsync(It.IsAny<SignUpRequest>(), It.IsAny<HttpContext>()))
            .Callback<SignUpRequest, HttpContext>((request, _) => received = request)
            .Returns(Task.CompletedTask);
        var controller = new AuthController(authService.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        await controller.Register(new SignUpRequest
        {
            Username = "Public User",
            Email = "public@example.test",
            Password = "safe-test-password",
            Role = AppRoles.Admin,
        });

        Assert.Equal(AppRoles.Student, received?.Role);
    }
}
