namespace Flow.Launcher.Plugin.QuickOpen.Matching;

public enum MatchTier
{
    None = 0,
    Exact = 1,
    Prefix = 2,
    Block = 3,
    Fuzzy = 4
}

internal static class TierScoreConfig
{
    internal const double L1Base = 1000.0;
    internal const double L1MaxAliasLengthBonus = 50.0;
    internal const double L2Base = 500.0;
    internal const double L2Span = 499.0;
    internal const double L3Base = 100.0;
    internal const double L3Span = 399.0;
    internal const double L4Max = 99.0;
    internal const double L4MaxEpsilon = 1e-9;

    internal const double L3BlockScale = 60.0;
    internal const double L3WeightFull = 0.30;
    internal const double L3WeightFuzzy = 0.15;
    internal const double L3WeightBlock = 0.20;
    internal const double L3WeightCoverage = 0.15;
    internal const double L3WeightInitial = 0.10;
    internal const double L3WeightLength = 0.10;
    internal const double L3InitialismBonus = 0.08;
    internal const double PinyinFallbackScale = 0.90;

    internal const double L4BlockScale = 30.0;
    internal const double L4WeightFuzzy = 0.60;
    internal const double L4WeightBlock = 0.25;
    internal const double L4WeightLength = 0.15;

    internal const double EnglishWeightFull = 0.45;
    internal const double EnglishWeightFuzzy = 0.15;
    internal const double EnglishWeightCoverage = 0.20;
    internal const double EnglishWeightSwap = 0.05;
    internal const double EnglishWeightLength = 0.15;
    internal const double EnglishQualityScale = 0.88;
}
