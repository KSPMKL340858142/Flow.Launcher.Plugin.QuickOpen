using Flow.Launcher.Plugin.QuickOpen.Matching;

namespace QuickOpen.Tests;

public class BlockSegmenterTests
{
    [Fact]
    public void Long_input_falls_back_to_single_character_blocks()
    {
        var blocks = BlockSegmenter.SegmentBlocks(new string('x', 10000), 6);

        var only = Assert.Single(blocks);
        Assert.Equal(10000, only.Length);
        Assert.All(only, token => Assert.Equal("x", token));
    }

    [Fact]
    public void Ambiguous_input_is_capped_at_max_variants()
    {
        var overLength = BlockSegmenter.SegmentBlocks(string.Concat(Enumerable.Repeat("fangan", 12)), 6);
        Assert.InRange(overLength.Count, 1, BlockSegmenter.MaxVariants);

        var ambiguousWithinLimit = BlockSegmenter.SegmentBlocks(string.Concat(Enumerable.Repeat("fangan", 5)), 6);
        Assert.Equal(BlockSegmenter.MaxVariants, ambiguousWithinLimit.Count);
    }

    [Fact]
    public void Normal_inputs_keep_existing_results()
    {
        var jiachu = BlockSegmenter.SegmentBlocks("jiachu", 6);
        Assert.Contains(jiachu, variant => variant.SequenceEqual(["jia", "chu"]));

        var fangan = BlockSegmenter.SegmentBlocks("fangan", 6);
        Assert.Equal(2, fangan.Count);
        Assert.Contains(fangan, variant => variant.SequenceEqual(["fang", "an"]));
        Assert.Contains(fangan, variant => variant.SequenceEqual(["fan", "gan"]));
    }

    [Fact]
    public void Concurrent_calls_are_thread_safe()
    {
        Parallel.For(0, 8, _ =>
        {
            for (var i = 0; i < 100; i++)
            {
                Assert.Equal(2, BlockSegmenter.SegmentBlocks("fangan", 6).Count);
                Assert.Contains(BlockSegmenter.SegmentBlocks("jiachu", 6), variant => variant.SequenceEqual(["jia", "chu"]));
            }
        });
    }
}
