using System.Text.Json;
using nova;

internal sealed record ClassroomSettings(int CorrectPoints, int MinSeats, int MaxSeats, int DefaultRoundSeconds)
{
    internal const string Table = "classroom_tbhostrules";
    internal static ClassroomSettings Load(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 16384) throw new InvalidDataException("Classroom table exceeds its size limit.");
        using var doc = JsonDocument.Parse(stream);
        var rules = new HostTables(name => name == Table ? doc.RootElement :
            throw new InvalidDataException("Unknown host settings table.")).TbHostRules;
        if (rules.ModeId != "classroom-duel" || rules.CorrectPoints is < 1 or > 100 ||
            rules.MinSeats is < 2 or > 12 || rules.MaxSeats < rules.MinSeats || rules.MaxSeats > 12 ||
            rules.DefaultRoundSeconds is < 5 or > 180)
            throw new InvalidDataException("Invalid classroom table settings.");
        return new(rules.CorrectPoints, rules.MinSeats, rules.MaxSeats, rules.DefaultRoundSeconds);
    }
}
