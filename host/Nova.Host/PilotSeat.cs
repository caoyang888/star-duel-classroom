using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

internal static class PilotSeat
{
    internal static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length != 4 || !IPAddress.TryParse(args[1], out var address) ||
            !TeacherConsole.IsLocal(address, args[1]) ||
            !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535 || args[3].Length != 12 || !args[3].All(Uri.IsHexDigit))
        {
            Console.Error.WriteLine("用法：Start-Nova.cmd --pilot-seat <本机 IPv4> <玩家端口> <12 位房间码>");
            return 64;
        }

        try
        {
            if (!IPAddress.IsLoopback(address) && !NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Any(item => item.Address.Equals(address)))
            {
                Console.Error.WriteLine("试点席只允许在老师主机电脑上使用；请填写该电脑的本机 IPv4。");
                return 64;
            }
        }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException)
        {
            Console.Error.WriteLine("无法确认本机 IPv4，未创建试点席。");
            return 69;
        }

        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = new UriBuilder(Uri.UriSchemeHttp, address.ToString(), port).Uri,
            Timeout = TimeSpan.FromSeconds(4),
            MaxResponseContentBufferSize = 16 * 1024
        };
        string seatId = null;
        try
        {
            var health = await client.GetFromJsonAsync<HealthReply>("health");
            if (health is not { ProtocolVersion: 1, Status: "ok" })
            {
                Console.Error.WriteLine("玩家端口的 NOVA 协议版本不匹配，未创建试点席。");
                return 69;
            }
            using var joined = await client.PostAsJsonAsync("v1/join", new { code = args[3].ToUpperInvariant() });
            if (!joined.IsSuccessStatusCode)
            {
                Console.Error.WriteLine($"未加入试点席（HTTP {(int)joined.StatusCode}）。请确认房间码、候场状态和空位。");
                return 69;
            }
            var seat = await joined.Content.ReadFromJsonAsync<SeatReply>();
            if (seat?.SeatId == null || seat.SeatId.Length > 8 || !seat.SeatId.All(char.IsAsciiLetterOrDigit) ||
                string.IsNullOrEmpty(seat.Credential)) throw new InvalidDataException();
            seatId = seat.SeatId;
            using var ready = new HttpRequestMessage(HttpMethod.Put, "v1/ready")
                { Content = JsonContent.Create(new { ready = true }) };
            ready.Headers.Authorization = new("Bearer", seat.Credential);
            using var result = await client.SendAsync(ready);
            result.EnsureSuccessStatusCode();
            var receipt = await result.Content.ReadFromJsonAsync<ReadyReply>();
            if (receipt is not { Ready: true } || receipt.SeatId != seatId) throw new InvalidDataException();
            Console.WriteLine($"试点席 {seatId} 已就绪，不会答题。仅用于合成课包与一台电视联调。");
            Console.WriteLine($"开题前可在主机窗口用 remove {seatId} 移除试点席。");
            return 0;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or
            InvalidDataException or FormatException)
        {
            Console.Error.WriteLine("试点席未确认就绪。请确认主机和玩家端口，在主机窗口用 status 查看，避免重试时多占座位。");
            if (seatId != null) Console.Error.WriteLine($"若仍在候场，可先用 remove {seatId} 清理。");
            return 69;
        }
    }

    private sealed record HealthReply(int ProtocolVersion, string Status);
    private sealed record SeatReply(string SeatId, string Credential);
    private sealed record ReadyReply(string SeatId, bool Ready);
}
