using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using System.Text.RegularExpressions;
using Chat.Api.Contracts;
using Chat.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Chat.Tests;

/// <summary>
/// Boots the real pipeline (cookie auth + hub + EF Core) in-process and drives
/// two SignalR clients, so ordering, fan-out and catch-up are exercised for real.
/// </summary>
public sealed class ChatHubTests : IAsyncLifetime
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"chat-hub-{Guid.NewGuid():N}.db");

    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _http = null!;

    public Task InitializeAsync()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<ChatDbContext>>();
                services.RemoveAll<ChatDbContext>();
                services.AddDbContext<ChatDbContext>(options =>
                    options.UseSqlite($"Data Source={_databasePath}"));
                services.Configure<Microsoft.AspNetCore.SignalR.HubOptions>(options =>
                    options.EnableDetailedErrors = true);
            });
        });
        // Cookies are passed explicitly per request; the shared container would
        // otherwise append the last registered user's cookie to every call.
        _http = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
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

    private async Task<(UserDto User, string Cookie)> RegisterAsync(string handle)
    {
        var response = await _http.PostAsJsonAsync("/api/auth/register", new
        {
            handle,
            displayName = handle.ToUpperInvariant(),
            password = "password123",
        });
        response.EnsureSuccessStatusCode();
        var user = await response.Content.ReadFromJsonAsync<UserDto>();
        var cookie = ExtractSessionCookie(response);
        return (user!, cookie);
    }

    private static string ExtractSessionCookie(HttpResponseMessage response)
    {
        var header = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("; ", values)
            : throw new InvalidOperationException("registration did not set a cookie");

        var match = Regex.Match(header, @"chat\.session=[^;]+");
        return match.Success ? match.Value : throw new InvalidOperationException(header);
    }

    private HubConnection Connect(string cookie) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(_http.BaseAddress!, "/hubs/chat"), options =>
            {
                // TestServer has no real socket, so stay on long polling. The
                // cookie is injected by the handler because a custom
                // HttpMessageHandlerFactory bypasses HttpConnectionOptions.Cookies.
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => new CookieHandler(_factory.Server.CreateHandler(), cookie);
            })
            .Build();

    private sealed class CookieHandler(HttpMessageHandler inner, string cookie) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task Message_is_persisted_and_pushed_to_the_other_member()
    {
        var (alice, aliceCookie) = await RegisterAsync("alice");
        var (bob, bobCookie) = await RegisterAsync("bob");

        var conversation = await CreateDirectAsync(aliceCookie, bob.Id);

        await using var aliceHub = Connect(aliceCookie);
        await using var bobHub = Connect(bobCookie);

        var received = new TaskCompletionSource<MessageDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        bobHub.On<MessageDto>("message", message => received.TrySetResult(message));

        await aliceHub.StartAsync();
        await bobHub.StartAsync();

        var sent = await aliceHub.InvokeAsync<MessageDto>(
            "SendMessage", conversation.Id, "client-1", "hello bob");

        var pushed = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(sent.Id, pushed.Id);
        Assert.Equal("hello bob", pushed.Body);
        Assert.Equal(1, pushed.Seq);
        Assert.Equal(alice.Id, pushed.SenderId);
    }

    [Fact]
    public async Task Reconnecting_client_can_catch_up_from_its_last_seq()
    {
        var (alice, aliceCookie) = await RegisterAsync("alice");
        var (bob, bobCookie) = await RegisterAsync("bob");
        var conversation = await CreateDirectAsync(aliceCookie, bob.Id);

        await using var aliceHub = Connect(aliceCookie);
        await aliceHub.StartAsync();

        await aliceHub.InvokeAsync<MessageDto>("SendMessage", conversation.Id, "c1", "one");
        await aliceHub.InvokeAsync<MessageDto>("SendMessage", conversation.Id, "c2", "two");
        await aliceHub.InvokeAsync<MessageDto>("SendMessage", conversation.Id, "c3", "three");

        // Bob was offline for all three; he comes back knowing seq 0.
        var afterOffline = await GetMessagesAsync(bobCookie, conversation.Id, sinceSeq: 0);
        Assert.Equal(new long[] { 1, 2, 3 }, afterOffline.Select(message => message.Seq).ToArray());

        // Then he reads up to 2 and pulls incrementally.
        var afterTwo = await GetMessagesAsync(bobCookie, conversation.Id, sinceSeq: 2);
        Assert.Equal(new long[] { 3 }, afterTwo.Select(message => message.Seq).ToArray());

        Assert.NotEmpty(bobCookie);
        Assert.NotEmpty(alice.Id.ToString());
    }

    [Fact]
    public async Task Retrying_the_same_client_message_id_does_not_duplicate()
    {
        var (alice, aliceCookie) = await RegisterAsync("alice");
        var (bob, bobCookie) = await RegisterAsync("bob");
        var conversation = await CreateDirectAsync(aliceCookie, bob.Id);

        await using var aliceHub = Connect(aliceCookie);
        await aliceHub.StartAsync();

        var first = await aliceHub.InvokeAsync<MessageDto>("SendMessage", conversation.Id, "same", "once");
        var second = await aliceHub.InvokeAsync<MessageDto>("SendMessage", conversation.Id, "same", "once");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal(first.Seq, second.Seq);

        var messages = await GetMessagesAsync(bobCookie, conversation.Id, sinceSeq: 0);
        Assert.Single(messages);
    }

    [Fact]
    public async Task Outsiders_cannot_read_conversations()
    {
        var (_, aliceCookie) = await RegisterAsync("alice");
        var (bob, _) = await RegisterAsync("bob");
        var (_, carolCookie) = await RegisterAsync("carol");
        var conversation = await CreateDirectAsync(aliceCookie, bob.Id);

        var response = await AuthorizedGet(carolCookie, $"/api/conversations/{conversation.Id}/messages");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<ConversationDto> CreateDirectAsync(string cookie, Guid otherUserId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/conversations/direct")
        {
            Content = JsonContent.Create(new { otherUserId }),
        };
        request.Headers.Add("Cookie", cookie);

        var response = await _http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<ConversationDto>(body, JsonSerializerOptions.Web)!;
    }

    private async Task<IReadOnlyList<MessageDto>> GetMessagesAsync(string cookie, Guid conversationId, long sinceSeq)
    {
        var response = await AuthorizedGet(
            cookie,
            $"/api/conversations/{conversationId}/messages?sinceSeq={sinceSeq}&limit=200");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<List<MessageDto>>())!;
    }

    private Task<HttpResponseMessage> AuthorizedGet(string cookie, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", cookie);
        return _http.SendAsync(request);
    }
}
