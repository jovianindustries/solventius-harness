using System.Text.Json;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class BuiltInSkillTests : IDisposable
{
    private readonly TestWorkspace _ws = new();

    public void Dispose()
    {
        _ws.Dispose();
    }

    private SkillCatalog Skills => _ws.Session.Skills;

    private string GlobalSkill(string name) => Path.Combine(_ws.Session.GlobalSkillsFolder, name, "SKILL.md");

    private static string SkillText(string name, string description = "use it for tests", string body = "Do the thing.")
    {
        return $"---\nname: {name}\ndescription: {description}\n---\n{body}\n";
    }

    private Task<string> Use(object args)
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(args))!;
        return new UseSkill().RunTool(parsed, _ws.Context, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Built_in_skills_are_embedded_with_a_name_and_a_description()
    {
        Assert.Equal(["code-review", "handoff", "html-preview", "init", "pdf", "skill-creator", "solv-guide"], SkillCatalog.BuiltIns.Select(s => s.Name).Order());
        Assert.All(SkillCatalog.BuiltIns, s => Assert.StartsWith("Use when", s.Description));
        Assert.All(SkillCatalog.BuiltIns, s => Assert.True(s.IsBuiltIn));
    }

    [Fact]
    public void Built_in_skill_first_part_fits_one_page_on_the_smallest_context()
    {
        Assert.All(SkillCatalog.BuiltIns, s =>
        {
            var lines = s.BuiltInText!.Split('\n');
            int part2 = Array.FindIndex(lines, l => l.StartsWith("Part 2: ", StringComparison.Ordinal));
            int firstPart = part2 < 0 ? s.BuiltInText.Length : string.Join("\n", lines[..part2]).Length;
            Assert.True(firstPart < 4200, $"{s.Name} has {firstPart} chars before part 2");
        });
    }

    [Fact]
    public async Task Solv_guide_points_to_the_line_where_part_2_starts()
    {
        var guide = SkillCatalog.BuiltIns.Single(s => s.Name == "solv-guide");
        var lines = guide.BuiltInText!.Split('\n');
        int part2 = Array.IndexOf(lines, "Part 2: settings.json") + 1;

        Assert.True(part2 > 0);
        Assert.Contains($"start_line {part2}.", guide.BuiltInText);
        Skills.Reload(_ws.Session);
        string page = await Use(new { name = "solv-guide", file = "SKILL.md", start_line = part2 });
        Assert.StartsWith("Part 2: settings.json", page);
    }

    [Fact]
    public void Solv_guide_lists_every_setting_and_command()
    {
        var guide = SkillCatalog.BuiltIns.Single(s => s.Name == "solv-guide").BuiltInText!;
        var settings = typeof(UserSettings).GetProperties().Select(p => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name))
            .Concat(typeof(Backends).GetProperties().Select(p => System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name)))
            .Concat(["context_size", "max_tokens", "vision"]);
        var commands = typeof(Commands).GetFields().Select(f => "/" + (string)f.GetValue(null)!);

        Assert.All(settings, key => Assert.Contains($"`{key}`", guide));
        Assert.All(commands, command => Assert.Contains($"`{command}", guide));
    }

    [Fact]
    public void Reload_lists_the_built_ins_without_warnings()
    {
        Assert.Empty(Skills.Reload(_ws.Session));

        Assert.NotNull(Skills.Find("skill-creator"));
        Assert.NotNull(Skills.Find("solv-guide"));
        Assert.NotNull(Skills.Find("handoff"));
        Assert.NotNull(Skills.Find("init"));
        Assert.NotNull(Skills.Find("pdf"));
        Assert.NotNull(Skills.Find("html-preview"));
    }

    [Fact]
    public async Task Loading_a_built_in_fills_in_the_global_skills_folder()
    {
        Skills.Reload(_ws.Session);

        string text = await Use(new { name = "skill-creator" });

        Assert.Contains(_ws.Session.GlobalSkillsFolder, text);
        Assert.DoesNotContain("$GLOBAL_SKILLS_FOLDER", text);
        Assert.DoesNotContain("name: skill-creator", text);
        Assert.DoesNotContain("[read extra files", text);
    }

    [Fact]
    public async Task A_built_in_has_no_extra_files_but_its_skill_file_can_be_read()
    {
        Skills.Reload(_ws.Session);

        Assert.Contains("no extra files", await Use(new { name = "solv-guide", file = "notes.md" }));
        Assert.Contains("Session modes", await Use(new { name = "solv-guide", file = "SKILL.md" }));
    }

    [Fact]
    public void A_workspace_skill_replaces_a_built_in_with_the_same_name()
    {
        _ws.Write(".agents/skills/skill-creator/SKILL.md", SkillText("skill-creator", "my own"));

        Skills.Reload(_ws.Session);

        Assert.False(Skills.Find("skill-creator")!.IsBuiltIn);
        Assert.Equal("my own", Skills.Find("skill-creator")!.Description);
    }

    [Fact]
    public void A_global_skill_replaces_a_built_in_with_the_same_name()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(GlobalSkill("solv-guide"))!);
        File.WriteAllText(GlobalSkill("solv-guide"), SkillText("solv-guide", "mine"));

        Skills.Reload(_ws.Session);

        Assert.Equal("mine", Skills.Find("solv-guide")!.Description);
    }

    [Fact]
    public async Task Creating_a_skill_makes_it_available_at_once_and_keeps_loaded_skills()
    {
        Skills.Reload(_ws.Session);
        await Use(new { name = "solv-guide" });
        Skills.CommitLoad();

        string result = await _ws.Run(new CreateFile(), new { path = ".agents/skills/notes/SKILL.md", content = SkillText("notes") });

        Assert.StartsWith("ok: created", result);
        Assert.Contains("skill notes is ready: call use_skill with name notes", result);
        Assert.NotNull(Skills.Find("notes"));
        Assert.True(Skills.IsLoaded(Skills.Find("solv-guide")!));
    }

    [Fact]
    public async Task A_broken_skill_file_returns_the_warning_to_the_model()
    {
        Skills.Reload(_ws.Session);

        string result = await _ws.Run(new CreateFile(), new { path = ".agents/skills/bad/SKILL.md", content = "no front matter" });

        Assert.Contains("warning: Skill skipped:", result);
        Assert.Contains("front matter", result);
        Assert.Null(Skills.Find("bad"));
    }

    [Fact]
    public async Task Editing_a_loaded_skill_lets_the_model_load_it_again()
    {
        _ws.Write(".agents/skills/notes/SKILL.md", SkillText("notes", body: "old body"));
        Skills.Reload(_ws.Session);
        await Use(new { name = "notes" });
        Skills.CommitLoad();

        await _ws.Run(new EditFile(), new { path = ".agents/skills/notes/SKILL.md", old_string = "old body", new_string = "new body" });

        Assert.False(Skills.IsLoaded(Skills.Find("notes")!));
        Assert.Contains("new body", await Use(new { name = "notes" }));
    }

    [Fact]
    public async Task Changing_the_description_says_the_skill_is_ready()
    {
        _ws.Write(".agents/skills/notes/SKILL.md", SkillText("notes", "old description"));
        Skills.Reload(_ws.Session);

        string result = await _ws.Run(new EditFile(), new { path = ".agents/skills/notes/SKILL.md", old_string = "old description", new_string = "new description" });

        Assert.Contains("skill notes is ready", result);
        Assert.Equal("new description", Skills.Find("notes")!.Description);
    }

    [Fact]
    public async Task Deleting_a_skill_folder_removes_the_skill()
    {
        _ws.Write(".agents/skills/notes/SKILL.md", SkillText("notes"));
        Skills.Reload(_ws.Session);

        string result = await _ws.Run(new DeleteFileOrFolder(), new { path = ".agents/skills/notes", recursive = true });

        Assert.Contains("skill notes is no longer available", result);
        Assert.Null(Skills.Find("notes"));
    }

    [Fact]
    public async Task Deleting_the_whole_skills_folder_removes_its_skills()
    {
        _ws.Write(".agents/skills/notes/SKILL.md", SkillText("notes"));
        Skills.Reload(_ws.Session);

        string result = await _ws.Run(new DeleteFileOrFolder(), new { path = ".agents/skills", recursive = true });

        Assert.Contains("skill notes is no longer available", result);
        Assert.Null(Skills.Find("notes"));
    }

    [Fact]
    public async Task Writing_outside_the_skill_folders_adds_no_note()
    {
        Skills.Reload(_ws.Session);

        Assert.Equal("ok: created a.md (5 lines)", await _ws.Run(new CreateFile(), new { path = "a.md", content = SkillText("a") }));
        Assert.Null(Skills.Find("a"));
    }

    [Fact]
    public async Task An_extra_file_in_a_skill_folder_adds_no_note()
    {
        _ws.Write(".agents/skills/notes/SKILL.md", SkillText("notes"));
        Skills.Reload(_ws.Session);

        Assert.Equal("ok: created .agents/skills/notes/api.md (1 lines)", await _ws.Run(new CreateFile(), new { path = ".agents/skills/notes/api.md", content = "x" }));
    }

    [Fact]
    public async Task File_tools_may_write_a_global_skill_by_its_full_path()
    {
        Skills.Reload(_ws.Session);

        string result = await _ws.Run(new CreateFile(), new { path = GlobalSkill("everywhere"), content = SkillText("everywhere") });

        Assert.StartsWith("ok: created", result);
        Assert.Contains("skill everywhere is ready", result);
        Assert.True(File.Exists(GlobalSkill("everywhere")));
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("AGENTS.md")]
    [InlineData("skills")]
    public void The_rest_of_the_global_config_folder_stays_outside(string name)
    {
        string path = Path.Combine(_ws.AppFolder, _ws.Session.ConfigFolder, name);

        Assert.Null(_ws.Context.ResolveInWorkspace(path));
    }

    [Fact]
    public void A_path_that_climbs_out_of_the_global_skills_folder_is_refused()
    {
        string path = Path.Combine(_ws.Session.GlobalSkillsFolder, "x", "..", "..", "settings.json");

        Assert.Null(_ws.Context.ResolveInWorkspace(path));
    }

    [Fact]
    public void A_link_inside_the_global_skills_folder_is_refused()
    {
        string outside = Path.GetDirectoryName(Path.GetFullPath(_ws.PathOf(_ws.WriteOutside("x"))))!;
        Directory.CreateDirectory(_ws.Session.GlobalSkillsFolder);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_ws.Session.GlobalSkillsFolder, "linked"), outside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("creating links needs more rights here");
        }

        Assert.Null(_ws.Context.ResolveInWorkspace(Path.Combine(_ws.Session.GlobalSkillsFolder, "linked", "secret.txt")));
    }

    [Fact]
    public void Only_paths_under_the_global_skills_folder_count_as_global_skills()
    {
        Assert.True(_ws.Context.TargetsGlobalSkills(GlobalSkill("a")));
        Assert.False(_ws.Context.TargetsGlobalSkills(_ws.Session.GlobalSkillsFolder));
        Assert.False(_ws.Context.TargetsGlobalSkills(".agents/skills/a/SKILL.md"));
        Assert.False(_ws.Context.TargetsGlobalSkills(_ws.Session.GlobalSkillsFolder + "-other" + Path.DirectorySeparatorChar + "a"));
    }

    [Fact]
    public void System_prompt_includes_html_preview_auto_trigger_when_skills_are_enabled()
    {
        Skills.Reload(_ws.Session);
        var prompt = new SystemPrompt(new UserSettings(), _ws.Session, new FakeUi());

        Assert.Contains("call use_skill with html-preview first", prompt.Build());

        prompt.UseSkills = false;
        Assert.DoesNotContain("call use_skill with html-preview first", prompt.Build());
    }
}
