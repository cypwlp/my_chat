using System.Security.Claims;
using Chat.Api.Contracts;
using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Chat.Api.Endpoints;

public sealed record CreateGroupRequest(string Title, Guid[] MemberIds);

public sealed record AddMemberRequest(Guid UserId);

public sealed record SetMemberRoleRequest(string Role);

public static class GroupEndpoints
{
    public static void MapGroupEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/conversations").RequireAuthorization();

        group.MapPost("/group", async (
            CreateGroupRequest body,
            ClaimsPrincipal principal,
            ChatService chat,
            IChatNotifier notifier,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var conversation = await chat.CreateGroupAsync(
                    principal.UserId(),
                    body.Title,
                    body.MemberIds ?? [],
                    cancellationToken);

                // Everyone who was pulled in should see it without a reload.
                foreach (var memberId in body.MemberIds ?? [])
                {
                    await notifier.ConversationChangedAsync(memberId, conversation.Id, cancellationToken);
                }

                return Results.Ok(ConversationDto.From(conversation, 0));
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });

        group.MapGet("/{conversationId:guid}/members", async (
            Guid conversationId,
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var members = await chat.ListMembersAsync(
                    conversationId,
                    principal.UserId(),
                    cancellationToken);
                return Results.Ok(members);
            }
            catch (NotAMemberException)
            {
                return Results.NotFound();
            }
        });

        group.MapPost("/{conversationId:guid}/members", async (
            Guid conversationId,
            AddMemberRequest body,
            ClaimsPrincipal principal,
            ChatService chat,
            IChatNotifier notifier,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await chat.AddMemberAsync(
                    conversationId,
                    principal.UserId(),
                    body.UserId,
                    cancellationToken);
                await notifier.ConversationChangedAsync(body.UserId, conversationId, cancellationToken);
                return Results.NoContent();
            }
            catch (NotAMemberException)
            {
                return Results.NotFound();
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });

        group.MapPost("/{conversationId:guid}/members/{userId:guid}/role", async (
            Guid conversationId,
            Guid userId,
            SetMemberRoleRequest body,
            ClaimsPrincipal principal,
            ChatService chat,
            IChatNotifier notifier,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await chat.SetMemberRoleAsync(
                    conversationId,
                    principal.UserId(),
                    userId,
                    body.Role,
                    cancellationToken);
                await notifier.ConversationChangedAsync(userId, conversationId, cancellationToken);
                return Results.NoContent();
            }
            catch (NotAMemberException)
            {
                return Results.NotFound();
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });

        group.MapDelete("/{conversationId:guid}/members/{userId:guid}", async (
            Guid conversationId,
            Guid userId,
            ClaimsPrincipal principal,
            ChatService chat,
            IChatNotifier notifier,
            CancellationToken cancellationToken) =>
        {
            try
            {
                await chat.RemoveMemberAsync(
                    conversationId,
                    principal.UserId(),
                    userId,
                    cancellationToken);
                await notifier.ConversationChangedAsync(userId, conversationId, cancellationToken);
                return Results.NoContent();
            }
            catch (NotAMemberException)
            {
                return Results.NotFound();
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });
    }
}
