using System.Text.RegularExpressions;

using Microsoft.Data.Sqlite;

using Kautuka.Gateway.Domain.Memory;

namespace Kautuka.Gateway.Infrastructure.Configuration;

internal sealed partial class SqliteAgentMemoryFactRepository
{
    public IReadOnlyList<InjectedMemoryFact> SearchHistory(string locator, string agent, string owner, string session, string query, bool automatic, bool sharedOnly = false, string? originalQuestion = null)
    {
        if (string.IsNullOrWhiteSpace(session) || string.IsNullOrWhiteSpace(query) || !database.Exists(locator)) return [];
        using var connection = database.OpenCurrentConnection(locator);
        return SearchHistory(connection, agent, owner, session, query, automatic, sharedOnly, originalQuestion);
    }

    // Read both kinds of evidence through a single, short-lived handle per source.
    // A zero note limit allows individually granted chats alone.
    public (IReadOnlyList<InjectedMemoryFact> Chats, IReadOnlyList<GatewayMemoryFact> Notes) SearchShared(
        string locator, string agent, string owner, string session, string query, bool automatic, string? originalQuestion,
        string factQuery, double confidence, int noteLimit, bool selfOnly)
    {
        if (string.IsNullOrWhiteSpace(session) || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(query)
            || !database.Exists(locator)) return ([], []);
        using var connection = database.OpenCurrentConnection(locator);
        var chats = SearchHistory(connection, agent, owner, session, query, automatic, true, originalQuestion);
        var notes = noteLimit > 0 ? Search(connection, agent, owner, factQuery, confidence, noteLimit, [],
            extractedOnly: false, selfOnly: selfOnly, includeSourceQuotes: false, sharedOnly: true) : [];
        return (chats, notes);
    }

    private static IReadOnlyList<InjectedMemoryFact> SearchHistory(SqliteConnection connection, string agent, string owner,
        string session, string query, bool automatic, bool sharedOnly, string? originalQuestion)
    {
        query = query[..Math.Min(query.Length, 1024)];
        bool searchingForRequests = PastRequestIntent().IsMatch(query);
        var words = Regex.Matches(searchingForRequests ? PastRequestIntent().Replace(query, " ") : query, @"[\p{L}\p{N}]+")
            .Select(m => m.Value).Take(96).ToArray();
        // A repeated activity ("library pop-up") alone does not identify the project.
        // For lowercase queries, validate the matched name against the original quotation below.
        string[] topics = automatic ? TopicPairs(words, namesOnly: true) : [];
        var lookupPairs = automatic && topics.Length == 0 ? TopicPairs(words, namesOnly: false) : topics;
        var candidateNames = lookupPairs.ToHashSet(StringComparer.OrdinalIgnoreCase);
        string match = automatic
            ? string.Join(" OR ", lookupPairs.Select(pair => $"\"{pair}\""))
            : string.Join(" AND ", words.Where(w => w.Length is > 0 and <= 64 && (!searchingForRequests || Meaningful(w))).Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8).Select(w => $"\"{w}\""));
        // Apply the owner's object constraints to both local and shared excerpts.
        // A setting such as "studio" cannot stand in for a missing object.
        string? original = !automatic && !string.IsNullOrWhiteSpace(originalQuestion)
            ? originalQuestion[..Math.Min(originalQuestion.Length, 1024)] : null;
        var locationTerms = !searchingForRequests ? LocationQueryTerms(original ?? query) : null;
        var selfAnchors = original is not null && RetainedChatSearch.IsSelfQuestion(original) && !searchingForRequests
            ? OriginalQuestionTerms(original) : [];
        bool ordinaryLookup = !searchingForRequests && (locationTerms is not null || topics.Length == 0);
        string[][] terms = [];
        if (ordinaryLookup)
        {
            string phrasing = query;
            if (automatic && TemporalQuestionLead().IsMatch(phrasing))
                phrasing = phrasing[(phrasing.IndexOf(',', StringComparison.Ordinal) + 1)..];
            terms = locationTerms ?? OrdinaryTerms(phrasing, location: false);
            if (terms.Length == 0) return [];
            match = string.Join(" AND ", terms.Select(forms =>
                "(" + string.Join(" OR ", forms.Select(form => $"\"{form}\"")) + ")"));
        }
        if (match.Length == 0) return [];
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.id,m.sequence,snippet(history_search,0,'','',' … ',48),json_extract(m.message_json,'$.timestamp'),
                   n.sequence,substr(followup.content,1,640),json_extract(n.message_json,'$.timestamp'),
                   substr(json_extract(m.message_json,'$.content'),1,2048)
            FROM history_search JOIN runtime_session_messages m ON m.rowid=history_search.rowid
            JOIN runtime_sessions s ON s.id=m.session_id

            LEFT JOIN history_recall_cutoff fence ON fence.owner_user_id=s.owner_user_id
            LEFT JOIN runtime_session_messages n ON n.rowid=(
                SELECT next.rowid FROM runtime_session_messages next
                WHERE next.session_id=m.session_id AND next.sequence>m.sequence AND json_extract(next.message_json,'$.role')='user'
                ORDER BY next.sequence LIMIT 1)
            LEFT JOIN history_owner_messages followup ON followup.message_rowid=n.rowid
                AND (fence.changed_at IS NULL OR julianday(json_extract(n.message_json,'$.timestamp'))>julianday(fence.changed_at))
            WHERE history_search MATCH $match AND s.target_type='agent' AND s.target_id=$agent
              AND s.owner_user_id=$owner AND s.archived_at IS NULL AND s.originator='chat' AND s.id<>$current
              AND (($shared=1 AND EXISTS (SELECT 1 FROM history_shared_chats grant_row WHERE grant_row.session_id=s.id))
                OR ($shared=0 AND EXISTS (SELECT 1 FROM runtime_sessions dest WHERE dest.id=$current
                     AND dest.owner_user_id=$owner AND dest.target_id=$agent AND dest.originator='chat' AND dest.archived_at IS NULL)))
              AND (fence.changed_at IS NULL OR julianday(json_extract(m.message_json,'$.timestamp'))>julianday(fence.changed_at))
            ORDER BY rank,m.rowid DESC LIMIT $limit
            """;
        command.Parameters.AddWithValue("$match", match);
        command.Parameters.AddWithValue("$agent", agent);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$current", session);
        command.Parameters.AddWithValue("$shared", sharedOnly);
        command.Parameters.AddWithValue("$limit", 12);
        using var reader = command.ExecuteReader();
        var excerpts = new List<InjectedMemoryFact>();
        var pairs = new List<InjectedMemoryFact>();
        var followups = new List<InjectedMemoryFact>();
        var topicWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            string quote = reader.GetString(2);
            if (!ordinaryLookup && automatic && topics.Length == 0)
            {
                var sourceWords = Regex.Matches(quote, @"[\p{L}\p{N}]+").Select(m => m.Value).ToArray();
                if (!TopicPairs(sourceWords, namesOnly: true).Any(candidateNames.Contains)) continue;
            }
            if (locationTerms is not null)
            {
                // Work from the FTS window so distant siblings in the owner's turn cannot
                // supply the object from one assertion and a different object's location.
                string? statement = FindLocationEvidence(reader.GetString(7), locationTerms) ?? FindLocationEvidence(quote, locationTerms);
                if (statement is null) continue;
                excerpts.Add(new("agent", reader.GetString(0), $"Owner, message {reader.GetInt64(1)}",
                    statement, "conversation", reader.GetString(3)));
                continue;
            }
            if (selfAnchors.Length > 0)
            {
                string? statement = FindLocationEvidence(quote, selfAnchors);
                if (statement is null) continue;
                quote = statement;
            }
            // Keep request wording as a topic anchor for a real later correction. A
            // question about a date establishes that somebody asked, not the date.
            topicWords.UnionWith(HistoryWords(quote).Where(Meaningful));
            bool requestOnly = IsQuestionOrRequestOnly(reader.GetString(7));
            string source = reader.GetString(0);
            string speaker = requestOnly ? "Owner question or request" : "Owner";
            var anchor = new InjectedMemoryFact("agent", source, $"{speaker}, message {reader.GetInt64(1)}",
                quote, "conversation", reader.GetString(3));
            if (!reader.IsDBNull(5) && !reader.IsDBNull(6))
            {
                string next = reader.GetString(5);
                if (!IsQuestionOrRequestOnly(next) && RelativeChange().IsMatch(next))
                {
                    // Keep the subject with the relative expression. These are quotations,
                    // so an ambiguous subject remains ambiguous for the receiving helper.
                    pairs.Add(anchor with
                    {
                        IsConversationUpdate = true,
                        Title = $"Owner, messages {reader.GetInt64(1)} and {reader.GetInt64(4)}",
                        Content = $"{quote}\nOwner: {next}",
                        UpdatedAt = reader.GetString(6)
                    });
                    continue;
                }
                followups.Add(new("agent", source, $"Later owner update, message {reader.GetInt64(4)}",
                    next, "conversation", reader.GetString(6), IsConversationUpdate: true));
            }
            if (!requestOnly || searchingForRequests) excerpts.Add(anchor);
        }
        var changes = pairs.Concat(followups.Where(hit => RelevantCorrection(hit.Content, candidateNames, topicWords)))
            .OrderByDescending(hit => hit.UpdatedAt, StringComparer.Ordinal);
        return [.. changes.Concat(excerpts.OrderBy(hit => StartsWithRequest(hit.Content)))
            .DistinctBy(hit => hit.Content, StringComparer.OrdinalIgnoreCase).Take(4)];
    }

    public bool IsPrivateChat(string locator, string agent, string owner, string session)
    {
        if (!database.Exists(locator)) return false;
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM runtime_sessions WHERE id=$session AND owner_user_id=$owner
                AND target_id=$agent AND target_type='agent' AND archived_at IS NULL AND originator='chat')
            """;
        command.Parameters.AddWithValue("$session", session);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$agent", agent);
        return (long)command.ExecuteScalar()! == 1;
    }

    public string[] ListSharedChats(string locator, string agent, string owner)
    {
        if (!database.Exists(locator)) return [];
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.id FROM history_shared_chats g JOIN runtime_sessions s ON s.id=g.session_id
            WHERE s.owner_user_id=$owner AND s.target_id=$agent AND s.target_type='agent'
                AND s.archived_at IS NULL AND s.originator='chat'
            """;
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$agent", agent);
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(reader.GetString(0));
        return [.. result];
    }

    public bool SetHistorySharing(string locator, string agent, string owner, string session, bool shared)
    {
        if (!IsPrivateChat(locator, agent, owner, session)) return false;
        using var connection = database.OpenCurrentConnection(locator);
        using var command = connection.CreateCommand();
        if (shared)
        {
            command.CommandText = """
              INSERT INTO history_shared_chats(session_id)
              SELECT id FROM runtime_sessions WHERE id=$session AND owner_user_id=$owner AND target_id=$agent
                  AND target_type='agent' AND archived_at IS NULL AND originator='chat'
              ON CONFLICT(session_id) DO NOTHING
              """;
        }
        else
        {
            command.CommandText = """
              DELETE FROM history_shared_chats WHERE session_id IN
              (SELECT id FROM runtime_sessions WHERE id=$session AND owner_user_id=$owner AND target_id=$agent)
              """;
        }
        command.Parameters.AddWithValue("$session", session);
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$agent", agent);
        command.ExecuteNonQuery();
        return true;
    }

    private static string[] HistoryWords(string text)
        => Regex.Matches(text, @"[\p{L}\p{N}]+").Select(m => m.Value).ToArray();

    private static bool RelevantCorrection(string text, HashSet<string> names, HashSet<string> topicWords)
    {
        // Search the assertion itself. Shared words in a trailing request ("update the workbook?")
        // do not connect the new number/date to this topic.
        var sentenceEnd = Regex.Match(text, @"[.!](?=\s|$)|\?");
        if (sentenceEnd.Value == "?") return false;
        string statement = sentenceEnd.Success ? text[..sentenceEnd.Index] : text;
        if (StartsWithRequest(statement)) return false;
        string[] words = HistoryWords(statement);
        if (!words.Any(changeCues.Contains)) return false;
        if (TopicPairs(words, namesOnly: true).Any(name => !names.Contains(name))) return false;
        // Attribute the quantity to the assertion after an owner's cited record. Words
        // naming the record itself aren't evidence for (or against) the matched topic.
        var attribution = EvidenceAttribution().Match(statement);
        if (attribution.Success) words = HistoryWords(statement[attribution.Length..]);
        var shared = words.Where(w => topicWords.Contains(w) && !changeCues.Contains(w) && !w.All(char.IsDigit) && !monthNames.Contains(w))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A shared verb alone ("sold 99 umbrellas") is insufficient. A revised number
        // followed by the original unit ("15 cups") can stand on its own.
        bool changedDate = shared.Count > 0 && words.Any(monthNames.Contains) && words.Any(w => w.All(char.IsDigit));
        if (!changedDate && shared.Count < 2 && !words.Zip(words.Skip(1)).Any(p => p.First.All(char.IsDigit) && shared.Contains(p.Second)))
            return false;
        return !words.Zip(words.Skip(1)).Any(p => NewTopicWord(p.First) && NewTopicWord(p.Second));

        bool NewTopicWord(string word) => Meaningful(word) && !word.All(char.IsDigit)
            && !changeCues.Contains(word) && !topicWords.Contains(word);
    }

    [GeneratedRegex(@"^\s*(?:(?:actually|correction|corrected)[,:]?\s+)?(?:according to\s+)?(?:the|my|our)\s+(?:(?:till|sales|bank|revised|updated|corrected|latest)\s+)?(?:receipts?|slips?|reports?|statements?|records?|ledgers?|invoices?|logs?|notes?)\s*(?:,\s*|\s+(?:shows?|says?|lists?|confirms?|reads?)\s+(?:that\s+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex EvidenceAttribution();

    [GeneratedRegex(@"\b(?:mov(?:e|ed)|push(?:ed)?|bring|brought|shift(?:ed)?|postpon(?:e|ed)|delay(?:ed)?)\s+(?:it|that|this|the (?:date|opening))\s+(?:back|forward|out|ahead|by|until|to)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex RelativeChange();

    private static bool IsQuestionOrRequestOnly(string quotation)
    {
        var sentences = Regex.Split(quotation.Trim(), @"(?<=[.!?;])\s+");
        return sentences.All(sentence =>
        {
            if (GivenPremise().IsMatch(sentence)) return false;
            return sentence.EndsWith('?') || StartsWithRequest(sentence) || ReportedQuestion().IsMatch(sentence);
        });
    }

    [GeneratedRegex(@"\b(?:what did (?:I|we) (?:previously )?(?:ask|request)|(?:my|our|earlier|previous|past) (?:earlier |previous |past )?(?:questions?|requests?))\b(?:\s+(?:you\s+)?(?:about|regarding|concerning))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex PastRequestIntent();

    [GeneratedRegex(@"^(?:given that|now that|since)\s+[^,?]+,\s*(?:who|what|when|where|how|should|can|could)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex GivenPremise();

    [GeneratedRegex(@"^.{1,80}?\b(?:asked|wondered)\s+(?:if|whether|what|which|when|where|who|why|how)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex ReportedQuestion();

    private static bool StartsWithRequest(string text)
        => requestOpeners.Contains(Regex.Match(text.TrimStart(), @"^[\p{L}\p{N}]+").Value);

    private static readonly HashSet<string> requestOpeners = new(StringComparer.OrdinalIgnoreCase)
    {
        "make", "create", "generate", "write", "update", "put", "show", "give", "summarize",
        "what", "when", "where", "who", "which", "why", "how", "can", "could", "did", "would", "please",
        "include", "send", "tell", "find", "list", "add", "attach", "summarise"
    };

    private static readonly HashSet<string> changeCues = new(StringComparer.OrdinalIgnoreCase)
    {
        "actually", "correction", "corrected", "instead", "rescheduled", "moved", "changed", "switched", "meant"
    };

    private static readonly HashSet<string> monthNames =
        new(System.Globalization.DateTimeFormatInfo.InvariantInfo.MonthNames, StringComparer.OrdinalIgnoreCase);

    private static string[] TopicPairs(string[] words, bool namesOnly)
    {
        var pairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < words.Length && pairs.Count < 24; i++)
        {
            string left = words[i - 1], right = words[i];
            if (!Meaningful(left) || !Meaningful(right)) continue;
            if (namesOnly && !(char.IsUpper(left[0]) && char.IsUpper(right[0]))) continue;
            pairs.Add($"{left} {right}");
        }
        return [.. pairs];
    }

    private static bool Meaningful(string term) => term.Length is >= 3 and <= 64 && !stopWords.Contains(term)
        && !historyRequestWords.Contains(term);

    [GeneratedRegex(@"^\s*(?:before|after|since)\b[^,]{1,128},\s*(?:how|what|when|where|who|which)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex TemporalQuestionLead();

    private static string[][] OriginalQuestionTerms(string question)
        => OrdinaryTerms(question, location: false).Where(forms => !temporalQueryWords.Contains(forms[0])
            && !searchQuestionScaffolding.Contains(forms[0])).ToArray();

    // In a storage update the object identifies the earlier fact. The place,
    // organization and verb can also occur in unrelated storage records.
    [GeneratedRegex(@"\b(?:keeps?|stores?|puts?)\s+([\p{L}\p{N} -]{1,96}?)\s+(?:in|on|by|near|at|inside|under|beside)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex StorageStatement();

    private static string[][]? StoredObjectTerms(string query)
    {
        var match = StorageStatement().Match(query);
        if (!match.Success || match.NextMatch().Success) return null;
        var terms = OrdinaryTerms(match.Groups[1].Value, location: true);
        return terms.Length == 0 ? null : terms;
    }

    // FTS5 handles inflection in the organization index. Require every substantive
    // term so a shared word such as "visitor" alone cannot match an unrelated policy.
    internal static string OrganizationMatch(string question)
    {
        var text = question[..Math.Min(1024, question.Length)];
        bool location = text.TrimStart().StartsWith("where ", StringComparison.OrdinalIgnoreCase);
        var terms = OriginalQuestionTerms(text).Select(forms => forms[0])
            .Where(word => !location || !locationQuestionWords.Contains(word)).ToArray();
        return terms.Length is 0 or > 16 ? string.Empty : string.Join(" AND ", terms.Select(term => $"\"{term}\""));
    }

    internal static string[][]? LocationQueryTerms(string query)
        => Regex.IsMatch(query, @"^\s*where\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            ? OrdinaryTerms(query, location: true) : null;

    private static string[][] OrdinaryTerms(string query, bool location)
        => HistoryWords(query).Where(w => w.Length <= 64 && (Meaningful(w) || w.All(char.IsDigit))
            && !ordinaryQuestionWords.Contains(w) && (!location || !locationQuestionWords.Contains(w)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(WordForms).ToArray();

    internal static string? FindLocationEvidence(string text, string[][] terms)
        => terms.Length == 0 ? null : Regex.Split(text, @"(?<=[.!?;])\s+").FirstOrDefault(sentence =>
        {
            var present = HistoryWords(sentence).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return terms.All(forms => forms.Any(present.Contains)) && !IsQuestionOrRequestOnly(sentence);
        });

    // Exact singular/plural words, not prefix matching (e.g. kit must not match kitchen).
    private static string[] WordForms(string term)
    {
        if (term.Length < 3 || !term.All(char.IsAsciiLetter)) return [term];
        if (term.EndsWith("ies", StringComparison.OrdinalIgnoreCase) && term.Length > 4)
            return [term, term[..^3] + "y"];
        if (term[^1] is 's' or 'S' && !term.EndsWith("ss", StringComparison.OrdinalIgnoreCase))
            return [term, term[..^1]];
        if (term[^1] is 'y' or 'Y' && !"aeiou".Contains(term[^2], StringComparison.OrdinalIgnoreCase))
            return [term, term[..^1] + "ies"];
        return [term, term + "s"];
    }

    private static readonly HashSet<string> ordinaryQuestionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "am", "get", "got", "gets", "usually", "typically", "these", "days", "now", "find",
        "again", "her", "his", "their",
        "was", "were", "did", "tell", "remember", "said", "say", "about", "from", "previously"
    };

    private static readonly HashSet<string> locationQuestionWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "locate", "located", "kept", "stored", "keep", "store", "put", "leave", "left", "look", "looking"
    };

    private static readonly HashSet<string> historyRequestWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "create", "make", "write", "generate", "update", "workbook", "worksheet", "spreadsheet",
        "powerpoint", "presentation", "document", "discussed", "previous", "earlier", "chat", "conversation"
    };
}
