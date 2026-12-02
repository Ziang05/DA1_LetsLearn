using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;

namespace LetsLearn.API.Middleware
{
    public class JwtAuthMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<JwtAuthMiddleware> _logger;
        private readonly string _secret;
        private readonly string _issuer;

        private static readonly string[] _skipPaths =
        {
            "/auth/login",
            "/auth/signup",
            "/auth/refresh",
            "/auth/refresh/token",
            "/auth/forgot-password",
            "/auth/reset-password",
            "/swagger",
            "/swagger-ui",
            "/v3/api-docs",
            "/ws",
            "/debug"
        };

        public JwtAuthMiddleware(RequestDelegate next, ILogger<JwtAuthMiddleware> logger, IConfiguration config)
        {
            _next = next;
            _logger = logger;
            _secret = config["Jwt:Secret"] ?? throw new InvalidOperationException("Jwt:Secret is not configured.");
            _issuer = config["Jwt:Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is not configured.");
        }

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path.Value?.ToLower();

            if (_skipPaths.Any(skip => path.StartsWith(skip)))
            {
                await _next(context);
                return;
            }

            var accessTokenCookie = context.Request.Cookies["ACCESS_TOKEN"];
            string? token = null;

            if (!string.IsNullOrEmpty(accessTokenCookie) && accessTokenCookie.StartsWith("Bearer_"))
            {
                token = accessTokenCookie.Substring("Bearer_".Length);
            }
            else if (context.Request.Headers.TryGetValue("Authorization", out var authHeader))
            {
                var headerValue = authHeader.ToString();
                if (headerValue.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    token = headerValue.Substring("Bearer ".Length).Trim();
                }
            }
            // SignalR negotiate gửi token qua query string ?access_token=...
            else if (context.Request.Query.TryGetValue("access_token", out var queryToken)
                     && !string.IsNullOrEmpty(queryToken))
            {
                token = queryToken.ToString();
            }

            if (!string.IsNullOrEmpty(token))
            {
                try
                {
                    var tokenHandler = new JwtSecurityTokenHandler();
                    var key = Encoding.UTF8.GetBytes(_secret);
                    tokenHandler.ValidateToken(token, new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(key),
                        ValidateIssuer = true,
                        ValidIssuer = _issuer,
                        ValidateAudience = false,
                        ClockSkew = TimeSpan.Zero
                    }, out var validatedToken);

                    var jwtToken = (JwtSecurityToken)validatedToken;
                    // Refresh tokens are valid JWTs too, but must never authorize API requests.
                    if (!string.Equals(jwtToken.Claims.FirstOrDefault(c => c.Type == "typ")?.Value, "access", StringComparison.Ordinal))
                    {
                        await _next(context);
                        return;
                    }
                    var claims = jwtToken.Claims.Select(c =>
                    {
                        if (c.Type == "http://schemas.microsoft.com/ws/2008/06/identity/claims/role")
                        {
                            return new Claim(ClaimTypes.Role, c.Value);
                        }
                        return c;
                    });

                    var identity = new ClaimsIdentity(claims, "jwt", ClaimTypes.Name, ClaimTypes.Role);
                    context.User = new ClaimsPrincipal(identity);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning($"Invalid token: {ex.Message}");
                    // Do not short-circuit here. Unauthenticated requests will proceed and standard
                    // Authorization middleware ([Authorize] / [AllowAnonymous]) will enforce security.
                }
            }

            await _next(context);
        }
    }

    public static class JwtAuthMiddlewareExtensions
    {
        public static IApplicationBuilder UseJwtAuth(this IApplicationBuilder builder)
        {
            return builder.UseMiddleware<JwtAuthMiddleware>();
        }
    }
}
