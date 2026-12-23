using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

/// <summary>
/// 默认匹配引擎，实现 IMatchEngine；评分细节在 TierScorer。
/// </summary>
public sealed class DefaultMatchEngine : IMatchEngine
{
    private const string HalfLifeDaysKey = "halfLifeDays";
    private const string BoostCapPercentKey = "boostCapPercent";
    private const string FuzzyThresholdPercentKey = "fuzzyThresholdPercent";
    // Pasted long text has no meaningful alias match and makes fuzzy/alignment cost grow too fast; reject it early.
    internal const int MaxQueryLength = 64;
    // Long aliases keep their first 128 characters for scoring so matching stays bounded yet still usable.
    internal const int MaxAliasLength = 128;

    private static readonly ParameterSpec[] ParameterSpecs =
    [
        new(HalfLifeDaysKey, 7, 1, double.MaxValue),
        new(BoostCapPercentKey, 20, 0, 100),
        new(FuzzyThresholdPercentKey, 50, 0, 100),
        new("adjacentPairBonus", 5, 0, 1000),
        new("nonAdjacentPairBonus", 1, 0, 1000),
        new("completenessWeight", 20, 0, 1000),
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
        new("usageDecayBase", 0.5, 0.01, 1)
    ];

    private readonly AliasIndex _aliasIndex = new();

    private MatchParameters _parameters = new();

    public IReadOnlyList<ParameterSpec> Parameters => ParameterSpecs;

    public JsonObject SaveSettings() => new()
    {
        [HalfLifeDaysKey] = _parameters.HalfLifeDays,
        [BoostCapPercentKey] = _parameters.BoostCapPercent,
        [FuzzyThresholdPercentKey] = _parameters.FuzzyThresholdPercent,
        ["adjacentPairBonus"] = _parameters.AdjacentPairBonus,
        ["nonAdjacentPairBonus"] = _parameters.NonAdjacentPairBonus,
        ["completenessWeight"] = _parameters.CompletenessWeight,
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
        ["usageDecayBase"] = _parameters.UsageDecayBase
    };

    public void LoadSettings(JsonObject? json)
    {
        var loaded = new MatchParameters();
        if (json is not null)
        {
            loaded.HalfLifeDays = ReadParameter(json, Find(HalfLifeDaysKey), loaded.HalfLifeDays);
            loaded.BoostCapPercent = ReadParameter(json, Find(BoostCapPercentKey), loaded.BoostCapPercent);
            loaded.FuzzyThresholdPercent = ReadParameter(json, Find(FuzzyThresholdPercentKey), loaded.FuzzyThresholdPercent);
            loaded.AdjacentPairBonus = ReadParameter(json, Find("adjacentPairBonus"), loaded.AdjacentPairBonus);
            loaded.NonAdjacentPairBonus = ReadParameter(json, Find("nonAdjacentPairBonus"), loaded.NonAdjacentPairBonus);
            loaded.CompletenessWeight = ReadParameter(json, Find("completenessWeight"), loaded.CompletenessWeight);
            loaded.ExactSyllableScorePerChar = ReadParameter(json, Find("exactSyllableScorePerChar"), loaded.ExactSyllableScorePerChar);
            loaded.InitialLetterScore = ReadParameter(json, Find("initialLetterScore"), loaded.InitialLetterScore);
            loaded.InnerLetterScore = ReadParameter(json, Find("innerLetterScore"), loaded.InnerLetterScore);
            loaded.AdjacentSwapScore = ReadParameter(json, Find("adjacentSwapScore"), loaded.AdjacentSwapScore);
            loaded.SoftmaxTemperature = ReadParameter(json, Find("softmaxTemperature"), loaded.SoftmaxTemperature);
            loaded.PositionDecayExponent = ReadParameter(json, Find("positionDecayExponent"), loaded.PositionDecayExponent);
            loaded.FuzzyBase = ReadParameter(json, Find("fuzzyBase"), loaded.FuzzyBase);
            loaded.FuzzyRange = ReadParameter(json, Find("fuzzyRange"), loaded.FuzzyRange);
            loaded.NonBoundaryFuzzyPenalty = ReadParameter(json, Find("nonBoundaryFuzzyPenalty"), loaded.NonBoundaryFuzzyPenalty);
            loaded.MaxPinyinSyllableLength = ReadParameter(json, Find("maxPinyinSyllableLength"), loaded.MaxPinyinSyllableLength);
            loaded.UsageDecayBase = ReadParameter(json, Find("usageDecayBase"), loaded.UsageDecayBase);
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

        if (normalizedQuery.Length > MaxQueryLength)
        {
            return [];
        }

        var effectiveParameters = _parameters.Clone();
        effectiveParameters.Normalize();
        var now = UsageTracker.AsUtc(utcNow);
        var fuzzyThreshold = effectiveParameters.FuzzyThresholdPercent / 100.0;
        var maxPinyinLength = (int)effectiveParameters.MaxPinyinSyllableLength;
        var queryPrimaryVariants = BlockSegmenter.SegmentBlocks(normalizedQuery, maxPinyinLength);
        var usages = UsageTracker.ReadState(state);
        var results = new List<ScoredEntry>();

        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Id))
            {
                continue;
            }

            var aliases = _aliasIndex.GetSearchAliases(entry);
            if (aliases.Count == 0)
            {
                continue;
            }

            if (!TryScoreEntry(
                    normalizedQuery,
                    queryPrimaryVariants,
                    aliases,
                    fuzzyThreshold,
                    effectiveParameters,
                    out var matchScore,
                    out var matchedAlias,
                    out var tier,
                    out var aliasType))
            {
                continue;
            }

            usages.TryGetValue(entry.Id, out var usage);
            var effectiveCount = UsageTracker.GetEffectiveUsageCount(usage, effectiveParameters, now);
            var boostCap = matchScore * (effectiveParameters.BoostCapPercent / 100.0);
            var boost = Math.Min(effectiveCount, boostCap);

            var sortFirst = FoldOrdinalIgnoreCase(GetFirstLetter(entry.Name));
            var sortName = FoldOrdinalIgnoreCase(entry.Name);

            results.Add(new ScoredEntry
            {
                Entry = entry,
                MatchScore = matchScore,
                UsageBoost = boost,
                MatchedAlias = matchedAlias,
                Tier = tier,
                AliasType = aliasType,
                SortFirst = sortFirst,
                SortName = sortName
            });
        }

        results.Sort(CompareResults);
        if (results.Count == 0)
        {
            return [];
        }

        return results
            .Select(result => new MatchHit(
                result.Entry.Id,
                result.MatchScore,
                result.MatchedAlias,
                result.Tier,
                result.AliasType))
            .ToList();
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

    private static ParameterSpec Find(string key) => Array.Find(ParameterSpecs, s => s.Key == key)!;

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
        IReadOnlyList<string[]> queryPrimaryVariants,
        IReadOnlyList<string> aliases,
        double fuzzyThreshold,
        MatchParameters parameters,
        out double score,
        out string matchedAlias,
        out MatchTier tier,
        out string aliasType)
    {
        score = 0;
        matchedAlias = string.Empty;
        tier = MatchTier.None;
        aliasType = string.Empty;
        var hasBest = false;
        var maxPinyinLength = (int)parameters.MaxPinyinSyllableLength;

        foreach (var alias in aliases)
        {
            var (normalizedAlias, wordStarts) = _aliasIndex.GetWordStartsCached(alias);
            if (normalizedAlias.Length == 0)
            {
                continue;
            }

            if (normalizedAlias.Length > MaxAliasLength)
            {
                normalizedAlias = normalizedAlias[..MaxAliasLength];
                if (wordStarts.Length > MaxAliasLength)
                {
                    wordStarts = wordStarts[..MaxAliasLength];
                }
            }

            var candidateAliasType = _aliasIndex.GetAliasType(normalizedAlias, maxPinyinLength);
            var primaryVariants = _aliasIndex.GetPrimaryAliasVariants(normalizedAlias, maxPinyinLength);
            var singleVariant = _aliasIndex.GetSingleAliasVariant(normalizedAlias);
            var candidate = TierScorer.ScoreAlias(
                normalizedQuery,
                queryPrimaryVariants,
                normalizedAlias,
                wordStarts,
                candidateAliasType,
                primaryVariants,
                singleVariant,
                fuzzyThreshold,
                parameters);
            if (candidate is null)
            {
                continue;
            }

            if (!hasBest || candidate.Value.Score > score)
            {
                score = candidate.Value.Score;
                matchedAlias = alias;
                tier = candidate.Value.Tier;
                aliasType = candidateAliasType;
                hasBest = true;
            }
        }

        return hasBest;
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

        var byFirstLetter = string.CompareOrdinal(left.SortFirst, right.SortFirst);
        if (byFirstLetter != 0)
        {
            return byFirstLetter;
        }

        var byName = string.CompareOrdinal(left.SortName, right.SortName);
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

    private static string FoldOrdinalIgnoreCase(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.ToUpperInvariant(ch));
        }

        return builder.ToString();
    }

    private sealed class ScoredEntry
    {
        public required Entry Entry { get; init; }
        public required double MatchScore { get; init; }
        public required double UsageBoost { get; init; }
        public required string MatchedAlias { get; init; }
        public required MatchTier Tier { get; init; }
        public required string AliasType { get; init; }
        public required string SortFirst { get; init; }
        public required string SortName { get; init; }
    }
}
