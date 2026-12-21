using System.Net;
using System.Security.Cryptography;
using System.Text;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: Nova.Host <path.lesson.host.json>");
    return 64;
}
var adminToken = Environment.GetEnvironmentVariable("NOVA_ADMIN_TOKEN");
if (adminToken == null || adminToken.Length != 64 || !adminToken.All(Uri.IsHexDigit))
{
    Console.Error.WriteLine("NOVA_ADMIN_TOKEN must contain 64 randomly generated hex characters.");
    return 64;
}

var address = IPAddress.Parse(Environment.GetEnvironmentVariable("NOVA_PLAYER_BIND") ?? "127.0.0.1");
if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
    throw new ArgumentException("Select a specific local address; wildcard binding is disabled.");
var playerPort = Port("NOVA_PLAYER_PORT", 48110);
var adminPort = Port("NOVA_ADMIN_PORT", 48111);
if (playerPort == adminPort) throw new ArgumentException("Player and admin listeners must use distinct ports.");
var local = new LocalRoom(Lesson.Load(args[0]));

var builder = WebApplication.CreateBuilder(Array.Empty<string>());
builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;
    o.Limits.MaxRequestBodySize = 16 * 1024;
    o.Listen(address, playerPort);
    o.Listen(IPAddress.Loopback, adminPort);
});
var app = builder.Build();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    // The two listeners share an app, not routes. Admin requires local port + loopback + bearer.
    var adminRequest = ctx.Request.Path.StartsWithSegments("/admin");
    var adminListener = ctx.Connection.LocalPort == adminPort;
    if (adminRequest != adminListener)
    {
        ctx.Response.StatusCode = 404;
        return;
    }
    if (adminRequest && (!IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress ?? IPAddress.None) ||
        !FixedToken(AdminHeader(ctx), adminToken)))
    {
        ctx.Response.StatusCode = 401;
        return;
    }
    try { await next(ctx); }
    catch (RoomError err)
    {
        ctx.Response.StatusCode = err.Status;
        await ctx.Response.WriteAsJsonAsync(new { error = err.Message });
    }
});

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(15),
    KeepAliveTimeout = TimeSpan.FromSeconds(10)
});
var streams = new RoomStreams(local);
app.MapGet("/v1/events", async (HttpContext ctx) => await streams.Run(ctx, AdminHeader(ctx)));

app.MapGet("/health", () => new { protocolVersion = 1, status = "ok" });
app.MapGet("/admin/room", () => new { local.RoomId, joinCode = local.Code });
app.MapPost("/admin/open", (OpenRequest input) => local.OpenFirst(input.Seconds));
app.MapPost("/admin/reveal", () => local.Reveal());
app.MapPost("/admin/next", (NextRequest input) => local.AdvanceLesson(input));
app.MapPost("/v1/join", (JoinRequest input) => local.Join(input.Code));
app.MapPut("/v1/ready", (HttpContext ctx, ReadyRequest input) => local.SetReady(AdminHeader(ctx), input.Ready));
app.MapGet("/v1/snapshot", (HttpContext ctx) => local.Snapshot(AdminHeader(ctx)));
app.MapGet("/v1/images/{id}", (HttpContext ctx, string id) =>
{
    var bytes = local.ReadQuestionImage(AdminHeader(ctx), id);
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.Bytes(bytes, "image/png");
});
app.MapPost("/v1/submit", (HttpContext ctx, Submission input) => local.Submit(AdminHeader(ctx), input));
app.Run();
return 0;

static string AdminHeader(HttpContext ctx)
{
    var value = ctx.Request.Headers.Authorization.ToString();
    return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value[7..] : null;
}

static bool FixedToken(string actual, string expected) => actual?.Length == expected.Length &&
    CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.ASCII.GetBytes(expected));

static int Port(string key, int fallback)
{
    var raw = Environment.GetEnvironmentVariable(key);
    if (raw == null) return fallback;
    if (!int.TryParse(raw, out var port) || port is < 1024 or > 65535) throw new ArgumentException($"Invalid {key}.");
    return port;
}
