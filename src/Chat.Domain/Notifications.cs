namespace Chat.Domain;

public sealed record FriendRequestNotification(
    Guid RequestId,
    Guid FromUserId,
    string FromHandle,
    string FromDisplayName);

/// <summary>Out-of-band notifications (friend requests, ...). The SignalR hub is
/// only one implementation; keeping it behind an interface means the domain and
/// the HTTP endpoints never reference SignalR directly.</summary>
public interface IChatNotifier
{
    Task FriendRequestAsync(Guid userId, FriendRequestNotification notification, CancellationToken cancellationToken);
}
