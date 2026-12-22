namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class TierScorer
{
    internal static AliasScore? ScoreAlias(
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

    internal readonly record struct AliasScore(double Score, MatchTier Tier);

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
}
