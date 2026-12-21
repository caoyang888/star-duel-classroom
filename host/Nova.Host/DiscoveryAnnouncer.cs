using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Nova.Television;

internal static class DiscoveryAnnouncer
{
    internal static async Task RunAsync(LocalRoom room, IPAddress address, int port, CancellationToken stop)
    {
        IPAddress broadcast;
        try
        {
            broadcast = IPAddress.IsLoopback(address) ? IPAddress.Loopback : FindBroadcast(address);
            if (broadcast == null)
            {
                Console.WriteLine("无法从所选网卡计算局域网广播，仍可用 IP 加入。");
                return;
            }
            using var socket = new UdpClient(new IPEndPoint(address, 0)) { EnableBroadcast = true, Ttl = 1 };
            var destination = new IPEndPoint(broadcast, LanDiscovery.DiscoveryPort);
            var notice = LanDiscovery.Notice(Guid.ParseExact(room.RoomId, "N"), port);
            while (!stop.IsCancellationRequested && room.TeacherStatus().Phase == "lobby")
            {
                await socket.SendAsync(notice, destination, stop);
                await Task.Delay(TimeSpan.FromMilliseconds(900), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (e is SocketException or NetworkInformationException or PlatformNotSupportedException)
        {
            Console.WriteLine("房间广播不可用，仍可使用主机 IP 手动联机。");
        }
    }

    private static IPAddress FindBroadcast(IPAddress source)
    {
        var local = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .FirstOrDefault(a => a.Address.Equals(source));
        var mask = local?.IPv4Mask?.GetAddressBytes();
        if (mask == null) return null;
        var sourceBytes = source.GetAddressBytes();
        var raw = sourceBytes.Select((value, i) => (byte)(value | ~mask[i])).ToArray();
        var prefix = mask.Sum(value => System.Numerics.BitOperations.PopCount((uint)value));
        return prefix is >= 8 and <= 30 ? new IPAddress(raw) : null;
    }
}
