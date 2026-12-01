using SolventiusHarness.Core;
using SolventiusHarness.UI;

using Spectre.Console;

namespace SolventiusHarness.Tests;

[Collection(nameof(ConsoleCollection))]
public class InputAreaTests : IDisposable
{
    private readonly TextReader _in = Console.In;

    public void Dispose()
    {
        Console.SetIn(_in);
    }

    private static async Task<(string? Input, string[] Lines)> Type(string typed, string? target = null)
    {
        Console.SetIn(new StringReader(typed + "\n"));
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(new StringWriter())
        });
        console.Profile.Width = 40;
        var recorder = new Recorder(console);

        var input = await new SpectreUi(recorder).ReadInputAsync(SessionMode.Manual, TestContext.Current.CancellationToken, target);

        return (input, recorder.ExportText().Replace("\r", "").Split('\n'));
    }

    private static bool IsRule(string line)
    {
        return line.Length == 40 && line.Distinct().Count() == 1;
    }

    private static int CountRules(string[] lines)
    {
        return lines.Count(l => l.Length >= 40 && IsRule(l[^40..]));
    }

    [Fact]
    public async Task Prompt_has_a_full_width_rule_above_it()
    {
        var (input, lines) = await Type("hello");

        Assert.Equal("hello", input);
        Assert.True(IsRule(lines[0]), $"first line is not a rule: '{lines[0]}'");
        Assert.StartsWith("Manual >> ", lines[1]);
    }

    [Fact]
    public async Task Typed_message_is_closed_by_a_second_rule()
    {
        var (_, lines) = await Type("hello");

        Assert.Equal(2, CountRules(lines));
    }

    [Fact]
    public async Task Empty_input_gets_no_closing_rule()
    {
        var (_, lines) = await Type("");

        Assert.Equal(1, CountRules(lines));
    }

    [Fact]
    public async Task Prompt_shows_where_the_message_goes()
    {
        var (_, lines) = await Type("hello", "home (LlamaSwap)");

        Assert.StartsWith("Manual · home (LlamaSwap) >> ", lines[1]);
    }
}
