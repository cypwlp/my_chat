using System.Threading.RateLimiting;
using Chat.Api;
using Chat.Api.Endpoints;
using Chat.Api.Hubs;
using Chat.Api.Notifications;
using Chat.Domain;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Chat") ?? "Data Source=chat.db";
var provider = builder.Configuration["Database:Provider"];
if (string.IsNullOrWhiteSpace(provider))
{
    provider = connectionString.StartsWith("Host=", StringComparison.OrdinalIgnoreCase)
        ? "postgres"
        : "sqlite";
}

builder.Services.AddDbContext<ChatDbContext>(options =>
{
    if (string.Equals(provider, "postgres", StringComparison.OrdinalIgnoreCase))
    {
        options.UseNpgsql(connectionString);
    }
    else
    {
        options.UseSqlite(connectionString);
    }
});

builder.Services.AddScoped<ChatService>();
builder.Services.AddScoped<SocialService>();
builder.Services.AddScoped<AttachmentService>();
builder.Services.AddSingleton(new AttachmentOptions
{
    // PhysicalFileResult requires an absolute path, and the process working
    // directory differs between `dotnet run` and the container.
    Path = Path.GetFullPath(builder.Configuration["Storage:Path"] ?? "uploads"),
    PerUserQuotaBytes = builder.Configuration.GetValue<long?>("Storage:PerUserQuotaBytes")
        ?? 500L * 1024 * 1024,
    OrphanTtlDays = builder.Configuration.GetValue<int?>("Storage:OrphanTtlDays") ?? 7,
});
builder.Services.AddHostedService<AttachmentCleanupService>();
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = AttachmentService.MaxBytes;
});
builder.Services.AddSingleton<IChatNotifier, SignalRChatNotifier>();

var redisConnection = builder.Configuration.GetConnectionString("Redis");
var signalR = builder.Services.AddSignalR();
if (string.IsNullOrWhiteSpace(redisConnection))
{
    builder.Services.AddSingleton<IPresenceStore, InMemoryPresenceStore>();
    builder.Services.AddSingleton<IRateLimiter, MessageRateLimiter>();
}
else
{
    // Backplane + shared presence/limits: several API instances behind one
    // proxy behave like one.
    signalR.AddStackExchangeRedis(redisConnection, options =>
    {
        options.Configuration.ChannelPrefix = StackExchange.Redis.RedisChannel.Literal("mychat");
    });
    builder.Services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
        StackExchange.Redis.ConnectionMultiplexer.Connect(redisConnection));
    builder.Services.AddSingleton<IPresenceStore, RedisPresenceStore>();
    builder.Services.AddSingleton<IRateLimiter, RedisRateLimiter>();
}

builder.Services.AddSingleton<IUserIdProvider, SubjectUserIdProvider>();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "chat.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(14);
        options.SlidingExpiration = true;

        // APIs must answer 401/403, not redirect to a login page.
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("auth", limiter =>
    {
        limiter.PermitLimit = 20;
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
    if (db.Database.IsNpgsql())
    {
        // Migrations are generated for Postgres (see Migrations/). Applying them
        // on startup keeps the single-container deployment self-contained.
        db.Database.Migrate();
    }
    else
    {
        // SQLite is the dev/test provider; it uses a throwaway schema.
        db.Database.EnsureCreated();
    }
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/healthz", () => Results.Ok(new
{
    status = "ok",
    provider,
    redis = !string.IsNullOrWhiteSpace(redisConnection),
}));
app.MapAuthEndpoints();
app.MapConversationEndpoints();
app.MapUserEndpoints();
app.MapFriendEndpoints();
app.MapGroupEndpoints();
app.MapSocialEndpoints();
app.MapAttachmentEndpoints();
app.MapHub<ChatHub>("/hubs/chat");

// In production the React build is copied into wwwroot by the Dockerfile, so a
// single container serves both the API and the UI.
var webRoot = Path.Combine(app.Environment.ContentRootPath, "wwwroot");
if (Directory.Exists(webRoot))
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
    app.MapFallback(async context =>
    {
        if (context.Request.Path.StartsWithSegments("/api")
            || context.Request.Path.StartsWithSegments("/hubs"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await context.Response.SendFileAsync(Path.Combine(webRoot, "index.html"));
    });
}

app.Run();

// Exposed so integration tests can boot the real pipeline with WebApplicationFactory.
public partial class Program { }
