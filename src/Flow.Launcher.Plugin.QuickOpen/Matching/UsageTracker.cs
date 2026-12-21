using System.Globalization;
using System.Text.Json.Nodes;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

internal static class UsageTracker
{
    private const string StateEntriesKey = "entries";
    private const string StateUsageCountKey = "usageCount";
    private const string StateLastUsedKey = "lastUsedUtc";

    internal static Dictionary<string, UsageState> ReadState(JsonObject? state)
    {
        var result = new Dictionary<string, UsageState>(StringComparer.Ordinal);
        if (state is null || state[StateEntriesKey] is not JsonObject entries)
        {
            return result;
        }

        foreach (var pair in entries)
        {
            if (pair.Value is not JsonObject item)
            {
                continue;
            }

            var count = item.TryGetPropertyValue(StateUsageCountKey, out var countNode)
                ? TryGetNumber(countNode)
                : null;
            if (count is null || double.IsNaN(count.Value) || double.IsInfinity(count.Value) || count.Value < 0)
            {
                count = 0;
            }

            var lastUsed = item.TryGetPropertyValue(StateLastUsedKey, out var lastNode)
                ? TryGetDateTime(lastNode)
                : null;
            if (count.Value <= 0 && lastUsed is null)
            {
                continue;
            }

            result[pair.Key] = new UsageState
            {
                UsageCount = count.Value,
                LastUsedUtc = lastUsed
            };
        }

        return result;
    }

    internal static JsonObject WriteState(Dictionary<string, UsageState> usages)
    {
        var entries = new JsonObject();
        foreach (var pair in usages)
        {
            var item = new JsonObject
            {
                [StateUsageCountKey] = pair.Value.UsageCount
            };
            if (pair.Value.LastUsedUtc is { } lastUsed)
            {
                item[StateLastUsedKey] = JsonValue.Create(AsUtc(lastUsed));
            }

            entries[pair.Key] = item;
        }

        return new JsonObject
        {
            [StateEntriesKey] = entries
        };
    }

    internal static double? TryGetNumber(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<double>(out var doubleValue))
        {
            return doubleValue;
        }

        if (value.TryGetValue<long>(out var longValue))
        {
            return longValue;
        }

        if (value.TryGetValue<int>(out var intValue))
        {
            return intValue;
        }

        if (value.TryGetValue<decimal>(out var decimalValue))
        {
            return (double)decimalValue;
        }

        if (value.TryGetValue<string>(out var text) &&
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static DateTime? TryGetDateTime(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<DateTime>(out var dateTime))
        {
            return AsUtc(dateTime);
        }

        if (value.TryGetValue<string>(out var text) &&
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dateTime))
        {
            return AsUtc(dateTime);
        }

        return null;
    }

    internal static double GetEffectiveUsageCount(UsageState? usage, MatchParameters parameters, DateTime nowUtc)
    {
        if (usage is null || usage.UsageCount <= 0)
        {
            return 0;
        }

        if (usage.LastUsedUtc is null)
        {
            return usage.UsageCount;
        }

        var elapsedDays = Math.Max(0, (nowUtc - AsUtc(usage.LastUsedUtc.Value)).TotalDays);
        return usage.UsageCount * Math.Pow(parameters.UsageDecayBase, elapsedDays / parameters.HalfLifeDays);
    }

    internal static DateTime AsUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}

internal sealed class UsageState
{
    public double UsageCount { get; init; }
    public DateTime? LastUsedUtc { get; init; }
}
