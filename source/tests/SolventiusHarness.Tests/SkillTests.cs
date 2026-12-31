using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class SkillTests : IDisposable
{
    private readonly TestWorkspace _ws = new();
    private readonly FakeModelServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        _ws.Dispose();
        if (Directory.Exists(_ws.AppFolder))
        {
            Directory.Delete(_ws.AppFolder, true);
        }
    }

    private static string SkillText(string name, string description = "use it for tests", string body = "Do the thing.")
    {
        return $"---\nname: {name}\ndescription: {description}\n---\n{body}\n";
    }

    private string WriteWorkspaceSkill(string name, string? text = null)
    {
        return _ws.Write($".agents/skills/{name}/SKILL.md", text ?? SkillText(name));
    }

    private string WriteGlobalSkill(string folder, string text)
    {
        string path = Path.Combine(_ws.AppFolder, ".solv", "skills", folder, "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private IEnumerable<Skill> UserSkills => _ws.Session.Skills.All.Where(s => !s.IsBuiltIn);

    private List<string> Reload()
    {
        return _ws.Session.Skills.Reload(_ws.Session);
    }

    private Task<string> Use(object args)
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(args))!;
        return new UseSkill().RunTool(parsed, _ws.Context, TestContext.Current.CancellationToken);
    }

    private async Task<FakeUi> Run(params string?[] inputs)
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                UserModels = [new ModelConfig { Id = "fake", Endpoint = _server.Endpoint, ContextSize = 40960 }],
                SystemPrompt = "You are a test.",
                RequestTimeout = 30
            },
            AppState = new AppState { ActiveModel = "fake" }
        };
        _ws.Session.SetSessionMode(SessionMode.Manual);
        var ui = new FakeUi(inputs);
        List<ITool> tools = [new ReadFile(), new UseSkill()];
        var loop = new AgenticLoop(settings, _ws.Session, tools, ui, new Logger.Logger(), new CommandHandler(settings, _ws.Session));
        Assert.Equal("", await loop.ExecuteLoop(TestContext.Current.CancellationToken));
        return ui;
    }

    private static bool HasTool(System.Text.Json.Nodes.JsonNode request, string name)
    {
        return request["tools"]!.AsArray().Any(t => (string?)t!["function"]!["name"] == name);
    }

    [Theory]
    [InlineData("name: a", "a")]
    [InlineData("name: \"a b\"", "a b")]
    [InlineData("name: 'a'", "a")]
    [InlineData("name: a: b: c", "a: b: c")]
    public void Front_matter_reads_quotes_and_colons(string line, string expected)
    {
        Assert.True(SkillCatalog.TryParse($"---\n{line}\n---\nbody", out var fields, out var body));
        Assert.Equal(expected, fields["name"]);
        Assert.Equal("body", body);
    }

    [Theory]
    [InlineData("description: >\n  first\n  second")]
    [InlineData("description: first\n  second")]
    public void Front_matter_joins_indented_lines(string lines)
    {
        Assert.True(SkillCatalog.TryParse($"---\n{lines}\n---\n", out var fields, out _));
        Assert.Equal("first second", fields["description"]);
    }

    [Fact]
    public void Front_matter_accepts_windows_line_ends()
    {
        Assert.True(SkillCatalog.TryParse("---\r\nname: a\r\n---\r\nbody\r\n", out var fields, out var body));
        Assert.Equal("a", fields["name"]);
        Assert.Equal("body", body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no front matter")]
    [InlineData("---\nname: a\nnever closed")]
    public void Front_matter_is_refused_without_two_marker_lines(string text)
    {
        Assert.False(SkillCatalog.TryParse(text, out _, out _));
    }

    [Fact]
    public void Loader_reads_both_locations_and_the_workspace_wins()
    {
        WriteGlobalSkill("shared", SkillText("shared", "from global"));
        WriteGlobalSkill("only-global", SkillText("only-global"));
        WriteWorkspaceSkill("shared", SkillText("shared", "from workspace"));

        Assert.Contains("replaces the global skill", Assert.Single(Reload()));

        Assert.Equal(["only-global", "shared"], UserSkills.Select(s => s.Name));
        Assert.Equal("from workspace", _ws.Session.Skills.Find("shared")!.Description);
    }

    private string WriteUserSkill(string folder, string text)
    {
        string path = Path.Combine(_ws.Session.UserSkillsFolder, folder, "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Loader_reads_the_user_agents_skills_folder()
    {
        WriteUserSkill("from-home", SkillText("from-home"));

        Assert.Empty(Reload());

        var skill = Assert.Single(UserSkills);
        Assert.Equal("from-home", skill.Name);
        Assert.Equal(_ws.Session.UserSkillsFolder, skill.Root);
    }

    [Fact]
    public void Global_skill_wins_over_a_user_skill_without_a_warning()
    {
        WriteUserSkill("shared", SkillText("shared", "from user"));
        WriteGlobalSkill("shared", SkillText("shared", "from global"));

        Assert.Empty(Reload());

        Assert.Equal("from global", _ws.Session.Skills.Find("shared")!.Description);
    }

    [Fact]
    public void User_skill_wins_over_a_built_in_skill()
    {
        string name = SkillCatalog.BuiltIns[0].Name;
        WriteUserSkill(name, SkillText(name, "from user"));

        Assert.Empty(Reload());

        Assert.Equal("from user", _ws.Session.Skills.Find(name)!.Description);
    }

    [Fact]
    public void Workspace_skill_wins_over_a_user_skill_and_names_it_in_the_warning()
    {
        WriteUserSkill("shared", SkillText("shared", "from user"));
        WriteWorkspaceSkill("shared", SkillText("shared", "from workspace"));

        Assert.Contains("replaces the user skill", Assert.Single(Reload()));

        Assert.Equal("from workspace", _ws.Session.Skills.Find("shared")!.Description);
    }

    [Fact]
    public void Two_skills_with_one_name_in_the_same_folder_give_a_warning_and_the_later_one_wins()
    {
        WriteUserSkill("my-review", SkillText("review", "first"));
        WriteUserSkill("review", SkillText("review", "second"));

        var warning = Assert.Single(Reload());

        Assert.Contains($"Two skills in {_ws.Session.UserSkillsFolder} have the name review", warning);
        Assert.Contains("my-review", warning);
        Assert.Equal("second", _ws.Session.Skills.Find("review")!.Description);
    }

    [Fact]
    public void Two_workspace_skills_with_one_name_give_only_the_same_folder_warning()
    {
        WriteWorkspaceSkill("a", SkillText("dup", "first"));
        WriteWorkspaceSkill("b", SkillText("dup", "second"));

        Assert.Contains("Two skills in", Assert.Single(Reload()));
        Assert.Equal("second", _ws.Session.Skills.Find("dup")!.Description);
    }

    [Fact]
    public void Workspace_in_the_user_folder_scans_agents_skills_once_without_warnings()
    {
        _ws.Session.UserSkillsFolder = _ws.PathOf(Path.Combine(".agents", "skills"));
        WriteWorkspaceSkill("alpha");

        Assert.Empty(Reload());

        Assert.Equal(_ws.Root, Assert.Single(UserSkills).Root);
    }

    [Fact]
    public async Task Extra_file_is_read_from_a_user_skill_outside_the_workspace()
    {
        string skillFile = WriteUserSkill("alpha", SkillText("alpha"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(skillFile)!, "extra.md"), "extra text");
        Reload();

        Assert.Contains("extra text", await Use(new { name = "alpha", file = "extra.md" }));
    }

    [Fact]
    public void A_workspace_skill_that_hides_a_built_in_skill_gives_a_warning()
    {
        Reload();
        string name = _ws.Session.Skills.All.First(s => s.IsBuiltIn).Name;
        WriteWorkspaceSkill(name, SkillText(name, "from the repo"));

        var warning = Assert.Single(Reload());

        Assert.Contains($"The workspace skill {name}", warning);
        Assert.Contains("replaces the built-in skill", warning);
    }

    [Theory]
    [InlineData("no front matter", "front matter")]
    [InlineData("---\nname: a\n---\nbody", "name and a description")]
    [InlineData("---\ndescription: d\n---\nbody", "name and a description")]
    [InlineData("---\nname: a b\ndescription: d\n---\nbody", "letters, digits")]
    [InlineData("---\nname: a:b\ndescription: d\n---\nbody", "letters, digits")]
    public void Loader_skips_a_bad_skill_with_a_warning(string text, string warning)
    {
        WriteWorkspaceSkill("bad", text);
        WriteWorkspaceSkill("good");

        var warnings = Reload();

        Assert.Contains(warning, Assert.Single(warnings));
        Assert.Equal("good", Assert.Single(UserSkills).Name);
    }

    [Fact]
    public void Loader_ignores_a_folder_without_skill_file()
    {
        _ws.Write(".agents/skills/notes/readme.md", "text");

        Assert.Empty(Reload());
        Assert.Empty(UserSkills);
    }

    [Fact]
    public void Loader_cuts_a_long_description_without_a_startup_warning()
    {
        WriteWorkspaceSkill("long", SkillText("long", new string('x', SkillCatalog.MaxDescriptionChars + 50)));

        Assert.Empty(Reload());
        var skill = _ws.Session.Skills.Find("long")!;
        Assert.Equal(SkillCatalog.MaxDescriptionChars + 1, skill.Description.Length);
        Assert.True(skill.DescriptionCut);
    }

    [Fact]
    public void Skills_command_names_a_description_cut_at_the_limit()
    {
        WriteWorkspaceSkill("long", SkillText("long", new string('x', SkillCatalog.MaxDescriptionChars + 50)));
        WriteWorkspaceSkill("short", SkillText("short"));
        Reload();

        string result = new CommandHandler(new HarnessSettings(), _ws.Session).ExecuteCommand("/skills");

        Assert.Contains($"Description cut at {SkillCatalog.MaxDescriptionChars} characters: long.", result);
    }

    private const string LongDescription = "Controls the Unity Editor and projects from the command line, driving a running Editor to edit scenes and assets or run C#. "
        + "It covers installs, licenses, projects, version control, builds and tests in great detail with many options and flags. "
        + "Use when asked to install or manage Editors, licenses, or projects, set up version control, build, test, or run any unity command. "
        + "Not for package installs, which have their own skill and their own long explanation here.";

    private void WriteLongSkills(int count)
    {
        for (int i = 0; i < count; i++)
        {
            WriteWorkspaceSkill($"long-{i:D2}", SkillText($"long-{i:D2}", LongDescription));
        }
        Reload();
    }

    private static int SkillLinesLength(string list)
    {
        return list.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Sum(l => l.Length + 1);
    }

    [Fact]
    public void Long_description_reaches_the_prompt_whole_on_a_large_context()
    {
        WriteLongSkills(1);

        string list = _ws.Session.Skills.PromptList(200_000);

        Assert.Contains($"- long-00: {LongDescription}", list);
        Assert.Empty(_ws.Session.Skills.ShortenedInPrompt);
    }

    [Fact]
    public void Long_descriptions_are_shortened_on_a_small_context_and_keep_the_trigger()
    {
        WriteLongSkills(20);

        string list = _ws.Session.Skills.PromptList(32_768);

        Assert.DoesNotContain("great detail", list.Split('\n').Single(l => l.StartsWith("- long-00:", StringComparison.Ordinal)));
        Assert.Contains("- long-00: Controls the Unity Editor and projects from the command line, driving a running Editor to edit scenes and assets or run C#. Use when asked to install or manage Editors", list);
        Assert.Contains("long-00", _ws.Session.Skills.ShortenedInPrompt);
        Assert.True(SkillLinesLength(list) <= SkillCatalog.ListBudgetChars(32_768), $"skill list is {SkillLinesLength(list)} chars");
    }

    [Fact]
    public void Only_the_long_descriptions_are_shortened()
    {
        WriteLongSkills(20);
        WriteWorkspaceSkill("tiny", SkillText("tiny", "Short one. Use when tiny."));
        Reload();

        string list = _ws.Session.Skills.PromptList(32_768);

        Assert.Contains("- tiny: Short one. Use when tiny.", list);
        Assert.DoesNotContain("tiny", _ws.Session.Skills.ShortenedInPrompt);
    }

    [Fact]
    public void Skills_are_dropped_on_a_tiny_context_and_the_rest_stay_shortened_not_cut()
    {
        WriteLongSkills(30);

        string list = _ws.Session.Skills.PromptList(8_192);

        var skills = _ws.Session.Skills;
        int listedLong = list.Split('\n').Count(l => l.StartsWith("- long-", StringComparison.Ordinal));
        Assert.True(SkillLinesLength(list) <= SkillCatalog.ListBudgetChars(8_192), $"skill list is {SkillLinesLength(list)} chars");
        Assert.InRange(listedLong, 1, 29);
        Assert.Equal(30 - listedLong, skills.DroppedFromPrompt.Count(n => n.StartsWith("long-", StringComparison.Ordinal)));
        Assert.DoesNotContain("…", list);
        Assert.All(skills.DroppedFromPrompt, n => Assert.DoesNotContain($"- {n}:", list));
        Assert.All(skills.DroppedFromPrompt, n => Assert.DoesNotContain(n, skills.ShortenedInPrompt));
        Assert.Contains("- solv-guide: ", list);
    }

    [Fact]
    public void Long_skill_names_on_a_tiny_context_stay_inside_the_budget()
    {
        for (int i = 0; i < 50; i++)
        {
            WriteWorkspaceSkill($"create-tile-palette-or-rule-tiles-{i:D2}", SkillText($"create-tile-palette-or-rule-tiles-{i:D2}", LongDescription));
        }
        Reload();

        string list = _ws.Session.Skills.PromptList(4_096);

        Assert.True(SkillLinesLength(list) <= SkillCatalog.ListBudgetChars(4_096), $"skill list is {SkillLinesLength(list)} chars");
        Assert.NotEmpty(_ws.Session.Skills.DroppedFromPrompt);
    }

    [Fact]
    public void Nothing_fits_gives_no_skill_list_and_drops_everything()
    {
        WriteLongSkills(3);

        string list = _ws.Session.Skills.PromptList(10);

        Assert.Equal("", list);
        Assert.Equal(_ws.Session.Skills.All.Count, _ws.Session.Skills.DroppedFromPrompt.Count);
    }

    [Fact]
    public void Skills_command_names_the_skills_dropped_from_the_prompt()
    {
        WriteLongSkills(30);
        _ws.Session.Skills.PromptList(4_096);

        string result = new CommandHandler(new HarnessSettings(), _ws.Session).ExecuteCommand("/skills");

        Assert.Contains("Not in the prompt (no room in this model's context; load them with /<skill-name>): ", result);
    }

    [Fact]
    public void Prompt_list_without_a_context_size_keeps_descriptions_whole()
    {
        WriteLongSkills(30);

        string list = _ws.Session.Skills.PromptList();

        Assert.Contains($"- long-29: {LongDescription}", list);
    }

    [Fact]
    public void Skills_command_names_the_skills_shortened_in_the_prompt()
    {
        WriteLongSkills(20);
        _ws.Session.Skills.PromptList(32_768);

        string result = new CommandHandler(new HarnessSettings(), _ws.Session).ExecuteCommand("/skills");

        Assert.Contains("Shortened in the prompt to fit this model's context: ", result);
        Assert.Contains("long-00", result.Split('\n').Last());
    }

    [Theory]
    [InlineData("One sentence only, no trigger", "One sentence only, no trigger")]
    [InlineData("Does a thing. More detail here. Use when X happens. Not for Y.", "Does a thing. Use when X happens.")]
    [InlineData("Does a thing. More detail here.", "Does a thing.")]
    [InlineData("Use when X happens. More detail here.", "Use when X happens.")]
    [InlineData("Builds graphs. Details! Make sure to use when the user wants graphs. End.", "Builds graphs. Make sure to use when the user wants graphs.")]
    [InlineData("Reads 1.5 versions. Use for files.", "Reads 1.5 versions. Use for files.")]
    [InlineData("Does X, e.g. Y and Z. More detail. Use when Z.", "Does X, e.g. Y and Z. Use when Z.")]
    [InlineData("Works with v1. and v2. formats. Use when parsing.", "Works with v1. and v2. formats. Use when parsing.")]
    [InlineData("Does X. It helps because when tired you forget. Use when X.", "Does X. Use when X.")]
    public void Shorten_keeps_the_first_sentence_and_the_trigger(string description, string expected)
    {
        Assert.Equal(expected, SkillCatalog.ShortenDescription(description));
    }

    [Fact]
    public void Prompt_list_has_one_line_per_skill_and_no_body()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", "when alpha", "SECRET BODY"));
        Reload();

        string list = _ws.Session.Skills.PromptList();

        Assert.Contains("- alpha: when alpha", list);
        Assert.Contains("use_skill", list);
        Assert.DoesNotContain("SECRET BODY", list);
    }

    [Fact]
    public void Prompt_list_holds_only_the_built_in_skills_without_user_skills()
    {
        Reload();

        string list = _ws.Session.Skills.PromptList();

        Assert.Equal(SkillCatalog.BuiltIns.Count, list.Split('\n').Count(l => l.StartsWith("- ", StringComparison.Ordinal)));
        Assert.Contains("- skill-creator: ", list);
        Assert.Contains("- solv-guide: ", list);
    }

    [Fact]
    public async Task Unknown_skill_names_the_available_ones()
    {
        WriteWorkspaceSkill("alpha");
        WriteWorkspaceSkill("beta");
        Reload();

        Assert.Equal("error: no skill \"nope\". Available: alpha, beta, code-review, handoff, html-preview, init, pdf, skill-creator, solv-guide", await Use(new { name = "nope" }));
    }

    [Fact]
    public async Task Load_returns_the_body_without_front_matter()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", "my description", "Do the thing."));
        Reload();

        string result = await Use(new { name = "alpha" });

        Assert.StartsWith("Do the thing.", result);
        Assert.DoesNotContain("my description", result);
    }

    [Fact]
    public async Task Arguments_replace_the_placeholder()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "Review $ARGUMENTS now."));
        Reload();

        string result = await Use(new { name = "alpha", arguments = "main.cs" });

        Assert.Contains("Review main.cs now.", result);
        Assert.DoesNotContain("ARGUMENTS", result);
    }

    [Fact]
    public async Task Arguments_are_added_when_the_body_has_no_placeholder()
    {
        WriteWorkspaceSkill("alpha");
        Reload();

        Assert.EndsWith("ARGUMENTS: main.cs", await Use(new { name = "alpha", arguments = "main.cs" }));
    }

    [Fact]
    public async Task Second_load_is_short_until_the_loaded_list_clears()
    {
        WriteWorkspaceSkill("alpha");
        Reload();
        await UseAndCommit(new { name = "alpha" });

        Assert.Equal("ok: skill alpha is already loaded above; follow it", await Use(new { name = "alpha" }));

        _ws.Session.Skills.ClearLoaded();

        Assert.StartsWith("Do the thing.", await Use(new { name = "alpha" }));
    }

    [Fact]
    public async Task Long_body_is_cut_and_the_rest_is_readable()
    {
        var lines = Enumerable.Range(1, 2000).Select(i => $"line {i} of the body");
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: string.Join("\n", lines)));
        Reload();

        string first = await Use(new { name = "alpha" });
        int next = int.Parse(first[(first.IndexOf("start_line ", StringComparison.Ordinal) + 11)..].Split(']')[0]);

        Assert.True(first.Length < SkillCatalog.MaxBodyChars + 300);
        Assert.StartsWith($"line {next} of the body", await Use(new { name = "alpha", file = "SKILL.md", start_line = next }));
    }

    [Fact]
    public async Task Extra_file_is_read_from_a_global_skill_outside_the_workspace()
    {
        string skillFile = WriteGlobalSkill("alpha", SkillText("alpha"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(skillFile)!, "extra.md"), "extra text");
        Reload();

        Assert.Equal("extra text", await Use(new { name = "alpha", file = "extra.md" }));
    }

    [Fact]
    public async Task Extra_file_read_does_not_count_as_a_load()
    {
        WriteWorkspaceSkill("alpha");
        _ws.Write(".agents/skills/alpha/extra.md", "extra text");
        Reload();

        await Use(new { name = "alpha", file = "extra.md" });

        Assert.False(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("alpha")!));
    }

    [Fact]
    public async Task Missing_extra_file_is_an_error()
    {
        WriteWorkspaceSkill("alpha");
        Reload();

        Assert.StartsWith("error: file is missing", await Use(new { name = "alpha", file = "nope.md" }));
        Assert.False(_ws.Context.PathRefused);
    }

    [Fact]
    public async Task File_outside_the_skill_folder_is_refused()
    {
        WriteWorkspaceSkill("alpha");
        WriteWorkspaceSkill("beta");
        _ws.Write("secret.txt", "secret");
        Reload();

        foreach (string file in new[] { "../beta/SKILL.md", "../../../secret.txt", _ws.PathOf("secret.txt"), ".", "bad\0name" })
        {
            _ws.Context.PathRefused = false;
            string result = await Use(new { name = "alpha", file });
            Assert.StartsWith("error: file must be inside the skill folder", result);
            Assert.True(_ws.Context.PathRefused);
        }
    }

    private void LinkOrSkip(Action link)
    {
        try
        {
            link();
        }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Assert.Skip($"Symbolic links are unavailable: {e.Message}");
        }
    }

    [Fact]
    public async Task Link_inside_a_skill_folder_is_refused()
    {
        WriteWorkspaceSkill("alpha");
        string secret = Path.GetFullPath(_ws.PathOf(_ws.WriteOutside("secret")));
        Reload();
        LinkOrSkip(() => File.CreateSymbolicLink(_ws.PathOf(".agents/skills/alpha/link.txt"), secret));

        string result = await Use(new { name = "alpha", file = "link.txt" });

        Assert.StartsWith("error: file must be inside the skill folder", result);
        Assert.DoesNotContain("secret", result.Replace("error: file must be inside the skill folder", ""));
    }

    [Fact]
    public void Linked_skill_folder_is_skipped_with_a_warning()
    {
        string outside = Path.GetDirectoryName(Path.GetFullPath(_ws.PathOf(_ws.WriteOutside("x"))))!;
        File.WriteAllText(Path.Combine(outside, "SKILL.md"), SkillText("linked"));
        Directory.CreateDirectory(_ws.PathOf(".agents/skills"));
        LinkOrSkip(() => Directory.CreateSymbolicLink(_ws.PathOf(".agents/skills/linked"), outside));

        Assert.Contains("is a link", Assert.Single(Reload()));
        Assert.Empty(UserSkills);
    }

    [Fact]
    public void Linked_skills_root_in_the_workspace_is_skipped_with_a_warning()
    {
        string outside = Path.GetDirectoryName(Path.GetFullPath(_ws.PathOf(_ws.WriteOutside("x"))))!;
        Directory.CreateDirectory(Path.Combine(outside, "skills", "linked"));
        File.WriteAllText(Path.Combine(outside, "skills", "linked", "SKILL.md"), SkillText("linked"));
        LinkOrSkip(() => Directory.CreateSymbolicLink(_ws.PathOf(".agents"), outside));

        Assert.Contains("is a link", Assert.Single(Reload()));
        Assert.Empty(UserSkills);
    }

    [Fact]
    public async Task Built_in_skills_put_the_tool_and_the_list_in_every_request()
    {
        _server.Reply("hi");

        await Run("hello");

        Assert.True(HasTool(_server.Requests[0], "use_skill"));
        Assert.Contains("- skill-creator: ", (string?)_server.MessagesOf(0)[0]!["content"]);
    }

    [Fact]
    public async Task With_skills_the_tool_and_the_list_are_in_the_request()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", "when alpha", "SECRET BODY"));
        _server.Reply("hi");

        await Run("hello");

        Assert.True(HasTool(_server.Requests[0], "use_skill"));
        string system = (string)_server.MessagesOf(0)[0]!["content"]!;
        Assert.Contains("- alpha: when alpha", system);
        Assert.DoesNotContain("SECRET BODY", system);
    }

    [Fact]
    public async Task Model_loads_a_skill_with_the_tool_and_needs_no_confirm()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "SECRET BODY"));
        _server.CallTool("use_skill", new { name = "alpha" }).Reply("done");

        var ui = await Run("hello");

        Assert.Empty(ui.Confirms);
        Assert.Contains("SECRET BODY", (string)_server.MessagesOf(1)[^1]!["content"]!);
    }

    [Fact]
    public async Task Failed_turn_keeps_the_skills_it_loaded()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "SECRET BODY"));
        WriteWorkspaceSkill("beta", SkillText("beta", body: "BETA BODY"));
        _server.CallTool("use_skill", new { name = "alpha" }).Reply("done")
            .CallTool("use_skill", new { name = "beta" }).Fail(500, "{\"error\":\"busy\"}");

        await Run("first", "second");

        Assert.True(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("alpha")!));
        Assert.True(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("beta")!));
    }

    [Fact]
    public async Task Slash_skill_sends_body_and_text_to_the_model()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "Review $ARGUMENTS now."));
        _server.Reply("done");

        var ui = await Run("/alpha main.cs");

        string message = (string)_server.MessagesOf(0)[^1]!["content"]!;
        Assert.Contains("Review main.cs now.", message);
        Assert.Equal(["done"], ui.Replies);
        Assert.True(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("alpha")!));
    }

    [Fact]
    public async Task Slash_skill_without_text_works()
    {
        WriteWorkspaceSkill("alpha");
        _server.Reply("done");

        await Run("/alpha");

        Assert.Contains("Do the thing.", (string)_server.MessagesOf(0)[^1]!["content"]!);
    }

    [Fact]
    public async Task Built_in_command_wins_over_a_skill_with_the_same_name()
    {
        WriteWorkspaceSkill("help", SkillText("help", body: "SKILL HELP"));

        var ui = await Run("/help");

        Assert.Empty(_server.Requests);
        Assert.Contains(ui.Infos, i => i.StartsWith("Available commands:"));
    }

    [Fact]
    public async Task Unknown_slash_name_stays_an_unknown_command()
    {
        WriteWorkspaceSkill("alpha");

        var ui = await Run("/nope");

        Assert.Empty(_server.Requests);
        Assert.Contains(ui.Infos, i => i.StartsWith("Unknown command"));
    }

    [Fact]
    public async Task Image_path_in_the_skill_body_is_not_attached()
    {
        _ws.Write("pic.png", "not an image");
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "See pic.png for details."));
        _server.Reply("done");

        var ui = await Run("/alpha");

        Assert.Empty(ui.Errors);
    }

    [Fact]
    public async Task Compaction_clears_the_loaded_list()
    {
        WriteWorkspaceSkill("alpha");
        _server.Reply("r1").Reply("r2").Reply("r3").Reply("SUMMARY");

        await Run("/alpha", "two", "three", "/compact");

        Assert.False(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("alpha")!));
    }

    [Fact]
    public async Task Failed_turn_clears_the_loaded_list()
    {
        WriteWorkspaceSkill("alpha");
        _server.Fail(400, "bad request");

        await Run("/alpha");

        Assert.False(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("alpha")!));
    }

    [Fact]
    public async Task Changing_the_workspace_rereads_the_skills()
    {
        _ws.Write("other/.agents/skills/alpha/SKILL.md", SkillText("alpha"));
        _server.Reply("one").Reply("two");

        await Run("hello", $"/set-workspace {_ws.PathOf("other")}", "again");

        Assert.DoesNotContain("- alpha: ", (string?)_server.MessagesOf(0)[0]!["content"]);
        Assert.Contains("- alpha: ", (string?)_server.MessagesOf(1)[0]!["content"]);
    }

    [Fact]
    public void Skills_command_lists_name_folder_and_loaded_state()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", "when alpha"));
        Reload();
        var handler = new CommandHandler(new HarnessSettings(), _ws.Session);

        string before = handler.ExecuteCommand("/skills");
        _ws.Session.Skills.TryLoad(_ws.Session.Skills.Find("alpha")!, "", 10000, out _);
        _ws.Session.Skills.CommitLoad();
        string after = handler.ExecuteCommand("/skills");

        Assert.StartsWith($"Skills ({1 + SkillCatalog.BuiltIns.Count}), * = loaded:", before);
        Assert.Matches(@"\n    alpha +when alpha", before);
        Assert.DoesNotContain("alpha *", before);
        Assert.Contains(_ws.PathOf(".agents"), before);
        Assert.Matches(@"\n    alpha \* +when alpha", after);
    }

    [Fact]
    public void Skills_report_has_one_item_per_skill_with_the_full_description()
    {
        string longDescription = string.Join(' ', Enumerable.Repeat("word", 80)) + " END";
        WriteWorkspaceSkill("alpha", SkillText("alpha", longDescription));
        Reload();
        var handler = new CommandHandler(new HarnessSettings(), _ws.Session) { ScreenWidth = () => 60 };
        _ws.Session.Skills.TryLoad(_ws.Session.Skills.Find("alpha")!, "", 10000, out _);
        _ws.Session.Skills.CommitLoad();

        string text = handler.ExecuteCommand("/skills");

        var report = handler.TakeReport();
        Assert.NotNull(report);
        Assert.Equal(text, report.Text);
        var groups = report.Blocks.OfType<SolventiusHarness.UI.ReportItems>().ToList();
        Assert.Equal(2, groups.Count);
        var alpha = Assert.Single(groups[0].Items);
        Assert.Equal("alpha", alpha.Name);
        Assert.Equal("loaded", alpha.Badge);
        Assert.EndsWith("END", alpha.Text);
        Assert.Equal("built-in", groups[1].Title);
        Assert.Equal(SkillCatalog.BuiltIns.Count, groups[1].Items.Count);
        Assert.All(groups[1].Items, i => Assert.Null(i.Badge));
    }

    [Fact]
    public void Skills_command_groups_by_root_and_aligns_descriptions()
    {
        WriteWorkspaceSkill("a", SkillText("a", "first"));
        WriteWorkspaceSkill("longer-name", SkillText("longer-name", "second"));
        Reload();

        var lines = new CommandHandler(new HarnessSettings(), _ws.Session).ExecuteCommand("/skills").Split('\n');

        Assert.Equal(5 + SkillCatalog.BuiltIns.Count, lines.Length);
        Assert.StartsWith(_ws.PathOf(".agents"), lines[1]);
        Assert.Equal("built-in", lines[4]);
        Assert.Equal(lines[2].IndexOf("first", StringComparison.Ordinal), lines[3].IndexOf("second", StringComparison.Ordinal));
        Assert.DoesNotContain(_ws.PathOf(".agents"), lines[2]);
    }

    [Fact]
    public void Skills_command_cuts_a_long_description_to_the_screen_width()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", new string('x', 300)));
        Reload();
        var handler = new CommandHandler(new HarnessSettings(), _ws.Session) { ScreenWidth = () => 100 };

        var lines = handler.ExecuteCommand("/skills").Split('\n');

        Assert.Equal(99, lines[2].Length);
        Assert.EndsWith("x…", lines[2]);
    }

    [Fact]
    public void Skills_command_keeps_some_description_on_a_narrow_screen()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", new string('x', 300)));
        Reload();
        var handler = new CommandHandler(new HarnessSettings(), _ws.Session) { ScreenWidth = () => 10 };

        var lines = handler.ExecuteCommand("/skills").Split('\n');

        Assert.EndsWith(new string('x', 29) + "…", lines[2]);
    }

    [Fact]
    public void Skills_command_lists_the_built_ins_and_says_where_to_add_skills_when_there_are_none()
    {
        Reload();

        string result = new CommandHandler(new HarnessSettings(), _ws.Session).ExecuteCommand("/skills");

        Assert.Contains("built-in\n", result);
        Assert.Contains("skill-creator", result);
        Assert.Contains("Add your own:", result);
        Assert.Contains(".agents/skills", result);
    }

    [Fact]
    public void Skills_appear_in_completion_unless_a_command_has_the_name()
    {
        WriteWorkspaceSkill("alpha");
        WriteWorkspaceSkill("help");
        Reload();

        var specs = new CommandHandler(new HarnessSettings(), _ws.Session).CommandSpecs();

        Assert.Single(specs, s => s.Name == "alpha");
        Assert.Single(specs, s => s.Name == "help");
    }

    private Task<string> UseAndCommit(object args)
    {
        var result = Use(args);
        _ws.Session.Skills.CommitLoad();
        return result;
    }

    private static string CallWithUsage(string id, int promptTokens)
    {
        return """{"choices":[{"message":{"role":"assistant","content":"","tool_calls":[{"id":"ID","type":"function","function":{"name":"use_skill","arguments":"{\"name\":\"alpha\"}"}}]}}],"usage":{"prompt_tokens":TOKENS,"completion_tokens":10}}""".Replace("ID", id).Replace("TOKENS", promptTokens.ToString());
    }

    private string OutsideFolder(string content = "TOPSECRET")
    {
        return Path.GetDirectoryName(Path.GetFullPath(_ws.PathOf(_ws.WriteOutside(content))))!;
    }

    [Fact]
    public async Task Skill_folder_replaced_by_a_link_after_the_scan_is_refused()
    {
        WriteWorkspaceSkill("alpha");
        string outside = OutsideFolder();
        File.WriteAllText(Path.Combine(outside, "SKILL.md"), SkillText("alpha", body: "OUTSIDE BODY"));
        Reload();
        Directory.Delete(_ws.PathOf(".agents/skills/alpha"), true);
        LinkOrSkip(() => Directory.CreateSymbolicLink(_ws.PathOf(".agents/skills/alpha"), outside));

        Assert.StartsWith("error: cannot read", await Use(new { name = "alpha" }));
        Assert.StartsWith("error: file must be inside", await Use(new { name = "alpha", file = "secret.txt" }));
    }

    [Fact]
    public async Task Agents_folder_replaced_by_a_link_after_the_scan_is_refused()
    {
        WriteWorkspaceSkill("alpha");
        string outside = OutsideFolder();
        Directory.CreateDirectory(Path.Combine(outside, "skills", "alpha"));
        File.WriteAllText(Path.Combine(outside, "skills", "alpha", "x.txt"), "TOPSECRET");
        Reload();
        Directory.Delete(_ws.PathOf(".agents"), true);
        LinkOrSkip(() => Directory.CreateSymbolicLink(_ws.PathOf(".agents"), outside));

        Assert.StartsWith("error: file must be inside", await Use(new { name = "alpha", file = "x.txt" }));
    }

    [Fact]
    public void Linked_skill_file_is_skipped_with_a_warning()
    {
        string outside = OutsideFolder();
        File.WriteAllText(Path.Combine(outside, "SKILL.md"), SkillText("alpha"));
        Directory.CreateDirectory(_ws.PathOf(".agents/skills/alpha"));
        LinkOrSkip(() => File.CreateSymbolicLink(_ws.PathOf(".agents/skills/alpha/SKILL.md"), Path.Combine(outside, "SKILL.md")));

        Assert.Contains("is a link", Assert.Single(Reload()));
        Assert.Empty(UserSkills);
    }

    [Fact]
    public void Linked_skills_folder_under_agents_is_skipped_with_a_warning()
    {
        string outside = OutsideFolder();
        Directory.CreateDirectory(Path.Combine(outside, "alpha"));
        File.WriteAllText(Path.Combine(outside, "alpha", "SKILL.md"), SkillText("alpha"));
        Directory.CreateDirectory(_ws.PathOf(".agents"));
        LinkOrSkip(() => Directory.CreateSymbolicLink(_ws.PathOf(".agents/skills"), outside));

        Assert.Contains("is a link", Assert.Single(Reload()));
        Assert.Empty(UserSkills);
    }

    [Fact]
    public async Task Windows_path_forms_are_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows paths only");
        WriteWorkspaceSkill("alpha");
        WriteWorkspaceSkill("beta");
        Reload();

        foreach (string file in new[] { "..\\beta\\SKILL.md", @"\\?\C:\Windows\win.ini", @"\\.\PhysicalDrive0", @"\\localhost\c$\Windows\win.ini", "C:secret.txt", "\\secret.txt" })
        {
            Assert.StartsWith("error: file must be inside the skill folder", await Use(new { name = "alpha", file }));
        }
    }

    [Fact]
    public async Task Too_long_path_is_refused_and_does_not_throw()
    {
        WriteWorkspaceSkill("alpha");
        Reload();

        Assert.StartsWith("error:", await Use(new { name = "alpha", file = new string('a', 40000) }));
    }

    [Fact]
    public async Task Skill_too_large_for_the_context_is_not_marked_loaded()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "BODYMARK " + string.Join("\n", Enumerable.Repeat(new string('x', 70), 80))));
        _server.ReplyRaw(CallWithUsage("c1", 37800)).ReplyRaw(CallWithUsage("c2", 37800)).Reply("done");

        var ui = await Run("go");

        Assert.All(ui.ToolResults, r => Assert.StartsWith("error: the tool ran", r.Result));
        Assert.False(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("alpha")!));
    }

    [Fact]
    public async Task Failed_compaction_that_shortened_results_allows_a_reload()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "BODYMARK " + new string('x', 400)));
        _server.CallTool("use_skill", new { name = "alpha" }).Reply("r1").Reply("r2").Reply("r3");
        for (int i = 0; i < 4; i++)
        {
            _server.Fail(503, "busy");
        }
        _server.CallTool("use_skill", new { name = "alpha" }).Reply("done");

        var ui = await Run("one", "two", "three", "/compact", "four");

        Assert.Contains("BODYMARK", ui.ToolResults[^1].Result);
    }

    [Fact]
    public async Task Skill_body_that_starts_with_error_is_still_sent()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "error: handling rules"));
        _server.Reply("done");

        var ui = await Run("/alpha");

        Assert.Empty(ui.Errors);
        Assert.Contains("error: handling rules", (string)_server.MessagesOf(0)[^1]!["content"]!);
    }

    [Fact]
    public async Task Text_stays_when_the_placeholder_is_after_the_cut()
    {
        var filler = Enumerable.Range(1, 1000).Select(i => $"filler line {i} of the body");
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: string.Join("\n", filler) + "\nReview $ARGUMENTS now."));
        _server.Reply("done");

        await Run("/alpha main.cs");

        string message = (string)_server.MessagesOf(0)[^1]!["content"]!;
        Assert.Contains("ARGUMENTS: main.cs", message);
        Assert.Contains("Review main.cs now.", await Use(new { name = "alpha", file = "SKILL.md", start_line = 1000 }));
    }

    [Fact]
    public async Task Single_long_line_is_paged()
    {
        WriteWorkspaceSkill("alpha");
        _ws.Write(".agents/skills/alpha/big.txt", new string('x', 500000) + "END");
        Reload();

        string first = await Use(new { name = "alpha", file = "big.txt" });
        string last = await Use(new { name = "alpha", file = "big.txt", start_line = 126 });

        Assert.True(first.Length < _ws.Context.ReadFileMaxChars + 200);
        Assert.Contains("start_line", first);
        Assert.EndsWith("END", last);
    }

    [Fact]
    public async Task Empty_file_and_start_line_past_the_end_say_so()
    {
        WriteWorkspaceSkill("alpha");
        _ws.Write(".agents/skills/alpha/empty.txt", "");
        _ws.Write(".agents/skills/alpha/two.txt", "a\nb\n");
        Reload();

        Assert.Equal("ok: empty.txt is empty", await Use(new { name = "alpha", file = "empty.txt" }));
        Assert.Equal("ok: two.txt has 2 lines; nothing at start_line 9", await Use(new { name = "alpha", file = "two.txt", start_line = 9 }));
    }

    [Fact]
    public async Task Second_load_passes_the_new_arguments_on()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "Review $ARGUMENTS now."));
        Reload();
        await UseAndCommit(new { name = "alpha", arguments = "a.cs" });

        Assert.EndsWith("ARGUMENTS: b.cs", await Use(new { name = "alpha", arguments = "b.cs" }));
    }

    [Fact]
    public async Task Slash_skill_with_a_new_line_after_the_name_works()
    {
        WriteWorkspaceSkill("alpha");
        _server.Reply("done");

        await Run("/alpha\nfix this");

        Assert.Contains("ARGUMENTS: fix this", (string)_server.MessagesOf(0)[^1]!["content"]!);
    }

    [Fact]
    public async Task Built_in_command_name_in_other_case_runs_the_command_not_a_skill()
    {
        WriteWorkspaceSkill("help", SkillText("help", body: "SKILL HELP"));

        var ui = await Run("/Help");

        Assert.Empty(_server.Requests);
        Assert.Contains(ui.Infos, i => i.StartsWith("Available commands"));
    }

    [Fact]
    public async Task Image_in_the_text_after_a_slash_skill_is_attached()
    {
        WriteWorkspaceSkill("alpha");
        File.WriteAllBytes(_ws.PathOf("pic.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        _server.Reply("done");

        var ui = await Run("/alpha pic.png");

        Assert.Contains(ui.Infos, i => i.StartsWith("image attached: pic.png"));
    }

    [Fact]
    public async Task Reload_clears_the_loaded_list()
    {
        WriteWorkspaceSkill("alpha");
        Reload();
        await UseAndCommit(new { name = "alpha" });

        Reload();

        Assert.StartsWith("Do the thing.", await Use(new { name = "alpha" }));
    }

    [Fact]
    public void List_is_capped_with_a_warning_and_the_rest_stays_reachable()
    {
        for (int i = 0; i < SkillCatalog.MaxListedSkills + 5; i++)
        {
            WriteWorkspaceSkill($"s{i:D3}");
        }

        Assert.Contains("Only the first", Assert.Single(Reload()));

        Assert.Equal(SkillCatalog.MaxListedSkills, _ws.Session.Skills.PromptList().Count(c => c == '\n') - 2);
        Assert.NotNull(_ws.Session.Skills.Find($"s{SkillCatalog.MaxListedSkills + 4:D3}"));
    }

    [Fact]
    public async Task Very_large_files_are_refused()
    {
        WriteWorkspaceSkill("big", SkillText("big", body: new string('x', SkillCatalog.MaxFileBytes)));
        WriteWorkspaceSkill("alpha");
        _ws.Write(".agents/skills/alpha/big.txt", new string('x', SkillCatalog.MaxFileBytes + 1));

        Assert.Contains("larger than", Assert.Single(Reload()));
        Assert.Null(_ws.Session.Skills.Find("big"));
        Assert.Contains("larger than", await Use(new { name = "alpha", file = "big.txt" }));
    }

    private void WriteSkillWithLatePlaceholder()
    {
        var filler = Enumerable.Range(1, 1000).Select(i => $"filler line {i} of the body");
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: string.Join("\n", filler) + "\nReview $ARGUMENTS now."));
        Reload();
    }

    private Task<string> ReadLatePlaceholder()
    {
        return Use(new { name = "alpha", file = "SKILL.md", start_line = 1000 });
    }

    [Fact]
    public async Task Arguments_survive_a_history_rewrite()
    {
        WriteSkillWithLatePlaceholder();
        await Use(new { name = "alpha", arguments = "main.cs" });

        _ws.Session.Skills.ClearLoaded();

        Assert.Contains("Review main.cs now.", await ReadLatePlaceholder());
    }

    [Fact]
    public async Task Reload_forgets_the_arguments()
    {
        WriteSkillWithLatePlaceholder();
        await Use(new { name = "alpha", arguments = "main.cs" });

        Reload();

        Assert.Contains("Review  now.", await ReadLatePlaceholder());
    }

    [Fact]
    public async Task New_load_without_arguments_forgets_the_old_ones()
    {
        WriteSkillWithLatePlaceholder();
        await Use(new { name = "alpha", arguments = "old.cs" });

        await Use(new { name = "alpha" });

        Assert.Contains("Review  now.", await ReadLatePlaceholder());
    }

    [Fact]
    public async Task Arguments_of_a_second_load_reach_later_pages()
    {
        WriteSkillWithLatePlaceholder();
        await Use(new { name = "alpha", arguments = "old.cs" });
        _ws.Session.Skills.CommitLoad();

        Assert.Contains("ARGUMENTS: new.cs", await Use(new { name = "alpha", arguments = "new.cs" }));

        Assert.Contains("Review new.cs now.", await ReadLatePlaceholder());
    }

    [Fact]
    public async Task Second_load_without_arguments_keeps_the_old_ones()
    {
        WriteSkillWithLatePlaceholder();
        await Use(new { name = "alpha", arguments = "old.cs" });
        _ws.Session.Skills.CommitLoad();

        await Use(new { name = "alpha" });

        Assert.Contains("Review old.cs now.", await ReadLatePlaceholder());
    }

    [Fact]
    public async Task Extra_files_keep_a_literal_placeholder()
    {
        WriteWorkspaceSkill("alpha");
        _ws.Write(".agents/skills/alpha/notes.txt", "Write $ARGUMENTS here.");
        Reload();

        Assert.Equal("Write $ARGUMENTS here.", await Use(new { name = "alpha", file = "notes.txt", arguments = "main.cs" }));
    }

    [Fact]
    public async Task Clearing_drops_a_pending_load()
    {
        WriteWorkspaceSkill("alpha");
        Reload();
        await Use(new { name = "alpha" });

        _ws.Session.Skills.ClearLoaded();
        _ws.Session.Skills.CommitLoad();

        Assert.False(_ws.Session.Skills.IsLoaded(_ws.Session.Skills.Find("alpha")!));
    }

    [Fact]
    public void Drive_root_workspace_can_read_a_skill()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows paths only");
        WriteWorkspaceSkill("alpha");
        string folder = Path.GetFullPath(_ws.PathOf(".agents/skills/alpha"));
        var skill = new Skill("alpha", "test", folder, Path.GetPathRoot(folder)!);

        Assert.Equal(Path.Combine(folder, SkillCatalog.FileName), SkillCatalog.ResolveFile(skill, SkillCatalog.FileName));
    }

    [Fact]
    public async Task Long_line_is_not_cut_inside_the_placeholder()
    {
        string line = new string('x', SkillCatalog.MaxLineChars - 3) + "$ARGUMENTS tail";
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: line));
        Reload();

        Assert.Equal("main.cs tail", await Use(new { name = "alpha", file = "SKILL.md", start_line = 2, arguments = "main.cs" }));
    }

    [Fact]
    public async Task Long_line_is_not_cut_inside_an_emoji()
    {
        WriteWorkspaceSkill("alpha");
        _ws.Write(".agents/skills/alpha/wide.txt", new string('x', SkillCatalog.MaxLineChars - 1) + "😀tail");
        Reload();

        Assert.Equal("😀tail", await Use(new { name = "alpha", file = "wide.txt", start_line = 2 }));
    }

    [Fact]
    public async Task Use_skill_refuses_files_blocked_by_solv_ignore()
    {
        WriteWorkspaceSkill("alpha");
        _ws.Write(".agents/skills/alpha/secret.txt", "TOP-SECRET");
        _ws.Write(".solv/.ignore", ".agents/skills/alpha/secret.txt\n");
        Reload();

        string result = await Use(new { name = "alpha", file = "secret.txt" });

        Assert.Equal(ToolContext.BlockedError, result);
        Assert.True(_ws.Context.PathRefused);
        Assert.DoesNotContain("TOP-SECRET", result);
    }

    [Fact]
    public async Task Use_skill_refuses_loading_a_skill_whose_skill_md_is_blocked()
    {
        WriteWorkspaceSkill("alpha", SkillText("alpha", body: "TOP-SECRET-BODY"));
        _ws.Write(".solv/.ignore", ".agents/skills/alpha/SKILL.md\n");
        Reload();

        string result = await Use(new { name = "alpha" });

        Assert.Equal(ToolContext.BlockedError, result);
        Assert.True(_ws.Context.PathRefused);
        Assert.DoesNotContain("TOP-SECRET-BODY", result);
    }
}
