using System.Security.Claims;
using Chat.Domain;

namespace Chat.Api.Contracts;

public sealed record RegisterRequest(string Handle, string DisplayName, string Password);

public sealed record LoginRequest(string Handle, string Password);

public sealed record CreateDirectRequest(Guid OtherUserId);

public sealed record SetReadRequest(long Seq);

public sealed record UserDto(Guid Id, string Handle, string DisplayName)
{
    public static UserDto From(User user) => new(user.Id, user.Handle, user.DisplayName);

    public static UserDto FromPrincipal(ClaimsPrincipal principal) => new(
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
        principal.FindFirstValue(ClaimTypes.GivenName)
            ?? principal.FindFirstValue(ClaimTypes.Name)
            ?? string.Empty);
}

public sealed record MessageDto(
    Guid Id,
    Guid ConversationId,
    long Seq,
    Guid SenderId,
    string? Body,
    DateTimeOffset CreatedAt,
    string Kind,
    Guid? AttachmentId,
    string? SenderHandle,
    DateTimeOffset? EditedAt = null)
{
    public static MessageDto From(Message message, string? senderHandle = null) => new(
        message.Id,
        message.ConversationId,
        message.Seq,
        message.SenderId,
        message.Body,
        message.CreatedAt,
        message.Kind switch
        {
            MessageKind.Image => "image",
            MessageKind.File => "file",
            MessageKind.System => "system",
            _ => "text",
        },
        message.AttachmentId,
        senderHandle,
        message.EditedAt);
}

public sealed record AttachmentDto(Guid Id, string FileName, string Mime, long Bytes)
{
    public static AttachmentDto From(Attachment attachment) => new(
        attachment.Id,
        attachment.FileName,
        attachment.Mime,
        attachment.Bytes);
}

public sealed record ConversationDto(
    Guid Id,
    string Kind,
    string? Title,
    long LastSeq,
    long LastReadSeq,
    long PeerReadSeq = 0,
    string? PeerHandle = null,
    string? PeerDisplayName = null)
{
    public static ConversationDto From(Conversation conversation, long lastReadSeq) => new(
        conversation.Id,
        conversation.Kind == ConversationKind.Direct ? "direct" : "group",
        conversation.Title,
        conversation.NextSeq - 1,
        lastReadSeq);

    public static ConversationDto From(ConversationSummary summary) => new(
        summary.Id,
        summary.Kind,
        summary.Title,
        summary.LastSeq,
        summary.LastReadSeq,
        summary.PeerReadSeq,
        summary.PeerHandle,
        summary.PeerDisplayName);
}
