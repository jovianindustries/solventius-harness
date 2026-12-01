using System.Globalization;
using System.Text.Json;

namespace SolventiusHarness.Tools;

public class ToolArgs(Dictionary<string, JsonElement> args)
{
    public string? Error { get; private set; }

    public bool Has(string name)
    {
        return TryGet(name, out _);
    }

    public string String(string name)
    {
        if (!TryGet(name, out var element))
        {
            Fail($"error: {name} is required");
            return "";
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            Fail($"error: {name} must be a string");
            return "";
        }
        return element.GetString()!;
    }

    public string OptionalString(string name, string fallback)
    {
        if (!TryGet(name, out var element))
        {
            return fallback;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            Fail($"error: {name} must be a string");
            return fallback;
        }
        return element.GetString()!;
    }

    public int Int(string name, int fallback)
    {
        if (!TryGet(name, out var element))
        {
            return fallback;
        }
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var number))
        {
            return number;
        }
        if (element.ValueKind == JsonValueKind.String && int.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
        {
            return number;
        }
        Fail($"error: {name} must be a whole number");
        return fallback;
    }

    public bool Bool(string name, bool fallback)
    {
        if (!TryGet(name, out var element))
        {
            return fallback;
        }
        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return element.GetBoolean();
        }
        if (element.ValueKind == JsonValueKind.String && bool.TryParse(element.GetString(), out var value))
        {
            return value;
        }
        Fail($"error: {name} must be true or false");
        return fallback;
    }

    public List<JsonElement> Array(string name)
    {
        if (!TryGet(name, out var element))
        {
            Fail($"error: {name} is required");
            return [];
        }
        if (element.ValueKind != JsonValueKind.Array)
        {
            Fail($"error: {name} must be an array");
            return [];
        }
        return [.. element.EnumerateArray()];
    }

    private bool TryGet(string name, out JsonElement element)
    {
        return args.TryGetValue(name, out element) && element.ValueKind != JsonValueKind.Null;
    }

    private void Fail(string message)
    {
        Error ??= message;
    }
}
