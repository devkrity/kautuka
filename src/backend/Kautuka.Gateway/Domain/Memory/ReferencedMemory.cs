using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Kautuka.Gateway.Domain.Execution;

using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Memory;

// Only excerpts visible in the last answer and backed by a completed tool call are eligible.
internal static partial class ReferencedMemory
{
    internal const string ChoicePrompt = "Which detail should I save?";
    internal const string ChoiceSource = "memory-clarification";
    internal const string Missing = "Which detail should I remember? You can say “Remember that” followed by the exact fact.";
    internal const string SourcePrefix = "Tool observation · ";
    internal const string EditedSourcePrefix = "Owner correction · ";

    internal static string? ObservationDate(string source)
    {
        if (source.StartsWith(EditedSourcePrefix, StringComparison.Ordinal)) source = source[EditedSourcePrefix.Length..];
        if (!source.StartsWith(SourcePrefix, StringComparison.Ordinal)) return null;
        var parts = source.Split(" · ", 5, StringSplitOptions.None);
        return parts.Length >= 4 ? parts[2] : null;
    }

    internal sealed record Option(string Text, string Source, string Label);
    internal sealed record Resolution(Option? Selected, string? Reply, bool Choices = false);

    internal static bool IsReference(string message, string note)
    {
        if (message.StartsWith('/') || message.StartsWith("remember:", StringComparison.OrdinalIgnoreCase)) return false;
        return note.Length == 0 || (ReferencePhrase().IsMatch(note.TrimEnd('.', '?', '!')) && !Assertion().IsMatch(note))
            || message.StartsWith("remember this", StringComparison.OrdinalIgnoreCase)
            || message.StartsWith("please remember this", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\b(?:I|we|you|he|she|they|is|are|was|were|am|has|have|had|can|could|will|would|should|must|prefer|like|need|use)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Assertion();

    // A complete assertion remains literal. A demonstrative followed by a noun phrase
    // names a detail from the preceding turn ("that renewal date", "that supplier").
    [GeneratedRegex(@"^(?:it|this|that|(?:this|that) one|(?:[\p{L}’'-]+\s+){0,3}(?:terms?|details?|dates?|deadlines?|addresses?|numbers?|names?|prices?|quotes?|amounts?|rates?|polic(?:y|ies)|recommendations?|preferences?|times?|locations?|choices?|results?|answers?|values?|links?|codes?|decisions?|windows?|suppliers?|statuses|status))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReferencePhrase();

    internal static bool HasChoice(GatewaySession session, string answer, string? messageId)
    {
        if (answer.Length > 500 || session.Messages.Count == 0) return false;
        int prompt = session.Messages.Count - 1;
        if (session.Messages[prompt].Source != ChoiceSource && messageId is not null)
        {
            // A redelivered choice can arrive after its acknowledgement or another turn.
            int original = OriginalTurn(session.Messages, messageId);
            if (original <= 0 || session.Messages[original].Content != answer) return false;
            prompt = original - 1;
        }
        return session.Messages[prompt] is { Role: "assistant", Source: ChoiceSource } question
            && SelectReply(question.Content, answer) >= 0;
    }

    internal static int OriginalTurn(IReadOnlyList<GatewayMessage> messages, string messageId)
    {
        for (int i = messages.Count - 1; i >= 0; i--)
            if (messages[i].Id == messageId && messages[i].Role == "user") return i;
        return -1;
    }

    internal static Resolution Resolve(GatewaySession session, string request, bool followUp, IRuntimeEventHistoryReader history)
    {
        var messages = session.Messages;
        int end = messages.Count - 1;
        int selected = -1;
        if (followUp)
        {
            if (end < 3 || messages[end].Source != ChoiceSource || messages[end - 1].Role != "user")
                return new(null, Missing);
            selected = SelectReply(messages[end].Content, request);
            request = ExplicitMemory.ReadCommand(messages[end - 1].Content) ?? string.Empty;
            end -= 2;
        }
        if (end < 0 || messages[end] is not { Role: "assistant", Internal: false } answer
            || answer.Content.Length is 0 or > 16000)
            return new(null, Missing);

        var words = Words(request).Where(w => w is not ("THIS" or "THAT" or "THE" or "IT" or "ONE" or "PLEASE" or "DETAIL" or "RESULT" or "ANSWER")).ToArray();
        var options = new List<Option>();
        var calls = answer.EvidenceRunId is { Length: > 0 } runId
            ? ReadSuccessfulCalls(history, session.Id, runId) : answer.ToolCalls;
        if (calls is not { Count: > 0 and <= 16 }) return new(null, Missing);
        foreach (var call in calls)
        {
            if (call.Status != "done" || call.ParentToolCallId is not null || call.ResultJson is not { Length: > 0 and <= 32000 } raw
                || string.IsNullOrEmpty(call.ToolCallId) || call.ToolName.Contains("memory", StringComparison.OrdinalIgnoreCase)) continue;
            var reader = new EvidenceReader(call, answer, words, options);
            reader.Collect(raw);
            if (options.Count > 6) return new(null, Missing);
        }
        if (options.Count is 0 or > 6) return new(null, Missing);
        if (options.Count == 1 && !followUp) return new(options[0], null);
        string prompt = ChoicePrompt + " Reply with its name or number.\n" + string.Join("\n", options.Select((o, i) => $"{i + 1}. {o.Text} ({o.Label})"));
        if (followUp)
            return selected >= 0 && selected < options.Count && prompt == messages[^1].Content ? new(options[selected], null) : new(null, Missing);
        return new(null, prompt, true);
    }

    private sealed class EvidenceReader(GatewayToolCall call, GatewayMessage answer, string[] words, List<Option> options)
    {
        private readonly string[] answerSentences = Sentences().Split(answer.Content);

        private bool AnswerSupports(string value, string? subject = null) => answerSentences.Any(line =>
            Visible(line, value) && (subject is null || Visible(line, subject))
            && Qualifier().IsMatch(line) == Qualifier().IsMatch(value));

        internal void Collect(string raw)
        {
            try
            {
                using var json = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 16 });
                Read(json.RootElement, null, null);
            }
            catch (JsonException) { ReadText(raw, null); }
        }

        private void Offer(string claim, string value, string? document, bool alreadyMatched = false)
        {
            if (options.Count > 6 || claim.Length is < 3 or > 500 || claim.Any(char.IsControl) || value.Length == 0 || (!alreadyMatched && !AnswerSupports(value))) return;
            if (document?.Any(char.IsControl) == true) document = null;
            var tokens = Words(claim);
            if (tokens.Contains("PAYMENT") && Duration().IsMatch(claim)) tokens.Add("TERM");

            string observed = call.CompletedAt ?? answer.Timestamp;
            string label = $"{call.ToolName.Replace('_', ' ')} ({observed.Split('T')[0]})";
            string origin = $"{SourcePrefix}{call.ToolName} · {observed} · {call.ToolCallId}";
            var option = new Option(claim, string.IsNullOrWhiteSpace(document) ? origin : $"{origin} · {document}", string.IsNullOrWhiteSpace(document) ? label : $"{document} · {label}");
            if (words.All(tokens.Contains) && !options.Contains(option)) options.Add(option);
        }
        private void ReadText(string value, string? document, string? subject = null)
        {
            foreach (string part in Sentences().Split(value))
            {
                string excerpt = part.Trim(' ', '\r', '\n', '\t', '-', '*', '•');
                if (excerpt.Length is < 3 or > 500) continue;
                string literal = excerpt.TrimEnd('.', '!', '?');
                bool matched = AnswerSupports(literal);
                if (!matched)
                {
                    // Permit light rewording while preserving subject order, numbers, units,
                    // negation, and qualifiers. The saved text is always the source excerpt.
                    var sourceWords = ComparableWords(literal);
                    matched = sourceWords.Length >= 3 && answerSentences.Any(line => sourceWords.SequenceEqual(ComparableWords(line)));
                }
                if (matched && (subject is null || answerSentences.Any(line => Visible(line, subject) && Visible(line, literal))))
                {
                    string claim = subject is null || Visible(excerpt, subject) ? excerpt : $"{subject} — {excerpt}";
                    Offer(claim, literal, document, alreadyMatched: true);
                }
            }
        }
        private void Read(JsonElement item, string? subject, string? document)
        {
            if (options.Count > 6) return;
            if (item.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in item.EnumerateArray()) Read(child, subject, document);
                return;
            }
            if (item.ValueKind == JsonValueKind.String) { ReadText(item.GetString()!, document, subject); return; }
            if (item.ValueKind != JsonValueKind.Object) return;
            foreach (var field in item.EnumerateObject())
            {
                if (field.Value.ValueKind != JsonValueKind.String || field.Value.GetString() is not { Length: > 0 and <= 120 } name) continue;
                if (field.Name is "document_title" or "documentTitle" or "filename") document = name;
                if (field.Name is "supplier" or "vendor" or "customer" or "company" or "name" or "subject") subject = name;
            }
            foreach (var field in item.EnumerateObject())
            {
                var v = field.Value;
                if (v.ValueKind is JsonValueKind.Array or JsonValueKind.Object) { Read(v, subject, document); continue; }
                if (v.ValueKind is not (JsonValueKind.Number or JsonValueKind.String)) continue;
                if (field.Name is "document_title" or "documentTitle" or "filename" or "supplier" or "vendor" or "customer" or "company" or "name" or "subject" or "type" or "id") continue;
                string value = v.ToString();
                if (field.Name is "text" or "content" or "body" or "result" or "message") { ReadText(value, document, subject); continue; }
                string key = CamelCase().Replace(field.Name, " ").Replace('_', ' ');
                if (subject is null && document is null && !Words(key).Any(Words(answer.Content).Contains)) continue;
                if (subject is not null && !AnswerSupports(value, subject)) continue;
                Offer($"{(subject is null ? "" : subject + " — ")}{key}: {value}", value, document);
            }
        }
    }

    private static List<GatewayToolCall> ReadSuccessfulCalls(IRuntimeEventHistoryReader history, string sessionId, string runId)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var calls = new List<GatewayToolCall>();
        foreach (var item in history.ReadRootHistory(runId))
        {
            if (item.SessionId != sessionId || item.RootRunId != runId || item.RunId != runId
                || item.EventType is not (NaradEventTypes.ToolCallStarted or NaradEventTypes.ToolCallFinished)) continue;
            var body = NaradPersistedEventReader.ParseBody(item);
            if (NaradPersistedEventReader.String(body, "toolCallId") is not { Length: > 0 } id) continue;
            if (item.EventType == NaradEventTypes.ToolCallStarted && NaradPersistedEventReader.String(body, "toolName") is string name)
                names[id] = name;
            else if (NaradPersistedEventReader.String(body, "outcome") == "success" && names.TryGetValue(id, out var tool)
                && body.TryGetProperty("response", out var result) && result.ValueKind != JsonValueKind.Null)
                calls.Add(new(id, tool, null, null, result.ToString(), "done", "", CompletedAt: item.OccurredAt));
        }
        return calls;
    }

    private static int SelectReply(string prompt, string reply)
    {
        string[] lines = prompt.Split('\n').Skip(1).ToArray();
        string value = reply.Trim().TrimEnd('.', '!').Trim();
        value = value.EndsWith("'s", StringComparison.OrdinalIgnoreCase) || value.EndsWith("’s", StringComparison.OrdinalIgnoreCase) ? value[..^2] : value;
        if (value.Equals("the first one", StringComparison.OrdinalIgnoreCase) || value.Equals("the first", StringComparison.OrdinalIgnoreCase)) value = "1";
        if (value.Equals("the second one", StringComparison.OrdinalIgnoreCase) || value.Equals("the second", StringComparison.OrdinalIgnoreCase)) value = "2";
        if (int.TryParse(value, CultureInfo.InvariantCulture, out int number))
            return number > 0 && number <= lines.Length ? number - 1 : -1;
        var matches = lines.Select((line, i) => (line, i)).Where(x => value.Length >= 3 && Visible(x.line, value)).ToArray();
        return matches.Length == 1 ? matches[0].i : -1;
    }

    private static bool Visible(string text, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        int start = 0;
        while (text.IndexOf(value, start, StringComparison.OrdinalIgnoreCase) is int index && index >= 0)
        {
            int end = index + value.Length;
            if ((index == 0 || (!char.IsLetterOrDigit(text[index - 1])
                && !(char.IsDigit(value[0]) && text[index - 1] is '-' or '+' or '.' or ',')))
                && (end == text.Length || !char.IsLetterOrDigit(text[end]))) return true;
            start = index + 1;
        }
        return false;
    }

    private static string[] ComparableWords(string text)
    {
        // Preserve currency, signed values, decimals and percentages as individual tokens.
        return ComparisonTokens().Matches(text).Select(x => TopicWord(x.Value))
            .Where(w => w is not ("THE" or "A" or "AN" or "IS" or "ARE" or "S" or "" or "TERM")).ToArray();
    }

    [GeneratedRegex(@"[+-]?\p{N}+(?:[.,]\p{N}+)*|[\p{Sc}%]|\p{L}+")]
    private static partial Regex ComparisonTokens();

    private static HashSet<string> Words(string text) => Tokens().Matches(text).Select(x => TopicWord(x.Value)).ToHashSet(StringComparer.Ordinal);
    private static string TopicWord(string word) => word.ToUpperInvariant() switch
    {
        "PAYS" or "PAY" or "PAYABLE" or "PAYMENT" or "PAYMENTS" => "PAYMENT",
        "THIS" => "THIS",
        "IS" => "IS",
        "ADDRESSES" => "ADDRESS",
        "POLICIES" => "POLICY",
        "STATUSES" => "STATUS",
        var other when other.Length > 3 && other.EndsWith('S') && !other.EndsWith("SS", StringComparison.Ordinal)
            && !other.EndsWith("US", StringComparison.Ordinal) => other[..^1],
        var other => other,
    };
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Tokens();
    [GeneratedRegex(@"\b\d+\s+(?:calendar\s+|business\s+)?(?:days?|weeks?|months?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Duration();
    [GeneratedRegex(@"\b(?:not|never|unknown|unconfirmed|uncertain|possibly|maybe|cannot)\b|n['’]t\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Qualifier();
    [GeneratedRegex(@"(?<=[.!?;])\s+|[\r\n]+|,?\s+(?:whereas|while|but)\s+|\s+and\s+(?=[A-Z])")] private static partial Regex Sentences();
    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])")] private static partial Regex CamelCase();
}
