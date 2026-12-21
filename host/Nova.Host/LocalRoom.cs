using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nova.Rules;

internal sealed class LocalRoom
{
    private readonly object gate = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<string, Seat> credentials = new(StringComparer.Ordinal);
    private readonly Lesson lesson;
    private QuizRound round;
    private long deadline;
    private long revision;
    private TaskCompletionSource changed = NewSignal();

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Called only under gate. All listeners wake, but each projects its own seat.
    private void Advance()
    {
        var previous = changed;
        changed = NewSignal();
        revision++;
        previous.TrySetResult();
    }

    private void RevealIfDue(long now, bool early = false)
    {
        if (round is { Revealed: false } && round.TryReveal(now, early))
            Advance();
    }

    internal string RoomId { get; } = Guid.NewGuid().ToString("N");
    internal string Code { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));

    internal LocalRoom(Lesson lesson)
    {
        this.lesson = lesson;
    }

    internal object Join(string code)
    {
        lock (gate)
        {
            if (code == null || code.Length != Code.Length ||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code), Encoding.UTF8.GetBytes(code)))
                throw RoomError.Unauthorized();
            if (round != null) throw RoomError.Conflict("room-already-started");
            if (credentials.Count >= 12) throw RoomError.Conflict("room-full");
            var id = $"s{credentials.Count + 1}";
            var credential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            credentials.Add(credential, new Seat(id));
            Advance();
            return new { protocolVersion = 1, roomId = RoomId, seatId = id, credential };
        }
    }

    internal object SetReady(string token, bool ready)
    {
        lock (gate)
        {
            var seat = SeatFor(token);
            if (round != null) throw RoomError.Conflict("room-already-started");
            if (seat.Ready != ready)
            {
                seat.Ready = ready;
                Advance();
            }
            return new { seatId = seat.Id, ready };
        }
    }

    internal object OpenFirst(int seconds)
    {
        lock (gate)
        {
            if (round != null) throw RoomError.Conflict("room-already-started");
            if (seconds is < 5 or > 180) throw RoomError.BadRequest("invalid-duration");
            if (credentials.Count < 2 || credentials.Values.Any(s => !s.Ready))
                throw RoomError.Conflict("at-least-two-ready-seats-required");
            var q = lesson.Questions[0];
            var now = clock.ElapsedMilliseconds;
            deadline = now + seconds * 1000L;
            round = q.CreateRound(credentials.Values.Select(s => s.Id), now, seconds * 1000L);
            Advance();
            return new { roundId = round.Id, remainingMs = deadline - now };
        }
    }

    internal object Submit(string token, Submission command)
    {
        lock (gate)
        {
            var seat = SeatFor(token);
            if (round == null) throw RoomError.Conflict("question-not-open");
            if (string.IsNullOrWhiteSpace(command.RequestId) || command.RequestId.Length > 80 ||
                command.ChoiceIds == null || command.ChoiceIds.Length > 4)
                throw RoomError.BadRequest("invalid-submission");
            var now = clock.ElapsedMilliseconds;
            RevealIfDue(now);
            var receipt = round.Submit(command.RoundId, seat.Id, command.RequestId, command.ChoiceIds, now);
            if (receipt == QuizRound.Receipt.Accepted)
            {
                seat.Submitted = true;
                Advance();
            }
            return new { receipt = receipt.ToString() };
        }
    }

    internal object Reveal()
    {
        lock (gate)
        {
            if (round == null) throw RoomError.Conflict("question-not-open");
            RevealIfDue(clock.ElapsedMilliseconds, early: true);
            return new { roundId = round.Id, revealed = true };
        }
    }

    internal object Snapshot(string token) => Observe(token, after: -1).Snapshot;

    // Capture state and the current wake-up signal atomically to avoid a lost notification.
    internal RoomObservation Observe(string token, long after)
    {
        lock (gate)
        {
            var seat = SeatFor(token);
            var now = clock.ElapsedMilliseconds;
            RevealIfDue(now);
            var remaining = round is { Revealed: false } ? Math.Max(0, deadline - now) : 0;
            if (after == revision)
                return new(revision, null, changed.Task, remaining);
            // Explicit role projection: never serialize the imported Lesson or other seats' data.
            string phase = round == null ? "lobby" : round.Revealed ? "reveal" : "question-open";
            int? score = round?.Revealed == true ? round.GetFinalScores()[seat.Id] : null;
            var snapshot = new {
                protocolVersion = 1, roomId = RoomId, revision, seatId = seat.Id, seat.Ready, seat.Submitted, phase,
                roundId = round?.Id, remainingMs = remaining, question = round?.GetQuestion(), score
            };
            return new(revision, snapshot, changed.Task, remaining);
        }
    }

    private Seat SeatFor(string token)
    {
        if (token == null || token.Length != 64 || !credentials.TryGetValue(token, out var seat))
            throw RoomError.Unauthorized();
        return seat;
    }

    private sealed class Seat(string id)
    {
        internal string Id { get; } = id;
        internal bool Ready { get; set; }
        internal bool Submitted { get; set; }
    }
}

internal sealed record RoomObservation(long Revision, object Snapshot, Task Changed, long RemainingMs);
internal sealed record Submission(string RoundId, string RequestId, string[] ChoiceIds);
internal sealed record JoinRequest(string Code);
internal sealed record ReadyRequest(bool Ready);
internal sealed record OpenRequest(int Seconds);
internal sealed record Lesson(int SchemaVersion, string Scope, LessonQuestion[] Questions)
{
    internal static Lesson Load(string path)
    {
        if (!path.EndsWith(".lesson.host.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a *.lesson.host.json created by the teacher import tool.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 128L * 1024 * 1024)
            throw new InvalidDataException("Host lesson exceeds 128 MiB.");
        var lesson = JsonSerializer.Deserialize<Lesson>(input, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (lesson?.SchemaVersion != 1 || lesson.Scope != "host-only" || lesson.Questions is not { Length: > 0 } ||
            lesson.Questions.Any(q => q == null) ||
            lesson.Questions.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != lesson.Questions.Length)
            throw new InvalidDataException("Unsupported, empty or duplicate-ID host lesson.");
        foreach (var q in lesson.Questions)
            q.CreateRound(new[] { "validation" }, 0, 1);
        return lesson;
    }
}
internal sealed record LessonQuestion(string Id, string Prompt, bool Multiple, Choice[] Choices, string[] CorrectChoiceIds)
{
    internal QuizRound CreateRound(IEnumerable<string> seatIds, long start, long duration) =>
        new(Id, Prompt, Choices, Multiple, CorrectChoiceIds, seatIds, start, duration, 10);
}

internal sealed class RoomError(int status, string code) : Exception(code)
{
    internal int Status { get; } = status;
    internal static RoomError Unauthorized() => new(401, "unauthorized");
    internal static RoomError Conflict(string code) => new(409, code);
    internal static RoomError BadRequest(string code) => new(400, code);
}
