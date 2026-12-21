using System;
using System.Collections.Generic;
using System.Linq;

namespace Nova.Television
{
    public enum RoomPhase { Lobby, QuestionOpen, Reveal, Results }
    public enum LinkState { Idle, WaitingForSnapshot, Live, Reconnecting, SessionExpired, Incompatible }
    public enum SubmitReceipt { Accepted, Duplicate, AlreadySubmitted, Closed, Stale, Invalid }

    public sealed class TvSnapshot
    {
        public int ProtocolVersion { get; }
        public string RoomId { get; }
        public string SeatId { get; }
        public long Revision { get; }
        public RoomPhase Phase { get; }
        public string RoundId { get; }
        public bool Multiple { get; }
        public IReadOnlyList<string> ChoiceIds { get; }
        public bool Submitted { get; }
        public string ImageId { get; }

        public TvSnapshot(int protocolVersion, string roomId, string seatId, long revision, RoomPhase phase,
            string roundId = null, bool multiple = false, IEnumerable<string> choices = null,
            bool submitted = false, string imageId = null)
        {
            ProtocolVersion = protocolVersion;
            RoomId = roomId;
            SeatId = seatId;
            Revision = revision;
            Phase = phase;
            RoundId = roundId;
            Multiple = multiple;
            ChoiceIds = Array.AsReadOnly(choices?.ToArray() ?? Array.Empty<string>());
            Submitted = submitted;
            ImageId = imageId;
        }
    }

    public sealed class BallotCommand
    {
        public string RoundId { get; }
        public string RequestId { get; }
        public IReadOnlyList<string> ChoiceIds { get; }

        internal BallotCommand(string roundId, string requestId, string[] choiceIds)
        {
            RoundId = roundId;
            RequestId = requestId;
            ChoiceIds = Array.AsReadOnly(choiceIds);
        }
    }

    public sealed class ImageTicket
    {
        internal long Generation { get; }
        internal string RoomId { get; }
        internal string RoundId { get; }
        public string ImageId { get; }

        internal ImageTicket(long generation, TvSnapshot snapshot)
        {
            Generation = generation;
            RoomId = snapshot.RoomId;
            RoundId = snapshot.RoundId;
            ImageId = snapshot.ImageId;
        }
    }

    // All transitions are called on one client/UI thread. Network adapters marshal callbacks to it.
    public sealed class TvSession
    {
        private readonly Func<string> requestId;
        private readonly HashSet<int> selected = new HashSet<int>();
        private string roomId;
        private string seatId;
        private BallotCommand pending;
        private bool locked;
        public TvSnapshot Current { get; private set; }
        public LinkState State { get; private set; }
        public long Generation { get; private set; }
        public int Focus { get; private set; }
        public bool HasPendingSubmission => pending != null;
        internal bool IsPending(BallotCommand command) => ReferenceEquals(command, pending);
        public bool CanAnswer => State == LinkState.Live && Current?.Phase == RoomPhase.QuestionOpen &&
            !Current.Submitted && !locked && pending == null;

        public TvSession(Func<string> requestId = null)
        {
            this.requestId = requestId ?? (() => Guid.NewGuid().ToString("N"));
        }

        public long StartSession(string newRoomId, string newSeatId)
        {
            if (string.IsNullOrWhiteSpace(newRoomId) || string.IsNullOrWhiteSpace(newSeatId))
                throw new ArgumentException("Room and seat identity are required.");
            roomId = newRoomId;
            seatId = newSeatId;
            Current = null;
            ResetRound();
            return BeginWait();
        }

        internal void End()
        {
            Generation++;
            State = LinkState.Idle;
            Current = null;
            ResetRound();
        }

        public bool Disconnected(long generation)
        {
            if (generation != Generation || (State != LinkState.Live && State != LinkState.WaitingForSnapshot))
                return false;
            Generation++;
            State = LinkState.Reconnecting;
            return true;
        }

        public long Reconnect()
        {
            if (State != LinkState.Reconnecting) throw new InvalidOperationException("Not reconnecting.");
            return BeginWait();
        }

        public bool SeatExpired(long generation)
        {
            if (generation != Generation || (State != LinkState.WaitingForSnapshot && State != LinkState.Live))
                return false;
            Generation++;
            State = LinkState.SessionExpired;
            Current = null;
            ResetRound();
            return true;
        }

        public bool ApplySnapshot(long generation, TvSnapshot next, out BallotCommand retry)
        {
            retry = null;
            if (generation != Generation || (State != LinkState.WaitingForSnapshot && State != LinkState.Live) ||
                next == null || roomId != next.RoomId || seatId != next.SeatId) return false;
            if (next.ProtocolVersion != 1)
            {
                State = LinkState.Incompatible;
                return false;
            }
            bool fresh = State == LinkState.WaitingForSnapshot;
            if (next.Revision < 0 || (Current != null && (next.Revision < Current.Revision ||
                (next.Revision == Current.Revision && !fresh)))) return false;
            if (next.Phase == RoomPhase.QuestionOpen &&
                (string.IsNullOrWhiteSpace(next.RoundId) || next.ChoiceIds.Count < 2 || next.ChoiceIds.Count > 4 ||
                next.ChoiceIds.Any(string.IsNullOrWhiteSpace) ||
                next.ChoiceIds.Distinct(StringComparer.Ordinal).Count() != next.ChoiceIds.Count)) return false;
            if (Current?.RoundId != next.RoundId || next.Phase != RoomPhase.QuestionOpen)
                ResetRound();
            if (next.Submitted)
            {
                locked = true;
                pending = null;
            }
            Current = next;
            State = LinkState.Live;
            if (fresh && next.Phase == RoomPhase.QuestionOpen && !next.Submitted)
                retry = pending;
            return true;
        }

        public BallotCommand Answer(RemoteKey key)
        {
            if (!CanAnswer) return null;
            var count = Current.ChoiceIds.Count;
            var lastFocus = Current.Multiple ? count : count - 1;
            if (key == RemoteKey.Left || key == RemoteKey.Up)
                Focus = Math.Max(0, Focus - 1);
            else if (key == RemoteKey.Right || key == RemoteKey.Down)
                Focus = Math.Min(lastFocus, Focus + 1);
            else if (key >= RemoteKey.One && key <= RemoteKey.Four)
            {
                var choice = key - RemoteKey.One;
                if (choice >= count) return null;
                if (!Current.Multiple) return Issue(new[] { choice });
                Toggle(choice);
                Focus = count; // A following OK goes directly to submit.
            }
            else if (key == RemoteKey.Confirm)
            {
                if (!Current.Multiple) return Issue(new[] { Focus });
                if (Focus < count) Toggle(Focus);
                else if (selected.Count > 0) return Issue(selected.OrderBy(x => x));
            }
            return null;
        }

        // UI shows a leave prompt; nothing disconnects or discards a ballot at key-down.
        public bool RequestsExit(RemoteKey key) => key == RemoteKey.Back && State != LinkState.Idle;

        public bool IsSelected(int choiceIndex) => selected.Contains(choiceIndex);

        public bool ApplyReceipt(long generation, BallotCommand command, SubmitReceipt receipt)
        {
            if (generation != Generation || State != LinkState.Live || command == null ||
                !ReferenceEquals(command, pending)) return false;
            pending = null;
            locked = receipt != SubmitReceipt.Invalid;
            return true;
        }

        public ImageTicket CaptureImage() => State == LinkState.Live &&
            (Current?.Phase == RoomPhase.QuestionOpen || Current?.Phase == RoomPhase.Reveal) &&
            !string.IsNullOrWhiteSpace(Current.ImageId) ? new ImageTicket(Generation, Current) : null;

        public bool AcceptImage(ImageTicket ticket) => ticket != null && State == LinkState.Live &&
            (Current?.Phase == RoomPhase.QuestionOpen || Current?.Phase == RoomPhase.Reveal) &&
            ticket.Generation == Generation && ticket.RoomId == Current.RoomId &&
            ticket.RoundId == Current.RoundId && ticket.ImageId == Current.ImageId;

        private long BeginWait()
        {
            State = LinkState.WaitingForSnapshot;
            return ++Generation;
        }

        private void ResetRound()
        {
            Focus = 0;
            selected.Clear();
            pending = null;
            locked = false;
        }

        private void Toggle(int index)
        {
            if (!selected.Add(index)) selected.Remove(index);
        }

        private BallotCommand Issue(IEnumerable<int> indexes) =>
            pending = new BallotCommand(Current.RoundId, requestId(), indexes.Select(i => Current.ChoiceIds[i]).ToArray());
    }
}
