using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Nova.Rules;

internal sealed class LocalRoom
{
    private readonly object gate = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Dictionary<string, Seat> credentials = new(StringComparer.Ordinal);
    private readonly Lesson lesson;
    private readonly ClassroomSettings rules;
    internal int DefaultRoundSeconds => rules.DefaultRoundSeconds;
    internal int MinSeats => rules.MinSeats;
    private QuizRound round;
    private int questionIndex = -1;
    private bool finished;
    private long deadline;
    private long revision;
    private long nextSeatNumber;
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
        if (round is not { Revealed: false } || !round.TryReveal(now, early))
            return;
        var scores = round.GetFinalScores();
        foreach (var seat in credentials.Values)
        {
            int points = scores[seat.Id];
            seat.TotalScore += points;
            if (!seat.Submitted)
                seat.StageCue = "unanswered";
            else if (points == 0)
            {
                seat.Streak = 0;
                seat.StageCue = "miss";
            }
            else
            {
                seat.Hits++;
                seat.Streak++;
                seat.StageCue = seat.Charge == 0 ? "ultimate" : "hit";
            }
        }
        Advance();
    }

    internal string RoomId { get; } = Guid.NewGuid().ToString("N");
    internal string Code { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));

    internal LocalRoom(Lesson lesson, ClassroomSettings rules)
    {
        this.lesson = lesson;
        this.rules = rules;
    }

    internal object Join(string code)
    {
        lock (gate)
        {
            if (code == null || code.Length != Code.Length ||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code), Encoding.UTF8.GetBytes(code)))
                throw RoomError.Unauthorized();
            if (round != null) throw RoomError.Conflict("room-already-started");
            if (credentials.Count >= rules.MaxSeats) throw RoomError.Conflict("room-full");
            var id = $"s{++nextSeatNumber}";
            var credential = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            credentials.Add(credential, new Seat(id));
            Advance();
            return new { protocolVersion = 1, roomId = RoomId, seatId = id, credential };
        }
    }

    internal object LeaveLobby(string token)
    {
        lock (gate)
        {
            var seat = SeatFor(token);
            RemoveLobbySeat(token);
            return new { seatId = seat.Id, left = true };
        }
    }

    internal void RemoveLobbySeatById(string seatId)
    {
        lock (gate)
        {
            if (round != null) throw RoomError.Conflict("room-already-started");
            var entry = credentials.FirstOrDefault(x => string.Equals(x.Value.Id, seatId, StringComparison.Ordinal));
            if (entry.Key == null) throw new RoomError(404, "seat-not-found");
            RemoveLobbySeat(entry.Key);
        }
    }

    private void RemoveLobbySeat(string credential)
    {
        if (round != null) throw RoomError.Conflict("room-already-started");
        credentials.Remove(credential);
        Advance();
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
            if (credentials.Count < rules.MinSeats || credentials.Values.Any(s => !s.Ready))
                throw RoomError.Conflict("at-least-two-ready-seats-required");
            return StartRound(0, seconds, clock.ElapsedMilliseconds);
        }
    }

    internal object AdvanceLesson(NextRequest input)
    {
        lock (gate)
        {
            if (round == null || finished || !string.Equals(round.Id, input.AfterRoundId, StringComparison.Ordinal))
                throw RoomError.Conflict("no-matching-current-round");
            if (input.Seconds is < 5 or > 180) throw RoomError.BadRequest("invalid-duration");
            var now = clock.ElapsedMilliseconds;
            RevealIfDue(now);
            if (!round.Revealed) throw RoomError.Conflict("reveal-current-round-first");
            if (questionIndex + 1 < lesson.Questions.Length)
                return StartRound(questionIndex + 1, input.Seconds, now);
            finished = true;
            Advance();
            return new { roundId = round.Id, phase = "results", questionNumber = questionIndex + 1, questionCount = lesson.Questions.Length };
        }
    }

    private object StartRound(int index, int seconds, long now)
    {
        var q = lesson.Questions[index];
        round = q.CreateRound(credentials.Values.Select(s => s.Id), now, seconds * 1000L, rules.CorrectPoints);
        questionIndex = index;
        deadline = now + seconds * 1000L;
        foreach (var seat in credentials.Values)
            seat.Submitted = false;
        Advance();
        return new { roundId = round.Id, phase = "question-open", remainingMs = deadline - now,
            questionNumber = questionIndex + 1, questionCount = lesson.Questions.Length };
    }

    internal byte[] ReadQuestionImage(string token, string id)
    {
        lock (gate)
        {
            SeatFor(token);
            // Only the asset associated with the visible question is available.
            if (round == null || finished || !string.Equals(lesson.Questions[questionIndex].ImageId, id, StringComparison.Ordinal))
                throw new RoomError(404, "image-not-available");
            return lesson.Images[id].Bytes;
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

    internal TeacherRoomStatus TeacherStatus()
    {
        lock (gate)
        {
            RevealIfDue(clock.ElapsedMilliseconds);
            int submitted = credentials.Values.Count(s => s.Submitted);
            bool showingReview = round?.Revealed == true && !finished;
            var correct = showingReview ? round.GetFinalScores().Values.Count(points => points > 0) : 0;
            return new TeacherRoomStatus(round?.Id, questionIndex + 1, lesson.Questions.Length,
                finished ? "results" : round == null ? "lobby" : round.Revealed ? "reveal" : "question-open",
                credentials.Count, credentials.Values.Count(s => s.Ready), submitted,
                round == null ? credentials.Values.Select(s => new TeacherSeatStatus(s.Id, s.Ready)).ToArray()
                    : Array.Empty<TeacherSeatStatus>(),
                showingReview ? new TeacherQuestionSummary(correct, submitted - correct, credentials.Count - submitted)
                    : null,
                finished ? credentials.Values.Select(s => new TeacherSeatResult(s.Id, s.TotalScore))
                    .OrderByDescending(s => s.Score).ThenBy(s => s.Id, StringComparer.Ordinal).ToArray()
                    : Array.Empty<TeacherSeatResult>());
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
            string phase = finished ? "results" : round == null ? "lobby" : round.Revealed ? "reveal" : "question-open";
            int? score = round?.Revealed == true ? round.GetFinalScores()[seat.Id] : null;
            var snapshot = new {
                protocolVersion = 1, roomId = RoomId, revision, seatId = seat.Id, seat.Ready, seat.Submitted, phase,
                roundId = round?.Id, remainingMs = remaining, question = finished ? null : round?.GetQuestion(), score, totalScore = seat.TotalScore,
                questionNumber = questionIndex + 1, questionCount = lesson.Questions.Length,
                stage = new { seat.Charge, seat.Streak, cue = phase == "reveal" ? seat.StageCue : null },
                review = phase == "reveal" ? round.GetReview(seat.Id) : null,
                imageId = round == null || finished ? null : lesson.Questions[questionIndex].ImageId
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
        internal int TotalScore { get; set; }
        internal int Hits { get; set; }
        internal int Streak { get; set; }
        internal int Charge => Hits % 3;
        internal string StageCue { get; set; }
    }
}

internal sealed record TeacherSeatStatus(string Id, bool Ready);
internal sealed record TeacherQuestionSummary(int Correct, int Wrong, int Unanswered);
internal sealed record TeacherSeatResult(string Id, int Score);
internal sealed record TeacherRoomStatus(string RoundId, int Number, int Count, string Phase, int Seats, int Ready,
    int Submitted, IReadOnlyList<TeacherSeatStatus> LobbySeats, TeacherQuestionSummary QuestionSummary,
    IReadOnlyList<TeacherSeatResult> FinalScores);
internal sealed record RoomObservation(long Revision, object Snapshot, Task Changed, long RemainingMs);
internal sealed record Submission(string RoundId, string RequestId, string[] ChoiceIds);
internal sealed record JoinRequest(string Code);
internal sealed record ReadyRequest(bool Ready);
internal sealed record OpenRequest(int Seconds);
internal sealed record NextRequest(string AfterRoundId, int Seconds);

internal sealed class RoomError(int status, string code) : Exception(code)
{
    internal int Status { get; } = status;
    internal static RoomError Unauthorized() => new(401, "unauthorized");
    internal static RoomError Conflict(string code) => new(409, code);
    internal static RoomError BadRequest(string code) => new(400, code);
}
