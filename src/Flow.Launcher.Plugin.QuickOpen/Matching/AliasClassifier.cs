namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class AliasClassifier
{
    internal const string Pinyin = "pinyin";
    internal const string English = "english";

    internal static string Classify(string normalizedAlias, int maxPinyinSyllableLength)
    {
        if (normalizedAlias.Length == 0)
        {
            return English;
        }

        foreach (var blocks in BlockSegmenter.SegmentBlocks(normalizedAlias, maxPinyinSyllableLength))
        {
            if (blocks.Length == 0)
            {
                continue;
            }

            var allSyllables = true;
            foreach (var token in blocks)
            {
                if (!PinyinSyllables.Syllables.Contains(token))
                {
                    allSyllables = false;
                    break;
                }
            }

            if (allSyllables)
            {
                return Pinyin;
            }
        }

        return English;
    }
}
