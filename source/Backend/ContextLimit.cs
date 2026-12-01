namespace SolventiusHarness.Backend;

internal static class ContextLimit
{
    private static readonly string[] Markers =
    [
        "context_length_exceeded",
        "prompt is too long",
        "exceed_context_size_error",
        "exceeds the maximum number of tokens",
        "maximum context length",
        "thinking_budget_capacity_insufficient"
    ];

    internal static bool IsExceeded(int status, string body)
    {
        return status is 400 or 413 && Markers.Any(m => body.Contains(m, StringComparison.OrdinalIgnoreCase));
    }
}
