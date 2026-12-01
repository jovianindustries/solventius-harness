namespace SolventiusHarness;

public record CompletionItem(string Value, string Hint, bool Continues = false, string? Match = null);

public record CommandSpec(string Name, string Description, Func<string, IReadOnlyList<CompletionItem>>? Values = null, bool TypedValueIsValid = false);
