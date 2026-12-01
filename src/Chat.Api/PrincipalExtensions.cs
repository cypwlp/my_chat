using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;

namespace Chat.Api;

internal static class PrincipalExtensions
{
    public static Guid UserId(this ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : throw new InvalidOperationException("authenticated principal without a name identifier");

    public static Guid UserId(this HubCallerContext context) =>
        context.User?.UserId() ?? throw new InvalidOperationException("hub call without a user");

    public static Guid? UserIdOrNull(this HubCallerContext context) =>
        context.User is not null && Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? id
            : null;
}
