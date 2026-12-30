using SolventiusHarness.Core;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

[CollectionDefinition(nameof(ExitCodeCollection), DisableParallelization = true)]
public class ExitCodeCollection;

[Collection(nameof(ExitCodeCollection))]
public class CommandHandlerTests : IDisposable
{
    private readonly HarnessSettings _settings = new()
    {
        UserSettings = new UserSettings
        {
            UserModels =
            [
                new ModelConfig { Id = "small", Endpoint = "http://localhost:1/" },
                new ModelConfig { Id = "big", Endpoint = "http://localhost:2/" }
            ]
        }
    };

    private readonly SessionData _session = new();
    private readonly CommandHandler _handler;

    public CommandHandlerTests()
    {
        Environment.ExitCode = 0;
        _handler = new CommandHandler(_settings, _session);
    }

    public void Dispose()
    {
        Environment.ExitCode = 0;
    }

    [Fact]
    public void Added_command_runs_and_shows_in_help_and_completion()
    {
        _handler.AddCommand("ping", c => $"pong:{c}", "/ping - Answer pong");

        Assert.Equal("pong:ping now", _handler.ExecuteCommand("/ping now"));
        Assert.Contains("/ping - Answer pong", _handler.ExecuteCommand("/help"));
        Assert.Contains(_handler.CommandSpecs(), s => s.Name == "ping" && s.Description == "Answer pong");
    }

    [Fact]
    public void Command_names_ignore_case()
    {
        _handler.AddCommand("ping", c => $"pong:{c}", "/ping - Answer pong");

        Assert.Equal("pong:PING now", _handler.ExecuteCommand("/PING now"));
        Assert.True(_handler.IsCommand("Ping"));
    }

    [Theory]
    [InlineData("/model", "/MODEL")]
    [InlineData("/session-mode", "/Session-Mode")]
    [InlineData("/set-workspace", "/SET-WORKSPACE")]
    public void A_built_in_command_without_a_value_answers_the_same_in_any_case(string lower, string mixed)
    {
        Assert.Equal(_handler.ExecuteCommand(lower), _handler.ExecuteCommand(mixed));
    }

    [Fact]
    public void Added_command_without_values_has_no_completion_values()
    {
        _handler.AddCommand("ping", c => c, "/ping - Answer pong");

        Assert.Null(_handler.CommandSpecs().Single(s => s.Name == "ping").Values);
    }

    [Fact]
    public void Added_command_values_show_in_completion()
    {
        _handler.AddCommand("ping", c => c, "/ping [loud] - Answer pong", _ => [new("loud", "answer in capitals")]);

        var values = _handler.CommandSpecs().Single(s => s.Name == "ping").Values;
        Assert.NotNull(values);
        Assert.Equal(["loud"], values("").Select(v => v.Value));
    }

    [Fact]
    public void Added_argument_is_accepted_and_listed_in_help()
    {
        _handler.AddArgument("--flag", _ => "", "--flag - A module flag", false);

        var output = _handler.ExecuteArguments(["--flag", "--workspace", Path.GetTempPath()], out var start);
        var help = _handler.ExecuteArguments(["--help"], out _);

        Assert.True(start);
        Assert.StartsWith("Workspace set to", output);
        Assert.Equal(0, Environment.ExitCode);
        Assert.Contains("--flag - A module flag", help);
    }

    [Fact]
    public void Setup_with_a_target_is_handed_to_the_loop_once()
    {
        _handler.RunSetup = (_, _) => Task.CompletedTask;

        var result = _handler.ExecuteCommand("/setup gemini");

        Assert.StartsWith("Starting the setup", result);
        Assert.Equal("gemini", _handler.TakeSetupRequest());
        Assert.Null(_handler.TakeSetupRequest());
    }

    [Fact]
    public void Mcp_lists_the_status_and_hands_actions_to_the_loop_once()
    {
        _handler.RunMcp = (_, _) => Task.CompletedTask;
        _handler.McpStatus = () => "status text";
        _handler.McpTools = name => $"tools of {name}";

        Assert.Equal("status text", _handler.ExecuteCommand("/mcp"));
        Assert.Equal("tools of unity", _handler.ExecuteCommand("/mcp tools unity"));
        Assert.Null(_handler.TakeMcpRequest());

        _handler.ExecuteCommand("/mcp add");
        Assert.Equal("add", _handler.TakeMcpRequest());
        Assert.Null(_handler.TakeMcpRequest());

        _handler.ExecuteCommand("/mcp retry");
        Assert.Equal("retry", _handler.TakeMcpRequest());
        _handler.ExecuteCommand("/mcp retry unity");
        Assert.Equal("retry unity", _handler.TakeMcpRequest());
        _handler.ExecuteCommand("/mcp remove unity");
        Assert.Equal("remove unity", _handler.TakeMcpRequest());

        _handler.ExecuteCommand("/mcp disable unity");
        Assert.Equal("disable unity", _handler.TakeMcpRequest());
        _handler.ExecuteCommand("/mcp ENABLE unity");
        Assert.Equal("enable unity", _handler.TakeMcpRequest());

        Assert.StartsWith("Usage", _handler.ExecuteCommand("/mcp remove"));
        Assert.Equal("Usage: /mcp disable <name>", _handler.ExecuteCommand("/mcp disable"));
        Assert.Equal("Usage: /mcp enable <name>", _handler.ExecuteCommand("/mcp enable"));
        Assert.StartsWith("Unknown /mcp action", _handler.ExecuteCommand("/mcp fly"));
        Assert.Null(_handler.TakeMcpRequest());
    }

    [Fact]
    public void Mcp_without_a_manager_says_it_is_not_available()
    {
        Assert.Equal("MCP servers are not available here.", _handler.ExecuteCommand("/mcp add"));
        Assert.Null(_handler.TakeMcpRequest());
    }

    [Fact]
    public void Setup_without_a_target_opens_the_menu()
    {
        _handler.RunSetup = (_, _) => Task.CompletedTask;

        _handler.ExecuteCommand("/setup");

        Assert.Equal("", _handler.TakeSetupRequest());
    }

    [Fact]
    public void Setup_with_an_unknown_target_lists_the_valid_ones()
    {
        _handler.RunSetup = (_, _) => Task.CompletedTask;

        var result = _handler.ExecuteCommand("/setup mistral");

        Assert.Contains("Unknown setup target: mistral", result);
        Assert.Contains("local, gemini, claude, openai, preferences, search", result);
        Assert.Null(_handler.TakeSetupRequest());
    }

    [Fact]
    public void Setup_without_a_runner_says_so()
    {
        Assert.Contains("--setup", _handler.ExecuteCommand("/setup"));
        Assert.Null(_handler.TakeSetupRequest());
    }

    [Fact]
    public void Setup_completion_offers_the_targets()
    {
        var spec = _handler.CommandSpecs().Single(s => s.Name == "setup");

        Assert.Equal(["local", "gemini", "claude", "openai", "preferences", "search"], spec.Values!("").Select(v => v.Value));
    }

    [Fact]
    public void Sub_agents_update_and_revoke_offer_their_values()
    {
        _session.Approvals.Add("run_shell: git push");
        _session.Approvals.Add("delete_file_or_folder");
        var specs = _handler.CommandSpecs();

        Assert.Equal(["on", "off"], specs.Single(s => s.Name == Commands.SubAgents).Values!("").Select(v => v.Value));
        Assert.Equal(["nightly"], specs.Single(s => s.Name == Commands.Update).Values!("").Select(v => v.Value));
        var revoke = specs.Single(s => s.Name == Commands.Revoke).Values!("");
        Assert.Equal(["1", "2", "all"], revoke.Select(v => v.Value));
        Assert.Equal("delete_file_or_folder", revoke[0].Hint);
        Assert.Equal("run_shell: git push", revoke[1].Hint);
    }

    [Fact]
    public void Help_lists_every_setup_target_with_what_it_does()
    {
        var help = _handler.ExecuteCommand("/help");

        Assert.Contains("/setup [target]", help);
        foreach (var (id, description) in FirstRunSetup.Targets)
        {
            Assert.Contains($"{id}", help);
            Assert.Contains(description, help);
        }
    }

    [Theory]
    [InlineData("preferences")]
    [InlineData("search")]
    public void Setup_accepts_the_preferences_and_search_targets(string target)
    {
        _handler.RunSetup = (_, _) => Task.CompletedTask;

        _handler.ExecuteCommand($"/setup {target}");

        Assert.Equal(target, _handler.TakeSetupRequest());
    }

    [Theory]
    [InlineData("--setup")]
    [InlineData("--setup", "claude")]
    public void Setup_argument_is_accepted_with_or_without_a_target(params string[] args)
    {
        _handler.ExecuteArguments(args, out var start);

        Assert.True(start);
        Assert.Equal(0, Environment.ExitCode);
    }

    [Fact]
    public void Compact_without_a_focus_calls_the_handler_with_null()
    {
        string? focus = "unset";
        _handler.CompactContext = f => focus = f;

        _handler.ExecuteCommand("/compact");

        Assert.Null(focus);
    }

    [Fact]
    public void Compact_passes_the_text_after_the_command_as_the_focus()
    {
        string? focus = null;
        _handler.CompactContext = f => focus = f;

        _handler.ExecuteCommand("/compact  keep the database schema ");

        Assert.Equal("keep the database schema", focus);
    }

    [Fact]
    public void Context_shows_what_the_loop_reports()
    {
        _handler.ShowContext = () => new Report("Context: used 5", [new ReportNote("Context: used 5")]);

        Assert.Equal("Context: used 5", _handler.ExecuteCommand("/context"));
        Assert.NotNull(_handler.TakeReport());
        Assert.Null(_handler.TakeReport());
    }

    [Fact]
    public void Context_without_blocks_keeps_no_report()
    {
        _handler.ShowContext = () => new Report("No model is set.", []);

        Assert.Equal("No model is set.", _handler.ExecuteCommand("/context"));
        Assert.Null(_handler.TakeReport());
    }

    [Fact]
    public void Help_keeps_a_command_table_with_the_same_text()
    {
        string text = _handler.ExecuteCommand("/help");

        var report = _handler.TakeReport();
        Assert.NotNull(report);
        Assert.Equal(text, report.Text);
        var table = Assert.IsType<ReportTable>(Assert.Single(report.Blocks));
        Assert.True(table.CodeFirstColumn);
        Assert.Contains(table.Rows, r => r[0] == "/help" && r[1] == "Show this help message");
        var modes = table.Rows.Single(r => r[0].StartsWith("/session-mode", StringComparison.Ordinal));
        Assert.Contains("\nPlan - reads only", modes[1]);
    }

    [Fact]
    public void Unknown_command_keeps_no_report()
    {
        string text = _handler.ExecuteCommand("/nope");

        Assert.StartsWith("Unknown command: nope", text);
        Assert.Null(_handler.TakeReport());
    }

    [Fact]
    public void A_plain_command_clears_an_old_report()
    {
        _handler.ExecuteCommand("/help");
        _handler.ExecuteCommand("/approvals");

        Assert.Null(_handler.TakeReport());
    }

    [Fact]
    public void Cost_without_usage_keeps_notes()
    {
        _handler.ExecuteCommand("/cost");

        var report = _handler.TakeReport();
        Assert.NotNull(report);
        Assert.All(report.Blocks, b => Assert.IsType<ReportNote>(b));
    }

    [Fact]
    public void HelpRow_splits_usage_and_text()
    {
        Assert.Equal(["/x [a]", "Does x\nsub - one"], CommandHandler.HelpRow("/x [a] - Does x\n    sub    - one"));
        Assert.Equal(["/y", ""], CommandHandler.HelpRow("/y"));
    }

    [Fact]
    public void Context_without_a_model_says_so()
    {
        Assert.Equal("No model is set.", _handler.ExecuteCommand("/context"));
    }

    [Fact]
    public void Compact_and_context_are_listed_for_completion_without_values()
    {
        var specs = _handler.CommandSpecs();

        Assert.Null(specs.Single(c => c.Name == Commands.Compact).Values);
        Assert.Null(specs.Single(c => c.Name == Commands.Context).Values);
    }

    [Fact]
    public void Only_the_workspace_path_counts_as_valid_when_typed()
    {
        var specs = _handler.CommandSpecs();

        Assert.True(specs.Single(c => c.Name == Commands.SetWorkspace).TypedValueIsValid);
        Assert.False(specs.Single(c => c.Name == Commands.ModelSelect).TypedValueIsValid);
        Assert.False(specs.Single(c => c.Name == Commands.SessionSelect).TypedValueIsValid);
    }

    [Fact]
    public void Init_skill_completes_the_solv_folder_and_free_text_stays_valid()
    {
        _session.Skills.Reload(_session);
        var specs = _handler.CommandSpecs();
        var completer = new UI.LineEditor.CommandCompleter(() => specs);

        var init = specs.Single(c => c.Name == "init");
        Assert.True(init.TypedValueIsValid);
        Assert.Equal(".solv", Assert.Single(completer.Complete("/init ")!.Items).Value);
        Assert.NotNull(completer.Complete("/init ."));
        Assert.Null(completer.Complete("/init focus on tests"));
        Assert.Null(specs.Single(c => c.Name == "handoff").Values);
    }

    [Fact]
    public void Restricted_mode_is_refused_while_sub_agents_run()
    {
        _session.SetSessionMode(SessionMode.Auto);
        _handler.RunningAgents = () => 1;

        var result = _handler.ExecuteCommand("/session-mode restricted");

        Assert.Equal(SessionMode.Auto, _session.GetCurrentSessionRiskSet!.SessionMode);
        Assert.Contains("sub-agents are running", result);
        _handler.RunningAgents = () => 0;
        _handler.ExecuteCommand("/session-mode restricted");
        Assert.True(_session.IsRestricted);
    }

    [Theory]
    [InlineData("/session-mode Plan", SessionMode.Plan)]
    [InlineData("/session-mode auto", SessionMode.Auto)]
    [InlineData("/session-mode FULL", SessionMode.Full)]
    [InlineData("/session-mode edit", SessionMode.Edit)]
    [InlineData("/session-mode restricted", SessionMode.Restricted)]
    public void Session_mode_command_sets_the_mode(string command, SessionMode expected)
    {
        var result = _handler.ExecuteCommand(command);

        Assert.Equal(expected, _session.GetCurrentSessionRiskSet!.SessionMode);
        Assert.Contains(expected.ToString(), result);
    }

    [Fact]
    public void Session_mode_without_value_shows_current_and_valid_modes()
    {
        var result = _handler.ExecuteCommand("/session-mode");

        Assert.Contains("Current session mode is Auto", result);
        foreach (var mode in Enum.GetNames<SessionMode>())
        {
            Assert.Contains(mode, result);
        }
    }

    [Fact]
    public void Invalid_session_mode_keeps_the_current_mode()
    {
        var result = _handler.ExecuteCommand("/session-mode yolo");

        Assert.StartsWith("Invalid session mode", result);
        Assert.Equal(SessionMode.Auto, _session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Fact]
    public void Help_lists_every_session_mode()
    {
        var help = _handler.ExecuteCommand("/help");

        Assert.Contains($"<{string.Join("|", Enum.GetNames<SessionMode>())}>", help);
    }

    [Theory]
    [InlineData("/help")]
    [InlineData("/session-mode")]
    public void Every_session_mode_is_explained_on_its_own_line(string command)
    {
        var lines = _handler.ExecuteCommand(command).Split('\n').Select(l => l.Trim()).ToList();

        foreach (var mode in Enum.GetValues<SessionMode>())
        {
            var line = Assert.Single(lines, l => l.StartsWith($"{mode} ") && l.Contains(" - "));
            Assert.True(line.Split(" - ", 2)[1].Length > 10, $"{mode} has no real explanation: '{line}'");
        }
    }

    [Theory]
    [InlineData("/model 2", "big")]
    [InlineData("/model small", "small")]
    public void Model_command_selects_by_number_or_id(string command, string expected)
    {
        _handler.ExecuteCommand(command);

        Assert.Equal(expected, _settings.AppState!.ActiveModel);
    }

    [Theory]
    [InlineData("/model 0")]
    [InlineData("/model 3")]
    [InlineData("/model nope")]
    public void Invalid_model_keeps_the_current_one(string command)
    {
        _settings.AppState!.ActiveModel = "small";

        Assert.False(string.IsNullOrEmpty(_handler.ExecuteCommand(command)));
        Assert.Equal("small", _settings.AppState!.ActiveModel);
    }

    [Fact]
    public void Model_command_without_value_lists_models()
    {
        var result = _handler.ExecuteCommand("/model");

        Assert.Contains("1. small", result);
        Assert.Contains("2. big", result);
    }

    [Fact]
    public void Reset_and_clear_both_reset_the_context()
    {
        var called = 0;
        _handler.ResetContext = () => called++;

        _handler.ExecuteCommand("/reset");
        _handler.ExecuteCommand("/clear");

        Assert.Equal(2, called);
    }

    [Fact]
    public void Only_clear_clears_the_screen()
    {
        var cleared = 0;
        _handler.ClearScreen = () => cleared++;

        _handler.ExecuteCommand("/reset");
        Assert.Equal(0, cleared);

        _handler.ExecuteCommand("/clear");
        Assert.Equal(1, cleared);
    }

    [Theory]
    [InlineData("/unknown")]
    [InlineData("/")]
    public void Unknown_commands_do_not_throw(string command)
    {
        var result = _handler.ExecuteCommand(command);

        Assert.False(string.IsNullOrEmpty(result));
    }

    [Fact]
    public void Unknown_command_lists_the_available_commands()
    {
        var result = _handler.ExecuteCommand("/bogus");

        Assert.Contains("/model", result);
        Assert.Contains("/session-mode", result);
        Assert.Contains("/reset", result);
    }

    [Fact]
    public void Number_is_not_accepted_as_a_session_mode()
    {
        _handler.ExecuteCommand("/session-mode 4");

        Assert.Equal(SessionMode.Auto, _session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Fact]
    public void Workspace_argument_sets_the_root()
    {
        var dir = Path.GetTempPath();

        _handler.ExecuteArguments(["--workspace", dir], out var start);

        Assert.True(start);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)), _session.WorkspaceRoot);
        Assert.Equal(0, Environment.ExitCode);
    }

    [Fact]
    public void Missing_workspace_stops_with_exit_code_1()
    {
        _handler.ExecuteArguments(["--workspace", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())], out var start);

        Assert.False(start);
        Assert.Equal(1, Environment.ExitCode);
    }

    [Fact]
    public void Set_workspace_without_value_shows_the_current_root()
    {
        _session.WorkspaceRoot = Path.GetTempPath();

        var result = _handler.ExecuteCommand("/set-workspace");

        Assert.Contains($"Current workspace is {_session.WorkspaceRoot}", result);
    }

    [Fact]
    public void Set_workspace_changes_the_root_and_resets_the_context()
    {
        var dir = Directory.CreateTempSubdirectory("harness ws ").FullName;
        try
        {
            var called = 0;
            _handler.ResetContext = () => called++;

            var result = _handler.ExecuteCommand($"/set-workspace {dir}");

            Assert.Equal(Path.TrimEndingDirectorySeparator(dir), _session.WorkspaceRoot);
            Assert.Equal(1, called);
            Assert.Contains("Context", result, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    [Fact]
    public void Set_workspace_to_a_missing_folder_keeps_root_and_context()
    {
        var before = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        _session.WorkspaceRoot = before;
        var called = 0;
        _handler.ResetContext = () => called++;

        var result = _handler.ExecuteCommand($"/set-workspace {Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())}");

        Assert.Contains("does not exist", result);
        Assert.Equal(before, _session.WorkspaceRoot);
        Assert.Equal(0, called);
        Assert.Equal(0, Environment.ExitCode);
    }

    [Fact]
    public void Help_lists_set_workspace()
    {
        Assert.Contains("/set-workspace", _handler.ExecuteCommand("/help"));
    }

    [Fact]
    public void Model_argument_selects_the_model()
    {
        _handler.ExecuteArguments(["--model", "2"], out var start);

        Assert.True(start);
        Assert.Equal("big", _settings.AppState!.ActiveModel);
    }

    [Fact]
    public void Bad_model_argument_stops_with_exit_code_1()
    {
        _handler.ExecuteArguments(["--model", "9"], out var start);

        Assert.False(start);
        Assert.Equal(1, Environment.ExitCode);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--model")]
    [InlineData("--workspace")]
    public void Unknown_or_incomplete_arguments_stop_with_usage(string arg)
    {
        var output = _handler.ExecuteArguments([arg], out var start);

        Assert.False(start);
        Assert.Equal(1, Environment.ExitCode);
        Assert.Contains("Usage:", output);
    }

    [Fact]
    public void Help_lists_the_version_argument()
    {
        var output = _handler.ExecuteArguments(["--help"], out _);

        Assert.Contains("--version - Show the version, then exit", output);
    }

    [Fact]
    public void Restart_quits_and_asks_for_a_restart()
    {
        string output = _handler.ExecuteCommand("/restart");

        Assert.Equal("Restarting solv…", output);
        Assert.True(_handler.RestartRequested);
        Assert.True(_session.QuitRequested);
    }

    [Fact]
    public void Restart_warns_that_a_private_conversation_starts_empty()
    {
        _settings.UserSettings.Private = true;

        string output = _handler.ExecuteCommand("/restart");

        Assert.Equal("Restarting solv… This conversation is not saved (private is on), so solv starts with an empty one.", output);
    }

    [Fact]
    public void Restart_warns_that_an_unsaved_conversation_starts_empty()
    {
        _settings.UserSettings.SaveSessions = false;

        string output = _handler.ExecuteCommand("/restart");

        Assert.Equal("Restarting solv… This conversation is not saved (save_sessions is off), so solv starts with an empty one.", output);
        Assert.True(_handler.RestartRequested);
    }

    [Fact]
    public void Restart_waits_for_running_sub_agents()
    {
        _handler.RunningAgents = () => 2;

        string output = _handler.ExecuteCommand("/restart");

        Assert.Contains("Wait until the sub-agents finish", output);
        Assert.False(_handler.RestartRequested);
        Assert.False(_session.QuitRequested);
    }

    [Theory]
    [InlineData("Wait until solv finishes.", "Wait until solv finishes.")]
    [InlineData(null, "Restarting solv…")]
    public void Restart_uses_the_override_of_a_hidden_web_session(string? answer, string expected)
    {
        int calls = 0;
        _handler.RestartOverride = () => { calls++; return answer; };

        string output = _handler.ExecuteCommand("/restart");

        Assert.Equal(expected, output);
        Assert.Equal(1, calls);
        Assert.False(_handler.RestartRequested);
    }

    [Fact]
    public void Help_lists_restart_and_update_points_to_it()
    {
        string output = _handler.ExecuteCommand("/help");

        Assert.Contains("/restart - Restart solv and continue this conversation", output);
        Assert.Contains("Then /restart to use it", output);
    }

    [Fact]
    public void Update_command_asks_the_loop_to_run_the_update_once()
    {
        _handler.RunUpdate = (_, _) => Task.CompletedTask;

        string output = _handler.ExecuteCommand("/update");

        Assert.Contains("Starting the update", output);
        Assert.False(_handler.TakeUpdateRequest());
        Assert.Null(_handler.TakeUpdateRequest());
    }

    [Theory]
    [InlineData("/update nightly")]
    [InlineData("/update  Nightly ")]
    public void Update_nightly_asks_the_loop_for_the_nightly_channel(string command)
    {
        _handler.RunUpdate = (_, _) => Task.CompletedTask;

        string output = _handler.ExecuteCommand(command);

        Assert.Contains("latest nightly build", output);
        Assert.True(_handler.TakeUpdateRequest());
        Assert.Null(_handler.TakeUpdateRequest());
    }

    [Fact]
    public void Update_with_an_unknown_channel_asks_nothing()
    {
        _handler.RunUpdate = (_, _) => Task.CompletedTask;

        string output = _handler.ExecuteCommand("/update beta");

        Assert.Contains("Unknown update channel: beta", output);
        Assert.Null(_handler.TakeUpdateRequest());
    }

    [Fact]
    public void Help_shows_the_nightly_option_for_update()
    {
        string output = _handler.ExecuteCommand("/help");

        Assert.Contains("/update [nightly]", output);
    }

    [Fact]
    public void Btw_command_stores_the_question_once_and_is_in_help()
    {
        string output = _handler.ExecuteCommand("/btw what is a slot?");

        Assert.Contains("Asking on the side", output);
        Assert.Equal("what is a slot?", _handler.TakeBtwRequest());
        Assert.Null(_handler.TakeBtwRequest());
        Assert.Contains("/btw <question>", _handler.ExecuteCommand("/help"));
    }

    [Fact]
    public void Btw_without_a_question_shows_the_usage_and_stores_nothing()
    {
        Assert.Contains("Usage: /btw", _handler.ExecuteCommand("/btw   "));
        Assert.Null(_handler.TakeBtwRequest());
    }

    [Theory]
    [InlineData("/btw why?", "why?")]
    [InlineData("  /btw   why?  ", "why?")]
    [InlineData("/btw\nwhy?", "why?")]
    [InlineData("/btw", "")]
    [InlineData("/btwx why?", null)]
    [InlineData("/cost", null)]
    [InlineData("btw why?", null)]
    public void Btw_question_is_read_only_from_the_btw_command(string message, string? expected)
    {
        Assert.Equal(expected, CommandHandler.BtwQuestion(message));
    }

    [Fact]
    public void Changelog_command_shows_the_current_version_and_is_in_help()
    {
        _handler.ChangelogText = () => "# Changelog\n\n## [Unreleased]\n\n## [1.2.0] - 2026-01-01\n\n### Added\n- New thing.\n";
        _handler.Version = "1.2.0";

        Assert.Equal("## [1.2.0] - 2026-01-01\n### Added\n- New thing.", _handler.ExecuteCommand("/changelog"));
        Assert.Contains("/changelog", _handler.ExecuteCommand("/help"));
    }

    [Fact]
    public void Update_command_without_a_runner_points_to_the_argument()
    {
        string output = _handler.ExecuteCommand("/update");

        Assert.Contains("solv --update", output);
        Assert.Null(_handler.TakeUpdateRequest());
    }

    [Fact]
    public void Help_lists_the_update_argument()
    {
        var output = _handler.ExecuteArguments(["--help"], out _);

        Assert.Contains("--update [nightly] - Download the latest release", output);
    }

    [Fact]
    public void Help_argument_prints_usage_and_does_not_start()
    {
        var output = _handler.ExecuteArguments(["--help"], out var start);

        Assert.False(start);
        Assert.Equal(0, Environment.ExitCode);
        Assert.Contains("--workspace", output);
    }

    [Fact]
    public void Help_shows_general_arguments_and_lists_the_categories()
    {
        var output = _handler.ExecuteArguments(["--help"], out _);

        Assert.Contains("--workspace", output);
        Assert.DoesNotContain("--max-steps", output);
        Assert.Contains("  headless - Run one task without a person", output);
        Assert.Contains("--help <category>", output);
    }

    [Fact]
    public void Help_with_a_category_shows_only_its_arguments()
    {
        var output = _handler.ExecuteArguments(["--help", "headless"], out var start);

        Assert.False(start);
        Assert.Equal(0, Environment.ExitCode);
        Assert.StartsWith("headless: Run one task without a person", output);
        foreach (string argument in new[] { Arguments.Prompt, Arguments.Approval, Arguments.Quiet, Arguments.NoLog, Arguments.MaxSteps, Arguments.Timeout, Arguments.WallTimeout, Arguments.HeadlessSubAgents, Arguments.Json })
        {
            Assert.Contains($"\n{argument} ", output);
        }
        Assert.DoesNotContain("--workspace <dir>", output);
    }

    [Fact]
    public void Help_all_shows_every_argument()
    {
        var output = _handler.ExecuteArguments(["--help", "all"], out _);

        Assert.Contains("--workspace <dir>", output);
        Assert.Contains("--max-steps <n>", output);
        Assert.DoesNotContain("More arguments by category", output);
    }

    [Fact]
    public void Added_argument_with_a_category_moves_out_of_the_general_help()
    {
        _handler.AddArgumentCategory("extra", "Extra things");
        _handler.AddArgument("--extra", _ => string.Empty, "--extra - An extra argument", false, "extra");

        Assert.DoesNotContain("--extra - An extra argument", _handler.ExecuteArguments(["--help"], out _));
        Assert.Contains("  extra - Extra things", _handler.ExecuteArguments(["--help"], out _));
        Assert.Contains("--extra - An extra argument", _handler.ExecuteArguments(["--help", "extra"], out _));
    }

    [Fact]
    public void Headless_arguments_are_accepted_and_start_the_harness()
    {
        var output = _handler.ExecuteArguments(["--prompt", "fix it", "--approval", "auto", "--quiet", "--max-steps", "3", "--timeout", "5", "--json", "r.json", "--sub-agents", "--no-log", "--wall-timeout", "9"], out var start);

        Assert.True(start);
        Assert.Equal(0, Environment.ExitCode);
        Assert.Equal("", output);
    }

    [Fact]
    public void Thinking_without_a_model_asks_for_one()
    {
        var result = _handler.ExecuteCommand("/thinking low");

        Assert.Contains("No model selected", result);
        Assert.Empty(_settings.AppState.ModelThinking);
    }

    [Fact]
    public void Thinking_without_value_shows_model_defaults()
    {
        _settings.AppState.ActiveModel = "small";

        var result = _handler.ExecuteCommand("/thinking");

        Assert.Equal("Thinking for small: model default, level: model default", result);
    }

    [Fact]
    public void Thinking_on_off_and_level_are_stored_for_the_active_model()
    {
        _settings.AppState.ActiveModel = "small";

        _handler.ExecuteCommand("/thinking off");
        var result = _handler.ExecuteCommand("/thinking low");

        var thinking = _settings.AppState.ModelThinking["small"];
        Assert.False(thinking.Enabled);
        Assert.Equal("low", thinking.Level);
        Assert.Equal("Thinking for small: off, level: low", result);
        _handler.ExecuteCommand("/thinking ON");
        Assert.True(_settings.AppState.ModelThinking["small"].Enabled);
    }

    [Fact]
    public void Thinking_is_kept_per_model()
    {
        _settings.AppState.ActiveModel = "small";
        _handler.ExecuteCommand("/thinking xhigh");
        _settings.AppState.ActiveModel = "big";

        var result = _handler.ExecuteCommand("/thinking");

        Assert.Contains("level: model default", result);
        Assert.Equal("xhigh", _settings.AppState.ModelThinking["small"].Level);
        Assert.False(_settings.AppState.ModelThinking.ContainsKey("big"));
    }

    [Fact]
    public void Thinking_reset_removes_the_model_entry()
    {
        _settings.AppState.ActiveModel = "small";
        _handler.ExecuteCommand("/thinking low");

        var result = _handler.ExecuteCommand("/thinking reset");

        Assert.Empty(_settings.AppState.ModelThinking);
        Assert.Contains("model default", result);
    }

    [Fact]
    public void Thinking_change_saves_the_settings()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _settings.AppState.ActiveModel = "small";

        _handler.ExecuteCommand("/thinking");
        _handler.ExecuteCommand("/thinking low");
        _handler.ExecuteCommand("/thinking reset");

        Assert.Equal(2, saves);
    }

    [Fact]
    public void Thinking_save_failure_is_reported_not_thrown()
    {
        _handler.SaveSettings = () => throw new IOException("disk full");
        _settings.AppState.ActiveModel = "small";

        var result = _handler.ExecuteCommand("/thinking low");

        Assert.Contains("Could not save settings.json: disk full", result);
        Assert.Equal("low", _settings.AppState.ModelThinking["small"].Level);
    }

    [Fact]
    public void Auto_compact_without_a_model_asks_for_one()
    {
        _settings.AppState.ActiveModel = null;

        var result = _handler.ExecuteCommand("/auto-compact off");

        Assert.Contains("No model selected", result);
        Assert.Empty(_settings.AppState.ModelAutoCompact);
    }

    [Fact]
    public void Auto_compact_status_shows_the_global_setting_by_default()
    {
        _settings.AppState.ActiveModel = "small";

        var result = _handler.ExecuteCommand("/auto-compact");

        Assert.Contains("Auto-compaction for small: on (from the auto_compact setting)", result);
    }

    [Fact]
    public void Auto_compact_off_is_saved_for_the_current_model_only()
    {
        _settings.AppState.ActiveModel = "small";

        var result = _handler.ExecuteCommand("/auto-compact off");

        Assert.False(_settings.AppState.ModelAutoCompact["small"]);
        Assert.False(_settings.AppState.ModelAutoCompact.ContainsKey("big"));
        Assert.True(_settings.UserSettings.AutoCompact);
        Assert.Contains("off (set for this model)", result);
    }

    [Fact]
    public void Auto_compact_on_overrides_a_global_off()
    {
        _settings.UserSettings.AutoCompact = false;
        _settings.AppState.ActiveModel = "small";

        var result = _handler.ExecuteCommand("/auto-compact ON");

        Assert.True(_settings.AppState.ModelAutoCompact["small"]);
        Assert.Contains("on (set for this model)", result);
    }

    [Fact]
    public void Auto_compact_reset_removes_the_model_entry()
    {
        _settings.AppState.ActiveModel = "small";
        _handler.ExecuteCommand("/auto-compact off");

        var result = _handler.ExecuteCommand("/auto-compact reset");

        Assert.Empty(_settings.AppState.ModelAutoCompact);
        Assert.Contains("on (from the auto_compact setting)", result);
    }

    [Fact]
    public void Auto_compact_unknown_value_changes_and_saves_nothing()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _settings.AppState.ActiveModel = "small";

        var result = _handler.ExecuteCommand("/auto-compact maybe");

        Assert.Contains("Unknown value 'maybe'", result);
        Assert.Empty(_settings.AppState.ModelAutoCompact);
        Assert.Equal(0, saves);
    }

    [Fact]
    public void Auto_compact_change_saves_the_settings()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _settings.AppState.ActiveModel = "small";

        _handler.ExecuteCommand("/auto-compact");
        _handler.ExecuteCommand("/auto-compact off");
        _handler.ExecuteCommand("/auto-compact reset");

        Assert.Equal(2, saves);
    }

    [Fact]
    public void Auto_compact_save_failure_is_reported_not_thrown()
    {
        _handler.SaveSettings = () => throw new IOException("disk full");
        _settings.AppState.ActiveModel = "small";

        var result = _handler.ExecuteCommand("/auto-compact off");

        Assert.Contains("Could not save settings.json: disk full", result);
        Assert.False(_settings.AppState.ModelAutoCompact["small"]);
    }

    [Fact]
    public void Model_list_shows_where_each_model_comes_from()
    {
        var result = _handler.ExecuteCommand("/model");

        Assert.Contains("1. small  [http://localhost:1/]", result);
        Assert.Contains("2. big  [http://localhost:2/]", result);
    }

    [Fact]
    public void Model_pick_becomes_the_saved_default()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;

        _handler.ExecuteCommand("/model 2");
        _handler.ExecuteCommand("/model small");

        Assert.Equal("small", _settings.AppState.ActiveModel);
        Assert.Equal(2, saves);
    }

    [Theory]
    [InlineData("/model nope")]
    [InlineData("/model 9")]
    [InlineData("/model")]
    public void Unknown_model_or_listing_saves_nothing(string command)
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _settings.AppState.ActiveModel = "small";

        _handler.ExecuteCommand(command);

        Assert.Equal("small", _settings.AppState.ActiveModel);
        Assert.Equal(0, saves);
    }

    [Fact]
    public void Model_pick_waits_while_sub_agents_run()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _settings.AppState.ActiveModel = "small";
        _handler.RunningAgents = () => 2;

        var result = _handler.ExecuteCommand("/model big");

        Assert.Equal("small", _settings.AppState.ActiveModel);
        Assert.Equal("big", _handler.PendingModel);
        Assert.Equal(0, saves);
        Assert.Contains("2 sub-agent(s) still run on small. The model changes to big when they finish.", result);
    }

    [Fact]
    public void Pending_model_is_applied_and_saved_later()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _settings.AppState.ActiveModel = "small";
        _handler.RunningAgents = () => 1;
        _handler.ExecuteCommand("/model big");

        var applied = _handler.ApplyPendingModel();

        Assert.Equal("big", _settings.AppState.ActiveModel);
        Assert.Null(_handler.PendingModel);
        Assert.Equal(1, saves);
        Assert.StartsWith("The sub-agents finished. Default model set to big", applied);
        Assert.Null(_handler.ApplyPendingModel());
    }

    [Fact]
    public void Picking_the_current_model_cancels_a_pending_change()
    {
        _settings.AppState.ActiveModel = "small";
        _handler.RunningAgents = () => 1;
        _handler.ExecuteCommand("/model big");

        var result = _handler.ExecuteCommand("/model small");

        Assert.Null(_handler.PendingModel);
        Assert.Equal("The model stays small.", result);
    }

    [Fact]
    public void Model_pick_without_running_sub_agents_clears_a_pending_change()
    {
        _settings.AppState.ActiveModel = "small";
        var running = 1;
        _handler.RunningAgents = () => running;
        _handler.ExecuteCommand("/model big");
        running = 0;

        _handler.ExecuteCommand("/model small");

        Assert.Null(_handler.PendingModel);
        Assert.Equal("small", _settings.AppState.ActiveModel);
    }

    [Fact]
    public void Model_picked_by_setup_waits_while_sub_agents_run()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _handler.RunningAgents = () => 1;
        _settings.AppState.ActiveModel = "big";

        var result = _handler.HoldModelForAgents("small");

        Assert.Equal("small", _settings.AppState.ActiveModel);
        Assert.Equal("big", _handler.PendingModel);
        Assert.Equal(1, saves);
        Assert.StartsWith("1 sub-agent(s) still run on small. The model changes to big when they finish.", result);
    }

    [Theory]
    [InlineData(0, "small")]
    [InlineData(1, "big")]
    public void Setup_without_sub_agents_or_without_a_new_model_switches_as_before(int running, string previous)
    {
        _handler.RunningAgents = () => running;
        _settings.AppState.ActiveModel = "big";

        Assert.Null(_handler.HoldModelForAgents(previous));
        Assert.Equal("big", _settings.AppState.ActiveModel);
        Assert.Null(_handler.PendingModel);
    }

    [Fact]
    public void Model_pick_save_failure_is_reported_not_thrown()
    {
        _handler.SaveSettings = () => throw new UnauthorizedAccessException("read-only");

        var result = _handler.ExecuteCommand("/model big");

        Assert.Equal("big", _settings.AppState.ActiveModel);
        Assert.Contains("Could not save settings.json: read-only", result);
    }

    [Fact]
    public void Saved_model_that_is_not_available_is_shown_as_not_selected()
    {
        _settings.AppState.ActiveModel = "gone";

        var result = _handler.ExecuteCommand("/model");

        Assert.Contains("No models selected (the saved model gone is not available now)", result);
        Assert.Equal("gone", _settings.AppState.ActiveModel);
    }

    [Fact]
    public void Cost_without_usage_says_none_and_opens_nothing()
    {
        var opened = new List<string>();
        _handler.OpenUrl = url => { opened.Add(url); return true; };

        var result = _handler.ExecuteCommand("/cost");

        Assert.Contains("none yet", result);
        Assert.Contains("No cloud models used", result);
        Assert.Empty(opened);
    }

    [Fact]
    public void Cost_lists_session_tokens_per_model()
    {
        _session.Usage.Add("small", new Usage { PromptTokens = 1500, CompletionTokens = 20, PromptTokensDetails = new PromptTokensDetails { CachedTokens = 1000 } });
        _session.Usage.Add("small", new Usage { PromptTokens = 500, CompletionTokens = 5 });

        var result = _handler.ExecuteCommand("/cost");

        Assert.Contains($"small: 2 requests, input {2000:N0} (cached {1000:N0}), output 25", result);
    }

    private sealed class ModelsHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static async Task<(HarnessSettings Settings, SessionData Session, CommandHandler Handler)> CloudHandler()
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/" }] },
            AppState = new AppState { ActiveModel = "claude-opus-5-5" }
        };
        var catalog = new SolventiusHarness.Backend.ModelCatalog(settings, uri => new HttpClient(new ModelsHandler("""{"data":[{"id":"claude-opus-5-5","max_input_tokens":1000000}]}""")) { BaseAddress = uri });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        var session = new SessionData();
        return (settings, session, new CommandHandler(settings, session, catalog));
    }

    [Fact]
    public async Task Cost_on_a_cloud_model_opens_the_provider_page()
    {
        var (_, session, handler) = await CloudHandler();
        var opened = new List<string>();
        handler.OpenUrl = url => { opened.Add(url); return true; };
        session.Usage.Add("claude-opus-5-5", new Usage { PromptTokens = 10, CompletionTokens = 2 });

        var result = handler.ExecuteCommand("/cost");

        Assert.Equal(["https://platform.claude.com/cost"], opened);
        Assert.Contains("Opened https://platform.claude.com/cost", result);
        Assert.Contains("claude-opus-5-5: 1 request, input 10", result);
    }

    [Fact]
    public async Task Cost_without_a_browser_prints_the_address()
    {
        var (_, _, handler) = await CloudHandler();
        handler.OpenUrl = _ => false;

        var result = handler.ExecuteCommand("/cost");

        Assert.Contains("  https://platform.claude.com/cost", result);
        Assert.Contains("Open the address above in a browser.", result);
    }

    [Fact]
    public async Task Model_list_is_grouped_under_a_label_per_backend()
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                Backends = [new Backends { Id = "home", Endpoint = "http://home/" }, new Backends { Endpoint = "https://api.anthropic.com/" }],
                UserModels = [new ModelConfig { Id = "extra", Endpoint = "http://extra/" }]
            }
        };
        var bodies = new Dictionary<string, string>
        {
            ["home"] = """{"object":"list","data":[{"id":"qwen","owned_by":"llama-swap"},{"id":"lfm","owned_by":"llama-swap"}]}""",
            ["api.anthropic.com"] = """{"data":[{"id":"claude-opus-5-5"}]}"""
        };
        var catalog = new SolventiusHarness.Backend.ModelCatalog(settings, uri => new HttpClient(new ModelsHandler(bodies[uri.Host])) { BaseAddress = uri });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);

        var result = new CommandHandler(settings, new SessionData(), catalog).ExecuteCommand("/model");

        Assert.Contains("Models Available:\nhome (LlamaSwap)\n  1. qwen\n  2. lfm\nAnthropic\n  3. claude-opus-5-5\nFrom settings (user_models)\n  4. extra  [http://extra/]\n", result);
    }

    private static async Task<(HarnessSettings Settings, CommandHandler Handler)> ClaudeWithLevels()
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings { Backends = [new Backends { Id = "claude", Endpoint = "https://api.anthropic.com/" }] },
            AppState = new AppState { ActiveModel = "claude-opus-5-5" }
        };
        var body = """{"data":[{"id":"claude-opus-5-5","capabilities":{"effort":{"supported":true,"low":{"supported":true},"medium":{"supported":true},"high":{"supported":true},"xhigh":{"supported":true},"max":{"supported":true}}}}]}""";
        var catalog = new SolventiusHarness.Backend.ModelCatalog(settings, uri => new HttpClient(new ModelsHandler(body)) { BaseAddress = uri });
        await catalog.LoadAsync(TestContext.Current.CancellationToken);
        return (settings, new CommandHandler(settings, new SessionData(), catalog));
    }

    [Fact]
    public async Task Known_levels_are_listed_and_matched_ignoring_case()
    {
        var (settings, handler) = await ClaudeWithLevels();

        var status = handler.ExecuteCommand("/thinking");
        handler.ExecuteCommand("/thinking XHIGH");

        Assert.Contains("Levels for this model: low, medium, high, xhigh, max", status);
        Assert.Equal("xhigh", settings.AppState.ModelThinking["claude-opus-5-5"].Level);
    }

    [Fact]
    public async Task Unknown_level_for_a_model_with_known_levels_is_refused()
    {
        var (settings, handler) = await ClaudeWithLevels();

        var result = handler.ExecuteCommand("/thinking turbo");

        Assert.Equal("Unknown thinking level 'turbo' for claude-opus-5-5. Levels: low, medium, high, xhigh, max.", result);
        Assert.False(settings.AppState.ModelThinking.ContainsKey("claude-opus-5-5"));
    }

    [Fact]
    public void Any_level_is_accepted_when_the_levels_are_unknown()
    {
        _settings.AppState.ActiveModel = "small";

        _handler.ExecuteCommand("/thinking whatever");

        Assert.Equal("whatever", _settings.AppState.ModelThinking["small"].Level);
    }

    [Fact]
    public void Current_model_line_comes_after_the_list()
    {
        _settings.AppState.ActiveModel = "big";

        var result = _handler.ExecuteCommand("/model");

        Assert.EndsWith("2. big  [http://localhost:2/]\nCurrent model selected is big.", result);
    }

    [Fact]
    public void No_model_line_comes_after_the_list()
    {
        var result = _handler.ExecuteCommand("/model");

        Assert.StartsWith("Models Available:", result);
        Assert.EndsWith("\nNo models selected.", result);
    }

    [Fact]
    public void Skills_command_runs_and_shows_in_help()
    {
        Assert.StartsWith("No skills found.", _handler.ExecuteCommand("/skills"));
        Assert.Contains("/skills", _handler.ExecuteCommand("/help"));
    }

    [Theory]
    [InlineData("help")]
    [InlineData("Help")]
    public void Is_command_ignores_case(string name)
    {
        Assert.True(_handler.IsCommand(name));
    }

    [Fact]
    public void Approvals_without_any_explains_the_a_answer()
    {
        Assert.Contains("Answer \"a\"", _handler.ExecuteCommand("/approvals"));
    }

    [Fact]
    public void Approvals_lists_them_numbered_and_sorted()
    {
        _session.Approvals.Add("run_shell: git push");
        _session.Approvals.Add("delete_file_or_folder");

        var result = _handler.ExecuteCommand("/approvals");

        Assert.Contains("1. delete_file_or_folder", result);
        Assert.Contains("2. run_shell: git push", result);
    }

    [Fact]
    public void Sub_agents_without_a_value_shows_the_state()
    {
        Assert.StartsWith("Sub-agents: on.", _handler.ExecuteCommand("/sub-agents"));
    }

    [Fact]
    public void Sub_agents_off_and_on_set_the_setting_tell_the_loop_and_save()
    {
        int saves = 0;
        int changes = 0;
        _handler.SaveSettings = () => saves++;
        _handler.SubAgentsChanged = () => changes++;

        Assert.StartsWith("Sub-agents: off.", _handler.ExecuteCommand("/sub-agents off"));
        Assert.False(_settings.UserSettings.SubAgents);
        Assert.StartsWith("Sub-agents: on.", _handler.ExecuteCommand("/sub-agents ON"));
        Assert.True(_settings.UserSettings.SubAgents);
        Assert.Equal(2, saves);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Sub_agents_off_while_some_run_says_they_still_finish()
    {
        _handler.RunningAgents = () => 2;

        Assert.Contains("2 running sub-agent(s) still finish", _handler.ExecuteCommand("/sub-agents off"));
        Assert.DoesNotContain("still finish", _handler.ExecuteCommand("/sub-agents on"));
    }

    [Fact]
    public void Sub_agents_with_an_unknown_value_changes_nothing()
    {
        int changes = 0;
        _handler.SubAgentsChanged = () => changes++;

        Assert.StartsWith("Unknown value 'maybe'", _handler.ExecuteCommand("/sub-agents maybe"));
        Assert.True(_settings.UserSettings.SubAgents);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Sub_agents_off_reports_a_failed_save()
    {
        _handler.SaveSettings = () => throw new IOException("disk full");

        Assert.Contains("Could not save settings.json: disk full", _handler.ExecuteCommand("/sub-agents off"));
    }

    [Fact]
    public void Help_lists_sub_agents()
    {
        Assert.Contains("/sub-agents [on|off]", _handler.ExecuteCommand("/help"));
    }

    [Theory]
    [InlineData("/agent-log", null)]
    [InlineData("/agent-log 2", 2)]
    [InlineData("/agent-log #3", 3)]
    public void Agent_log_passes_the_number_or_none(string command, int? expected)
    {
        var asked = new List<int?>();
        _handler.AgentLog = number =>
        {
            asked.Add(number);
            return "shown";
        };

        Assert.Equal("shown", _handler.ExecuteCommand(command));
        Assert.Equal([expected], asked);
    }

    [Fact]
    public void Agent_log_with_a_bad_number_shows_the_usage()
    {
        _handler.AgentLog = _ => "shown";

        Assert.StartsWith("Usage: /agent-log", _handler.ExecuteCommand("/agent-log two"));
    }

    [Fact]
    public void Agent_log_without_the_agent_loop_says_it_is_not_available()
    {
        Assert.Equal("Sub-agents are not available.", _handler.ExecuteCommand("/agent-log"));
    }

    [Fact]
    public void Help_lists_agent_log()
    {
        Assert.Contains("/agent-log [number]", _handler.ExecuteCommand("/help"));
    }

    [Fact]
    public void Revoke_by_number_removes_one()
    {
        _session.Approvals.Add("run_shell: git push");
        _session.Approvals.Add("delete_file_or_folder");

        Assert.Contains("delete_file_or_folder", _handler.ExecuteCommand("/revoke 1"));

        Assert.Equal(["run_shell: git push"], _session.Approvals);
    }

    [Fact]
    public void Revoke_by_tool_name_removes_every_command_of_that_tool()
    {
        _session.Approvals.Add("run_shell: git push");
        _session.Approvals.Add("run_shell: npm install");
        _session.Approvals.Add("create_file");

        _handler.ExecuteCommand("/revoke run_shell");

        Assert.Equal(["create_file"], _session.Approvals);
    }

    [Fact]
    public void Revoke_all_clears_the_list()
    {
        _session.Approvals.Add("create_file");
        _session.Approvals.Add("edit_file");

        _handler.ExecuteCommand("/revoke all");

        Assert.Empty(_session.Approvals);
    }

    [Theory]
    [InlineData("/revoke", "Usage")]
    [InlineData("/revoke nothing", "not in the list")]
    [InlineData("/revoke 5", "not in the list")]
    public void Revoke_with_a_bad_target_changes_nothing(string command, string expected)
    {
        _session.Approvals.Add("create_file");

        Assert.Contains(expected, _handler.ExecuteCommand(command));
        Assert.Single(_session.Approvals);
    }

    [Fact]
    public void Help_lists_approvals_and_revoke()
    {
        var help = _handler.ExecuteCommand("/help");

        Assert.Contains("/approvals", help);
        Assert.Contains("/revoke", help);
    }

    private SessionStore WithStore(params (string Id, int HoursAgo, string Title)[] sessions)
    {
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "harness-tests", $"cmd-history-{Guid.NewGuid():N}"));
        foreach (var (id, hoursAgo, title) in sessions)
        {
            store.Save(new SessionRecord
            {
                Id = id,
                Title = title,
                Updated = DateTimeOffset.UtcNow.AddHours(-hoursAgo),
                Model = "small",
                Workspace = "/work/" + id,
                Messages = [new Message { Role = Role.User, Content = "q" }]
            });
        }
        _session.History = store;
        return store;
    }

    [Fact]
    public void Exit_and_quit_ask_the_loop_to_stop()
    {
        Assert.Equal("Bye.", _handler.ExecuteCommand("/exit"));
        Assert.True(_session.QuitRequested);

        var other = new SessionData();
        new CommandHandler(_settings, other).ExecuteCommand("/quit");
        Assert.True(other.QuitRequested);
    }

    [Fact]
    public void Resume_argument_alone_lists_the_sessions_and_does_not_start()
    {
        WithStore(("aaaa1111", 2, "Older work"), ("bbbb2222", 1, "Newer work"));

        var output = _handler.ExecuteArguments([Arguments.Resume], out var start);

        Assert.False(start);
        Assert.Equal(0, Environment.ExitCode);
        Assert.True(output.IndexOf("bbbb2222", StringComparison.Ordinal) < output.IndexOf("aaaa1111", StringComparison.Ordinal));
        Assert.Contains("Newer work", output);
        Assert.Contains("/work/aaaa1111", output);
        Assert.Contains("1 msgs", output);
    }

    [Fact]
    public void Resume_argument_with_an_id_or_prefix_sets_the_session_and_starts()
    {
        WithStore(("aaaa1111", 2, "Older work"));

        var output = _handler.ExecuteArguments([Arguments.Resume, "aaaa", "--model", "1"], out var start);

        Assert.True(start);
        Assert.Equal("aaaa1111", _session.PendingResume!.Id);
        Assert.Contains("Default model set to small", output);
    }

    [Fact]
    public void Resume_argument_before_another_argument_still_lists()
    {
        WithStore(("aaaa1111", 2, "Older work"));

        _handler.ExecuteArguments([Arguments.Resume, "--model", "1"], out var start);

        Assert.False(start);
        Assert.Null(_session.PendingResume);
    }

    [Fact]
    public void Resume_argument_with_an_unknown_id_fails()
    {
        WithStore(("aaaa1111", 2, "Older work"));

        var output = _handler.ExecuteArguments([Arguments.Resume, "ffff"], out var start);

        Assert.False(start);
        Assert.Equal(1, Environment.ExitCode);
        Assert.Contains("No saved session matches", output);
    }

    [Fact]
    public void Continue_argument_picks_the_most_recent_session()
    {
        WithStore(("aaaa1111", 2, "Older"), ("bbbb2222", 1, "Newer"));

        _handler.ExecuteArguments([Arguments.Continue], out var start);

        Assert.True(start);
        Assert.Equal("bbbb2222", _session.PendingResume!.Id);
    }

    [Fact]
    public void Continue_argument_without_sessions_fails()
    {
        WithStore();

        var output = _handler.ExecuteArguments([Arguments.Continue], out var start);

        Assert.False(start);
        Assert.Equal(1, Environment.ExitCode);
        Assert.Contains("No saved sessions", output);
    }

    [Fact]
    public void Resume_command_lists_numbered_sessions_and_marks_the_current_one()
    {
        WithStore(("aaaa1111", 2, "Older"), ("bbbb2222", 1, "Newer"));
        _session.UseSession("bbbb2222", "Newer", DateTimeOffset.UtcNow);

        var output = _handler.ExecuteCommand("/resume");

        Assert.Contains(" *  1. bbbb2222", output);
        Assert.Contains("    2. aaaa1111", output);
    }

    [Fact]
    public void Delete_session_lists_without_a_value_and_deletes_by_number_or_id()
    {
        var store = WithStore(("aaaa1111", 3, "Oldest"), ("bbbb2222", 2, "Middle"), ("cccc3333", 1, "Newest"));

        Assert.Contains("/delete-session <number|id> deletes one", _handler.ExecuteCommand("/delete-session"));
        Assert.Equal("Deleted session bbbb2222 (Middle).", _handler.ExecuteCommand("/delete-session 2"));
        Assert.Equal("Deleted session aaaa1111 (Oldest).", _handler.ExecuteCommand("/delete-session aaaa"));
        Assert.Contains("No saved session matches", _handler.ExecuteCommand("/delete-session 9"));
        Assert.Equal(["cccc3333"], store.List().Select(r => r.Id));
    }

    [Fact]
    public void Delete_session_by_number_uses_the_list_that_was_shown()
    {
        var store = WithStore(("aaaa1111", 3, "Oldest"), ("bbbb2222", 2, "Middle"), ("cccc3333", 1, "Newest"));
        _handler.ExecuteCommand("/delete-session");
        var moved = store.Find("aaaa1111")!;
        moved.Updated = DateTimeOffset.UtcNow;
        store.Save(moved);

        Assert.Equal("Deleted session cccc3333 (Newest).", _handler.ExecuteCommand("/delete-session 1"));
        Assert.Equal(["aaaa1111", "bbbb2222"], store.List().Select(r => r.Id));
    }

    [Fact]
    public void Delete_session_refuses_the_open_session()
    {
        var store = WithStore(("aaaa1111", 1, "Open"));
        _session.UseSession("aaaa1111", "Open", DateTimeOffset.UtcNow);

        Assert.Contains("/clear", _handler.ExecuteCommand("/delete-session aaaa1111"));
        Assert.Single(store.List());
    }

    [Fact]
    public void Delete_session_offers_the_saved_sessions_as_values()
    {
        WithStore(("aaaa1111", 1, "Open"));

        Assert.Contains(_handler.CommandSpecs().First(s => s.Name == Commands.DeleteSession).Values!(""), v => v.Value == "aaaa1111");
    }

    [Fact]
    public void Save_defaults_writes_the_current_mode_and_saves_the_settings()
    {
        var saves = 0;
        _handler.SaveSettings = () => saves++;
        _settings.AppState.ActiveModel = "small";
        _session.SetSessionMode(SessionMode.Plan);

        var output = _handler.ExecuteCommand("/save-defaults");

        Assert.Equal("Plan", _settings.UserSettings.DefaultSessionMode);
        Assert.Contains("Model: small.", output);
        Assert.Contains("Session mode: Plan.", output);
        Assert.Equal(1, saves);
    }

    [Fact]
    public void Save_defaults_never_saves_full_mode()
    {
        _handler.SaveSettings = () => { };
        _settings.UserSettings.DefaultSessionMode = "Edit";
        _session.SetSessionMode(SessionMode.Full);

        var output = _handler.ExecuteCommand("/save-defaults");

        Assert.Equal("Edit", _settings.UserSettings.DefaultSessionMode);
        Assert.Contains("Full is never a default", output);
    }

    [Fact]
    public void Resume_command_switches_by_number_or_id_through_the_loop()
    {
        WithStore(("aaaa1111", 2, "Older"), ("bbbb2222", 1, "Newer"));
        var resumed = new List<string>();
        _handler.ResumeSession = r =>
        {
            resumed.Add(r.Id);
            return $"resumed {r.Id}";
        };

        Assert.Equal("resumed aaaa1111", _handler.ExecuteCommand("/resume 2"));
        Assert.Equal("resumed bbbb2222", _handler.ExecuteCommand("/resume bbbb"));
        Assert.Contains("No saved session matches", _handler.ExecuteCommand("/resume 9"));
        Assert.Equal(["aaaa1111", "bbbb2222"], resumed);
    }

    [Fact]
    public void Resume_command_does_not_reopen_the_current_session()
    {
        WithStore(("aaaa1111", 2, "Older"));
        _session.UseSession("aaaa1111", "Older", DateTimeOffset.UtcNow);
        _handler.ResumeSession = _ => throw new InvalidOperationException("must not resume");

        Assert.Contains("already open", _handler.ExecuteCommand("/resume aaaa1111"));
    }

    [Fact]
    public void Continue_command_switches_to_the_most_recent_other_session()
    {
        WithStore(("aaaa1111", 2, "Older"), ("bbbb2222", 1, "Newer"));
        _session.UseSession("bbbb2222", "Newer", DateTimeOffset.UtcNow);
        string? resumed = null;
        _handler.ResumeSession = r => resumed = r.Id;

        _handler.ExecuteCommand("/continue");

        Assert.Equal("aaaa1111", resumed);
    }

    [Fact]
    public void Session_commands_without_a_store_say_so()
    {
        Assert.Contains("not saved", _handler.ExecuteCommand("/resume"));
        Assert.Contains("not saved", _handler.ExecuteCommand("/continue"));
    }

    [Fact]
    public void Resume_completion_offers_the_session_ids_with_their_titles()
    {
        WithStore(("aaaa1111", 2, "Older work"));

        var spec = _handler.CommandSpecs().Single(s => s.Name == Commands.Resume);
        var items = spec.Values!("");

        Assert.Equal("aaaa1111", Assert.Single(items).Value);
        Assert.Contains("Older work", items[0].Hint);
    }

    [Fact]
    public void Help_lists_the_session_commands_and_arguments()
    {
        Assert.Contains("/resume", _handler.ExecuteCommand("/help"));
        Assert.Contains("/continue", _handler.ExecuteCommand("/help"));
        var help = _handler.ExecuteArguments(["--help"], out _);
        Assert.Contains("--resume [id]", help);
        Assert.Contains("--continue", help);
    }

    [Fact]
    public void Revoke_clears_approved_while_untrusted()
    {
        _session.Approvals.Add("edit_file");
        _session.ApprovedWhileUntrusted.Add("edit_file");
        _session.Approvals.Add("delete_file_or_folder");
        _session.ApprovedWhileUntrusted.Add("delete_file_or_folder");

        _handler.ExecuteCommand("/revoke edit_file");
        Assert.False(_session.ApprovedWhileUntrusted.Contains("edit_file"));
        Assert.True(_session.ApprovedWhileUntrusted.Contains("delete_file_or_folder"));

        _handler.ExecuteCommand("/revoke all");
        Assert.Empty(_session.ApprovedWhileUntrusted);
    }

    [Fact]
    public void Console_model_with_set_or_unset_does_not_mutate_settings()
    {
        int saved = 0;
        _handler.SaveSettings = () => saved++;

        _handler.ExecuteArguments(["--model", "set context_size=8192"], out var start);

        Assert.False(start);
        Assert.Equal(1, Environment.ExitCode);
        Assert.Equal(0, saved);
        Assert.All(_settings.UserSettings.UserModels, m => Assert.Null(m.ContextSize));
    }

    [Fact]
    public void Execute_arguments_help_and_bad_trailing_flag_do_not_save_model()
    {
        int saved = 0;
        _handler.SaveSettings = () => saved++;
        var previous = _settings.AppState.ActiveModel;

        var helpOutput = _handler.ExecuteArguments(["--model", "2", "--help"], out var startHelp);
        Assert.False(startHelp);
        Assert.Contains("Usage: solv", helpOutput);
        Assert.Equal(0, saved);
        Assert.Equal(previous, _settings.AppState.ActiveModel);

        _handler.ExecuteArguments(["--model", "2", "--workspace", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())], out var startBad);
        Assert.False(startBad);
        Assert.Equal(1, Environment.ExitCode);
        Assert.Equal(0, saved);
        Assert.Equal(previous, _settings.AppState.ActiveModel);
    }

    [Fact]
    public void Cost_page_refuses_non_http_url()
    {
        Assert.False(Browser.IsWebUrl("file:///C:/Windows/System32/calc.exe"));
        Assert.False(Browser.IsWebUrl("calc.exe"));
        Assert.True(Browser.IsWebUrl("https://console.anthropic.com/"));
    }

    [Fact]
    public void Numeric_and_leading_zero_session_prefixes_resolve_by_id()
    {
        WithStore(("0001aaaa", 2, "Zero id"), ("1234bbbb", 1, "Numeric id"));
        string? resumed = null;
        _handler.ResumeSession = r => { resumed = r.Id; return $"resumed {r.Id}"; };

        _handler.ExecuteCommand("/resume 0001");
        Assert.Equal("0001aaaa", resumed);

        _handler.ExecuteCommand("/resume 1234");
        Assert.Equal("1234bbbb", resumed);
    }

    [Fact]
    public void Set_workspace_trims_whitespace_and_surrounding_quotes()
    {
        string dir = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

        var output = _handler.ExecuteCommand($"/set-workspace   \"{dir}\"  ");

        Assert.Contains("Workspace set to", output);
        Assert.Equal(dir, _session.WorkspaceRoot);
    }

    [Fact]
    public void Execute_command_handles_empty_and_multiline_btw()
    {
        Assert.Equal("No valid command provided", _handler.ExecuteCommand(""));
        Assert.Equal("No valid command provided", _handler.ExecuteCommand("   "));

        var output = _handler.ExecuteCommand("/btw\nwhat is this?");
        Assert.Equal("Asking on the side…", output);
        Assert.Equal("what is this?", _handler.TakeBtwRequest());
    }

    [Fact]
    public void Session_mode_rejects_comma_separated_names()
    {
        var output = _handler.ExecuteCommand("/session-mode Plan, Edit");

        Assert.StartsWith("Invalid session mode:", output);
    }

    [Fact]
    public void Start_loop_allows_prompt_starting_with_loop_prefix_command()
    {
        var output = _handler.ExecuteCommand("/loop /loop-check");

        Assert.StartsWith("Loop started:", output);
    }

    [Fact]
    public void Restart_override_refusal_does_not_append_not_saved_warning()
    {
        _settings.UserSettings.Private = true;
        _handler.RestartOverride = () => "Wait until solv finishes.";

        var output = _handler.ExecuteCommand("/restart");

        Assert.Equal("Wait until solv finishes.", output);
    }
}
