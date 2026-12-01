using System.Globalization;
using System.Text.RegularExpressions;
using Chat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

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

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // UPDATE locks the row on Postgres and serialises writers on SQLite, so
        // the read-back in the same transaction cannot race with another sender.
        var seq = await AllocateSequenceAsync(conversationId, cancellationToken);
        var message = new Message
        {
            ConversationId = conversationId,
            Seq = seq,
            SenderId = senderId,
            ClientMsgId = clientId,
            Body = text,
        };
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

    private async Task<long> AllocateSequenceAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var transaction = db.Database.CurrentTransaction?.GetDbTransaction();

        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText =
                "UPDATE conversations SET \"NextSeq\" = \"NextSeq\" + 1 WHERE \"Id\" = @id";
            AddIdParameter(update, conversationId);
            if (await update.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                throw new ValidationException("conversation no longer exists");
            }
        }

        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = "SELECT \"NextSeq\" - 1 FROM conversations WHERE \"Id\" = @id";
        AddIdParameter(select, conversationId);
        var value = await select.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static void AddIdParameter(System.Data.Common.DbCommand command, Guid conversationId)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@id";
        parameter.Value = conversationId;
        command.Parameters.Add(parameter);
    }

    public async Task<User?> FindByHandleAsync(string handle, CancellationToken cancellationToken)
    {
        var normalized = (handle ?? string.Empty).Trim().TrimStart('@').ToLowerInvariant();
        return await db.Users.FirstOrDefaultAsync(
            candidate => candidate.Handle == normalized && candidate.Status == UserStatus.Active,
            cancellationToken);
    }

    public Task<User?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Users.FirstOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken);

    public async Task<FriendRequest> SendFriendRequestAsync(
        Guid fromUserId,
        string toHandle,
        CancellationToken cancellationToken)
    {
        var target = await FindByHandleAsync(toHandle, cancellationToken)
            ?? throw new ValidationException("user not found");

        if (target.Id == fromUserId)
        {
            throw new ValidationException("cannot send a friend request to yourself");
        }

        var existing = await db.FriendRequests.FirstOrDefaultAsync(
            request => (request.FromUserId == fromUserId && request.ToUserId == target.Id)
                       || (request.FromUserId == target.Id && request.ToUserId == fromUserId),
            cancellationToken);

        if (existing is not null)
        {
            if (existing.State == FriendRequestState.Blocked)
            {
                throw new ValidationException("this user is blocked");
            }

            if (existing.State == FriendRequestState.Pending)
            {
                return existing;
            }

            existing.FromUserId = fromUserId;
            existing.ToUserId = target.Id;
            existing.State = FriendRequestState.Pending;
            existing.CreatedAt = DateTimeOffset.UtcNow;
            existing.ResolvedAt = null;
            await db.SaveChangesAsync(cancellationToken);
            return existing;
        }

        var created = new FriendRequest
        {
            FromUserId = fromUserId,
            ToUserId = target.Id,
        };
        db.FriendRequests.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        return created;
    }

    public async Task<IReadOnlyList<FriendRequest>> ListIncomingAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        await db.FriendRequests
            .Where(request => request.ToUserId == userId && request.State == FriendRequestState.Pending)
            .OrderByDescending(request => request.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<FriendRequestView>> ListIncomingViewAsync(
        Guid userId,
        CancellationToken cancellationToken) =>
        await (from request in db.FriendRequests
               join user in db.Users on request.FromUserId equals user.Id
               where request.ToUserId == userId && request.State == FriendRequestState.Pending
               orderby request.CreatedAt descending
               select new FriendRequestView(
                   request.Id,
                   request.FromUserId,
                   user.Handle,
                   user.DisplayName,
                   request.CreatedAt))
            .ToListAsync(cancellationToken);

    public async Task<FriendRequest> RespondAsync(
        Guid requestId,
        Guid userId,
        bool accept,
        CancellationToken cancellationToken)
    {
        var request = await db.FriendRequests.FirstOrDefaultAsync(
            candidate => candidate.Id == requestId && candidate.ToUserId == userId,
            cancellationToken) ?? throw new ValidationException("request not found");

        if (request.State != FriendRequestState.Pending)
        {
            throw new ValidationException("request already resolved");
        }

        request.State = accept ? FriendRequestState.Accepted : FriendRequestState.Rejected;
        request.ResolvedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        if (accept)
        {
            await CreateDirectAsync(request.FromUserId, request.ToUserId, cancellationToken);
        }

        return request;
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
