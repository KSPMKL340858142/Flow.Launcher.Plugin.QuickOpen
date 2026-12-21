namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal sealed class MatchParameters
{
    public double HalfLifeDays { get; set; } = 7;

    public double BoostCapPercent { get; set; } = 20;

    public double FuzzyThresholdPercent { get; set; } = 50;

    public double LeadingRatio { get; set; } = 0.09;

    public double AdjacentPairBonus { get; set; } = 5;

    public double NonAdjacentPairBonus { get; set; } = 1;

    public double CompletenessWeight { get; set; } = 20;

    public double PrefixRewardWeight { get; set; } = 30;

    public double ExactSyllableScorePerChar { get; set; } = 25;

    public double InitialLetterScore { get; set; } = 50;

    public double InnerLetterScore { get; set; } = 25;

    public double AdjacentSwapScore { get; set; } = 25;

    public double SoftmaxTemperature { get; set; } = 1;

    public double PositionDecayExponent { get; set; } = 0.5;

    public double FuzzyBase { get; set; } = 20;

    public double FuzzyRange { get; set; } = 25;

    public double NonBoundaryFuzzyPenalty { get; set; } = 0.2;

    public double MaxPinyinSyllableLength { get; set; } = 6;

    public double UsageDecayBase { get; set; } = 0.5;

    public double PrefixSwapFactor { get; set; } = 0.5;

    public void Normalize()
    {
        HalfLifeDays = ClampOrDefault(HalfLifeDays, 7, 1, double.MaxValue);
        BoostCapPercent = ClampOrDefault(BoostCapPercent, 20, 0, 100);
        FuzzyThresholdPercent = ClampOrDefault(FuzzyThresholdPercent, 50, 0, 100);
        LeadingRatio = ClampOrDefault(LeadingRatio, 0.09, 0, 1);
        AdjacentPairBonus = ClampOrDefault(AdjacentPairBonus, 5, 0, 1000);
        NonAdjacentPairBonus = ClampOrDefault(NonAdjacentPairBonus, 1, 0, 1000);
        CompletenessWeight = ClampOrDefault(CompletenessWeight, 20, 0, 1000);
        PrefixRewardWeight = ClampOrDefault(PrefixRewardWeight, 30, 0, 1000);
        ExactSyllableScorePerChar = ClampOrDefault(ExactSyllableScorePerChar, 25, 0, 1000);
        InitialLetterScore = ClampOrDefault(InitialLetterScore, 50, 0, 1000);
        InnerLetterScore = ClampOrDefault(InnerLetterScore, 25, 0, 1000);
        AdjacentSwapScore = ClampOrDefault(AdjacentSwapScore, 25, 0, 1000);
        SoftmaxTemperature = ClampOrDefault(SoftmaxTemperature, 1, 0.1, 100);
        PositionDecayExponent = ClampOrDefault(PositionDecayExponent, 0.5, 0, 10);
        FuzzyBase = ClampOrDefault(FuzzyBase, 20, 0, 1000);
        FuzzyRange = ClampOrDefault(FuzzyRange, 25, 0, 1000);
        NonBoundaryFuzzyPenalty = ClampOrDefault(NonBoundaryFuzzyPenalty, 0.2, 0, 1);
        MaxPinyinSyllableLength = ClampOrDefault(MaxPinyinSyllableLength, 6, 1, 16);
        UsageDecayBase = ClampOrDefault(UsageDecayBase, 0.5, 0.01, 1);
        PrefixSwapFactor = ClampOrDefault(PrefixSwapFactor, 0.5, 0, 1);
    }

    public MatchParameters Clone() => new()
    {
        HalfLifeDays = HalfLifeDays,
        BoostCapPercent = BoostCapPercent,
        FuzzyThresholdPercent = FuzzyThresholdPercent,
        LeadingRatio = LeadingRatio,
        AdjacentPairBonus = AdjacentPairBonus,
        NonAdjacentPairBonus = NonAdjacentPairBonus,
        CompletenessWeight = CompletenessWeight,
        PrefixRewardWeight = PrefixRewardWeight,
        ExactSyllableScorePerChar = ExactSyllableScorePerChar,
        InitialLetterScore = InitialLetterScore,
        InnerLetterScore = InnerLetterScore,
        AdjacentSwapScore = AdjacentSwapScore,
        SoftmaxTemperature = SoftmaxTemperature,
        PositionDecayExponent = PositionDecayExponent,
        FuzzyBase = FuzzyBase,
        FuzzyRange = FuzzyRange,
        NonBoundaryFuzzyPenalty = NonBoundaryFuzzyPenalty,
        MaxPinyinSyllableLength = MaxPinyinSyllableLength,
        UsageDecayBase = UsageDecayBase,
        PrefixSwapFactor = PrefixSwapFactor
    };

    private static double ClampOrDefault(double value, double defaultValue, double min, double max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return defaultValue;
        }

        return Math.Clamp(value, min, max);
    }
}
