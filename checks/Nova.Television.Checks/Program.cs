using System;
using System.Linq;
using Nova.Television;

internal static class Program
{
    private static byte[] Exported(string table) => System.IO.File.ReadAllBytes(
        System.IO.Path.Combine(AppContext.BaseDirectory, "classroom_tbtv" + table + ".json"));

    private static int count;
    private static readonly string[] Choices = { "A", "B", "C", "D" };

    private static void Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (args[0] == "discover")
            {
                var rooms = LanDiscovery.ListenAsync(System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Expect(rooms.Count == 1 && rooms[0].PlayerPort == int.Parse(args[1]) &&
                    System.Net.IPAddress.IsLoopback(rooms[0].Address));
                Console.WriteLine("PASS real UDP notice received exactly once with correct host endpoint");
            }
            else HostIntegration.Run(args).GetAwaiter().GetResult();
            return;
        }
        Case("managed stripping preserves exactly the compiled television wire contracts", () =>
        {
            var assembly = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "link.xml"))
                .Root.Elements("assembly").Single();
            Expect((string)assembly.Attribute("fullname") == "Nova.Television");
            var kept = assembly.Elements("type").ToArray();
            Expect(kept.All(x => (string)x.Attribute("preserve") == "all"));
            var required = typeof(TvSeat).Assembly.GetTypes()
                .Where(t => t.Namespace == "Nova.Television" &&
                    t.IsDefined(typeof(System.Runtime.Serialization.DataContractAttribute), inherit: false))
                .Select(t => t.FullName).OrderBy(x => x, StringComparer.Ordinal);
            Expect(required.SequenceEqual(kept.Select(x => (string)x.Attribute("fullname"))
                .OrderBy(x => x, StringComparer.Ordinal)));
        });
        Case("duel flash plays only on a fresh live reveal, not on reconnect or duplicate snapshots", () =>
        {
            var gate = new DuelCueGate();
            PlayerFrame Frame(string phase, long revision, string round = "q1", string seat = "s1") =>
                new PlayerFrame(new WireSnapshot
                {
                    Phase = phase, Revision = revision, RoomId = "r1", SeatId = seat, RoundId = round,
                    Stage = new WireStage { Charge = 0, Streak = 3, Cue = "ultimate" }
                });
            var open = Frame("question-open", 10);
            var revealed = Frame("reveal", 11);
            Expect(gate.Observe(open, 1, true) == StageCue.None);
            Expect(gate.Observe(revealed, 1, true) == StageCue.Ultimate);
            Expect(gate.Observe(revealed, 1, true) == StageCue.None);
            Expect(gate.Observe(open, 1, true) == StageCue.None);
            Expect(gate.Observe(Frame("reveal", 12), 1, true) == StageCue.None);
            Expect(gate.Observe(revealed, 2, false) == StageCue.None);
            Expect(gate.Observe(Frame("reveal", 12), 2, true) == StageCue.None);
            Expect(gate.Observe(Frame("question-open", 13, "q2"), 2, true) == StageCue.None);
            Expect(gate.Observe(Frame("reveal", 14, "q2", "s2"), 2, true) == StageCue.None);
            Expect(gate.Observe(Frame("question-open", 15, "q3", "s2"), 2, true) == StageCue.None);
            Expect(gate.Observe(Frame("reveal", 16, "q3", "s2"), 2, true) == StageCue.Ultimate);
        });
        Case("tug and unknown stage snapshots preserve classroom facts", () =>
        {
            PlayerFrame Read(string kind, int? position) => new PlayerFrame(new WireSnapshot
            {
                Phase = "reveal", RoomId = "r1", SeatId = "s1", RoundId = "q1",
                TotalScore = 10, Score = 10,
                Stage = kind == null ? null : new WireStage { Kind = kind, Position = position }
            });
            Expect(Read("tug", -3).TugPosition == -3 && !Read("tug", -3).HasStage);
            Expect(Read("tug", 6).TugPosition == null && Read("tug", null).TugPosition == null);
            foreach (var kind in new[] { null, "tug", "future-stage" })
            {
                var frame = Read(kind, 3);
                Expect(frame.Score == 10 && frame.TotalScore == 10 && frame.Snapshot.Phase == RoomPhase.Reveal);
                if (kind != "tug") Expect(frame.TugPosition == null);
            }
        });
        Case("two Luban palettes for the same mode and an unknown override falls back", () =>
        {
            var palettes = Exported("theme");
            var modes = Exported("mode");
            var mode = TvThemeSettings.ClassroomModeId;
            Expect(TvThemeSettings.TryLoad(palettes, modes, mode, null, out var normal) &&
                normal.ThemeId == "nova-pilot" && normal.DisplayName.Contains("星穹对决") &&
                normal.TitleSafePercent == 85 && normal.Backdrop == 0x0B1627);
            Expect(TvThemeSettings.TryLoad(palettes, modes, mode, "nova-ember", out var ember) &&
                ember.ThemeId == "nova-ember" && ember.Ink == 0xFFF1D9 && ember.TitleSafePercent == 90 &&
                ember.Focus != normal.Focus && ember.DisplayName == normal.DisplayName);
            Expect(TvThemeSettings.TryLoad(palettes, modes, mode, "NOVA-EMBER", out var fallback) &&
                fallback.ThemeId == normal.ThemeId);
        });
        Case("TV checks mode and palette references and rejects malformed or duplicate exports", () =>
        {
            var palettes = Exported("theme");
            var modes = Exported("mode");
            var utf8 = System.Text.Encoding.UTF8;
            string modeBody = utf8.GetString(modes);
            string themeBody = utf8.GetString(palettes);
            var mode = TvThemeSettings.ClassroomModeId;
            Expect(!TvThemeSettings.TryLoad(null, modes, mode, null, out var safe) &&
                ReferenceEquals(safe, TvThemeSettings.Default));
            Expect(!TvThemeSettings.TryLoad(utf8.GetBytes("[]"), modes, mode, null, out _));
            Expect(!TvThemeSettings.TryLoad(utf8.GetBytes("{not JSON"), modes, mode, null, out _));
            Expect(!TvThemeSettings.TryLoad(utf8.GetBytes(themeBody.Replace("nova-ember", "nova-pilot")),
                modes, mode, null, out _));
            Expect(!TvThemeSettings.TryLoad(utf8.GetBytes(themeBody.Replace("ECF4FF", "xxF4FF")),
                modes, mode, null, out _));
            Expect(!TvThemeSettings.TryLoad(palettes, utf8.GetBytes(modeBody.Replace("nova-ember", "missing")),
                mode, null, out _));
            Expect(!TvThemeSettings.TryLoad(palettes, modes, "unknown-mode", null, out _));
            var second = modeBody.Trim().TrimStart('[').TrimEnd(']').Trim().Replace(mode, "fixture-mode")
                .Replace("星穹对决  NOVA", "复用主题");
            var shared = utf8.GetBytes(modeBody.Trim().TrimEnd(']') + "," + second + "]");
            Expect(TvThemeSettings.TryLoad(palettes, shared, "fixture-mode", "nova-ember", out var reused) &&
                reused.ThemeId == "nova-ember" && reused.DisplayName == "复用主题");
        });
        Case("passive LAN notice validates size, version, port and sender", () =>
        {
            var loopback = System.Net.IPAddress.Loopback;
            Guid id = Guid.NewGuid();
            var bytes = LanDiscovery.Notice(id, 48110);
            Expect(LanDiscovery.TryRead(bytes, loopback, out var room) && room.RoomId == id &&
                room.PlayerPort == 48110 && room.Address.Equals(loopback));
            Expect(!LanDiscovery.TryRead(bytes, System.Net.IPAddress.Parse("203.0.113.4"), out _));
            Expect(!LanDiscovery.TryRead(new byte[100], loopback, out _));
            bytes[9] = (byte)'2';
            Expect(!LanDiscovery.TryRead(bytes, loopback, out _));
            var badPort = System.Text.Encoding.ASCII.GetBytes("NOVA-LAN/1|" + id.ToString("N") + "|99999");
            Expect(!LanDiscovery.TryRead(badPort, loopback, out _));
        });
        Case("native Android receiver rejects stale epochs and system keys", () =>
        {
            Expect(NativeRemoteFrame.TryRead("17:145:1", 17, out var code, out var down, out var reset) &&
                code == 145 && down && !reset);
            Expect(NativeRemoteFrame.TryRead("17:145:0", 17, out _, out down, out _) && !down);
            Expect(NativeRemoteFrame.TryRead("17:reset", 17, out _, out _, out reset) && reset);
            Expect(!NativeRemoteFrame.TryRead("16:145:1", 17, out _, out _, out _));
            Expect(!NativeRemoteFrame.TryRead("17:24:1", 17, out _, out _, out _));
            Expect(!NativeRemoteFrame.TryRead("17:20:2", 17, out _, out _, out _));
        });
        Case("lobby, results and exit dialog keep Unity directional focus, game keeps numeric input", () =>
        {
            Expect((int)TvRemoteCapture.None == 0 && (int)TvRemoteCapture.Classroom == 1 &&
                (int)TvRemoteCapture.BackOnly == 2);
            Expect(TvRemoteRouting.CaptureFor(null, false) == TvRemoteCapture.None);
            Expect(TvRemoteRouting.CaptureFor(RoomPhase.Lobby, false) == TvRemoteCapture.BackOnly);
            Expect(TvRemoteRouting.CaptureFor(RoomPhase.Results, false) == TvRemoteCapture.BackOnly);
            Expect(TvRemoteRouting.CaptureFor(RoomPhase.QuestionOpen, true) == TvRemoteCapture.BackOnly);
            Expect(TvRemoteRouting.CaptureFor(RoomPhase.QuestionOpen, false) == TvRemoteCapture.Classroom);
            Expect(TvRemoteRouting.CaptureFor(RoomPhase.Reveal, false) == TvRemoteCapture.Classroom);
        });
        Case("Android row digits, keypad, arrows, confirm and back", () =>
        {
            var keys = new RemoteKeys();
            for (var i = 0; i < 4; i++)
            {
                Expect(keys.OnAndroidKey(8 + i, true, 0) == RemoteKey.One + i);
                Expect(keys.OnAndroidKey(145 + i, true, 0) == RemoteKey.One + i);
                Expect(keys.OnAndroidKey(8 + i, false, 0) == RemoteKey.None);
            }
            Expect(RemoteKeys.Translate(19) == RemoteKey.Up && RemoteKeys.Translate(20) == RemoteKey.Down);
            Expect(RemoteKeys.Translate(21) == RemoteKey.Left && RemoteKeys.Translate(22) == RemoteKey.Right);
            Expect(new[] {23, 66, 160}.All(key => RemoteKeys.Translate(key) == RemoteKey.Confirm));
            Expect(RemoteKeys.Translate(4) == RemoteKey.Back && RemoteKeys.Translate(3) == RemoteKey.None);
        });
        Case("held digit cannot answer another round; new physical press can", () =>
        {
            var (s, g) = Open();
            var keys = new RemoteKeys();
            Expect(s.Answer(keys.OnAndroidKey(8, true, 0)).ChoiceIds.SequenceEqual(new[] { "A" }));
            Expect(s.ApplySnapshot(g, Snap(4, round: "q2"), out _));
            Expect(s.Answer(keys.OnAndroidKey(8, true, 0)) == null);
            Expect(s.Answer(keys.OnAndroidKey(8, true, 2)) == null);
            keys.OnAndroidKey(8, false, 0);
            Expect(s.Answer(keys.OnAndroidKey(8, true, 0)).RoundId == "q2");
            keys.ResetOnFocusLost();
            Expect(keys.OnAndroidKey(8, true, 3) == RemoteKey.None);
        });
        Case("single select: invalid numeric key ignored; arrows plus OK work", () =>
        {
            var s = new TvSession();
            var gen = s.StartSession("room", "seat");
            Expect(s.ApplySnapshot(gen, new TvSnapshot(1,"room","seat",0,RoomPhase.QuestionOpen,"q1",
                choices:new[] {"A","B"}), out _));
            Expect(s.Answer(RemoteKey.Four) == null);
            Expect(s.Answer(RemoteKey.Right) == null && s.Focus == 1);
            Expect(s.Answer(RemoteKey.Confirm).ChoiceIds.SequenceEqual(new[] { "B" }));
            Expect(s.RequestsExit(RemoteKey.Back) && s.HasPendingSubmission);
        });
        Case("multi select: toggle digits; confirm sends exact set in display order", () =>
        {
            var (s, g) = Open(multi: true);
            Expect(s.Answer(RemoteKey.Three) == null && s.IsSelected(2));
            Expect(s.Answer(RemoteKey.One) == null && s.IsSelected(0));
            Expect(s.Answer(RemoteKey.Two) == null && s.IsSelected(1));
            Expect(s.Answer(RemoteKey.Two) == null && !s.IsSelected(1));
            var msg = s.Answer(RemoteKey.Confirm);
            Expect(msg.ChoiceIds.SequenceEqual(new[] { "A", "C" }));
            Expect(s.ApplyReceipt(g, msg, SubmitReceipt.Accepted) && !s.CanAnswer);
        });
        Case("multi select: select and submit without any digit keys", () =>
        {
            var (s, _) = Open(multi: true);
            Expect(s.Answer(RemoteKey.Confirm) == null && s.IsSelected(0));
            for (var i = 0; i < 4; i++) s.Answer(RemoteKey.Down);
            Expect(s.Focus == 4 && s.Answer(RemoteKey.Confirm).ChoiceIds.SequenceEqual(new[] { "A" }));
        });
        Case("reconnect retries exactly one pending command with identical ID and payload", () =>
        {
            var (s, old) = Open();
            var msg = s.Answer(RemoteKey.Two);
            Expect(s.Disconnected(old) && s.State == LinkState.Reconnecting && !s.CanAnswer);
            var g = s.Reconnect();
            Expect(!s.ApplyReceipt(old, msg, SubmitReceipt.Accepted));
            Expect(s.ApplySnapshot(g, Snap(2), out var retry) && ReferenceEquals(msg, retry));
            Expect(retry.RequestId == "fixed-id" && retry.ChoiceIds.SequenceEqual(new[] { "B" }));
            Expect(s.ApplySnapshot(g, Snap(5), out retry) && retry == null);
            Expect(s.ApplyReceipt(g, msg, SubmitReceipt.Duplicate) && !s.CanAnswer);
        });
        Case("accepted before reconnect needs no resend; skipped revisions allowed", () =>
        {
            var (s, old) = Open();
            var msg = s.Answer(RemoteKey.Two);
            s.Disconnected(old);
            var g = s.Reconnect();
            Expect(s.ApplySnapshot(g, Snap(12, submitted: true), out var retry) && retry == null);
            Expect(!s.HasPendingSubmission && !s.CanAnswer);
            Expect(!s.ApplyReceipt(g, msg, SubmitReceipt.Invalid));
            Expect(!s.ApplySnapshot(g, Snap(3), out _) && !s.CanAnswer);
        });
        Case("late submit receipt cannot block next question", () =>
        {
            var (s, g) = Open();
            var old = s.Answer(RemoteKey.One);
            Expect(s.ApplySnapshot(g, Snap(7, round: "q2"), out _));
            var current = s.Answer(RemoteKey.Four);
            Expect(!s.ApplyReceipt(g, old, SubmitReceipt.Closed) && s.HasPendingSubmission);
            Expect(s.ApplyReceipt(g, current, SubmitReceipt.Invalid) && s.CanAnswer);
        });
        Case("late image is scoped by connection, room and round, not every revision", () =>
        {
            var (s, old) = Open();
            var first = s.CaptureImage();
            Expect(s.ApplySnapshot(old, Snap(8), out _) && s.AcceptImage(first));
            Expect(s.ApplySnapshot(old, Snap(9, round: "q2"), out _) && !s.AcceptImage(first));
            var second = s.CaptureImage();
            s.Disconnected(old);
            var current = s.Reconnect();
            Expect(s.ApplySnapshot(current, Snap(9, round: "q2"), out _) && !s.AcceptImage(second));
            Expect(s.AcceptImage(s.CaptureImage()));
            Expect(s.ApplySnapshot(current, Snap(10, round: "q2", phase: RoomPhase.Results), out _));
            Expect(s.CaptureImage() == null);
        });
        Case("expired seat and version mismatch; new session resets revision", () =>
        {
            var (s, g) = Open();
            Expect(s.ApplySnapshot(g, Snap(99), out _));
            s.Disconnected(g);
            var expired = s.Reconnect();
            Expect(s.SeatExpired(expired) && s.State == LinkState.SessionExpired && s.Current == null);
            var other = s.StartSession("other-room", "seat");
            Expect(!s.ApplySnapshot(g, Snap(100), out _));
            Expect(!s.ApplySnapshot(other, Snap(900), out _)); // Wrong room.
            Expect(s.ApplySnapshot(other, Snap(0, room: "other-room"), out _));
            Expect(!s.ApplySnapshot(other, Snap(1, room: "other-room", version: 2), out _) &&
                s.State == LinkState.Incompatible && !s.CanAnswer);
        });
        Console.WriteLine($"{count} TV assertion groups passed.");
    }

    private static (TvSession, long) Open(bool multi = false)
    {
        var s = new TvSession(() => "fixed-id");
        var g = s.StartSession("room", "seat");
        Expect(s.ApplySnapshot(g, Snap(2, multi: multi), out _));
        return (s,g);
    }

    private static TvSnapshot Snap(long revision, string round = "q1", bool multi = false, bool submitted = false,
        RoomPhase phase = RoomPhase.QuestionOpen, string room = "room", int version = 1) =>
        new TvSnapshot(version, room, "seat", revision, phase, round, multi, Choices, submitted, "identical-image");

    private static void Case(string name, Action f)
    {
        f();
        count++;
        Console.WriteLine("PASS " + name);
    }

    private static void Expect(bool yes)
    {
        if (!yes) throw new InvalidOperationException("Unexpected TV session result.");
    }
}
