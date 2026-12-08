namespace Chat.Domain;

public enum UserStatus
{
    Active,
    Suspended,
    Deleted,
}

public enum ConversationKind
{
    Direct,
    Group,
}

public enum MemberRole
{
    Member,
    Admin,
    Owner,
}

public enum MessageKind
{
    Text,
    Image,
    File,
    System,
}

public enum FriendRequestState
{
    Pending,
    Accepted,
    Rejected,
    Blocked,
}

public sealed class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Handle { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string? Bio { get; set; }
    public string PasswordHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSeenAt { get; set; }
    public UserStatus Status { get; set; } = UserStatus.Active;
}

public sealed class Conversation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ConversationKind Kind { get; set; } = ConversationKind.Direct;
    public string? Title { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Next sequence number to hand out. Never exposed to clients.</summary>
    public long NextSeq { get; set; } = 1;

    public List<ConversationMember> Members { get; set; } = [];
    public List<Message> Messages { get; set; } = [];
}

public sealed class ConversationMember
{
    public Guid ConversationId { get; set; }
    public Guid UserId { get; set; }
    public MemberRole Role { get; set; } = MemberRole.Member;
    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Highest message sequence this member has read.</summary>
    public long LastReadSeq { get; set; }

    public bool Muted { get; set; }

    public Conversation? Conversation { get; set; }
    public User? User { get; set; }
}

public sealed class Message
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConversationId { get; set; }
    public long Seq { get; set; }
    public Guid SenderId { get; set; }
    public string? ClientMsgId { get; set; }
    public MessageKind Kind { get; set; } = MessageKind.Text;
    public string? Body { get; set; }
    public Guid? AttachmentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EditedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class Attachment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OwnerId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string Mime { get; set; } = "application/octet-stream";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string StorageKey { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class FriendRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FromUserId { get; set; }
    public Guid ToUserId { get; set; }
    public FriendRequestState State { get; set; } = FriendRequestState.Pending;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed record MemberView(
    Guid UserId,
    string Handle,
    string DisplayName,
    string Role,
    DateTimeOffset JoinedAt);

public sealed record FriendRequestView(
    Guid Id,
    Guid FromUserId,
    string FromHandle,
    string FromDisplayName,
    DateTimeOffset CreatedAt);

public sealed record ConversationSummary(
    Guid Id,
    string Kind,
    string? Title,
    long LastSeq,
    long LastReadSeq,
    string? PeerHandle,
    string? PeerDisplayName,
    /// <summary>How far the other member has read (direct conversations only).</summary>
    long PeerReadSeq);

/// <summary>One search result: the message plus enough context to label it.</summary>
public sealed record MessageSearchHit(
    Guid MessageId,
    Guid ConversationId,
    string ConversationLabel,
    string ConversationKind,
    long Seq,
    string SenderHandle,
    string? Body,
    DateTimeOffset CreatedAt);
