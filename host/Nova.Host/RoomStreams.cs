using System.Net.WebSockets;
using System.Text.Json;

internal sealed class RoomStreams(LocalRoom room, CancellationToken shuttingDown)
{
    private const string Protocol = "nova.v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // Two transports per possible seat allow a reconnect while an old socket is timing out.
    private readonly SemaphoreSlim slots = new(24, 24);

    internal async Task Run(HttpContext context, string credential)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            return;
        }
        if (context.Request.Headers.ContainsKey("Origin"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        if (!context.WebSockets.WebSocketRequestedProtocols.Contains(Protocol, StringComparer.Ordinal))
            throw RoomError.BadRequest("unsupported-protocol-use-nova.v1");
        var observation = room.Observe(credential, after: -1);
        if (!slots.Wait(0))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync(Protocol);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, shuttingDown);
            var reader = ReadClose(socket, stop);
            try
            {
                await WriteSnapshots(socket, credential, observation, stop.Token);
            }
            catch (RoomError error) when (error.Status == 401)
            {
                // A deliberate lobby withdrawal invalidates the bearer; do not write HTTP to an upgraded socket.
                socket.Abort();
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException)
            {
                // Cancellation and transport loss are normal; the seat stays in the room.
            }
            finally
            {
                await stop.CancelAsync();
                await reader;
                if (socket.State == WebSocketState.CloseReceived)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token); }
                    catch (Exception error) when (error is OperationCanceledException or WebSocketException) { }
                }
            }
        }
        finally { slots.Release(); }
    }

    private async Task WriteSnapshots(WebSocket socket, string credential, RoomObservation observation, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            if (observation.Snapshot != null)
            {
                using var send = CancellationTokenSource.CreateLinkedTokenSource(stop);
                send.CancelAfter(TimeSpan.FromSeconds(5));
                var payload = JsonSerializer.SerializeToUtf8Bytes(observation.Snapshot, Json);
                await socket.SendAsync(payload.AsMemory(), WebSocketMessageType.Text, true, send.Token);
                observation = room.Observe(credential, observation.Revision);
                continue;
            }

            if (observation.RemainingMs > 0)
            {
                // This is an authoritative monotonic deadline; no client poll advances the round.
                try { await observation.Changed.WaitAsync(TimeSpan.FromMilliseconds(observation.RemainingMs), stop); }
                catch (TimeoutException) { }
            }
            else
                await observation.Changed.WaitAsync(stop);

            observation = room.Observe(credential, observation.Revision);
        }
    }

    private static async Task ReadClose(WebSocket socket, CancellationTokenSource stop)
    {
        try
        {
            // This endpoint only streams snapshots; commands still go through authenticated HTTP.
            var message = await socket.ReceiveAsync(new byte[1].AsMemory(), stop.Token);
            if (message.MessageType != WebSocketMessageType.Close)
                socket.Abort();
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException) { }
        finally { await stop.CancelAsync(); }
    }
}
