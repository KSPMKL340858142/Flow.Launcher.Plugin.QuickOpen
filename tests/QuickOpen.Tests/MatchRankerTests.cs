using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace QuickOpen.Tests;

public class MatchRankerTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private static Entry Make(string id, string name, params string[] aliases) => new()
    {
        Id = id,
        Name = name,
        Target = name,
        Aliases = [.. aliases]
    };

    [Theory]
    [InlineData("jaosu", "jiasu", "Watt Toolkit")]
    [InlineData("vscidr", "vscode", "VS Code")]
    public void Fuzzy_typos_match_acceptance_cases(string query, string alias, string name)
    {
        var entry = Make("1", name, alias);

        var results = MatchRanker.Rank(query, [entry], new MatchParameters(), Now);

        var result = Assert.Single(results);
        Assert.Equal(MatchTier.Fuzzy, result.Tier);
        Assert.Equal(entry.Id, result.Entry.Id);
        Assert.Equal(alias, result.MatchedAlias);
    }

    [Fact]
    public void Single_letter_b_matches_prefix_aliases_in_ratio_order()
    {
        var bzhan = Make("1", "B站", "b站");
        var bilibili = Make("2", "哔哩哔哩", "bilibili");

        var results = MatchRanker.Rank("b", [bilibili, bzhan], new MatchParameters(), Now);

        Assert.Equal(2, results.Count);
        Assert.Equal(MatchTier.Prefix, results[0].Tier);
        Assert.Equal("1", results[0].Entry.Id);
        Assert.Equal("2", results[1].Entry.Id);
    }

    [Fact]
    public void Normalization_handles_case_whitespace_and_full_width()
    {
        var entry = Make("1", "VS Code", "vscode");
        var bili = Make("2", "B站", "B站");
        var parameters = new MatchParameters();

        Assert.Equal(MatchTier.Exact, Assert.Single(MatchRanker.Rank("  ＶＳＣＯＤＥ ", [entry], parameters, Now)).Tier);
        Assert.Equal(MatchTier.Exact, Assert.Single(MatchRanker.Rank("vscode", [entry], parameters, Now)).Tier);
        Assert.Equal(MatchTier.Exact, Assert.Single(MatchRanker.Rank("b站", [bili], parameters, Now)).Tier);
        Assert.Equal(MatchTier.Prefix, Assert.Single(MatchRanker.Rank("ｂ", [Make("3", "Bili", "bilibili")], parameters, Now)).Tier);
    }

    [Fact]
    public void Tiers_are_ordered_exact_prefix_contains_fuzzy()
    {
        var exact = Make("exact", "Exact", "vscode");
        var prefix = Make("prefix", "Prefix", "vscodehelper");
        var contains = Make("contains", "Contains", "myvscodeapp");
        var fuzzy = Make("fuzzy", "Fuzzy", "vscde");

        var results = MatchRanker.Rank("vscode", [fuzzy, contains, prefix, exact], new MatchParameters(), Now);

        Assert.Equal(["exact", "prefix", "contains", "fuzzy"], results.Select(result => result.Entry.Id));
        Assert.Equal(
            [MatchTier.Exact, MatchTier.Prefix, MatchTier.Contains, MatchTier.Fuzzy],
            results.Select(result => result.Tier));
    }

    [Fact]
    public void Usage_boost_cannot_cross_match_tiers()
    {
        var exact = Make("exact", "Exact", "vscode");
        var fuzzy = Make("fuzzy", "Fuzzy", "vscde");
        fuzzy.UsageCount = 100000;

        var results = MatchRanker.Rank(
            "vscode",
            [fuzzy, exact],
            new MatchParameters { BoostCapPercent = 100 },
            Now);

        Assert.Equal("exact", results[0].Entry.Id);
        Assert.Equal("fuzzy", results[1].Entry.Id);
    }

    [Fact]
    public void Usage_count_breaks_ties_within_same_tier_and_is_capped()
    {
        var popular = Make("popular", "Zeta", "jiasu");
        popular.UsageCount = 100;
        var rare = Make("rare", "Alpha", "jiasu");
        rare.UsageCount = 1;

        var results = MatchRanker.Rank("jiasu", [rare, popular], new MatchParameters { BoostCapPercent = 20 }, Now);

        Assert.Equal("popular", results[0].Entry.Id);
        Assert.Equal(20, results[0].UsageBoost, 6);
        Assert.Equal(120, results[0].FinalScore, 6);
        Assert.Equal(1, results[1].UsageBoost, 6);
    }

    [Fact]
    public void Usage_count_cannot_overtake_higher_match_score_within_same_tier()
    {
        var bzhan = Make("bzhan", "B站", "b站");
        var bilibili = Make("bilibili", "哔哩哔哩", "bilibili");
        bilibili.UsageCount = 100000;

        var results = MatchRanker.Rank("b", [bilibili, bzhan], new MatchParameters(), Now);

        Assert.Equal(["bzhan", "bilibili"], results.Select(result => result.Entry.Id));
        Assert.Equal(MatchTier.Prefix, results[0].Tier);
        Assert.Equal(MatchTier.Prefix, results[1].Tier);
        Assert.True(results[0].MatchScore > results[1].MatchScore);
        Assert.True(results[1].UsageBoost > 0);
    }

    [Fact]
    public void Equal_scores_are_ordered_by_first_letter()
    {
        var beta = Make("beta", "Beta", "jiasu");
        var alpha = Make("alpha", "Alpha", "jiasu");

        var results = MatchRanker.Rank("jiasu", [beta, alpha], new MatchParameters(), Now);

        Assert.Equal(["alpha", "beta"], results.Select(result => result.Entry.Id));
    }

    [Fact]
    public void Decayed_effective_count_is_used_for_ranking()
    {
        var decayed = Make("decayed", "Alpha", "jiasu");
        decayed.UsageCount = 8;
        decayed.LastUsedUtc = Now.AddDays(-7);
        var fresh = Make("fresh", "Beta", "jiasu");
        fresh.UsageCount = 4;
        fresh.LastUsedUtc = Now;

        var results = MatchRanker.Rank("jiasu", [decayed, fresh], new MatchParameters { HalfLifeDays = 7 }, Now);

        Assert.Equal(4, results[0].EffectiveUsageCount, 6);
        Assert.Equal(4, results[1].EffectiveUsageCount, 6);
        Assert.Equal(["decayed", "fresh"], results.Select(result => result.Entry.Id));
    }

    [Fact]
    public void Record_use_applies_lazy_decay_then_adds_one()
    {
        var entry = Make("1", "加速", "jiasu");
        entry.UsageCount = 8;
        entry.LastUsedUtc = Now.AddDays(-7);

        MatchRanker.RecordUse(entry, new MatchParameters { HalfLifeDays = 7 }, Now);

        Assert.Equal(5, entry.UsageCount, 6);
        Assert.Equal(Now, entry.LastUsedUtc);
    }

    [Fact]
    public void Record_use_from_never_used_entry_adds_one()
    {
        var entry = Make("1", "加速", "jiasu");
        entry.UsageCount = 3;

        MatchRanker.RecordUse(entry, new MatchParameters(), Now);

        Assert.Equal(4, entry.UsageCount, 6);
        Assert.Equal(Now, entry.LastUsedUtc);
    }

    [Fact]
    public void Multi_alias_entry_uses_best_alias()
    {
        var entry = Make("1", "加速", "zzzzzz", "jiasu");

        var result = Assert.Single(MatchRanker.Rank("jiasu", [entry], new MatchParameters(), Now));

        Assert.Equal(MatchTier.Exact, result.Tier);
        Assert.Equal("jiasu", result.MatchedAlias);
    }

    [Fact]
    public void Unrelated_query_is_filtered_by_threshold()
    {
        var entry = Make("1", "加速", "jiasu", "加速");

        Assert.Empty(MatchRanker.Rank("zzzz", [entry], new MatchParameters(), Now));
        Assert.Empty(MatchRanker.Rank("wxyz", [entry], new MatchParameters(), Now));
    }

    [Fact]
    public void Empty_query_returns_no_results()
    {
        var entry = Make("1", "加速", "jiasu");

        Assert.Empty(MatchRanker.Rank(null, [entry], new MatchParameters(), Now));
        Assert.Empty(MatchRanker.Rank("", [entry], new MatchParameters(), Now));
        Assert.Empty(MatchRanker.Rank("   ", [entry], new MatchParameters(), Now));
    }

    [Fact]
    public void Whitespace_aliases_fall_back_to_name_and_symbols_are_normalized()
    {
        var entry = Make("1", "C++ 工具", "   ");

        Assert.Equal(MatchTier.Prefix, Assert.Single(MatchRanker.Rank("c++", [entry], new MatchParameters(), Now)).Tier);
        Assert.Equal(MatchTier.Prefix, Assert.Single(MatchRanker.Rank("Ｃ＋＋", [entry], new MatchParameters(), Now)).Tier);
    }

    [Fact]
    public void Empty_aliases_fall_back_to_name_for_matching()
    {
        var entry = Make("1", "微信", []);

        Assert.Equal(MatchTier.Exact, Assert.Single(MatchRanker.Rank("微信", [entry], new MatchParameters(), Now)).Tier);
        Assert.Equal(MatchTier.Prefix, Assert.Single(MatchRanker.Rank("微", [entry], new MatchParameters(), Now)).Tier);
    }

    [Fact]
    public void Entries_with_aliases_only_match_aliases()
    {
        var entry = Make("1", "WPS Office", "wps");

        var byAlias = Assert.Single(MatchRanker.Rank("wps", [entry], new MatchParameters(), Now));
        Assert.Equal("wps", byAlias.MatchedAlias);
        Assert.Empty(MatchRanker.Rank("office", [entry], new MatchParameters(), Now));
    }

    [Fact]
    public void Empty_aliases_name_fallback_matches_typo_in_longer_name()
    {
        var entry = Make("1", "WPS Office", []);

        Assert.Equal(MatchTier.Prefix, Assert.Single(MatchRanker.Rank("wps", [entry], new MatchParameters(), Now)).Tier);
        Assert.Equal(MatchTier.Fuzzy, Assert.Single(MatchRanker.Rank("wsp", [entry], new MatchParameters(), Now)).Tier);
        Assert.Equal(MatchTier.Fuzzy, Assert.Single(MatchRanker.Rank("offcie", [entry], new MatchParameters(), Now)).Tier);
    }

    [Fact]
    public void Parameters_are_normalized()
    {
        var parameters = new MatchParameters { HalfLifeDays = 0, BoostCapPercent = 250, FuzzyThresholdPercent = 180 };
        parameters.Normalize();
        Assert.Equal(1, parameters.HalfLifeDays);
        Assert.Equal(100, parameters.BoostCapPercent);
        Assert.Equal(100, parameters.FuzzyThresholdPercent);

        var negative = new MatchParameters { FuzzyThresholdPercent = -10 };
        negative.Normalize();
        Assert.Equal(0, negative.FuzzyThresholdPercent);

        var invalid = new MatchParameters { HalfLifeDays = double.NaN, BoostCapPercent = double.PositiveInfinity, FuzzyThresholdPercent = double.NaN };
        invalid.Normalize();
        Assert.Equal(1, invalid.HalfLifeDays);
        Assert.Equal(MatchParameters.DefaultBoostCapPercent, invalid.BoostCapPercent);
        Assert.Equal(MatchParameters.DefaultFuzzyThresholdPercent, invalid.FuzzyThresholdPercent);
    }

    [Fact]
    public void Transposition_wsp_matches_wps_by_default()
    {
        var entry = Make("1", "WPS", "wps");

        var result = Assert.Single(MatchRanker.Rank("wsp", [entry], new MatchParameters(), Now));

        Assert.Equal(MatchTier.Fuzzy, result.Tier);
    }

    [Fact]
    public void Fuzzy_threshold_controls_weak_matches()
    {
        var entry = Make("1", "Weak", "wpsoffice");

        Assert.Empty(MatchRanker.Rank("wxy", [entry], new MatchParameters(), Now));

        var relaxed = MatchRanker.Rank("wxy", [entry], new MatchParameters { FuzzyThresholdPercent = 30 }, Now);
        var result = Assert.Single(relaxed);
        Assert.Equal(MatchTier.Fuzzy, result.Tier);
        Assert.Equal("wpsoffice", result.MatchedAlias);
    }

    [Fact]
    public void Default_threshold_does_not_pull_in_unrelated_weak_matches()
    {
        var watt = Make("watt", "Watt Toolkit", []);
        var mathType = Make("math", "MathType 7", []);

        var results = MatchRanker.Rank("watt", [watt, mathType], new MatchParameters(), Now);

        var result = Assert.Single(results);
        Assert.Equal("watt", result.Entry.Id);
    }

    [Fact]
    public void Threshold_high_enough_disables_fuzzy_matching()
    {
        var entry = Make("1", "加速", "jiasu");

        Assert.Single(MatchRanker.Rank("jaosu", [entry], new MatchParameters { FuzzyThresholdPercent = 59 }, Now));
        Assert.Empty(MatchRanker.Rank("jaosu", [entry], new MatchParameters { FuzzyThresholdPercent = 61 }, Now));
        Assert.Empty(MatchRanker.Rank("jaosu", [entry], new MatchParameters { FuzzyThresholdPercent = 100 }, Now));
    }
}
