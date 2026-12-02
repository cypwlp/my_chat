using Chat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Chat.Infrastructure;

public sealed class ChatDbContext(DbContextOptions<ChatDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<FriendRequest> FriendRequests => Set<FriendRequest>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<PostLike> PostLikes => Set<PostLike>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        // SQLite has no DateTimeOffset ordering, so times are stored as ticks
        // (INTEGER) to keep ORDER BY working. Postgres stores timestamptz
        // natively, so the conversion is skipped there.
        if (Database.IsSqlite())
        {
            configuration.Properties<DateTimeOffset>()
                .HaveConversion<DateTimeOffsetToBinaryConverter>();
            configuration.Properties<DateTimeOffset?>()
                .HaveConversion<DateTimeOffsetToBinaryConverter>();
        }
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(user => user.Id);
            entity.Property(user => user.Handle).HasMaxLength(64).IsRequired();
            entity.Property(user => user.DisplayName).HasMaxLength(128).IsRequired();
            entity.Property(user => user.AvatarUrl).HasMaxLength(512);
            entity.Property(user => user.PasswordHash).HasMaxLength(256);
            entity.Property(user => user.Bio).HasMaxLength(280);
            entity.HasIndex(user => user.Handle).IsUnique();
        });

        model.Entity<Conversation>(entity =>
        {
            entity.ToTable("conversations");
            entity.HasKey(conversation => conversation.Id);
            entity.Property(conversation => conversation.Title).HasMaxLength(128);
            entity.HasMany(conversation => conversation.Members)
                .WithOne(member => member.Conversation!)
                .HasForeignKey(member => member.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<ConversationMember>(entity =>
        {
            entity.ToTable("conversation_members");
            entity.HasKey(member => new { member.ConversationId, member.UserId });
            entity.HasOne(member => member.User)
                .WithMany()
                .HasForeignKey(member => member.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(member => member.UserId);
        });

        model.Entity<Message>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Body).HasMaxLength(8000);
            entity.Property(message => message.ClientMsgId).HasMaxLength(64);

            // The ordering guarantee clients rely on: one sequence per conversation.
            entity.HasIndex(message => new { message.ConversationId, message.Seq }).IsUnique();

            // Retries of the same send must collapse into one row. SQLite (and
            // Postgres) treat NULLs as distinct, so legacy rows are unaffected.
            entity.HasIndex(message => new { message.ConversationId, message.SenderId, message.ClientMsgId })
                .IsUnique();

            entity.HasOne<Conversation>()
                .WithMany(conversation => conversation.Messages)
                .HasForeignKey(message => message.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Attachment>(entity =>
        {
            entity.ToTable("attachments");
            entity.HasKey(attachment => attachment.Id);
            entity.Property(attachment => attachment.FileName).HasMaxLength(256).IsRequired();
            entity.Property(attachment => attachment.Mime).HasMaxLength(128).IsRequired();
            entity.Property(attachment => attachment.Sha256).HasMaxLength(64).IsRequired();
            entity.Property(attachment => attachment.StorageKey).HasMaxLength(256).IsRequired();
            entity.HasIndex(attachment => attachment.OwnerId);
        });

        model.Entity<Post>(entity =>
        {
            entity.ToTable("posts");
            entity.HasKey(post => post.Id);
            entity.Property(post => post.Body).HasMaxLength(2000).IsRequired();
            entity.HasIndex(post => new { post.Visibility, post.CreatedAt });
            entity.HasIndex(post => new { post.AuthorId, post.CreatedAt });
            entity.HasOne(post => post.Author)
                .WithMany()
                .HasForeignKey(post => post.AuthorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PostLike>(entity =>
        {
            entity.ToTable("post_likes");
            entity.HasKey(like => new { like.PostId, like.UserId });
            entity.HasOne<Post>()
                .WithMany(post => post.Likes)
                .HasForeignKey(like => like.PostId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<FriendRequest>(entity =>
        {
            entity.ToTable("friend_requests");
            entity.HasKey(request => request.Id);
            entity.HasIndex(request => new { request.FromUserId, request.ToUserId }).IsUnique();
        });
    }
}
