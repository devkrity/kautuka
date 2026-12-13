using System.Globalization;
using System.Text.RegularExpressions;

namespace Kautuka.Gateway.Infrastructure.AI;

internal sealed partial class DefaultMemoryFactFormatter(IPlatformConfigurationProvider? configuration = null) : IMemoryFactFormatter
{
    public string Format(InjectedMemoryFact fact, MemorySettings? settings = null)
    {
        settings ??= configuration?.GetCurrent().Memory ?? new MemorySettings();
        string[] categories = settings.NoteCategories.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string category = categories.FirstOrDefault(item => string.Equals(item, fact.Category, StringComparison.OrdinalIgnoreCase)) ?? categories.FirstOrDefault() ?? "general";
        string date = DateTimeOffset.TryParse(fact.ObservedAt ?? fact.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset updated)
            ? updated.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "date unknown";
        string prefix = fact.ObservedAt is null ? $"- {date} [{Clean(category)}] " : $"- Lookup on {date} [{Clean(category)}] ";
        if (settings.NoteLength <= prefix.Length) return string.Empty;
        string line = prefix + $"{Clean(fact.Title)}: {Clean(fact.Content)}";
        int length = Math.Clamp(settings.NoteLength, 0, line.Length);
        if (length > 0 && char.IsHighSurrogate(line[length - 1])) length--;
        return line[..length];
    }

    private static string Clean(string text) => HelperPromptComposer.Clean(Markup().Replace(text, " "));

    [GeneratedRegex(@"(?<!\w)#{1,6}(?=\s|$)|(?m)^\s*[-*>]+\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Markup();
}
