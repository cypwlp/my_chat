using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Chat.Infrastructure;

/// <summary>
/// Design-time factory for `dotnet ef`. Migrations are generated for Postgres
/// (the production target); the SQLite dev path keeps using EnsureCreated.
/// </summary>
public sealed class ChatDbContextFactory : IDesignTimeDbContextFactory<ChatDbContext>
{
    public ChatDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("CHAT_DESIGN_CONNECTION")
            ?? "Host=localhost;Port=5432;Database=chat;Username=chat;Password=chat";

        var options = new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new ChatDbContext(options);
    }
}
