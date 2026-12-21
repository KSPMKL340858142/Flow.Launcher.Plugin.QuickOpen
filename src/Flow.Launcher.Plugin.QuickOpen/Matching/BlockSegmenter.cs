using System.Collections.Generic;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class BlockSegmenter
{
    internal static List<string[]> SegmentBlocks(string input, int maxLength)
    {
        var length = input.Length;
        if (length == 0)
        {
            return [];
        }

        // Single-character fallback guarantees a cover; prefer the fewest tokens and keep all ties.
        var minTokens = new int[length + 1];
        Array.Fill(minTokens, int.MaxValue);
        minTokens[length] = 0;

        for (var i = length - 1; i >= 0; i--)
        {
            minTokens[i] = 1 + minTokens[i + 1];
            var maxTokenLength = Math.Min(maxLength, length - i);
            for (var tokenLength = 2; tokenLength <= maxTokenLength; tokenLength++)
            {
                if (minTokens[i + tokenLength] == int.MaxValue)
                {
                    continue;
                }

                if (PinyinSyllables.Syllables.Contains(input.Substring(i, tokenLength)))
                {
                    minTokens[i] = Math.Min(minTokens[i], 1 + minTokens[i + tokenLength]);
                }
            }
        }

        var results = new List<string[]>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tokens = new List<string>();
        Collect(0);
        return results;

        void Collect(int position)
        {
            if (position == length)
            {
                var blocks = tokens.ToArray();
                if (seen.Add(string.Join("\u001f", blocks)))
                {
                    results.Add(blocks);
                }
                return;
            }

            if (1 + minTokens[position + 1] == minTokens[position])
            {
                tokens.Add(input[position].ToString());
                Collect(position + 1);
                tokens.RemoveAt(tokens.Count - 1);
            }

            var maxTokenLength = Math.Min(maxLength, length - position);
            for (var tokenLength = maxTokenLength; tokenLength >= 2; tokenLength--)
            {
                if (minTokens[position + tokenLength] == int.MaxValue ||
                    1 + minTokens[position + tokenLength] != minTokens[position])
                {
                    continue;
                }

                var token = input.Substring(position, tokenLength);
                if (!PinyinSyllables.Syllables.Contains(token))
                {
                    continue;
                }

                tokens.Add(token);
                Collect(position + tokenLength);
                tokens.RemoveAt(tokens.Count - 1);
            }
        }
    }
}
