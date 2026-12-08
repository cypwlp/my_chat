using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Chat.Tests;

public sealed class ChatServiceTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"chat-test-{Guid.NewGuid():N}.db");

    private ChatDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<ChatDbContext>()
            .UseSqlite($"Data Source={_databasePath}")
            .Options;
        var context = new ChatDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            try
            {
                File.Delete(_databasePath + suffix);
            }
            catch (IOException)
            {
                // Best effort; the OS will clean the temp directory.
            }
        }
    }

    private static async Task<(ChatService Chat, User Alice, User Bob, Conversation Conversation)> SeedAsync(
        ChatDbContext context)
    {
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var conversation = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);
        return (chat, alice, bob, conversation);
    }

    [Fact]
    public async Task AppendMessage_assigns_one_monotonic_sequence_per_conversation()
    {
        await using var context = NewContext();
        var (chat, alice, _, conversation) = await SeedAsync(context);
        var other = await chat.RegisterAsync("carol", "Carol", "password123", CancellationToken.None);
        var second = await chat.CreateDirectAsync(alice.Id, other.Id, CancellationToken.None);

        var first = await chat.AppendMessageAsync(conversation.Id, alice.Id, "c1", "hello", CancellationToken.None);
        var next = await chat.AppendMessageAsync(conversation.Id, alice.Id, "c2", "world", CancellationToken.None);
        var elsewhere = await chat.AppendMessageAsync(second.Id, alice.Id, "c3", "hi carol", CancellationToken.None);

        Assert.Equal(1L, first.Seq);
        Assert.Equal(2L, next.Seq);
        Assert.True(elsewhere.Seq == 1, "sequences are scoped to a conversation");
    }

    [Fact]
    public async Task AppendMessage_is_idempotent_for_a_repeated_client_message_id()
    {
        await using var context = NewContext();
        var (chat, alice, _, conversation) = await SeedAsync(context);

        var first = await chat.AppendMessageAsync(conversation.Id, alice.Id, "same-id", "once", CancellationToken.None);
        var again = await chat.AppendMessageAsync(conversation.Id, alice.Id, "same-id", "once", CancellationToken.None);

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(1, await context.Messages.CountAsync());
    }

    [Fact]
    public async Task Messages_can_be_pulled_incrementally_with_since_seq()
    {
        await using var context = NewContext();
        var (chat, alice, bob, conversation) = await SeedAsync(context);

        for (var index = 0; index < 5; index++)
        {
            await chat.AppendMessageAsync(conversation.Id, alice.Id, $"m{index}", $"message {index}", CancellationToken.None);
        }

        var afterTwo = await chat.GetMessagesAsync(conversation.Id, bob.Id, 2, 50, CancellationToken.None);

        Assert.Equal(new long[] { 3, 4, 5 }, afterTwo.Select(message => message.Seq).ToArray());
    }

    [Fact]
    public async Task Non_members_cannot_read_or_write()
    {
        await using var context = NewContext();
        var (chat, alice, _, conversation) = await SeedAsync(context);
        var outsider = await chat.RegisterAsync("mallory", "Mallory", "password123", CancellationToken.None);

        await Assert.ThrowsAsync<NotAMemberException>(() =>
            chat.GetMessagesAsync(conversation.Id, outsider.Id, 0, 50, CancellationToken.None));

        await Assert.ThrowsAsync<NotAMemberException>(() =>
            chat.AppendMessageAsync(conversation.Id, outsider.Id, "x", "let me in", CancellationToken.None));

        Assert.True(await chat.IsMemberAsync(conversation.Id, alice.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Read_marker_never_moves_backwards()
    {
        await using var context = NewContext();
        var (chat, alice, bob, conversation) = await SeedAsync(context);

        await chat.AppendMessageAsync(conversation.Id, alice.Id, "a", "1", CancellationToken.None);
        await chat.AppendMessageAsync(conversation.Id, alice.Id, "b", "2", CancellationToken.None);

        Assert.Equal(2L, await chat.MarkReadAsync(conversation.Id, bob.Id, 2, CancellationToken.None));
        Assert.Equal(2L, await chat.MarkReadAsync(conversation.Id, bob.Id, 1, CancellationToken.None));
    }

    [Fact]
    public async Task Conversation_list_reports_last_seq_and_unread_baseline()
    {
        await using var context = NewContext();
        var (chat, alice, bob, conversation) = await SeedAsync(context);
        await chat.AppendMessageAsync(conversation.Id, alice.Id, "a", "1", CancellationToken.None);
        await chat.AppendMessageAsync(conversation.Id, alice.Id, "b", "2", CancellationToken.None);
        await chat.MarkReadAsync(conversation.Id, bob.Id, 1, CancellationToken.None);

        var forBob = await chat.ListConversationsAsync(bob.Id, CancellationToken.None);

        var single = Assert.Single(forBob);
        Assert.Equal(2L, single.LastSeq);
        Assert.Equal(1L, single.LastReadSeq);
        Assert.Equal("direct", single.Kind);
    }

    [Fact]
    public async Task Registration_validates_handle_password_and_uniqueness()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);

        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.RegisterAsync("No Spaces", "X", "password123", CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.RegisterAsync("short", "X", "1234567", CancellationToken.None));

        await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        await Assert.ThrowsAsync<HandleTakenException>(() =>
            chat.RegisterAsync("ALICE", "Impostor", "password123", CancellationToken.None));
    }

    [Fact]
    public async Task Passwords_are_salted_and_verifiable()
    {
        var first = PasswordHasher.Hash("password123");
        var second = PasswordHasher.Hash("password123");

        Assert.NotEqual(first, second);
        Assert.True(PasswordHasher.Verify("password123", first));
        Assert.False(PasswordHasher.Verify("password124", first));
        Assert.False(PasswordHasher.Verify("password123", "not-a-hash"));

        await using var context = NewContext();
        var chat = new ChatService(context);
        await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);

        Assert.NotNull(await chat.AuthenticateAsync("alice", "password123", CancellationToken.None));
        Assert.Null(await chat.AuthenticateAsync("alice", "wrong-password", CancellationToken.None));
    }

    [Fact]
    public async Task Friend_request_flow_accepted_creates_one_direct_conversation()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);

        var request = await chat.SendFriendRequestAsync(alice.Id, "bob", CancellationToken.None);
        Assert.Equal(FriendRequestState.Pending, request.State);

        var again = await chat.SendFriendRequestAsync(alice.Id, "@BOB", CancellationToken.None);
        Assert.Equal(request.Id, again.Id);

        var incoming = await chat.ListIncomingAsync(bob.Id, CancellationToken.None);
        Assert.Single(incoming);

        var accepted = await chat.RespondAsync(request.Id, bob.Id, accept: true, CancellationToken.None);
        Assert.Equal(FriendRequestState.Accepted, accepted.State);

        Assert.Single(await chat.ListConversationsAsync(alice.Id, CancellationToken.None));
        Assert.Single(await chat.ListConversationsAsync(bob.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Only_the_recipient_can_resolve_a_friend_request()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var request = await chat.SendFriendRequestAsync(alice.Id, "bob", CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.RespondAsync(request.Id, alice.Id, accept: true, CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.SendFriendRequestAsync(alice.Id, "alice", CancellationToken.None));
    }

    [Fact]
    public void Rate_limiter_allows_twenty_messages_per_window()
    {
        var limiter = new MessageRateLimiter();
        var user = Guid.NewGuid();

        for (var index = 0; index < 20; index += 1)
        {
            Assert.True(limiter.TryAcquire(user));
        }

        Assert.False(limiter.TryAcquire(user));
        Assert.True(limiter.TryAcquire(Guid.NewGuid()), "limits are per user");
    }

    [Fact]
    public void Presence_counts_connections_per_user()
    {
        var presence = new InMemoryPresenceStore();
        var user = Guid.NewGuid();

        Assert.True(presence.Connect(user, "connection-a"));
        Assert.False(presence.Connect(user, "connection-b"), "second connection is not a new online event");
        Assert.True(presence.IsOnline(user));

        Assert.False(presence.Disconnect(user, "connection-a"));
        Assert.True(presence.Disconnect(user, "connection-b"));
        Assert.False(presence.IsOnline(user));
    }

    [Fact]
    public async Task Incoming_requests_include_the_senders_handle()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        await chat.SendFriendRequestAsync(alice.Id, "bob", CancellationToken.None);

        var view = await chat.ListIncomingViewAsync(bob.Id, CancellationToken.None);

        var single = Assert.Single(view);
        Assert.Equal("alice", single.FromHandle);
        Assert.Equal("Alice", single.FromDisplayName);
    }

    [Fact]
    public async Task Conversations_expose_how_far_the_peer_has_read()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);

        var conversation = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);
        var first = await chat.AppendMessageAsync(conversation.Id, alice.Id, Guid.NewGuid().ToString(), "hi", CancellationToken.None);
        var second = await chat.AppendMessageAsync(conversation.Id, alice.Id, Guid.NewGuid().ToString(), "again", CancellationToken.None);

        var beforeRead = (await chat.ListConversationsAsync(alice.Id, CancellationToken.None)).Single();
        Assert.Equal(0, beforeRead.PeerReadSeq);
        Assert.Equal(second.Seq, beforeRead.LastSeq);
        Assert.Equal(0, beforeRead.LastReadSeq);

        await chat.MarkReadAsync(conversation.Id, bob.Id, first.Seq, CancellationToken.None);

        var afterRead = (await chat.ListConversationsAsync(alice.Id, CancellationToken.None)).Single();
        Assert.Equal(first.Seq, afterRead.PeerReadSeq);

        // Reading is monotonic: a lower seq must not move the marker back.
        await chat.MarkReadAsync(conversation.Id, bob.Id, 0, CancellationToken.None);
        Assert.Equal(
            first.Seq,
            (await chat.ListConversationsAsync(alice.Id, CancellationToken.None)).Single().PeerReadSeq);
    }

    [Fact]
    public void Conversation_dto_keeps_the_peer_fields()
    {
        // Regression: mapping the list through ConversationDto once dropped
        // PeerHandle/PeerDisplayName, and the UI silently lost the chat titles.
        var summary = new Chat.Domain.ConversationSummary(
            Guid.NewGuid(), "direct", null, 5, 2, "bob", "Bob", 4);

        var dto = Chat.Api.Contracts.ConversationDto.From(summary);

        Assert.Equal("bob", dto.PeerHandle);
        Assert.Equal("Bob", dto.PeerDisplayName);
        Assert.Equal(4, dto.PeerReadSeq);
        Assert.Equal(5, dto.LastSeq);
        Assert.Equal(2, dto.LastReadSeq);
    }

    [Fact]
    public async Task Search_only_sees_conversations_the_user_belongs_to()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var carol = await chat.RegisterAsync("carol", "Carol", "password123", CancellationToken.None);

        var ab = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);
        var bc = await chat.CreateDirectAsync(bob.Id, carol.Id, CancellationToken.None);

        await chat.AppendMessageAsync(ab.Id, bob.Id, Guid.NewGuid().ToString(), "deployment checklist", CancellationToken.None);
        await chat.AppendMessageAsync(bc.Id, bob.Id, Guid.NewGuid().ToString(), "deployment secrets", CancellationToken.None);

        var aliceHits = await chat.SearchMessagesAsync(alice.Id, "DEPLOY", 20, CancellationToken.None);
        Assert.Single(aliceHits);
        Assert.Equal(ab.Id, aliceHits[0].ConversationId);
        Assert.Equal("direct", aliceHits[0].ConversationKind);
        Assert.Equal("Bob", aliceHits[0].ConversationLabel);

        var bobHits = await chat.SearchMessagesAsync(bob.Id, "deploy", 20, CancellationToken.None);
        Assert.Equal(2, bobHits.Count);

        Assert.Empty(await chat.SearchMessagesAsync(alice.Id, "x", 20, CancellationToken.None));
        await Assert.ThrowsAsync<Chat.Domain.NotAMemberException>(
            () => chat.AppendMessageAsync(ab.Id, carol.Id, Guid.NewGuid().ToString(), "intruder", CancellationToken.None));
    }

    [Fact]
    public async Task Deleting_a_message_hides_it_and_is_author_only()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);

        var conversation = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);
        var message = await chat.AppendMessageAsync(
            conversation.Id, alice.Id, Guid.NewGuid().ToString(), "oops", CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(
            () => chat.DeleteMessageAsync(message.Id, bob.Id, CancellationToken.None));

        await chat.DeleteMessageAsync(message.Id, alice.Id, CancellationToken.None);

        Assert.Empty(await chat.GetMessagesAsync(conversation.Id, bob.Id, 0, 50, CancellationToken.None));
        Assert.Empty(await chat.SearchMessagesAsync(bob.Id, "oops", 20, CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(
            () => chat.DeleteMessageAsync(message.Id, alice.Id, CancellationToken.None));
    }

    [Fact]
    public async Task A_single_cjk_character_is_searchable_but_one_latin_letter_is_not()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var conversation = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);
        await chat.AppendMessageAsync(conversation.Id, bob.Id, Guid.NewGuid().ToString(), "嗨 alice", CancellationToken.None);

        Assert.Single(await chat.SearchMessagesAsync(alice.Id, "嗨", 20, CancellationToken.None));
        Assert.Empty(await chat.SearchMessagesAsync(alice.Id, "a", 20, CancellationToken.None));
        Assert.Empty(await chat.SearchMessagesAsync(alice.Id, "  ", 20, CancellationToken.None));
    }

    [Fact]
    public async Task Editing_a_message_is_author_only_and_stamps_the_time()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);

        var conversation = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);
        var message = await chat.AppendMessageAsync(
            conversation.Id, alice.Id, Guid.NewGuid().ToString(), "typo", CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(
            () => chat.EditMessageAsync(message.Id, bob.Id, "hijack", CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(
            () => chat.EditMessageAsync(message.Id, alice.Id, "   ", CancellationToken.None));

        var edited = await chat.EditMessageAsync(message.Id, alice.Id, "  fixed  ", CancellationToken.None);
        Assert.Equal("fixed", edited.Body);
        Assert.NotNull(edited.EditedAt);

        var stored = (await chat.GetMessagesAsync(conversation.Id, bob.Id, 0, 50, CancellationToken.None)).Single();
        Assert.Equal("fixed", stored.Body);

        await chat.DeleteMessageAsync(message.Id, alice.Id, CancellationToken.None);
        await Assert.ThrowsAsync<ValidationException>(
            () => chat.EditMessageAsync(message.Id, alice.Id, "too late", CancellationToken.None));
    }
}
