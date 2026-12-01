using System.Collections.Concurrent;

namespace Chat.Infrastructure;

/// <summary>Fixed-window limiter for hub calls. Twenty messages per ten seconds
/// per user is enough for humans and stops a runaway client.</summary>
public sealed class MessageRateLimiter
{
    private const int Capacity = 20;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<Guid, Bucket> _buckets = new();

    public bool TryAcquire(Guid userId)
    {
        var bucket = _buckets.GetOrAdd(userId, _ => new Bucket());
        lock (bucket)
        {
            var now = DateTimeOffset.UtcNow;
            if (now - bucket.WindowStart >= Window)
            {
                bucket.WindowStart = now;
                bucket.Count = 0;
            }

            if (bucket.Count >= Capacity)
            {
                return false;
            }

            bucket.Count += 1;
            return true;
        }
    }

    private sealed class Bucket
    {
        public DateTimeOffset WindowStart = DateTimeOffset.UtcNow;
        public int Count;
    }
}
