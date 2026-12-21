using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;

namespace Nova.Television
{
    public sealed class TvThemeSettings
    {
        public const string ClassroomModeId = "classroom-duel";
        public static TvThemeSettings Default { get; } = new TvThemeSettings("星穹对决  NOVA", new TvThemeWire
        {
            ThemeId = "nova-pilot", TitleSafePercent = 85, Ink = "ECF4FF", Backdrop = "0B1627",
            Panel = "192B41", Focus = "1F6075", Selected = "147059"
        });
        public string ThemeId { get; }
        public string DisplayName { get; }
        public int TitleSafePercent { get; }
        public uint Ink { get; }
        public uint Backdrop { get; }
        public uint Panel { get; }
        public uint Focus { get; }
        public uint Selected { get; }

        private TvThemeSettings(string name, TvThemeWire palette)
        {
            ThemeId = palette.ThemeId;
            DisplayName = name;
            TitleSafePercent = palette.TitleSafePercent;
            Ink = Rgb(palette.Ink);
            Backdrop = Rgb(palette.Backdrop);
            Panel = Rgb(palette.Panel);
            Focus = Rgb(palette.Focus);
            Selected = Rgb(palette.Selected);
        }

        // Returns false only for a missing or invalid catalog. An unknown override uses the mode's default.
        public static bool TryLoad(byte[] palettes, byte[] modes, string modeId, string preferredThemeId,
            out TvThemeSettings settings)
        {
            settings = Default;
            if (!ValidBuffer(palettes) || !ValidBuffer(modes) || !ValidId(modeId)) return false;
            try
            {
                using var paletteStream = new MemoryStream(palettes, writable: false);
                using var modeStream = new MemoryStream(modes, writable: false);
                var paletteRows = WireJson.Read<TvThemeWire[]>(paletteStream);
                var modeRows = WireJson.Read<TvModeWire[]>(modeStream);
                if (paletteRows.Length == 0 || paletteRows.Length > 32 || modeRows.Length == 0 || modeRows.Length > 32)
                    return false;

                var byId = new Dictionary<string, TvThemeWire>(System.StringComparer.Ordinal);
                foreach (var palette in paletteRows)
                {
                    if (palette == null || !ValidId(palette.ThemeId) || byId.ContainsKey(palette.ThemeId) ||
                        palette.TitleSafePercent < 75 || palette.TitleSafePercent > 95 || !ValidPalette(palette))
                        return false;
                    byId.Add(palette.ThemeId, palette);
                }

                var seenModes = new HashSet<string>(System.StringComparer.Ordinal);
                TvModeWire chosen = null;
                foreach (var mode in modeRows)
                {
                    if (mode == null || !ValidId(mode.ModeId) || !seenModes.Add(mode.ModeId) ||
                        string.IsNullOrWhiteSpace(mode.DisplayName) || mode.DisplayName.Length > 64 ||
                        !ValidId(mode.DefaultThemeId) || !ValidId(mode.AlternateThemeId) ||
                        !byId.ContainsKey(mode.DefaultThemeId) || !byId.ContainsKey(mode.AlternateThemeId) ||
                        mode.DefaultThemeId == mode.AlternateThemeId)
                        return false;
                    if (mode.ModeId == modeId) chosen = mode;
                }
                if (chosen == null) return false;
                var id = preferredThemeId == chosen.AlternateThemeId ? chosen.AlternateThemeId : chosen.DefaultThemeId;
                settings = new TvThemeSettings(chosen.DisplayName, byId[id]);
                return true;
            }
            catch (SerializationException) { return false; }
        }

        private static bool ValidBuffer(byte[] data) => data != null && data.Length > 0 && data.Length <= 16384;

        private static bool ValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
            bool afterDash = true;
            foreach (char c in id)
            {
                if (c >= 'a' && c <= 'z' || c >= '0' && c <= '9') afterDash = false;
                else if (c == '-' && !afterDash) afterDash = true;
                else return false;
            }
            return !afterDash;
        }

        private static bool ValidPalette(TvThemeWire row)
        {
            var colors = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var color in new[] { row.Ink, row.Backdrop, row.Panel, row.Focus, row.Selected })
            {
                if (color == null || color.Length != 6 || !colors.Add(color)) return false;
                foreach (char c in color)
                    if (!(c >= '0' && c <= '9' || c >= 'A' && c <= 'F')) return false;
            }
            return true;
        }

        private static uint Rgb(string hex) => uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    [DataContract] internal sealed class TvModeWire
    {
        [DataMember(Name = "modeId", IsRequired = true)] public string ModeId { get; set; }
        [DataMember(Name = "displayName", IsRequired = true)] public string DisplayName { get; set; }
        [DataMember(Name = "defaultThemeId", IsRequired = true)] public string DefaultThemeId { get; set; }
        [DataMember(Name = "alternateThemeId", IsRequired = true)] public string AlternateThemeId { get; set; }
    }

    [DataContract] internal sealed class TvThemeWire
    {
        [DataMember(Name = "themeId", IsRequired = true)] public string ThemeId { get; set; }
        [DataMember(Name = "titleSafePercent", IsRequired = true)] public int TitleSafePercent { get; set; }
        [DataMember(Name = "ink", IsRequired = true)] public string Ink { get; set; }
        [DataMember(Name = "backdrop", IsRequired = true)] public string Backdrop { get; set; }
        [DataMember(Name = "panel", IsRequired = true)] public string Panel { get; set; }
        [DataMember(Name = "focus", IsRequired = true)] public string Focus { get; set; }
        [DataMember(Name = "selected", IsRequired = true)] public string Selected { get; set; }
    }
}
