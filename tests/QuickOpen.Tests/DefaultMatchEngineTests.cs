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

    private static DefaultMatchEngine Engine(double halfLife = 7, double boostCap = 20, double fuzzy = 50)
    {
        var engine = new DefaultMatchEngine();
        engine.LoadSettings(new JsonObject
        {
            ["halfLifeDays"] = halfLife,
            ["boostCapPercent"] = boostCap,
            ["fuzzyThresholdPercent"] = fuzzy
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

        Assert.Equal(3, specs.Count);
        Assert.Equal(["halfLifeDays", "boostCapPercent", "fuzzyThresholdPercent"], specs.Select(spec => spec.Key));
        Assert.Equal(7, specs[0].Default);
        Assert.Equal(1, specs[0].Min);
        Assert.Equal(20, specs[1].Default);
        Assert.Equal(0, specs[1].Min);
        Assert.Equal(100, specs[1].Max);
        Assert.Equal(50, specs[2].Default);
    }

    [Theory]
    [InlineData("jaosu", "jiasu", "Watt Toolkit", "jiasu")]
    [InlineData("vscidr", "vscode", "VS Code", "VS Code")]
    public void Fuzzy_typos_match_acceptance_cases(string query, string alias, string name, string expectedAlias)
    {
        var entry = Make("1", name, alias);

        var results = Engine().Rank(query, [entry], new JsonObject(), Now);

        var result = Assert.Single(results);
        Assert.Equal(entry.Id, result.EntryId);
        Assert.Equal(expectedAlias, result.MatchedAlias);
        Assert.InRange(result.Score, 20, 45);
    }

    [Fact]
    public void Single_letter_b_matches_prefix_aliases_in_ratio_order()
    {
        var bzhan = Make("1", "B站", "b站");
        var bilibili = Make("2", "哔哩哔哩", "bilibili");

        var results = Engine().Rank("b", [bilibili, bzhan], new JsonObject(), Now);

        Assert.Equal(2, results.Count);
        Assert.Equal("1", results[0].EntryId);
        Assert.Equal("2", results[1].EntryId);
        Assert.InRange(results[0].Score, 80, 95);
        Assert.InRange(results[1].Score, 80, 95);
        Assert.True(results[0].Score > results[1].Score);
    }

    [Fact]
    public void Normalization_handles_case_whitespace_and_full_width()
    {
        var entry = Make("1", "VS Code", "vscode");
        var bili = Make("2", "B站", "B站");
        var engine = Engine();

        Assert.Equal(100, Assert.Single(engine.Rank("  ＶＳＣＯＤＥ ", [entry], new JsonObject(), Now)).Score, 6);
        Assert.Equal(100, Assert.Single(engine.Rank("vscode", [entry], new JsonObject(), Now)).Score, 6);
        Assert.Equal(100, Assert.Single(engine.Rank("b站", [bili], new JsonObject(), Now)).Score, 6);
        Assert.InRange(Assert.Single(engine.Rank("ｂ", [Make("3", "Bili", "bilibili")], new JsonObject(), Now)).Score, 80, 95);
    }

    [Fact]
    public void Tiers_are_ordered_exact_prefix_contains_fuzzy()
    {
        var exact = Make("exact", "Exact", "vscode");
        var prefix = Make("prefix", "Prefix", "vscodehelper");
        var contains = Make("contains", "Contains", "myvscodeapp");
        var fuzzy = Make("fuzzy", "Fuzzy", "vscde");

        var results = Engine().Rank("vscode", [fuzzy, contains, prefix, exact], new JsonObject(), Now);

        Assert.Equal(["exact", "prefix", "contains", "fuzzy"], results.Select(result => result.EntryId));
        Assert.Equal(100, results[0].Score, 6);
        Assert.InRange(results[1].Score, 80, 95);
        Assert.InRange(results[2].Score, 60, 75);
        Assert.InRange(results[3].Score, 20, 45);
    }

    [Fact]
    public void Usage_boost_cannot_cross_match_tiers()
    {
        var exact = Make("exact", "Exact", "vscode");
        var fuzzy = Make("fuzzy", "Fuzzy", "vscde");
        var state = StateWith("fuzzy", 100000);

        var results = Engine(boostCap: 100).Rank("vscode", [fuzzy, exact], state, Now);

        Assert.Equal("exact", results[0].EntryId);
        Assert.Equal("fuzzy", results[1].EntryId);
    }

    [Fact]
    public void Usage_count_breaks_ties_within_same_tier_and_is_capped()
    {
        var popular = Make("popular", "Zeta", "jiasu");
        var rare = Make("rare", "Alpha", "jiasu");
        var state = StateWith(("popular", 100, null), ("rare", 1, null));

        var capped = Engine(boostCap: 20).Rank("jiasu", [rare, popular], state, Now);
        Assert.Equal("popular", capped[0].EntryId);
        Assert.Equal("rare", capped[1].EntryId);
        Assert.Equal(100, capped[0].Score, 6);

        var uncapped = Engine(boostCap: 0).Rank("jiasu", [rare, popular], state, Now);
        Assert.Equal("rare", uncapped[0].EntryId);
        Assert.Equal("popular", uncapped[1].EntryId);
    }

    [Fact]
    public void Usage_count_cannot_overtake_higher_match_score_within_same_tier()
    {
        var bzhan = Make("bzhan", "B站", "b站");
        var bilibili = Make("bilibili", "哔哩哔哩", "bilibili");
        var state = StateWith("bilibili", 100000);

        var results = Engine().Rank("b", [bilibili, bzhan], state, Now);

        Assert.Equal(["bzhan", "bilibili"], results.Select(result => result.EntryId));
        Assert.True(results[0].Score > results[1].Score);
    }

    [Fact]
    public void Equal_scores_are_ordered_by_first_letter()
    {
        var beta = Make("beta", "Beta", "jiasu");
        var alpha = Make("alpha", "Alpha", "jiasu");

        var results = Engine().Rank("jiasu", [beta, alpha], new JsonObject(), Now);

        Assert.Equal(["alpha", "beta"], results.Select(result => result.EntryId));
    }

    [Fact]
    public void Decayed_effective_count_is_used_for_ranking()
    {
        var decayed = Make("decayed", "Zulu", "jiasu");
        var fresh = Make("fresh", "Alpha", "jiasu");
        var state = StateWith(("decayed", 8, Now.AddDays(-7)), ("fresh", 4, Now));

        var results = Engine(halfLife: 7).Rank("jiasu", [decayed, fresh], state, Now);

        Assert.Equal(["fresh", "decayed"], results.Select(result => result.EntryId));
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

        Assert.Equal(100, result.Score, 6);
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

        Assert.InRange(Assert.Single(engine.Rank("c++", [entry], new JsonObject(), Now)).Score, 80, 95);
        Assert.InRange(Assert.Single(engine.Rank("Ｃ＋＋", [entry], new JsonObject(), Now)).Score, 80, 95);
    }

    [Fact]
    public void Empty_aliases_fall_back_to_name_for_matching()
    {
        var entry = Make("1", "微信", []);
        var engine = Engine();

        Assert.Equal(100, Assert.Single(engine.Rank("微信", [entry], new JsonObject(), Now)).Score, 6);
        Assert.InRange(Assert.Single(engine.Rank("微", [entry], new JsonObject(), Now)).Score, 80, 95);
    }

    [Fact]
    public void Entries_match_name_and_aliases()
    {
        var entry = Make("1", "WPS Office", "wps");
        var engine = Engine();

        var byAlias = Assert.Single(engine.Rank("wps", [entry], new JsonObject(), Now));
        Assert.Equal("wps", byAlias.MatchedAlias);
        Assert.Equal(100, byAlias.Score, 6);

        var byName = Assert.Single(engine.Rank("office", [entry], new JsonObject(), Now));
        Assert.Equal("WPS Office", byName.MatchedAlias);
        Assert.InRange(byName.Score, 60, 75);
    }

    [Fact]
    public void Search_aliases_prefer_best_of_name_and_aliases()
    {
        var entry = Make("1", "WPS Office", "office");
        var engine = Engine();

        var exactAlias = Assert.Single(engine.Rank("office", [entry], new JsonObject(), Now));
        Assert.Equal("office", exactAlias.MatchedAlias);
        Assert.Equal(100, exactAlias.Score, 6);

        var namePrefix = Assert.Single(engine.Rank("wps", [entry], new JsonObject(), Now));
        Assert.Equal("WPS Office", namePrefix.MatchedAlias);
        Assert.InRange(namePrefix.Score, 80, 95);
    }

    [Fact]
    public void Empty_aliases_name_fallback_matches_typo_in_longer_name()
    {
        var entry = Make("1", "WPS Office", []);
        var engine = Engine();

        Assert.InRange(Assert.Single(engine.Rank("wps", [entry], new JsonObject(), Now)).Score, 80, 95);
        Assert.InRange(Assert.Single(engine.Rank("wsp", [entry], new JsonObject(), Now)).Score, 20, 45);
        Assert.InRange(Assert.Single(engine.Rank("offcie", [entry], new JsonObject(), Now)).Score, 20, 45);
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

        var result = Assert.Single(Engine().Rank("wsp", [entry], new JsonObject(), Now));

        Assert.InRange(result.Score, 20, 45);
    }

    [Fact]
    public void Fuzzy_threshold_controls_weak_matches()
    {
        var entry = Make("1", "Other", "wpsoffice");

        Assert.Empty(Engine().Rank("wxy", [entry], new JsonObject(), Now));

        var relaxed = Engine(fuzzy: 30).Rank("wxy", [entry], new JsonObject(), Now);
        var result = Assert.Single(relaxed);
        Assert.Equal("wpsoffice", result.MatchedAlias);
        Assert.InRange(result.Score, 20, 45);
    }

    [Fact]
    public void Default_threshold_does_not_pull_in_unrelated_weak_matches()
    {
        var watt = Make("watt", "Watt Toolkit", []);
        var mathType = Make("math", "MathType 7", []);

        var results = Engine().Rank("watt", [watt, mathType], new JsonObject(), Now);

        var result = Assert.Single(results);
        Assert.Equal("watt", result.EntryId);
    }

    [Fact]
    public void Threshold_high_enough_disables_fuzzy_matching()
    {
        var entry = Make("1", "加速", "jiasu");

        Assert.Single(Engine(fuzzy: 59).Rank("jaosu", [entry], new JsonObject(), Now));
        Assert.Empty(Engine(fuzzy: 61).Rank("jaosu", [entry], new JsonObject(), Now));
        Assert.Empty(Engine(fuzzy: 100).Rank("jaosu", [entry], new JsonObject(), Now));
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
    [InlineData("js", "jiasu")]
    [InlineData("wjss", "wenjiansousuo")]
    [InlineData("xnj", "xuniji")]
    [InlineData("xij", "xuniji")]
    [InlineData("xxt", "xuexitong")]
    [InlineData("txhy", "tengxunhuiyi")]
    [InlineData("bdwp", "baiduwangpan")]
    public void Pinyin_initials_match_aliases(string query, string alias)
    {
        var entry = Make("1", "测试", alias);

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal(entry.Id, result.EntryId);
        Assert.Equal(alias, result.MatchedAlias);
        Assert.Equal(60, result.Score, 6);
    }

    [Theory]
    [InlineData("vivobgtj")]
    [InlineData("vivobotj")]
    public void Pinyin_initials_accept_all_minimal_segmentations(string query)
    {
        var entry = Make("1", "测试", "vivobangongtaojian");

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal("vivobangongtaojian", result.MatchedAlias);
        Assert.Equal(60, result.Score, 6);
    }

    [Fact]
    public void Pinyin_initials_prefix_scores_below_exact()
    {
        var entry = Make("1", "测试", "wenjiansousuo");
        var engine = Engine();

        var exact = Assert.Single(engine.Rank("wjss", [entry], new JsonObject(), Now));
        var prefix = Assert.Single(engine.Rank("wjs", [entry], new JsonObject(), Now));

        Assert.Equal(60, exact.Score, 6);
        Assert.InRange(prefix.Score, 50, 60);
        Assert.True(prefix.Score < exact.Score);
    }

    [Fact]
    public void Unsegmentable_query_does_not_enter_initials_tier()
    {
        var entry = Make("1", "测试", "bangzhu");
        var engine = Engine();

        var initials = Assert.Single(engine.Rank("bz", [entry], new JsonObject(), Now));
        Assert.Equal(60, initials.Score, 6);

        var results = engine.Rank("bzhan", [entry], new JsonObject(), Now);
        Assert.DoesNotContain(results, result => result.Score >= 50);
    }

    [Fact]
    public void Misspelled_pinyin_stays_in_fuzzy_tier()
    {
        var entry = Make("1", "加速", "jiasu");

        var result = Assert.Single(Engine().Rank("jaisu", [entry], new JsonObject(), Now));

        Assert.Equal("jiasu", result.MatchedAlias);
        Assert.InRange(result.Score, 20, 45);
    }

    [Theory]
    [InlineData("zichuanyun", "zhichuanyun")]
    [InlineData("tenxun", "tengxun")]
    [InlineData("tenxunhuiyi", "tengxunhuiyi")]
    [InlineData("feisu", "feishu")]
    public void Fuzzy_pinyin_matches_land_in_upper_fuzzy_band(string query, string alias)
    {
        var entry = Make("1", "测试", alias);

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal(entry.Id, result.EntryId);
        Assert.Equal(alias, result.MatchedAlias);
        Assert.InRange(result.Score, 35, 45);
    }

    [Fact]
    public void Fuzzy_pinyin_normalization_is_disabled_for_short_queries()
    {
        var s = Make("s", "S", "s");
        var sh = Make("sh", "SH", "sh");
        var z = Make("z", "Z", "z");
        var zh = Make("zh", "ZH", "zh");
        var engine = Engine();
        var entries = new[] { sh, s, zh, z };

        var singleS = engine.Rank("s", entries, new JsonObject(), Now);
        Assert.Equal(["s", "sh"], singleS.Select(result => result.EntryId));
        Assert.Equal(100, singleS[0].Score, 6);
        Assert.InRange(singleS[1].Score, 80, 95);

        var twoS = engine.Rank("sh", entries, new JsonObject(), Now);
        var shHit = Assert.Single(twoS);
        Assert.Equal("sh", shHit.EntryId);
        Assert.Equal(100, shHit.Score, 6);

        var singleZ = engine.Rank("z", entries, new JsonObject(), Now);
        Assert.Equal(["z", "zh"], singleZ.Select(result => result.EntryId));
        Assert.Equal(100, singleZ[0].Score, 6);
        Assert.InRange(singleZ[1].Score, 80, 95);
    }

    [Fact]
    public void Mixed_alphanumeric_aliases_are_skipped_by_initials()
    {
        var entry = Make("1", "3D建模", "3djianmo");

        var results = Engine().Rank("3djm", [entry], new JsonObject(), Now);

        Assert.DoesNotContain(results, result => result.Score >= 50);
    }

    [Theory]
    [InlineData("jiasu", "jiasu")]
    [InlineData("wx", "wx")]
    [InlineData("vscode", "vscode")]
    public void Exact_aliases_remain_full_score(string query, string alias)
    {
        var entry = Make("1", "测试", alias);

        var result = Assert.Single(Engine().Rank(query, [entry], new JsonObject(), Now));

        Assert.Equal(100, result.Score, 6);
        Assert.Equal(alias, result.MatchedAlias);
    }

    [Fact]
    public void Midword_fuzzy_noise_does_not_outrank_prefix_typo()
    {
        var deepSeek = Make("deepseek", "DeepSeek", "ds");
        var qoder = Make("qoder", "Qoder CN");
        var edge = Make("edge", "Microsoft Edge", "浏览器", "liulanqi");
        var state = StateWith("qoder", 100);
        var engine = Engine();

        var dee = Assert.Single(engine.Rank("dee", [qoder, edge, deepSeek], state, Now));
        Assert.Equal("deepseek", dee.EntryId);
        Assert.InRange(dee.Score, 80, 95);

        var dep = Assert.Single(engine.Rank("dep", [qoder, edge, deepSeek], state, Now));
        Assert.Equal("deepseek", dep.EntryId);
        Assert.InRange(dep.Score, 20, 45);
    }
}
