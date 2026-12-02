using Chat.Domain;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure;

/// <summary>Friends, posts (square / moments) and profiles.</summary>
public sealed class SocialService(ChatDbContext db)
{
    private const int MaxPostLength = 2000;

    // ---------- friends ----------

    public async Task<IReadOnlyList<FriendView>> ListFriendsAsync(Guid userId, CancellationToken cancellationToken) =>
        await (from request in db.FriendRequests
               join other in db.Users on
                   (request.FromUserId == userId ? request.ToUserId : request.FromUserId) equals other.Id
               where request.State == FriendRequestState.Accepted
                     && (request.FromUserId == userId || request.ToUserId == userId)
               orderby other.DisplayName
               select new FriendView(
                   other.Id,
                   other.Handle,
                   other.DisplayName,
                   request.ResolvedAt ?? request.CreatedAt))
            .ToListAsync(cancellationToken);

    public async Task<bool> AreFriendsAsync(Guid left, Guid right, CancellationToken cancellationToken) =>
        await db.FriendRequests.AnyAsync(
            request => request.State == FriendRequestState.Accepted
                       && ((request.FromUserId == left && request.ToUserId == right)
                           || (request.FromUserId == right && request.ToUserId == left)),
            cancellationToken);

    public async Task<IReadOnlyList<Guid>> FriendIdsAsync(Guid userId, CancellationToken cancellationToken) =>
        await (from request in db.FriendRequests
               where request.State == FriendRequestState.Accepted
                     && (request.FromUserId == userId || request.ToUserId == userId)
               select request.FromUserId == userId ? request.ToUserId : request.FromUserId)
            .ToListAsync(cancellationToken);

    // ---------- posts ----------

    public async Task<PostView> CreatePostAsync(
        Guid authorId,
        string body,
        PostVisibility visibility,
        Guid? attachmentId,
        CancellationToken cancellationToken)
    {
        var text = (body ?? string.Empty).Trim();
        if (text.Length == 0 && attachmentId is null)
        {
            throw new ValidationException("post body is required");
        }

        if (text.Length > MaxPostLength)
        {
            throw new ValidationException($"post must be at most {MaxPostLength} characters");
        }

        if (attachmentId is not null)
        {
            var attachment = await db.Attachments.FirstOrDefaultAsync(
                candidate => candidate.Id == attachmentId,
                cancellationToken) ?? throw new ValidationException("attachment not found");
            if (attachment.OwnerId != authorId)
            {
                throw new ValidationException("attachment belongs to another user");
            }
        }

        var post = new Post
        {
            AuthorId = authorId,
            Body = text,
            Visibility = visibility,
            AttachmentId = attachmentId,
        };
        db.Posts.Add(post);
        await db.SaveChangesAsync(cancellationToken);

        var created = await Project(db.Posts.Where(candidate => candidate.Id == post.Id), authorId, null, 1, cancellationToken);
        return created[0];
    }

    public Task<IReadOnlyList<PostView>> ListSquareAsync(
        Guid viewerId,
        DateTimeOffset? before,
        int limit,
        CancellationToken cancellationToken) =>
        Project(
            db.Posts.Where(post => post.DeletedAt == null && post.Visibility == PostVisibility.Public),
            viewerId,
            before,
            limit,
            cancellationToken);

    public async Task<IReadOnlyList<PostView>> ListFeedAsync(
        Guid viewerId,
        DateTimeOffset? before,
        int limit,
        CancellationToken cancellationToken)
    {
        var friends = await FriendIdsAsync(viewerId, cancellationToken);
        return await Project(
            db.Posts.Where(post => post.DeletedAt == null
                                   && (post.AuthorId == viewerId
                                       || (post.Visibility == PostVisibility.Friends && friends.Contains(post.AuthorId)))),
            viewerId,
            before,
            limit,
            cancellationToken);
    }

    public async Task<IReadOnlyList<PostView>> ListUserPostsAsync(
        Guid viewerId,
        Guid authorId,
        DateTimeOffset? before,
        int limit,
        CancellationToken cancellationToken)
    {
        IQueryable<Post> query = db.Posts.Where(post => post.DeletedAt == null && post.AuthorId == authorId);

        if (authorId != viewerId)
        {
            query = await AreFriendsAsync(viewerId, authorId, cancellationToken)
                ? query.Where(post => post.Visibility == PostVisibility.Public
                                      || post.Visibility == PostVisibility.Friends)
                : query.Where(post => post.Visibility == PostVisibility.Public);
        }

        return await Project(query, viewerId, before, limit, cancellationToken);
    }

    public async Task<bool> SetLikeAsync(
        Guid postId,
        Guid userId,
        bool liked,
        CancellationToken cancellationToken)
    {
        var post = await db.Posts.FirstOrDefaultAsync(
            candidate => candidate.Id == postId && candidate.DeletedAt == null,
            cancellationToken) ?? throw new ValidationException("post not found");

        if (!await CanViewAsync(post, userId, cancellationToken))
        {
            throw new ValidationException("post not found");
        }

        var existing = await db.PostLikes.FirstOrDefaultAsync(
            like => like.PostId == postId && like.UserId == userId,
            cancellationToken);

        if (liked && existing is null)
        {
            db.PostLikes.Add(new PostLike { PostId = postId, UserId = userId });
        }
        else if (!liked && existing is not null)
        {
            db.PostLikes.Remove(existing);
        }

        await db.SaveChangesAsync(cancellationToken);
        return liked;
    }

    public async Task DeletePostAsync(Guid postId, Guid userId, CancellationToken cancellationToken)
    {
        var post = await db.Posts.FirstOrDefaultAsync(
            candidate => candidate.Id == postId && candidate.DeletedAt == null,
            cancellationToken) ?? throw new ValidationException("post not found");

        if (post.AuthorId != userId)
        {
            throw new ValidationException("you can only delete your own posts");
        }

        post.DeletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
    }

    // ---------- profile ----------

    public async Task<Guid> UserIdByHandleAsync(string handle, CancellationToken cancellationToken)
    {
        var normalized = (handle ?? string.Empty).Trim().TrimStart('@').ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(candidate => candidate.Handle == normalized, cancellationToken)
            ?? throw new ValidationException("user not found");
        return user.Id;
    }


    public async Task<ProfileView> GetProfileAsync(Guid viewerId, string handle, CancellationToken cancellationToken)
    {
        var normalized = (handle ?? string.Empty).Trim().TrimStart('@').ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(candidate => candidate.Handle == normalized, cancellationToken)
            ?? throw new ValidationException("user not found");

        var friendIds = await FriendIdsAsync(user.Id, cancellationToken);
        var posts = await db.Posts.CountAsync(
            post => post.DeletedAt == null
                    && post.AuthorId == user.Id
                    && (user.Id == viewerId
                        || post.Visibility == PostVisibility.Public
                        || (post.Visibility == PostVisibility.Friends && friendIds.Contains(viewerId))),
            cancellationToken);

        return new ProfileView(
            user.Id,
            user.Handle,
            user.DisplayName,
            user.Bio,
            user.CreatedAt,
            friendIds.Count,
            posts,
            await db.ConversationMembers.CountAsync(member => member.UserId == user.Id, cancellationToken));
    }

    public async Task<User> UpdateProfileAsync(
        Guid userId,
        string displayName,
        string? bio,
        CancellationToken cancellationToken)
    {
        var user = await db.Users.FirstOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken)
            ?? throw new ValidationException("user not found");

        var name = (displayName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ValidationException("display name is required");
        }

        if (name.Length > 64)
        {
            throw new ValidationException("display name must be at most 64 characters");
        }

        var text = (bio ?? string.Empty).Trim();
        if (text.Length > 280)
        {
            throw new ValidationException("bio must be at most 280 characters");
        }

        user.DisplayName = name;
        user.Bio = text.Length == 0 ? null : text;
        await db.SaveChangesAsync(cancellationToken);
        return user;
    }

    // ---------- helpers ----------

    private async Task<bool> CanViewAsync(Post post, Guid viewerId, CancellationToken cancellationToken)
    {
        if (post.AuthorId == viewerId || post.Visibility == PostVisibility.Public)
        {
            return true;
        }

        return await AreFriendsAsync(post.AuthorId, viewerId, cancellationToken);
    }

    private static async Task<IReadOnlyList<PostView>> Project(
        IQueryable<Post> query,
        Guid viewerId,
        DateTimeOffset? before,
        int limit,
        CancellationToken cancellationToken)
    {
        if (before is not null)
        {
            query = query.Where(post => post.CreatedAt < before);
        }

        return await query
            .OrderByDescending(post => post.CreatedAt)
            .ThenByDescending(post => post.Id)
            .Take(Math.Clamp(limit <= 0 ? 20 : limit, 1, 50))
            .Select(post => new PostView(
                post.Id,
                post.AuthorId,
                post.Author!.Handle,
                post.Author.DisplayName,
                post.Body,
                post.Visibility == PostVisibility.Public ? "public" : "friends",
                post.AttachmentId,
                post.CreatedAt,
                post.Likes.Count,
                post.Likes.Any(like => like.UserId == viewerId)))
            .ToListAsync(cancellationToken);
    }
}
