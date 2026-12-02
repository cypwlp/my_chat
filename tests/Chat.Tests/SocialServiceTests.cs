using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Chat.Tests;

public sealed class SocialServiceTests : IDisposable
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"chat-social-{Guid.NewGuid():N}.db");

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
    }

    private static async Task<(ChatService Chat, SocialService Social, User Alice, User Bob, User Carol)> SeedAsync(
        ChatDbContext context)
    {
        var chat = new ChatService(context);
        var social = new SocialService(context);
        var alice = await chat.RegisterAsync("alice", "Alice", "password123", CancellationToken.None);
        var bob = await chat.RegisterAsync("bob", "Bob", "password123", CancellationToken.None);
        var carol = await chat.RegisterAsync("carol", "Carol", "password123", CancellationToken.None);

        var request = await chat.SendFriendRequestAsync(alice.Id, "bob", CancellationToken.None);
        await chat.RespondAsync(request.Id, bob.Id, accept: true, CancellationToken.None);

        return (chat, social, alice, bob, carol);
    }

    [Fact]
    public async Task Friends_are_listed_only_after_accepting()
    {
        await using var context = NewContext();
        var (chat, social, alice, bob, carol) = await SeedAsync(context);

        var request = await chat.SendFriendRequestAsync(carol.Id, "alice", CancellationToken.None);
        Assert.Single(await social.ListFriendsAsync(alice.Id, CancellationToken.None));

        await chat.RespondAsync(request.Id, alice.Id, accept: true, CancellationToken.None);

        var friends = await social.ListFriendsAsync(alice.Id, CancellationToken.None);
        Assert.Equal(2, friends.Count);
        Assert.Contains(friends, friend => friend.UserId == bob.Id);
        Assert.Contains(friends, friend => friend.UserId == carol.Id);
    }

    [Fact]
    public async Task Square_only_contains_public_posts()
    {
        await using var context = NewContext();
        var (_, social, alice, bob, _) = await SeedAsync(context);

        await social.CreatePostAsync(alice.Id, "hello world", PostVisibility.Public, null, CancellationToken.None);
        await social.CreatePostAsync(alice.Id, "friends only", PostVisibility.Friends, null, CancellationToken.None);
        await social.CreatePostAsync(bob.Id, "bob public", PostVisibility.Public, null, CancellationToken.None);

        var squareForCarol = await social.ListSquareAsync(bob.Id, null, 20, CancellationToken.None);
        Assert.Equal(2, squareForCarol.Count);
        Assert.DoesNotContain(squareForCarol, post => post.Body == "friends only");
    }

    [Fact]
    public async Task Feed_shows_my_posts_and_friends_posts_only()
    {
        await using var context = NewContext();
        var (_, social, alice, bob, carol) = await SeedAsync(context);

        await social.CreatePostAsync(bob.Id, "bob friends", PostVisibility.Friends, null, CancellationToken.None);
        await social.CreatePostAsync(carol.Id, "carol friends", PostVisibility.Friends, null, CancellationToken.None);
        await social.CreatePostAsync(alice.Id, "alice own", PostVisibility.Friends, null, CancellationToken.None);

        var feed = await social.ListFeedAsync(alice.Id, null, 20, CancellationToken.None);

        Assert.Contains(feed, post => post.Body == "bob friends");
        Assert.Contains(feed, post => post.Body == "alice own");
        Assert.DoesNotContain(feed, post => post.Body == "carol friends");
    }

    [Fact]
    public async Task Likes_toggle_and_are_counted_per_viewer()
    {
        await using var context = NewContext();
        var (_, social, alice, bob, carol) = await SeedAsync(context);

        var post = await social.CreatePostAsync(alice.Id, "like me", PostVisibility.Public, null, CancellationToken.None);

        await social.SetLikeAsync(post.Id, bob.Id, true, CancellationToken.None);
        await social.SetLikeAsync(post.Id, bob.Id, true, CancellationToken.None);

        var forBob = await social.ListSquareAsync(bob.Id, null, 20, CancellationToken.None);
        Assert.Equal(1, forBob.Single(entry => entry.Id == post.Id).LikeCount);
        Assert.True(forBob.Single(entry => entry.Id == post.Id).LikedByMe);

        var forCarol = await social.ListSquareAsync(carol.Id, null, 20, CancellationToken.None);
        Assert.False(forCarol.Single(entry => entry.Id == post.Id).LikedByMe);

        await social.SetLikeAsync(post.Id, bob.Id, false, CancellationToken.None);
        var after = await social.ListSquareAsync(bob.Id, null, 20, CancellationToken.None);
        Assert.Equal(0, after.Single(entry => entry.Id == post.Id).LikeCount);
    }

    [Fact]
    public async Task Only_the_author_can_delete_a_post()
    {
        await using var context = NewContext();
        var (_, social, alice, bob, _) = await SeedAsync(context);

        var post = await social.CreatePostAsync(alice.Id, "delete me", PostVisibility.Public, null, CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(() =>
            social.DeletePostAsync(post.Id, bob.Id, CancellationToken.None));

        await social.DeletePostAsync(post.Id, alice.Id, CancellationToken.None);
        Assert.Empty(await social.ListSquareAsync(alice.Id, null, 20, CancellationToken.None));
    }

    [Fact]
    public async Task Profile_reports_counts_and_can_be_updated()
    {
        await using var context = NewContext();
        var (_, social, alice, _, _) = await SeedAsync(context);

        await social.CreatePostAsync(alice.Id, "one", PostVisibility.Public, null, CancellationToken.None);
        await social.CreatePostAsync(alice.Id, "two", PostVisibility.Public, null, CancellationToken.None);

        var profile = await social.GetProfileAsync(alice.Id, "alice", CancellationToken.None);
        Assert.Equal(1, profile.Friends);
        Assert.Equal(2, profile.Posts);

        var updated = await social.UpdateProfileAsync(alice.Id, "Alice A.", "喜歡整理磁碟", CancellationToken.None);
        Assert.Equal("Alice A.", updated.DisplayName);
        Assert.Equal("喜歡整理磁碟", updated.Bio);

        await Assert.ThrowsAsync<ValidationException>(() =>
            social.UpdateProfileAsync(alice.Id, "   ", null, CancellationToken.None));
    }

    [Fact]
    public async Task Post_body_and_attachment_ownership_are_validated()
    {
        await using var context = NewContext();
        var (_, social, alice, bob, _) = await SeedAsync(context);

        await Assert.ThrowsAsync<ValidationException>(() =>
            social.CreatePostAsync(alice.Id, "   ", PostVisibility.Public, null, CancellationToken.None));

        var attachments = new AttachmentService(context, new AttachmentOptions { Path = Path.GetTempPath() });
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 };
        var attachment = await attachments.SaveAsync(alice.Id, "p.png", new MemoryStream(png), CancellationToken.None);

        await Assert.ThrowsAsync<ValidationException>(() =>
            social.CreatePostAsync(bob.Id, "not mine", PostVisibility.Public, attachment.Id, CancellationToken.None));

        var post = await social.CreatePostAsync(alice.Id, "", PostVisibility.Public, attachment.Id, CancellationToken.None);
        Assert.Equal(attachment.Id, post.AttachmentId);
    }
}
