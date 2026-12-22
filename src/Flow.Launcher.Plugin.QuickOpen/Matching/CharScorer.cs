using System.Collections.Generic;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class CharScorer
{
    internal static double CharacterCoverage(string query, string alias)
    {
        if (query.Length == 0 || alias.Length == 0)
        {
            return 0.0;
        }

        var remaining = new Dictionary<char, int>();
        foreach (var ch in alias)
        {
            remaining.TryGetValue(ch, out var count);
            remaining[ch] = count + 1;
        }

        var matched = 0;
        foreach (var ch in query)
        {
            if (remaining.TryGetValue(ch, out var count) && count > 0)
            {
                matched++;
                remaining[ch] = count - 1;
            }
        }

        return (double)matched / query.Length;
    }

    internal static double? ScoreEnglishL3(
        string normalizedQuery,
        string normalizedAlias,
        double lengthFit,
        double fuzzySimilarity,
        double fullSimilarity)
    {
        var coverage = CharacterCoverage(normalizedQuery, normalizedAlias);
        if (coverage <= 0.0)
        {
            return null;
        }

        var swapSignal = AlignmentScorer.AreAdjacentSwapped(normalizedQuery, normalizedAlias) ? 1.0 : 0.0;
        var quality =
            TierScoreConfig.EnglishWeightFull * fullSimilarity
            + TierScoreConfig.EnglishWeightFuzzy * fuzzySimilarity
            + TierScoreConfig.EnglishWeightCoverage * coverage
            + TierScoreConfig.EnglishWeightSwap * swapSignal
            + TierScoreConfig.EnglishWeightLength * lengthFit;
        quality = Math.Min(1.0, Math.Max(0.0, quality * TierScoreConfig.EnglishQualityScale));
        return TierScoreConfig.L3Base + TierScoreConfig.L3Span * quality;
    }
}
