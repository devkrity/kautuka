using System.Text.Json;

using Google.GenAI.Types;

using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;

using OllamaSharp.Models.Chat;

namespace Kautuka.Gateway.Infrastructure.AI;

internal sealed record ReasoningControls(string[] Levels, string? Default = null)
{
    internal static readonly ReasoningControls Unknown = new([]);

    // Preserve boolean controls separately from named levels. Sending "high" for true
    // is invalid for boolean-only models such as Gemma.
    internal static ReasoningControls FromOllama(JsonElement root)
    {
        if (!root.TryGetProperty("thinking", out var thinking) || thinking.ValueKind != JsonValueKind.Object
            || !thinking.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
            return Unknown;
        static string? Read(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.True => "on",
            JsonValueKind.False => "off",
            JsonValueKind.String when value.GetString() is "low" or "medium" or "high" or "minimal" or "xhigh" => value.GetString(),
            _ => null,
        };
        string[] levels = [.. values.EnumerateArray().Select(Read).OfType<string>().Distinct(StringComparer.Ordinal)];
        string? fallback = thinking.TryGetProperty("default", out var d) ? Read(d) : null;
        return new(levels, fallback is not null && levels.Contains(fallback) ? fallback : null);
    }

    // Conservative documented choices for providers whose list APIs don't report levels.
    internal static ReasoningControls Known(string provider, string name)
        => (provider, GoogleAiClientProvider.NormalizeModelId(name)) switch
        {
            ("gemini", "gemini-3.5-flash-lite" or "gemini-3.1-flash-lite")
                => new(["minimal", "low", "medium", "high"], "minimal"),
            ("gemini", "gemini-3.6-flash") => new(["minimal", "low", "medium", "high"], "medium"),
            ("gemini", "gemini-3-flash-preview") => new(["minimal", "low", "medium", "high"], "high"),
            ("gemini", "gemini-3.1-pro-preview") => new(["low", "medium", "high"], "high"),
            ("gemini", "gemini-3.8-flash" or "gemini-4-carbon") => new(["low", "medium", "high"], "medium"),
            ("openai" or "openai-responses", "o3" or "o3-mini" or "o4-mini" or "gpt-5" or "gpt-5-mini" or "gpt-5-nano")
                => new(["low", "medium", "high"], "medium"),
            ("openai" or "openai-responses", "gpt-5.1") => new(["none", "low", "medium", "high"], "none"),
            ("openai" or "openai-responses", "gpt-5.2" or "gpt-5.4" or "gpt-5.5")
                => new(["none", "low", "medium", "high", "xhigh"], name == "gpt-5.5" ? "medium" : "none"),
            _ => Unknown,
        };

    internal static bool Accepts(string provider, string model, string level)
        => provider == "ollama" ? level is "on" or "off" or "minimal" or "low" or "medium" or "high" or "xhigh"
            : Known(provider, model).Levels.Contains(level, StringComparer.Ordinal);

    internal static EffectiveSamplingPolicy Resolve(EffectiveSamplingPolicy policy, string provider, ModelDefinition model, string? agent)
    {
        string? level = agent ?? model.Settings.GetValueOrDefault("reasoning")?.ToString();
        if (level is null && provider == "ollama" && model.Settings.GetValueOrDefault("disableThinking")
            is true or JsonElement { ValueKind: JsonValueKind.True })
            level = "off";
        if (level is null || !Accepts(provider, model.ModelName, level)) return policy;
        return level == "off" ? policy with { DisableThinking = true } : policy with { Reasoning = level };
    }

    internal static void Apply(ChatOptions options, string provider, EffectiveSamplingPolicy policy)
    {
        if (provider == "ollama" && policy.DisableThinking)
            options.Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None };
        if (policy.Reasoning is not { } level) return;
        if (provider == "ollama")
        {
            options.RawRepresentationFactory = _ => new ChatRequest
            {
                Think = level == "on" ? new ThinkValue(true) : new ThinkValue(level),
            };
        }
        else if (provider == "gemini")
        {
            options.RawRepresentationFactory = _ => new GenerateContentConfig
            {
                ThinkingConfig = new ThinkingConfig
                {
                    ThinkingLevel = level switch
                    {
                        "minimal" => ThinkingLevel.Minimal,
                        "low" => ThinkingLevel.Low,
                        "medium" => ThinkingLevel.Medium,
                        "high" => ThinkingLevel.High,
                        _ => throw new InvalidOperationException("Unknown Gemini thinking level."),
                    },
                },
            };
        }
        else if (provider is "openai" or "openai-responses")
        {
            options.Reasoning = new ReasoningOptions
            {
                Effort = level switch
                {
                    "none" => ReasoningEffort.None,
                    "low" => ReasoningEffort.Low,
                    "medium" => ReasoningEffort.Medium,
                    "high" => ReasoningEffort.High,
                    "xhigh" => ReasoningEffort.ExtraHigh,
                    _ => throw new InvalidOperationException("Unknown reasoning effort."),
                },
            };
        }
    }
}
