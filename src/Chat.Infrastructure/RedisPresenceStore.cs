using System.Globalization;
using Chat.Domain;
using StackExchange.Redis;

namespace Chat.Infrastructure;

/// <summary>
/// Presence backed by Redis so several API instances share the same view.
/// Each connection is a sorted-set member scored by its expiry; a crashed
/// instance stops refreshing and its members age out on their own.
/// </summary>
public sealed class RedisPresenceStore(IConnectionMultiplexer redis) : IPresenceStore
{
    private static readonly TimeSpan ConnectionTtl = TimeSpan.FromSeconds(90);
    private const string Prefix = "mychat:presence:";

    private static string Key(Guid userId) => $"{Prefix}{userId}";

    public bool Connect(Guid userId, string connectionId)
    {
        var database = redis.GetDatabase();
        var now = Now();
        var key = Key(userId);

        // Drop connections that were never refreshed (dead processes).
        database.SortedSetRemoveRangeByScore(key, double.NegativeInfinity, now);
        var alreadyOnline = database.SortedSetLength(key, now, double.PositiveInfinity) > 0;

        database.SortedSetAdd(key, connectionId, now + ConnectionTtl.TotalSeconds);
        database.KeyExpire(key, ConnectionTtl + TimeSpan.FromMinutes(5));

        return !alreadyOnline;
    }

    public bool Disconnect(Guid userId, string connectionId)
    {
        var database = redis.GetDatabase();
        var key = Key(userId);
        database.SortedSetRemove(key, connectionId);

        var now = Now();
        var remaining = database.SortedSetLength(key, now, double.PositiveInfinity);
        if (remaining == 0)
        {
            database.KeyDelete(key);
            return true;
        }

        return false;
    }

    public bool IsOnline(Guid userId)
    {
        var database = redis.GetDatabase();
        return database.SortedSetLength(Key(userId), Now(), double.PositiveInfinity) > 0;
    }

    public IReadOnlyCollection<Guid> OnlineUsers()
    {
        var database = redis.GetDatabase();
        var now = Now();
        var users = new HashSet<Guid>();

        foreach (var endpoint in redis.GetEndPoints())
        {
            var server = redis.GetServer(endpoint);
            if (!server.IsConnected || server.IsReplica)
            {
                continue;
            }

            foreach (var key in server.Keys(pattern: $"{Prefix}*", pageSize: 500))
            {
                if (database.SortedSetLength(key, now, double.PositiveInfinity) == 0)
                {
                    continue;
                }

                var suffix = key.ToString()[Prefix.Length..];
                if (Guid.TryParse(suffix, out var userId))
                {
                    users.Add(userId);
                }
            }
        }

        return users;
    }

    private static double Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}

/// <summary>Fixed window per user, shared through Redis.</summary>
public sealed class RedisRateLimiter(IConnectionMultiplexer redis, int capacity = 20, int windowSeconds = 10)
    : IRateLimiter
{
    public bool TryAcquire(Guid userId)
    {
        var database = redis.GetDatabase();
        var window = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / windowSeconds;
        var key = $"mychat:ratelimit:{userId}:{window}";

        var count = database.StringIncrement(key);
        if (count == 1)
        {
            database.KeyExpire(key, TimeSpan.FromSeconds(windowSeconds * 2));
        }

        return count <= capacity;
    }

    public string Describe() =>
        string.Create(CultureInfo.InvariantCulture, $"{capacity} per {windowSeconds}s (redis)");
}
