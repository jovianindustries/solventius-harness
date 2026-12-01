using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using SolventiusHarness.Tools;

namespace SolventiusHarness.Core;

public static class ToolCalls
{
    public static Message WithValidArguments(Message reply)
    {
        if (reply.ToolCalls is not { Count: > 0 } calls || calls.All(c => IsJson(c.Function?.Arguments)))
        {
            return reply;
        }
        return reply with
        {
            ToolCalls = [.. calls.Select(c => IsJson(c.Function?.Arguments) ? c : c with { Function = (c.Function ?? new FunctionCall()) with { Arguments = "{}" } })]
        };
    }

    public static string NormalizedArguments(string? arguments)
    {
        try
        {
            return JsonNode.Parse(arguments ?? "")?.ToJsonString() ?? "";
        }
        catch (JsonException)
        {
            return arguments ?? "";
        }
    }

    public static bool WantsFullView(ToolCall call)
    {
        if (!IsJson(call.Function?.Arguments))
        {
            return false;
        }
        try
        {
            var args = JsonSerializer.Deserialize(call.Function!.Arguments!, Json.Api.DictionaryStringJsonElement);
            return args != null && new ToolArgs(args).Bool("show", false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

public sealed class RepeatGuard
{
    public const int MaxRepeats = 3;
    private string? _last;
    private int _count;

    public static string Refusal(string? tool) => $"error: you called {tool} with the same arguments {MaxRepeats} times in a row. It was not run again. Change your approach, or answer with what you found so far.";

    public void Reset()
    {
        _last = null;
        _count = 0;
    }

    public bool IsRepeated(ToolCall call)
    {
        string signature = $"{call.Function?.Name}\u0000{ToolCalls.NormalizedArguments(call.Function?.Arguments)}";
        _count = signature == _last ? _count + 1 : 1;
        _last = signature;
        return _count >= MaxRepeats;
    }
}

public sealed partial class OutputRepeatGuard
{
    public const int MaxRepeats = 4;
    public const int MinBodyChars = 40;
    private const string ShellTool = "run_shell";
    private string? _last;
    private int _count;

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    public static string Note => $"[harness] This is the {MaxRepeats}th run in a row with the same output. Your changes are not changing the result. Stop and rethink: re-read the task, test one assumption in a small way, or answer with what you found.";

    public void Reset()
    {
        _last = null;
        _count = 0;
    }

    public bool IsStuck(ToolCall call, string result)
    {
        if (call.Function?.Name != ShellTool || Body(result).Trim().Length < MinBodyChars)
        {
            return false;
        }
        string normalized = Digits().Replace(result, "#");
        _count = normalized == _last ? _count + 1 : 1;
        _last = normalized;
        if (_count < MaxRepeats)
        {
            return false;
        }
        _count = 0;
        return true;
    }

    private static string Body(string result)
    {
        if (!result.StartsWith("exit code:", StringComparison.Ordinal))
        {
            return result;
        }
        int newline = result.IndexOf('\n');
        return newline < 0 ? "" : result[(newline + 1)..];
    }
}
