using System.Text;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed record OrganizationSection(string Heading, string Passage)
{
    // Keep short sections intact so the rule and its qualifications travel together.
    // Split longer ones at paragraph or sentence breaks, retaining their heading path.
    internal static List<OrganizationSection> Split(string text)
    {
        const int maxLength = 1200;
        var result = new List<OrganizationSection>();
        var path = new string?[6];
        var body = new StringBuilder();
        void Flush()
        {
            string content = body.ToString().Trim();
            body.Clear();
            if (content.Length == 0) return;
            var heading = string.Join(" / ", path.Where(s => s is not null));
            for (int start = 0; start < content.Length;)
            {
                if (result.Count >= 4096) throw new InvalidDataException("Too many sections.");
                int end = Math.Min(content.Length, start + maxLength);
                if (end < content.Length)
                {
                    var window = content.AsSpan(start, maxLength);
                    int boundary = window.LastIndexOf('\n');
                    if (boundary < maxLength / 2) boundary = window.LastIndexOf(". ", StringComparison.Ordinal);
                    if (boundary < maxLength / 2) boundary = window.LastIndexOf(' ');
                    if (boundary >= maxLength / 2) end = start + boundary + 1;
                    if (char.IsHighSurrogate(content[end - 1])) end--;
                }
                string label = heading.Length == 0 ? $"Passage {result.Count + 1}" : heading;
                if (heading.Length > 0 && content.Length > maxLength) label += $" (passage {result.Count + 1})";
                var part = content[start..end].Trim();
                if (part.Length > 0) result.Add(new(label, part));
                start = end;
            }
        }
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            int level = 0;
            while (level < line.Length && line[level] == '#') level++;
            if (level is >= 1 and <= 6 && line.Length > level + 1 && line.Length <= 160 && char.IsWhiteSpace(line[level]))
            {
                Flush();
                Array.Clear(path, level - 1, path.Length - level + 1);
                path[level - 1] = line[level..].Trim();
            }
            else if (line.Length > 0) body.Append(line).Append('\n');
        }
        Flush();
        return result;
    }
}
