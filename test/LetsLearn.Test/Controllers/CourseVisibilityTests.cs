using System.Security.Claims;
using LetsLearn.API.Controllers;
using LetsLearn.Core.Shared;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace LetsLearn.Test.Controllers;

public class CourseVisibilityTests
{
    private static readonly Guid OwnerId = Guid.NewGuid();
    [Fact]
    public async Task AnonymousCallerCannotReadUnpublishedCourse()
    {
        var controller = CreateController(CreateCourse(isPublished: false));

        var result = await controller.GetById("course-1", default);

        Assert.IsType<NotFoundObjectResult>(result.Result);
    }

    [Fact]
    public async Task OwnerCanReadOwnUnpublishedCourse()
    {
        var controller = CreateController(CreateCourse(isPublished: false));
        SetUser(controller, OwnerId);

        var result = await controller.GetById("course-1", default);

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Fact]
    public async Task AnonymousCallerCannotListAnotherUsersCourses()
    {
        var controller = CreateController(CreateCourse(isPublished: true));

        var result = await controller.GetAllCoursesByUserId(OwnerId, default);

        Assert.IsType<UnauthorizedResult>(result.Result);
    }

    private static CourseController CreateController(GetCourseResponse course)
    {
        var service = new Mock<ICourseService>();
        service.Setup(item => item.GetCourseByIdAsync("course-1", It.IsAny<CancellationToken>())).ReturnsAsync(course);
        service.Setup(item => item.GetAllCoursesByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(Array.Empty<GetCourseResponse>());
        var controller = new CourseController(service.Object, NullLogger<CourseController>.Instance,
            Mock.Of<Microsoft.Extensions.Configuration.IConfiguration>(), Mock.Of<ICourseCloneService>(), Mock.Of<IUserService>());
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    private static GetCourseResponse CreateCourse(bool isPublished) => new()
    {
        Id = "course-1",
        CreatorId = OwnerId,
        IsPublished = isPublished,
        Students = new List<UserBasicInfo>(),
    };

    private static void SetUser(ControllerBase controller, Guid userId)
    {
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("userID", userId.ToString()),
            new Claim(ClaimTypes.Role, AppRoles.Teacher),
        }, "test"));
    }
}
