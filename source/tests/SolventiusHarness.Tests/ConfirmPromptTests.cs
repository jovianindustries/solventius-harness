using SolventiusHarness.Tools;
using SolventiusHarness.UI;

using Spectre.Console;

namespace SolventiusHarness.Tests;

[CollectionDefinition(nameof(ConsoleCollection), DisableParallelization = true)]
public class ConsoleCollection;

[Collection(nameof(ConsoleCollection))]
public class ConfirmPromptTests : IDisposable
{
    private readonly TextReader _in = Console.In;
    private readonly TextWriter _out = Console.Out;

    public void Dispose()
    {
        Console.SetIn(_in);
        Console.SetOut(_out);
    }

    private static readonly string LongCommand = "run: Get-ChildItem -Recurse | Where-Object { $_.Length -gt 1MB } | " + new string('x', 200) + " | Remove-Item -Force (timeout 120 s)";

    public static TheoryData<string, string> Descriptions => new()
    {
        { "spectre", LongCommand },
        { "console", LongCommand },
        { "spectre", "delete file [red]old.txt[/] (5 B)" },
        { "console", "delete file [red]old.txt[/] (5 B)" }
    };

    private static async Task<(ConfirmAnswer Answer, string Shown)> Ask(string ui, string description, string typed)
    {
        Console.SetIn(new StringReader(typed + "\n"));
        if (ui == "console")
        {
            var output = new StringWriter();
            Console.SetOut(output);
            var answer = await new ConsoleUi().ConfirmAsync(description, Risk.Destructive, CancellationToken.None);
            return (answer, output.ToString());
        }

        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(new StringWriter())
        });
        console.Profile.Width = 500;
        var recorder = new Recorder(console);
        var spectreAnswer = await new SpectreUi(recorder).ConfirmAsync(description, Risk.Destructive, CancellationToken.None);
        return (spectreAnswer, recorder.ExportText());
    }

    [Theory]
    [MemberData(nameof(Descriptions))]
    public async Task Prompt_shows_the_whole_description_verbatim(string ui, string description)
    {
        var (_, shown) = await Ask(ui, description, "n");

        Assert.Contains(description, shown);
    }

    [Theory]
    [InlineData("spectre", "y", ConfirmAnswer.Yes)]
    [InlineData("spectre", "Y", ConfirmAnswer.Yes)]
    [InlineData("spectre", "yes", ConfirmAnswer.Yes)]
    [InlineData("spectre", "a", ConfirmAnswer.Always)]
    [InlineData("spectre", "A", ConfirmAnswer.Always)]
    [InlineData("spectre", "always", ConfirmAnswer.Always)]
    [InlineData("spectre", "n", ConfirmAnswer.No)]
    [InlineData("spectre", "", ConfirmAnswer.No)]
    [InlineData("spectre", "maybe", ConfirmAnswer.No)]
    [InlineData("console", "y", ConfirmAnswer.Yes)]
    [InlineData("console", "Y", ConfirmAnswer.Yes)]
    [InlineData("console", "a", ConfirmAnswer.Always)]
    [InlineData("console", "always", ConfirmAnswer.Always)]
    [InlineData("console", "n", ConfirmAnswer.No)]
    [InlineData("console", "", ConfirmAnswer.No)]
    [InlineData("console", "maybe", ConfirmAnswer.No)]
    public async Task Only_y_or_a_allows(string ui, string typed, ConfirmAnswer expected)
    {
        var (answer, _) = await Ask(ui, "run: dir (timeout 120 s)", typed);

        Assert.Equal(expected, answer);
    }

    [Theory]
    [InlineData("spectre")]
    [InlineData("console")]
    public async Task Prompt_offers_always(string ui)
    {
        var (_, shown) = await Ask(ui, "delete file a.txt", "n");

        Assert.Contains("[y/N/a]", shown);
    }
}
