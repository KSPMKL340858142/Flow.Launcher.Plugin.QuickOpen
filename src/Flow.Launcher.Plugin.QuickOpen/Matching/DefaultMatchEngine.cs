using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

/// <summary>
/// Self-contained matching and ranking algorithm. Replacing this file replaces the algorithm,
/// its parameters and its state model without touching storage, query or settings code.
/// </summary>
public sealed class DefaultMatchEngine : IMatchEngine
{
    private const string HalfLifeDaysKey = "halfLifeDays";
    private const string BoostCapPercentKey = "boostCapPercent";
    private const string FuzzyThresholdPercentKey = "fuzzyThresholdPercent";
    private const string StateEntriesKey = "entries";
    private const string StateUsageCountKey = "usageCount";
    private const string StateLastUsedKey = "lastUsedUtc";

    private const double ExactBase = 100;
    private const double PrefixBase = 80;
    private const double PrefixRange = 15;
    private const double ContainsBase = 60;
    private const double ContainsRange = 15;
    private const double FuzzyBase = 20;
    private const double FuzzyRange = 25;

    private static readonly ParameterSpec[] ParameterSpecs =
    [
        new(HalfLifeDaysKey, "flowlauncher_plugin_quickopen_half_life", 7, 1, double.MaxValue, "flowlauncher_plugin_quickopen_days"),
        new(BoostCapPercentKey, "flowlauncher_plugin_quickopen_boost_cap", 20, 0, 100, "flowlauncher_plugin_quickopen_percent"),
        new(FuzzyThresholdPercentKey, "flowlauncher_plugin_quickopen_fuzzy_threshold", 50, 0, 100, "flowlauncher_plugin_quickopen_percent")
    ];

    private MatchParameters _parameters = new();

    public IReadOnlyList<ParameterSpec> Parameters => ParameterSpecs;

    public JsonObject SaveSettings() => new()
    {
        [HalfLifeDaysKey] = _parameters.HalfLifeDays,
        [BoostCapPercentKey] = _parameters.BoostCapPercent,
        [FuzzyThresholdPercentKey] = _parameters.FuzzyThresholdPercent
    };

    public void LoadSettings(JsonObject? json)
    {
        var loaded = new MatchParameters();
        if (json is not null)
        {
            loaded.HalfLifeDays = ReadParameter(json, ParameterSpecs[0], loaded.HalfLifeDays);
            loaded.BoostCapPercent = ReadParameter(json, ParameterSpecs[1], loaded.BoostCapPercent);
            loaded.FuzzyThresholdPercent = ReadParameter(json, ParameterSpecs[2], loaded.FuzzyThresholdPercent);
        }

        loaded.Normalize();
        _parameters = loaded;
    }

    public IReadOnlyList<MatchHit> Rank(string query, IReadOnlyList<Entry> entries, JsonObject? state, DateTime utcNow)
    {
        var normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return [];
        }

        var effectiveParameters = _parameters.Clone();
        effectiveParameters.Normalize();
        var now = AsUtc(utcNow);
        var fuzzyThreshold = effectiveParameters.FuzzyThresholdPercent / 100.0;
        var usages = ReadState(state);
        var results = new List<ScoredEntry>();

        foreach (var entry in entries)
        {
            if (entry is null)
            {
                continue;
            }

            var aliases = GetSearchAliases(entry);
            if (aliases.Count == 0)
            {
                continue;
            }

            TryScoreEntry(normalizedQuery, aliases, fuzzyThreshold, out var tier, out var matchScore, out var matchedAlias);
            if (tier == MatchTier.None)
            {
                continue;
            }

            usages.TryGetValue(entry.Id, out var usage);
            var effectiveCount = GetEffectiveUsageCount(usage, effectiveParameters, now);
            var boostCap = matchScore * (effectiveParameters.BoostCapPercent / 100.0);
            var boost = Math.Min(effectiveCount, boostCap);

            results.Add(new ScoredEntry
            {
                Entry = entry,
                Tier = tier,
                MatchScore = matchScore,
                UsageBoost = boost,
                MatchedAlias = matchedAlias
            });
        }

        results.Sort(CompareResults);
        return results
            .Select(result => new MatchHit(result.Entry.Id, result.MatchScore, result.MatchedAlias))
            .ToList();
    }

    public JsonObject RecordUse(JsonObject? state, string entryId, DateTime utcNow)
    {
        var now = AsUtc(utcNow);
        var usages = ReadState(state);
        if (string.IsNullOrEmpty(entryId))
        {
            return WriteState(usages);
        }

        var effectiveParameters = _parameters.Clone();
        effectiveParameters.Normalize();
        usages.TryGetValue(entryId, out var existing);
        var effectiveCount = GetEffectiveUsageCount(existing, effectiveParameters, now);
        usages[entryId] = new UsageState
        {
            UsageCount = effectiveCount + 1,
            LastUsedUtc = now
        };

        return WriteState(usages);
    }

    public double? GetUsageDisplay(JsonObject? state, string entryId)
    {
        if (string.IsNullOrEmpty(entryId))
        {
            return null;
        }

        var usages = ReadState(state);
        return usages.TryGetValue(entryId, out var usage) ? usage.UsageCount : null;
    }

    private static double ReadParameter(JsonObject json, ParameterSpec spec, double fallback)
    {
        if (!json.TryGetPropertyValue(spec.Key, out var node))
        {
            return fallback;
        }

        var raw = TryGetNumber(node);
        if (raw is null || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value))
        {
            return spec.Default;
        }

        return Math.Clamp(raw.Value, spec.Min, spec.Max);
    }

    private static Dictionary<string, UsageState> ReadState(JsonObject? state)
    {
        var result = new Dictionary<string, UsageState>(StringComparer.Ordinal);
        if (state is null || state[StateEntriesKey] is not JsonObject entries)
        {
            return result;
        }

        foreach (var pair in entries)
        {
            if (pair.Value is not JsonObject item)
            {
                continue;
            }

            var count = item.TryGetPropertyValue(StateUsageCountKey, out var countNode)
                ? TryGetNumber(countNode)
                : null;
            if (count is null || double.IsNaN(count.Value) || double.IsInfinity(count.Value) || count.Value < 0)
            {
                count = 0;
            }

            var lastUsed = item.TryGetPropertyValue(StateLastUsedKey, out var lastNode)
                ? TryGetDateTime(lastNode)
                : null;
            if (count.Value <= 0 && lastUsed is null)
            {
                continue;
            }

            result[pair.Key] = new UsageState
            {
                UsageCount = count.Value,
                LastUsedUtc = lastUsed
            };
        }

        return result;
    }

    private static JsonObject WriteState(Dictionary<string, UsageState> usages)
    {
        var entries = new JsonObject();
        foreach (var pair in usages)
        {
            var item = new JsonObject
            {
                [StateUsageCountKey] = pair.Value.UsageCount
            };
            if (pair.Value.LastUsedUtc is { } lastUsed)
            {
                item[StateLastUsedKey] = JsonValue.Create(AsUtc(lastUsed));
            }

            entries[pair.Key] = item;
        }

        return new JsonObject
        {
            [StateEntriesKey] = entries
        };
    }

    private static double? TryGetNumber(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<double>(out var doubleValue))
        {
            return doubleValue;
        }

        if (value.TryGetValue<long>(out var longValue))
        {
            return longValue;
        }

        if (value.TryGetValue<int>(out var intValue))
        {
            return intValue;
        }

        if (value.TryGetValue<decimal>(out var decimalValue))
        {
            return (double)decimalValue;
        }

        if (value.TryGetValue<string>(out var text) &&
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static DateTime? TryGetDateTime(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<DateTime>(out var dateTime))
        {
            return AsUtc(dateTime);
        }

        if (value.TryGetValue<string>(out var text) &&
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dateTime))
        {
            return AsUtc(dateTime);
        }

        return null;
    }

    private static List<string> GetSearchAliases(Entry entry)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        AddCandidate(entry.Name);
        if (entry.Aliases is not null)
        {
            foreach (var alias in entry.Aliases)
            {
                AddCandidate(alias);
            }
        }

        return result;

        void AddCandidate(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var key = Normalize(value);
            if (key.Length == 0 || !seen.Add(key))
            {
                return;
            }

            result.Add(value);
        }
    }

    private static void TryScoreEntry(
        string normalizedQuery,
        IReadOnlyList<string> aliases,
        double fuzzyThreshold,
        out MatchTier tier,
        out double score,
        out string matchedAlias)
    {
        tier = MatchTier.None;
        score = 0;
        matchedAlias = string.Empty;

        foreach (var alias in aliases)
        {
            var normalizedAlias = Normalize(alias);
            if (normalizedAlias.Length == 0)
            {
                continue;
            }

            if (!TryScoreAlias(normalizedQuery, normalizedAlias, fuzzyThreshold, out var candidateTier, out var candidateScore))
            {
                continue;
            }

            if ((int)candidateTier > (int)tier || (candidateTier == tier && candidateScore > score))
            {
                tier = candidateTier;
                score = candidateScore;
                matchedAlias = alias;
            }
        }
    }

    private static bool TryScoreAlias(string query, string alias, double fuzzyThreshold, out MatchTier tier, out double score)
    {
        var ratio = (double)query.Length / alias.Length;

        if (alias == query)
        {
            tier = MatchTier.Exact;
            score = ExactBase;
            return true;
        }

        if (alias.StartsWith(query, StringComparison.Ordinal))
        {
            tier = MatchTier.Prefix;
            score = PrefixBase + PrefixRange * ratio;
            return true;
        }

        if (alias.Contains(query, StringComparison.Ordinal))
        {
            tier = MatchTier.Contains;
            score = ContainsBase + ContainsRange * ratio;
            return true;
        }

        if (fuzzyThreshold >= 1.0)
        {
            tier = MatchTier.None;
            score = 0;
            return false;
        }

        var similarity = ComputeFuzzySimilarity(query, alias);
        if (similarity <= fuzzyThreshold)
        {
            tier = MatchTier.None;
            score = 0;
            return false;
        }

        var span = 1.0 - fuzzyThreshold;
        var normalizedSimilarity = span > 0 ? (similarity - fuzzyThreshold) / span : 0;
        tier = MatchTier.Fuzzy;
        score = FuzzyBase + FuzzyRange * normalizedSimilarity;
        return true;
    }

    private static double ComputeFuzzySimilarity(string query, string alias)
    {
        if (query.Length >= alias.Length)
        {
            var maxLength = Math.Max(query.Length, alias.Length);
            return 1.0 - (double)DamerauLevenshteinDistance(query, alias) / maxLength;
        }

        var best = 0.0;
        for (var start = 0; start + query.Length <= alias.Length; start++)
        {
            var distance = DamerauLevenshteinDistance(query, alias.Substring(start, query.Length));
            var similarity = 1.0 - (double)distance / query.Length;
            if (similarity > best)
            {
                best = similarity;
            }

            if (best >= 1.0)
            {
                break;
            }
        }

        return best;
    }

    private static double GetEffectiveUsageCount(UsageState? usage, MatchParameters parameters, DateTime nowUtc)
    {
        if (usage is null || usage.UsageCount <= 0)
        {
            return 0;
        }

        if (usage.LastUsedUtc is null)
        {
            return usage.UsageCount;
        }

        var elapsedDays = Math.Max(0, (nowUtc - AsUtc(usage.LastUsedUtc.Value)).TotalDays);
        return usage.UsageCount * Math.Pow(0.5, elapsedDays / parameters.HalfLifeDays);
    }

    private static int CompareResults(ScoredEntry left, ScoredEntry right)
    {
        var byTier = right.Tier.CompareTo(left.Tier);
        if (byTier != 0)
        {
            return byTier;
        }

        var byMatchScore = right.MatchScore.CompareTo(left.MatchScore);
        if (byMatchScore != 0)
        {
            return byMatchScore;
        }

        var byUsageBoost = right.UsageBoost.CompareTo(left.UsageBoost);
        if (byUsageBoost != 0)
        {
            return byUsageBoost;
        }

        var byFirstLetter = string.Compare(GetFirstLetter(left.Entry.Name), GetFirstLetter(right.Entry.Name), StringComparison.OrdinalIgnoreCase);
        if (byFirstLetter != 0)
        {
            return byFirstLetter;
        }

        var byName = string.Compare(left.Entry.Name, right.Entry.Name, StringComparison.OrdinalIgnoreCase);
        if (byName != 0)
        {
            return byName;
        }

        return string.CompareOrdinal(left.Entry.Id, right.Entry.Id);
    }

    private static string GetFirstLetter(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        return StringInfo.GetNextTextElement(trimmed);
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var builder = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (!char.IsWhiteSpace(ch))
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static int DamerauLevenshteinDistance(string source, string target)
    {
        var sourceLength = source.Length;
        var targetLength = target.Length;
        var matrix = new int[sourceLength + 1, targetLength + 1];

        for (var i = 0; i <= sourceLength; i++)
        {
            matrix[i, 0] = i;
        }

        for (var j = 0; j <= targetLength; j++)
        {
            matrix[0, j] = j;
        }

        for (var i = 1; i <= sourceLength; i++)
        {
            for (var j = 1; j <= targetLength; j++)
            {
                var cost = source[i - 1] == target[j - 1] ? 0 : 1;
                var value = Math.Min(
                    Math.Min(matrix[i - 1, j] + 1, matrix[i, j - 1] + 1),
                    matrix[i - 1, j - 1] + cost);

                if (i > 1 && j > 1 && source[i - 1] == target[j - 2] && source[i - 2] == target[j - 1])
                {
                    value = Math.Min(value, matrix[i - 2, j - 2] + cost);
                }

                matrix[i, j] = value;
            }
        }

        return matrix[sourceLength, targetLength];
    }

    private static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

    private enum MatchTier
    {
        None = 0,
        Fuzzy = 1,
        Contains = 2,
        Prefix = 3,
        Exact = 4
    }

    private sealed class ScoredEntry
    {
        public required Entry Entry { get; init; }
        public required MatchTier Tier { get; init; }
        public required double MatchScore { get; init; }
        public required double UsageBoost { get; init; }
        public required string MatchedAlias { get; init; }
    }

    private sealed class UsageState
    {
        public double UsageCount { get; init; }
        public DateTime? LastUsedUtc { get; init; }
    }

    private sealed class MatchParameters
    {
        public double HalfLifeDays { get; set; } = 7;

        public double BoostCapPercent { get; set; } = 20;

        public double FuzzyThresholdPercent { get; set; } = 50;

        public void Normalize()
        {
            if (double.IsNaN(HalfLifeDays) || double.IsInfinity(HalfLifeDays) || HalfLifeDays < 1)
            {
                HalfLifeDays = 1;
            }

            if (double.IsNaN(BoostCapPercent) || double.IsInfinity(BoostCapPercent))
            {
                BoostCapPercent = 20;
            }
            else
            {
                BoostCapPercent = Math.Clamp(BoostCapPercent, 0, 100);
            }

            if (double.IsNaN(FuzzyThresholdPercent) || double.IsInfinity(FuzzyThresholdPercent))
            {
                FuzzyThresholdPercent = 50;
            }
            else
            {
                FuzzyThresholdPercent = Math.Clamp(FuzzyThresholdPercent, 0, 100);
            }
        }

        public MatchParameters Clone() => new()
        {
            HalfLifeDays = HalfLifeDays,
            BoostCapPercent = BoostCapPercent,
            FuzzyThresholdPercent = FuzzyThresholdPercent
        };
    }
}
