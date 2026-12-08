using System.Security.Claims;
using Chat.Api.Contracts;
using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Chat.Api.Hubs;

[Authorize]
public sealed class ChatHub(
    ChatService chat,
    IRateLimiter limiter,
    IPresenceStore presence) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserId();

        if (presence.Connect(userId, Context.ConnectionId))
        {
            await Clients.All.SendAsync("presence", new { userId, online = true });
        }

        await chat.TouchPresenceAsync(userId, Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.UserIdOrNull();
        if (userId is Guid id && presence.Disconnect(id, Context.ConnectionId))
        {
            await Clients.All.SendAsync("presence", new { userId = id, online = false });
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task<MessageDto> SendMessage(Guid conversationId, string clientMsgId, string body)
    {
        var senderId = Context.UserId();
        if (!limiter.TryAcquire(senderId))
        {
            throw new HubException("rate limited: at most 20 messages per 10 seconds");
        }

        var message = await chat.AppendMessageAsync(
            conversationId,
            senderId,
            clientMsgId,
            body,
            Context.ConnectionAborted);

        var sender = await chat.FindByIdAsync(senderId, Context.ConnectionAborted);
        var dto = MessageDto.From(message, sender?.Handle);

        // Delivery is computed from membership on every send instead of SignalR
        // groups, so removing a member takes effect immediately.
        var recipients = await chat.MemberIdsAsync(conversationId, Context.ConnectionAborted);
        await Clients.Users(recipients.Select(id => id.ToString()).ToArray())
            .SendAsync("message", dto);
        return dto;
    }

    public async Task<MessageDto> SendAttachment(
        Guid conversationId,
        string clientMsgId,
        Guid attachmentId,
        string? caption)
    {
        var senderId = Context.UserId();
        if (!limiter.TryAcquire(senderId))
        {
            throw new HubException("rate limited: at most 20 messages per 10 seconds");
        }

        var message = await chat.AppendAttachmentMessageAsync(
            conversationId,
            senderId,
            clientMsgId,
            attachmentId,
            caption,
            Context.ConnectionAborted);

        var sender = await chat.FindByIdAsync(senderId, Context.ConnectionAborted);
        var dto = MessageDto.From(message, sender?.Handle);
        var recipients = await chat.MemberIdsAsync(conversationId, Context.ConnectionAborted);
        await Clients.Users(recipients.Select(id => id.ToString()).ToArray())
            .SendAsync("message", dto);
        return dto;
    }

    public async Task Typing(Guid conversationId)
    {
        var userId = Context.UserId();
        if (!await chat.IsMemberAsync(conversationId, userId, Context.ConnectionAborted))
        {
            throw new HubException("not a member");
        }

        var recipients = (await chat.MemberIdsAsync(conversationId, Context.ConnectionAborted))
            .Where(id => id != userId)
            .Select(id => id.ToString())
            .ToArray();

        if (recipients.Length > 0)
        {
            await Clients.Users(recipients).SendAsync(
                "typing",
                new { conversationId, userId },
                Context.ConnectionAborted);
        }
    }

    public async Task<MessageDto> EditMessage(Guid messageId, string body)
    {
        var userId = Context.UserId();
        var message = await chat.EditMessageAsync(messageId, userId, body, Context.ConnectionAborted);
        var sender = await chat.FindByIdAsync(userId, Context.ConnectionAborted);
        var dto = MessageDto.From(message, sender?.Handle);

        var recipients = await chat.MemberIdsAsync(message.ConversationId, Context.ConnectionAborted);
        await Clients.Users(recipients.Select(id => id.ToString()).ToArray())
            .SendAsync("messageEdited", dto, Context.ConnectionAborted);
        return dto;
    }

    public async Task DeleteMessage(Guid messageId)
    {
        var userId = Context.UserId();
        var message = await chat.FindMessageAsync(messageId, Context.ConnectionAborted)
            ?? throw new HubException("message not found");

        await chat.DeleteMessageAsync(messageId, userId, Context.ConnectionAborted);

        var recipients = await chat.MemberIdsAsync(message.ConversationId, Context.ConnectionAborted);
        await Clients.Users(recipients.Select(id => id.ToString()).ToArray())
            .SendAsync(
                "messageDeleted",
                new { conversationId = message.ConversationId, messageId, seq = message.Seq });
    }

    public async Task<long> SetRead(Guid conversationId, long seq)
    {
        var userId = Context.UserId();
        var lastRead = await chat.MarkReadAsync(conversationId, userId, seq, Context.ConnectionAborted);
        var recipients = await chat.MemberIdsAsync(conversationId, Context.ConnectionAborted);
        await Clients.Users(recipients.Select(id => id.ToString()).ToArray())
            .SendAsync("read", new { conversationId, userId, seq = lastRead });
        return lastRead;
    }
}

public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        connection.User?.FindFirstValue(ClaimTypes.NameIdentifier);
}
