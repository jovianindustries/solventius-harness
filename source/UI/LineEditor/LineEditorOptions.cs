using SolventiusHarness.Core;

namespace SolventiusHarness.UI.LineEditor;

public class LineEditorOptions
{
    public string? HistoryFile { get; set; }
    public Func<IReadOnlyList<CommandSpec>> Commands { get; set; } = () => [];
    public Func<SessionMode> Mode { get; set; } = () => SessionMode.Auto;
    public Func<string?> Model { get; set; } = () => null;
    public Func<string?> Backend { get; set; } = () => null;
    public Func<string?> Thinking { get; set; } = () => null;
    public Func<string?> Workspace { get; set; } = () => null;
    public Func<bool> Untrusted { get; set; } = () => false;
    public Action? CycleMode { get; set; }
}
