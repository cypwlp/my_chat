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

    /// <summary>
    /// One CJK character is a real search ("嗨"), while one latin letter is noise.
    /// </summary>
    private static bool IsSearchableTerm(string term)
    {
        var runes = term.EnumerateRunes().ToList();
        return runes.Count >= 2 || (runes.Count == 1 && runes[0].Value >= 0x2E80);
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
                    .FirstOrDefault(),
                conversation.Kind == ConversationKind.Direct
                    ? conversation.Members
                        .Where(member => member.UserId != userId)
                        .Select(member => member.User!.Handle)
                        .FirstOrDefault()
                    : null,
                conversation.Kind == ConversationKind.Direct
                    ? conversation.Members
                        .Where(member => member.UserId != userId)
                        .Select(member => member.User!.DisplayName)
                        .FirstOrDefault()
                    : null,
                conversation.Kind == ConversationKind.Direct
                    ? conversation.Members
                        .Where(member => member.UserId != userId)
                        .Select(member => member.LastReadSeq)
                        .FirstOrDefault()
                    : 0))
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

        return await AppendCoreAsync(
            conversationId,
            senderId,
            clientId,
            text,
            MessageKind.Text,
            null,
            cancellationToken);
    }

    public async Task<Message> AppendAttachmentMessageAsync(
        Guid conversationId,
        Guid senderId,
        string? clientMsgId,
        Guid attachmentId,
        string? caption,
        CancellationToken cancellationToken)
    {
        if (!await IsMemberAsync(conversationId, senderId, cancellationToken))
        {
            throw new NotAMemberException(conversationId, senderId);
        }

        var attachment = await db.Attachments.FirstOrDefaultAsync(
            candidate => candidate.Id == attachmentId,
            cancellationToken) ?? throw new ValidationException("attachment not found");

        if (attachment.OwnerId != senderId)
        {
            throw new ValidationException("attachment belongs to another user");
        }

        var kind = attachment.Mime.StartsWith("image/", StringComparison.Ordinal)
            ? MessageKind.Image
            : MessageKind.File;

        var text = string.IsNullOrWhiteSpace(caption) ? attachment.FileName : caption.Trim();
        if (text.Length > MaxMessageLength)
        {
            throw new ValidationException($"caption must be at most {MaxMessageLength} characters");
        }

        var clientId = string.IsNullOrWhiteSpace(clientMsgId) ? null : clientMsgId.Trim();
        return await AppendCoreAsync(
            conversationId,
            senderId,
            clientId,
            text,
            kind,
            attachmentId,
            cancellationToken);
    }

    private async Task<Message> AppendCoreAsync(
        Guid conversationId,
        Guid senderId,
        string? clientId,
        string text,
        MessageKind kind,
        Guid? attachmentId,
        CancellationToken cancellationToken)
    {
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
            Kind = kind,
            Body = text,
            AttachmentId = attachmentId,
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

    public async Task<IReadOnlyList<MessageSearchHit>> SearchMessagesAsync(
        Guid userId,
        string? query,
        int limit,
        CancellationToken cancellationToken)
    {
        var term = (query ?? string.Empty).Trim().ToLowerInvariant();
        if (!IsSearchableTerm(term))
        {
            return [];
        }

        var take = Math.Clamp(limit <= 0 ? 20 : limit, 1, 50);

        var hits = await (from message in db.Messages
                          join conversation in db.Conversations on message.ConversationId equals conversation.Id
                          join sender in db.Users on message.SenderId equals sender.Id
                          where message.DeletedAt == null
                                && message.Body != null
                                && message.Body.ToLower().Contains(term)
                                && conversation.Members.Any(member => member.UserId == userId)
                          orderby message.CreatedAt descending
                          select new
                          {
                              message.Id,
                              message.ConversationId,
                              message.Seq,
                              message.Body,
                              message.CreatedAt,
                              SenderHandle = sender.Handle,
                              conversation.Kind,
                              conversation.Title,
                              PeerDisplayName = conversation.Members
                                  .Where(member => member.UserId != userId)
                                  .Select(member => member.User!.DisplayName)
                                  .FirstOrDefault(),
                          })
            .Take(take)
            .ToListAsync(cancellationToken);

        return hits
            .Select(hit => new MessageSearchHit(
                hit.Id,
                hit.ConversationId,
                hit.Kind == ConversationKind.Direct
                    ? hit.PeerDisplayName ?? "Direct message"
                    : hit.Title ?? "Group",
                hit.Kind == ConversationKind.Direct ? "direct" : "group",
                hit.Seq,
                hit.SenderHandle,
                hit.Body,
                hit.CreatedAt))
            .ToList();
    }

    public Task<Message?> FindMessageAsync(Guid messageId, CancellationToken cancellationToken) =>
        db.Messages.FirstOrDefaultAsync(
            message => message.Id == messageId && message.DeletedAt == null,
            cancellationToken);

    public async Task<Message> EditMessageAsync(
        Guid messageId,
        Guid actorId,
        string? body,
        CancellationToken cancellationToken)
    {
        var message = await db.Messages.FirstOrDefaultAsync(
            candidate => candidate.Id == messageId && candidate.DeletedAt == null,
            cancellationToken) ?? throw new ValidationException("message not found");

        if (message.SenderId != actorId)
        {
            throw new ValidationException("you can only edit your own messages");
        }

        if (message.Kind != MessageKind.Text)
        {
            throw new ValidationException("attachments cannot be edited");
        }

        var text = (body ?? string.Empty).Trim();
        if (text.Length is 0 or > 4000)
        {
            throw new ValidationException("message body must be 1-4000 characters");
        }

        message.Body = text;
        message.EditedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return message;
    }

    public async Task DeleteMessageAsync(
        Guid messageId,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var message = await db.Messages.FirstOrDefaultAsync(
            candidate => candidate.Id == messageId && candidate.DeletedAt == null,
            cancellationToken) ?? throw new ValidationException("message not found");

        if (message.SenderId != actorId)
        {
            throw new ValidationException("you can only delete your own messages");
        }

        if (!await IsMemberAsync(message.ConversationId, actorId, cancellationToken))
        {
            throw new NotAMemberException(message.ConversationId, actorId);
        }

        message.DeletedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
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

    public async Task<IReadOnlyDictionary<Guid, string>> HandlesForAsync(
        IEnumerable<Guid> userIds,
        CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        return await db.Users
            .Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.Handle })
            .ToDictionaryAsync(entry => entry.Id, entry => entry.Handle, cancellationToken);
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


    public async Task<IReadOnlyList<Guid>> MemberIdsAsync(
        Guid conversationId,
        CancellationToken cancellationToken) =>
        await db.ConversationMembers
            .Where(member => member.ConversationId == conversationId)
            .Select(member => member.UserId)
            .ToListAsync(cancellationToken);

    public async Task<Conversation> CreateGroupAsync(
        Guid ownerId,
        string title,
        IEnumerable<Guid> memberIds,
        CancellationToken cancellationToken)
    {
        var name = (title ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            throw new ValidationException("group title is required");
        }

        if (name.Length > 120)
        {
            throw new ValidationException("group title must be at most 120 characters");
        }

        var others = memberIds.Distinct().Where(id => id != ownerId).ToList();
        if (others.Count > 0)
        {
            var found = await db.Users.CountAsync(user => others.Contains(user.Id), cancellationToken);
            if (found != others.Count)
            {
                throw new ValidationException("one or more members do not exist");
            }
        }

        var conversation = new Conversation
        {
            Kind = ConversationKind.Group,
            Title = name,
            CreatedBy = ownerId,
        };
        conversation.Members.Add(new ConversationMember
        {
            ConversationId = conversation.Id,
            UserId = ownerId,
            Role = MemberRole.Owner,
        });
        foreach (var userId in others)
        {
            conversation.Members.Add(new ConversationMember
            {
                ConversationId = conversation.Id,
                UserId = userId,
            });
        }

        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(cancellationToken);
        return conversation;
    }

    public async Task<IReadOnlyList<MemberView>> ListMembersAsync(
        Guid conversationId,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        if (!await IsMemberAsync(conversationId, actorId, cancellationToken))
        {
            throw new NotAMemberException(conversationId, actorId);
        }

        return await (from member in db.ConversationMembers
                      join user in db.Users on member.UserId equals user.Id
                      where member.ConversationId == conversationId
                      orderby member.Role descending, user.Handle
                      select new MemberView(
                          member.UserId,
                          user.Handle,
                          user.DisplayName,
                          member.Role == MemberRole.Owner
                              ? "owner"
                              : member.Role == MemberRole.Admin ? "admin" : "member",
                          member.JoinedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task AddMemberAsync(
        Guid conversationId,
        Guid actorId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        await RequireManagerAsync(conversationId, actorId, cancellationToken);

        if (await db.Users.CountAsync(user => user.Id == userId, cancellationToken) == 0)
        {
            throw new ValidationException("user not found");
        }

        if (await db.ConversationMembers.AnyAsync(
                member => member.ConversationId == conversationId && member.UserId == userId,
                cancellationToken))
        {
            throw new ValidationException("already a member");
        }

        db.ConversationMembers.Add(new ConversationMember
        {
            ConversationId = conversationId,
            UserId = userId,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RemoveMemberAsync(
        Guid conversationId,
        Guid actorId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        await RequireManagerAsync(conversationId, actorId, cancellationToken);

        var target = await db.ConversationMembers.FirstOrDefaultAsync(
            member => member.ConversationId == conversationId && member.UserId == userId,
            cancellationToken) ?? throw new ValidationException("not a member");

        if (target.Role == MemberRole.Owner)
        {
            throw new ValidationException("the owner cannot be removed");
        }

        db.ConversationMembers.Remove(target);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetMemberRoleAsync(
        Guid conversationId,
        Guid actorId,
        Guid userId,
        string? role,
        CancellationToken cancellationToken)
    {
        var actor = await db.ConversationMembers.FirstOrDefaultAsync(
            member => member.ConversationId == conversationId && member.UserId == actorId,
            cancellationToken) ?? throw new NotAMemberException(conversationId, actorId);

        // Only the owner hands out or takes back admin rights.
        if (actor.Role != MemberRole.Owner)
        {
            throw new ValidationException("only the owner can change roles");
        }

        var wanted = (role ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "admin" => MemberRole.Admin,
            "member" => MemberRole.Member,
            _ => throw new ValidationException("role must be admin or member"),
        };

        var target = await db.ConversationMembers.FirstOrDefaultAsync(
            member => member.ConversationId == conversationId && member.UserId == userId,
            cancellationToken) ?? throw new ValidationException("not a member");

        if (target.Role == MemberRole.Owner)
        {
            throw new ValidationException("the owner role cannot be changed");
        }

        target.Role = wanted;
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task RequireManagerAsync(
        Guid conversationId,
        Guid actorId,
        CancellationToken cancellationToken)
    {
        var member = await db.ConversationMembers.FirstOrDefaultAsync(
            candidate => candidate.ConversationId == conversationId && candidate.UserId == actorId,
            cancellationToken) ?? throw new NotAMemberException(conversationId, actorId);

        if (member.Role == MemberRole.Member)
        {
            throw new ValidationException("only owners and admins can change members");
        }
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
