using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using LetsLearn.API.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;

namespace LetsLearn.Test.Middleware;

public class JwtAuthMiddlewareTests
{
    private const string Secret = "test-only-jwt-secret-with-at-least-32-bytes";
    private const string Issuer = "LetsLearn.Tests";

    [Fact]
    public async Task AccessTokenAuthenticatesRequest()
    {
        var context = await InvokeWithTokenAsync(CreateToken("access"));

        Assert.True(context.User.Identity?.IsAuthenticated);
        Assert.Equal("student", context.User.FindFirst(ClaimTypes.Role)?.Value);
    }

    [Fact]
    public async Task RefreshTokenDoesNotAuthenticateApiRequest()
    {
        var context = await InvokeWithTokenAsync(CreateToken("refresh"));

        Assert.False(context.User.Identity?.IsAuthenticated);
    }

    private static async Task<DefaultHttpContext> InvokeWithTokenAsync(string token)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Secret"] = Secret,
            ["Jwt:Issuer"] = Issuer,
        }).Build();
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = $"Bearer {token}";
        var middleware = new JwtAuthMiddleware(_ => Task.CompletedTask, NullLogger<JwtAuthMiddleware>.Instance, configuration);

        await middleware.InvokeAsync(context);
        return context;
    }

    private static string CreateToken(string tokenType)
    {
        var credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: Issuer,
            claims: new[] { new Claim("typ", tokenType), new Claim(ClaimTypes.Role, "student") },
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
