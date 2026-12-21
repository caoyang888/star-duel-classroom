using System.IO;
using System.Runtime.Serialization;

namespace Nova.Television
{
    public sealed class TvThemeSettings
    {
        public static TvThemeSettings Default { get; } = new TvThemeSettings("nova-pilot", "星穹对决  NOVA", 85);
        public string ThemeId { get; }
        public string DisplayName { get; }
        public int TitleSafePercent { get; }

        private TvThemeSettings(string themeId, string displayName, int titleSafePercent)
        {
            ThemeId = themeId;
            DisplayName = displayName;
            TitleSafePercent = titleSafePercent;
        }

        public static bool TryLoad(byte[] json, out TvThemeSettings settings)
        {
            settings = Default;
            if (json == null || json.Length == 0 || json.Length > 16384) return false;
            try
            {
                using var stream = new MemoryStream(json, writable: false);
                var rows = WireJson.Read<TvThemeWire[]>(stream);
                if (rows.Length != 1 || rows[0] == null || rows[0].ModeId != "classroom-duel" ||
                    string.IsNullOrWhiteSpace(rows[0].ThemeId) || rows[0].ThemeId.Length > 64 ||
                    string.IsNullOrWhiteSpace(rows[0].DisplayName) || rows[0].DisplayName.Length > 64 ||
                    rows[0].TitleSafePercent < 75 || rows[0].TitleSafePercent > 95) return false;
                settings = new TvThemeSettings(rows[0].ThemeId, rows[0].DisplayName, rows[0].TitleSafePercent);
                return true;
            }
            catch (SerializationException) { return false; }
        }
    }

    [DataContract] internal sealed class TvThemeWire
    {
        [DataMember(Name = "modeId", IsRequired = true)] public string ModeId { get; set; }
        [DataMember(Name = "themeId", IsRequired = true)] public string ThemeId { get; set; }
        [DataMember(Name = "displayName", IsRequired = true)] public string DisplayName { get; set; }
        [DataMember(Name = "titleSafePercent", IsRequired = true)] public int TitleSafePercent { get; set; }
    }
}
