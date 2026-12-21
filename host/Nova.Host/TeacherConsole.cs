using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using Nova.Television;
using System.Text;

internal static class TeacherConsole
{
    internal static bool IsLocal(IPAddress address, string original) =>
        address.ToString() == original && LanDiscovery.IsPrivateV4(address);

    internal static int ListNetwork()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        (IPAddress Address, string Adapter)[] local;
        try
        {
            local = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                    adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses
                    .Where(item => LanDiscovery.IsPrivateV4(item.Address) && !IPAddress.IsLoopback(item.Address))
                    .Select(item => (item.Address, Adapter: string.Concat(adapter.Name.Where(c => !char.IsControl(c))))))
                .Distinct()
                .OrderBy(item => item.Adapter, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Address.ToString(), StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception error) when (error is NetworkInformationException or PlatformNotSupportedException)
        {
            Console.Error.WriteLine("无法读取本机网卡，请用系统网络设置确认 IPv4 地址。");
            return 69;
        }

        Console.WriteLine("本机局域网 IPv4（仅列出，不启动课堂）：");
        foreach (var row in local)
            Console.WriteLine($"  {row.Address}  {row.Adapter}");
        if (local.Length == 0)
            Console.WriteLine("未找到可用的专用 IPv4。请先连接教室网络。");
        Console.WriteLine("请选择与电视同网的 Wi-Fi 或有线网卡，不要选 VPN 或虚拟网卡。");
        Console.WriteLine("  127.0.0.1  仅本机试跑，电视不能使用。");
        return 0;
    }

    internal static async Task RunAsync(LocalRoom room, IPAddress address, int port, CancellationToken stop)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.WriteLine($"NOVA 课堂主机 | 电视地址 {address}:{port} | 房间码 {room.Code}");
        if (IPAddress.IsLoopback(address))
            Console.WriteLine("当前仅允许本机试跑。电视联机时，请重新启动并填写本机局域网 IPv4。");
        Help();
        Status(room);
        while (!stop.IsCancellationRequested)
        {
            string line;
            try { line = await Task.Run(Console.ReadLine).WaitAsync(stop); }
            catch (OperationCanceledException) { break; }
            if (line == null) break;
            var command = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (command.Length == 0) continue;
            try
            {
                switch (command[0].ToLowerInvariant())
                {
                    case "help" when command.Length == 1: Help(); break;
                    case "status" when command.Length == 1: Status(room); break;
                    case "remove" when command.Length == 2:
                        room.RemoveLobbySeatById(command[1]);
                        Console.WriteLine($"已移除候场座位 {command[1]}。");
                        Status(room);
                        break;
                    case "quit" when command.Length == 1:
                        Console.WriteLine("课堂已关闭。");
                        return;
                    case "open":
                        room.OpenFirst(Seconds(command, room.DefaultRoundSeconds));
                        Status(room);
                        break;
                    case "reveal" when command.Length == 1:
                        room.Reveal();
                        Status(room);
                        break;
                    case "next":
                        room.AdvanceLesson(new NextRequest(room.TeacherStatus().RoundId, Seconds(command, room.DefaultRoundSeconds)));
                        Status(room);
                        break;
                    default:
                        Console.WriteLine("命令无效，输入 help 查看用法。");
                        break;
                }
            }
            catch (RoomError e)
            {
                if (command[0].Equals("remove", StringComparison.OrdinalIgnoreCase) &&
                    e.Message == "room-already-started")
                {
                    Console.WriteLine("课堂已开题，不能再移除座位。");
                    continue;
                }
                Console.WriteLine(e.Message switch
                {
                    "invalid-duration" => "时长必须是 5 至 180 秒。",
                    "at-least-two-ready-seats-required" => $"至少要有 {room.MinSeats} 位玩家加入，并且所有座位都已就绪。",
                    "seat-not-found" => "找不到这个候场座位。输入 status 查看座位编号。",
                    "room-already-started" => "课堂已经开始。要切到下一题，请先揭晓再用 next。",
                    "reveal-current-round-first" => "本题尚未揭晓。可等待截止，或用 reveal 提前揭晓。",
                    "question-not-open" => "还没开题，请先用 open。",
                    "no-matching-current-round" => "尚无可切换的题，或课堂已结束。",
                    _ => "命令未执行，请输入 status 确认当前状态。"
                });
            }
        }
    }

    private static int Seconds(string[] command, int defaultSeconds)
    {
        if (command.Length == 1) return defaultSeconds;
        if (command.Length == 2 && int.TryParse(command[1], NumberStyles.None, CultureInfo.InvariantCulture, out var duration))
            return duration;
        throw RoomError.BadRequest("invalid-duration");
    }

    private static void Status(LocalRoom room)
    {
        var status = room.TeacherStatus();
        var phase = status.Phase switch
        {
            "lobby" => "候场",
            "question-open" => "答题中",
            "reveal" => "已揭晓",
            _ => "已结算"
        };
        Console.WriteLine($"{phase} | 第 {status.Number}/{status.Count} 题 | 座位 {status.Seats} | 就绪 {status.Ready} | 已交卷 {status.Submitted}");
        if (status.LobbySeats.Count > 0)
            Console.WriteLine("候场座位：" + string.Join(" · ", status.LobbySeats.Select(
                seat => $"{seat.Id}（{(seat.Ready ? "已就绪" : "未就绪")}）")));
        if (status.QuestionSummary is { } summary)
            Console.WriteLine($"本题统计 | 答对 {summary.Correct} | 答错 {summary.Wrong} | 未答 {summary.Unanswered}");
        if (status.FinalScores.Count > 0)
            Console.WriteLine("本场成绩：" + string.Join(" · ", status.FinalScores.Select(
                seat => $"{seat.Id} {seat.Score} 分")));
    }

    private static void Help() => Console.WriteLine(
        "命令：status 查看 · remove <座位> 移除候场座位 · open [秒] 开首题 · reveal 揭晓 · next [秒] 下一题/末题后结算 · quit 关闭。");
}
