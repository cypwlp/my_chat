using System.Security.Claims;
using Chat.Api.Contracts;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Chat.Api.Hubs;

[Authorize]
public sealed class ChatHub(ChatService chat) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var userId = Context.UserId();

        // Membership, not the client, decides which groups this connection sees.
        foreach (var conversationId in await chat.ConversationIdsAsync(userId, Context.ConnectionAborted))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, Group(conversationId));
        }

        await base.OnConnectedAsync();
    }

    public async Task<MessageDto> SendMessage(Guid conversationId, string clientMsgId, string body)
    {
        var senderId = Context.UserId();
        var message = await chat.AppendMessageAsync(
            conversationId,
            senderId,
            clientMsgId,
            body,
            Context.ConnectionAborted);

        var dto = MessageDto.From(message);
        await Clients.Group(Group(conversationId)).SendAsync("message", dto);
        return dto;
    }

    public async Task<long> SetRead(Guid conversationId, long seq)
    {
        var userId = Context.UserId();
        var lastRead = await chat.MarkReadAsync(conversationId, userId, seq, Context.ConnectionAborted);
        await Clients.Group(Group(conversationId)).SendAsync("read", new { conversationId, userId, seq = lastRead });
        return lastRead;
    }

    public static string Group(Guid conversationId) => $"conv:{conversationId}";
}

public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        connection.User?.FindFirstValue(ClaimTypes.NameIdentifier);
}
