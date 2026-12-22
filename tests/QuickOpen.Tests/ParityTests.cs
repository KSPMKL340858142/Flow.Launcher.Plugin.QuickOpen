using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;
using Xunit.Abstractions;

namespace QuickOpen.Tests;

public class ParityTests
{
    private const double ScoreTolerance = 1e-6;

    private readonly ITestOutputHelper _output;

    public ParityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void CSharp_matches_python_v4_7_golden_for_all_dataset_queries()
    {
        var repoRoot = FindRepoRoot();
        var benchmarkDirectory = ResolveBenchmarkDirectory(repoRoot);
        var replicaDirectory = ResolveReplicaDirectory(repoRoot);
        var datasetPath = Path.Combine(benchmarkDirectory, "dataset.json");
        var goldenPath = Path.Combine(replicaDirectory, "replica_v4_7.jsonl");
        if (!File.Exists(datasetPath) || !File.Exists(goldenPath))
        {
            _output.WriteLine(
                $"Skipped parity test: dataset='{datasetPath}' (exists={File.Exists(datasetPath)}), " +
                $"golden='{goldenPath}' (exists={File.Exists(goldenPath)}). " +
                "Set QUICKOPEN_BENCHMARK and QUICKOPEN_REPLICA to the directories containing these files.");
            return;
        }

        var entries = LoadEntries(datasetPath);
        var golden = LoadGolden(goldenPath);
        var queries = LoadQueries(datasetPath);

        var engine = new DefaultMatchEngine();
        var now = new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);
        var fieldMismatches = new Dictionary<string, int>(StringComparer.Ordinal);
        var sampleLines = new List<string>();
        var mismatchedQueries = 0;
        var maxTop1Error = 0.0;
        var maxAllError = 0.0;

        void Record(string queryId, string queryText, string field, object? pyValue, object? csValue)
        {
            fieldMismatches.TryGetValue(field, out var count);
            fieldMismatches[field] = count + 1;
            if (sampleLines.Count < 20)
            {
                sampleLines.Add($"{queryId} | {queryText} | {field} | Python={pyValue ?? "<null>"} | C#={csValue ?? "<null>"}");
            }
        }

        void CompareString(string queryId, string queryText, string field, string? pyValue, string? csValue)
        {
            if (!string.Equals(pyValue, csValue, StringComparison.Ordinal))
            {
                Record(queryId, queryText, field, pyValue, csValue);
            }
        }

        void CompareScore(string queryId, string queryText, string field, double? pyValue, double? csValue, bool isTop1)
        {
            if (pyValue is null || csValue is null)
            {
                if (pyValue is not null || csValue is not null)
                {
                    Record(queryId, queryText, field, pyValue, csValue);
                }
                return;
            }

            var error = Math.Abs(pyValue.Value - csValue.Value);
            if (isTop1)
            {
                maxTop1Error = Math.Max(maxTop1Error, error);
            }
            maxAllError = Math.Max(maxAllError, error);
            if (error >= ScoreTolerance)
            {
                Record(queryId, queryText, field, pyValue, csValue);
            }
        }

        foreach (var query in queries)
        {
            if (!golden.TryGetValue(query.Id, out var expected))
            {
                mismatchedQueries++;
                Record(query.Id, query.Query, "golden_missing", "<none>", "<missing>");
                continue;
            }

            var hits = engine.Rank(query.Query, entries, new JsonObject(), now);
            var queryMismatchStart = fieldMismatches.Values.Sum();

            if (hits.Count != expected.Returned)
            {
                Record(query.Id, query.Query, "returned", expected.Returned, hits.Count);
            }

            var top1 = hits.Count > 0 ? hits[0] : null;
            CompareString(query.Id, query.Query, "top1_id", expected.Top1Id, top1?.EntryId);
            CompareScore(query.Id, query.Query, "top1_score", expected.Top1Score, top1?.Score, isTop1: true);
            CompareString(query.Id, query.Query, "top1_alias", expected.Top1Alias, top1?.MatchedAlias);
            CompareTier(query.Id, query.Query, "tier", expected.Tier, top1);
            CompareTier(query.Id, query.Query, "top1_tier", expected.Top1Tier, top1);
            CompareString(query.Id, query.Query, "alias_type", expected.AliasType, top1?.AliasType);

            var top2 = hits.Count > 1 ? hits[1] : null;
            CompareString(query.Id, query.Query, "top2_id", expected.Top2Id, top2?.EntryId);
            CompareScore(query.Id, query.Query, "top2_score", expected.Top2Score, top2?.Score, isTop1: false);
            CompareString(query.Id, query.Query, "top2_alias", expected.Top2Alias, top2?.MatchedAlias);
            CompareTier(query.Id, query.Query, "top2_tier", expected.Top2Tier, top2);

            if (fieldMismatches.Values.Sum() != queryMismatchStart)
            {
                mismatchedQueries++;
            }
        }

        void CompareTier(string queryId, string queryText, string field, int? pyValue, MatchHit? hit)
        {
            int? csValue = hit is null ? null : (int)hit.Tier;
            if (pyValue != csValue)
            {
                Record(queryId, queryText, field, pyValue, csValue);
            }
        }

        var fieldSummary = string.Join(
            ", ",
            fieldMismatches.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));
        var summary =
            $"queries={queries.Count}, golden={golden.Count}, mismatchedQueries={mismatchedQueries}, " +
            $"maxTop1ScoreError={maxTop1Error:G17}, maxAllScoreError={maxAllError:G17}, " +
            $"fieldMismatches=[{(fieldSummary.Length == 0 ? "none" : fieldSummary)}]";
        _output.WriteLine(summary);
        foreach (var line in sampleLines)
        {
            _output.WriteLine(line);
        }

        Assert.True(queries.Count == 5848, $"Expected 5848 queries, got {queries.Count}");
        Assert.True(golden.Count == 5848, $"Expected 5848 golden rows, got {golden.Count}");
        Assert.True(
            mismatchedQueries == 0,
            summary + Environment.NewLine + string.Join(Environment.NewLine, sampleLines));
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) ||
                File.Exists(Path.Combine(directory.FullName, "QuickOpen.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    private static string ResolveBenchmarkDirectory(string repoRoot)
    {
        var configured = Environment.GetEnvironmentVariable("QUICKOPEN_BENCHMARK");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return Path.Combine(repoRoot, "benchmark");
        }

        return Path.IsPathRooted(configured)
            ? configured
            : Path.GetFullPath(Path.Combine(repoRoot, configured));
    }

    private static string ResolveReplicaDirectory(string repoRoot)
    {
        var configured = Environment.GetEnvironmentVariable("QUICKOPEN_REPLICA");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.IsPathRooted(configured)
                ? configured
                : Path.GetFullPath(Path.Combine(repoRoot, configured));
        }

        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(repoRoot, "..", "..", "WorkBuddy", "2026-12-18-19-31-12", "replica")),
            Path.GetFullPath(Path.Combine(repoRoot, "..", "replica")),
            Path.Combine(repoRoot, "replica")
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(Path.Combine(candidate, "replica_v4_7.jsonl")))
            {
                return candidate;
            }
        }

        return candidates[0];
    }

    private static List<Entry> LoadEntries(string datasetPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(datasetPath));
        var result = new List<Entry>();
        foreach (var element in document.RootElement.GetProperty("entries").EnumerateArray())
        {
            var aliases = new List<string>();
            if (element.TryGetProperty("aliases", out var aliasArray) && aliasArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var alias in aliasArray.EnumerateArray())
                {
                    var value = alias.GetString();
                    if (value is not null)
                    {
                        aliases.Add(value);
                    }
                }
            }

            result.Add(new Entry
            {
                Id = ReadString(element, "id") ?? string.Empty,
                Name = ReadString(element, "name") ?? string.Empty,
                Target = ReadString(element, "target") ?? string.Empty,
                Aliases = aliases
            });
        }

        return result;
    }

    private static List<QueryRow> LoadQueries(string datasetPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(datasetPath));
        var result = new List<QueryRow>();
        foreach (var element in document.RootElement.GetProperty("queries").EnumerateArray())
        {
            result.Add(new QueryRow(
                ReadString(element, "id") ?? string.Empty,
                ReadString(element, "query") ?? string.Empty,
                ReadString(element, "category") ?? string.Empty));
        }

        return result;
    }

    private static Dictionary<string, GoldenRow> LoadGolden(string goldenPath)
    {
        var result = new Dictionary<string, GoldenRow>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(goldenPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var row = new GoldenRow(
                ReadString(root, "id") ?? string.Empty,
                ReadInt(root, "returned") ?? 0,
                ReadString(root, "top1_id"),
                ReadDouble(root, "top1_score"),
                ReadString(root, "top1_alias"),
                ReadInt(root, "top1_tier"),
                ReadInt(root, "tier"),
                ReadString(root, "alias_type"),
                ReadString(root, "top2_id"),
                ReadDouble(root, "top2_score"),
                ReadString(root, "top2_alias"),
                ReadInt(root, "top2_tier"));
            result[row.Id] = row;
        }

        return result;
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.GetString();
    }

    private static double? ReadDouble(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.GetDouble();
    }

    private static int? ReadInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.GetInt32();
    }

    private sealed record QueryRow(string Id, string Query, string Category);

    private sealed record GoldenRow(
        string Id,
        int Returned,
        string? Top1Id,
        double? Top1Score,
        string? Top1Alias,
        int? Top1Tier,
        int? Tier,
        string? AliasType,
        string? Top2Id,
        double? Top2Score,
        string? Top2Alias,
        int? Top2Tier);
}
