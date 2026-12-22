using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Nova.Television
{
    public interface IPlayerLink
    {
        Task<TvSeat> JoinAsync(string code, CancellationToken stop);
        Task LeaveLobbyAsync(TvSeat seat, CancellationToken stop);
        Task SetReadyAsync(TvSeat seat, bool ready, CancellationToken stop);
        Task<PlayerFrame> SnapshotAsync(TvSeat seat, CancellationToken stop);
        Task<SubmitReceipt> SubmitAsync(TvSeat seat, BallotCommand ballot, CancellationToken stop);
        Task<byte[]> FetchImageAsync(TvSeat seat, string imageId, CancellationToken stop);
        Task<IPlayerEvents> OpenEventsAsync(TvSeat seat, CancellationToken stop);
    }

    public interface IPlayerEvents : IDisposable
    {
        Task<PlayerFrame> ReadAsync(CancellationToken stop);
    }

    public enum ConnectionProblem { None, JoinRejected, HostUnavailable, SeatExpired, Incompatible, RoomFull, RoomStarted }

    public sealed class ClassroomView
    {
        public LinkState State { get; }
        public ConnectionProblem Problem { get; }
        public PlayerFrame Frame { get; }
        public int Focus { get; }
        public bool CanAnswer { get; }
        public bool AwaitingReceipt { get; }
        public long Generation { get; }

        internal ClassroomView(TvSession session, PlayerFrame frame, ConnectionProblem problem)
        {
            State = session.State;
            Frame = frame;
            Problem = problem;
            Focus = session.Focus;
            CanAnswer = session.CanAnswer;
            AwaitingReceipt = session.HasPendingSubmission;
            Generation = session.Generation;
        }
    }

    // One instance per entry into a classroom. The game cancels and awaits RunAsync before disposing its transport.
    // State is serialized under gate; the game reads immutable view data without invoking UI on network threads.
    public sealed class ClassroomConnection
    {
        private readonly object gate = new object();
        private readonly IPlayerLink link;
        private readonly TvSession session = new TvSession();
        private readonly RemoteKeys keys = new RemoteKeys();
        private int started;
        private Attempt current;
        private TvSeat seat;
        private PlayerFrame frame;
        private ConnectionProblem problem;

        public ClassroomConnection(IPlayerLink link) => this.link = link ?? throw new ArgumentNullException(nameof(link));

        public ClassroomView View
        {
            get { lock (gate) return new ClassroomView(session, frame, problem); }
        }

        public bool IsSelected(int index) { lock (gate) return session.IsSelected(index); }

        public async Task RunAsync(string code, CancellationToken leave)
        {
            if (Interlocked.Exchange(ref started, 1) != 0)
                throw new InvalidOperationException("Start a new classroom connection after leaving.");
            try { await RunCoreAsync(code, leave).ConfigureAwait(false); }
            finally
            {
                if (leave.IsCancellationRequested)
                {
                    // The same cancellation closed this session's socket, so use a short, separate HTTP budget.
                    // In-progress seats stay reserved for reconnect even if the UI is stale.
                    if (seat != null && (frame == null || frame.Snapshot.Phase == RoomPhase.Lobby))
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                        try { await link.LeaveLobbyAsync(seat, timeout.Token).ConfigureAwait(false); }
                        catch (Exception e) when (NetworkFailure(e) || e is SerializationException)
                        { /* Offline/older hosts cannot release here; a teacher can remove a stale lobby seat. */ }
                    }
                    lock (gate) { session.End(); frame = null; problem = ConnectionProblem.None; }
                }
            }
        }

        private async Task RunCoreAsync(string code, CancellationToken leave)
        {
            try
            {
                seat = await link.JoinAsync(code, leave).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (leave.IsCancellationRequested) { return; }
            catch (HostStatusException e) when (e.StatusCode == HttpStatusCode.Unauthorized ||
                e.StatusCode == HttpStatusCode.Conflict || e.StatusCode == HttpStatusCode.BadRequest)
            { lock (gate) problem = e.JoinProblem; return; }
            catch (SerializationException) { lock (gate) problem = ConnectionProblem.Incompatible; return; }
            catch (Exception e) when (NetworkFailure(e))
            { lock (gate) problem = ConnectionProblem.HostUnavailable; return; }

            long generation;
            lock (gate) generation = session.StartSession(seat.RoomId, seat.SeatId);
            var failures = 0;
            var isRetry = false;
            while (!leave.IsCancellationRequested)
            {
                using var attempt = new Attempt(generation, leave);
                lock (gate) current = attempt;
                var terminal = false;
                try
                {
                    // Detect a stale bearer cleanly even when the runtime obscures WS handshake statuses.
                    if (isRetry) await link.SnapshotAsync(seat, attempt.Token).ConfigureAwait(false);
                    using var events = await link.OpenEventsAsync(seat, attempt.Token).ConfigureAwait(false);
                    using var first = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
                    first.CancelAfter(TimeSpan.FromSeconds(6));
                    var next = await events.ReadAsync(first.Token).ConfigureAwait(false);
                    while (next != null && !attempt.Token.IsCancellationRequested)
                    {
                        lock (gate)
                        {
                            if (session.ApplySnapshot(generation, next.Snapshot, out var retry))
                            {
                                frame = next;
                                problem = ConnectionProblem.None;
                                failures = 0;
                                if (retry != null) attempt.Ballot = SendBallotAsync(attempt, retry);
                            }
                            if (session.State == LinkState.Incompatible)
                            {
                                problem = ConnectionProblem.Incompatible;
                                terminal = true;
                            }
                        }
                        if (terminal) break;
                        if (attempt.Monitor == null) attempt.Monitor = MonitorAsync(attempt);
                        next = await events.ReadAsync(attempt.Token).ConfigureAwait(false);
                    }
                }
                catch (HostStatusException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
                {
                    lock (gate) Expire(attempt);
                    terminal = true;
                }
                catch (SerializationException)
                {
                    lock (gate) problem = ConnectionProblem.Incompatible;
                    terminal = true;
                }
                catch (Exception e) when (NetworkFailure(e)) { }
                finally
                {
                    lock (gate)
                    {
                        current = null;
                        if (!terminal) session.Disconnected(generation);
                    }
                    attempt.Stop();
                    // Worker completion cannot change state because its attempt is no longer current.
                    await Task.WhenAll(attempt.Ballot ?? Task.CompletedTask, attempt.Monitor ?? Task.CompletedTask)
                        .ConfigureAwait(false);
                }

                lock (gate)
                {
                    if (terminal || problem == ConnectionProblem.SeatExpired || leave.IsCancellationRequested)
                        return;
                    problem = ConnectionProblem.HostUnavailable;
                }
                var pauseMs = Math.Min(4000, 250 << Math.Min(failures++, 4));
                try { await Task.Delay(pauseMs, leave).ConfigureAwait(false); }
                catch (OperationCanceledException) when (leave.IsCancellationRequested) { return; }
                lock (gate) generation = session.Reconnect();
                isRetry = true;
            }
        }

        public bool OnAndroidKey(int code, bool down, int repeatCount)
        {
            lock (gate)
            {
                var key = keys.OnAndroidKey(code, down, repeatCount);
                if (session.RequestsExit(key)) return true; // caller asks whether to leave
                if (current == null || current.Token.IsCancellationRequested) return false;
                var command = session.Answer(key);
                if (command != null) current.Ballot = SendBallotAsync(current, command);
                return false;
            }
        }

        public void ResetKeys() { lock (gate) keys.ResetOnFocusLost(); }

        public async Task<bool> SetReadyAsync(bool ready, CancellationToken stop)
        {
            Attempt attempt;
            lock (gate) attempt = session.State == LinkState.Live ? current : null;
            if (attempt == null || attempt.Token.IsCancellationRequested) return false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, attempt.Token);
            try
            {
                await link.SetReadyAsync(seat, ready, linked.Token).ConfigureAwait(false);
                lock (gate) return current == attempt && !linked.IsCancellationRequested;
            }
            catch (HostStatusException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
            {
                lock (gate) Expire(attempt);
                return false;
            }
            catch (Exception e) when (NetworkFailure(e)) { return false; }
        }

        // Called by the screen for a specific view. Cancel the old screen request when it changes.
        public async Task<byte[]> LoadImageAsync(PlayerFrame expected, CancellationToken stop)
        {
            Attempt attempt;
            ImageTicket ticket;
            lock (gate)
            {
                attempt = current;
                if (attempt == null || expected == null || frame == null ||
                    expected.Snapshot.RoomId != frame.Snapshot.RoomId ||
                    expected.Snapshot.RoundId != frame.Snapshot.RoundId ||
                    expected.Snapshot.ImageId != frame.Snapshot.ImageId) return null;
                ticket = session.CaptureImage();
            }
            if (ticket == null || attempt.Token.IsCancellationRequested) return null;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, attempt.Token);
            for (var retry = 0; retry < 2; retry++)
            {
                lock (gate)
                    if (current != attempt || linked.IsCancellationRequested || !session.AcceptImage(ticket)) return null;
                try
                {
                    var bytes = await link.FetchImageAsync(seat, ticket.ImageId, linked.Token).ConfigureAwait(false);
                    lock (gate) return !linked.IsCancellationRequested && session.AcceptImage(ticket) ? bytes : null;
                }
                catch (HostStatusException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
                {
                    lock (gate) Expire(attempt);
                    return null;
                }
                catch (Exception e) when (retry == 0 && !linked.IsCancellationRequested && CanRetryImage(e))
                {
                    // A one-off timeout must not leave the illustration blank for the entire question.
                    try { await Task.Delay(250, linked.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return null; }
                }
                catch (Exception e) when (NetworkFailure(e)) { return null; }
            }
            return null;
        }

        private static bool CanRetryImage(Exception e)
        {
            if (e is HostStatusException response)
                return response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode >= 500;
            return e is HttpRequestException || e is OperationCanceledException ||
                (e is IOException && !(e is InvalidDataException));
        }

        private async Task SendBallotAsync(Attempt attempt, BallotCommand command)
        {
            try
            {
                var receipt = await link.SubmitAsync(seat, command, attempt.Token).ConfigureAwait(false);
                lock (gate)
                    if (current == attempt && !attempt.Token.IsCancellationRequested)
                        session.ApplyReceipt(attempt.Generation, command, receipt);
            }
            catch (HostStatusException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
            { lock (gate) Expire(attempt); }
            catch (Exception e) when (NetworkFailure(e) || e is SerializationException)
            {
                // On ambiguous receipt, only the fresh snapshot can decide whether to replay.
                lock (gate) if (current == attempt && session.IsPending(command)) attempt.Stop();
            }
        }

        private async Task MonitorAsync(Attempt attempt)
        {
            try
            {
                var missed = 0;
                while (!attempt.Token.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), attempt.Token).ConfigureAwait(false);
                    var authoritative = await link.SnapshotAsync(seat, attempt.Token).ConfigureAwait(false);
                    lock (gate)
                    {
                        if (current != attempt) return;
                        // Recover when HTTP works but the stream missed two consecutive probes.
                        missed = frame?.Snapshot.Revision < authoritative.Snapshot.Revision ? missed + 1 : 0;
                        if (missed >= 2) { attempt.Stop(); return; }
                    }
                }
            }
            catch (HostStatusException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
            { lock (gate) Expire(attempt); }
            catch (Exception e) when (NetworkFailure(e) || e is SerializationException)
            { lock (gate) if (current == attempt) attempt.Stop(); }
        }

        private void Expire(Attempt attempt)
        {
            if (current != attempt || !session.SeatExpired(attempt.Generation)) return;
            frame = null;
            problem = ConnectionProblem.SeatExpired;
            attempt.Stop();
        }

        private static bool NetworkFailure(Exception e) => e is OperationCanceledException || e is IOException ||
            e is WebSocketException || e is HttpRequestException || e is HostStatusException || e is InvalidDataException;

        private sealed class Attempt : IDisposable
        {
            private readonly CancellationTokenSource stop;
            internal CancellationToken Token { get; }
            internal long Generation { get; }
            internal Task Ballot { get; set; }
            internal Task Monitor { get; set; }

            internal Attempt(long generation, CancellationToken leave)
            {
                Generation = generation;
                stop = CancellationTokenSource.CreateLinkedTokenSource(leave);
                Token = stop.Token;
            }

            internal void Stop() => stop.Cancel();
            public void Dispose() => stop.Dispose();
        }
    }
}
