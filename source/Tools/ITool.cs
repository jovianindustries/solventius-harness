using System.Text.Json;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public enum Risk
{
    ReadOnly,
    Write,
    Destructive
}
public interface ITool
{
    Risk Risk { get; }
    string Name { get; }
    Tool Definition { get; }
    string? Describe(Dictionary<string, JsonElement> args, ToolContext context) => null;
    Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext ctx, CancellationToken ct);
}