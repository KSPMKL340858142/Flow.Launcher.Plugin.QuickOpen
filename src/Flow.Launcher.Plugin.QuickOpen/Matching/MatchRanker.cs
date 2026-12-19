using System.Globalization;
using System.Text;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

public sealed class MatchParameters
{
    public const double DefaultHalfLifeDays = 7;
    public const double DefaultBoostCapPercent = 20;
    public const double DefaultFuzzyThresholdPercent = 50;
    public const double MinHalfLifeDays = 1;
    public const double MaxBoostCapPercent = 100;
    public const double MinFuzzyThresholdPercent = 0;
    public const double MaxFuzzyThresholdPercent = 100;

    public double HalfLifeDays { get; set; } = DefaultHalfLifeDays;

    public double BoostCapPercent { get; set; } = DefaultBoostCapPercent;

    public double FuzzyThresholdPercent { get; set; } = DefaultFuzzyThresholdPercent;

    public void Normalize()
    {
        if (double.IsNaN(HalfLifeDays) || double.IsInfinity(HalfLifeDays) || HalfLifeDays < MinHalfLifeDays)
        {
            HalfLifeDays = MinHalfLifeDays;
        }

        if (double.IsNaN(BoostCapPercent) || double.IsInfinity(BoostCapPercent))
        {
            BoostCapPercent = DefaultBoostCapPercent;
        }
        else
        {
            BoostCapPercent = Math.Clamp(BoostCapPercent, 0, MaxBoostCapPercent);
        }

        if (double.IsNaN(FuzzyThresholdPercent) || double.IsInfinity(FuzzyThresholdPercent))
        {
            FuzzyThresholdPercent = DefaultFuzzyThresholdPercent;
        }
        else
        {
            FuzzyThresholdPercent = Math.Clamp(FuzzyThresholdPercent, MinFuzzyThresholdPercent, MaxFuzzyThresholdPercent);
        }
    }

    public MatchParameters Clone() => new()
    {
        HalfLifeDays = HalfLifeDays,
        BoostCapPercent = BoostCapPercent,
        FuzzyThresholdPercent = FuzzyThresholdPercent
    };
}

public enum MatchTier
{
    None = 0,
    Fuzzy = 1,
    Contains = 2,
    Prefix = 3,
    Exact = 4
}

public sealed class ScoredEntry
{
    public required Entry Entry { get; init; }
    public required MatchTier Tier { get; init; }
    public required double MatchScore { get; init; }
    public required double EffectiveUsageCount { get; init; }
    public required double UsageBoost { get; init; }
    public required double FinalScore { get; init; }
    public required string MatchedAlias { get; init; }
}

/// <summary>
/// Self-contained matching and ranking algorithm. Replacing this file replaces the algorithm,
/// provided the public contract (MatchParameters, ScoredEntry, Rank, RecordUse) is kept.
/// </summary>
public static class MatchRanker
{
    private const double ExactBase = 100;
    private const double PrefixBase = 80;
    private const double PrefixRange = 15;
    private const double ContainsBase = 60;
    private const double ContainsRange = 15;
    private const double FuzzyBase = 20;
    private const double FuzzyRange = 25;

    public static IReadOnlyList<ScoredEntry> Rank(
        string? query,
        IEnumerable<Entry>? entries,
        MatchParameters parameters,
        DateTime utcNow)
    {
        var normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0 || entries is null)
        {
            return [];
        }

        var effectiveParameters = parameters.Clone();
        effectiveParameters.Normalize();
        var now = AsUtc(utcNow);
        var fuzzyThreshold = effectiveParameters.FuzzyThresholdPercent / 100.0;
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

            var effectiveCount = GetEffectiveUsageCount(entry, effectiveParameters, now);
            var boostCap = matchScore * (effectiveParameters.BoostCapPercent / 100.0);
            var boost = Math.Min(effectiveCount, boostCap);

            results.Add(new ScoredEntry
            {
                Entry = entry,
                Tier = tier,
                MatchScore = matchScore,
                EffectiveUsageCount = effectiveCount,
                UsageBoost = boost,
                FinalScore = matchScore + boost,
                MatchedAlias = matchedAlias
            });
        }

        results.Sort(CompareResults);
        return results;
    }

    public static void RecordUse(Entry entry, MatchParameters parameters, DateTime utcNow)
    {
        var effectiveParameters = parameters.Clone();
        effectiveParameters.Normalize();
        var now = AsUtc(utcNow);

        var effectiveCount = GetEffectiveUsageCount(entry, effectiveParameters, now);
        entry.UsageCount = effectiveCount + 1;
        entry.LastUsedUtc = now;
    }

    private static List<string> GetSearchAliases(Entry entry)
    {
        var aliases = entry.Aliases?
            .Where(alias => !string.IsNullOrWhiteSpace(alias))
            .ToList();

        if (aliases is { Count: > 0 })
        {
            return aliases;
        }

        return string.IsNullOrWhiteSpace(entry.Name) ? [] : [entry.Name];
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

    private static double GetEffectiveUsageCount(Entry entry, MatchParameters parameters, DateTime nowUtc)
    {
        if (entry.UsageCount <= 0)
        {
            return 0;
        }

        if (entry.LastUsedUtc is null)
        {
            return entry.UsageCount;
        }

        var elapsedDays = Math.Max(0, (nowUtc - AsUtc(entry.LastUsedUtc.Value)).TotalDays);
        return entry.UsageCount * Math.Pow(0.5, elapsedDays / parameters.HalfLifeDays);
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
}
