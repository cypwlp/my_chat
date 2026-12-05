using System.Text;
using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Chat.Tests;

public sealed class GroupAndAttachmentTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"chat-group-{Guid.NewGuid():N}.db");

    private readonly string _storagePath =
        Path.Combine(Path.GetTempPath(), $"chat-files-{Guid.NewGuid():N}");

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
            }
        }

        try
        {
            Directory.Delete(_storagePath, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private AttachmentService Attachments(ChatDbContext context) =>
        new(context, new AttachmentOptions { Path = _storagePath });

    [Fact]
    public async Task Group_membership_is_managed_by_the_owner_only()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var carol = await chat.RegisterAsync("carol", "Carol", "password123", CancellationToken.None);

        var group = await chat.CreateGroupAsync(alice.Id, "Team", [bob.Id], CancellationToken.None);
        Assert.Equal(ConversationKind.Group, group.Kind);

        var members = await chat.ListMembersAsync(group.Id, alice.Id, CancellationToken.None);
        Assert.Equal(2, members.Count);
        Assert.Equal("owner", members[0].Role);

        await chat.AddMemberAsync(group.Id, alice.Id, carol.Id, CancellationToken.None);
        Assert.Equal(3, (await chat.ListMembersAsync(group.Id, alice.Id, CancellationToken.None)).Count);

        // A plain member cannot change the roster.
        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.AddMemberAsync(group.Id, bob.Id, Guid.NewGuid(), CancellationToken.None));

        // The owner cannot be removed.
        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.RemoveMemberAsync(group.Id, alice.Id, alice.Id, CancellationToken.None));

        await chat.RemoveMemberAsync(group.Id, alice.Id, carol.Id, CancellationToken.None);
        await Assert.ThrowsAsync<NotAMemberException>(() =>
            chat.GetMessagesAsync(group.Id, carol.Id, 0, 50, CancellationToken.None));
    }

    [Fact]
    public async Task Group_requires_a_title_and_existing_members()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.CreateGroupAsync(alice.Id, "   ", [], CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.CreateGroupAsync(alice.Id, "Team", [Guid.NewGuid()], CancellationToken.None));
    }

    [Fact]
    public async Task Attachment_mime_comes_from_the_bytes_not_the_name()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var attachments = Attachments(context);

        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02 };
        var image = await attachments.SaveAsync(alice.Id, "photo.png", new MemoryStream(png), CancellationToken.None);
        Assert.Equal("image/png", image.Mime);
        Assert.True(File.Exists(Path.Combine(_storagePath, image.StorageKey)));

        // A text file renamed to .png must not be trusted as an image.
        var text = Encoding.UTF8.GetBytes("just some text");
        var disguised = await attachments.SaveAsync(alice.Id, "evil.png", new MemoryStream(text), CancellationToken.None);
        Assert.Equal("text/plain", disguised.Mime);

        // NUL bytes and no known signature: rejected.
        await Assert.ThrowsAsync<ValidationException>(() =>
            attachments.SaveAsync(alice.Id, "blob.bin", new MemoryStream([0x00, 0x01, 0x02]), CancellationToken.None));
    }

    [Fact]
    public async Task Attachment_messages_require_ownership_of_the_file()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var conversation = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);
        var attachments = Attachments(context);

        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x07 };
        var file = await attachments.SaveAsync(alice.Id, "cat.png", new MemoryStream(png), CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.AppendAttachmentMessageAsync(conversation.Id, bob.Id, "b1", file.Id, null, CancellationToken.None));

        var message = await chat.AppendAttachmentMessageAsync(
            conversation.Id,
            alice.Id,
            "a1",
            file.Id,
            null,
            CancellationToken.None);

        Assert.Equal(MessageKind.Image, message.Kind);
        Assert.Equal(file.Id, message.AttachmentId);
        Assert.Equal("cat.png", message.Body);
        Assert.Equal(1, message.Seq);
    }

    [Fact]
    public async Task Empty_files_are_rejected()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var attachments = Attachments(context);

        await Assert.ThrowsAsync<ValidationException>(() =>
            attachments.SaveAsync(alice.Id, "empty.txt", new MemoryStream(), CancellationToken.None));
    }
}

public sealed class AttachmentQuotaTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"chat-quota-{Guid.NewGuid():N}.db");

    private readonly string _storagePath =
        Path.Combine(Path.GetTempPath(), $"chat-quota-files-{Guid.NewGuid():N}");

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
            }
        }

        try
        {
            Directory.Delete(_storagePath, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static readonly byte[] Png =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2];

    [Fact]
    public async Task Uploads_are_capped_by_the_per_user_quota()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);

        var attachments = new AttachmentService(context, new AttachmentOptions
        {
            Path = _storagePath,
            PerUserQuotaBytes = 20,
        });

        await attachments.SaveAsync(alice.Id, "a.png", new MemoryStream(Png), CancellationToken.None);
        await attachments.SaveAsync(alice.Id, "b.png", new MemoryStream(Png), CancellationToken.None);

        var error = await Assert.ThrowsAsync<ValidationException>(() =>
            attachments.SaveAsync(alice.Id, "c.png", new MemoryStream(Png), CancellationToken.None));
        Assert.Contains("quota", error.Message);
    }

    [Fact]
    public async Task Cleanup_removes_only_unreferenced_uploads()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var conversation = await chat.CreateDirectAsync(alice.Id, bob.Id, CancellationToken.None);

        var attachments = new AttachmentService(context, new AttachmentOptions { Path = _storagePath });
        var orphan = await attachments.SaveAsync(alice.Id, "orphan.png", new MemoryStream(Png), CancellationToken.None);
        var used = await attachments.SaveAsync(alice.Id, "used.png", new MemoryStream(Png), CancellationToken.None);
        await chat.AppendAttachmentMessageAsync(
            conversation.Id, alice.Id, "m1", used.Id, null, CancellationToken.None);

        // Age both past the TTL.
        foreach (var attachment in await context.Attachments.ToListAsync())
        {
            attachment.CreatedAt = DateTimeOffset.UtcNow.AddDays(-30);
        }
        await context.SaveChangesAsync(CancellationToken.None);

        var result = await AttachmentCleanup.RunOnceAsync(
            context,
            new AttachmentOptions { Path = _storagePath, OrphanTtlDays = 7 },
            CancellationToken.None);

        Assert.Equal(1, result.Deleted);
        Assert.False(File.Exists(Path.Combine(_storagePath, orphan.StorageKey)));
        Assert.True(File.Exists(Path.Combine(_storagePath, used.StorageKey)));
        Assert.Equal(1, await context.Attachments.CountAsync());
    }

    [Fact]
    public async Task Owner_promotes_members_to_admin_and_admins_cannot_reassign_roles()
    {
        await using var context = NewContext();
        var chat = new ChatService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var carol = await chat.RegisterAsync("carol", "Carol", "password123", CancellationToken.None);
        var dave = await chat.RegisterAsync("dave", "Dave", "password123", CancellationToken.None);

        var group = await chat.CreateGroupAsync(alice.Id, "Team", [bob.Id, carol.Id], CancellationToken.None);

        await chat.SetMemberRoleAsync(group.Id, alice.Id, bob.Id, "admin", CancellationToken.None);

        var members = await chat.ListMembersAsync(group.Id, alice.Id, CancellationToken.None);
        Assert.Equal("admin", members.First(member => member.UserId == bob.Id).Role);
        _ = dave;

        // An admin can manage the roster ...
        await chat.AddMemberAsync(group.Id, bob.Id, dave.Id, CancellationToken.None);

        // ... but cannot hand out admin rights.
        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.SetMemberRoleAsync(group.Id, bob.Id, carol.Id, "admin", CancellationToken.None));

        // The owner role is immutable and only admin/member are accepted.
        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.SetMemberRoleAsync(group.Id, alice.Id, alice.Id, "member", CancellationToken.None));
        await Assert.ThrowsAsync<ValidationException>(() =>
            chat.SetMemberRoleAsync(group.Id, alice.Id, bob.Id, "owner", CancellationToken.None));

        await chat.SetMemberRoleAsync(group.Id, alice.Id, bob.Id, "member", CancellationToken.None);
        members = await chat.ListMembersAsync(group.Id, alice.Id, CancellationToken.None);
        Assert.Equal("member", members.First(member => member.UserId == bob.Id).Role);
    }
}
