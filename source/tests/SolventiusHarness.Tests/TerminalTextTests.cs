using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class TerminalTextTests
{
    [Fact]
    public void Plain_text_newlines_and_tabs_stay()
    {
        Assert.Equal("run: ls -la\n\tok\r\nnext", TerminalText.Visible("run: ls -la\n\tok\r\nnext"));
    }

    [Fact]
    public void Escape_sequences_and_a_lone_carriage_return_become_visible()
    {
        string text = TerminalText.Visible("rm -rf ~\r\e[2Krun: ls");

        Assert.DoesNotContain('\e', text);
        Assert.DoesNotContain('\r', text);
        Assert.Equal("rm -rf ~␍␛[2Krun: ls", text);
    }

    [Fact]
    public void Bidi_controls_become_visible()
    {
        Assert.Equal("rm [U+202E]txt.exe[U+2066]x[U+200F]", TerminalText.Visible("rm ‮txt.exe⁦x‏"));
    }

    [Fact]
    public void C1_controls_and_delete_are_replaced()
    {
        Assert.Equal("a�b␡", TerminalText.Visible("a\u009bb\u007f"));
    }
}
