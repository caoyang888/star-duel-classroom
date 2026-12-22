using System.Text.Json;

namespace Nova.Host.Stage;

// Only finalized classroom results cross this boundary. No answers, credentials, timers or input ports.
internal readonly record struct RevealedSeat(string SeatId, bool Submitted, int Points)
{
    internal bool Correct => Points > 0;
}

internal interface IClassroomStage
{
    void OnRoundRevealed(IReadOnlyList<RevealedSeat> seats);
    object Snapshot(string seatId, bool showingReveal);
}

// Room mutations and projections are serialized by LocalRoom. A failed stage is retired for
// the remainder of the room so that partially updated effects are never reused.
internal sealed class StageBoundary(IClassroomStage initial)
{
    private IClassroomStage current = initial;

    internal void OnRoundRevealed(IReadOnlyList<RevealedSeat> seats)
    {
        try { current?.OnRoundRevealed(seats); }
        catch (Exception error) when (error is not OutOfMemoryException) { Disable("reveal", error); }
    }

    internal JsonElement? Snapshot(string seatId, bool showingReveal)
    {
        try
        {
            var stage = current?.Snapshot(seatId, showingReveal);
            // Materialize the optional payload inside the guard, not later when ASP.NET writes the answer.
            return stage == null ? null : JsonSerializer.SerializeToElement(stage, JsonSerializerOptions.Web);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Disable("snapshot", error);
            return null;
        }
    }

    private void Disable(string operation, Exception error)
    {
        current = null;
        // Do not copy stage-controlled exception messages or seat information into the teacher log.
        try { Console.Error.WriteLine($"[NOVA] Optional stage disabled for this room ({operation}: {error.GetType().Name})."); }
        catch (IOException) { } // A broken diagnostic sink must not fail the classroom either.
    }
}

internal static class ClassroomStage
{
    internal static IClassroomStage Create(string configured) => configured switch
    {
        null or "" or "classic" => new ClassicStage(),
        "none" => new NoStage(),
        "tug" => new TugStage(),
        _ => throw new ArgumentException("NOVA_STAGE_MODE: expected classic, tug, or none.")
    };

    private sealed class NoStage : IClassroomStage
    {
        public void OnRoundRevealed(IReadOnlyList<RevealedSeat> seats) { }
        public object Snapshot(string seatId, bool showingReveal) => null;
    }

    private sealed class ClassicStage : IClassroomStage
    {
        private readonly Dictionary<string, ChargeState> states = new(StringComparer.Ordinal);
        public void OnRoundRevealed(IReadOnlyList<RevealedSeat> seats)
        {
            foreach (var seat in seats)
            {
                if (!states.TryGetValue(seat.SeatId, out var state))
                {
                    state = new ChargeState();
                    states.Add(seat.SeatId, state);
                }
                if (!seat.Submitted) state.Cue = "unanswered";
                else if (!seat.Correct)
                {
                    state.Streak = 0;
                    state.Cue = "miss";
                }
                else
                {
                    state.Charge = (state.Charge + 1) % 3;
                    state.Streak++;
                    state.Cue = state.Charge == 0 ? "ultimate" : "hit";
                }
            }
        }

        public object Snapshot(string seatId, bool showingReveal)
        {
            states.TryGetValue(seatId, out var state);
            // Preserve the legacy classic snapshot for existing clients.
            return new { charge = state?.Charge ?? 0, streak = state?.Streak ?? 0, cue = showingReveal ? state?.Cue : null };
        }

        private sealed class ChargeState
        {
            internal int Charge;
            internal int Streak;
            internal string Cue;
        }
    }

    private sealed class TugStage : IClassroomStage
    {
        private int position;
        public void OnRoundRevealed(IReadOnlyList<RevealedSeat> seats)
        {
            // Open freezes seats. Split the original seat order into alternating teams at every reveal.
            var ordered = seats.OrderBy(s => s.SeatId.Length).ThenBy(s => s.SeatId, StringComparer.Ordinal);
            int left = 0, right = 0, totalLeft = 0, totalRight = 0;
            bool toLeft = true;
            foreach (var seat in ordered)
            {
                if (toLeft) { totalLeft++; if (seat.Correct) left++; }
                else { totalRight++; if (seat.Correct) right++; }
                toLeft = !toLeft;
            }
            if (totalLeft == 0 || totalRight == 0) return;
            // Compare correct ratios, not raw counts (friendlier for an odd class size).
            position = Math.Clamp(position + Math.Sign(right * totalLeft - left * totalRight), -5, 5);
        }

        public object Snapshot(string seatId, bool showingReveal) => new { kind = "tug", position };
    }
}
