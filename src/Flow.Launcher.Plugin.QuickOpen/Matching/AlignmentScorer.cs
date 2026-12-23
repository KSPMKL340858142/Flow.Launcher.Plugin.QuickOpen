using System.Collections.Generic;
using System.Numerics;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class AlignmentScorer
{
    [ThreadStatic] private static Dictionary<(int Last, int Count), AlignmentPath>? _statesBuffer;
    [ThreadStatic] private static Dictionary<(int Last, int Count), AlignmentPath>? _nextBuffer;
    [ThreadStatic] private static List<(int Index, double Base)>[]? _optionsBuffer;

    internal const long MaxAlignmentCells = 1024;

    internal static double? ScoreAlignment(
        string[] queryBlocks,
        string[] aliasBlocks,
        double prefixReward,
        MatchParameters parameters,
        bool strongOnly = false)
    {
        var queryCount = queryBlocks.Length;
        var blockCount = aliasBlocks.Length;
        if (queryCount == 0 || blockCount == 0)
        {
            return null;
        }

        if ((long)queryCount * blockCount > MaxAlignmentCells)
        {
            return null;
        }

        if (blockCount > 64)
        {
            return ScoreAlignmentLegacy(queryBlocks, aliasBlocks, prefixReward, parameters, strongOnly);
        }

        var useBuffers = queryCount <= 32 && blockCount <= 64;

        List<(int Index, double Base)>[] options;
        if (useBuffers)
        {
            var optionsBuffer = _optionsBuffer;
            if (optionsBuffer is null || optionsBuffer.Length < queryCount)
            {
                optionsBuffer = new List<(int Index, double Base)>[queryCount];
                for (var i = 0; i < queryCount; i++)
                {
                    optionsBuffer[i] = [];
                }
                _optionsBuffer = optionsBuffer;
            }
            else
            {
                for (var i = 0; i < queryCount; i++)
                {
                    optionsBuffer[i].Clear();
                }
            }
            options = optionsBuffer;
        }
        else
        {
            options = new List<(int Index, double Base)>[queryCount];
            for (var i = 0; i < queryCount; i++)
            {
                options[i] = [];
            }
        }
        for (var i = 0; i < queryCount; i++)
        {
            for (var j = 1; j <= blockCount; j++)
            {
                if (strongOnly && !HasStrongRelation(queryBlocks[i], aliasBlocks[j - 1]))
                {
                    continue;
                }

                var baseScore = GetTokenMatchScore(queryBlocks[i], aliasBlocks[j - 1], j, blockCount, parameters);
                if (baseScore > 0)
                {
                    options[i].Add((j, baseScore));
                }
            }
        }
        Dictionary<(int Last, int Count), AlignmentPath> states;
        Dictionary<(int Last, int Count), AlignmentPath>? next = null;
        if (useBuffers)
        {
            var statesBuffer = _statesBuffer;
            if (statesBuffer is null)
            {
                statesBuffer = new Dictionary<(int Last, int Count), AlignmentPath>(64);
                _statesBuffer = statesBuffer;
            }
            else
            {
                statesBuffer.Clear();
            }

            var nextBuffer = _nextBuffer;
            if (nextBuffer is null)
            {
                nextBuffer = new Dictionary<(int Last, int Count), AlignmentPath>(64);
                _nextBuffer = nextBuffer;
            }
            else
            {
                nextBuffer.Clear();
            }

            states = statesBuffer;
            next = nextBuffer;
            states[(0, 0)] = default;
        }
        else
        {
            states = new Dictionary<(int Last, int Count), AlignmentPath>
            {
                [(0, 0)] = default
            };
        }

        for (var i = 0; i < queryCount; i++)
        {
            if (options[i].Count == 0)
            {
                continue;
            }

            var currentNext = useBuffers
                ? next!
                : new Dictionary<(int Last, int Count), AlignmentPath>(states.Count * 2 + 1);
            if (useBuffers)
            {
                currentNext.Clear();
            }

            foreach (var pair in states)
            {
                currentNext[pair.Key] = pair.Value;
            }

            foreach (var path in states.Values)
            {
                foreach (var option in options[i])
                {
                    var optionBit = 1UL << (option.Index - 1);
                    if ((path.Occupied & optionBit) != 0)
                    {
                        continue;
                    }

                    var adjacentIncrement = option.Index > 1 && (path.Occupied & (1UL << (option.Index - 2))) != 0 ? 1 : 0;
                    var lowerOccupied = path.Occupied & (optionBit - 1);
                    var nonAdjacentIncrement = BitOperations.PopCount(lowerOccupied) - adjacentIncrement;

                    var adjacentPairs = path.AdjacentPairs + adjacentIncrement;
                    var nonAdjacentPairs = path.NonAdjacentPairs + nonAdjacentIncrement;
                    var maxBase = path.MaxBase;
                    var weightSum = path.WeightSum;
                    var weightedSum = path.WeightedSum;
                    AddBaseToSummary(ref maxBase, ref weightSum, ref weightedSum, option.Base, parameters.SoftmaxTemperature);
                    var count = path.Count + 1;
                    var candidateScore = ComputeAlignmentScore(
                        maxBase,
                        weightSum,
                        weightedSum,
                        adjacentPairs,
                        nonAdjacentPairs,
                        blockCount,
                        prefixReward,
                        parameters);
                    var key = (option.Index, count);
                    if (!currentNext.TryGetValue(key, out var existing) || candidateScore > existing.Score)
                    {
                        currentNext[key] = new AlignmentPath
                        {
                            Occupied = path.Occupied | optionBit,
                            Count = count,
                            AdjacentPairs = adjacentPairs,
                            NonAdjacentPairs = nonAdjacentPairs,
                            MaxBase = maxBase,
                            WeightSum = weightSum,
                            WeightedSum = weightedSum,
                            Score = candidateScore
                        };
                    }
                }
            }

            if (useBuffers)
            {
                next = states;
                states = currentNext;
            }
            else
            {
                states = currentNext;
            }
        }

        var best = double.NegativeInfinity;
        foreach (var path in states.Values)
        {
            if (path.Count > 0 && path.Score > best)
            {
                best = path.Score;
            }
        }

        return double.IsNegativeInfinity(best) ? null : best;
    }

    internal static double? ScoreAlignmentLegacy(
        string[] queryBlocks,
        string[] aliasBlocks,
        double prefixReward,
        MatchParameters parameters,
        bool strongOnly = false)
    {
        var queryCount = queryBlocks.Length;
        var blockCount = aliasBlocks.Length;
        if (queryCount == 0 || blockCount == 0)
        {
            return null;
        }

        var options = new List<(int Index, double Base)>[queryCount];
        for (var i = 0; i < queryCount; i++)
        {
            options[i] = [];
            for (var j = 1; j <= blockCount; j++)
            {
                if (strongOnly && !HasStrongRelation(queryBlocks[i], aliasBlocks[j - 1]))
                {
                    continue;
                }

                var baseScore = GetTokenMatchScore(queryBlocks[i], aliasBlocks[j - 1], j, blockCount, parameters);
                if (baseScore > 0)
                {
                    options[i].Add((j, baseScore));
                }
            }
        }

        var states = new Dictionary<(int Last, int Count), LegacyAlignmentPath>
        {
            [(0, 0)] = new()
            {
                Bases = [],
                Positions = [],
                AdjacentPairs = 0,
                NonAdjacentPairs = 0,
                Score = 0
            }
        };

        for (var i = 0; i < queryCount; i++)
        {
            var next = new Dictionary<(int Last, int Count), LegacyAlignmentPath>(states);
            foreach (var path in states.Values)
            {
                foreach (var option in options[i])
                {
                    if (path.Positions.Contains(option.Index))
                    {
                        continue;
                    }

                    var adjacentIncrement = 0;
                    var nonAdjacentIncrement = 0;
                    foreach (var position in path.Positions)
                    {
                        if (option.Index == position + 1)
                        {
                            adjacentIncrement++;
                        }
                        else if (position < option.Index)
                        {
                            nonAdjacentIncrement++;
                        }
                    }

                    var adjacentPairs = path.AdjacentPairs + adjacentIncrement;
                    var nonAdjacentPairs = path.NonAdjacentPairs + nonAdjacentIncrement;
                    var bases = new List<double>(path.Bases) { option.Base };
                    var positions = new List<int>(path.Positions) { option.Index };
                    var candidateScore = ComputeAlignmentScoreLegacy(
                        bases,
                        adjacentPairs,
                        nonAdjacentPairs,
                        blockCount,
                        prefixReward,
                        parameters);
                    var key = (option.Index, positions.Count);
                    if (!next.TryGetValue(key, out var existing) || candidateScore > existing.Score)
                    {
                        next[key] = new LegacyAlignmentPath
                        {
                            Bases = bases,
                            Positions = positions,
                            AdjacentPairs = adjacentPairs,
                            NonAdjacentPairs = nonAdjacentPairs,
                            Score = candidateScore
                        };
                    }
                }
            }

            states = next;
        }

        var best = double.NegativeInfinity;
        foreach (var path in states.Values)
        {
            if (path.Positions.Count > 0 && path.Score > best)
            {
                best = path.Score;
            }
        }

        return double.IsNegativeInfinity(best) ? null : best;
    }

    private static void AddBaseToSummary(ref double max, ref double weightSum, ref double weightedSum, double x, double temperature)
    {
        if (x > max)
        {
            var factor = Math.Exp((max - x) / temperature);
            weightSum *= factor;
            weightedSum *= factor;
            max = x;
            weightSum += 1.0;
            weightedSum += x;
        }
        else
        {
            var weight = Math.Exp((x - max) / temperature);
            weightSum += weight;
            weightedSum += weight * x;
        }
    }

    private static double ComputeAlignmentScore(
        double maxBase,
        double weightSum,
        double weightedSum,
        int adjacentPairs,
        int nonAdjacentPairs,
        int aliasBlockCount,
        double prefixReward,
        MatchParameters parameters)
    {
        var aggregated = weightSum > 0 ? weightedSum / weightSum : maxBase;
        return aggregated
            + parameters.AdjacentPairBonus * adjacentPairs
            + parameters.NonAdjacentPairBonus * nonAdjacentPairs
            + parameters.CompletenessWeight * (adjacentPairs + 1) / aliasBlockCount
            + prefixReward;
    }

    private static double ComputeAlignmentScoreLegacy(
        IReadOnlyList<double> bases,
        int adjacentPairs,
        int nonAdjacentPairs,
        int aliasBlockCount,
        double prefixReward,
        MatchParameters parameters)
    {
        var maxBase = bases[0];
        for (var i = 1; i < bases.Count; i++)
        {
            if (bases[i] > maxBase)
            {
                maxBase = bases[i];
            }
        }

        var weightSum = 0.0;
        var weightedSum = 0.0;
        foreach (var value in bases)
        {
            var weight = Math.Exp((value - maxBase) / parameters.SoftmaxTemperature);
            weightSum += weight;
            weightedSum += weight * value;
        }

        var aggregated = weightSum > 0 ? weightedSum / weightSum : maxBase;
        return aggregated
            + parameters.AdjacentPairBonus * adjacentPairs
            + parameters.NonAdjacentPairBonus * nonAdjacentPairs
            + parameters.CompletenessWeight * (adjacentPairs + 1) / aliasBlockCount
            + prefixReward;
    }

    private static double GetTokenMatchScore(string queryBlock, string aliasBlock, int blockOrdinal, int blockCount, MatchParameters parameters)
    {
        if (string.Equals(queryBlock, aliasBlock, StringComparison.Ordinal) && aliasBlock.Length >= 2)
        {
            return parameters.ExactSyllableScorePerChar * aliasBlock.Length;
        }

        double baseScore;
        if (queryBlock.Length == 1 && aliasBlock[0] == queryBlock[0])
        {
            baseScore = parameters.InitialLetterScore;
        }
        else if (aliasBlock.Contains(queryBlock, StringComparison.Ordinal))
        {
            baseScore = parameters.InnerLetterScore;
        }
        else if (AreAdjacentSwapped(queryBlock, aliasBlock))
        {
            baseScore = parameters.AdjacentSwapScore;
        }
        else
        {
            return 0;
        }

        var decay = Math.Pow((double)(blockCount - blockOrdinal) / blockCount, parameters.PositionDecayExponent);
        return baseScore * decay;
    }

    internal static bool HasStrongRelation(string queryBlock, string aliasBlock)
    {
        if (string.Equals(queryBlock, aliasBlock, StringComparison.Ordinal) && aliasBlock.Length >= 2)
        {
            return true;
        }

        if (queryBlock.Length == 1 && aliasBlock.Length > 0 && aliasBlock[0] == queryBlock[0])
        {
            return true;
        }

        if (aliasBlock.Contains(queryBlock, StringComparison.Ordinal))
        {
            return queryBlock.Length >= 2;
        }

        return AreAdjacentSwapped(queryBlock, aliasBlock);
    }

    internal static bool AreAdjacentSwapped(string left, string right)    {
        if (left.Length != right.Length || left.Length < 2)
        {
            return false;
        }

        for (var i = 0; i < left.Length - 1; i++)
        {
            if (left[i] == right[i])
            {
                continue;
            }

            if (left[i] != right[i + 1] || left[i + 1] != right[i])
            {
                return false;
            }

            for (var k = i + 2; k < left.Length; k++)
            {
                if (left[k] != right[k])
                {
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private readonly struct AlignmentPath
    {
        public ulong Occupied { get; init; }
        public int Count { get; init; }
        public int AdjacentPairs { get; init; }
        public int NonAdjacentPairs { get; init; }
        public double MaxBase { get; init; }
        public double WeightSum { get; init; }
        public double WeightedSum { get; init; }
        public double Score { get; init; }
    }

    private sealed class LegacyAlignmentPath
    {
        public required List<double> Bases { get; init; }
        public required List<int> Positions { get; init; }
        public required int AdjacentPairs { get; init; }
        public required int NonAdjacentPairs { get; init; }
        public required double Score { get; init; }
    }
}
