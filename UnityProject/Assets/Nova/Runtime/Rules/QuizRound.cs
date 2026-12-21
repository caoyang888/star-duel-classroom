using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Nova.Rules
{
    public sealed class Choice
    {
        public string Id { get; }
        public string Text { get; }

        public Choice(string id, string text)
        {
            Id = RequireText(id, nameof(id));
            Text = RequireText(text, nameof(text));
        }

        internal static string RequireText(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Required", name);
            return value;
        }
    }

    public sealed class QuestionView
    {
        public string Prompt { get; }
        public IReadOnlyList<Choice> Choices { get; }
        public bool Multiple { get; }

        internal QuestionView(string prompt, Choice[] choices, bool multiple)
        {
            Prompt = prompt;
            Choices = Array.AsReadOnly(choices);
            Multiple = multiple;
        }
    }

    public sealed class RoundReview
    {
        public IReadOnlyList<string> CorrectChoiceIds { get; }
        public IReadOnlyList<string> SubmittedChoiceIds { get; }

        internal RoundReview(string[] correct, string[] submitted)
        {
            CorrectChoiceIds = Array.AsReadOnly(correct);
            SubmittedChoiceIds = Array.AsReadOnly(submitted);
        }
    }

    // Single writer: the authoritative room dispatches every command serially.
    // Time is elapsed host monotonic milliseconds, never a client timestamp.
    public sealed class QuizRound
    {
        private readonly HashSet<string> eligible;
        private readonly HashSet<string> choiceIds;
        private readonly HashSet<string> answer;
        private readonly Dictionary<string, Ballot> ballots = new Dictionary<string, Ballot>(StringComparer.Ordinal);
        private readonly QuestionView question;
        private readonly int correctPoints;
        private readonly long openedAt;
        private readonly long deadline;
        private IReadOnlyDictionary<string, int> finalScores;

        public enum Receipt
        {
            Accepted, Duplicate, ConflictingRetry, AlreadySubmitted, UnknownSeat, WrongRound, NotOpen, Closed, InvalidSelection
        }

        public string Id { get; }
        public bool Revealed => finalScores != null;
        public QuestionView GetQuestion() => question;

        public QuizRound(string id, string prompt, IEnumerable<Choice> choices, bool multiple,
            IEnumerable<string> correctChoiceIds, IEnumerable<string> seats, long openedAtMs, long durationMs, int points)
        {
            Id = Choice.RequireText(id, nameof(id));
            Choice.RequireText(prompt, nameof(prompt));
            if (openedAtMs < 0 || durationMs <= 0 || openedAtMs > long.MaxValue - durationMs)
                throw new ArgumentOutOfRangeException(nameof(durationMs));
            if (points < 0) throw new ArgumentOutOfRangeException(nameof(points));
            var options = (choices ?? throw new ArgumentNullException(nameof(choices))).ToArray();
            if (options.Length < 2 || options.Length > 4 || options.Any(c => c == null))
                throw new ArgumentException("A TV question must have two to four options", nameof(choices));
            choiceIds = Unique(options.Select(c => c.Id), nameof(choices));
            answer = Unique(correctChoiceIds, nameof(correctChoiceIds));
            if (!answer.IsSubsetOf(choiceIds) || (!multiple && answer.Count != 1))
                throw new ArgumentException("Answer does not match question choices", nameof(correctChoiceIds));
            eligible = Unique(seats, nameof(seats));
            question = new QuestionView(prompt, options, multiple);
            openedAt = openedAtMs;
            deadline = openedAtMs + durationMs;
            correctPoints = points;
        }

        // Return a receipt only. No result or expected answer leaves here.
        public Receipt Submit(string roundId, string seatId, string requestId, IEnumerable<string> selection, long nowMs)
        {
            if (!string.Equals(Id, roundId, StringComparison.Ordinal)) return Receipt.WrongRound;
            if (seatId == null || !eligible.Contains(seatId)) return Receipt.UnknownSeat;
            if (string.IsNullOrWhiteSpace(requestId)) return Receipt.InvalidSelection;

            if (ballots.TryGetValue(seatId, out var ballot))
            {
                if (!string.Equals(ballot.RequestId, requestId, StringComparison.Ordinal)) return Receipt.AlreadySubmitted;
                var retry = ReadSelection(selection);
                return retry != null && ballot.Selection.SetEquals(retry) ? Receipt.Duplicate : Receipt.ConflictingRetry;
            }
            if (nowMs < openedAt) return Receipt.NotOpen;
            if (Revealed || nowMs >= deadline) return Receipt.Closed;
            var picked = ReadSelection(selection);
            if (picked == null) return Receipt.InvalidSelection;
            ballots.Add(seatId, new Ballot(requestId, picked));
            return Receipt.Accepted;
        }

        public bool TryReveal(long nowMs, bool hostEndsEarly = false)
        {
            if (Revealed) return true;
            if (nowMs < openedAt || (!hostEndsEarly && nowMs < deadline)) return false;
            var results = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var seat in eligible)
                results[seat] = ballots.TryGetValue(seat, out var ballot) && ballot.Selection.SetEquals(answer) ? correctPoints : 0;
            finalScores = new ReadOnlyDictionary<string, int>(results);
            return true;
        }

        public IReadOnlyDictionary<string, int> GetFinalScores()
        {
            if (!Revealed) throw new InvalidOperationException("Scores are not public before reveal");
            return finalScores;
        }

        public RoundReview GetReview(string seatId)
        {
            if (!Revealed) throw new InvalidOperationException("Review is not public before reveal");
            if (seatId == null || !eligible.Contains(seatId)) throw new ArgumentException("Unknown seat.", nameof(seatId));
            var ballot = ballots.TryGetValue(seatId, out var submitted) ? submitted : null;
            return new RoundReview(question.Choices.Where(c => answer.Contains(c.Id)).Select(c => c.Id).ToArray(),
                question.Choices.Where(c => ballot != null && ballot.Selection.Contains(c.Id)).Select(c => c.Id).ToArray());
        }

        private HashSet<string> ReadSelection(IEnumerable<string> selection)
        {
            if (selection == null) return null;
            var picked = new HashSet<string>(StringComparer.Ordinal);
            foreach (var choice in selection)
                if (choice == null || !choiceIds.Contains(choice) || !picked.Add(choice) || (!question.Multiple && picked.Count > 1))
                    return null;
            return picked.Count > 0 ? picked : null;
        }

        private static HashSet<string> Unique(IEnumerable<string> values, string name)
        {
            if (values == null) throw new ArgumentNullException(name);
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in values)
                if (!set.Add(Choice.RequireText(value, name))) throw new ArgumentException("Duplicate ID", name);
            if (set.Count == 0) throw new ArgumentException("At least one value is required", name);
            return set;
        }

        private sealed class Ballot
        {
            public Ballot(string requestId, HashSet<string> selection) { RequestId = requestId; Selection = selection; }
            public string RequestId { get; }
            public HashSet<string> Selection { get; }
        }
    }
}
