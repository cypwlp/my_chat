using System.Security.Cryptography;
using Chat.Domain;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure;

/// <summary>
/// Stores uploaded files on disk and keeps the metadata in the database. The
/// MIME type is derived from the file's magic bytes, never from the client.
/// </summary>
public sealed class AttachmentService(ChatDbContext db, AttachmentOptions options)
{
    public const long MaxBytes = 25 * 1024 * 1024;

    private static readonly (string Mime, byte[] Magic, int Offset)[] Signatures =
    [
        ("image/png", [0x89, 0x50, 0x4E, 0x47], 0),
        ("image/jpeg", [0xFF, 0xD8, 0xFF], 0),
        ("image/gif", [0x47, 0x49, 0x46, 0x38], 0),
        ("application/pdf", [0x25, 0x50, 0x44, 0x46], 0),
        ("application/zip", [0x50, 0x4B, 0x03, 0x04], 0),
        ("image/webp", [0x57, 0x45, 0x42, 0x50], 8),
    ];

    public async Task<Attachment> SaveAsync(
        Guid ownerId,
        string fileName,
        Stream content,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var copied = await CopyLimitedAsync(content, buffer, MaxBytes, cancellationToken);
        if (copied == 0)
        {
            throw new ValidationException("file is empty");
        }

        var bytes = buffer.ToArray();
        var mime = DetectMime(bytes) ?? throw new ValidationException("unsupported file type");

        var used = await db.Attachments
            .Where(attachment => attachment.OwnerId == ownerId)
            .SumAsync(attachment => attachment.Bytes, cancellationToken);
        if (used + bytes.Length > options.PerUserQuotaBytes)
        {
            throw new ValidationException(
                $"storage quota exceeded ({options.PerUserQuotaBytes / (1024 * 1024)} MB per user)");
        }

        var attachment = new Attachment
        {
            OwnerId = ownerId,
            FileName = SanitizeFileName(fileName),
            Mime = mime,
            Bytes = bytes.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            StorageKey = Guid.NewGuid().ToString("N"),
        };

        Directory.CreateDirectory(options.Path);
        var fullPath = Path.Combine(options.Path, attachment.StorageKey);
        await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);

        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(cancellationToken);
        return attachment;
    }

    public async Task<(Attachment Attachment, string Path)?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var attachment = await db.Attachments.FirstOrDefaultAsync(
            candidate => candidate.Id == id,
            cancellationToken);

        if (attachment is null)
        {
            return null;
        }

        var path = Path.Combine(options.Path, attachment.StorageKey);
        return File.Exists(path) ? (attachment, path) : null;
    }

    public Task<Attachment?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
        db.Attachments.FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);

    private static async Task<int> CopyLimitedAsync(
        Stream source,
        Stream destination,
        long limit,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;

        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0)
            {
                return (int)total;
            }

            total += read;
            if (total > limit)
            {
                throw new ValidationException($"file is larger than {limit / (1024 * 1024)} MB");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private static string? DetectMime(byte[] bytes)
    {
        foreach (var (mime, magic, offset) in Signatures)
        {
            if (bytes.Length >= offset + magic.Length
                && bytes.AsSpan(offset, magic.Length).SequenceEqual(magic))
            {
                return mime;
            }
        }

        // Plain text is allowed, but only when it really is text.
        var sample = bytes.AsSpan(0, Math.Min(bytes.Length, 4096));
        return sample.IndexOf((byte)0) < 0 ? "text/plain" : null;
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return "file";
        }
        return name.Length <= 200 ? name : name[..200];
    }
}

public sealed class AttachmentOptions
{
    public string Path { get; set; } = "uploads";

    /// <summary>Per-user storage cap; 500 MB unless configured.</summary>
    public long PerUserQuotaBytes { get; set; } = 500L * 1024 * 1024;

    /// <summary>Unreferenced uploads older than this are deleted.</summary>
    public int OrphanTtlDays { get; set; } = 7;
}
