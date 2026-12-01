using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class RipgrepOfferTests
{
    private readonly FakeUi _ui = new();
    private readonly List<string> _runs = [];
    private string? _installed;
    private int _exitCode;

    private RipgrepOffer Offer(bool windows = true, bool mac = false, bool managerOnPath = true)
    {
        return new RipgrepOffer(_ui)
        {
            Find = () => _installed,
            Refresh = () => _runs.Count > 0 && _exitCode == 0 ? @"C:\tools\rg.exe" : null,
            OnPath = _ => managerOnPath,
            Run = (exe, args, _) =>
            {
                _runs.Add($"{exe} {string.Join(' ', args)}");
                return Task.FromResult(_exitCode);
            },
            IsWindows = windows,
            IsMac = mac
        };
    }

    [Fact]
    public async Task Nothing_is_asked_when_rg_is_installed()
    {
        _installed = @"C:\tools\rg.exe";

        await Offer().OfferAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_ui.Asks);
        Assert.Empty(_ui.Infos);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("yes")]
    public async Task Yes_runs_winget_on_windows_and_grep_uses_rg_at_once(string answer)
    {
        _ui.AskAnswer = answer;

        await Offer().OfferAsync(TestContext.Current.CancellationToken);

        Assert.Contains("ripgrep (rg) is not installed", Assert.Single(_ui.Asks));
        Assert.Equal(["winget install --id BurntSushi.ripgrep.MSVC --exact --accept-source-agreements --accept-package-agreements"], _runs);
        Assert.Contains(@"ripgrep installed: grep now uses C:\tools\rg.exe.", _ui.Infos);
    }

    [Fact]
    public async Task Yes_runs_brew_on_macos()
    {
        _ui.AskAnswer = "1";

        await Offer(windows: false, mac: true).OfferAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["brew install ripgrep"], _runs);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("no")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Any_other_answer_installs_nothing(string? answer)
    {
        _ui.AskAnswer = answer;

        await Offer().OfferAsync(TestContext.Current.CancellationToken);

        Assert.Single(_ui.Asks);
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task A_failed_install_warns_with_the_manual_link()
    {
        _ui.AskAnswer = "1";
        _exitCode = 5;

        await Offer().OfferAsync(TestContext.Current.CancellationToken);

        Assert.Contains(_ui.Warnings, w => w.Contains("failed (exit code 5)") && w.Contains(RipgrepOffer.ManualHint));
    }

    [Fact]
    public async Task On_linux_solv_only_shows_how_to_install()
    {
        await Offer(windows: false).OfferAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_ui.Asks);
        Assert.Contains(_ui.Infos, i => i.Contains("sudo apt install ripgrep") && i.Contains(RipgrepOffer.ManualHint));
    }

    [Fact]
    public async Task Without_winget_windows_shows_the_manual_link()
    {
        await Offer(managerOnPath: false).OfferAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_ui.Asks);
        Assert.Contains(_ui.Infos, i => i.Contains(RipgrepOffer.ManualHint) && !i.Contains("apt"));
    }
}
