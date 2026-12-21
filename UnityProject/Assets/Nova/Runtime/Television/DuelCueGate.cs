namespace Nova.Television
{
    // Display an effect only when a live open round becomes revealed in this connection.
    // The snapshot itself always remains the source for labels and gauges.
    public sealed class DuelCueGate
    {
        private TvSnapshot last;
        private long generation;

        public StageCue Observe(PlayerFrame frame, long connectionGeneration, bool live)
        {
            if (!live || frame == null)
            {
                last = null;
                return StageCue.None;
            }

            var current = frame.Snapshot;
            var previous = last;
            bool sameConnection = generation == connectionGeneration && previous != null &&
                previous.RoomId == current.RoomId && previous.SeatId == current.SeatId;
            if (sameConnection && current.Revision <= previous.Revision)
                return StageCue.None;

            last = current;
            generation = connectionGeneration;
            return sameConnection && current.RoundId != null && previous.RoundId == current.RoundId &&
                previous.Phase == RoomPhase.QuestionOpen && current.Phase == RoomPhase.Reveal
                ? frame.Cue : StageCue.None;
        }
    }
}
