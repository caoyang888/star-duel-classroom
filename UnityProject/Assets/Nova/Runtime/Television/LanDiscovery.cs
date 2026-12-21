using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nova.Television
{
    public sealed class LanRoom
    {
        public Guid RoomId { get; }
        public IPAddress Address { get; }
        public int PlayerPort { get; }

        internal LanRoom(Guid id, IPAddress address, int port)
        {
            RoomId = id;
            Address = address;
            PlayerPort = port;
        }
    }

    public static class LanDiscovery
    {
        public const int DiscoveryPort = 48112;
        private const string Marker = "NOVA-LAN/1";
        private const int MaxRooms = 12;
        private const int LifetimeMs = 4000;

        public static bool IsPrivateV4(IPAddress address)
        {
            if (address?.AddressFamily != AddressFamily.InterNetwork) return false;
            var v = address.GetAddressBytes();
            return v[0] == 127 || v[0] == 10 || (v[0] == 172 && v[1] >= 16 && v[1] <= 31) ||
                (v[0] == 192 && v[1] == 168);
        }

        public static byte[] Notice(Guid room, int playerPort)
        {
            if (room == Guid.Empty || playerPort < 1024 || playerPort > 65535)
                throw new ArgumentException("Invalid classroom endpoint.");
            return Encoding.ASCII.GetBytes(Marker + "|" + room.ToString("N") + "|" +
                playerPort.ToString(CultureInfo.InvariantCulture));
        }

        public static bool TryRead(byte[] packet, IPAddress sender, out LanRoom room)
        {
            room = null;
            if (packet == null || packet.Length < 48 || packet.Length > 49 || !IsPrivateV4(sender))
                return false;
            var parts = Encoding.ASCII.GetString(packet).Split('|');
            if (parts.Length != 3 || parts[0] != Marker || !Guid.TryParseExact(parts[1], "N", out var id) ||
                id == Guid.Empty || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                port < 1024 || port > 65535) return false;
            room = new LanRoom(id, sender, port);
            return true;
        }

        public static async Task<IReadOnlyList<LanRoom>> ListenAsync(CancellationToken stop, int windowMs = 2500)
        {
            if (windowMs < 100 || windowMs > 4000) throw new ArgumentOutOfRangeException(nameof(windowMs));
            using var socket = new UdpClient(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            using var window = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var time = Stopwatch.StartNew();
            var rooms = new Dictionary<(Guid, IPAddress, int), (LanRoom room, long seen)>();
            using var close = window.Token.Register(() => socket.Close());
            window.CancelAfter(windowMs);
            try
            {
                while (!window.IsCancellationRequested)
                {
                    var packet = await socket.ReceiveAsync().ConfigureAwait(false);
                    if (!TryRead(packet.Buffer, packet.RemoteEndPoint.Address, out var room)) continue;
                    var key = (room.RoomId, room.Address, room.PlayerPort);
                    var now = time.ElapsedMilliseconds;
                    if (rooms.Count >= MaxRooms && !rooms.ContainsKey(key)) continue;
                    rooms[key] = (room, now);
                }
            }
            catch (ObjectDisposedException) when (window.IsCancellationRequested) { }
            catch (SocketException) when (window.IsCancellationRequested) { }
            stop.ThrowIfCancellationRequested();
            var finish = time.ElapsedMilliseconds;
            return rooms.Values.Where(item => finish - item.seen < LifetimeMs).Select(x => x.room)
                .OrderBy(r => r.Address.ToString(), StringComparer.Ordinal)
                .ThenBy(r => r.PlayerPort).ThenBy(r => r.RoomId).ToArray();
        }
    }
}
