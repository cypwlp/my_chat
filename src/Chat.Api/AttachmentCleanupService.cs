using Chat.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Chat.Api;

/// <summary>Periodically removes abandoned uploads (see AttachmentCleanup).</summary>
public sealed class AttachmentCleanupService(
    IServiceScopeFactory scopes,
    AttachmentOptions options,
    ILogger<AttachmentCleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(12);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
                var result = await AttachmentCleanup.RunOnceAsync(db, options, stoppingToken);
                if (result.Deleted > 0)
                {
                    logger.LogInformation(
                        "Removed {Count} orphan attachments ({Bytes} bytes)",
                        result.Deleted,
                        result.Bytes);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "attachment cleanup failed; will retry");
            }

            try
            {
                await timer.WaitForNextTickAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
