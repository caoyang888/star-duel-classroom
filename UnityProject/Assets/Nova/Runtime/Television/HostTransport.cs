using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Nova.Television
{
    // A bounded HTTP/WS client for the trusted-LAN pilot, independent of the Unity UI thread.
    public sealed class HostTransport : IPlayerLink, IDisposable
    {
        private const string Protocol = "nova.v1";
        private const int JsonLimit = 256 * 1024;
        private const int ImageLimit = 8 * 1024 * 1024;
        private readonly HttpClient http;
        private readonly Uri events;

        public HostTransport(string ipv4, int port)
        {
            if (!IPAddress.TryParse(ipv4, out var address) || address.AddressFamily != AddressFamily.InterNetwork ||
                address.ToString() != ipv4 || !LanDiscovery.IsPrivateV4(address) || port < 1024 || port > 65535)
                throw new ArgumentException("Expected a literal private LAN IPv4 address and a player port.");
            http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
            {
                BaseAddress = new UriBuilder("http", ipv4, port).Uri
            };
            events = new UriBuilder("ws", ipv4, port, "/v1/events").Uri;
        }

        async Task<IPlayerEvents> IPlayerLink.OpenEventsAsync(TvSeat seat, CancellationToken stop) =>
            await OpenEventsAsync(seat, stop).ConfigureAwait(false);

        public async Task<TvSeat> JoinAsync(string code, CancellationToken stop)
        {
            using var body = await SendAsync(HttpMethod.Post, "v1/join", null, WireJson.Write(new WireJoinRequest { Code = code }),
                JsonLimit, "application/json", stop).ConfigureAwait(false);
            var join = WireJson.Read<WireJoin>(body);
            if (join.Version != 1) throw new SerializationException("Unsupported host protocol.");
            if (string.IsNullOrWhiteSpace(join.RoomId) || string.IsNullOrWhiteSpace(join.SeatId) ||
                join.Credential?.Length != 64 || !join.Credential.All(Uri.IsHexDigit))
                throw new SerializationException("Invalid host seat.");
            return new TvSeat(join.RoomId, join.SeatId, join.Credential);
        }

        public async Task LeaveLobbyAsync(TvSeat seat, CancellationToken stop)
        {
            using var ignored = await SendAsync(HttpMethod.Delete, "v1/seat", seat, null, JsonLimit,
                "application/json", stop).ConfigureAwait(false);
        }

        public async Task SetReadyAsync(TvSeat seat, bool ready, CancellationToken stop)
        {
            using var ignored = await SendAsync(HttpMethod.Put, "v1/ready", seat, WireJson.Write(new WireReady { Ready = ready }),
                JsonLimit, "application/json", stop).ConfigureAwait(false);
        }

        public async Task<PlayerFrame> SnapshotAsync(TvSeat seat, CancellationToken stop)
        {
            using var body = await SendAsync(HttpMethod.Get, "v1/snapshot", seat, null, JsonLimit,
                "application/json", stop).ConfigureAwait(false);
            return new PlayerFrame(WireJson.Read<WireSnapshot>(body));
        }

        public async Task<SubmitReceipt> SubmitAsync(TvSeat seat, BallotCommand ballot, CancellationToken stop)
        {
            using var body = await SendAsync(HttpMethod.Post, "v1/submit", seat, WireJson.Write(new WireSubmit
            {
                RoundId = ballot.RoundId,
                RequestId = ballot.RequestId,
                ChoiceIds = ballot.ChoiceIds.ToArray()
            }), JsonLimit, "application/json", stop).ConfigureAwait(false);
            switch (WireJson.Read<WireReceipt>(body).Receipt)
            {
                case "Accepted": return SubmitReceipt.Accepted;
                case "Duplicate": return SubmitReceipt.Duplicate;
                case "AlreadySubmitted": return SubmitReceipt.AlreadySubmitted;
                case "Closed": return SubmitReceipt.Closed;
                case "WrongRound":
                case "NotOpen":
                case "UnknownSeat":
                case "ConflictingRetry": return SubmitReceipt.Stale;
                case "InvalidSelection": return SubmitReceipt.Invalid;
                default: throw new SerializationException("Unknown host submission receipt.");
            }
        }

        public async Task<byte[]> FetchImageAsync(TvSeat seat, string imageId, CancellationToken stop)
        {
            if (imageId?.Length != 70 || !imageId.StartsWith("image-", StringComparison.Ordinal) ||
                !imageId.Skip(6).All(Uri.IsHexDigit))
                throw new ArgumentException("Malformed image ID.", nameof(imageId));
            using var body = await SendAsync(HttpMethod.Get, "v1/images/" + imageId, seat, null, ImageLimit,
                "image/png", stop).ConfigureAwait(false);
            return body.ToArray();
        }

        public async Task<PlayerEventStream> OpenEventsAsync(TvSeat seat, CancellationToken stop)
        {
            var socket = new ClientWebSocket();
            try
            {
                socket.Options.AddSubProtocol(Protocol);
                socket.Options.SetRequestHeader("Authorization", "Bearer " + seat.Credential);
                socket.Options.Proxy = new WebProxy();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(events, timeout.Token).ConfigureAwait(false);
                if (socket.SubProtocol != Protocol) throw new SerializationException("Unsupported event protocol.");
                return new PlayerEventStream(socket, JsonLimit);
            }
            catch { socket.Dispose(); throw; }
        }

        private async Task<MemoryStream> SendAsync(HttpMethod method, string path, TvSeat seat, byte[] payload,
            int limit, string mediaType, CancellationToken stop)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var request = new HttpRequestMessage(method, path);
            if (seat != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", seat.Credential);
            if (payload != null)
            {
                request.Content = new ByteArrayContent(payload);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var problem = ConnectionProblem.JoinRejected;
                if (path == "v1/join" && response.StatusCode == HttpStatusCode.Conflict)
                    problem = await ReadJoinConflictAsync(response.Content, timeout.Token).ConfigureAwait(false);
                throw new HostStatusException(response.StatusCode, problem);
            }
            return await ReadBodyAsync(response.Content, limit, mediaType, timeout.Token).ConfigureAwait(false);
        }

        private static async Task<ConnectionProblem> ReadJoinConflictAsync(HttpContent content, CancellationToken stop)
        {
            try
            {
                using var body = await ReadBodyAsync(content, 512, "application/json", stop).ConfigureAwait(false);
                switch (WireJson.Read<WireHostError>(body).Error)
                {
                    case "room-full": return ConnectionProblem.RoomFull;
                    case "room-already-started": return ConnectionProblem.RoomStarted;
                }
            }
            catch (Exception e) when (e is SerializationException || e is InvalidDataException) { }
            return ConnectionProblem.JoinRejected;
        }

        private static async Task<MemoryStream> ReadBodyAsync(HttpContent content, int limit, string mediaType,
            CancellationToken stop)
        {
            if (content.Headers.ContentType?.MediaType != mediaType ||
                content.Headers.ContentLength > limit)
                throw new InvalidDataException("Unexpected host content type or length.");
            using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[Math.Min(limit, 8192)];
            var result = new MemoryStream();
            try
            {
                int size;
                while ((size = await stream.ReadAsync(buffer, 0, buffer.Length, stop).ConfigureAwait(false)) != 0)
                {
                    if (result.Length + size > limit) throw new InvalidDataException("Host response exceeded the limit.");
                    result.Write(buffer, 0, size);
                }
                result.Position = 0;
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        public void Dispose() => http.Dispose();
    }

    public sealed class HostStatusException : Exception
    {
        public HttpStatusCode StatusCode { get; }
        internal ConnectionProblem JoinProblem { get; }
        internal HostStatusException(HttpStatusCode status, ConnectionProblem joinProblem = ConnectionProblem.JoinRejected)
            : base($"Host HTTP status {(int)status}.")
        {
            StatusCode = status;
            JoinProblem = joinProblem;
        }
    }

    public sealed class PlayerEventStream : IPlayerEvents
    {
        private readonly ClientWebSocket socket;
        private readonly int limit;
        private readonly byte[] chunk = new byte[8192];

        internal PlayerEventStream(ClientWebSocket socket, int limit)
        {
            this.socket = socket;
            this.limit = limit;
        }

        // One reader per socket. EOF or errors end this stream; open a new stream on reconnect.
        public async Task<PlayerFrame> ReadAsync(CancellationToken stop)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult entry;
            do
            {
                entry = await socket.ReceiveAsync(new ArraySegment<byte>(chunk), stop).ConfigureAwait(false);
                if (entry.MessageType == WebSocketMessageType.Close) return null;
                if (entry.MessageType != WebSocketMessageType.Text || message.Length + entry.Count > limit)
                    throw new InvalidDataException("Invalid event frame or size.");
                message.Write(chunk, 0, entry.Count);
            } while (!entry.EndOfMessage);
            message.Position = 0;
            return new PlayerFrame(WireJson.Read<WireSnapshot>(message));
        }

        public void Dispose() => socket.Dispose();
    }
}
