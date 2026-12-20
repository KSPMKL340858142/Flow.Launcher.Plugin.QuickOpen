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
    // Initials sit below Contains (>60..<75) and above Fuzzy (20..45):
    // exact initials = 60, prefix initials = 50 + 10 * ratio (50..<60).
    private const double InitialsBase = 50;
    private const double InitialsRange = 10;
    // Fuzzy-pinyin matches use the upper band of Fuzzy (20..45):
    // equal normalized forms = 45, partial = 35 + 10 * ratio (35..<45).
    private const double FuzzyPinyinBase = 35;
    private const double FuzzyPinyinRange = 10;
    private const double FuzzyBase = 20;
    private const double FuzzyRange = 25;
    // Mid-word sliding-window matches are weaker than word-start typos; penalize them so a
    // prefix typo ("dep" -> DeepSeek) beats an accidental mid-word match ("qoder").
    private const double NonBoundaryFuzzyPenalty = 0.2;
    private const int MaxPinyinSyllableLength = 6;

    private static readonly HashSet<string> PinyinSyllables = BuildPinyinSyllables(
        "a o e ai ei ao ou an en ang eng er ong " +
        "ba bai ban bang bao bei ben beng bi bian biao bie bin bing bo bu " +
        "pa pai pan pang pao pei pen peng pi pian piao pie pin ping po pou pu " +
        "ma mai man mang mao me mei men meng mi mian miao mie min ming miu mo mou mu " +
        "fa fan fang fei fen feng fo fou fu " +
        "da dai dan dang dao de dei den deng di dia dian diao die ding diu dong dou du duan dui dun duo " +
        "ta tai tan tang tao te tei teng ti tian tiao tie ting tong tou tu tuan tui tun tuo " +
        "na nai nan nang nao ne nei nen neng ni nian niang niao nie nin ning niu nong nou nu nuan nun nuo nv nve " +
        "la lai lan lang lao le lei leng li lia lian liang liao lie lin ling liu lo long lou lu luan lun luo lv lve " +
        "ga gai gan gang gao ge gei gen geng gong gou gu gua guai guan guang gui gun guo " +
        "ka kai kan kang kao ke kei ken keng kong kou ku kua kuai kuan kuang kui kun kuo " +
        "ha hai han hang hao he hei hen heng hong hou hu hua huai huan huang hui hun huo " +
        "ji jia jian jiang jiao jie jin jing jiong jiu ju juan jue jun " +
        "qi qia qian qiang qiao qie qin qing qiong qiu qu quan que qun " +
        "xi xia xian xiang xiao xie xin xing xiong xiu xu xuan xue xun " +
        "zha zhai zhan zhang zhao zhe zhei zhen zheng zhi zhong zhou zhu zhua zhuai zhuan zhuang zhui zhun zhuo " +
        "cha chai chan chang chao che chen cheng chi chong chou chu chua chuai chuan chuang chui chun chuo " +
        "sha shai shan shang shao she shei shen sheng shi shou shu shua shuai shuan shuang shui shun shuo " +
        "ran rang rao re ren reng ri rong rou ru rua ruan rui run ruo " +
        "za zai zan zang zao ze zei zen zeng zi zong zou zu zuan zui zun zuo " +
        "ca cai can cang cao ce cen ceng ci cong cou cu cuan cui cun cuo " +
        "sa sai san sang sao se sen seng si song sou su suan sui sun suo " +
        "ya yan yang yao ye yi yin ying yo yong you yu yuan yue yun " +
        "wa wai wan wang wei wen weng wo wu");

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
            var (normalizedAlias, wordStarts) = NormalizeWithWordStarts(alias);
            if (normalizedAlias.Length == 0)
            {
                continue;
            }

            if (!TryScoreAlias(normalizedQuery, normalizedAlias, wordStarts, fuzzyThreshold, out var candidateTier, out var candidateScore))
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

    private static bool TryScoreAlias(
        string query,
        string alias,
        bool[] wordStarts,
        double fuzzyThreshold,
        out MatchTier tier,
        out double score)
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

        if (TryScoreInitials(query, alias, out var initialsScore))
        {
            tier = MatchTier.Initials;
            score = initialsScore;
            return true;
        }

        if (fuzzyThreshold >= 1.0)
        {
            tier = MatchTier.None;
            score = 0;
            return false;
        }

        if (TryScoreFuzzyPinyin(query, alias, out var fuzzyPinyinScore))
        {
            tier = MatchTier.Fuzzy;
            score = fuzzyPinyinScore;
            return true;
        }

        var similarity = ComputeFuzzySimilarity(query, alias, wordStarts);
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

    private static bool TryScoreInitials(string query, string alias, out double score)
    {
        score = 0;
        if (!IsAsciiLetters(query) || !IsAsciiLetters(alias))
        {
            return false;
        }

        var initialsSet = SegmentPinyinInitials(alias);
        if (initialsSet.Count == 0)
        {
            return false;
        }

        foreach (var initials in initialsSet)
        {
            if (initials == query)
            {
                score = InitialsBase + InitialsRange;
                return true;
            }

            if (initials.StartsWith(query, StringComparison.Ordinal))
            {
                var ratio = (double)query.Length / initials.Length;
                var candidate = InitialsBase + InitialsRange * ratio;
                if (candidate > score)
                {
                    score = candidate;
                }
            }
        }

        return score > 0;
    }

    private static bool TryScoreFuzzyPinyin(string query, string alias, out double score)
    {
        score = 0;
        if (query.Length < 3 || !IsAsciiLetters(query) || !IsAsciiLetters(alias))
        {
            return false;
        }

        var normalizedQuery = NormalizePinyinFuzzy(query);
        var normalizedAlias = NormalizePinyinFuzzy(alias);
        if (normalizedQuery == normalizedAlias)
        {
            score = FuzzyPinyinBase + FuzzyPinyinRange;
            return true;
        }

        if (normalizedAlias.StartsWith(normalizedQuery, StringComparison.Ordinal) ||
            normalizedAlias.Contains(normalizedQuery, StringComparison.Ordinal))
        {
            var ratio = (double)normalizedQuery.Length / normalizedAlias.Length;
            score = FuzzyPinyinBase + FuzzyPinyinRange * ratio;
            return true;
        }

        return false;
    }

    private static string NormalizePinyinFuzzy(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length;)
        {
            if (i + 2 < value.Length)
            {
                var a = value[i];
                var b = value[i + 1];
                var c = value[i + 2];
                if (a == 'a' && b == 'n' && c == 'g')
                {
                    builder.Append("an");
                    i += 3;
                    continue;
                }

                if (a == 'e' && b == 'n' && c == 'g')
                {
                    builder.Append("en");
                    i += 3;
                    continue;
                }

                if (a == 'i' && b == 'n' && c == 'g')
                {
                    builder.Append("in");
                    i += 3;
                    continue;
                }
            }

            if (i + 1 < value.Length)
            {
                var a = value[i];
                var b = value[i + 1];
                if (a == 'z' && b == 'h')
                {
                    builder.Append('z');
                    i += 2;
                    continue;
                }

                if (a == 'c' && b == 'h')
                {
                    builder.Append('c');
                    i += 2;
                    continue;
                }

                if (a == 's' && b == 'h')
                {
                    builder.Append('s');
                    i += 2;
                    continue;
                }
            }

            builder.Append(value[i]);
            i++;
        }

        return builder.ToString();
    }

    private static HashSet<string> SegmentPinyinInitials(string input)
    {
        var length = input.Length;
        if (length == 0)
        {
            return [];
        }

        var minSegments = new int[length + 1];
        Array.Fill(minSegments, int.MaxValue);
        var initialsByPosition = new HashSet<string>?[length + 1];
        minSegments[0] = 0;
        initialsByPosition[0] = new HashSet<string>(StringComparer.Ordinal) { string.Empty };

        // Vowel-like letters (including v) may stand alone so "vivo" and "xuniji" (xun-i-ji)
        // segment; consonant initials may not, so non-pinyin input such as "bzhan" fails.
        var allowAnySingle = input.Any(char.IsAsciiDigit);

        for (var i = 0; i < length; i++)
        {
            if (initialsByPosition[i] is not { } prefixes)
            {
                continue;
            }

            foreach (var (end, contribution) in EnumeratePinyinTokens(input, i, allowAnySingle))
            {
                var candidateSegments = minSegments[i] + 1;
                if (candidateSegments < minSegments[end])
                {
                    minSegments[end] = candidateSegments;
                    initialsByPosition[end] = new HashSet<string>(StringComparer.Ordinal);
                }

                if (candidateSegments == minSegments[end])
                {
                    foreach (var prefix in prefixes)
                    {
                        initialsByPosition[end]!.Add(prefix + contribution);
                    }
                }
            }
        }

        // Each position keeps every initials string reachable with the fewest segments,
        // so alternatives such as xun-i-ji and xu-ni-ji both survive.
        return initialsByPosition[length] ?? [];
    }

    private static IEnumerable<(int End, string Contribution)> EnumeratePinyinTokens(
        string input,
        int start,
        bool allowAnySingle)
    {
        var length = input.Length;
        var ch = input[start];

        if (char.IsAsciiDigit(ch))
        {
            var end = start + 1;
            while (end < length && char.IsAsciiDigit(input[end]))
            {
                end++;
            }

            yield return (end, input[start..end]);
            yield break;
        }

        if (!IsAsciiLetter(ch))
        {
            yield break;
        }

        var maxLength = Math.Min(MaxPinyinSyllableLength, length - start);
        for (var tokenLength = maxLength; tokenLength >= 1; tokenLength--)
        {
            var candidate = input.Substring(start, tokenLength);
            if (PinyinSyllables.Contains(candidate))
            {
                yield return (start + tokenLength, candidate[..1]);
            }
        }

        if ((allowAnySingle || IsSingleLetterTokenLetter(ch)) && !PinyinSyllables.Contains(ch.ToString()))
        {
            yield return (start + 1, ch.ToString());
        }
    }

    private static bool IsSingleLetterTokenLetter(char ch) =>
        ch is 'a' or 'e' or 'i' or 'o' or 'u' or 'v';

    private static bool IsAsciiLetter(char ch) => ch is >= 'a' and <= 'z';

    private static bool IsAsciiLetters(string value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (!IsAsciiLetter(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<string> BuildPinyinSyllables(string data)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var syllable in data.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            result.Add(syllable);
        }

        return result;
    }

    private static double ComputeFuzzySimilarity(string query, string alias, bool[] wordStarts)
    {
        if (query.Length >= alias.Length)
        {
            var maxLength = Math.Max(query.Length, alias.Length);
            return 1.0 - (double)DamerauLevenshteinDistance(query, alias) / maxLength;
        }

        var applyBoundaryPenalty = IsAsciiLetters(query) && IsAsciiLetters(alias);
        var best = 0.0;
        for (var start = 0; start + query.Length <= alias.Length; start++)
        {
            var distance = DamerauLevenshteinDistance(query, alias.Substring(start, query.Length));
            var similarity = 1.0 - (double)distance / query.Length;
            if (applyBoundaryPenalty && (start >= wordStarts.Length || !wordStarts[start]))
            {
                similarity -= NonBoundaryFuzzyPenalty;
            }

            if (similarity > best)
            {
                best = similarity;
            }

            if (best >= 1.0)
            {
                break;
            }
        }

        return Math.Max(0.0, best);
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

    private static (string Normalized, bool[] WordStarts) NormalizeWithWordStarts(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (string.Empty, []);
        }

        var normalized = value.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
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
        Initials = 2,
        Contains = 3,
        Prefix = 4,
        Exact = 5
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
