using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public class ChangelogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"solv-changelog-{Guid.NewGuid():N}");
    private string VersionFile => Path.Combine(_folder, ".solv", Changelog.LastVersionFile);

    private const string Text = """
        # Changelog

        Intro text.

        ## [Unreleased]

        ### Added
        - Unreleased thing.

        ## [0.12.0] - 2026-11-13

        ### Added
        - Twelve thing.

        ## [0.11.1] - 2026-11-09

        ### Fixed
        - Eleven-one thing.

        ## [0.11.0] - 2026-11-01

        ### Added
        - Eleven thing.
        """;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    private bool Run(string version, bool existingInstall, out string? previous)
    {
        return Changelog.RecordRun(VersionFile, version, existingInstall, out previous);
    }

    [Fact]
    public void Fresh_install_records_the_version_and_shows_nothing()
    {
        Assert.False(Run("0.12.0", false, out var previous));
        Assert.Null(previous);
        Assert.Equal("0.12.0", File.ReadAllText(VersionFile));
    }

    [Fact]
    public void Existing_install_without_a_version_file_counts_as_an_update_from_an_unknown_version()
    {
        Assert.True(Run("0.13.0", true, out var previous));
        Assert.Null(previous);
        Assert.False(Run("0.13.0", true, out _));
    }

    [Fact]
    public void Existing_dev_install_without_a_version_file_shows_nothing()
    {
        Assert.False(Run("0.13.1-dev.2", true, out _));
        Assert.Equal("0.13.1-dev.2", File.ReadAllText(VersionFile));
    }

    [Fact]
    public void Update_returns_the_previous_version_once()
    {
        Run("0.11.0", false, out _);

        Assert.True(Run("0.12.0", true, out var previous));
        Assert.Equal("0.11.0", previous);
        Assert.False(Run("0.12.0", true, out _));
    }

    [Fact]
    public void Downgrade_shows_nothing_and_records_the_version()
    {
        Run("0.12.0", false, out _);

        Assert.False(Run("0.11.0", true, out var previous));
        Assert.Null(previous);
        Assert.Equal("0.11.0", File.ReadAllText(VersionFile));
    }

    [Fact]
    public void Dev_build_shows_nothing()
    {
        Run("0.12.0", false, out _);

        Assert.False(Run("0.12.1-dev.3", true, out _));
        Assert.Equal("0.12.1-dev.3", File.ReadAllText(VersionFile));
    }

    [Fact]
    public void Broken_version_file_shows_nothing_and_is_replaced()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VersionFile)!);
        File.WriteAllText(VersionFile, "garbage");

        Assert.False(Run("0.12.0", true, out var previous));
        Assert.Null(previous);
        Assert.Equal("0.12.0", File.ReadAllText(VersionFile));
    }

    [Fact]
    public void Previous_version_with_spaces_and_newline_still_matches()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VersionFile)!);
        File.WriteAllText(VersionFile, "0.12.0\n");

        Assert.False(Run("0.12.0", true, out _));
    }

    [Fact]
    public void After_an_update_every_version_since_the_previous_one_is_listed()
    {
        string result = Changelog.WhatsNew(Text, "0.12.0", "0.11.0");

        Assert.Contains("## [0.12.0] - 2026-11-13", result);
        Assert.Contains("Twelve thing", result);
        Assert.Contains("## [0.11.1] - 2026-11-09", result);
        Assert.Contains("Eleven-one thing", result);
        Assert.DoesNotContain("Eleven thing", result);
        Assert.DoesNotContain("Unreleased thing", result);
    }

    [Fact]
    public void Without_a_previous_version_only_the_current_one_is_listed()
    {
        string result = Changelog.WhatsNew(Text, "0.11.1", null);

        Assert.StartsWith("## [0.11.1]", result);
        Assert.DoesNotContain("Twelve thing", result);
        Assert.DoesNotContain("Eleven thing", result);
    }

    [Fact]
    public void Unstamped_release_uses_the_unreleased_section_as_its_own()
    {
        string result = Changelog.WhatsNew(Text, "0.13.0", "0.12.0");

        Assert.Equal("## [0.13.0]\n### Added\n- Unreleased thing.", result);
    }

    [Fact]
    public void Unstamped_release_skipping_versions_lists_them_too()
    {
        string result = Changelog.WhatsNew(Text, "0.13.0", "0.11.1");

        Assert.Contains("## [0.13.0]", result);
        Assert.Contains("Unreleased thing", result);
        Assert.Contains("Twelve thing", result);
        Assert.DoesNotContain("Eleven-one thing", result);
    }

    [Fact]
    public void Dev_build_shows_the_unreleased_section()
    {
        string result = Changelog.WhatsNew(Text, "0.12.1-dev.4", null);

        Assert.StartsWith("## [Unreleased]", result);
        Assert.Contains("Unreleased thing", result);
    }

    [Fact]
    public void Empty_unreleased_section_is_skipped()
    {
        string text = Text.ReplaceLineEndings("\n").Replace("### Added\n- Unreleased thing.\n", "");

        Assert.StartsWith("## [0.12.0]", Changelog.WhatsNew(text, "0.12.0", null));
    }

    [Fact]
    public void Windows_line_endings_are_read()
    {
        string result = Changelog.WhatsNew(Text.ReplaceLineEndings("\r\n"),"0.12.0", "0.11.1");

        Assert.Equal("## [0.12.0] - 2026-11-13\n### Added\n- Twelve thing.", result);
    }

    [Fact]
    public void Missing_changelog_and_unknown_version_give_a_message()
    {
        Assert.Equal("The changelog is not part of this build.", Changelog.WhatsNew(null, "0.12.0", null));
        Assert.Contains("Unknown version", Changelog.WhatsNew(Text, "unknown", null));
        string noUnreleased = Text.ReplaceLineEndings("\n").Replace("### Added\n- Unreleased thing.\n", "");
        Assert.Equal("The changelog lists no changes for 0.10.0.", Changelog.WhatsNew(noUnreleased, "0.10.0", null));
    }

    [Fact]
    public void Embedded_changelog_ships_in_the_binary()
    {
        string? text = Changelog.ReadEmbedded();

        Assert.NotNull(text);
        Assert.Contains("## [Unreleased]", text);
    }

    [Fact]
    public void Changelog_command_uses_the_previous_version()
    {
        var handler = new CommandHandler(new HarnessSettings(), new SessionData())
        {
            ChangelogText = () => Text,
            Version = "0.12.0",
            PreviousVersion = "0.11.0"
        };

        string result = handler.ExecuteCommand("/changelog");

        Assert.Contains("Twelve thing", result);
        Assert.Contains("Eleven-one thing", result);
        Assert.Contains("/changelog", handler.ExecuteCommand("/help"));
    }
}
