using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace Nova.Television
{
    public sealed class TvSeat
    {
        public string RoomId { get; }
        public string SeatId { get; }
        internal string Credential { get; }

        internal TvSeat(string roomId, string seatId, string credential)
        {
            RoomId = roomId;
            SeatId = seatId;
            Credential = credential;
        }
    }

    public enum StageCue { None, Hit, Ultimate, Miss, Unanswered }

    public sealed class PlayerFrame
    {
        public TvSnapshot Snapshot { get; }
        public bool Ready { get; }
        public string Prompt { get; }
        public System.Collections.Generic.IReadOnlyList<string> ChoiceLabels { get; }
        public int? Score { get; }
        public int TotalScore { get; }
        public int QuestionNumber { get; }
        public int QuestionCount { get; }
        public long RemainingMs { get; }
        public int Charge { get; }
        public int Streak { get; }
        public StageCue Cue { get; }
        public bool HasStage { get; }
        public int? TugPosition { get; }
        public bool HasReview { get; }
        public System.Collections.Generic.IReadOnlyList<string> CorrectChoiceIds { get; } = Array.Empty<string>();
        public System.Collections.Generic.IReadOnlyList<string> SubmittedChoiceIds { get; } = Array.Empty<string>();

        internal PlayerFrame(WireSnapshot q)
        {
            var phase = RoomPhase.Lobby;
            if (q.Phase == "question-open") phase = RoomPhase.QuestionOpen;
            else if (q.Phase == "reveal") phase = RoomPhase.Reveal;
            else if (q.Phase == "results") phase = RoomPhase.Results;
            else if (q.Phase != "lobby") throw new SerializationException("Unknown room phase.");
            var choices = q.Question?.Choices ?? Array.Empty<WireChoice>();
            if (choices.Any(c => c == null)) throw new SerializationException("Invalid choice.");
            Snapshot = new TvSnapshot(q.Version, q.RoomId, q.SeatId, q.Revision, phase,
                q.RoundId, q.Question?.Multiple ?? false, choices.Select(c => c.Id), q.Submitted, q.ImageId);
            ChoiceLabels = Array.AsReadOnly(choices.Select(c => c.Text).ToArray());
            Ready = q.Ready;
            Prompt = q.Question?.Prompt;
            TotalScore = q.TotalScore;
            Score = q.Score;
            QuestionNumber = q.QuestionNumber;
            QuestionCount = q.QuestionCount;
            RemainingMs = q.RemainingMs;
            if (phase == RoomPhase.Reveal && q.Review != null)
            {
                var ids = choices.Select(c => c.Id).ToArray();
                if (ValidReviewIds(q.Review.CorrectChoiceIds, ids) && q.Review.CorrectChoiceIds.Length > 0 &&
                    ValidReviewIds(q.Review.SubmittedChoiceIds, ids) &&
                    (q.Question.Multiple || q.Review.CorrectChoiceIds.Length == 1 && q.Review.SubmittedChoiceIds.Length <= 1) &&
                    (q.Submitted == (q.Review.SubmittedChoiceIds.Length > 0)))
                {
                    CorrectChoiceIds = Array.AsReadOnly(q.Review.CorrectChoiceIds);
                    SubmittedChoiceIds = Array.AsReadOnly(q.Review.SubmittedChoiceIds);
                    HasReview = true;
                }
            }
            if (q.Stage?.Kind == "tug")
            {
                if (q.Stage.Position.HasValue && q.Stage.Position.Value >= -5 && q.Stage.Position.Value <= 5)
                    TugPosition = q.Stage.Position.Value;
            }
            else if (q.Stage != null && string.IsNullOrEmpty(q.Stage.Kind) && q.Stage.Charge >= 0 && q.Stage.Charge <= 2 && q.Stage.Streak >= 0)
            {
                HasStage = true;
                Charge = q.Stage.Charge;
                Streak = q.Stage.Streak;
                if (phase == RoomPhase.Reveal)
                {
                    switch (q.Stage.Cue)
                    {
                        case "hit": Cue = StageCue.Hit; break;
                        case "ultimate": Cue = StageCue.Ultimate; break;
                        case "miss": Cue = StageCue.Miss; break;
                        case "unanswered": Cue = StageCue.Unanswered; break;
                    }
                }
            }
        }

        private static bool ValidReviewIds(string[] values, string[] choices) =>
            values != null && values.Length <= choices.Length &&
            values.All(id => id != null && choices.Contains(id, StringComparer.Ordinal)) &&
            values.Distinct(StringComparer.Ordinal).Count() == values.Length;
    }

    internal static class WireJson
    {
        internal static T Read<T>(Stream json)
        {
            return (T)(new DataContractJsonSerializer(typeof(T)).ReadObject(json)
                ?? throw new SerializationException("Missing JSON object."));
        }

        internal static byte[] Write<T>(T value)
        {
            using var bytes = new MemoryStream();
            new DataContractJsonSerializer(typeof(T)).WriteObject(bytes, value);
            return bytes.ToArray();
        }
    }

    [DataContract] internal sealed class WireHostError
    {
        [DataMember(Name = "error", IsRequired = true)] public string Error { get; set; }
    }

    [DataContract] internal sealed class WireJoinRequest
    {
        [DataMember(Name = "code")] public string Code { get; set; }
    }
    [DataContract] internal sealed class WireReady
    {
        [DataMember(Name = "ready")] public bool Ready { get; set; }
    }
    [DataContract] internal sealed class WireSubmit
    {
        [DataMember(Name = "roundId")] public string RoundId { get; set; }
        [DataMember(Name = "requestId")] public string RequestId { get; set; }
        [DataMember(Name = "choiceIds")] public string[] ChoiceIds { get; set; }
    }
    [DataContract] internal sealed class WireReceipt
    {
        [DataMember(Name = "receipt", IsRequired = true)] public string Receipt { get; set; }
    }
    [DataContract] internal sealed class WireJoin
    {
        [DataMember(Name = "protocolVersion", IsRequired = true)] public int Version { get; set; }
        [DataMember(Name = "roomId", IsRequired = true)] public string RoomId { get; set; }
        [DataMember(Name = "seatId", IsRequired = true)] public string SeatId { get; set; }
        [DataMember(Name = "credential", IsRequired = true)] public string Credential { get; set; }
    }
    [DataContract] internal sealed class WireSnapshot
    {
        [DataMember(Name = "protocolVersion", IsRequired = true)] public int Version { get; set; }
        [DataMember(Name = "revision", IsRequired = true)] public long Revision { get; set; }
        [DataMember(Name = "phase", IsRequired = true)] public string Phase { get; set; }
        [DataMember(Name = "roomId", IsRequired = true)] public string RoomId { get; set; }
        [DataMember(Name = "seatId", IsRequired = true)] public string SeatId { get; set; }
        [DataMember(Name = "roundId")] public string RoundId { get; set; }
        [DataMember(Name = "question")] public WireQuestion Question { get; set; }
        [DataMember(Name = "ready")] public bool Ready { get; set; }
        [DataMember(Name = "submitted")] public bool Submitted { get; set; }
        [DataMember(Name = "imageId")] public string ImageId { get; set; }
        [DataMember(Name = "score")] public int? Score { get; set; }
        [DataMember(Name = "totalScore")] public int TotalScore { get; set; }
        [DataMember(Name = "questionNumber")] public int QuestionNumber { get; set; }
        [DataMember(Name = "questionCount")] public int QuestionCount { get; set; }
        [DataMember(Name = "remainingMs")] public long RemainingMs { get; set; }
        [DataMember(Name = "stage")] public WireStage Stage { get; set; }
        [DataMember(Name = "review")] public WireReview Review { get; set; }
    }
    [DataContract] internal sealed class WireReview
    {
        [DataMember(Name = "correctChoiceIds")] public string[] CorrectChoiceIds { get; set; }
        [DataMember(Name = "submittedChoiceIds")] public string[] SubmittedChoiceIds { get; set; }
    }
    [DataContract] internal sealed class WireStage
    {
        [DataMember(Name = "kind")] public string Kind { get; set; }
        [DataMember(Name = "position")] public int? Position { get; set; }
        [DataMember(Name = "charge")] public int Charge { get; set; }
        [DataMember(Name = "streak")] public int Streak { get; set; }
        [DataMember(Name = "cue")] public string Cue { get; set; }
    }
    [DataContract] internal sealed class WireQuestion
    {
        [DataMember(Name = "prompt", IsRequired = true)] public string Prompt { get; set; }
        [DataMember(Name = "multiple")] public bool Multiple { get; set; }
        [DataMember(Name = "choices", IsRequired = true)] public WireChoice[] Choices { get; set; }
    }
    [DataContract] internal sealed class WireChoice
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "text", IsRequired = true)] public string Text { get; set; }
    }
}
