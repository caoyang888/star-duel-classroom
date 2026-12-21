using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Nova.Rules;

internal sealed record Lesson(int SchemaVersion, string Scope, LessonQuestion[] Questions,
    Dictionary<string, LessonImage> Images)
{
    internal static Lesson Load(string path)
    {
        if (!path.EndsWith(".lesson.host.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a *.lesson.host.json created by the teacher import tool.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > 128L * 1024 * 1024)
            throw new InvalidDataException("Host lesson exceeds 128 MiB.");
        var lesson = JsonSerializer.Deserialize<Lesson>(input, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (lesson?.SchemaVersion != 1 || lesson.Scope != "host-only" ||
            lesson.Questions is not { Length: > 0 and <= 10_000 } ||
            lesson.Questions.Any(q => q == null) ||
            lesson.Questions.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != lesson.Questions.Length)
            throw new InvalidDataException("Unsupported, empty or duplicate-ID host lesson.");
        var images = lesson.Images ?? new Dictionary<string, LessonImage>(StringComparer.Ordinal);
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var q in lesson.Questions)
        {
            q.CreateRound(new[] { "validation" }, 0, 1, 1);
            if (q.ImageId != null && (!images.TryGetValue(q.ImageId, out var image) || image == null))
                throw new InvalidDataException("Host lesson is missing a referenced question image.");
            if (q.ImageId != null) referenced.Add(q.ImageId);
        }
        if (images.Count != referenced.Count)
            throw new InvalidDataException("Host lesson contains an unreferenced question image.");
        foreach (var id in referenced)
            images[id].Validate(id);
        return lesson with { Images = images };
    }
}

internal sealed record LessonQuestion(string Id, string Prompt, bool Multiple, Choice[] Choices, string[] CorrectChoiceIds,
    string ImageId)
{
    internal QuizRound CreateRound(IEnumerable<string> seatIds, long start, long duration, int points) =>
        new(Id, Prompt, Choices, Multiple, CorrectChoiceIds, seatIds, start, duration, points);
}

internal sealed record LessonImage(string MimeType, byte[] Base64)
{
    internal byte[] Bytes => Base64;

    internal void Validate(string id)
    {
        var png = Base64.AsSpan();
        if (MimeType != "image/png" || png.Length is < 33 or > (8 * 1024 * 1024) ||
            !png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadUInt32BigEndian(png[8..12]) != 13 || !png[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Invalid host lesson PNG; reimport the teacher export.");
        var width = BinaryPrimitives.ReadUInt32BigEndian(png[16..20]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(png[20..24]);
        if (width == 0 || height == 0 || (ulong)width * height > 12_000_000 ||
            !string.Equals(id, "image-" + Convert.ToHexStringLower(SHA256.HashData(png)), StringComparison.Ordinal))
            throw new InvalidDataException("Host lesson PNG size or ID does not match.");
    }
}
