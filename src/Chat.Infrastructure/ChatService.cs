using System.Text.RegularExpressions;
using Chat.Domain;
using Microsoft.EntityFrameworkCore;

namespace Chat.Infrastructure;

/// <summary>
/// All conversation rules live here so the HTTP endpoints and the SignalR hub
/// cannot drift apart. Membership is checked on every read and every write.
/// </summary>
public sealed class ChatService(ChatDbContext db)
{
    private const int MaxMessageLength = 4000;
    private static readonly Regex HandlePattern = new("^[a-z0-9_]{3,32}$", RegexOptions.Compiled);

    public async Task<User> RegisterAsync(
        string? handle,
        string? displayName,
        string? password,
        CancellationToken cancellationToken)
    {
        var normalized = (handle ?? string.Empty).Trim().ToLowerInvariant();
        var secret = password ?? string.Empty;
        if (!HandlePattern.IsMatch(normalized))
        {
            throw new ValidationException("handle must be 3-32 characters: a-z, 0-9 or _");
        }

        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new ValidationException("display name is required");
        }

        if (secret.Length < 8)
        {
            throw new ValidationException("password must be at least 8 characters");
        }

        if (await db.Users.AnyAsync(user => user.Handle == normalized, cancellationToken))
        {
            throw new HandleTakenException(normalized);
        }

        var created = new User
        {
            Handle = normalized,
            DisplayName = displayName.Trim(),
            PasswordHash = PasswordHasher.Hash(secret),
        };
        db.Users.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        return created;
    }

    public async Task<User?> AuthenticateAsync(string handle, string password, CancellationToken cancellationToken)
    {
        var normalized = (handle ?? string.Empty).Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(
            candidate => candidate.Handle == normalized && candidate.Status == UserStatus.Active,
            cancellationToken);

        // Note: a missing user is rejected faster than a wrong password. That is
        // acceptable for the scaffold; add a dummy hash if enumeration matters.
        return user is not null && PasswordHasher.Verify(password ?? string.Empty, user.PasswordHash)
            ? user
            : null;
    }

    public Task<bool> IsMemberAsync(Guid conversationId, Guid userId, CancellationToken cancellationToken) =>
        db.ConversationMembers.AnyAsync(
            member => member.ConversationId == conversationId && member.UserId == userId,
            cancellationToken);

    public async Task<IReadOnlyList<Guid>> ConversationIdsAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.ConversationMembers
            .Where(member => member.UserId == userId)
            .Select(member => member.ConversationId)
            .ToListAsync(cancellationToken);

    public async Task<Conversation> CreateDirectAsync(Guid userA, Guid userB, CancellationToken cancellationToken)
    {
        if (userA == userB)
        {
            throw new ValidationException("cannot start a direct conversation with yourself");
        }

        var existing = await db.Conversations
            .Where(conversation => conversation.Kind == ConversationKind.Direct
                                   && conversation.Members.Count == 2
                                   && conversation.Members.Any(member => member.UserId == userA)
                                   && conversation.Members.Any(member => member.UserId == userB))
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            return existing;
        }

        var created = new Conversation
        {
            Kind = ConversationKind.Direct,
            CreatedBy = userA,
        };
        created.Members.Add(new ConversationMember
        {
            ConversationId = created.Id,
            UserId = userA,
            Role = MemberRole.Owner,
        });
        created.Members.Add(new ConversationMember
        {
            ConversationId = created.Id,
            UserId = userB,
        });

        db.Conversations.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        return created;
    }

    public async Task<IReadOnlyList<ConversationSummary>> ListConversationsAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        await db.Conversations
            .Where(conversation => conversation.Members.Any(member => member.UserId == userId))
            .OrderByDescending(conversation => conversation.CreatedAt)
            .Select(conversation => new ConversationSummary(
                conversation.Id,
                conversation.Kind == ConversationKind.Direct ? "direct" : "group",
                conversation.Title,
                conversation.NextSeq - 1,
                conversation.Members
                    .Where(member => member.UserId == userId)
                    .Select(member => member.LastReadSeq)
                    .FirstOrDefault()))
            .ToListAsync(cancellationToken);

    public async Task<Message> AppendMessageAsync(
        Guid conversationId,
        Guid senderId,
        string? clientMsgId,
        string body,
        CancellationToken cancellationToken)
    {
        if (!await IsMemberAsync(conversationId, senderId, cancellationToken))
        {
            throw new NotAMemberException(conversationId, senderId);
        }

        var text = (body ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            throw new ValidationException("message body is required");
        }

        if (text.Length > MaxMessageLength)
        {
            throw new ValidationException($"message body must be at most {MaxMessageLength} characters");
        }

        var clientId = string.IsNullOrWhiteSpace(clientMsgId) ? null : clientMsgId.Trim();
        if (clientId is not null)
        {
            var duplicate = await db.Messages.FirstOrDefaultAsync(
                message => message.ConversationId == conversationId
                           && message.SenderId == senderId
                           && message.ClientMsgId == clientId,
                cancellationToken);

            if (duplicate is not null)
            {
                return duplicate;
            }
        }

        // SQLite serialises writers, so read-and-bump inside one transaction is
        // atomic here. On Postgres this becomes SELECT ... FOR UPDATE.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var conversation = await db.Conversations.SingleAsync(
            candidate => candidate.Id == conversationId,
            cancellationToken);

        var message = new Message
        {
            ConversationId = conversationId,
            Seq = conversation.NextSeq,
            SenderId = senderId,
            ClientMsgId = clientId,
            Body = text,
        };
        conversation.NextSeq += 1;
        db.Messages.Add(message);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException) when (clientId is not null)
        {
            // Two identical sends raced past the duplicate check; the unique
            // index is the source of truth, so return the winner.
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var winner = await db.Messages.FirstOrDefaultAsync(
                candidate => candidate.ConversationId == conversationId
                             && candidate.SenderId == senderId
                             && candidate.ClientMsgId == clientId,
                cancellationToken);
            if (winner is not null)
            {
                return winner;
            }

            throw;
        }

        return message;
    }

    public async Task<IReadOnlyList<Message>> GetMessagesAsync(
        Guid conversationId,
        Guid readerId,
        long sinceSeq,
        int limit,
        CancellationToken cancellationToken)
    {
        if (!await IsMemberAsync(conversationId, readerId, cancellationToken))
        {
            throw new NotAMemberException(conversationId, readerId);
        }

        var take = Math.Clamp(limit <= 0 ? 50 : limit, 1, 200);
        return await db.Messages
            .Where(message => message.ConversationId == conversationId
                              && message.Seq > sinceSeq
                              && message.DeletedAt == null)
            .OrderBy(message => message.Seq)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<long> MarkReadAsync(
        Guid conversationId,
        Guid userId,
        long seq,
        CancellationToken cancellationToken)
    {
        var member = await db.ConversationMembers.FirstOrDefaultAsync(
            candidate => candidate.ConversationId == conversationId && candidate.UserId == userId,
            cancellationToken) ?? throw new NotAMemberException(conversationId, userId);

        if (seq > member.LastReadSeq)
        {
            member.LastReadSeq = seq;
            await db.SaveChangesAsync(cancellationToken);
        }

        return member.LastReadSeq;
    }

    public async Task TouchPresenceAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await db.Users.FindAsync([userId], cancellationToken);
        if (user is not null)
        {
            user.LastSeenAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
