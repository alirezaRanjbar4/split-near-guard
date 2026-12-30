using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SplitNearGuard;

public sealed record Match(string TrainId, string ValidationId, double Jaccard);
public sealed record Result(int SchemaVersion, string TrainSha256, string ValidationSha256, int TrainRows, int ValidationRows, double Threshold, int ShingleWidth, long PairsExamined, long MatchingPairs, bool MatchesTruncated, IReadOnlyList<Match> Matches);

public static class App
{
    private sealed record Row(string Id, HashSet<string> Shingles);
    private sealed record Input(string Hash, IReadOnlyList<Row> Rows);

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["--help"] or ["-h"]) { output.WriteLine("split-near-guard TRAIN.jsonl VALIDATION.jsonl [--threshold 0..1] [--shingle-width 1..10] [--max-matches 0..1000]\n0: no matches; 1: matches; 2: invalid input. Offline word-shingle Jaccard; not semantic similarity."); return 0; }
        if (args is ["--version"]) { output.WriteLine(typeof(App).Assembly.GetName().Version?.ToString(3) ?? "unknown"); return 0; }
        try
        {
            if (args.Length < 2 || args.Length > 8 || args.Length % 2 != 0 || args[0].StartsWith('-') || args[1].StartsWith('-')) throw new InvalidDataException("Expected TRAIN.jsonl VALIDATION.jsonl [--threshold 0..1] [--shingle-width 1..10] [--max-matches 0..1000].");
            double threshold = 0.8;
            int width = 3;
            int maxMatches = 1000;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 2; i < args.Length; i += 2)
            {
                if (!seen.Add(args[i])) throw new InvalidDataException("Options must not be repeated.");
                if (args[i] == "--threshold") { if (!double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out threshold) || !double.IsFinite(threshold) || threshold is < 0 or > 1) throw new InvalidDataException("Threshold must be finite and between 0 and 1."); }
                else if (args[i] == "--shingle-width") { if (!int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out width) || width is < 1 or > 10) throw new InvalidDataException("Shingle width must be an integer from 1 to 10."); }
                else if (args[i] == "--max-matches")
                {
                    if (!int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out maxMatches) || maxMatches is < 0 or > 1000)
                        throw new InvalidDataException("Max matches must be an integer from 0 to 1000.");
                }
                else throw new InvalidDataException("Unknown option.");
            }
            var result = Compare(args[0], args[1], threshold, width, maxMatches);
            output.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true }));
            return result.MatchingPairs > 0 ? 1 : 0;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or DecoderFallbackException or ArgumentException or InvalidOperationException)
        {
            error.WriteLine("Invalid input or unreadable file: " + (e is InvalidDataException ? e.Message : "check JSONL, UTF-8 and file permissions."));
            return 2;
        }
    }

    public static Result Compare(string trainPath, string validationPath, double threshold, int shingleWidth = 3) =>
        Compare(trainPath, validationPath, threshold, shingleWidth, 1000);

    private static Result Compare(string trainPath, string validationPath, double threshold, int shingleWidth, int maxMatches)
    {
        if (!double.IsFinite(threshold) || threshold is < 0 or > 1) throw new InvalidDataException("Threshold must be between 0 and 1.");
        if (shingleWidth is < 1 or > 10) throw new InvalidDataException("Shingle width must be between 1 and 10.");
        var train = Read(trainPath, shingleWidth);
        var validation = Read(validationPath, shingleWidth);
        var matches = new List<Match>();
        long count = 0;
        foreach (var left in train.Rows)
            foreach (var right in validation.Rows)
            {
                // At zero every pair qualifies, so no score is needed once details are full.
                if (threshold == 0 && matches.Count == maxMatches)
                {
                    count++;
                    continue;
                }

                var smaller = left.Shingles;
                var larger = right.Shingles;
                if (smaller.Count > larger.Count) (smaller, larger) = (larger, smaller);

                // Even a full subset cannot score above this ratio. Equality must still match.
                if ((double)smaller.Count / larger.Count < threshold) continue;

                var intersection = 0;
                foreach (var shingle in smaller)
                    if (larger.Contains(shingle)) intersection++;

                var score = (double)intersection / (smaller.Count + larger.Count - intersection);
                if (score < threshold) continue;
                count++;
                if (matches.Count < maxMatches) matches.Add(new(left.Id, right.Id, score));
            }
        return new(1, train.Hash, validation.Hash, train.Rows.Count, validation.Rows.Count, threshold, shingleWidth, (long)train.Rows.Count * validation.Rows.Count, count, count > matches.Count, matches);
    }

    private static Input Read(string path, int width)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        const int maxBytes = 4 * 1024 * 1024;
        if (file.Length > maxBytes) throw new InvalidDataException("Input exceeds 4 MiB.");
        using var buffer = new MemoryStream();
        var block = new byte[8192]; int read;
        while ((read = file.Read(block)) > 0) { if (buffer.Length + read > maxBytes) throw new InvalidDataException("Input exceeds 4 MiB."); buffer.Write(block, 0, read); }
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var text = new UTF8Encoding(false, true).GetString(bytes);
        if (text.StartsWith('\uFEFF')) text = text[1..];
        using var reader = new StringReader(text);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Row>(); string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (rows.Count >= 500 || line.Length > 16384) throw new InvalidDataException("Input exceeds row or line limit.");
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 4 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Each line must be an object.");
            var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var f in doc.RootElement.EnumerateObject())
                if (f.Name is not ("id" or "text") || !fields.TryAdd(f.Name, f.Value)) throw new InvalidDataException("Unknown or duplicate field.");
            if (!fields.TryGetValue("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 128 } name || string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || !ids.Add(name)) throw new InvalidDataException("IDs must be unique nonblank strings of at most 128 characters without control characters.");
            if (!fields.TryGetValue("text", out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 4096 } content || string.IsNullOrWhiteSpace(content)) throw new InvalidDataException("Text must be nonblank and at most 4096 characters.");
            var tokens = content.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) throw new InvalidDataException("Text has no tokens.");
            var shingles = new HashSet<string>(StringComparer.Ordinal);
            static string Encode(IEnumerable<string> words) => string.Concat(words.Select(word => word.Length.ToString(CultureInfo.InvariantCulture) + ":" + word));
            if (tokens.Length < width) shingles.Add(Encode(tokens));
            else for (var i = 0; i <= tokens.Length - width; i++) shingles.Add(Encode(tokens.Skip(i).Take(width)));
            rows.Add(new(name, shingles));
        }
        if (rows.Count == 0) throw new InvalidDataException("Input is empty.");
        return new(hash, rows);
    }
}
