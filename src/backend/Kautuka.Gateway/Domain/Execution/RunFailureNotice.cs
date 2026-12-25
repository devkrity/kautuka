namespace Kautuka.Gateway.Domain.Execution;

// Channel recipients can differ from the initiating user. Never forward raw exception text.
internal static class RunFailureNotice
{
    internal static string For(string? code) => code switch
    {
        "invalid_tool_arguments" => "Ollama could not read the model's tool arguments. That tool call was not executed.",
        "ollama_model_missing" => "Ollama could not find the selected model. Install it or choose another model in the agent settings.",
        "ollama_not_found" => "Ollama returned HTTP 404. Check the provider address and selected model.",
        "provider_stream_error" => "Ollama reported an error while generating the response.",
        "empty_response" => "The model ended its reply without returning an answer or delivering any output.",
        "context_budget_exceeded" => "The request leaves too little room for an answer. Reduce the input or select a model with a larger context window.",
        "model_length_limit" => "The model reached its token limit before returning an answer.",
        "timed_out" => "The request timed out before the helper could finish.",
        "network_access_required" => "Network access is needed. Check Network Access in Kautuka.",
        _ => "The run failed before the helper could finish. Check the conversation before trying again.",
    };
}
