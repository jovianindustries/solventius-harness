namespace SolventiusHarness.Core;

public static class Filters
{
    public const int MaxAgenticTurns = 500;
    public static HashSet<string> AlwaysIgnored { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".hg",
        ".svn",
        ".plastic",
        ".solv"
    };
    public static HashSet<string> Ignored { get; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "bin",
        "obj",
        "node_modules",
        ".vs",
        ".idea",
        "__pycache__",
        ".venv",
        "target",
        "dist",
        "build",
        ".solv"
    };
}
