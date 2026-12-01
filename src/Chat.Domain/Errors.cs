namespace Chat.Domain;

/// <summary>The caller is not a member of the conversation. Endpoints translate
/// this to 404 so the existence of a conversation is never leaked.</summary>
public sealed class NotAMemberException(Guid conversationId, Guid userId)
    : Exception($"user {userId} is not a member of conversation {conversationId}")
{
    public Guid ConversationId { get; } = conversationId;
    public Guid UserId { get; } = userId;
}

public sealed class ValidationException(string message) : Exception(message);

public sealed class HandleTakenException(string handle) : Exception($"handle already taken: {handle}");
