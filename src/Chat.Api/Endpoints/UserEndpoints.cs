using Chat.Api.Contracts;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Chat.Api.Endpoints;

public static class UserEndpoints
{
    public static void MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/users/{handle}", async (
            string handle,
            ChatService chat,
            CancellationToken cancellationToken) =>
        {
            var user = await chat.FindByHandleAsync(handle, cancellationToken);
            return user is null ? Results.NotFound() : Results.Ok(UserDto.From(user));
        }).RequireAuthorization();
    }
}
