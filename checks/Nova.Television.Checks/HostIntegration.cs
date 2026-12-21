using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Nova.Television;

internal static class HostIntegration
{
    internal static async Task Run(string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        using var admin = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + args[2]) };
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            Environment.GetEnvironmentVariable("NOVA_ADMIN_TOKEN"));
        using var host = new HostTransport("127.0.0.1", int.Parse(args[1]));

        var code = await Admin<AdminRoom>(admin, "room", null, ct);
        var a = await host.JoinAsync(code.Code, ct);
        var b = await host.JoinAsync(code.Code, ct);
        var sa = new TvSession();
        var sb = new TvSession();
        var ga = sa.StartSession(a.RoomId, a.SeatId);
        var gb = sb.StartSession(b.RoomId, b.SeatId);
        using var aw = await host.OpenEventsAsync(a, ct);
        using var bw = await host.OpenEventsAsync(b, ct);
        await State(sa, ga, aw, RoomPhase.Lobby, 0, ct);
        await State(sb, gb, bw, RoomPhase.Lobby, 0, ct);
        await host.SetReadyAsync(a, true, ct);
        await host.SetReadyAsync(b, true, ct);
        var first = await Admin<AdminRound>(admin, "open", "{\"seconds\":45}", ct);
        var f1 = await State(sa, ga, aw, RoomPhase.QuestionOpen, 1, ct);
        await State(sb, gb, bw, RoomPhase.QuestionOpen, 1, ct);
        Check(f1.frame.Score == null && f1.frame.Prompt.Contains("1"), "pre-reveal snapshot");

        var pa = sa.Answer(Number(f1.frame, "对"));
        var pb = sb.Answer(Number(f1.frame, "错"));
        // Arm a pending command but disconnect A before sending it.
        aw.Dispose();
        Check(sa.Disconnected(ga), "A disconnected");
        // Send B but intentionally discard its HTTP receipt before reconnecting.
        Check(await host.SubmitAsync(b, pb, ct) == SubmitReceipt.Accepted, "B accepted");
        bw.Dispose();
        Check(sb.Disconnected(gb), "B disconnected");
        ga = sa.Reconnect();
        gb = sb.Reconnect();
        Check((await host.SnapshotAsync(a, ct)).Snapshot.SeatId == a.SeatId, "resume credential");
        using var anew = await host.OpenEventsAsync(a, ct);
        using var bnew = await host.OpenEventsAsync(b, ct);
        var resumedA = await State(sa, ga, anew, RoomPhase.QuestionOpen, 1, ct);
        var resumedB = await State(sb, gb, bnew, RoomPhase.QuestionOpen, 1, ct);
        Check(ReferenceEquals(resumedA.retry, pa), "unsent command retained");
        Check(resumedB.frame.Snapshot.Submitted && resumedB.retry == null, "already recorded, no resend");
        Check(await host.SubmitAsync(a, resumedA.retry, ct) == SubmitReceipt.Accepted, "A retry accepted");
        Check(await host.SubmitAsync(a, pa, ct) == SubmitReceipt.Duplicate, "A duplicate");
        await Admin<AdminRound>(admin, "reveal", "{}", ct);
        var scoreA = await State(sa, ga, anew, RoomPhase.Reveal, 1, ct);
        var scoreB = await State(sb, gb, bnew, RoomPhase.Reveal, 1, ct);
        Check(scoreA.frame.Score == 10 && scoreB.frame.Score == 0, "independent scores");

        var round = first;
        for (var number = 2; number <= 4; number++)
        {
            round = await Admin<AdminRound>(admin, "next",
                "{\"afterRoundId\":\"" + round.Id + "\",\"seconds\":45}", ct);
            var opened = await State(sa, ga, anew, RoomPhase.QuestionOpen, number, ct);
            await State(sb, gb, bnew, RoomPhase.QuestionOpen, number, ct);
            ImageTicket ticket = null;
            byte[] image = null;
            if (number == 4)
            {
                ticket = sa.CaptureImage();
                Check(ticket != null, "image reference");
                image = await host.FetchImageAsync(a, ticket.ImageId, ct);
                Check(image.Length > 33 && image[0] == 137 && image[1] == 80 && image[2] == 78 && image[3] == 71 &&
                    UInt32Network(image, 16) == 1920 && UInt32Network(image, 20) == 1080, "classroom size PNG");
                Check(sa.AcceptImage(ticket), "current image");
                var marked = sa.Answer(Number(opened.frame, "B"));
                Check(await host.SubmitAsync(a, marked, ct) == SubmitReceipt.Accepted, "image question answer");
            }
            await Admin<AdminRound>(admin, "reveal", "{}", ct);
            var revealed = await State(sa, ga, anew, RoomPhase.Reveal, number, ct);
            if (number == 4)
            {
                Check(revealed.frame.TotalScore == 20, "lesson totals");
                await Admin<AdminRound>(admin, "next", "{\"afterRoundId\":\"" + round.Id + "\",\"seconds\":45}", ct);
                var result = await State(sa, ga, anew, RoomPhase.Results, 4, ct);
                Check(result.frame.TotalScore == 20 && !sa.AcceptImage(ticket), "late PNG discarded at results");
                try
                {
                    await host.FetchImageAsync(a, ticket.ImageId, ct);
                    throw new InvalidOperationException("Old image remained available.");
                }
                catch (HostStatusException e) when (e.StatusCode == HttpStatusCode.NotFound) { }
            }
        }
        Console.WriteLine("PASS two C# TV clients connected to NOVA host, recovered ballots, received classroom PNG and final scores");
    }

    private static uint UInt32Network(byte[] bytes, int offset) =>
        (uint)bytes[offset] << 24 | (uint)bytes[offset + 1] << 16 | (uint)bytes[offset + 2] << 8 | bytes[offset + 3];

    private static RemoteKey Number(PlayerFrame f, string expected)
    {
        return RemoteKey.One + Array.IndexOf(f.ChoiceLabels.ToArray(), expected);
    }

    private static async Task<(PlayerFrame frame, BallotCommand retry)> State(TvSession s, long generation,
        PlayerEventStream stream, RoomPhase phase, int number, CancellationToken ct)
    {
        while (true)
        {
            var value = await stream.ReadAsync(ct);
            Check(value != null, "event stream ended");
            Check(s.ApplySnapshot(generation, value.Snapshot, out var retry), "snapshot rejected");
            if (value.Snapshot.Phase == phase && value.QuestionNumber == number) return (value, retry);
        }
    }

    private static async Task<T> Admin<T>(HttpClient admin, string action, string payload, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, "admin/" + action);
        if (payload != null) request.Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
        using var reply = await admin.SendAsync(request, ct);
        reply.EnsureSuccessStatusCode();
        using var stream = await reply.Content.ReadAsStreamAsync();
        return WireJson.Read<T>(stream);
    }

    private static void Check(bool yes, string when)
    {
        if (!yes) throw new InvalidOperationException(when);
    }

    [DataContract] private sealed class AdminRoom { [DataMember(Name = "joinCode")] public string Code { get; set; } }
    [DataContract] private sealed class AdminRound { [DataMember(Name = "roundId")] public string Id { get; set; } }
}
