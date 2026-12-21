using System.Globalization;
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

    private static readonly ParameterSpec[] ParameterSpecs =
    [
        new(HalfLifeDaysKey, 7, 1, double.MaxValue),
        new(BoostCapPercentKey, 20, 0, 100),
        new(FuzzyThresholdPercentKey, 50, 0, 100),
        new("leadingRatio", 0.09, 0, 1),
        new("adjacentPairBonus", 5, 0, 1000),
        new("nonAdjacentPairBonus", 1, 0, 1000),
        new("completenessWeight", 20, 0, 1000),
        new("prefixRewardWeight", 30, 0, 1000),
        new("exactSyllableScorePerChar", 25, 0, 1000),
        new("initialLetterScore", 50, 0, 1000),
        new("innerLetterScore", 25, 0, 1000),
        new("adjacentSwapScore", 25, 0, 1000),
        new("softmaxTemperature", 1, 0.1, 100),
        new("positionDecayExponent", 0.5, 0, 10),
        new("fuzzyBase", 20, 0, 1000),
        new("fuzzyRange", 25, 0, 1000),
        new("nonBoundaryFuzzyPenalty", 0.2, 0, 1),
        new("maxPinyinSyllableLength", 6, 1, 16),
        new("usageDecayBase", 0.5, 0.01, 1),
        new("prefixSwapFactor", 0.5, 0, 1)
    ];

    private readonly AliasIndex _aliasIndex = new();

    private MatchParameters _parameters = new();

    public IReadOnlyList<ParameterSpec> Parameters => ParameterSpecs;

    public JsonObject SaveSettings() => new()
    {
        [HalfLifeDaysKey] = _parameters.HalfLifeDays,
        [BoostCapPercentKey] = _parameters.BoostCapPercent,
        [FuzzyThresholdPercentKey] = _parameters.FuzzyThresholdPercent,
        ["leadingRatio"] = _parameters.LeadingRatio,
        ["adjacentPairBonus"] = _parameters.AdjacentPairBonus,
        ["nonAdjacentPairBonus"] = _parameters.NonAdjacentPairBonus,
        ["completenessWeight"] = _parameters.CompletenessWeight,
        ["prefixRewardWeight"] = _parameters.PrefixRewardWeight,
        ["exactSyllableScorePerChar"] = _parameters.ExactSyllableScorePerChar,
        ["initialLetterScore"] = _parameters.InitialLetterScore,
        ["innerLetterScore"] = _parameters.InnerLetterScore,
        ["adjacentSwapScore"] = _parameters.AdjacentSwapScore,
        ["softmaxTemperature"] = _parameters.SoftmaxTemperature,
        ["positionDecayExponent"] = _parameters.PositionDecayExponent,
        ["fuzzyBase"] = _parameters.FuzzyBase,
        ["fuzzyRange"] = _parameters.FuzzyRange,
        ["nonBoundaryFuzzyPenalty"] = _parameters.NonBoundaryFuzzyPenalty,
        ["maxPinyinSyllableLength"] = _parameters.MaxPinyinSyllableLength,
        ["usageDecayBase"] = _parameters.UsageDecayBase,
        ["prefixSwapFactor"] = _parameters.PrefixSwapFactor
    };

    public void LoadSettings(JsonObject? json)
    {
        var loaded = new MatchParameters();
        if (json is not null)
        {
            loaded.HalfLifeDays = ReadParameter(json, ParameterSpecs[0], loaded.HalfLifeDays);
            loaded.BoostCapPercent = ReadParameter(json, ParameterSpecs[1], loaded.BoostCapPercent);
            loaded.FuzzyThresholdPercent = ReadParameter(json, ParameterSpecs[2], loaded.FuzzyThresholdPercent);
            loaded.LeadingRatio = ReadParameter(json, ParameterSpecs[3], loaded.LeadingRatio);
            loaded.AdjacentPairBonus = ReadParameter(json, ParameterSpecs[4], loaded.AdjacentPairBonus);
            loaded.NonAdjacentPairBonus = ReadParameter(json, ParameterSpecs[5], loaded.NonAdjacentPairBonus);
            loaded.CompletenessWeight = ReadParameter(json, ParameterSpecs[6], loaded.CompletenessWeight);
            loaded.PrefixRewardWeight = ReadParameter(json, ParameterSpecs[7], loaded.PrefixRewardWeight);
            loaded.ExactSyllableScorePerChar = ReadParameter(json, ParameterSpecs[8], loaded.ExactSyllableScorePerChar);
            loaded.InitialLetterScore = ReadParameter(json, ParameterSpecs[9], loaded.InitialLetterScore);
            loaded.InnerLetterScore = ReadParameter(json, ParameterSpecs[10], loaded.InnerLetterScore);
            loaded.AdjacentSwapScore = ReadParameter(json, ParameterSpecs[11], loaded.AdjacentSwapScore);
            loaded.SoftmaxTemperature = ReadParameter(json, ParameterSpecs[12], loaded.SoftmaxTemperature);
            loaded.PositionDecayExponent = ReadParameter(json, ParameterSpecs[13], loaded.PositionDecayExponent);
            loaded.FuzzyBase = ReadParameter(json, ParameterSpecs[14], loaded.FuzzyBase);
            loaded.FuzzyRange = ReadParameter(json, ParameterSpecs[15], loaded.FuzzyRange);
            loaded.NonBoundaryFuzzyPenalty = ReadParameter(json, ParameterSpecs[16], loaded.NonBoundaryFuzzyPenalty);
            loaded.MaxPinyinSyllableLength = ReadParameter(json, ParameterSpecs[17], loaded.MaxPinyinSyllableLength);
            loaded.UsageDecayBase = ReadParameter(json, ParameterSpecs[18], loaded.UsageDecayBase);
            loaded.PrefixSwapFactor = ReadParameter(json, ParameterSpecs[19], loaded.PrefixSwapFactor);
        }

        loaded.Normalize();
        _parameters = loaded;
        ClearCaches();
    }

    public void ClearCaches()
    {
        _aliasIndex.Clear();
    }

    public IReadOnlyList<MatchHit> Rank(string query, IReadOnlyList<Entry> entries, JsonObject? state, DateTime utcNow)
    {
        var normalizedQuery = AliasIndex.Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return [];
        }

        var effectiveParameters = _parameters.Clone();
        effectiveParameters.Normalize();
        var now = UsageTracker.AsUtc(utcNow);
        var fuzzyThreshold = effectiveParameters.FuzzyThresholdPercent / 100.0;
        var queryVariants = BlockSegmenter.SegmentBlocks(normalizedQuery, (int)effectiveParameters.MaxPinyinSyllableLength);
        queryVariants.Add(normalizedQuery.Select(ch => ch.ToString()).ToArray());
        var usages = UsageTracker.ReadState(state);
        var results = new List<ScoredEntry>();

        foreach (var entry in entries)
        {
            if (entry is null)
            {
                continue;
            }

            var aliases = _aliasIndex.GetSearchAliases(entry);
            if (aliases.Count == 0)
            {
                continue;
            }

            if (!TryScoreEntry(normalizedQuery, queryVariants, aliases, fuzzyThreshold, effectiveParameters, out var matchScore, out var matchedAlias))
            {
                continue;
            }

            usages.TryGetValue(entry.Id, out var usage);
            var effectiveCount = UsageTracker.GetEffectiveUsageCount(usage, effectiveParameters, now);
            var boostCap = matchScore * (effectiveParameters.BoostCapPercent / 100.0);
            var boost = Math.Min(effectiveCount, boostCap);

            results.Add(new ScoredEntry
            {
                Entry = entry,
                MatchScore = matchScore,
                UsageBoost = boost,
                MatchedAlias = matchedAlias
            });
        }

        results.Sort(CompareResults);
        if (results.Count == 0)
        {
            return [];
        }

        if (results.Count > 1)
        {
            var topScore = results[0].MatchScore;
            var secondScore = results[1].MatchScore;
            if (topScore <= 0 || (topScore - secondScore) / topScore < effectiveParameters.LeadingRatio)
            {
                return [];
            }
        }

        var hits = results
            .Select(result => new MatchHit(result.Entry.Id, result.MatchScore, result.MatchedAlias))
            .ToList();
        return hits;
    }

    public JsonObject RecordUse(JsonObject? state, string entryId, DateTime utcNow)
    {
        var now = UsageTracker.AsUtc(utcNow);
        var usages = UsageTracker.ReadState(state);
        if (string.IsNullOrEmpty(entryId))
        {
            return UsageTracker.WriteState(usages);
        }

        var effectiveParameters = _parameters.Clone();
        effectiveParameters.Normalize();
        usages.TryGetValue(entryId, out var existing);
        var effectiveCount = UsageTracker.GetEffectiveUsageCount(existing, effectiveParameters, now);
        usages[entryId] = new UsageState
        {
            UsageCount = effectiveCount + 1,
            LastUsedUtc = now
        };

        return UsageTracker.WriteState(usages);
    }

    public double? GetUsageDisplay(JsonObject? state, string entryId)
    {
        if (string.IsNullOrEmpty(entryId))
        {
            return null;
        }

        var usages = UsageTracker.ReadState(state);
        return usages.TryGetValue(entryId, out var usage) ? usage.UsageCount : null;
    }

    private static double ReadParameter(JsonObject json, ParameterSpec spec, double fallback)
    {
        if (!json.TryGetPropertyValue(spec.Key, out var node))
        {
            return fallback;
        }

        var raw = UsageTracker.TryGetNumber(node);
        if (raw is null || double.IsNaN(raw.Value) || double.IsInfinity(raw.Value))
        {
            return spec.Default;
        }

        return Math.Clamp(raw.Value, spec.Min, spec.Max);
    }

    private bool TryScoreEntry(
        string normalizedQuery,
        IReadOnlyList<string[]> queryVariants,
        IReadOnlyList<string> aliases,
        double fuzzyThreshold,
        MatchParameters parameters,
        out double score,
        out string matchedAlias)
    {
        score = 0;
        matchedAlias = string.Empty;

        foreach (var alias in aliases)
        {
            var (normalizedAlias, wordStarts) = _aliasIndex.GetWordStartsCached(alias);
            if (normalizedAlias.Length == 0)
            {
                continue;
            }

            var aliasVariants = _aliasIndex.GetAliasVariants(normalizedAlias, (int)parameters.MaxPinyinSyllableLength);
            var prefixReward = ComputePrefixReward(normalizedQuery, normalizedAlias, parameters);
            double? bestAlignment = null;
            foreach (var aliasBlocks in aliasVariants)
            {
                foreach (var queryBlocks in queryVariants)
                {
                    var candidate = AlignmentScorer.ScoreAlignment(queryBlocks, aliasBlocks, prefixReward, parameters);
                    if (candidate is { } value && (bestAlignment is null || value > bestAlignment.Value))
                    {
                        bestAlignment = value;
                    }
                }
            }

            double candidateScore;
            if (bestAlignment is null)
            {
                var fuzzyMatched = FuzzyMatcher.TryScoreFuzzyFallback(normalizedQuery, normalizedAlias, wordStarts, fuzzyThreshold, parameters, out candidateScore);
                if (!fuzzyMatched)
                {
                    continue;
                }
            }
            else
            {
                candidateScore = bestAlignment.Value;
            }

            if (candidateScore > score)
            {
                score = candidateScore;
                matchedAlias = alias;
            }
        }

        return matchedAlias.Length > 0;
    }

    internal static double ComputePrefixReward(string normalizedQuery, string normalizedAlias, MatchParameters parameters)
    {
        if (normalizedQuery.Length < 2)
        {
            return 0;
        }

        if (normalizedAlias.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            return parameters.PrefixRewardWeight * Math.Sqrt((double)normalizedQuery.Length / normalizedAlias.Length);
        }

        if (normalizedQuery.Length <= normalizedAlias.Length &&
            AlignmentScorer.AreAdjacentSwapped(normalizedQuery, normalizedAlias[..normalizedQuery.Length]))
        {
            return parameters.PrefixRewardWeight * Math.Sqrt((double)normalizedQuery.Length / normalizedAlias.Length)
                   * parameters.PrefixSwapFactor;
        }

        return 0;
    }

    private static int CompareResults(ScoredEntry left, ScoredEntry right)
    {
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

    private sealed class ScoredEntry
    {
        public required Entry Entry { get; init; }
        public required double MatchScore { get; init; }
        public required double UsageBoost { get; init; }
        public required string MatchedAlias { get; init; }
    }
}
