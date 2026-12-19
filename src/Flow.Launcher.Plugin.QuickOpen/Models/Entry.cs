namespace Flow.Launcher.Plugin.QuickOpen.Models;

public sealed class Entry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    public string Target { get; set; } = string.Empty;

    public List<string> Aliases { get; set; } = [];

    public string Icon { get; set; } = string.Empty;

    public double UsageCount { get; set; }

    public DateTime? LastUsedUtc { get; set; }

    public Entry Clone() => new()
    {
        Id = Id,
        Name = Name,
        Target = Target,
        Aliases = [.. Aliases],
        Icon = Icon,
        UsageCount = UsageCount,
        LastUsedUtc = LastUsedUtc
    };
}
