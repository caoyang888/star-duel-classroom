using System.Text.Json;
using Nova.Host.Stage;
using Nova.Rules;

foreach (var failure in Enum.GetValues<Failure>())
{
    var plugin = new TestStage(failure);
    var question = new LessonQuestion("q", "What is 1 + 1?", false,
        new[] { new Choice("two", "2"), new Choice("three", "3") }, new[] { "two" }, null);
    var room = new LocalRoom(new Lesson(1, "host-only", new[] { question }, new()),
        new ClassroomSettings(10, 2, 12, 30), plugin);
    var a = Web(room.Join(room.Code)).GetProperty("credential").GetString();
    var b = Web(room.Join(room.Code)).GetProperty("credential").GetString();
    room.SetReady(a, true);
    room.SetReady(b, true);
    var id = Web(room.OpenFirst(30)).GetProperty("roundId").GetString();
    room.Submit(a, new Submission(id, "answer", new[] { "two" }));
    var before = room.Observe(a, -1);
    Expect(!before.Changed.IsCompleted, failure, "fresh revision");
    room.Reveal();
    Expect(before.Changed.IsCompleted, failure, "reveal must wake the WebSocket reader");
    var after = room.Observe(a, before.Revision);
    var first = Web(after.Snapshot);
    Expect(after.Revision == before.Revision + 1, failure, "one published reveal");
    Expect(first.GetProperty("phase").GetString() == "reveal" &&
        first.GetProperty("score").GetInt32() == 10 && first.GetProperty("totalScore").GetInt32() == 10,
        failure, "correct grade delivered");
    Expect(Web(room.Snapshot(b)).GetProperty("score").GetInt32() == 0, failure, "other seat isolated");
    Expect(first.GetProperty("stage").ValueKind == (failure == Failure.None ? JsonValueKind.Object : JsonValueKind.Null),
        failure, "optional payload degrades to no stage");
    if (failure == Failure.None)
        Expect(first.GetProperty("stage").GetProperty("kind").GetString() == "test", failure, "custom stage serialized");
    int projections = plugin.Projections;
    room.Reveal();
    Expect(!after.Changed.IsCompleted && plugin.Reveals == 1, failure, "no duplicate reveal");
    room.AdvanceLesson(new NextRequest(id, 30));
    Expect(after.Changed.IsCompleted && room.TeacherStatus().FinalScores[0].Score == 10,
        failure, "class completes with original score");
    _ = room.Snapshot(a);
    if (failure != Failure.None)
        Expect(plugin.Projections == projections, failure, "failed stage not invoked again");
}

Console.WriteLine("PASS: normal, reveal throw, snapshot throw and serialization throw preserve classroom results and publication");

static JsonElement Web(object value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

static void Expect(bool result, Failure failure, string message)
{
    if (!result) throw new InvalidOperationException($"{failure}: {message}");
}

enum Failure { None, Reveal, Snapshot, Serialization }

sealed class TestStage(Failure failure) : IClassroomStage
{
    internal int Reveals { get; private set; }
    internal int Projections { get; private set; }

    public void OnRoundRevealed(IReadOnlyList<RevealedSeat> seats)
    {
        Reveals++;
        if (failure == Failure.Reveal) throw new InvalidOperationException();
    }

    public object Snapshot(string seatId, bool showingReveal)
    {
        Projections++;
        if (!showingReveal) return null;
        return failure switch
        {
            Failure.Snapshot => throw new InvalidOperationException(),
            Failure.Serialization => new BadPayload(),
            _ => new { kind = "test" }
        };
    }

    private sealed class BadPayload
    {
        public int Value => throw new InvalidOperationException();
    }
}
