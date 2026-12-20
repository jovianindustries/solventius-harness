namespace SolventiusHarness.Core;

public static class Secrets
{
    public const int MinLength = 8;
    public const string Hidden = "[hidden]";
    public static readonly string[] KnownKeyVariables = ["ANTHROPIC_API_KEY", "OPENAI_API_KEY", "GEMINI_API_KEY", "GOOGLE_API_KEY"];

    private static readonly Lock _lock = new();
    private static readonly HashSet<string> _values = [];

    public static void Add(string? value)
    {
        string? trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length < MinLength)
        {
            return;
        }

        lock (_lock)
        {
            _values.Add(trimmed);
        }
    }

    public static string Hide(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        lock (_lock)
        {
            foreach (string value in _values.OrderByDescending(v => v.Length))
            {
                text = text.Replace(value, Hidden, StringComparison.Ordinal);
            }
        }
        return text;
    }

    public static void Clear()
    {
        lock (_lock)
        {
            _values.Clear();
        }
    }
}
