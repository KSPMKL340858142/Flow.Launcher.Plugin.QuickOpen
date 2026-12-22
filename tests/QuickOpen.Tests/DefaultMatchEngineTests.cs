using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Matching;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace QuickOpen.Tests;

public class DefaultMatchEngineTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private static Entry Make(string id, string name, params string[] aliases) => new()
    {
        Id = id,
        Name = name,
        Target = name,
        Aliases = [.. aliases]
    };

    private static DefaultMatchEngine Engine(double halfLife = 7, double boostCap = 20, double fuzzy = 50, double prefixSwap = 0.5)
    {
        var engine = new DefaultMatchEngine();
        engine.LoadSettings(new JsonObject
        {
            ["halfLifeDays"] = halfLife,
            ["boostCapPercent"] = boostCap,
            ["fuzzyThresholdPercent"] = fuzzy,
            ["prefixSwapFactor"] = prefixSwap
        });
        return engine;
    }

    private static JsonObject StateWith(string id, double count, DateTime? lastUsed = null) =>
        StateWith((id, count, lastUsed));

    private static JsonObject StateWith(params (string Id, double Count, DateTime? LastUsed)[] usages)
    {
        var entries = new JsonObject();
        foreach (var (id, count, lastUsed) in usages)
        {
            var item = new JsonObject { ["usageCount"] = count };
            if (lastUsed is not null)
            {
                item["lastUsedUtc"] = JsonValue.Create(lastUsed.Value.ToUniversalTime());
            }

            entries[id] = item;
        }

        return new JsonObject { ["entries"] = entries };
    }

    [Fact]
    public void Engine_exposes_parameter_specs()
    {
        var engine = new DefaultMatchEngine();

        var specs = engine.Parameters;

        Assert.Equal(20, specs.Count);
        Assert.Equal(
            [
                "halfLifeDays",
                "boostCapPercent",
                "fuzzyThresholdPercent",
                "leadingRatio",
                "adjacentPairBonus",
                "nonAdjacentPairBonus",
                "completenessWeight",
                "prefixRewardWeight",
                "exactSyllableScorePerChar",
                "initialLetterScore",
                "innerLetterScore",
                "adjacentSwapScore",
                "softmaxTemperature",
                "positionDecayExponent",
                "fuzzyBase",
                "fuzzyRange",
                "nonBoundaryFuzzyPenalty",
                "maxPinyinSyllableLength",
                "usageDecayBase",
                "prefixSwapFactor"
            ],
            specs.Select(spec => spec.Key));
        Assert.Equal(
            [7, 20, 50, 0.09, 5, 1, 20, 30, 25, 50, 25, 25, 1, 0.5, 20, 25, 0.2, 6, 0.5, 0.5],
            specs.Select(spec => spec.Default));
        Assert.Equal(
            [1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.1, 0, 0, 0, 0, 1, 0.01, 0],
            specs.Select(spec => spec.Min));
        Assert.Equal(
            [double.MaxValue, 100, 100, 1, 1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000, 100, 10, 1000, 1000, 1, 16, 1, 1],
            specs.Select(spec => spec.Max));
    }

    [Fact]
    public void All_parameters_round_trip_through_json()
    {
        var engine = new DefaultMatchEngine();
        var values = new (string Key, double Value)[]
        {
            ("halfLifeDays", 14),
            ("boostCapPercent", 35),
            ("fuzzyThresholdPercent", 65),
            ("leadingRatio", 0.25),
            ("adjacentPairBonus", 8),
            ("nonAdjacentPairBonus", 2),
            ("completenessWeight", 24),
            ("prefixRewardWeight", 36),
            ("exactSyllableScorePerChar", 30),
            ("initialLetterScore", 60),
            ("innerLetterScore", 18),
            ("adjacentSwapScore", 22),
            ("softmaxTemperature", 2),
            ("positionDecayExponent", 0.75),
            ("fuzzyBase", 22),
            ("fuzzyRange", 30),
            ("nonBoundaryFuzzyPenalty", 0.35),
            ("maxPinyinSyllableLength", 8),
            ("usageDecayBase", 0.6),
            ("prefixSwapFactor", 0.6)
        };
        var input = new JsonObject();
        foreach (var (key, value) in values)
        {
            input[key] = value;
        }

        engine.LoadSettings(input);
        var saved = engine.SaveSettings();

        Assert.Equal(20, saved.Count);
        foreach (var (key, value) in values)
        {
            Assert.Equal(value, saved[key]!.GetValue<double>());
        }

        engine.LoadSettings(new JsonObject { ["softmaxTemperature"] = 0 });
        Assert.Equal(0.1, engine.SaveSettings()["softmaxTemperature"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("jaosu", "jiasu", "Watt Toolkit", "jiasu", 343.168)]
    [InlineData("vscidr", "vscode", "VS Code", "VS Code", 339.932)]
    public void Fuzzy_typos_match_acceptance_cases(string query, string alias, string name, string expectedAlias, double expectedScore)
    {
        var entry = Make("1", name, alias);

        var results = Engine().Rank(query, [entry], new JsonObject(), Now);

        var result = Assert.Single(results);
        Assert.Equal(entry.Id, result.EntryId);
        Assert.Equal(expectedAlias, result.MatchedAlias);
        Assert.Equal(expectedScore, result.Score, 3);
    }

    [Fact]
    public void Document_taojain_example_aligns_with_typo_tolerance()
    {
        var entry = Make("1", "测试", "taojian");

        var result = Assert.Single(Engine(prefixSwap: 0).Rank("taojain", [entry], new JsonObject(), Now));

        Assert.Equal("taojian", result.MatchedAlias);
        Assert.Equal(382.617, result.Score, 3);
    }

    [Fact]
    public void Single_letter_b_matches_prefix_aliases()
    {
        var bzhan = Make("1", "B站", "b站");
        var bilibili = Make("2", "哔哩哔哩", "bilibili");

        var results = Engine().Rank("b", [bilibili, bzhan], new JsonObject(), Now);

        Assert.Equal(["2", "1"], results.Select(result => result.EntryId));
        Assert.Equal(347.060, results[0].Score, 3);
        Assert.Equal(MatchTier.Block, results[0].Tier);
        Assert.Equal(328.228, results[1].Score, 3);
        Assert.Equal(MatchTier.Block, results[1].Tier);
    }

    [Fact]
    public void Normalization_handles_case_whitespace_and_full_width()
    {
        var entry = Make("1", "VS Code", "vscode");
        var bili = Make("2", "B站", "B站");
        var engine = Engine();

        Assert.Equal(1006, Assert.Single(engine.Rank("  ＶＳＣＯＤＥ ", [entry], new JsonObject(), Now)).Score, 3);
        Assert.Equal(1006, Assert.Single(engine.Rank("vscode", [entry], new JsonObject(), Now)).Score, 3);
        Assert.Equal(1002, Assert.Single(engine.Rank("b站", [bili], new JsonObject(), Now)).Score, 3);
        Assert.Equal(365.774, Assert.Single(engine.Rank("ｂ", [Make("3", "Bili", "bilibili")], new JsonObject(), Now)).Score, 3);
    }

    [Fact]
    public void Close_scores_below_leading_ratio_still_return_results()
    {
        var exact = Make("exact", "Exact", "vscode");
        var prefix = Make("prefix", "Prefix", "vscodehelper");
        var typo = Make("typo", "Fuzzy", "vscde");

        var results = Engine().Rank("vscode", [typo, prefix, exact], new JsonObject(), Now);

        Assert.Equal(["exact", "prefix", "typo"], results.Select(result => result.EntryId));
        Assert.Equal(1006, results[0].Score, 3);
        Assert.Equal(749.5, results[1].Score, 3);
        Assert.Equal(377.97, results[2].Score, 3);
        Assert.Equal(MatchTier.Exact, results[0].Tier);
        Assert.Equal(MatchTier.Prefix, results[1].Tier);
        Assert.Equal(MatchTier.Block, results[2].Tier);
    }

    [Fact]
    public void Jaisu_typo_returns_watt_toolkit_with_default_leading_ratio()
    {
        var watt = Make("1", "Watt Toolkit", "jiasu");
        var jiaowu = Make("2", "教务系统", "jiaowuxitong");

        var results = Engine().Rank("jaisu", [watt, jiaowu], new JsonObject(), Now);

        Assert.NotEmpty(results);
        Assert.Equal("1", results[0].EntryId);
    }

    [Fact]
    public void Adjacent_swapped_prefix_typo_is_recovered()
    {
        var journal = Make("1", "家畜生态学报", "jiachushengtaixuebao");
        var eda = Make("2", "嘉立创EDA(专业版)", "jialichuang");

        var results = Engine().Rank("jaichu", [journal, eda], new JsonObject(), Now);

        Assert.NotEmpty(results);
        Assert.Equal("1", results[0].EntryId);
    }

    [Fact]
    public void Unswapped_prefix_noise_does_not_get_swap_reward()
    {
        var parameters = new MatchParameters();

        Assert.Equal(0, DefaultMatchEngine.ComputePrefixReward("zxcv", "zxcwanalyzer", parameters));

        var entry = Make("1", "随机工具", "zxcv");
        var results = Engine().Rank("zxcv", [entry], new JsonObject(), Now);
        Assert.Equal("1", Assert.Single(results).EntryId);
    }

    [Fact]
    public void Long_prefix_is_not_penalized_by_trailing_blocks()
    {
        var stm32 = Make("stm", "STM32CubeMX");
        var watt = Make("watt", "Watt Toolkit", "steam++");

        var results = Engine().Rank("stm", [watt, stm32], new JsonObject(), Now);

        Assert.Equal(["stm", "watt"], results.Select(result => result.EntryId));
        Assert.Equal(636.091, results[0].Score, 3);
    }

    [Fact]
    public void Relative_top_cluster_filters_scattered_letters()
    {
        var watt = Make("watt", "Watt Toolkit");
        var mathType = Make("math", "MathType 7");

        var results = Engine().Rank("watt", [watt, mathType], new JsonObject(), Now);

        Assert.Equal(["watt", "math"], results.Select(result => result.EntryId));
        Assert.Equal(681.455, results[0].Score, 3);
    }

    [Fact]
    public void Usage_boost_does_not_promote_lower_score_match()
    {
        var exact = Make("exact", "Exact", "vscode");
        var typo = Make("typo", "Fuzzy", "vscde");
        var state = StateWith("typo", 100000);

        var results = Engine(boostCap: 100).Rank("vscode", [typo, exact], state, Now);

        Assert.Equal(["exact", "typo"], results.Select(result => result.EntryId));
        Assert.Equal(1006, results[0].Score, 3);
    }

    [Fact]
    public void Usage_count_breaks_ties_and_is_capped()
    {
        var top = Make("top", "Top", "js");
        var popular = Make("popular", "Zeta", "jiasu");
        var rare = Make("rare", "Alpha", "jiasu");
        var state = StateWith(("popular", 100, null), ("rare", 1, null));

        var capped = Engine(boostCap: 20).Rank("js", [rare, popular, top], state, Now);
        Assert.Equal(["top", "popular", "rare"], capped.Select(result => result.EntryId));
        Assert.Equal(1002, capped[0].Score, 3);
        Assert.Equal(359.789, capped[1].Score, 3);

        var uncapped = Engine(boostCap: 0).Rank("js", [rare, popular, top], state, Now);
        Assert.Equal(["top", "rare", "popular"], uncapped.Select(result => result.EntryId));
    }

    [Fact]
    public void Equal_scores_are_ordered_by_first_letter()
    {
        var top = Make("top", "Top", "js");
        var beta = Make("beta", "Beta", "jiasu");
        var alpha = Make("alpha", "Alpha", "jiasu");

        var results = Engine().Rank("js", [beta, alpha, top], new JsonObject(), Now);

        Assert.Equal(["top", "alpha", "beta"], results.Select(result => result.EntryId));
    }

    [Fact]
    public void Decayed_effective_count_is_used_for_ranking()
    {
        var top = Make("top", "Top", "js");
        var decayed = Make("decayed", "Zulu", "jiasu");
        var fresh = Make("fresh", "Alpha", "jiasu");
        var state = StateWith(("decayed", 8, Now.AddDays(-7)), ("fresh", 2, Now));

        var results = Engine(halfLife: 7).Rank("js", [decayed, fresh, top], state, Now);

        Assert.Equal(["top", "decayed", "fresh"], results.Select(result => result.EntryId));
    }

    [Fact]
    public void Record_use_applies_lazy_decay_then_adds_one()
    {
        var engine = Engine(halfLife: 7);
        var state = StateWith("1", 8, Now.AddDays(-7));

        var updated = engine.RecordUse(state, "1", Now);

        Assert.Equal(5, engine.GetUsageDisplay(updated, "1")!.Value, 6);
        Assert.Equal(8, engine.GetUsageDisplay(state, "1")!.Value, 6);
    }

    [Fact]
    public void Record_use_from_never_used_entry_adds_one()
    {
        var engine = Engine();

        var updated = engine.RecordUse(new JsonObject(), "1", Now);

        Assert.Equal(1, engine.GetUsageDisplay(updated, "1")!.Value, 6);
        Assert.Null(engine.GetUsageDisplay(new JsonObject(), "1"));
        Assert.Null(engine.GetUsageDisplay(updated, "missing"));
    }

    [Fact]
    public void Multi_alias_entry_uses_best_alias()
    {
        var entry = Make("1", "加速", "zzzzzz", "jiasu");

        var result = Assert.Single(Engine().Rank("jiasu", [entry], new JsonObject(), Now));

        Assert.Equal(1005, result.Score, 3);
        Assert.Equal("jiasu", result.MatchedAlias);
    }

    [Fact]
    public void Unrelated_query_is_filtered_by_threshold()
    {
        var entry = Make("1", "加速", "jiasu", "加速");
        var engine = Engine();

        Assert.Empty(engine.Rank("zzzz", [entry], new JsonObject(), Now));
        Assert.Empty(engine.Rank("wxyz", [entry], new JsonObject(), Now));
    }

    [Fact]
    public void Empty_query_returns_no_results()
    {
        var entry = Make("1", "加速", "jiasu");
        var engine = Engine();

        Assert.Empty(engine.Rank(null!, [entry], new JsonObject(), Now));
        Assert.Empty(engine.Rank("", [entry], new JsonObject(), Now));
        Assert.Empty(engine.Rank("   ", [entry], new JsonObject(), Now));
    }

    [Fact]
    public void Whitespace_aliases_fall_back_to_name_and_symbols_are_normalized()
    {
        var entry = Make("1", "C++ 工具", "   ");
        var engine = Engine();

        Assert.Equal(799.4, Assert.Single(engine.Rank("c++", [entry], new JsonObject(), Now)).Score, 3);
        Assert.Equal(799.4, Assert.Single(engine.Rank("Ｃ＋＋", [entry], new JsonObject(), Now)).Score, 3);
    }

    [Fact]
    public void Empty_aliases_fall_back_to_name_for_matching()
    {
        var entry = Make("1", "微信", []);
        var engine = Engine();

        Assert.Equal(1002, Assert.Single(engine.Rank("微信", [entry], new JsonObject(), Now)).Score, 3);
        Assert.Equal(328.228, Assert.Single(engine.Rank("微", [entry], new JsonObject(), Now)).Score, 3);
    }

    [Fact]
    public void Entries_match_name_and_aliases()
    {
        var entry = Make("1", "WPS Office", "wps");
        var engine = Engine();

        var byName = Assert.Single(engine.Rank("office", [entry], new JsonObject(), Now));
        Assert.Equal("WPS Office", byName.MatchedAlias);
        Assert.Equal(363.34, byName.Score, 3);

        var byAliasOrName = Assert.Single(engine.Rank("wps", [entry], new JsonObject(), Now));
        Assert.Equal("wps", byAliasOrName.MatchedAlias);
        Assert.Equal(1003, byAliasOrName.Score, 3);
    }

    [Fact]
    public void Search_aliases_prefer_best_of_name_and_aliases()
    {
        var entry = Make("1", "WPS Office", "office");
        var engine = Engine();

        var exactAlias = Assert.Single(engine.Rank("office", [entry], new JsonObject(), Now));
        Assert.Equal("office", exactAlias.MatchedAlias);
        Assert.Equal(1006, exactAlias.Score, 3);

        var namePrefix = Assert.Single(engine.Rank("wps", [entry], new JsonObject(), Now));
        Assert.Equal("WPS Office", namePrefix.MatchedAlias);
        Assert.Equal(666.333, namePrefix.Score, 3);
    }

    [Fact]
    public void Empty_aliases_name_fallback_matches_typos_in_longer_name()
    {
        var entry = Make("1", "WPS Office", []);
        var engine = Engine(prefixSwap: 0);

        Assert.Equal(666.333, Assert.Single(engine.Rank("wps", [entry], new JsonObject(), Now)).Score, 3);
        Assert.Equal(258.004, Assert.Single(engine.Rank("wsp", [entry], new JsonObject(), Now)).Score, 3);
        Assert.Equal(337.006, Assert.Single(engine.Rank("offcie", [entry], new JsonObject(), Now)).Score, 3);
    }

    [Fact]
    public void Parameters_are_normalized()
    {
        var engine = new DefaultMatchEngine();
        engine.LoadSettings(new JsonObject { ["halfLifeDays"] = 0, ["boostCapPercent"] = 250, ["fuzzyThresholdPercent"] = 180 });
        var saved = engine.SaveSettings();
        Assert.Equal(1, saved["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(100, saved["boostCapPercent"]!.GetValue<double>());
        Assert.Equal(100, saved["fuzzyThresholdPercent"]!.GetValue<double>());

        engine.LoadSettings(new JsonObject { ["fuzzyThresholdPercent"] = -10 });
        saved = engine.SaveSettings();
        Assert.Equal(7, saved["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(20, saved["boostCapPercent"]!.GetValue<double>());
        Assert.Equal(0, saved["fuzzyThresholdPercent"]!.GetValue<double>());

        engine.LoadSettings(new JsonObject
        {
            ["halfLifeDays"] = "bad",
            ["boostCapPercent"] = "NaN",
            ["fuzzyThresholdPercent"] = "oops"
        });
        saved = engine.SaveSettings();
        Assert.Equal(7, saved["halfLifeDays"]!.GetValue<double>());
        Assert.Equal(20, saved["boostCapPercent"]!.GetValue<double>());
        Assert.Equal(50, saved["fuzzyThresholdPercent"]!.GetValue<double>());
    }

    [Fact]
    public void Transposition_wsp_matches_wps_by_default()
    {
        var entry = Make("1", "WPS", "wps");

        var result = Assert.Single(Engine(prefixSwap: 0).Rank("wsp", [entry], new JsonObject(), Now));

        Assert.Equal(380.896, result.Score, 3);
    }

    [Fact]
    public void Aligned_hits_are_unaffected_by_fuzzy_threshold()
    {
        var entry = Make("1", "Other", "ajia");

        var defaultMatched = Assert.Single(Engine().Rank("ai", [entry], new JsonObject(), Now));
        Assert.Equal("ajia", defaultMatched.MatchedAlias);
        Assert.Equal(281.705, defaultMatched.Score, 3);
        var disabledMatched = Assert.Single(Engine(fuzzy: 100).Rank("ai", [entry], new JsonObject(), Now));
        Assert.Equal(defaultMatched.Score, disabledMatched.Score, 3);

        var relaxed = Assert.Single(Engine(fuzzy: 40).Rank("ai", [entry], new JsonObject(), Now));
        Assert.Equal("ajia", relaxed.MatchedAlias);
        Assert.Equal(defaultMatched.Score, relaxed.Score, 3);
    }

    [Fact]
    public void High_fuzzy_threshold_still_keeps_aligned_hits()
    {
        var entry = Make("1", "加速", "jiasu");

        Assert.Equal(343.168, Assert.Single(Engine(fuzzy: 100).Rank("jaosu", [entry], new JsonObject(), Now)).Score, 3);

        var fallbackEntry = Make("2", "其他", "ajia");
        Assert.Single(Engine(fuzzy: 40).Rank("ai", [fallbackEntry], new JsonObject(), Now));
        var highThresholdMatched = Assert.Single(Engine(fuzzy: 100).Rank("ai", [fallbackEntry], new JsonObject(), Now));
        Assert.Equal(281.705, highThresholdMatched.Score, 3);
    }

    [Fact]
    public void Rank_is_pure_and_repeatable()
    {
        var entry = Make("1", "Accel", "jiasu");
        var entries = new List<Entry> { entry };
        var state = StateWith("1", 8, Now.AddDays(-3));
        var stateBefore = state.ToJsonString();
        var engine = Engine();

        var first = engine.Rank("jiasu", entries, state, Now);
        var second = engine.Rank("jiasu", entries, state, Now);

        Assert.Equal(
            first.Select(hit => (hit.EntryId, hit.Score, hit.MatchedAlias)),
            second.Select(hit => (hit.EntryId, hit.Score, hit.MatchedAlias)));
        Assert.Equal("Accel", entry.Name);
        Assert.Equal("jiasu", Assert.Single(entry.Aliases));
        Assert.Equal(stateBefore, state.ToJsonString());
    }

    [Theory]
    [InlineData("js", "jiasu", 359.789)]
    [InlineData("wjss", "wenjiansousuo", 338.510)]
    [InlineData("xnj", "xuniji", 371.038)]
    [InlineData("xxt", "xuexitong", 352.418)]
    [InlineData("txhy", "tengxunhuiyi", 342.602)]
    [InlineData("bdwp", "baiduwangpan", 342.602)]
    public void Pinyin_initials_match_blocks(string query, string alias, double expectedScore)
    {
        var entry = Make("1", "测试", alias);

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal(entry.Id, result.EntryId);
        Assert.Equal(alias, result.MatchedAlias);
        Assert.Equal(expectedScore, result.Score, 3);
    }

    [Fact]
    public void Short_pinyin_initials_can_match_by_syllable_alignment()
    {
        var entry = Make("1", "测试", "xuniji");

        var result = Assert.Single(Engine().Rank("xij", [entry], new JsonObject(), Now));
        Assert.Equal("xuniji", result.MatchedAlias);
        Assert.Equal(280.125, result.Score, 3);
    }

    [Theory]
    [InlineData("vivobgtj", 296.774)]
    [InlineData("vivobotj", 296.774)]
    public void Pinyin_initials_accept_all_minimal_segmentations(string query, double expectedScore)
    {
        var entry = Make("1", "测试", "vivobangongtaojian");

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal("vivobangongtaojian", result.MatchedAlias);
        Assert.Equal(expectedScore, result.Score, 3);
    }

    [Fact]
    public void Pinyin_initials_prefix_scores_below_exact()
    {
        var entry = Make("1", "测试", "wenjiansousuo");
        var engine = Engine();

        var exact = Assert.Single(engine.Rank("wjss", [entry], new JsonObject(), Now));
        var prefix = Assert.Single(engine.Rank("wjs", [entry], new JsonObject(), Now));

        Assert.Equal(338.510, exact.Score, 3);
        Assert.Equal(331.220, prefix.Score, 3);
        Assert.True(prefix.Score <= exact.Score);
    }

    [Fact]
    public void Misspelled_pinyin_aligns_via_segments()
    {
        var entry = Make("1", "加速", "jiasu");

        var result = Assert.Single(Engine(prefixSwap: 0).Rank("jaisu", [entry], new JsonObject(), Now));

        Assert.Equal("jiasu", result.MatchedAlias);
        Assert.Equal(379.078, result.Score, 3);
    }

    [Theory]
    [InlineData("zichuanyun", "zhichuanyun", 393.113)]
    [InlineData("tenxun", "tengxun", 371.463)]
    [InlineData("tenxunhuiyi", "tengxunhuiyi", 398.536)]
    [InlineData("feisu", "feishu", 360.577)]
    public void Fuzzy_pinyin_matches_through_block_degradation(string query, string alias, double expectedScore)
    {
        var entry = Make("1", "测试", alias);

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal(entry.Id, result.EntryId);
        Assert.Equal(alias, result.MatchedAlias);
        Assert.Equal(expectedScore, result.Score, 3);
    }

    [Fact]
    public void Short_queries_match_blocks_without_special_pinyin_folding()
    {
        var s = Make("s", "S", "s");
        var sh = Make("sh", "SH", "sh");
        var z = Make("z", "Z", "z");
        var zh = Make("zh", "ZH", "zh");
        var engine = Engine();
        var entries = new[] { sh, s, zh, z };

        var singleS = engine.Rank("s", entries, new JsonObject(), Now);
        Assert.Equal(["s", "sh"], singleS.Select(result => result.EntryId));
        Assert.Equal(1001, singleS[0].Score, 3);
        Assert.Equal(328.228, singleS[1].Score, 3);

        var twoS = engine.Rank("sh", entries, new JsonObject(), Now);
        Assert.Equal(["sh", "zh", "s"], twoS.Select(result => result.EntryId));
        Assert.Equal("sh", twoS[0].EntryId);
        Assert.Equal(1002, twoS[0].Score, 3);

        var singleZ = engine.Rank("z", entries, new JsonObject(), Now);
        Assert.Equal(["z", "zh"], singleZ.Select(result => result.EntryId));
        Assert.Equal(1001, singleZ[0].Score, 3);
        Assert.Equal(328.228, singleZ[1].Score, 3);
    }

    [Fact]
    public void Mixed_alphanumeric_blocks_match_by_initials()
    {
        var entry = Make("1", "3D建模", "3djianmo");

        var result = Assert.Single(Engine().Rank("3djm", [entry], new JsonObject(), Now));

        Assert.Equal(315.061, result.Score, 3);
    }

    [Theory]
    [InlineData("jiasu", "jiasu", 1005)]
    [InlineData("wx", "wx", 1002)]
    [InlineData("vscode", "vscode", 1006)]
    public void Exact_aliases_score_every_matched_block(string query, string alias, double expectedScore)
    {
        var entry = Make("1", "测试", alias);

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal(expectedScore, result.Score, 3);
        Assert.Equal(alias, result.MatchedAlias);
    }

    [Fact]
    public void Dep_typo_matches_deepseek_by_alignment()
    {
        var deepSeek = Make("deepseek", "DeepSeek", "ds");
        var qoder = Make("qoder", "Qoder CN");
        var edge = Make("edge", "Microsoft Edge", "浏览器", "liulanqi");
        var state = StateWith("qoder", 100);
        var engine = Engine();

        var dee = engine.Rank("dee", [qoder, edge, deepSeek], state, Now);
        Assert.Equal(["deepseek", "qoder", "edge"], dee.Select(result => result.EntryId));
        Assert.Equal(687.125, dee[0].Score, 3);

        var dep = engine.Rank("dep", [qoder, edge, deepSeek], state, Now);
        Assert.Equal(["deepseek", "qoder", "edge"], dep.Select(result => result.EntryId));
        Assert.Equal(284.338, dep[0].Score, 3);
    }
}
