using System.Text.Json;

using Narad.Contracts;

namespace Kautuka.Gateway.RuntimePlane.Projection;

internal static class NaradChildProjectionOrder
{
    public static NaradPersistedEvent[] OrderForProjection(IEnumerable<NaradPersistedEvent> sessionHistory)
    {
        NaradPersistedEvent[] ordered = sessionHistory.OrderBy(static item => item.SessionSequence).ToArray();
        var children = new Dictionary<string, List<(int Index, long Sequence, bool Recovered)>>(StringComparer.Ordinal);
        for (int index = 0; index < ordered.Length; index++)
        {
            NaradPersistedEvent item = ordered[index];
            if (item.Sequence.HasValue || !NaradEventTypes.ShouldProjectToParentConversation(item.EventType))
            {
                continue;
            }

            JsonElement envelope = NaradEventJsonParser.ParseEnvelope(item);
            string? runId = NaradEventJsonParser.String(envelope, "runId");
            if (runId is not null && NaradEventJsonParser.IsParentConversationProjection(envelope)
                && envelope.TryGetProperty("sourceSessionSequence", out JsonElement sequence)
                && sequence.ValueKind == JsonValueKind.Number && sequence.TryGetInt64(out long sourceSequence))
            {
                children.GetOrAdd(runId, static _ => []).Add((
                    index, sourceSequence, envelope.TryGetProperty("projectionRecovered", out JsonElement marker)
                        && marker.ValueKind == JsonValueKind.True));
            }
        }

        // Reorder only the fold input for repaired children. Public history and its cursor remain append-only.
        foreach (var child in children.Values.Where(static entries => entries.Any(static entry => entry.Recovered)))
        {
            var sourceOrder = child.OrderBy(static entry => entry.Sequence).Select(entry => ordered[entry.Index]).ToArray();
            for (int index = 0; index < child.Count; index++)
            {
                ordered[child[index].Index] = sourceOrder[index];
            }
        }

        return ordered;
    }

    public static bool IsRecoveredParentProjection(NaradPersistedEvent item)
        => !item.Sequence.HasValue && NaradEventTypes.ShouldProjectToParentConversation(item.EventType)
            && NaradEventJsonParser.ParseEnvelope(item).TryGetProperty("projectionRecovered", out JsonElement marker)
            && marker.ValueKind == JsonValueKind.True;
}
