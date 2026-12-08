using System.Security.Claims;
using Chat.Api.Contracts;
using Chat.Domain;
using Chat.Infrastructure;

namespace Chat.Api.Endpoints;

public static class ConversationEndpoints
{
    public static void MapConversationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/conversations").RequireAuthorization();

        group.MapGet("/", async (ClaimsPrincipal principal, ChatService chat, CancellationToken cancellationToken) =>
        {
            var summaries = await chat.ListConversationsAsync(principal.UserId(), cancellationToken);
            return Results.Ok(summaries.Select(ConversationDto.From));
        });

        group.MapPost("/direct", async (
            CreateDirectRequest request,
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var conversation = await chat.CreateDirectAsync(
                    principal.UserId(),
                    request.OtherUserId,
                    cancellationToken);
                var lastRead = await chat.MarkReadAsync(
                    conversation.Id,
                    principal.UserId(),
                    0,
                    cancellationToken);
                return Results.Ok(ConversationDto.From(conversation, lastRead));
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        });

        group.MapGet("/{conversationId:guid}/messages", async (
            Guid conversationId,
            long? sinceSeq,
            int? limit,
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var messages = await chat.GetMessagesAsync(
                    conversationId,
                    principal.UserId(),
                    sinceSeq ?? 0,
                    limit ?? 50,
                    cancellationToken);
                var handles = await chat.HandlesForAsync(
                    messages.Select(message => message.SenderId),
                    cancellationToken);
                return Results.Ok(messages.Select(message =>
                    MessageDto.From(
                        message,
                        handles.TryGetValue(message.SenderId, out var handle) ? handle : null)));
            }
            catch (NotAMemberException)
            {
                // 404, not 403: never reveal that a conversation exists.
                return Results.NotFound();
            }
        });

        group.MapGet("/messages/search", async (
            string? q,
            int? limit,
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
            Results.Ok(await chat.SearchMessagesAsync(principal.UserId(), q, limit ?? 20, cancellationToken)));

        group.MapPost("/{conversationId:guid}/read", async (
            Guid conversationId,
            SetReadRequest request,
            ClaimsPrincipal principal,
            ChatService chat,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var lastRead = await chat.MarkReadAsync(
                    conversationId,
                    principal.UserId(),
                    request.Seq,
                    cancellationToken);
                return Results.Ok(new { lastReadSeq = lastRead });
            }
            catch (NotAMemberException)
            {
                return Results.NotFound();
            }
        });
    }
}
