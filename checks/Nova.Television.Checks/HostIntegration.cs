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
        if (args[0] == "controller")
        {
            await ControllerScenario(host, admin, code.Code, ct);
            return;
        }
        if (args[0] == "restart")
        {
            var previous = new ClassroomConnection(host);
            var running = previous.RunAsync(code.Code, ct);
            await Until(() => previous.View.State == LinkState.Live, ct);
            var room = previous.View.Frame.Snapshot.RoomId;
            System.IO.File.WriteAllText(args[3], "joined");
            await running;
            Check(previous.View.State == LinkState.SessionExpired &&
                previous.View.Problem == ConnectionProblem.SeatExpired && previous.View.Frame == null,
                "old seat rejected and cleared after actual host restart");
            Check(TvScreenText.Status(previous.View).Contains("新房间码"), "restart recovery instruction");
            var newCode = await Admin<AdminRoom>(admin, "room", null, ct);
            using var leave = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var fresh = new ClassroomConnection(host);
            var connected = fresh.RunAsync(newCode.Code, leave.Token);
            try
            {
                await Until(() => fresh.View.State == LinkState.Live, ct);
                Check(fresh.View.Frame.Snapshot.RoomId != room && fresh.View.Frame.TotalScore == 0 &&
                    fresh.View.Frame.Snapshot.Phase == RoomPhase.Lobby, "joins fresh classroom without old state");
            }
            finally
            {
                leave.Cancel();
                await connected;
            }
            Console.WriteLine("PASS actual host process replacement: expired original seat, joined new room");
            return;
        }
        if (args[0] == "capacity")
        {
            await CapacityScenario(host, admin, code.Code, ct);
            return;
        }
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
        using (var leaveLobby = new CancellationTokenSource())
        {
            var abandoned = new ClassroomConnection(host);
            var completion = abandoned.RunAsync(code.Code, leaveLobby.Token);
            await Until(() => abandoned.View.Frame?.Snapshot.Phase == RoomPhase.Lobby, ct);
            leaveLobby.Cancel();
            await completion;
        }
        await host.SetReadyAsync(a, true, ct);
        await host.SetReadyAsync(b, true, ct);
        var first = await Admin<AdminRound>(admin, "open", "{\"seconds\":45}", ct);
        var f1 = await State(sa, ga, aw, RoomPhase.QuestionOpen, 1, ct);
        await State(sb, gb, bw, RoomPhase.QuestionOpen, 1, ct);
        Check(f1.frame.Score == null && f1.frame.Prompt.Contains("1") &&
            f1.frame.HasStage && f1.frame.Cue == StageCue.None && TvScreenText.Stage(f1.frame) == "蓄力 0/3",
            "pre-reveal snapshot");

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
        Check(!f1.frame.HasReview && !resumedB.frame.HasReview, "no review before reveal or on early reconnect");
        Check(scoreA.frame.HasReview && scoreB.frame.HasReview &&
            TvScreenText.ChoiceReview(scoreA.frame, Number(scoreA.frame, "对") - RemoteKey.One) == "（正确 · 已选）" &&
            TvScreenText.ChoiceReview(scoreB.frame, Number(scoreB.frame, "对") - RemoteKey.One) == "（正确）" &&
            TvScreenText.ChoiceReview(scoreB.frame, Number(scoreB.frame, "错") - RemoteKey.One) == "（选错）",
            "reveal shows correct answer and only the seat's own selection");
        Check(scoreA.frame.Cue == StageCue.Hit && scoreA.frame.Charge == 1 &&
            TvScreenText.Stage(scoreA.frame) == "答对了 · 蓄力 1/3" &&
            scoreB.frame.Cue == StageCue.Miss && scoreB.frame.Charge == 0, "typed per-seat duel feedback");

        var visuals = new DuelCueGate();
        Check(visuals.Observe(resumedA.frame, ga, true) == StageCue.None &&
            visuals.Observe(scoreA.frame, ga, true) == StageCue.Hit &&
            visuals.Observe(scoreA.frame, ga, true) == StageCue.None &&
            visuals.Observe(scoreA.frame, ga + 1, true) == StageCue.None,
            "real reveal plays once; restoring it in a new connection does not replay");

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

    private static async Task CapacityScenario(HostTransport host, HttpClient admin, string code, CancellationToken ct)
    {
        var seats = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => host.JoinAsync(code, ct)));
        Check(seats.Select(seat => seat.SeatId).Distinct().Count() == 12, "unique seats at full capacity");
        async Task ExpectJoinProblem(string roomCode, ConnectionProblem problem, string text)
        {
            var client = new ClassroomConnection(host);
            await client.RunAsync(roomCode, ct);
            Check(client.View.Frame == null && client.View.Problem == problem &&
                TvScreenText.Status(client.View).Contains(text), "specific join error: " + problem);
        }
        await ExpectJoinProblem(code, ConnectionProblem.RoomFull, "座位已满");
        await host.LeaveLobbyAsync(seats[11], ct);
        seats[11] = await host.JoinAsync(code, ct);
        var streams = new IPlayerEvents[seats.Length];
        var reconnect = new IPlayerEvents[seats.Length];
        try
        {
            await Task.WhenAll(seats.Select(async (seat, i) =>
            {
                streams[i] = await host.OpenEventsAsync(seat, ct);
                var frame = await streams[i].ReadAsync(ct);
                Check(frame.Snapshot.SeatId == seat.SeatId, "lobby seat isolation");
                await host.SetReadyAsync(seat, true, ct);
            }));
            var round = await Admin<AdminRound>(admin, "open", "{\"seconds\":45}", ct);
            await ExpectJoinProblem(code, ConnectionProblem.RoomStarted, "已经开始");
            // Rejoin streams while their predecessors are still alive, as during real network loss.
            await Task.WhenAll(seats.Select(async (seat, i) =>
            {
                var wire = reconnect[i] = await host.OpenEventsAsync(seat, ct);
                var frame = await wire.ReadAsync(ct);
                Check(frame.Snapshot.Phase == RoomPhase.QuestionOpen &&
                    frame.Snapshot.SeatId == seat.SeatId && !frame.Score.HasValue, "open snapshot stays private");
                var choices = frame.Snapshot.ChoiceIds;
                var answer = Number(frame, i % 2 == 0 ? "对" : "错");
                var ballot = new BallotCommand(round.Id, "capacity-" + i, new[] { choices[answer - RemoteKey.One] });
                Check(await host.SubmitAsync(seat, ballot, ct) == SubmitReceipt.Accepted, "valid full-room submission");
            }));
            await Admin<AdminRound>(admin, "reveal", "{}", ct);
            await Task.WhenAll(seats.Select(async (seat, i) =>
            {
                PlayerFrame frame;
                do { frame = await reconnect[i].ReadAsync(ct); }
                while (frame != null && frame.Snapshot.Phase != RoomPhase.Reveal);
                Check(frame != null && frame.Snapshot.SeatId == seat.SeatId && frame.Score == (i % 2 == 0 ? 10 : 0),
                    "full-room reveal returns correct private score");
            }));
        }
        finally
        {
            foreach (var wire in reconnect.Concat(streams)) wire?.Dispose();
        }
        Console.WriteLine("PASS 12 real seats, full/started guidance, 24 overlapping streams and isolated scores");
    }

    private static async Task ControllerScenario(HostTransport host, HttpClient admin, string code, CancellationToken ct)
    {
        using var leave = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var leftWire = new DropFirstBallot(host, afterDelivery: false);
        var rightWire = new DropFirstBallot(host, afterDelivery: true);
        var left = new ClassroomConnection(leftWire);
        var right = new ClassroomConnection(rightWire);
        var a = left.RunAsync(code, leave.Token);
        var b = right.RunAsync(code, leave.Token);
        try
        {
            await Until(() => left.View.State == LinkState.Live && right.View.State == LinkState.Live, ct);
            Check(TvScreenText.Status(left.View).Contains("确认就绪"), "lobby actionable");
            Check(await left.SetReadyAsync(true, ct), "left ready");
            Check(await right.SetReadyAsync(true, ct), "right ready");
            await Admin<AdminRound>(admin, "open", "{\"seconds\":45}", ct);
            await Until(() => left.View.CanAnswer && right.View.CanAnswer, ct);
            var l = left.View;
            var r = right.View;
            Check(TvScreenText.Status(l).Contains("按 1–4"), "live choice instructions");
            Check(TvScreenText.SecondsLeft(l.Frame, 0) > 0 && TvScreenText.SecondsLeft(l.Frame, 50_000) == 0,
                "visual countdown clamps without changing host state");
            left.OnAndroidKey(8 + (Number(l.Frame, "对") - RemoteKey.One), true, 0);
            right.OnAndroidKey(145 + (Number(r.Frame, "错") - RemoteKey.One), true, 0);
            await Until(() =>
            {
                var currentLeft = left.View;
                var currentRight = right.View;
                return currentLeft.Generation > l.Generation && currentRight.Generation > r.Generation &&
                    currentLeft.State == LinkState.Live && currentRight.State == LinkState.Live &&
                    currentLeft.Frame.Snapshot.Submitted && currentRight.Frame.Snapshot.Submitted;
            }, ct);
            Check(TvScreenText.Status(left.View).Contains("已交卷"), "confirmed submission displayed");
            Check(leftWire.Submits == 2 && rightWire.Submits == 1 && leftWire.ReusedExactly,
                "controller retries only lost command with same ID and picks");
            Check(left.View.Frame.Snapshot.SeatId == l.Frame.Snapshot.SeatId &&
                right.View.Frame.Snapshot.SeatId == r.Frame.Snapshot.SeatId, "controller preserved both seats");
            await Admin<AdminRound>(admin, "reveal", "{}", ct);
            await Until(() => left.View.Frame.Score == 10 && right.View.Frame.Score == 0, ct);
            Check(TvScreenText.Status(left.View).Contains("本题得分 10"), "revealed score displayed");
            var nextId = l.Frame.Snapshot.RoundId;
            for (var number = 2; number <= 4; ++number)
            {
                var opened = await Admin<AdminRound>(admin, "next",
                    "{\"afterRoundId\":\"" + nextId + "\",\"seconds\":45}", ct);
                nextId = opened.Id;
                if (number < 4) await Admin<AdminRound>(admin, "reveal", "{}", ct);
            }
            await Until(() => left.View.Frame.QuestionNumber == 4 && right.View.Frame.QuestionNumber == 4, ct);
            var imageView = left.View;
            var imageQuestion = imageView.Frame;
            using (var canceled = new CancellationTokenSource())
            {
                canceled.Cancel();
                Check(await left.LoadImageAsync(imageQuestion, canceled.Token) == null && leftWire.Images == 0,
                    "canceled question view sends no request");
            }
            var image = await left.LoadImageAsync(imageQuestion, ct);
            Check(image?.Length > 33 && UInt32Network(image, 16) == 1920 && UInt32Network(image, 20) == 1080 &&
                leftWire.Images == 2 && left.View.Generation == imageView.Generation,
                "first image timeout recovers from real host with no seat reconnect");
            Check(await right.LoadImageAsync(right.View.Frame, ct) == null && rightWire.Images == 2 &&
                right.View.CanAnswer, "persistent image outage stops after retry without breaking answer input");
            await Admin<AdminRound>(admin, "reveal", "{}", ct);
            await Admin<AdminRound>(admin, "next", "{\"afterRoundId\":\"" + nextId + "\",\"seconds\":45}", ct);
            await Until(() => left.View.Frame.Snapshot.Phase == RoomPhase.Results, ct);
            Check(await left.LoadImageAsync(imageQuestion, ct) == null && leftWire.Images == 2,
                "no fetching an old illustration after the last question");
            Check(left.OnAndroidKey(4, true, 0), "leave confirmation intent");
        }
        finally
        {
            leave.Cancel();
            await Task.WhenAll(a, b);
        }
        Check(left.View.State == LinkState.Idle && right.View.State == LinkState.Idle &&
            left.View.Frame == null && right.View.Frame == null, "leave cleared classroom views");
        Console.WriteLine("PASS controller drove hardware-key mapping, automatically reconnected both real clients, retried interrupted illustration once, reused seats and cleared on leave");
    }

    private static async Task Until(Func<bool> test, CancellationToken ct)
    {
        for (;;)
        {
            if (test()) return;
            await Task.Delay(20, ct);
        }
    }

    // Drop exactly one real HTTP transaction at each side of delivery.
    private sealed class DropFirstBallot : IPlayerLink
    {
        private readonly IPlayerLink wire;
        private readonly bool afterDelivery;
        private BallotCommand first;
        private int submits;
        private int streams;
        private int images;

        internal DropFirstBallot(IPlayerLink wire, bool afterDelivery)
        {
            this.wire = wire;
            this.afterDelivery = afterDelivery;
        }

        internal int Images => Volatile.Read(ref images);
        internal int Submits => Volatile.Read(ref submits);
        internal bool ReusedExactly { get; private set; }

        public Task<TvSeat> JoinAsync(string code, CancellationToken ct) => wire.JoinAsync(code, ct);
        public Task LeaveLobbyAsync(TvSeat seat, CancellationToken ct) => wire.LeaveLobbyAsync(seat, ct);
        public Task SetReadyAsync(TvSeat seat, bool ready, CancellationToken ct) => wire.SetReadyAsync(seat, ready, ct);
        public Task<PlayerFrame> SnapshotAsync(TvSeat seat, CancellationToken ct) => wire.SnapshotAsync(seat, ct);
        public async Task<IPlayerEvents> OpenEventsAsync(TvSeat seat, CancellationToken ct)
        {
            var opened = await wire.OpenEventsAsync(seat, ct);
            return Interlocked.Increment(ref streams) == 1 && afterDelivery ? new MissConfirmFrame(opened) : opened;
        }

        private sealed class MissConfirmFrame : IPlayerEvents
        {
            private readonly IPlayerEvents wire;
            internal MissConfirmFrame(IPlayerEvents wire) { this.wire = wire; }
            public async Task<PlayerFrame> ReadAsync(CancellationToken ct)
            {
                var frame = await wire.ReadAsync(ct);
                if (frame?.Snapshot.Submitted == true) await Task.Delay(Timeout.Infinite, ct);
                return frame;
            }
            public void Dispose() => wire.Dispose();
        }
        public Task<byte[]> FetchImageAsync(TvSeat seat, string id, CancellationToken ct)
        {
            var number = Interlocked.Increment(ref images);
            if (number <= (afterDelivery ? 2 : 1))
                throw new TaskCanceledException("Synthetic illustration timeout.");
            return wire.FetchImageAsync(seat, id, ct);
        }

        public async Task<SubmitReceipt> SubmitAsync(TvSeat seat, BallotCommand ballot, CancellationToken ct)
        {
            if (Interlocked.Increment(ref submits) == 1)
            {
                first = ballot;
                if (afterDelivery)
                    Check(await wire.SubmitAsync(seat, ballot, ct) == SubmitReceipt.Accepted, "right delivered before loss");
                throw new System.IO.IOException("Synthetic transport loss.");
            }
            ReusedExactly = ballot.RequestId == first.RequestId && ballot.RoundId == first.RoundId &&
                ballot.ChoiceIds.SequenceEqual(first.ChoiceIds);
            return await wire.SubmitAsync(seat, ballot, ct);
        }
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
