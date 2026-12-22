using System.Text.Json;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Nova.Host.Stage;

if (args is ["--list-network"]) return TeacherConsole.ListNetwork();
if (args.Length > 0 && args[0] == "--pilot-seat") return await PilotSeat.RunAsync(args);

var teacher = args.Length > 0 && args[0] == "--teacher";
var discover = teacher && args.Length >= 3 && args[^1] == "--discover";
var count = args.Length - (discover ? 1 : 0);
if ((!teacher && count != 1) || (teacher && count is < 2 or > 3))
{
    Console.Error.WriteLine("Usage: Nova.Host <path.lesson.host.json> | --teacher <path.lesson.host.json> [private IPv4] [--discover] | --list-network");
    return 64;
}
var adminToken = teacher ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) :
    Environment.GetEnvironmentVariable("NOVA_ADMIN_TOKEN");
if (adminToken == null || adminToken.Length != 64 || !adminToken.All(Uri.IsHexDigit))
{
    Console.Error.WriteLine("NOVA_ADMIN_TOKEN must contain 64 randomly generated hex characters.");
    return 64;
}
var bind = teacher ? (count == 3 ? args[2] : "127.0.0.1") :
    Environment.GetEnvironmentVariable("NOVA_PLAYER_BIND") ?? "127.0.0.1";
if (!IPAddress.TryParse(bind, out var address) || address.Equals(IPAddress.Any) ||
    address.Equals(IPAddress.IPv6Any) || (teacher && !TeacherConsole.IsLocal(address, bind)))
{
    Console.Error.WriteLine("请选择明确的局域网 IPv4 地址。用 Start-Nova.cmd --list-network 查看可选网卡；省略地址只在本机试跑。");
    return 64;
}
var playerPort = Port("NOVA_PLAYER_PORT", 48110);
var adminPort = Port("NOVA_ADMIN_PORT", 48111);
if (playerPort == adminPort) throw new ArgumentException("Player and admin listeners must use distinct ports.");
ClassroomSettings rules;
try
{
    var path = Environment.GetEnvironmentVariable("NOVA_RULES_FILE") ??
        Path.Combine(AppContext.BaseDirectory, "config", ClassroomSettings.Table + ".json");
    rules = ClassroomSettings.Load(path);
}
catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException or
    InvalidOperationException or KeyNotFoundException or FormatException or Luban.SerializationException)
{
    Console.Error.WriteLine("无法加载课堂规则表。请恢复导表生成的 config/classroom_tbhostrules.json。");
    return 65;
}
IClassroomStage stage;
try { stage = ClassroomStage.Create(Environment.GetEnvironmentVariable("NOVA_STAGE_MODE")); }
catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 64; }
LocalRoom local;
try { local = new LocalRoom(Lesson.Load(teacher ? args[1] : args[0]), rules, stage); }
catch (Exception e) when (teacher && (e is IOException or UnauthorizedAccessException or
    System.Text.Json.JsonException or ArgumentException or InvalidDataException))
{
    Console.Error.WriteLine("无法打开课包。确认文件可读，并用教师课包导入工具重新生成 .lesson.host.json。");
    return 65;
}

var builder = WebApplication.CreateBuilder(Array.Empty<string>());
builder.WebHost.ConfigureKestrel(o =>
{
    o.AddServerHeader = false;
    o.Limits.MaxRequestBodySize = 16 * 1024;
    o.Listen(address, playerPort);
    o.Listen(IPAddress.Loopback, adminPort);
});
if (teacher) builder.Logging.ClearProviders();
await using var app = builder.Build();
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
var streams = new RoomStreams(local, app.Lifetime.ApplicationStopping);
app.MapGet("/v1/events", async (HttpContext ctx) => await streams.Run(ctx, AdminHeader(ctx)));

app.MapGet("/health", () => new { protocolVersion = 1, status = "ok" });
app.MapGet("/admin/room", () => new { local.RoomId, joinCode = local.Code });
app.MapPost("/admin/open", (OpenRequest input) => local.OpenFirst(input.Seconds));
app.MapPost("/admin/reveal", () => local.Reveal());
app.MapPost("/admin/next", (NextRequest input) => local.AdvanceLesson(input));
app.MapPost("/v1/join", (JoinRequest input) => local.Join(input.Code));
app.MapDelete("/v1/seat", (HttpContext ctx) => local.LeaveLobby(AdminHeader(ctx)));
app.MapPut("/v1/ready", (HttpContext ctx, ReadyRequest input) => local.SetReady(AdminHeader(ctx), input.Ready));
app.MapGet("/v1/snapshot", (HttpContext ctx) => local.Snapshot(AdminHeader(ctx)));
app.MapGet("/v1/images/{id}", (HttpContext ctx, string id) =>
{
    var bytes = local.ReadQuestionImage(AdminHeader(ctx), id);
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.Bytes(bytes, "image/png");
});
app.MapPost("/v1/submit", (HttpContext ctx, Submission input) => local.Submit(AdminHeader(ctx), input));
if (!teacher)
{
    await app.RunAsync();
    return 0;
}
try { await app.StartAsync(); }
catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException)
{
    Console.Error.WriteLine("主机无法监听。确认 IP 属于这台电脑，且玩家端口与管理端口未被占用。");
    return 69;
}
using var stopDiscovery = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
var announcement = discover ? DiscoveryAnnouncer.RunAsync(local, address, playerPort, stopDiscovery.Token) : Task.CompletedTask;
try
{
    await TeacherConsole.RunAsync(local, address, playerPort, app.Lifetime.ApplicationStopping);
}
finally
{
    await stopDiscovery.CancelAsync();
    await announcement;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
    await app.StopAsync(timeout.Token);
}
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
