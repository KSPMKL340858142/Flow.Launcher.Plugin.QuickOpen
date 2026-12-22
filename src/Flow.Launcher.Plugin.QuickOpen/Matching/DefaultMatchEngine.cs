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
        var maxPinyinLength = (int)effectiveParameters.MaxPinyinSyllableLength;
        var queryPrimaryVariants = BlockSegmenter.SegmentBlocks(normalizedQuery, maxPinyinLength);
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

            var candidateAliasType = _aliasIndex.GetAliasType(normalizedAlias, maxPinyinLength);
            var primaryVariants = _aliasIndex.GetPrimaryAliasVariants(normalizedAlias, maxPinyinLength);
            var singleVariant = _aliasIndex.GetSingleAliasVariant(normalizedAlias);
            var candidate = ScoreAlias(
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

    private static AliasScore? ScoreAlias(
        string normalizedQuery,
        IReadOnlyList<string[]> queryPrimaryVariants,
        string normalizedAlias,
        bool[] wordStarts,
        string aliasType,
        string[][] primaryVariants,
        string[] singleVariant,
        double fuzzyThreshold,
        MatchParameters parameters)
    {
        var queryLength = normalizedQuery.Length;
        var aliasLength = normalizedAlias.Length;

        if (string.Equals(normalizedQuery, normalizedAlias, StringComparison.Ordinal))
        {
            var exactScore = TierScoreConfig.L1Base + Math.Min(aliasLength, TierScoreConfig.L1MaxAliasLengthBonus);
            return new AliasScore(exactScore, MatchTier.Exact);
        }

        if (normalizedAlias.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            if (queryLength >= 2)
            {
                var ratio = (double)queryLength / aliasLength;
                return new AliasScore(
                    TierScoreConfig.L2Base + TierScoreConfig.L2Span * ratio,
                    MatchTier.Prefix);
            }
        }

        var lengthFit = (double)Math.Min(queryLength, aliasLength) / Math.Max(queryLength, aliasLength);
        var fuzzySimilarity = FuzzyMatcher.ComputeFuzzySimilarity(normalizedQuery, normalizedAlias, wordStarts, parameters);
        double fullSimilarity;
        if (queryLength >= aliasLength)
        {
            fullSimilarity = fuzzySimilarity;
        }
        else
        {
            var maxLength = Math.Max(queryLength, aliasLength);
            fullSimilarity = 1.0 - (double)FuzzyMatcher.DamerauLevenshteinDistance(normalizedQuery, normalizedAlias) / maxLength;
        }

        if (string.Equals(aliasType, AliasClassifier.Pinyin, StringComparison.Ordinal))
        {
            var primaryResult = BestPrimaryBlockScore(queryPrimaryVariants, primaryVariants, parameters);
            if (primaryResult is not null)
            {
                var block = primaryResult.Value;
                var blockNorm = block.Score / (block.Score + TierScoreConfig.L3BlockScale);
                var coverageChars = Math.Min(1.0, (double)block.MatchedChars / queryLength);
                var coverageBlocks = block.QueryBlockCount > 0
                    ? Math.Min(1.0, (double)block.MatchedBlocks / block.QueryBlockCount)
                    : 0.0;
                var coverage = 0.5 * coverageChars + 0.5 * coverageBlocks;
                var initialCoverage = block.QueryBlockCount > 0
                    ? (double)block.SingleMatched / block.QueryBlockCount
                    : 0.0;
                var quality =
                    TierScoreConfig.L3WeightFull * fullSimilarity
                    + TierScoreConfig.L3WeightFuzzy * fuzzySimilarity
                    + TierScoreConfig.L3WeightBlock * blockNorm
                    + TierScoreConfig.L3WeightCoverage * coverage
                    + TierScoreConfig.L3WeightInitial * initialCoverage
                    + TierScoreConfig.L3WeightLength * lengthFit;
                if (block.QueryBlockCount > 0 && block.SingleTotal == block.QueryBlockCount)
                {
                    quality += TierScoreConfig.L3InitialismBonus * initialCoverage;
                }

                quality = Math.Min(1.0, Math.Max(0.0, quality));
                return new AliasScore(
                    TierScoreConfig.L3Base + TierScoreConfig.L3Span * quality,
                    MatchTier.Block);
            }

            var fallbackScore = CharScorer.ScoreEnglishL3(
                normalizedQuery,
                normalizedAlias,
                lengthFit,
                fuzzySimilarity,
                fullSimilarity);
            if (fallbackScore is not null)
            {
                var q = (fallbackScore.Value - TierScoreConfig.L3Base) / TierScoreConfig.L3Span;
                return new AliasScore(
                    TierScoreConfig.L3Base + TierScoreConfig.L3Span * q * TierScoreConfig.PinyinFallbackScale,
                    MatchTier.Block);
            }
        }
        else
        {
            var englishScore = CharScorer.ScoreEnglishL3(
                normalizedQuery,
                normalizedAlias,
                lengthFit,
                fuzzySimilarity,
                fullSimilarity);
            if (englishScore is not null)
            {
                return new AliasScore(englishScore.Value, MatchTier.Block);
            }
        }

        var scatterBlockScore = BestScatterBlockScore(
            queryPrimaryVariants,
            normalizedQuery,
            primaryVariants,
            singleVariant,
            parameters);
        if (scatterBlockScore is null && fuzzySimilarity <= fuzzyThreshold)
        {
            return null;
        }

        var scatterBlockNorm = 0.0;
        if (scatterBlockScore is not null)
        {
            scatterBlockNorm = scatterBlockScore.Value / (scatterBlockScore.Value + TierScoreConfig.L4BlockScale);
        }

        var l4Quality =
            TierScoreConfig.L4WeightFuzzy * fuzzySimilarity
            + TierScoreConfig.L4WeightBlock * scatterBlockNorm
            + TierScoreConfig.L4WeightLength * lengthFit;
        l4Quality = Math.Min(1.0, Math.Max(0.0, l4Quality));
        var l4Score = Math.Min(
            TierScoreConfig.L4Max - TierScoreConfig.L4MaxEpsilon,
            TierScoreConfig.L4Max * l4Quality);
        if (l4Score <= 0)
        {
            return null;
        }

        return new AliasScore(l4Score, MatchTier.Fuzzy);
    }

    private static BlockMatch? BestPrimaryBlockScore(
        IReadOnlyList<string[]> queryPrimaryVariants,
        string[][] primaryVariants,
        MatchParameters parameters)
    {
        BlockMatch? best = null;
        foreach (var aliasBlocks in primaryVariants)
        {
            foreach (var queryBlocks in queryPrimaryVariants)
            {
                var score = AlignmentScorer.ScoreAlignment(
                    queryBlocks,
                    aliasBlocks,
                    0.0,
                    parameters,
                    strongOnly: true);
                if (score is null)
                {
                    continue;
                }

                var features = ComputeMatchingFeatures(queryBlocks, aliasBlocks);
                var candidate = new BlockMatch(
                    score.Value,
                    features.MatchedChars,
                    features.MatchedBlocks,
                    features.SingleMatched,
                    features.QueryBlockCount,
                    features.SingleTotal);
                if (best is null
                    || candidate.Score > best.Value.Score
                    || (candidate.Score == best.Value.Score && candidate.MatchedChars > best.Value.MatchedChars))
                {
                    best = candidate;
                }
            }
        }

        return best;
    }

    private static double? BestScatterBlockScore(
        IReadOnlyList<string[]> queryPrimaryVariants,
        string normalizedQuery,
        string[][] primaryVariants,
        string[] singleVariant,
        MatchParameters parameters)
    {
        double? best = null;
        var queryVariants = new List<string[]>(queryPrimaryVariants);
        var singleQuery = normalizedQuery.Select(ch => ch.ToString()).ToArray();
        if (!queryVariants.Any(variant => variant.SequenceEqual(singleQuery)))
        {
            queryVariants.Add(singleQuery);
        }

        foreach (var aliasBlocks in primaryVariants)
        {
            best = MaxScatterScore(best, queryVariants, aliasBlocks, parameters);
        }

        return MaxScatterScore(best, queryVariants, singleVariant, parameters);
    }

    private static double? MaxScatterScore(
        double? best,
        IReadOnlyList<string[]> queryVariants,
        string[] aliasBlocks,
        MatchParameters parameters)
    {
        foreach (var queryBlocks in queryVariants)
        {
            var candidate = AlignmentScorer.ScoreAlignment(
                queryBlocks,
                aliasBlocks,
                0.0,
                parameters,
                strongOnly: false);
            if (candidate is not null && (best is null || candidate.Value > best.Value))
            {
                best = candidate.Value;
            }
        }

        return best;
    }

    private static MatchingFeatures ComputeMatchingFeatures(string[] queryBlocks, string[] aliasBlocks)
    {
        var queryBlockCount = queryBlocks.Length;
        var singleTotal = queryBlocks.Count(token => token.Length == 1);
        var leftLengths = new List<int>();
        var leftPositions = new List<List<int>>();
        for (var index = 0; index < queryBlocks.Length; index++)
        {
            var token = queryBlocks[index];
            var positions = new List<int>();
            for (var j = 1; j <= aliasBlocks.Length; j++)
            {
                if (AlignmentScorer.HasStrongRelation(token, aliasBlocks[j - 1]))
                {
                    positions.Add(j);
                }
            }

            if (positions.Count > 0)
            {
                leftLengths.Add(token.Length);
                leftPositions.Add(positions);
            }
        }

        if (leftLengths.Count == 0)
        {
            return new MatchingFeatures(0, 0, 0, queryBlockCount, singleTotal);
        }

        var matchRight = new Dictionary<int, int>();
        bool Augment(int leftIndex, HashSet<int> seen)
        {
            var positions = leftPositions[leftIndex];
            foreach (var position in positions)
            {
                if (!seen.Add(position))
                {
                    continue;
                }

                if (!matchRight.TryGetValue(position, out var other) || Augment(other, seen))
                {
                    matchRight[position] = leftIndex;
                    return true;
                }
            }

            return false;
        }

        var order = Enumerable.Range(0, leftLengths.Count)
            .OrderByDescending(index => leftLengths[index])
            .ThenBy(index => index);
        foreach (var leftIndex in order)
        {
            Augment(leftIndex, new HashSet<int>());
        }

        var matchedLeft = new HashSet<int>(matchRight.Values);
        var matchedChars = 0;
        var singleMatched = 0;
        foreach (var leftIndex in matchedLeft)
        {
            matchedChars += leftLengths[leftIndex];
            if (leftLengths[leftIndex] == 1)
            {
                singleMatched++;
            }
        }

        return new MatchingFeatures(
            matchedChars,
            matchedLeft.Count,
            singleMatched,
            queryBlockCount,
            singleTotal);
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

    private static string FoldOrdinalIgnoreCase(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.ToUpperInvariant(ch));
        }

        return builder.ToString();
    }

    private readonly record struct AliasScore(double Score, MatchTier Tier);

    private readonly record struct MatchingFeatures(
        int MatchedChars,
        int MatchedBlocks,
        int SingleMatched,
        int QueryBlockCount,
        int SingleTotal);

    private readonly record struct BlockMatch(
        double Score,
        int MatchedChars,
        int MatchedBlocks,
        int SingleMatched,
        int QueryBlockCount,
        int SingleTotal);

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
