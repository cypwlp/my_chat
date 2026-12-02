using System.Security.Claims;
using Chat.Domain;
using Chat.Infrastructure;

namespace Chat.Api.Endpoints;

public sealed record CreatePostRequest(string? Body, string? Visibility, Guid? AttachmentId);

public sealed record UpdateProfileRequest(string? DisplayName, string? Bio);

public static class SocialEndpoints
{
    public static void MapSocialEndpoints(this IEndpointRouteBuilder app)
    {
        var posts = app.MapGroup("/api/posts").RequireAuthorization();

        posts.MapPost("/", async (
            CreatePostRequest body,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var visibility = string.Equals(body.Visibility, "friends", StringComparison.OrdinalIgnoreCase)
                    ? PostVisibility.Friends
                    : PostVisibility.Public;
                var post = await social.CreatePostAsync(
                    principal.UserId(),
                    body.Body ?? string.Empty,
                    visibility,
                    body.AttachmentId,
                    cancellationToken);
                return Results.Ok(post);
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });

        posts.MapGet("/square", async (
            DateTimeOffset? before,
            int? limit,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
            Results.Ok(await social.ListSquareAsync(principal.UserId(), before, limit ?? 20, cancellationToken)));

        posts.MapGet("/feed", async (
            DateTimeOffset? before,
            int? limit,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
            Results.Ok(await social.ListFeedAsync(principal.UserId(), before, limit ?? 20, cancellationToken)));

        posts.MapGet("/user/{handle}", async (
            string handle,
            DateTimeOffset? before,
            int? limit,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var authorId = await social.UserIdByHandleAsync(handle, cancellationToken);
                return Results.Ok(await social.ListUserPostsAsync(
                    principal.UserId(),
                    authorId,
                    before,
                    limit ?? 20,
                    cancellationToken));
            }
            catch (ValidationException error)
            {
                return Results.NotFound(new { error = error.Message });
            }
        });

        posts.MapPost("/{postId:guid}/like", async (
            Guid postId,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await social.SetLikeAsync(postId, principal.UserId(), true, cancellationToken);
                return Results.NoContent();
            }
            catch (ValidationException error)
            {
                return Results.NotFound(new { error = error.Message });
            }
        });

        posts.MapDelete("/{postId:guid}/like", async (
            Guid postId,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await social.SetLikeAsync(postId, principal.UserId(), false, cancellationToken);
                return Results.NoContent();
            }
            catch (ValidationException error)
            {
                return Results.NotFound(new { error = error.Message });
            }
        });

        posts.MapDelete("/{postId:guid}", async (
            Guid postId,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await social.DeletePostAsync(postId, principal.UserId(), cancellationToken);
                return Results.NoContent();
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });

        app.MapGet("/api/friends", async (
            ClaimsPrincipal principal,
            SocialService social,
            IPresenceStore presence,
            CancellationToken cancellationToken) =>
        {
            var friends = await social.ListFriendsAsync(principal.UserId(), cancellationToken);
            return Results.Ok(friends.Select(friend => new
            {
                friend.UserId,
                friend.Handle,
                friend.DisplayName,
                friend.FriendsSince,
                online = presence.IsOnline(friend.UserId),
            }));
        }).RequireAuthorization();

        app.MapGet("/api/users/{handle}/profile", async (
            string handle,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await social.GetProfileAsync(principal.UserId(), handle, cancellationToken));
            }
            catch (ValidationException error)
            {
                return Results.NotFound(new { error = error.Message });
            }
        }).RequireAuthorization();

        app.MapPatch("/api/me", async (
            UpdateProfileRequest body,
            ClaimsPrincipal principal,
            SocialService social,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var user = await social.UpdateProfileAsync(
                    principal.UserId(),
                    body.DisplayName ?? string.Empty,
                    body.Bio,
                    cancellationToken);
                return Results.Ok(new { user.Id, user.Handle, user.DisplayName, user.Bio });
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        }).RequireAuthorization();
    }
}
