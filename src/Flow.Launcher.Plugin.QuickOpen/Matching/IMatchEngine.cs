using System.Text.Json.Nodes;
using Flow.Launcher.Plugin.QuickOpen.Models;

namespace Flow.Launcher.Plugin.QuickOpen.Matching;

public sealed record MatchHit(string EntryId, double Score, string MatchedAlias);

public sealed record ParameterSpec(
    string Key,
    string LabelKey,
    double Default,
    double Min,
    double Max,
    string? UnitKey = null);

public interface IMatchEngine
{
    IReadOnlyList<ParameterSpec> Parameters { get; }

    JsonObject SaveSettings();

    void LoadSettings(JsonObject? json);

    IReadOnlyList<MatchHit> Rank(string query, IReadOnlyList<Entry> entries, JsonObject? state, DateTime utcNow);

    JsonObject RecordUse(JsonObject? state, string entryId, DateTime utcNow);

    double? GetUsageDisplay(JsonObject? state, string entryId);
}
