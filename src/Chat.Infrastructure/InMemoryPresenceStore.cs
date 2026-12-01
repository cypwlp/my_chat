using System.Collections.Concurrent;
using Chat.Domain;

namespace Chat.Infrastructure;

public sealed class InMemoryPresenceStore : IPresenceStore
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> _connections = new();

    public bool Connect(Guid userId, string connectionId)
    {
        var connections = _connections.GetOrAdd(userId, _ => new ConcurrentDictionary<string, byte>());
        connections[connectionId] = 0;
        return connections.Count == 1;
    }

    public bool Disconnect(Guid userId, string connectionId)
    {
        if (!_connections.TryGetValue(userId, out var connections))
        {
            return false;
        }

        connections.TryRemove(connectionId, out _);
        if (!connections.IsEmpty)
        {
            return false;
        }

        _connections.TryRemove(userId, out _);
        return true;
    }

    public bool IsOnline(Guid userId) =>
        _connections.TryGetValue(userId, out var connections) && !connections.IsEmpty;

    public IReadOnlyCollection<Guid> OnlineUsers() => _connections.Keys.ToArray();
}
