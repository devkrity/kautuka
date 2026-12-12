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
        if (fact.ReplacedAt is not null)
        {
            string replaced = DateTimeOffset.TryParse(fact.ReplacedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ended)
                ? ended.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "date unknown";
            prefix = $"- Previous, recorded {date}, replaced {replaced} [{Clean(category)}] ";
        }
        else if (fact.EvidenceSession is not null)
            prefix = $"- Current, recorded {date} [{Clean(category)}] ";
        else if (fact.SourceScope == "organization")
            prefix = $"- Organization note, updated {date}: ";
        else if (fact.SourceScope == "user")
            prefix = $"- Personal note, updated {date}: ";
        else if (fact.Category == "shared memory")
            prefix = fact.ObservedAt is null ? $"- Shared note, updated {date}: " : $"- Shared lookup on {date}: ";
        if (fact.Category == "conversation")
        {
            string timestamp = DateTimeOffset.TryParse(fact.UpdatedAt, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var instant)
                ? instant.UtcDateTime.ToString("u", CultureInfo.InvariantCulture) : Clean(fact.UpdatedAt);
            prefix = $"- {timestamp} | {Clean(fact.SourceId)} | {Clean(fact.Title)}: ";
        }
        // Pass the complete indexed passage through the existing overall context limit.
        // Truncating it to a short note could silently drop a policy exception.
        if (fact.SourceScope == "organization" && fact.Category == "organization document")
            return $"- Organization document, updated {date}. Source [{Clean(fact.Title)}]. Passage: {Clean(fact.Content)}";
        if (settings.NoteLength <= prefix.Length) return string.Empty;
        string body = fact.EvidenceSession is not null || fact.ReplacedAt is not null
            ? $"{Clean(fact.Title)}. Owner said “{Clean(fact.Content)}”"
            : $"{Clean(fact.Title)}: {Clean(fact.Content)}";
        string line = prefix + (fact.Category == "conversation" ? Clean(fact.Content) : body);
        int length = Math.Clamp(settings.NoteLength, 0, line.Length);
        if (length > 0 && char.IsHighSurrogate(line[length - 1])) length--;
        if ((fact.Category == "conversation" || fact.EvidenceSession is not null || fact.ReplacedAt is not null) && length < line.Length && length > prefix.Length)
        {
            int stop = line.LastIndexOf(' ', length - 1);
            return line[..(stop > prefix.Length ? stop : length - 1)] + "…";
        }
        return line[..length];
    }

    private static string Clean(string text) => HelperPromptComposer.Clean(Markup().Replace(text, " "));

    [GeneratedRegex(@"(?<!\w)#{1,6}(?=\s|$)|(?m)^\s*[-*>]+\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Markup();
}
