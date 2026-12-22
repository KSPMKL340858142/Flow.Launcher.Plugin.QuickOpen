using System.Collections.Generic;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class BlockSegmenter
{
    internal const int MaxInputLength = 32;
    internal const int MaxVariants = 16;

    internal static List<string[]> SegmentBlocks(string input, int maxLength)
    {
        var length = input.Length;
        if (length == 0)
        {
            return [];
        }

        if (length > MaxInputLength)
        {
            return [input.Select(ch => ch.ToString()).ToArray()];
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
        var stack = new Stack<(int Position, string[] Tokens)>();
        stack.Push((0, []));
        while (stack.Count > 0 && results.Count < MaxVariants)
        {
            var (position, tokens) = stack.Pop();
            if (position == length)
            {
                var key = string.Join("\u001f", tokens);
                if (seen.Add(key))
                {
                    results.Add(tokens);
                }

                continue;
            }

            // Push in reverse so pop order matches recursive preorder: single char first,
            // then multi-character tokens from longest to shortest.
            var maxTokenLength = Math.Min(maxLength, length - position);
            for (var tokenLength = 2; tokenLength <= maxTokenLength; tokenLength++)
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

                var childTokens = new string[tokens.Length + 1];
                Array.Copy(tokens, childTokens, tokens.Length);
                childTokens[^1] = token;
                stack.Push((position + tokenLength, childTokens));
            }

            if (1 + minTokens[position + 1] == minTokens[position])
            {
                var childTokens = new string[tokens.Length + 1];
                Array.Copy(tokens, childTokens, tokens.Length);
                childTokens[^1] = input[position].ToString();
                stack.Push((position + 1, childTokens));
            }
        }

        return results;
    }
}
