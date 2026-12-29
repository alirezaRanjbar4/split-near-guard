using System.Text;
using System.Text.Json;
using SplitNearGuard;

namespace Tests;

public sealed class ComparisonTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "split-near-" + Guid.NewGuid().ToString("N"));
    public ComparisonTests() => Directory.CreateDirectory(folder);
    private string Input(string content) { var path = Path.Combine(folder, Guid.NewGuid() + ".jsonl"); File.WriteAllText(path, content, new UTF8Encoding(false)); return path; }
    private static (int code, string output, string error) Run(params string[] args) { using var o = new StringWriter(); using var e = new StringWriter(); var code = App.Run(args, o, e); return (code, o.ToString(), e.ToString()); }

    [Fact]
    public void MaxMatchesCanHideIdsOrKeepOnlyTheFirstMatch()
    {
        var train = Input("""{"id":"private-a","text":"a b"}""");
        var valid = Input("""
            {"id":"private-b","text":"a b"}
            {"id":"private-c","text":"a b"}
            """);
        var hidden = Run(train, valid, "--max-matches", "0");
        Assert.Equal(1, hidden.code);
        Assert.DoesNotContain("private-", hidden.output);
        using var result = JsonDocument.Parse(hidden.output);
        Assert.True(result.RootElement.GetProperty("matchesTruncated").GetBoolean());
        Assert.Equal(2, result.RootElement.GetProperty("matchingPairs").GetInt32());
        Assert.Equal(0, result.RootElement.GetProperty("matches").GetArrayLength());

        var limited = Run(train, valid, "--threshold", "1", "--max-matches", "1", "--shingle-width", "1");
        Assert.Equal(1, limited.code);
        Assert.Contains("private-b", limited.output);
        Assert.DoesNotContain("private-c", limited.output);
        foreach (var bad in new[] { "1001", "-1", "2.5" })
            Assert.Equal(2, Run(train, valid, "--max-matches", bad).code);
    }

    [Fact]
    public void ZeroThresholdCountsAllPairsAfterTheDetailLimit()
    {
        var train = Input("""
            {"id":"a","text":"red blue"}
            {"id":"b","text":"green"}
            """);
        var validation = Input("""
            {"id":"x","text":"yellow"}
            {"id":"y","text":"red blue"}
            {"id":"z","text":"black"}
            """);

        foreach (var limit in new[] { "0", "1", "6" })
        {
            var result = Run(train, validation, "--threshold", "0", "--max-matches", limit);
            Assert.Equal(1, result.code);
            using var json = JsonDocument.Parse(result.output);
            var report = json.RootElement;
            Assert.Equal(6, report.GetProperty("matchingPairs").GetInt64());
            Assert.Equal(int.Parse(limit), report.GetProperty("matches").GetArrayLength());
            Assert.Equal(limit != "6", report.GetProperty("matchesTruncated").GetBoolean());
            if (limit != "0")
            {
                var first = report.GetProperty("matches")[0];
                Assert.Equal("a", first.GetProperty("trainId").GetString());
                Assert.Equal("x", first.GetProperty("validationId").GetString());
                Assert.Equal(0, first.GetProperty("jaccard").GetDouble());
            }
        }
    }

    [Fact]
    public void UnequalSetSizesPreserveInclusiveThresholdAndEitherDirection()
    {
        var shortText = Input("""{"id":"s","text":"a b"}""");
        var longText = Input("""{"id":"l","text":"a b c d e f"}""");
        var boundary = 2.0 / 6;
        foreach (var (a, b) in new[] { (shortText, longText), (longText, shortText) })
        {
            var result = App.Compare(a, b, boundary, 1);
            Assert.Equal(boundary, Assert.Single(result.Matches).Jaccard);
            Assert.Equal(1, result.PairsExamined);
            Assert.Empty(App.Compare(a, b, Math.BitIncrement(boundary), 1).Matches);
        }
    }

    [Fact]
    public void VersionOutputMatchesAssemblyVersion()
    {
        var expected = typeof(App).Assembly.GetName().Version?.ToString(3) ?? throw new InvalidOperationException("Assembly version is missing.");
        var result = Run("--version");
        Assert.Equal(0, result.code);
        Assert.Equal(expected + Environment.NewLine, result.output);
        Assert.Empty(result.error);
    }

    [Fact]
    public void WidthChangesScoreAndIsRecorded()
    {
        var a = Input("{\"id\":\"a\",\"text\":\"one two three\"}");
        var b = Input("{\"id\":\"b\",\"text\":\"one two four\"}");
        var result = Run(a, b, "--shingle-width", "1", "--threshold", "0.5");
        Assert.Equal(1, result.code);
        using var json = JsonDocument.Parse(result.output);
        Assert.Equal(1, json.RootElement.GetProperty("shingleWidth").GetInt32());
        Assert.Equal(0.5, json.RootElement.GetProperty("matches")[0].GetProperty("jaccard").GetDouble());
        Assert.Equal(0, Run(a, b, "--threshold", "0.5").code);
        foreach (var width in new[] { "0", "11", "1.5" }) { var invalid = Run(a, b, "--shingle-width", width); Assert.Equal(2, invalid.code); Assert.Empty(invalid.output); }
        Assert.Equal(2, Run(a, b, "--shingle-width", "1", "--shingle-width", "2").code);
    }

    [Fact]
    public void HandCalculatedOverlapAndExactThreshold()
    {
        var a = Input("{\"id\":\"train\",\"text\":\"one two three four\"}\n");
        var b = Input("{\"id\":\"valid\",\"text\":\"one two three five\"}\n");
        var beforeA = File.ReadAllBytes(a); var beforeB = File.ReadAllBytes(b);
        var result = Run(a, b, "--threshold", "0.3333333333333333");
        Assert.Equal(1, result.code);
        using var json = JsonDocument.Parse(result.output);
        Assert.Equal(1, json.RootElement.GetProperty("matchingPairs").GetInt32());
        Assert.Equal(1.0 / 3, json.RootElement.GetProperty("matches")[0].GetProperty("jaccard").GetDouble(), 12);
        Assert.DoesNotContain("one two", result.output);
        Assert.Equal(beforeA, File.ReadAllBytes(a)); Assert.Equal(beforeB, File.ReadAllBytes(b));
        Assert.Equal(0, Run(a, b, "--threshold", "0.34").code);
    }

    [Fact]
    public void NormalizationAndShortInputsAreDeterministic()
    {
        var a = Input("{\"id\":\"a\",\"text\":\"Ａ   B\"}");
        var b = Input("{\"id\":\"b\",\"text\":\"a b\"}");
        var result = App.Compare(a, b, 1);
        Assert.Single(result.Matches); Assert.Equal(1, result.Matches[0].Jaccard);
    }

    [Fact]
    public void OutputIsBoundedButCountIsComplete()
    {
        var a = Input(string.Join("\n", Enumerable.Range(0, 32).Select(i => $"{{\"id\":\"a{i}\",\"text\":\"same text\"}}")));
        var b = Input(string.Join("\n", Enumerable.Range(0, 32).Select(i => $"{{\"id\":\"b{i}\",\"text\":\"same text\"}}")));
        var result = App.Compare(a, b, 1);
        Assert.Equal(1024, result.PairsExamined); Assert.Equal(1024, result.MatchingPairs);
        Assert.True(result.MatchesTruncated); Assert.Equal(1000, result.Matches.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"id\":\"x\",\"text\":\" \"}")]
    [InlineData("{\"id\":\"x\",\"text\":\"a\",\"extra\":1}")]
    [InlineData("{\"id\":\"x\",\"text\":\"a\",\"text\":\"b\"}")]
    [InlineData("{\"id\":\"x\",\"text\":\"a\"}\n{\"id\":\"x\",\"text\":\"b\"}")]
    [InlineData("{not json}")]
    public void InvalidInputNeverEmitsPartialReport(string content)
    {
        var valid = Input("{\"id\":\"a\",\"text\":\"one two three\"}");
        var result = Run(valid, Input(content));
        Assert.Equal(2, result.code); Assert.Empty(result.output); Assert.NotEmpty(result.error);
    }

    [Theory]
    [InlineData("-0.1")]
    [InlineData("1.1")]
    [InlineData("NaN")]
    [InlineData("abc")]
    public void InvalidThresholdIsRejected(string threshold)
    {
        var result = Run("a", "b", "--threshold", threshold);
        Assert.Equal(2, result.code); Assert.Empty(result.output);
    }

    [Fact]
    public void InvalidUtf8IsRejected()
    {
        var valid = Input("{\"id\":\"a\",\"text\":\"x\"}"); var bad = Input(""); File.WriteAllBytes(bad, [0xff]);
        var result = Run(valid, bad); Assert.Equal(2, result.code); Assert.Empty(result.output);
    }

    [Fact]
    public void RowLimitAndByteHashAreEnforced()
    {
        var valid = Input("\ufeff{\"id\":\"a\",\"text\":\"test\"}\n");
        var report = App.Compare(valid, valid, 1);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(valid))).ToLowerInvariant(), report.TrainSha256);
        var many = Input(string.Join("\n", Enumerable.Range(0, 501).Select(i => $"{{\"id\":\"{i}\",\"text\":\"test\"}}")));
        var result = Run(valid, many);
        Assert.Equal(2, result.code); Assert.Empty(result.output);
    }

    public void Dispose() => Directory.Delete(folder, true);
}
