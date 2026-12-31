using System.Diagnostics;
using System.Text.Json;

using SolventiusHarness.Logger;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Core;

public sealed class ToolRunner(ILogger log)
{
    public async Task<string> RunAsync(ToolCall call, IReadOnlyList<ITool> tools, ToolContext? context, ToolApproval approval, bool? preApproved, TurnMeter? meter, CancellationToken ct)
    {
        Dictionary<string, JsonElement>? args;
        try
        {
            args = JsonSerializer.Deserialize(call.Function!.Arguments!, Json.Api.DictionaryStringJsonElement);
        }
        catch (Exception e)
        {
            return $"error: {e.Message}";
        }
        if (args == null)
        {
            return "error: the tool arguments must be a JSON object.";
        }

        ITool? tool = tools.FirstOrDefault(t => t.Name == call.Function?.Name);
        if (tool == null || context == null)
        {
            return $"error: unknown tool '{call.Function?.Name}'. Available: {string.Join(", ", tools.Select(t => t.Name))}";
        }
        try
        {
            (bool isApproved, string message) = await approval.ResolveAsync(tool, args, $"{tool.Name}: {call.Function!.Arguments}", context, ct, null, preApproved);
            if (!isApproved)
            {
                return message;
            }
            long start = Stopwatch.GetTimestamp();
            bool untrusted = UntrustedInput.IsSource(tool);
            try
            {
                string result = await tool.RunTool(args, context, ct);
                if (tool is WebFetch or WebSearch && !IsErrorOutput(result))
                {
                    context.SessionData.KnownUrls.AddFrom(result);
                }
                if (untrusted)
                {
                    context.SessionData.MarkUntrusted(tool.Name);
                    result = UntrustedInput.Wrap(tool.Name, result);
                }
                return !context.SubAgent && await context.SessionData.ConfigGuard.CheckAsync(context.Ui, ct) is { } note ? $"{result}\n\n{note}" : result;
            }
            finally
            {
                if (untrusted)
                {
                    context.SessionData.MarkUntrusted(tool.Name);
                }
                meter?.AddTool(tool.Name, Stopwatch.GetElapsedTime(start));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            log.LogException(e);
            return $"error: {e.Message}";
        }
    }

    internal static bool IsErrorOutput(string? result)
    {
        if (string.IsNullOrEmpty(result))
        {
            return false;
        }
        return result.StartsWith("error:", StringComparison.OrdinalIgnoreCase)
            || result.StartsWith("cancelled:", StringComparison.OrdinalIgnoreCase)
            || result.StartsWith("blocked:", StringComparison.OrdinalIgnoreCase)
            || result.StartsWith("refused:", StringComparison.OrdinalIgnoreCase);
    }
}
