using Chat.Api.Hubs;
using Chat.Domain;
using Microsoft.AspNetCore.SignalR;

namespace Chat.Api.Notifications;

public sealed class SignalRChatNotifier(IHubContext<ChatHub> hubs) : IChatNotifier
{
    public Task FriendRequestAsync(
        Guid userId,
        FriendRequestNotification notification,
        CancellationToken cancellationToken) =>
        hubs.Clients.User(userId.ToString()).SendAsync("friendRequest", notification, cancellationToken);

    public Task ConversationChangedAsync(
        Guid userId,
        Guid conversationId,
        CancellationToken cancellationToken) =>
        hubs.Clients.User(userId.ToString())
            .SendAsync("conversationUpdated", new { conversationId }, cancellationToken);
}
