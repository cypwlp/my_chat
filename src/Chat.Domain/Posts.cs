namespace Chat.Domain;

public enum PostVisibility
{
    /// <summary>Everyone can read it (the 廣場 / square).</summary>
    Public,

    /// <summary>Only the author's friends can read it (動態 / moments).</summary>
    Friends,
}

public sealed class Post
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AuthorId { get; set; }
    public string Body { get; set; } = string.Empty;
    public PostVisibility Visibility { get; set; } = PostVisibility.Public;
    public Guid? AttachmentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }

    public User? Author { get; set; }
    public List<PostLike> Likes { get; set; } = [];
}

public sealed class PostLike
{
    public Guid PostId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Read model returned by the API; author fields are joined in.</summary>
public sealed record PostView(
    Guid Id,
    Guid AuthorId,
    string AuthorHandle,
    string AuthorDisplayName,
    string Body,
    string Visibility,
    Guid? AttachmentId,
    DateTimeOffset CreatedAt,
    int LikeCount,
    bool LikedByMe);

public sealed record FriendView(
    Guid UserId,
    string Handle,
    string DisplayName,
    DateTimeOffset FriendsSince);

public sealed record ProfileView(
    Guid UserId,
    string Handle,
    string DisplayName,
    string? Bio,
    DateTimeOffset CreatedAt,
    int Friends,
    int Posts,
    int Conversations);
