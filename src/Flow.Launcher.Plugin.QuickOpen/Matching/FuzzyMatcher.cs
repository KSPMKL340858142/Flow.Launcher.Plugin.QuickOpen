namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class FuzzyMatcher
{
    [ThreadStatic] private static int[]? _dlMatrixBuffer;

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

    internal static double ComputeFuzzySimilarity(string query, string alias, bool[] wordStarts, MatchParameters parameters)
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
            // Mid-word sliding-window matches are weaker than word-start typos; penalize them so a
            // prefix typo ("dep" -> DeepSeek) beats an accidental mid-word match ("qoder").
            if (applyBoundaryPenalty && (start >= wordStarts.Length || !wordStarts[start]))
            {
                similarity -= parameters.NonBoundaryFuzzyPenalty;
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

    internal static int DamerauLevenshteinDistance(string source, string target)
    {
        var sourceLength = source.Length;
        var targetLength = target.Length;
        var rows = sourceLength + 1;
        var cols = targetLength + 1;
        var needed = (long)rows * cols;
        if (needed > int.MaxValue)
        {
            return Math.Max(sourceLength, targetLength);
        }

        int[] matrix;
        if (needed > 4096)
        {
            matrix = new int[(int)needed];
        }
        else
        {
            var buffer = _dlMatrixBuffer;
            if (buffer is null || buffer.Length < needed)
            {
                buffer = new int[Math.Max((int)needed, 256)];
                _dlMatrixBuffer = buffer;
            }
            matrix = buffer;
        }

        for (var i = 0; i <= sourceLength; i++)
        {
            matrix[i * cols] = i;
        }

        for (var j = 0; j <= targetLength; j++)
        {
            matrix[j] = j;
        }

        for (var i = 1; i <= sourceLength; i++)
        {
            for (var j = 1; j <= targetLength; j++)
            {
                var cost = source[i - 1] == target[j - 1] ? 0 : 1;
                var value = Math.Min(
                    Math.Min(matrix[(i - 1) * cols + j] + 1, matrix[i * cols + j - 1] + 1),
                    matrix[(i - 1) * cols + j - 1] + cost);

                if (i > 1 && j > 1 && source[i - 1] == target[j - 2] && source[i - 2] == target[j - 1])
                {
                    value = Math.Min(value, matrix[(i - 2) * cols + j - 2] + cost);
                }

                matrix[i * cols + j] = value;
            }
        }

        return matrix[sourceLength * cols + targetLength];
    }
}
