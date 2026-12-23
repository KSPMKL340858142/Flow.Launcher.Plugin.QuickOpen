using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal sealed class AliasIndex
{
    private readonly ConcurrentDictionary<string, string[][]> _aliasVariantsCache = new();
    private readonly ConcurrentDictionary<string, string[][]> _primaryAliasVariantsCache = new();
    private readonly ConcurrentDictionary<string, string[]> _singleAliasVariantCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _aliasTypeCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Fingerprint, IReadOnlyList<string> Aliases)> _aliasesCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Normalized, bool[] WordStarts)> _wordStartsCache = new(StringComparer.Ordinal);

    public void Clear()
    {
        _aliasesCache.Clear();
        _aliasVariantsCache.Clear();
        _primaryAliasVariantsCache.Clear();
        _singleAliasVariantCache.Clear();
        _aliasTypeCache.Clear();
        _wordStartsCache.Clear();
    }

    internal IReadOnlyList<string> GetSearchAliases(Entry entry)
    {
        var fingerprint = BuildFingerprint(entry);
        if (_aliasesCache.TryGetValue(entry.Id, out var cached) &&
            string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
        {
            return cached.Aliases;
        }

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

        var snapshot = (IReadOnlyList<string>)result;
        _aliasesCache[entry.Id] = (fingerprint, snapshot);
        return snapshot;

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

    private static string BuildFingerprint(Entry entry) =>
        (entry.Name ?? string.Empty) + "\u001e" + string.Join('\u001d', entry.Aliases ?? []);

    internal string[][] GetAliasVariants(string normalizedAlias, int maxLength)
    {
        if (_aliasVariantsCache.TryGetValue(normalizedAlias, out var cached))
        {
            return cached;
        }

        var variants = BlockSegmenter.SegmentBlocks(normalizedAlias, maxLength);
        variants.Add(normalizedAlias.Select(ch => ch.ToString()).ToArray());
        var result = variants.ToArray();
        _aliasVariantsCache[normalizedAlias] = result;
        return result;
    }

    internal string[][] GetPrimaryAliasVariants(string normalizedAlias, int maxLength)
    {
        if (_primaryAliasVariantsCache.TryGetValue(normalizedAlias, out var cached))
        {
            return cached;
        }

        var result = BlockSegmenter.SegmentBlocks(normalizedAlias, maxLength).ToArray();
        _primaryAliasVariantsCache[normalizedAlias] = result;
        return result;
    }

    internal string[] GetSingleAliasVariant(string normalizedAlias)
    {
        if (_singleAliasVariantCache.TryGetValue(normalizedAlias, out var cached))
        {
            return cached;
        }

        var result = normalizedAlias.Select(ch => ch.ToString()).ToArray();
        _singleAliasVariantCache[normalizedAlias] = result;
        return result;
    }

    internal string GetAliasType(string normalizedAlias, int maxLength)
    {
        if (_aliasTypeCache.TryGetValue(normalizedAlias, out var cached))
        {
            return cached;
        }

        var result = AliasClassifier.Classify(normalizedAlias, maxLength);
        _aliasTypeCache[normalizedAlias] = result;
        return result;
    }

    internal (string Normalized, bool[] WordStarts) GetWordStartsCached(string alias)
    {
        if (_wordStartsCache.TryGetValue(alias, out var cached))
        {
            return cached;
        }

        var result = NormalizeWithWordStarts(alias);
        _wordStartsCache[alias] = result;
        return result;
    }

    internal static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var sanitized = StripInvalidSurrogates(value);
        if (sanitized.Length == 0 || string.IsNullOrWhiteSpace(sanitized))
        {
            return string.Empty;
        }

        var normalized = sanitized.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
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

    internal static (string Normalized, bool[] WordStarts) NormalizeWithWordStarts(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (string.Empty, []);
        }

        var sanitized = StripInvalidSurrogates(value);
        if (sanitized.Length == 0 || string.IsNullOrWhiteSpace(sanitized))
        {
            return (string.Empty, []);
        }

        var normalized = sanitized.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var builder = new StringBuilder(normalized.Length);
        var starts = new List<int>();
        var atWordStart = true;
        foreach (var ch in normalized)
        {
            if (char.IsWhiteSpace(ch))
            {
                atWordStart = true;
                continue;
            }

            if (atWordStart)
            {
                starts.Add(builder.Length);
                atWordStart = false;
            }

            builder.Append(ch);
            if (!char.IsLetterOrDigit(ch))
            {
                atWordStart = true;
            }
        }

        var result = builder.ToString();
        var wordStarts = new bool[result.Length];
        foreach (var start in starts)
        {
            if (start < wordStarts.Length)
            {
                wordStarts[start] = true;
            }
        }

        return (result, wordStarts);
    }

    private static string StripInvalidSurrogates(string value)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    builder?.Append(ch).Append(value[i + 1]);
                    i++;
                    continue;
                }

                builder ??= new StringBuilder(value.Length).Append(value, 0, i);
                continue;
            }

            if (char.IsLowSurrogate(ch))
            {
                builder ??= new StringBuilder(value.Length).Append(value, 0, i);
                continue;
            }

            builder?.Append(ch);
        }

        return builder?.ToString() ?? value;
    }
}
