using System.Security.Claims;
using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Chat.Api.Endpoints;

public sealed record SendFriendRequest(string Handle);

public sealed record FriendRequestDto(
    Guid Id,
    Guid FromUserId,
    Guid ToUserId,
    string State,
    DateTimeOffset CreatedAt);

public static class FriendEndpoints
{
    public static void MapFriendEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/friends").RequireAuthorization();

        group.MapPost("/requests", async (
            SendFriendRequest body,
            ClaimsPrincipal principal,
            ChatService chat,
            IChatNotifier notifier,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var request = await chat.SendFriendRequestAsync(
                    principal.UserId(),
                    body.Handle,
                    cancellationToken);

                var sender = await chat.FindByIdAsync(principal.UserId(), cancellationToken);
                if (sender is not null)
                {
                    await notifier.FriendRequestAsync(
                        request.ToUserId,
                        new FriendRequestNotification(
                            request.Id,
                            sender.Id,
                            sender.Handle,
                            sender.DisplayName),
                        cancellationToken);
                }

                return Results.Ok(ToDto(request));
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });

        group.MapGet("/requests", async (
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
        {
            var incoming = await chat.ListIncomingAsync(principal.UserId(), cancellationToken);
            return Results.Ok(incoming.Select(ToDto));
        });

        group.MapPost("/requests/{requestId:guid}/accept", (
            Guid requestId,
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
            RespondAsync(requestId, principal, chat, accept: true, cancellationToken));

        group.MapPost("/requests/{requestId:guid}/reject", (
            Guid requestId,
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
            RespondAsync(requestId, principal, chat, accept: false, cancellationToken));
    }

    private static async Task<IResult> RespondAsync(
        Guid requestId,
        ClaimsPrincipal principal,
        ChatService chat,
        bool accept,
        CancellationToken cancellationToken)
    {
        try
        {
            var request = await chat.RespondAsync(
                requestId,
                principal.UserId(),
                accept,
                cancellationToken);
            return Results.Ok(ToDto(request));
        }
        catch (ValidationException error)
        {
            // 404 for "not yours / not found" keeps other people's requests invisible.
            return Results.NotFound(new { error = error.Message });
        }
    }

    private static FriendRequestDto ToDto(FriendRequest request) => new(
        request.Id,
        request.FromUserId,
        request.ToUserId,
        request.State.ToString().ToLowerInvariant(),
        request.CreatedAt);
}
