using System.Text;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;

namespace SolventiusHarness;

public class CommandHandler
{
    public Action? ResetContext;
    public Func<SessionRecord, string>? ResumeSession;
    public Action? ClearScreen;
    public Action<string?>? CompactContext;
    public Func<string?, CancellationToken, Task>? RunSetup;
    private string? _setupRequest;
    public Func<bool, CancellationToken, Task>? RunUpdate;
    private bool? _updateRequest;
    private string? _btwRequest;
    public Func<string, CancellationToken, Task>? RunMcp;
    public Func<string>? McpStatus;
    public Func<string, string>? McpTools;
    public Func<IReadOnlyList<string>>? BuiltInToolNames;
    public Func<IReadOnlyList<Mcp.McpServerState>>? McpServers;
    private string? _mcpRequest;
    private UI.Report? _report;
    public Func<UI.Report>? ShowContext;
    public Func<int>? RunningAgents;
    public Func<bool>? CanWake;
    public Func<string?>? RestartOverride;
    public Action? BeforeRestart;
    public Action? AfterExit;
    public Func<IReadOnlyList<string>, IReadOnlyList<string>>? RestartArguments;
    public bool RestartRequested { get; private set; }
    public Func<bool>? AgentResultsWaiting;
    public Func<IReadOnlyList<(int Number, string Description, string Path)>>? AgentLogs;
    public Func<int, bool>? DismissAgentLog;
    public Func<int?, string>? AgentLog;
    public Action? SubAgentsChanged;
    public Action? ModelSettingsChanged;
    public string? PendingModel { get; private set; }
    public Func<string?, string>? ExportSession;
    public Action? SaveSettings;
    public Func<string, bool>? OpenUrl;
    public Func<string?> ChangelogText = Core.Changelog.ReadEmbedded;
    public string Version = Core.Changelog.CurrentVersion;
    public string? PreviousVersion;
    public Func<int> ScreenWidth = () => new UI.LineEditor.ConsoleTerminal().Width;
    private readonly HarnessSettings _settings;
    private readonly UserSettings _userSettings;
    private readonly AppState _appState;
    private readonly SessionData _sessionData;
    private readonly ModelCatalog _catalog;
    private readonly Dictionary<string, (Func<string, string> Run, string Help)> _commandsDict = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Func<string, string> Run, string Help, bool TakesValue)> _argsDict = [];
    private readonly Dictionary<string, Func<string, IReadOnlyList<CompletionItem>>> _commandValues = [];
    private readonly Dictionary<string, string> _argCategories = [];
    private readonly List<(string Name, string Description)> _helpCategories = [];
    public const string HeadlessCategory = "headless";
    public const string AllCategories = "all";

    public CommandHandler(HarnessSettings settings, SessionData sessionData, ModelCatalog? catalog = null)
    {
        _catalog = catalog ?? new ModelCatalog(settings);
        _settings = settings;
        _userSettings = settings.UserSettings;
        _appState = settings.AppState;
        _sessionData = sessionData;
        _commandsDict.Add(Commands.ModelSelect, (SelectModel, $"/model to see a list of models. /model [number|id] - Select a model\n{ModelSettingsCommand.Usage}"));
        _commandsDict.Add(Commands.Help, (ShowHelp, "/help - Show this help message"));
        _commandsDict.Add(Commands.Exit, (Exit, "/exit - Quit"));
        _commandsDict.Add(Commands.Quit, (Exit, "/quit - Quit"));
        _commandsDict.Add(Commands.Restart, (RestartSession, "/restart - Restart solv and continue this conversation (for example after /update)"));
        _commandsDict.Add(Commands.Reset, (Reset, "/reset - Clear the conversation context"));
        _commandsDict.Add(Commands.Compact, (Compact, "/compact [focus] - Compact the context to save context window. Optional focus: what the summary must keep"));
        _commandsDict.Add(Commands.Context, (Context, "/context - Show how full the context window is, and the compaction trigger"));
        _commandsDict.Add(Commands.Skills, (ShowSkills, "/skills - List the skills. /<skill-name> [text] - Load a skill and send it to the model"));
        _commandsDict.Add(Commands.Clear, (Clear, "/clear - Clear the conversation context and the screen"));
        _commandsDict.Add(Commands.SessionSelect, (SetSessionMode, $"/session-mode <{string.Join("|", Enum.GetNames<SessionMode>())}> - Set the session mode\n{ModesHelp()}"));
        _commandsDict.Add(Commands.SetWorkspace, (SetWorkspace, "/set-workspace - sets the current workspace and clears the context"));
        _commandsDict.Add(Commands.Cost, (ShowCost, "/cost - Tokens used this session per model, and the provider's cost page (opened in your browser)"));
        _commandsDict.Add(Commands.Setup, (Setup, $"/setup [target] - Connect a model server or API, or change preferences and web search. No target opens a menu. Targets:\n{FirstRunSetup.TargetsHelp()}"));
        _commandsDict.Add(Commands.Approvals, (ShowApprovals, "/approvals - List the tools and commands you allowed with \"a\" (always) in this session"));
        _commandsDict.Add(Commands.Revoke, (Revoke, "/revoke <number|tool|all> - Ask again before a tool or command allowed with \"a\""));
        _commandsDict.Add(Commands.Update, (Update, "/update [nightly] - Install the latest solv release from GitHub. nightly = the newest build, also test builds. Then /restart to use it"));
        _commandsDict.Add(Commands.Thinking, (SetThinking, "/thinking [on|off|<level>|reset] - Show or set thinking for the current model (saved per model)"));
        _commandsDict.Add(Commands.AutoCompact, (SetAutoCompact, "/auto-compact [on|off|reset] - Show or set auto-compaction for the current model (saved per model). reset = use the auto_compact setting"));
        _commandsDict.Add(Commands.Resume, (Resume, "/resume [number|id] - List the saved sessions, or switch to one"));
        _commandsDict.Add(Commands.Export, (Export, "/export [file] - Save the conversation as Markdown in the workspace (default solv-<session id>.md). Tool results are cut"));
        _commandsDict.Add(Commands.Continue,(Continue, "/continue - Switch to the most recent saved session"));
        _commandsDict.Add(Commands.DeleteSession, (DeleteSession, "/delete-session <number|id> - Delete a saved session file (not the open one). No value lists them"));
        _commandsDict.Add(Commands.SaveDefaults, (SaveDefaults, "/save-defaults - Start solv with the current model and session mode next time (saved in settings.json; Full mode is never saved)"));
        _commandsDict.Add(Commands.Loop, (StartLoop, "/loop [interval] <prompt> - Run a prompt or /command again and again while solv is open: every interval (30s, 5m, 2h; at least 60s), or the model picks each delay. /loop stop ends it, /loop shows it"));
        _commandsDict.Add(Commands.Btw, (Btw, "/btw <question> - Ask a side question. The answer shows above the input and is not added to the conversation. Works while the model works too (after its current tool calls). Ctrl+X or your next message closes it"));
        _commandsDict.Add(Commands.SubAgents, (SetSubAgents, "/sub-agents [on|off] - Show or set whether the model may start sub-agents (saved in settings.json). Off does not stop the ones that run"));
        _commandsDict.Add(Commands.AgentLog, (ShowAgentLog, "/agent-log [number] - Open a sub-agent's live log in a new window (Alt+number while it runs). No number lists the logs"));
        _commandsDict.Add(Commands.Mcp, (Mcp, "/mcp [add|retry [name]|remove <name>|disable <name>|enable <name>|tools <name>] - MCP servers: apps and programs that give the model more tools. No value lists them and their status. add = a short setup in the terminal"));
        _commandsDict.Add(Commands.Tools, (SetTools, $"/tools [off|on <name> ...] - List the tools, or turn tools off or on for this workspace (saved in .solv/{DisabledTools.FileName}). The model cannot change it. Built-in and MCP tools (server__tool)"));
        _commandsDict.Add(Commands.Changelog, (ShowChangelog,"/changelog - Show what changed in this version (after an update: everything since your previous version)"));

        _argsDict.Add(Arguments.ModelSelect, (ConsoleSelectModel, "--model <number|id> - Select a model", true));
        _argsDict.Add(Arguments.Workspace, (ConsoleSetWorkspace, "--workspace <dir> - Set the workspace directory", true));
        _argsDict.Add(Arguments.Help, (ConsolesShowHelp, "--help [category|all] - Show this help message. A category shows its arguments; all shows every argument", false));
        _argsDict.Add(Arguments.SelfTest, (_ => string.Empty, "--selftest - Check that the harness works on this machine (no model needed), then exit. Runs before settings.json is loaded", false));
        _argsDict.Add(Arguments.Setup, (_ => string.Empty, $"--setup [{string.Join("|", FirstRunSetup.Targets.Select(p => p.Id))}] - Run the setup before the session starts (it also runs on the first start). Targets: see /setup in /help", false));
        _argsDict.Add(Arguments.Version, (_ => string.Empty, "--version - Show the version, then exit", false));
        _argsDict.Add(Arguments.Update, (_ => string.Empty, "--update [nightly] - Download the latest release from GitHub and replace this solv binary, then exit. nightly = the newest build, also test builds", false));
        _argsDict.Add(Arguments.Resume, (ConsoleResume, "--resume [id] - No id: list the saved sessions, then exit. With an id: continue that session", false));
        _argsDict.Add(Arguments.Continue, (ConsoleContinue, "--continue - Continue the most recent saved session", false));

        AddArgumentCategory(HeadlessCategory, "Run one task without a person, then exit (scripts, CI, benchmarks)");
        AddArgument(Arguments.Prompt, _ => string.Empty, $"{Arguments.Prompt} <text|{HeadlessOptions.StdinPrompt}> - Run this task without a person and exit when the model is done. {HeadlessOptions.StdinPrompt} reads the task from stdin. Needs {Arguments.Approval}. Only {Arguments.ModelSelect}, {Arguments.Workspace} and the arguments below work with it", true, HeadlessCategory);
        AddArgument(Arguments.Approval, _ => string.Empty, $"{Arguments.Approval} <{HeadlessOptions.ApprovalValues}> - Required. A session mode: whatever would ask is refused, and the model is told. {HeadlessOptions.AllowAllValue}: every tool runs without asking, also what Full still asks about (use it only in a container or VM)", true, HeadlessCategory);
        AddArgument(Arguments.Quiet, _ => string.Empty, $"{Arguments.Quiet} - Hide the progress. stdout then holds only the final answer; warnings and errors go to stderr", false, HeadlessCategory);
        AddArgument(Arguments.NoLog, _ => string.Empty, $"{Arguments.NoLog} - Do not write the log and transcript files (written by default in a non-interactive run, unless private is on)", false, HeadlessCategory);
        AddArgument(Arguments.MaxSteps, _ => string.Empty, $"{Arguments.MaxSteps} <n> - Most model steps per turn, also for each sub-agent (default {Filters.MaxAgenticTurns}). At the limit the model must answer without tools; exit code 2", true, HeadlessCategory);
        AddArgument(Arguments.Timeout, _ => string.Empty, $"{Arguments.Timeout} <minutes> - Time limit of the main agent (default {HeadlessOptions.DefaultTimeoutMinutes}). The time it waits for sub-agents does not count; each sub-agent has the same limit from its own start. Exit code 2", true, HeadlessCategory);
        AddArgument(Arguments.WallTimeout, _ => string.Empty, $"{Arguments.WallTimeout} <minutes> - Total time limit of the whole run, sub-agents included (default: none). Set it below an outside timeout, so solv can still write its results. Exit code 2", true, HeadlessCategory);
        AddArgument(Arguments.HeadlessSubAgents, _ => string.Empty, $"{Arguments.HeadlessSubAgents} - Let the model start sub-agents (off by default). solv waits for them before it exits", false, HeadlessCategory);
        AddArgument(Arguments.Json, _ => string.Empty, $"{Arguments.Json} <file> - Write the result to this file as JSON: status, exit code, final answer, steps, tool calls, times and tokens. Exit codes: 0 done, 1 error or stopped, 2 a limit was reached", true, HeadlessCategory);

    }

    public void AddCommand(string name, Func<string, string> run, string help, Func<string, IReadOnlyList<CompletionItem>>? values = null)
    {
        _commandsDict[name] = (run, help);
        if (values != null)
        {
            _commandValues[name] = values;
        }
    }

    public void AddArgument(string name, Func<string, string> run, string help, bool takesValue, string? category = null)
    {
        _argsDict[name] = (run, help, takesValue);
        if (category != null)
        {
            _argCategories[name] = category;
        }
    }

    public void AddArgumentCategory(string name, string description)
    {
        if (!_helpCategories.Any(c => c.Name == name))
        {
            _helpCategories.Add((name, description));
        }
    }

    private bool IsHelpCategory(string name)
    {
        return name == AllCategories || _helpCategories.Any(c => c.Name == name);
    }

    public string? TakeSetupRequest()
    {
        var request = _setupRequest;
        _setupRequest = null;
        return request;
    }

    public string? TakeMcpRequest()
    {
        var request = _mcpRequest;
        _mcpRequest = null;
        return request;
    }

    public bool? TakeUpdateRequest()
    {
        var request = _updateRequest;
        _updateRequest = null;
        return request;
    }

    public string? TakeBtwRequest()
    {
        var request = _btwRequest;
        _btwRequest = null;
        return request;
    }

    public UI.Report? TakeReport()
    {
        var report = _report;
        _report = null;
        return report;
    }

    private string Keep(UI.Report report)
    {
        _report = report.Blocks.Count > 0 ? report : null;
        return report.Text;
    }

    public static string? BtwQuestion(string message)
    {
        var text = message.Trim();
        var command = $"/{Commands.Btw}";
        if (!text.StartsWith(command, StringComparison.Ordinal) || (text.Length > command.Length && !char.IsWhiteSpace(text[command.Length])))
        {
            return null;
        }
        return text[command.Length..].Trim();
    }

    private string Btw(string command)
    {
        var question = BtwQuestion($"/{command}") ?? "";
        if (question.Length == 0)
        {
            return "Usage: /btw <question>";
        }
        _btwRequest = question;
        return "Asking on the side…";
    }

    private string ShowChangelog(string command)
    {
        return Core.Changelog.WhatsNew(ChangelogText(), Version, PreviousVersion);
    }

    private string Update(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var channel = parts.Length > 1 ? parts[1] : "";
        if (channel.Length > 0 && !channel.Equals(Core.Updater.Nightly, StringComparison.OrdinalIgnoreCase))
        {
            return $"Unknown update channel: {channel}. Use /update or /update {Core.Updater.Nightly}.";
        }
        if (RunUpdate is null)
        {
            return "The update is not available here. Run solv --update.";
        }
        _updateRequest = channel.Length > 0;
        return channel.Length > 0 ? "Starting the update to the latest nightly build…" : "Starting the update…";
    }

    private string Setup(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var target = parts.Length > 1 ? parts[1] : "";
        if (target.Length > 0 && !FirstRunSetup.IsTarget(target))
        {
            return $"Unknown setup target: {target}. Use one of: {string.Join(", ", FirstRunSetup.Targets.Select(p => p.Id))}";
        }
        if (RunSetup is null)
        {
            return "The setup is not available here. Start the harness with --setup.";
        }
        _setupRequest = target;
        return "Starting the setup…";
    }

    private string Mcp(string command)
    {
        var parts = command.Split(' ', 3, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string action = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
        string value = parts.Length > 2 ? parts[2] : "";
        if (RunMcp is null || McpStatus is null)
        {
            return "MCP servers are not available here.";
        }
        switch (action)
        {
            case "":
            case "list":
                return McpStatus();
            case "tools":
                return value.Length == 0 ? "Usage: /mcp tools <name>" : McpTools?.Invoke(value) ?? "";
            case "add":
                _mcpRequest = "add";
                return "MCP setup. Esc stops it; nothing is saved before the last step.";
            case "retry":
                _mcpRequest = $"retry {value}".TrimEnd();
                return value.Length == 0 ? "Connecting the MCP servers…" : $"Connecting {value}…";
            case "remove":
                if (value.Length == 0)
                {
                    return "Usage: /mcp remove <name>";
                }
                _mcpRequest = $"remove {value}";
                return $"Removing {value}…";
            case "disable":
            case "enable":
                if (value.Length == 0)
                {
                    return $"Usage: /mcp {action} <name>";
                }
                _mcpRequest = $"{action} {value}";
                return action == "disable" ? $"Disabling {value}…" : $"Enabling {value}…";
            default:
                return $"Unknown /mcp action '{action}'. Use add, retry, remove, disable, enable or tools.";
        }
    }

    private string Compact(string command)
    {
        var parts = command.Split(' ', 2);
        CompactContext?.Invoke(parts.Length > 1 ? parts[1].Trim() : null);
        return "Compacting the context...";
    }

    private string Export(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        return ExportSession?.Invoke(parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null) ?? "Nothing to export yet.";
    }

    private string Context(string command)
    {
        return ShowContext is null ? "No model is set." : Keep(ShowContext());
    }

    public IReadOnlyList<CommandSpec> CommandSpecs()
    {
        var skills = _sessionData.Skills.All.Where(s => !IsCommand(s.Name)).Select(s => new CommandSpec(s.Name, s.Description, SkillValues(s), true));
        return _commandsDict.Select(c => new CommandSpec(c.Key, ShortHelp(c.Value.Help), ValuesFor(c.Key), c.Key == Commands.SetWorkspace)).Concat(skills).ToList();
    }

    public bool IsCommand(string name)
    {
        return _commandsDict.Keys.Any(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private string ShowSkills(string command)
    {
        var skills = _sessionData.Skills;
        if (skills.All.Count == 0)
        {
            return $"No skills found. Add a folder with a {SkillCatalog.FileName} file to {_sessionData.GlobalSkillsFolder}, {_sessionData.UserSkillsFolder} or .agents/skills in the workspace.";
        }
        var all = skills.All.OrderBy(s => s.IsBuiltIn).ToList();
        int width = all.Max(s => s.Name.Length) + 2;
        int room = Math.Max(MinSkillDescriptionWidth, ScreenWidth() - width - 7);
        var grouped = all.GroupBy(s => s.IsBuiltIn ? "built-in" : Path.GetDirectoryName(s.Folder) ?? "").ToList();
        var groups = grouped.Select(g =>
            g.Key + "\n" + string.Join("\n", g.Select(s => $"    {(s.Name + (skills.IsLoaded(s) ? " *" : "")).PadRight(width)}  {OneLine(s.Description, room)}")));
        var notes = new List<string>();
        if (all.Where(s => s.DescriptionCut).Select(s => s.Name).ToList() is { Count: > 0 } cut)
        {
            notes.Add($"Description cut at {SkillCatalog.MaxDescriptionChars} characters: {string.Join(", ", cut)}.");
        }
        if (skills.ShortenedInPrompt.Count > 0)
        {
            notes.Add($"Shortened in the prompt to fit this model's context: {string.Join(", ", skills.ShortenedInPrompt)}.");
        }
        if (skills.DroppedFromPrompt.Count > 0)
        {
            notes.Add($"Not in the prompt (no room in this model's context; load them with /<skill-name>): {string.Join(", ", skills.DroppedFromPrompt)}.");
        }
        if (!all.Any(s => !s.IsBuiltIn))
        {
            notes.Add($"Add your own: a folder with a {SkillCatalog.FileName} file in {_sessionData.GlobalSkillsFolder}, {_sessionData.UserSkillsFolder} or .agents/skills in the workspace.");
        }
        string list = string.Join("\n", [$"Skills ({all.Count}), * = loaded:", .. groups, .. notes]);
        var blocks = new List<UI.ReportBlock> { new UI.ReportNote($"Skills ({all.Count}). /<skill-name> loads one.") };
        blocks.AddRange(grouped.Select(g => new UI.ReportItems(g.Key,
            g.Select(s => new UI.ReportItem(s.Name, OneLine(s.Description, int.MaxValue), skills.IsLoaded(s) ? "loaded" : null)).ToList())));
        blocks.AddRange(notes.Select(n => new UI.ReportNote(n)));
        return Keep(new UI.Report(list, blocks));
    }

    private const int MinSkillDescriptionWidth = 30;

    private static string OneLine(string text, int room)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= room ? text : text[..(room - 1)] + "…";
    }

    private Func<string, IReadOnlyList<CompletionItem>>? ValuesFor(string command)
    {
        return command switch
        {
            Commands.ModelSelect => ModelValues,
            Commands.SessionSelect => _ => _sessionData.SessionRiskSets.Select(s => new CompletionItem(s.SessionMode.ToString(), s.Description)).ToList(),
            Commands.Thinking => _ => ThinkingValues(),
            Commands.AutoCompact => _ => [new("on", "compact by itself near the limit"), new("off", "only /compact compacts"), new("reset", "use the auto_compact setting")],
            Commands.Setup => _ => FirstRunSetup.Targets.Select(p => new CompletionItem(p.Id, p.Description)).ToList(),
            Commands.SetWorkspace => UI.LineEditor.CommandCompleter.Directories,
            Commands.Resume => _ => SessionValues(),
            Commands.DeleteSession => _ => SessionValues(),
            Commands.Loop => _ => [new("stop", "end the loop"), new("5m", "every 5 minutes, then the prompt")],
            Commands.SubAgents => _ => [new("on", "the model may start sub-agents"), new("off", "the model cannot start sub-agents")],
            Commands.Revoke => _ => [.. _sessionData.Approvals.Sorted().Select((a, i) => new CompletionItem((i + 1).ToString(), a)), new("all", "every tool asks again")],
            Commands.Update => _ => [new("nightly", "the newest build, also test builds")],
            Commands.Tools => ToolValues,
            Commands.Mcp => _ => [new("add", "connect an app or a program (short setup)"), new("retry", "connect again"), new("remove", "remove a server"), new("disable", "turn a server off, keep its settings"), new("enable", "turn a disabled server on"), new("tools", "list a server's tools")],
            _ => _commandValues.GetValueOrDefault(command)
        };
    }

    private static Func<string, IReadOnlyList<CompletionItem>>? SkillValues(Skill skill)
    {
        return skill.IsBuiltIn && skill.Name == "init" ? _ => [new(".solv", "write .solv/AGENTS.md instead of the root AGENTS.md")] : null;
    }

    private const string UserModelsGroup = "user_models";

    private static string GroupOf(CatalogModel model)
    {
        if (model.Backend is null)
        {
            return UserModelsGroup;
        }
        return string.IsNullOrEmpty(model.Backend.Settings.Id) ? model.Backend.Inference.Type.ToString() : model.Backend.Settings.Id;
    }

    private IReadOnlyList<CompletionItem> ModelValues(string partial)
    {
        if (SettingsArguments(partial, ModelSettingsCommand.SetCommand) is { } setText && partial.Contains(' '))
        {
            return ModelSettingsValues(partial[..^setText.Length], setText, false);
        }
        if (SettingsArguments(partial, ModelSettingsCommand.UnsetCommand) is { } unsetText && partial.Contains(' '))
        {
            return ModelSettingsValues(partial[..^unsetText.Length], unsetText, true);
        }
        if (partial.Contains(' '))
        {
            return ModelIdValues(partial);
        }
        return [.. ModelIdValues(partial),
            new(ModelSettingsCommand.SetCommand, "change a model's settings (context_size, max_tokens, ...)", true),
            new(ModelSettingsCommand.UnsetCommand, "remove a model's settings", true)];
    }

    private IReadOnlyList<CompletionItem> ModelSettingsValues(string start, string text, bool unset)
    {
        int current = text.LastIndexOf(' ') + 1;
        string prefix = start + text[..current];
        var done = text[..current].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var active = _appState.ActiveModel;

        if (done.Length == 0)
        {
            var ids = _catalog.Models.Select(m => m.Id).Concat(_userSettings.UserModels.Select(u => u.Id ?? "")).Where(id => id.Length > 0).Distinct()
                .Where(id => !unset || _userSettings.UserModels.Exists(u => u.Id == id))
                .OrderBy(id => id == active ? 0 : 1)
                .ToList();
            var items = new List<CompletionItem>();
            if (ids.FirstOrDefault() is { } first && first == active)
            {
                items.Add(new CompletionItem(prefix + first, "current model", true));
                ids.RemoveAt(0);
            }
            items.AddRange(FieldValues(prefix, active, [], unset));
            items.AddRange(ids.Select(id => new CompletionItem(prefix + id, unset ? "has settings" : _catalog.Find(id)?.Backend?.Label ?? UserModelsGroup, true)));
            return items;
        }

        var (id, used) = ModelSettingsCommand.SplitId(string.Join(' ', done), active);
        return FieldValues(prefix, id, used.Select(u => u.Split('=')[0].ToLowerInvariant()).ToHashSet(), unset);
    }

    private List<CompletionItem> FieldValues(string prefix, string? id, HashSet<string> used, bool unset)
    {
        if (id is null)
        {
            return [];
        }
        var entry = _userSettings.UserModels.Find(m => m.Id == id);
        var items = new List<CompletionItem>();
        foreach (var field in ModelSettingsCommand.Fields.Where(f => !used.Contains(f)))
        {
            var value = ModelSettingsCommand.ValueOf(entry, field);
            if (unset)
            {
                if (value != null)
                {
                    items.Add(new CompletionItem(prefix + field, $"now {value}", true));
                }
                continue;
            }
            items.Add(new CompletionItem(prefix + field + "=" + value, value is null ? "not set" : $"now {value}"));
        }
        return items;
    }

    private IReadOnlyList<CompletionItem> ModelIdValues(string partial)
    {
        var models = _catalog.Models;
        var groups = models.GroupBy(GroupOf).ToList();
        if (groups.Count <= 1)
        {
            return models.Select(m => new CompletionItem(m.Id, m.Backend?.Label ?? UserModelsGroup)).ToList();
        }

        var providers = groups.Select(g => new CompletionItem(g.Key, $"{g.Count()} models", true)).ToList();
        if (partial.Length == 0)
        {
            return providers;
        }

        var scoped = groups.FirstOrDefault(g => partial.StartsWith(g.Key + " ", StringComparison.OrdinalIgnoreCase));
        if (scoped is not null)
        {
            return scoped.Select(m => new CompletionItem(m.Id, scoped.Key, false, $"{scoped.Key} {m.Id}")).ToList();
        }

        return providers.Concat(models.Select(m => new CompletionItem(m.Id, m.Backend?.Label ?? UserModelsGroup))).ToList();
    }

    private List<CompletionItem> ThinkingValues()
    {
        var values = new List<CompletionItem> { new("on", "turn thinking on"), new("off", "turn thinking off"), new("reset", "use the model default") };
        if (!string.IsNullOrEmpty(_appState.ActiveModel) && ThinkingLevels(_appState.ActiveModel) is { } levels)
        {
            values.AddRange(levels.Select(l => new CompletionItem(l, "thinking level")));
        }
        return values;
    }

    private static string ShortHelp(string help)
    {
        var line = help.Split('\n')[0];
        int dash = line.IndexOf(" - ", StringComparison.Ordinal);
        return dash < 0 ? line : line[(dash + 3)..];
    }

    public string ExecuteCommand(string command)
    {
        _report = null;
        command = command.Trim();
        if (command.StartsWith('/'))
        {
            command = command[1..].TrimStart();
        }
        if (string.IsNullOrEmpty(command))
        {
            return "No valid command provided";
        }
        int split = command.IndexOfAny([' ', '\t', '\r', '\n']);
        string verb = split < 0 ? command : command[..split];

        if (_commandsDict.TryGetValue(verb, out var action))
        {
            return action.Run(command);
        }
        var unknown = $"Unknown command: {command}. Use \"/help\" to see available commands.\n{ShowHelp(command)}";
        _report = null;
        return unknown;
    }

    public string ExecuteArguments(string[] args, out bool startHarness)
    {
        startHarness = true;
        var parsed = new List<(string Flag, Func<string, string> Run, string Value)>();
        for (var i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            if (!_argsDict.TryGetValue(flag, out var arg) || (arg.TakesValue && i + 1 == args.Length))
            {
                Environment.ExitCode = 1;
                startHarness = false;
                return $"Unknown or incomplete argument: {flag}\n{ConsolesShowHelp(string.Empty)}";
            }

            bool resumeWithId = flag == Arguments.Resume && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
            bool helpCategory = flag == Arguments.Help && i + 1 < args.Length && IsHelpCategory(args[i + 1]);
            string value = arg.TakesValue || resumeWithId || helpCategory ? args[++i] : string.Empty;
            if (flag == Arguments.Setup && i + 1 < args.Length && FirstRunSetup.IsTarget(args[i + 1]))
            {
                i++;
            }
            parsed.Add((flag, arg.Run, value));
        }

        if (parsed.Find(p => p.Flag == Arguments.Help) is { Run: not null } helpItem)
        {
            startHarness = false;
            return helpItem.Run(helpItem.Value);
        }

        if (parsed.Find(p => p.Flag == Arguments.Resume && p.Value.Length == 0) is { Run: not null } listResume)
        {
            startHarness = false;
            return listResume.Run(string.Empty);
        }

        foreach (var (flag, _, value) in parsed)
        {
            if (flag == Arguments.Workspace && !Directory.Exists(value))
            {
                Environment.ExitCode = 1;
                startHarness = false;
                return $"Workspace {value} does not exist!";
            }
            if (flag == Arguments.ModelSelect && ResolveModel(value) is null)
            {
                Environment.ExitCode = 1;
                startHarness = false;
                return $"{ListModels()}\n\nInvalid model...";
            }
            if (flag == Arguments.Resume)
            {
                if (_sessionData.History is not { } store)
                {
                    Environment.ExitCode = 1;
                    startHarness = false;
                    return "Sessions are not saved in this run.";
                }
                if (store.Find(value) is null)
                {
                    Environment.ExitCode = 1;
                    startHarness = false;
                    return $"No saved session matches \"{value}\". Run solv {Arguments.Resume} to list them.";
                }
            }
            if (flag == Arguments.Continue && _sessionData.History?.List().FirstOrDefault() is null)
            {
                Environment.ExitCode = 1;
                startHarness = false;
                return "No saved sessions to continue.";
            }
        }

        var output = new List<string>();
        foreach (var (flag, run, value) in parsed)
        {
            if (flag == Arguments.ModelSelect)
            {
                output.Add($"{ListModels()}\n");
            }
            var text = run(value);
            if (text.Length > 0)
            {
                output.Add(text);
            }
            if (Environment.ExitCode != 0)
            {
                startHarness = false;
                break;
            }
        }
        return string.Join("\n", output);
    }

    private string ConsoleSelectModel(string model)
    {
        if (ResolveModel(model) is null)
        {
            Environment.ExitCode = 1;
            return "Invalid model...";
        }

        return SelectModel($"{Commands.ModelSelect} {model}");
    }

    private string SetWorkspace(string command)
    {
        if (command.Equals(Commands.SetWorkspace, StringComparison.OrdinalIgnoreCase))
        {
            return $"Current workspace is {_sessionData.WorkspaceRoot}";
        }

        var dir = command.Split(' ', 2)[1].Trim();
        if (dir.Length >= 2 && dir[0] == '"' && dir[^1] == '"')
        {
            dir = dir[1..^1].Trim();
        }
        if (dir.Length == 0)
        {
            return $"Current workspace is {_sessionData.WorkspaceRoot}";
        }

        if (!Directory.Exists(dir))
        {
            return $"Workspace {dir} does not exist! Current workspace is {_sessionData.WorkspaceRoot}";
        }

        _sessionData.WorkspaceRoot = dir;
        ResetContext?.Invoke();
        string result = $"Workspace set to {dir}. Context has been cleared!";
        return result;
    }

    private string SetSessionMode(string command)
    {
        if (command.Equals(Commands.SessionSelect, StringComparison.OrdinalIgnoreCase))
        {
            return $"Current session mode is {_sessionData.GetCurrentSessionRiskSet?.SessionMode}\nValid modes are:\n{ModesHelp()}";
        }

        command = command.Split(' ', 2)[1].Trim();
        var match = Enum.GetNames<SessionMode>().FirstOrDefault(n => n.Equals(command, StringComparison.OrdinalIgnoreCase));
        if (match != null && Enum.TryParse<SessionMode>(match, out var mode))
        {
            if (mode == SessionMode.Restricted && !_sessionData.IsRestricted && RunningAgents?.Invoke() is > 0)
            {
                return "Restricted mode not set: sub-agents are running and keep their tools. Stop them in the agents panel, or wait until they finish.";
            }
            return _sessionData.SetSessionMode(mode) ? $"Session mode set to {mode}" : $"Failed to set session mode to {mode}";
        }
        return $"Invalid session mode: {command}. Valid modes are: {string.Join(", ", Enum.GetNames<SessionMode>())}";
    }

    private string SetThinking(string command)
    {
        var model = _appState.ActiveModel;
        if (string.IsNullOrEmpty(model))
        {
            return "No model selected. Use /model first.";
        }

        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 1 || parts[1].Length == 0)
        {
            return ThinkingStatus(model);
        }

        var value = parts[1];
        var thinking = _appState.ModelThinking.GetValueOrDefault(model) ?? new ModelThinking();
        if (value.Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            _appState.ModelThinking.Remove(model);
        }
        else
        {
            if (value.Equals("on", StringComparison.OrdinalIgnoreCase))
            {
                thinking.Enabled = true;
            }
            else if (value.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                thinking.Enabled = false;
            }
            else
            {
                var levels = ThinkingLevels(model);
                var known = levels?.Find(l => l.Equals(value, StringComparison.OrdinalIgnoreCase));
                if (levels != null && known is null)
                {
                    return $"Unknown thinking level '{value}' for {model}. Levels: {string.Join(", ", levels)}.";
                }
                thinking.Level = known ?? value;
            }
            _appState.ModelThinking[model] = thinking;
        }

        return ThinkingStatus(model) + TrySave();
    }

    private string SetAutoCompact(string command)
    {
        var model = _appState.ActiveModel;
        if (string.IsNullOrEmpty(model))
        {
            return "No model selected. Use /model first.";
        }

        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 1 || parts[1].Length == 0)
        {
            return AutoCompactStatus(model);
        }

        var value = parts[1];
        if (value.Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            _appState.ModelAutoCompact.Remove(model);
        }
        else if (value.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            _appState.ModelAutoCompact[model] = true;
        }
        else if (value.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            _appState.ModelAutoCompact[model] = false;
        }
        else
        {
            return $"Unknown value '{value}'. Use on, off or reset.";
        }

        return AutoCompactStatus(model) + TrySave();
    }

    private string AutoCompactStatus(string model)
    {
        var source = _appState.ModelAutoCompact.ContainsKey(model) ? "set for this model" : "from the auto_compact setting";
        return $"Auto-compaction for {model}: {(_settings.AutoCompactFor(model) ? "on" : "off")} ({source})";
    }

    private string ShowCost(string command)
    {
        var text = new StringBuilder("Tokens this session:\n");
        var blocks = new List<UI.ReportBlock>();
        var models = _sessionData.Usage.Models;
        if (models.Count == 0)
        {
            text.Append("  none yet\n");
            blocks.Add(new UI.ReportNote("Tokens this session: none yet"));
        }
        else
        {
            blocks.Add(new UI.ReportTable("Tokens this session", ["model", "requests", "input", "cached", "output"],
                models.Select(m => (IReadOnlyList<string>)[m.Key, $"{m.Value.Requests:N0}", $"{m.Value.Input:N0}", $"{m.Value.Cached:N0}", $"{m.Value.Output:N0}"]).ToList(),
                [1, 2, 3, 4]));
        }
        foreach (var (model, usage) in models)
        {
            text.Append($"  {model}: {usage.Requests} request{(usage.Requests == 1 ? "" : "s")}, input {usage.Input:N0} (cached {usage.Cached:N0}), output {usage.Output:N0}\n");
        }

        var pages = models.Keys
            .Select(id => _catalog.Find(id)?.Backend?.CostPage)
            .Where(page => page != null)
            .Distinct()
            .ToList();
        var activePage = _catalog.Find(_appState.ActiveModel)?.Backend?.CostPage;
        if (activePage != null && !pages.Contains(activePage))
        {
            pages.Insert(0, activePage);
        }
        if (pages.Count == 0)
        {
            const string local = "No cloud models used: local servers cost nothing per token.";
            blocks.Add(new UI.ReportNote(local));
            return Keep(new UI.Report(text.Append(local).ToString(), blocks));
        }

        text.Append("Cost (the provider's page, updated within a few minutes):\n");
        foreach (var page in pages)
        {
            text.Append($"  {page}\n");
        }
        blocks.Add(new UI.ReportNote("Cost (the provider's page, updated within a few minutes):\n" + string.Join("\n", pages)));
        var toOpen = activePage ?? pages[0]!;
        var opened = Browser.IsWebUrl(toOpen) && OpenUrl?.Invoke(toOpen) == true ? $"Opened {toOpen} in your browser." : "Open the address above in a browser.";
        blocks.Add(new UI.ReportNote(opened));
        return Keep(new UI.Report(text.Append(opened).ToString(), blocks));
    }

    private string TrySave()
    {
        try
        {
            SaveSettings?.Invoke();
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"\nCould not save settings.json: {e.Message}";
        }
    }

    private string ThinkingStatus(string model)
    {
        var thinking = _appState.ModelThinking.GetValueOrDefault(model);
        var enabled = thinking?.Enabled switch
        {
            true => "on",
            false => "off",
            null => "model default",
        };
        var levels = ThinkingLevels(model);
        var known = levels is null ? "" : $"\nLevels for this model: {string.Join(", ", levels)}";
        return $"Thinking for {model}: {enabled}, level: {thinking?.Level ?? "model default"}{known}";
    }

    private List<string>? ThinkingLevels(string model)
    {
        return _catalog.Find(model)?.Info?.Features.ThinkingLevels;
    }

    private string ModesHelp()
    {
        return string.Join("\n", _sessionData.SessionRiskSets.Select(s => $"    {s.SessionMode,-6} - {s.Description}"));
    }

    private string Clear(string arg)
    {
        var result = Reset(string.Empty);
        ClearScreen?.Invoke();
        return result;
    }

    private string ShowApprovals(string arg)
    {
        List<string> approvals = _sessionData.Approvals.Sorted();
        if (approvals.Count == 0)
        {
            return "Nothing is allowed for this session. Answer \"a\" at a confirm prompt to stop asking for that tool (run_shell: that exact command).";
        }
        var lines = approvals.Select((a, i) => $"    {i + 1}. {a}");
        return $"Allowed for this session, without asking:\n{string.Join("\n", lines)}\n/revoke <number|tool|all> asks again. /reset clears the list.";
    }

    private IReadOnlyList<string> BuiltInTools()
    {
        return [.. (BuiltInToolNames?.Invoke() ?? []).Where(n => n != Tools.ToolSearch.ToolName)];
    }

    private IReadOnlyList<Mcp.McpServerState> Servers()
    {
        return McpServers?.Invoke() ?? [];
    }

    private string SetTools(string command)
    {
        var parts = command.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        string action = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
        var names = parts.Skip(2).ToList();
        string? root = _sessionData.WorkspaceRoot;
        var disabled = _sessionData.DisabledTools;
        if (action is "" or "list")
        {
            return DisabledTools.Listing(disabled.Sorted(), BuiltInTools(), Servers(), root == null ? null : DisabledTools.PathIn(root));
        }
        if (action is not ("off" or "on"))
        {
            return $"Unknown /tools action '{action}'. Use off or on, or no value to list the tools.";
        }
        if (names.Count == 0)
        {
            return $"Usage: /tools {action} <name> [name ...]";
        }
        if (root == null)
        {
            return "There is no workspace. Set one with /set-workspace first.";
        }
        List<string> chosen = [];
        List<string> problems = [];
        foreach (string name in names)
        {
            if (action == "on")
            {
                if (disabled.Contains(name))
                {
                    chosen.Add(name);
                }
                else
                {
                    problems.Add($"{name} is not turned off.");
                }
                continue;
            }
            if (name.Equals(Tools.ToolSearch.ToolName, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"{name} cannot be turned off. Turn off the tools it loads instead.");
            }
            else if (KnownTool(name) is { } known)
            {
                chosen.Add(known);
            }
            else if (DisabledTools.ServerPrefix(name, Servers()) is { } server && Servers().Any(s => s.Name.Equals(server, StringComparison.OrdinalIgnoreCase)))
            {
                chosen.Add(name);
                problems.Add($"{name} is not a tool of {server} now. It stays off if {server} adds it.");
            }
            else
            {
                problems.Add($"Unknown tool: {name}. /tools lists them.");
            }
        }
        var lines = new List<string>();
        if (chosen.Count > 0)
        {
            string? saveProblem = disabled.Set(root, chosen, action == "off");
            _sessionData.ConfigGuard.Accept(DisabledTools.PathIn(root));
            lines.Add($"{(action == "off" ? "Turned off" : "Turned on")} for this workspace: {string.Join(", ", chosen)}.");
            lines.Add(saveProblem ?? $"Saved in {DisabledTools.PathIn(root)}");
        }
        lines.AddRange(problems);
        return string.Join("\n", lines);
    }

    private string? KnownTool(string name)
    {
        return BuiltInTools().Concat(Servers().SelectMany(s => s.Tools).Select(t => t.Name))
            .FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private IReadOnlyList<CompletionItem> ToolValues(string partial)
    {
        if (!partial.Contains(' '))
        {
            return [new("off", "turn tools off for this workspace", true), new("on", "turn tools on again", true)];
        }
        string start = partial[..(partial.LastIndexOf(' ') + 1)];
        if (start.StartsWith("on ", StringComparison.OrdinalIgnoreCase))
        {
            return [.. _sessionData.DisabledTools.Sorted().Select(n => new CompletionItem(start + n, "turned off"))];
        }
        if (start.StartsWith("off ", StringComparison.OrdinalIgnoreCase))
        {
            return [.. BuiltInTools().Concat(Servers().SelectMany(s => s.Tools).Select(t => t.Name))
                .Where(n => !_sessionData.DisabledTools.Contains(n))
                .Select(n => new CompletionItem(start + n, "turn off", false, start + n))];
        }
        return [];
    }

    private string SetSubAgents(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 1 || parts[1].Length == 0)
        {
            return SubAgentsStatus();
        }
        var value = parts[1];
        bool before = _userSettings.SubAgents;
        if (value.Equals("on", StringComparison.OrdinalIgnoreCase))
        {
            _userSettings.SubAgents = true;
        }
        else if (value.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            _userSettings.SubAgents = false;
        }
        else
        {
            return $"Unknown value '{value}'. Use on or off.";
        }
        if (_userSettings.SubAgents != before)
        {
            SubAgentsChanged?.Invoke();
        }
        var status = SubAgentsStatus();
        if (!_userSettings.SubAgents && RunningAgents?.Invoke() is int running && running > 0)
        {
            status += $" {running} running sub-agent(s) still finish; Alt+Shift+number stops one.";
        }
        return status + TrySave();
    }

    private string SubAgentsStatus()
    {
        return _userSettings.SubAgents
            ? "Sub-agents: on. The model may start them."
            : "Sub-agents: off. The model cannot start them.";
    }

    private string ShowAgentLog(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (AgentLog is null)
        {
            return "Sub-agents are not available.";
        }
        if (parts.Length < 2)
        {
            return AgentLog(null);
        }
        return int.TryParse(parts[1].TrimStart('#'), out int number) ? AgentLog(number) : "Usage: /agent-log [number]. /agent-log lists them.";
    }

    private string Revoke(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var target = parts.Length > 1 ? parts[1] : "";
        if (target.Length == 0)
        {
            return "Usage: /revoke <number|tool|all>. /approvals lists them.";
        }
        if (target.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            _sessionData.Approvals.Clear();
            _sessionData.ApprovedWhileUntrusted.Clear();
            return "Every tool asks again.";
        }

        List<string> removed = _sessionData.Approvals.Remove(approvals => int.TryParse(target, out int number) && number >= 1 && number <= approvals.Count
            ? [approvals[number - 1]]
            : approvals.Where(a => a == target || a.StartsWith(target + ": ", StringComparison.Ordinal)).ToList());
        if (removed.Count == 0)
        {
            return $"\"{target}\" is not in the list. /approvals lists them.";
        }
        var removedSet = removed.ToHashSet(StringComparer.Ordinal);
        _sessionData.ApprovedWhileUntrusted.Remove(keys => keys.Where(removedSet.Contains).ToList());
        return $"Asks again: {string.Join(", ", removed)}";
    }

    private string Reset(string arg)
    {
        ResetContext?.Invoke();
        return "Context cleared.";
    }

    private string Exit(string arg)
    {
        _sessionData.RequestQuit();
        return "Bye.";
    }

    private string RestartSession(string arg)
    {
        if (RunningAgents?.Invoke() is int running && running > 0)
        {
            return "Wait until the sub-agents finish, then /restart.";
        }
        string notSaved = _userSettings.Private ? " This conversation is not saved (private is on), so solv starts with an empty one." : _userSettings.SaveSessions ? "" : " This conversation is not saved (save_sessions is off), so solv starts with an empty one.";
        if (RestartOverride != null)
        {
            return RestartOverride() is { } refusal ? refusal : "Restarting solv…" + notSaved;
        }
        RestartRequested = true;
        _sessionData.RequestQuit();
        return "Restarting solv…" + notSaved;
    }

    private const int MaxListedSessions = 20;

    private string Resume(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (_sessionData.History is not { } store)
        {
            return "Sessions are not saved in this run.";
        }
        if (parts.Length == 1)
        {
            var sessions = ListSessions(store);
            return sessions.Count == 0
                ? "No saved sessions yet."
                : $"Saved sessions, most recent first (* = this one):\n{SessionList(sessions.Take(MaxListedSessions).ToList(), withWorkspace: false)}\n/resume <number|id> switches to one.";
        }

        var target = parts[1];
        SessionRecord? record = SessionByNumberOrId(store, target);
        if (record is null)
        {
            return $"No saved session matches \"{target}\". /resume lists them.";
        }
        return SwitchTo(record);
    }

    private string Continue(string command)
    {
        if (_sessionData.History is not { } store)
        {
            return "Sessions are not saved in this run.";
        }
        var record = store.List().FirstOrDefault(r => r.Id != _sessionData.SessionId);
        return record is null ? "No other saved session." : SwitchTo(record);
    }

    private List<string> _listedSessionIds = [];

    private List<SessionRecord> ListSessions(SessionStore store)
    {
        var sessions = store.List();
        _listedSessionIds = [.. sessions.Take(MaxListedSessions).Select(s => s.Id)];
        return sessions;
    }

    private SessionRecord? SessionByNumberOrId(SessionStore store, string target)
    {
        bool leadingZero = target.Length > 1 && target[0] == '0';
        if (leadingZero || !int.TryParse(target, out int number) || target.Length >= SessionStore.IdLength)
        {
            return store.Find(target);
        }
        if (_listedSessionIds.Count == 0)
        {
            var list = store.List();
            if (number >= 1 && number <= list.Count)
            {
                return list[number - 1];
            }
            return store.Find(target);
        }
        if (number >= 1 && number <= _listedSessionIds.Count)
        {
            return store.Find(_listedSessionIds[number - 1]);
        }
        return store.Find(target);
    }

    private string DeleteSession(string command)
    {
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (_sessionData.History is not { } store)
        {
            return "Sessions are not saved in this run.";
        }
        if (parts.Length == 1)
        {
            var sessions = ListSessions(store);
            return sessions.Count == 0
                ? "No saved sessions."
                : $"Saved sessions, most recent first (* = this one):\n{SessionList(sessions.Take(MaxListedSessions).ToList(), withWorkspace: false)}\n/delete-session <number|id> deletes one.";
        }

        var target = parts[1];
        SessionRecord? record = SessionByNumberOrId(store, target);
        if (record is null)
        {
            return $"No saved session matches \"{target}\". /delete-session lists them.";
        }
        if (record.Id == _sessionData.SessionId)
        {
            return $"Session {record.Id} is the open one. Start a new conversation with /clear, then delete it.";
        }
        return store.Delete(record.Id) is { } error
            ? $"Could not delete session {record.Id}: {error}"
            : $"Deleted session {record.Id} ({record.Title ?? SessionHandler.FallbackTitle(record.Messages)}).";
    }

    private string StartLoop(string command)
    {
        var scheduler = _sessionData.Scheduler;
        var parts = command.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1)
        {
            return scheduler.Loop switch
            {
                { Interval: { } period } loop => $"Loop: every {Scheduler.Format(period)}, next at {loop.Next:HH:mm:ss}: {loop.Prompt}. /loop stop ends it.",
                { } loop => $"Loop: the model picks each delay{(scheduler.PendingWakeup is { } w ? $", next at {w.Due:HH:mm:ss}" : "")}: {loop.Prompt}. /loop stop ends it.",
                null => "No loop runs. /loop [interval] <prompt> starts one."
            };
        }

        var text = parts[1];
        if (text.Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            return scheduler.StopLoop() ? "Loop stopped." : "No loop runs.";
        }

        var words = text.Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        TimeSpan? interval = Scheduler.ParseInterval(words[0]);
        string prompt = interval != null ? (words.Length > 1 ? words[1] : "") : text;
        if (prompt.Length == 0)
        {
            return "Give a prompt after the interval, for example: /loop 10m check the build.";
        }
        if (interval is { } every && every < Scheduler.MinDelay)
        {
            interval = Scheduler.MinDelay;
        }
        string loopPrefix = $"/{Commands.Loop}";
        if (prompt.Equals(loopPrefix, StringComparison.OrdinalIgnoreCase)
            || (prompt.StartsWith(loopPrefix, StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(prompt[loopPrefix.Length])))
        {
            return "A loop cannot start another loop.";
        }

        scheduler.StartLoop(interval, prompt);
        scheduler.SetWakeup(TimeSpan.Zero, prompt, interval is { } set ? $"/loop every {Scheduler.Format(set)}" : "/loop", isLoop: interval == null);
        var mode = _sessionData.GetCurrentSessionRiskSet!.SessionMode;
        string warning = mode is SessionMode.Auto or SessionMode.Full ? $" Careful: in {mode} mode each run acts without asking." : "";
        string how = interval is { } shown ? $"now and then every {Scheduler.Format(shown)}" : "now; the model picks when to run it again";
        string noWake = CanWake?.Invoke() == false ? " This window cannot wake on its own: after the first run, each run waits for your next message." : "";
        return $"Loop started: runs {how}, while solv stays open. /loop stop ends it.{warning}{noWake}";
    }

    private string SaveDefaults(string command)
    {
        var mode = _sessionData.GetCurrentSessionRiskSet!.SessionMode;
        string modeText;
        if (mode == SessionMode.Full)
        {
            modeText = $"Session mode not saved: Full is never a default (default_session_mode stays {_userSettings.DefaultSessionMode}).";
        }
        else
        {
            _userSettings.DefaultSessionMode = mode.ToString();
            modeText = $"Session mode: {mode}.";
        }
        string modelText = _appState.ActiveModel is { } model ? $"Model: {model}." : "No model is selected.";
        return $"Saved for the next start. {modelText} {modeText}" + TrySave();
    }

    private string SwitchTo(SessionRecord record)
    {
        if (record.Id == _sessionData.SessionId)
        {
            return $"Session {record.Id} is already open.";
        }
        return ResumeSession?.Invoke(record) ?? "Resuming is not available here.";
    }

    private string ConsoleResume(string id)
    {
        if (_sessionData.History is not { } store)
        {
            Environment.ExitCode = 1;
            return "Sessions are not saved in this run.";
        }
        if (id.Length == 0)
        {
            var sessions = ListSessions(store);
            return sessions.Count == 0
                ? $"No saved sessions in {store.Folder}."
                : $"Saved sessions, most recent first:\n{SessionList(sessions, withWorkspace: true)}\nContinue one with: solv {Arguments.Resume} <id>";
        }
        if (store.Find(id) is not { } record)
        {
            Environment.ExitCode = 1;
            return $"No saved session matches \"{id}\". Run solv {Arguments.Resume} to list them.";
        }
        _sessionData.PendingResume = record;
        return string.Empty;
    }

    private string ConsoleContinue(string arg)
    {
        if (_sessionData.History?.List().FirstOrDefault() is not { } record)
        {
            Environment.ExitCode = 1;
            return "No saved sessions to continue.";
        }
        _sessionData.PendingResume = record;
        return string.Empty;
    }

    private string SessionList(List<SessionRecord> sessions, bool withWorkspace)
    {
        var lines = sessions.Select((r, i) =>
        {
            string mark = r.Id == _sessionData.SessionId ? "*" : " ";
            string line = $" {mark}{i + 1,3}. {r.Id}  {r.Updated.ToLocalTime():yyyy-MM-dd HH:mm}  {r.Messages.Count,4} msgs  {r.Model ?? "?"}  {r.Title ?? SessionHandler.FallbackTitle(r.Messages)}";
            return withWorkspace ? $"{line}\n        {r.Workspace}" : line;
        });
        return string.Join("\n", lines);
    }

    private IReadOnlyList<CompletionItem> SessionValues()
    {
        return _sessionData.History?.List().Take(MaxListedSessions)
            .Select(r => new CompletionItem(r.Id, $"{r.Updated.ToLocalTime():MM-dd HH:mm} {r.Title ?? SessionHandler.FallbackTitle(r.Messages)}"))
            .ToList() ?? [];
    }

    private string ShowHelp(string command)
    {
        var text = "Available commands:\n" + string.Join("\n", _commandsDict.Values.Select(c => c.Help));
        var rows = _commandsDict.Values.Select(c => HelpRow(c.Help)).ToList();
        return Keep(new UI.Report(text, [new UI.ReportTable("Available commands", ["command", "what it does"], rows, [], CodeFirstColumn: true)]));
    }

    public static IReadOnlyList<string> HelpRow(string help)
    {
        var lines = help.Split('\n');
        int dash = lines[0].IndexOf(" - ", StringComparison.Ordinal);
        string usage = dash < 0 ? lines[0] : lines[0][..dash];
        string first = dash < 0 ? "" : lines[0][(dash + 3)..];
        var rest = lines.Skip(1).Select(line => string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        return [usage.Trim(), string.Join("\n", rest.Prepend(first.Trim()).Where(l => l.Length > 0))];
    }

    private string ConsolesShowHelp(string arg)
    {
        if (arg == AllCategories)
        {
            return string.Join("\n\n", _helpCategories.Select(c => CategoryHelp(c.Name, c.Description)).Prepend(GeneralHelp()));
        }
        if (_helpCategories.FirstOrDefault(c => c.Name == arg) is { Name: not null } category)
        {
            return CategoryHelp(category.Name, category.Description);
        }
        if (_helpCategories.Count == 0)
        {
            return GeneralHelp();
        }
        var categories = _helpCategories.Select(c => $"  {c.Name} - {c.Description}");
        return $"{GeneralHelp()}\n\nMore arguments by category ({Arguments.Help} <category>, or {Arguments.Help} {AllCategories}):\n{string.Join("\n", categories)}";
    }

    private string GeneralHelp()
    {
        return "Usage: solv [arguments]\n" + string.Join("\n", _argsDict.Where(a => !_argCategories.ContainsKey(a.Key)).Select(a => a.Value.Help));
    }

    private string CategoryHelp(string name, string description)
    {
        return $"{name}: {description}\n" + string.Join("\n", _argsDict.Where(a => _argCategories.GetValueOrDefault(a.Key) == name).Select(a => a.Value.Help));
    }

    private string ConsoleSetWorkspace(string dir)
    {
        if (!Directory.Exists(dir))
        {
            Environment.ExitCode = 1;
            return $"Workspace {dir} does not exist!";
        }

        _sessionData.WorkspaceRoot = dir;
        return $"Workspace set to {dir}";
    }

    private string SelectModel(string command)
    {
        if (command.Equals(Commands.ModelSelect, StringComparison.OrdinalIgnoreCase))
        {
            string status;
            if (string.IsNullOrEmpty(_appState.ActiveModel))
            {
                status = "No models selected.";
            }
            else
            {
                status = _catalog.Find(_appState.ActiveModel) is null
                    ? $"No models selected (the saved model {_appState.ActiveModel} is not available now)."
                    : $"Current model selected is {_appState.ActiveModel}.";
            }
            return $"{ListModels().TrimEnd()}\n{status}";
        }

        var value = command.Split(' ', 2)[1].Trim();
        if (SettingsArguments(value, ModelSettingsCommand.SetCommand) is { } setText)
        {
            return ChangeModelSettings(ModelSettingsCommand.Set(_userSettings.UserModels, _appState.ActiveModel, IsOnServer, setText));
        }
        if (SettingsArguments(value, ModelSettingsCommand.UnsetCommand) is { } unsetText)
        {
            return ChangeModelSettings(ModelSettingsCommand.Unset(_userSettings.UserModels, _appState.ActiveModel, IsOnServer, unsetText));
        }

        var model = ResolveModel(value);
        if (model is null)
        {
            return "Invalid model...";
        }
        if (RunningAgents?.Invoke() is int running && running > 0)
        {
            PendingModel = model == _appState.ActiveModel ? null : model;
            return PendingModel == null
                ? $"The model stays {model}."
                : WaitsForAgents(running, _appState.ActiveModel, model);
        }
        PendingModel = null;
        _appState.ActiveModel = model;
        return $"Default model set to {model}" + TrySave();
    }

    private static string? SettingsArguments(string value, string subcommand)
    {
        if (value.Equals(subcommand, StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        return value.StartsWith(subcommand + " ", StringComparison.OrdinalIgnoreCase) ? value[(subcommand.Length + 1)..] : null;
    }

    private bool IsOnServer(string id)
    {
        return _catalog.Find(id) is { Backend: not null, Info: not null };
    }

    private string ChangeModelSettings((bool Changed, string Message) result)
    {
        if (!result.Changed)
        {
            return result.Message;
        }
        _catalog.RefreshUserModels();
        ModelSettingsChanged?.Invoke();
        return result.Message + TrySave();
    }

    public string? HoldModelForAgents(string? previous)
    {
        if (RunningAgents?.Invoke() is not (int running and > 0) || _appState.ActiveModel is not { } picked || picked == previous)
        {
            return null;
        }
        _appState.ActiveModel = previous;
        PendingModel = picked;
        return WaitsForAgents(running, previous, picked) + TrySave();
    }

    private static string WaitsForAgents(int running, string? current, string model)
    {
        return $"{running} sub-agent(s) still run on {current}. The model changes to {model} when they finish.";
    }

    public string? ApplyPendingModel()
    {
        if (PendingModel is not { } model)
        {
            return null;
        }
        PendingModel = null;
        _appState.ActiveModel = model;
        return $"The sub-agents finished. Default model set to {model}" + TrySave();
    }

    private string? ResolveModel(string value)
    {
        var ids = _catalog.Models.Select(m => m.Id).ToList();
        if (int.TryParse(value, out var n))
        {
            return n >= 1 && n <= ids.Count ? ids[n - 1] : null;
        }
        return ids.Contains(value) ? value : null;
    }

    private string ListModels()
    {
        string modelText = "";
        var models = _catalog.Models;
        if (models.Count == 0)
        {
            return "No models available.";
        }
        string? group = null;
        for (int i = 0; i < models.Count; i++)
        {
            var backend = models[i].Backend;
            var label = backend?.Label ?? "From settings (user_models)";
            if (label != group)
            {
                modelText += $"{label}\n";
                group = label;
            }
            var endpoint = backend is null ? $"  [{models[i].UserModel?.Endpoint}]" : "";
            modelText += $"  {i + 1}. {models[i].Id}{endpoint}\n";
        }
        return $"Models Available:\n{modelText}";
    }
}
