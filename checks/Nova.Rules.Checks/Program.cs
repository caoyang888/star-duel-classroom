using System;
using System.Text.Json;
using Nova.Rules;
using Receipt = Nova.Rules.QuizRound.Receipt;

internal static class Program
{
    private static readonly Choice[] Choices = { new Choice("a", "甲"), new Choice("b", "乙"), new Choice("c", "丙") };
    private static readonly string[] Seats = { "s1", "s2", "s3" };
    private static int passed;

    private static QuizRound Round(bool multiple = false) => new QuizRound(
        "r1", "请选择", Choices, multiple, multiple ? new[] { "a", "c" } : new[] { "b" }, Seats, 100, 20, 10);

    private static void Eq<T>(T expected, T actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"expected {expected}, got {actual}");
    }

    private static void Test(string name, Action test)
    {
        test();
        passed++;
        Console.WriteLine($"PASS {name}");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception($"expected {typeof(T).Name}");
    }

    private static void Main()
    {
        Test("open and exclusive deadline", () => {
            var q = Round();
            Eq(Receipt.NotOpen, q.Submit("r1","s1","1",new[]{"b"},99));
            Eq(Receipt.Accepted, q.Submit("r1","s1","1",new[]{"b"},119));
            Eq(Receipt.Closed, q.Submit("r1","s2","2",new[]{"b"},120));
        });
        Test("wrong round and unregistered seat", () => {
            var q = Round();
            Eq(Receipt.WrongRound, q.Submit("old","s1","1",new[]{"b"},100));
            Eq(Receipt.UnknownSeat, q.Submit("r1","alien","1",new[]{"b"},100));
        });
        Test("first valid ballot locks seat", () => {
            var q = Round();
            Eq(Receipt.InvalidSelection, q.Submit("r1","s1","1",new[]{"x"},100));
            Eq(Receipt.InvalidSelection, q.Submit("r1","s1","1",new[]{"a","b"},100));
            Eq(Receipt.Accepted, q.Submit("r1","s1","1",new[]{"b"},100));
            Eq(Receipt.AlreadySubmitted, q.Submit("r1","s1","2",new[]{"a"},100));
        });
        Test("identical retries survive reveal; changed payload conflicts", () => {
            var q = Round(true);
            Eq(Receipt.Accepted, q.Submit("r1","s1","1",new[]{"a","c"},100));
            Eq(true, q.TryReveal(120));
            Eq(Receipt.Duplicate, q.Submit("r1","s1","1",new[]{"c","a"},150));
            Eq(Receipt.ConflictingRetry, q.Submit("r1","s1","1",new[]{"b"},150));
        });
        Test("pre-reveal view has only public data", () => {
            var q = Round();
            Throws<InvalidOperationException>(() => q.GetFinalScores());
            Throws<InvalidOperationException>(() => q.GetReview("s1"));
            using (var doc = JsonDocument.Parse(JsonSerializer.Serialize(q.GetQuestion())))
            {
                var view = doc.RootElement;
                Eq(3, view.GetProperty("Choices").GetArrayLength());
                Eq(false, view.TryGetProperty("CorrectChoices",out _));
                Eq(false, view.TryGetProperty("FinalScores",out _));
            }
            Eq(false, q.TryReveal(119));
        });
        Test("exact set scoring, no-answer zero and immutable result", () => {
            var q = Round(true);
            Eq(Receipt.InvalidSelection, q.Submit("r1","s1","repeat",new[]{"a","a"},100));
            Eq(Receipt.Accepted, q.Submit("r1","s1","1",new[]{"c","a"},100));
            Eq(Receipt.Accepted, q.Submit("r1","s2","2",new[]{"a"},100));
            Eq(true, q.TryReveal(120));
            Eq(10, q.GetFinalScores()["s1"]);
            Eq(0, q.GetFinalScores()["s2"]);
            Eq(0, q.GetFinalScores()["s3"]);
            Eq("a,c", string.Join(",", q.GetReview("s1").CorrectChoiceIds));
            Eq("a,c", string.Join(",", q.GetReview("s1").SubmittedChoiceIds));
            Eq("a", string.Join(",", q.GetReview("s2").SubmittedChoiceIds));
            Eq(0, q.GetReview("s3").SubmittedChoiceIds.Count);
            Throws<ArgumentException>(() => q.GetReview("unknown"));
            Eq(Receipt.Closed,q.Submit("r1","s3","3",new[]{"a","c"},121));
            Eq(true,q.TryReveal(122));
        });
        Test("host can explicitly close early, not before round start", () => {
            var q = Round();
            Eq(false,q.TryReveal(99,true));
            Eq(true,q.TryReveal(100,true));
            Eq(Receipt.Closed,q.Submit("r1","s1","1",new[]{"b"},100));
        });
        Test("invalid answer and duplicate seat fail at creation", () => {
            Throws<ArgumentException>(() => new QuizRound("r","题",Choices,false,new[]{"x"},Seats,0,10,1));
            Throws<ArgumentException>(() => new QuizRound("r","题",Choices,false,new[]{"a"},new[]{"s","s"},0,10,1));
        });
        Console.WriteLine($"{passed} assertions groups passed.");
    }
}
