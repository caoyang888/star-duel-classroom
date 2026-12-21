using System.Globalization;

namespace Nova.Television
{
    public static class NativeRemoteFrame
    {
        public static bool TryRead(string wire, long expectedEpoch, out int code, out bool down, out bool reset)
        {
            code = 0;
            down = reset = false;
            if (wire == null || wire.Length > 32) return false;
            var parts = wire.Split(':');
            if (parts.Length < 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var epoch) ||
                epoch != expectedEpoch) return false;
            if (parts.Length == 2 && parts[1] == "reset") { reset = true; return true; }
            if (parts.Length != 3 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out code) ||
                RemoteKeys.Translate(code) == RemoteKey.None || (parts[2] != "1" && parts[2] != "0")) return false;
            down = parts[2] == "1";
            return true;
        }
    }
}
