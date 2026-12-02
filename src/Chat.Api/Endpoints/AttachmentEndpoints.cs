using System.Security.Claims;
using Chat.Api.Contracts;
using Chat.Domain;
using Chat.Infrastructure;

namespace Chat.Api.Endpoints;

public static class AttachmentEndpoints
{
    public static void MapAttachmentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/attachments").RequireAuthorization();

        group.MapPost("/", async (
            HttpRequest request,
            ClaimsPrincipal principal,
            AttachmentService attachments,
            CancellationToken cancellationToken) =>
        {
            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "multipart/form-data required" });
            }

            var form = await request.ReadFormAsync(cancellationToken);
            var file = form.Files.FirstOrDefault();
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "a file is required" });
            }

            await using var stream = file.OpenReadStream();
            try
            {
                var attachment = await attachments.SaveAsync(
                    principal.UserId(),
                    file.FileName,
                    stream,
                    cancellationToken);
                return Results.Ok(AttachmentDto.From(attachment));
            }
            catch (ValidationException error)
            {
                return Results.BadRequest(new { error = error.Message });
            }
        })
        // Cookie auth + multipart: antiforgery is disabled deliberately; the
        // cookie is SameSite=Lax and uploads are same-origin (see DESIGN.md §6).
        .DisableAntiforgery();

        group.MapGet("/{attachmentId:guid}", async (
            Guid attachmentId,
            AttachmentService attachments,
            CancellationToken cancellationToken) =>
        {
            var found = await attachments.FindAsync(attachmentId, cancellationToken);
            if (found is null)
            {
                return Results.NotFound();
            }

            var (attachment, path) = found.Value;
            return Results.File(path, attachment.Mime, attachment.FileName);
        });
    }
}
