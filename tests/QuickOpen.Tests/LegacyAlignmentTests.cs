using Flow.Launcher.Plugin.QuickOpen.Matching;

namespace QuickOpen.Tests;

public class LegacyAlignmentTests
{
    [Fact]
    public void Main_and_legacy_alignment_scores_are_equivalent_for_short_aliases()
    {
        var aliasBlocks = Enumerable.Range(0, 40)
            .Select(index => ((char)('a' + index % 26)).ToString())
            .ToArray();
        string[] queryBlocks = ["a", "b", "c"];

        var parameters = new MatchParameters();
        var main = AlignmentScorer.ScoreAlignment(queryBlocks, aliasBlocks, 0, parameters);
        var legacy = AlignmentScorer.ScoreAlignmentLegacy(queryBlocks, aliasBlocks, 0, parameters);

        Assert.NotNull(main);
        Assert.NotNull(legacy);
        Assert.Equal(main!.Value, legacy!.Value, 6);
    }

    [Fact]
    public void Overlong_alias_blocks_fall_back_to_legacy_and_score()
    {
        var aliasBlocks = Enumerable.Range(0, 65)
            .Select(index => ((char)('a' + index % 26)).ToString())
            .ToArray();
        string[] queryBlocks = ["a"];

        var score = AlignmentScorer.ScoreAlignment(queryBlocks, aliasBlocks, 0, new MatchParameters());

        Assert.NotNull(score);
        Assert.True(score!.Value > 0);
    }
}
