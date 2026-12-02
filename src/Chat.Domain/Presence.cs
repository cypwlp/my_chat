namespace Chat.Domain;

/// <summary>Online state, keyed by user. Implemented in memory for the scaffold;
/// a Redis implementation only has to swap this registration.</summary>
public interface IPresenceStore
{
    /// <returns>True when this connection made the user online.</returns>
    bool Connect(Guid userId, string connectionId);

    /// <returns>True when the user went offline (last connection closed).</returns>
    bool Disconnect(Guid userId, string connectionId);

    bool IsOnline(Guid userId);

    IReadOnlyCollection<Guid> OnlineUsers();
}

/// <summary>Per-user throttle for hub calls. In-memory for a single instance,
/// Redis-backed when several instances share traffic.</summary>
public interface IRateLimiter
{
    bool TryAcquire(Guid userId);

    string Describe();
}
