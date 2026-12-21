using System.Collections.Generic;

namespace Nova.Television
{
    public enum RemoteKey { None, Up, Down, Left, Right, Confirm, Back, One, Two, Three, Four }

    // Numeric values form the JNI contract with RemoteKeyPolicy.
    public enum TvRemoteCapture { None = 0, Classroom = 1, BackOnly = 2 }

    public static class TvRemoteRouting
    {
        public static TvRemoteCapture CaptureFor(RoomPhase? phase, bool showingExit)
        {
            if (!phase.HasValue) return TvRemoteCapture.None;
            if (showingExit || phase == RoomPhase.Lobby || phase == RoomPhase.Results)
                return TvRemoteCapture.BackOnly;
            return TvRemoteCapture.Classroom;
        }
    }

    // Android KeyEvent values. The Activity adapter still needs device validation.
    public sealed class RemoteKeys
    {
        private readonly HashSet<int> held = new HashSet<int>();

        public RemoteKey OnAndroidKey(int code, bool down, int repeatCount)
        {
            var key = Translate(code);
            if (key == RemoteKey.None) return key;
            if (!down)
            {
                held.Remove(code);
                return RemoteKey.None;
            }
            return held.Add(code) && repeatCount == 0 ? key : RemoteKey.None;
        }

        public void ResetOnFocusLost() => held.Clear();

        public static RemoteKey Translate(int code)
        {
            if (code >= 8 && code <= 11) return RemoteKey.One + (code - 8);
            if (code >= 145 && code <= 148) return RemoteKey.One + (code - 145);
            switch (code)
            {
                case 4: return RemoteKey.Back;
                case 19: return RemoteKey.Up;
                case 20: return RemoteKey.Down;
                case 21: return RemoteKey.Left;
                case 22: return RemoteKey.Right;
                case 23:
                case 66:
                case 160: return RemoteKey.Confirm;
                default: return RemoteKey.None;
            }
        }
    }
}
