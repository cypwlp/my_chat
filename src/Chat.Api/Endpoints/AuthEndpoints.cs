using System.Security.Claims;
using Chat.Api.Contracts;
using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;

namespace Chat.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapPost("/register", async (
            RegisterRequest request,
            ChatService chat,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var user = await chat.RegisterAsync(
                    request.Handle,
                    request.DisplayName,
                    request.Password,
                    cancellationToken);
                await SignInAsync(http, user);
                return Results.Ok(UserDto.From(user));
            }
            catch (HandleTakenException)
            {
                return Results.Conflict(new { error = "handle already taken" });
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        }).RequireRateLimiting("auth");

        group.MapPost("/login", async (
            LoginRequest request,
            ChatService chat,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            var user = await chat.AuthenticateAsync(request.Handle, request.Password, cancellationToken);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            await SignInAsync(http, user);
            return Results.Ok(UserDto.From(user));
        }).RequireRateLimiting("auth");

        group.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).RequireAuthorization();

        group.MapGet("/me", (ClaimsPrincipal principal) => Results.Ok(UserDto.FromPrincipal(principal)))
            .RequireAuthorization();
    }

    private static Task SignInAsync(HttpContext http, User user)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Handle),
            new Claim(ClaimTypes.GivenName, user.DisplayName),
        ], CookieAuthenticationDefaults.AuthenticationScheme));

        return http.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = true,
                ExpiresUtc = DateTimeOffset.UtcNow.AddDays(14),
            });
    }
}
