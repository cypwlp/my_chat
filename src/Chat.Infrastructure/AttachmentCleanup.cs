using Chat.Domain;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure;

public sealed record CleanupResult(int Deleted, long Bytes);

/// <summary>
/// Deletes attachments that were uploaded but never referenced by a message
/// after a grace period (an abandoned upload). Runs from a background service and
/// directly from tests.
/// </summary>
public static class AttachmentCleanup
{
    public static async Task<CleanupResult> RunOnceAsync(
        ChatDbContext db,
        AttachmentOptions options,
        CancellationToken cancellationToken)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-options.OrphanTtlDays);
        var orphans = await db.Attachments
            .Where(attachment => attachment.CreatedAt < cutoff
                                 && !db.Messages.Any(message => message.AttachmentId == attachment.Id))
            .ToListAsync(cancellationToken);

        var deleted = 0;
        long bytes = 0;

        foreach (var orphan in orphans)
        {
            var path = Path.Combine(options.Path, orphan.StorageKey);
            try
            {
                if (File.Exists(path))
                {
                    bytes += new FileInfo(path).Length;
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // Keep the row so a later run can retry.
                continue;
            }

            db.Attachments.Remove(orphan);
            deleted += 1;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new CleanupResult(deleted, bytes);
    }
}
