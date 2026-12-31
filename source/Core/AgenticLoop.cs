using SolventiusHarness.Backend;
using SolventiusHarness.Logger;
using SolventiusHarness.Mcp;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public class AgenticLoop
{
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

    private readonly ChatRequest _chatRequest = new();
    private readonly HarnessSettings _settings;
    private readonly SessionData _sessionData;
    private readonly List<ITool> _toolsRegistry;
    private readonly IUserInterface _ui;
    private readonly ILogger _log;
    private readonly CommandHandler _commandHandler;
    private readonly UserSettings _userSettings;
    private readonly List<string> _savedOutputs = [];
    private readonly AppState _appState;
    private readonly ModelCatalog _catalog;
    private readonly HttpClient _toolHttpClient;
    private readonly SessionHandler _session;
    private readonly SystemPrompt _systemPrompt;
    private readonly Classifier _classifier;
    private readonly BackgroundAgents _agents;
    private readonly TurnMeter _meter = new();
    private readonly Reporter _report;
    private readonly ShellChecks _shellChecks;
    private readonly ToolApproval _approval;
    private readonly ToolRunner _runner;
    private readonly ModelSession _models;
    private readonly TurnImages _images;
    private readonly TurnHistory _turn;
    private readonly Compaction _compaction;
    private readonly ModelSender _sender;
    private readonly BtwAnswerer _btw;
    private readonly UserShell _userShell;
    private readonly SubAgentLauncher _launcher;
    private readonly RepeatGuard _repeats = new();
    private readonly OutputRepeatGuard _outputRepeats = new();
    private readonly McpManager? _mcp;
    private int _mcpVersion = -1;
    private bool _toolsRestricted;
    private int _disabledVersion = -1;
    private bool _memoryEnabled;
    private List<TurnMetrics>? _headlessMetrics;
    private bool _lastTurnDone;
    private bool _stepLimitHit;
    private bool _endedCutOff;
    private static readonly TimeSpan AgentPoll = TimeSpan.FromSeconds(1);
    public const int MaxCutOffContinues = 3;
    public const string HeadlessCutOffNote = "[harness] Your previous answer was cut off by the token limit before it was complete. Continue the task from where it stopped. Think in fewer words.";

    private int MaxSteps => _sessionData.Headless?.MaxSteps ?? Filters.MaxAgenticTurns;

    private ContextHandler? _contextHandler;
    private ToolContext? _toolContext;
    private bool _shouldCompactContext;
    private string? _compactFocus;
    private string? _userRequest;

    public Task? TitleTask => _session.TitleTask;

    public AgenticLoop(HarnessSettings settings,
        SessionData sessionData,
        List<ITool> toolsRegistry,
        IUserInterface ui,
        ILogger logger,
        CommandHandler commandHandler,
        ModelCatalog? catalog = null,
        McpManager? mcp = null)
    {
        _mcp = mcp;
        _settings = settings;
        _userSettings = settings.UserSettings;
        _appState = settings.AppState;
        _sessionData = sessionData;
        _toolsRegistry = toolsRegistry;
        _ui = ui;
        _log = logger;
        _commandHandler = commandHandler;
        _catalog = catalog ?? new ModelCatalog(settings);
        _toolHttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(settings.UserSettings.RequestTimeout) };
        _session = new SessionHandler(sessionData, _chatRequest, ui, _userSettings, logger);
        _systemPrompt = new SystemPrompt(_userSettings, sessionData, ui) { SubAgentLimit = toolsRegistry.Any(t => t is SpawnAgent) ? SubAgent.MaxPerTurn : 0, UseMemory = toolsRegistry.Any(t => t is Memory) };
        _classifier = new Classifier(_catalog, _userSettings, sessionData.Usage, logger);
        _agents = new BackgroundAgents(_ui, _classifier, sessionData.QuitToken);
        _report = new Reporter(ui, logger);
        _shellChecks = new ShellChecks(_classifier, sessionData, ui, logger, _meter);
        _approval = new ToolApproval(sessionData, ui, (command, ct) => _shellChecks.ClassifyAsync(command, CurrentCheckTarget(), ct));
        _runner = new ToolRunner(logger);
        _models = new ModelSession(settings, _catalog, ui, logger) { InUse = () => _agents.Running > 0 };
        _images = new TurnImages(sessionData, _appState, ui);
        _turn = new TurnHistory(_chatRequest, sessionData, _images, ui);
        _compaction = new Compaction(_chatRequest, _turn, () => _contextHandler, ui, _report, ShowContextEstimate) { OnCompacted = HandleCompacted };
        _sender = new ModelSender(_chatRequest, _models, settings, sessionData.Usage, _turn, _meter, _compaction, () => _contextHandler, ui, _report);
        _btw = new BtwAnswerer(_chatRequest, _models, _appState, sessionData.Usage, () => _contextHandler, ui, _report) { UseParallelToolCalls = _sender.UseParallelToolCalls };
        _userShell = new UserShell(settings, sessionData, _toolHttpClient, _turn, ui);
        _launcher = new SubAgentLauncher(settings, sessionData, _catalog, _models, ui, logger, _classifier, _agents, _approval, _runner, _shellChecks, toolsRegistry, _toolHttpClient);
        Initialize();
    }

    private readonly ToolSearch _toolSearch = new();
    private bool _wakeupToolShown;
    private const int ContextUseWarnPercent = 70;
    private bool ConversationStarted => _chatRequest.Messages is { Count: > 1 };

    private void Initialize()
    {
        _sessionData.SessionModeChanged = mode =>
        {
            _turn.ModeNote = $"[harness] Session mode changed to {mode}: {_sessionData.GetCurrentSessionRiskSet?.ModelText}.";
            ModeNotices.Show(mode, _ui);
        };

        if (_classifier.UsesOldKey)
        {
            _ui.ShowWarning("shell_judge_model in settings.json is now called classifier_model. The old name still works; rename it.");
        }

        _commandHandler.CompactContext += focus =>
        {
            _shouldCompactContext = true;
            _compactFocus = focus;
        };
        _commandHandler.ShowContext = () => _contextHandler == null ? new Report("No model is set.", [])
            : _models.DetailsPending ? new Report("The model details are not known yet. They update with your first message.", [])
            : _contextHandler.DescribeReport(_compaction.Used);
        _commandHandler.ClearScreen = ClearScreen;
        _ui.StopAgent = number => _agents.Stop(number);
        _ui.OpenAgentLog = number => Task.Run(() =>
        {
            if (!_agents.TryOpenLog(number, out string message))
            {
                _report.Info(message);
            }
        });
        _commandHandler.AgentLog = number =>
        {
            if (number is not { } n)
            {
                return _agents.DescribeLogs();
            }
            _agents.TryOpenLog(n, out string message);
            return message;
        };
        _commandHandler.RunningAgents = () => _agents.Running;
        _commandHandler.CanWake = () => _ui.CanWake;
        _commandHandler.AgentResultsWaiting = () => _agents.HasResults;
        _commandHandler.AgentLogs = () => _agents.Logs;
        _commandHandler.DismissAgentLog = number => _agents.Dismiss(number);
        _commandHandler.SubAgentsChanged = () =>
        {
            if (!ConversationStarted)
            {
                RefreshTools();
                _chatRequest.Messages![0].Content = _systemPrompt.Build();
                return;
            }
            if (_userSettings.SubAgents && _toolsRegistry.FirstOrDefault(t => t is SpawnAgent) is { } spawn && !_sessionData.ToolRemoved(spawn) && AppendMissingTools([spawn]))
            {
                _ui.ShowInfo("Added spawn_agent to the tool list. The next request reads the whole prompt again (no cache).");
            }
            _turn.SubAgentsNote = _userSettings.SubAgents
                ? "[harness] Sub-agents are now on: you may use spawn_agent."
                : "[harness] Sub-agents are now off: do not call spawn_agent.";
        };
        _commandHandler.ModelSettingsChanged = () => _models.Reload();
        _commandHandler.ResetContext = () => ResetContext();
        _commandHandler.ExportSession = fileName => _session.Export(fileName);
        _commandHandler.ResumeSession = record =>
        {
            string resumed = LoadSession(record);
            ClearScreen();
            _session.Replay();
            return resumed;
        };
        if (_catalog.Models.Count != 0)
        {
            return;
        }

        _report.Error(Error.NoModelsAvailable.Message);
    }

    private ShellCheckTarget CurrentCheckTarget()
    {
        return new ShellCheckTarget(_models.Http, _models.Inference, _chatRequest.Model, _userRequest);
    }

    private MainModel? CurrentMainModel()
    {
        return _models.Active is { } active && _models.Http is { } http
            ? new MainModel(active, http, _models.Inference, _models.ContextSize, _models.Thinking, _userRequest)
            : null;
    }

    private void ResetContext(bool resumed = false)
    {
        _systemPrompt.UseHandoff = !resumed;
        _session.NewIfSaved();
        _compaction.Reset();
        _turn.Reset();
        _userRequest = null;
        _sessionData.Approvals.Clear();
        _sessionData.ClearUntrusted();
        _sessionData.SubAgentsPreApproved = false;
        _agents.StopAll();
        _sessionData.Skills.Reload(_sessionData).ForEach(_ui.ShowWarning);
        if (_sessionData.WorkspaceRoot is { } root)
        {
            foreach (string line in WorkspaceIgnores.For(root, _sessionData.AppFolder).Blocked.Unusable)
            {
                _ui.ShowWarning($"A line in .solv/.ignore is not a valid pattern and blocks nothing: {line}");
            }
        }
        _chatRequest.Messages = [new Message { Role = Role.System, Content = _systemPrompt.Build() }];
        _systemPrompt.CheckHandoff();
        _sessionData.DeferredTools.Clear();
        if (_sessionData.DisabledTools.Load(_sessionData.WorkspaceRoot) is { } toolsProblem)
        {
            _ui.ShowWarning(toolsProblem);
        }
        _sessionData.Scheduler.Clear();
        _wakeupToolShown = false;
        RefreshTools();
        ShowContextEstimate();
    }

    private IReadOnlyList<ITool> CurrentTools => [.. AllowedBuiltIn, .. AllowedMcp, _toolSearch];

    private IReadOnlyList<ITool> AllowedBuiltIn => [.. _toolsRegistry.Where(t => t is not ToolSearch && !_sessionData.ToolRemoved(t) && (t is not Memory || _userSettings.Memory))];

    private IReadOnlyList<ITool> AllowedMcp => [.. (_mcp?.Tools ?? []).Where(t => !_sessionData.ToolRemoved(t))];

    private void SyncModeTools()
    {
        bool restrictedChanged = _sessionData.IsRestricted != _toolsRestricted;
        bool disabledChanged = _sessionData.DisabledTools.Version != _disabledVersion;
        bool memoryChanged = _userSettings.Memory != _memoryEnabled;
        if (!restrictedChanged && !disabledChanged && !memoryChanged)
        {
            return;
        }
        if (!ConversationStarted)
        {
            RefreshTools();
            if (memoryChanged)
            {
                _chatRequest.Messages![0].Content = _systemPrompt.Build();
            }
            return;
        }
        _toolsRestricted = _sessionData.IsRestricted;
        _disabledVersion = _sessionData.DisabledTools.Version;
        _memoryEnabled = _userSettings.Memory;
        if (disabledChanged)
        {
            var disabled = _sessionData.DisabledTools.Sorted();
            _turn.ToolsNote = disabled.Count > 0
                ? $"[harness] Disabled tools for this workspace: {string.Join(", ", disabled)}. Do not call them."
                : "[harness] All workspace tools are enabled again.";
        }
        if (memoryChanged)
        {
            _turn.MemoryNote = _userSettings.Memory
                ? "[harness] Memory is now on: you may use memory."
                : "[harness] Memory is now off: do not call memory.";
        }
        IReadOnlyList<ITool> deferredNow = ToolSearch.Deferred(AllowedBuiltIn, AllowedMcp, _appState.ActiveModelConfig?.DeferToolsAbove ?? _userSettings.DeferToolsAbove);
        var currentCandidates = _sessionData.DeferredTools.Candidates.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        bool needsDeferredRefresh = deferredNow.Any(t => !currentCandidates.Contains(t.Name));
        var existing = (_chatRequest.Tools ?? []).Select(t => t.Function?.Name).Where(n => n != null).ToHashSet(StringComparer.Ordinal);
        bool missingActive = VisibleNonDeferredTools(deferredNow).Any(t => !existing.Contains(t.Name));
        if ((needsDeferredRefresh || missingActive) && RefreshTools())
        {
            _ui.ShowInfo("Tools were added to the request. The next request reads the whole prompt again (no cache).");
        }
    }

    private void SyncMcpTools()
    {
        if (_mcp is null)
        {
            return;
        }
        foreach (string notice in _mcp.TakeNotices())
        {
            _ui.ShowInfo(notice);
        }
        if (_mcp.Version != _mcpVersion)
        {
            bool started = ConversationStarted;
            if (RefreshTools() && started)
            {
                _ui.ShowInfo("MCP tools changed. The next request reads the whole prompt again (no cache).");
            }
        }
    }

    private void SyncScheduleTool()
    {
        bool dynamicLoop = _sessionData.Scheduler.Loop is { Interval: null };
        if (dynamicLoop && !_wakeupToolShown)
        {
            _wakeupToolShown = true;
            if (!ConversationStarted)
            {
                RefreshTools();
            }
            else if (_toolsRegistry.FirstOrDefault(t => t is ScheduleWakeup) is { } wakeup && !_sessionData.ToolRemoved(wakeup) && AppendMissingTools([wakeup]))
            {
                _ui.ShowInfo("Added schedule_wakeup to the tool list. The next request reads the whole prompt again (no cache).");
            }
        }
    }

    private List<ITool> VisibleNonDeferredTools(IReadOnlyList<ITool>? deferred = null)
    {
        var deferredSet = deferred ?? _sessionData.DeferredTools.Candidates;
        var list = new List<ITool>();
        foreach (ITool tool in CurrentTools)
        {
            if (tool is ToolSearch || deferredSet.Contains(tool))
            {
                continue;
            }
            if (!IsToolActive(tool))
            {
                continue;
            }
            list.Add(tool);
        }
        return list;
    }

    private bool IsToolActive(ITool tool)
    {
        if (tool is ScheduleWakeup && !_wakeupToolShown)
        {
            return false;
        }
        if (tool is UseSkill && _sessionData.Skills.All.Count == 0)
        {
            return false;
        }
        if (tool is WebSearch && !WebSearch.IsConfigured(_settings))
        {
            return false;
        }
        if (tool is SpawnAgent && !_userSettings.SubAgents)
        {
            return false;
        }
        if (tool is Memory && !_userSettings.Memory)
        {
            return false;
        }
        if (tool is GenerateImage && !GenerateImage.IsAvailable(_settings, _catalog))
        {
            return false;
        }
        return true;
    }

    private bool AppendMissingTools(IEnumerable<ITool> tools)
    {
        _chatRequest.Tools ??= [];
        var existing = _chatRequest.Tools.Select(t => t.Function?.Name).Where(n => n != null).ToHashSet(StringComparer.Ordinal);
        bool added = false;
        foreach (ITool tool in tools)
        {
            if (existing.Add(tool.Name))
            {
                _chatRequest.Tools.Add(new Tool { Type = tool.Definition.Type, Function = tool.Definition.Function });
                added = true;
            }
        }
        return added;
    }

    private static Dictionary<string, ITool> ToolMap(IEnumerable<ITool> tools)
    {
        var map = new Dictionary<string, ITool>(StringComparer.Ordinal);
        foreach (ITool tool in tools)
        {
            map.TryAdd(tool.Name, tool);
        }
        return map;
    }

    private void HandleCompacted(CompactOutcome outcome)
    {
        if (outcome.Summarized && !outcome.InTurn)
        {
            _systemPrompt.UseHandoff = false;
            _chatRequest.Messages![0].Content = _systemPrompt.Build();
            _wakeupToolShown = _sessionData.Scheduler.Loop is { Interval: null };
            RefreshTools();
            return;
        }
        if (HasStaleTools())
        {
            _wakeupToolShown = _sessionData.Scheduler.Loop is { Interval: null };
            RefreshTools();
        }
    }

    private bool HasStaleTools()
    {
        var active = CurrentTools.Where(t => t is ToolSearch || IsToolActive(t)).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        bool dynamicLoop = _sessionData.Scheduler.Loop is { Interval: null };
        if (!dynamicLoop)
        {
            active.Remove("schedule_wakeup");
        }
        return (_chatRequest.Tools ?? []).Any(t => t.Function?.Name is { } name && !active.Contains(name));
    }
    private static string ToolSignature(List<Tool>? tools)
    {
        if (tools is null)
        {
            return "";
        }
        return string.Join('\n', tools.Select(t => $"{t.Function?.Name}\0{t.Function?.Description}\0{t.Function?.Parameters?.ToJsonString()}"));
    }

    private bool RefreshTools()
    {
        string before = ToolSignature(_chatRequest.Tools);
        var next = new List<Tool>();
        _mcpVersion = _mcp?.Version ?? -1;
        _toolsRestricted = _sessionData.IsRestricted;
        _disabledVersion = _sessionData.DisabledTools.Version;
        _memoryEnabled = _userSettings.Memory;
        var deferredTools = _sessionData.DeferredTools;
        deferredTools.TakeChanged();
        IReadOnlyList<ITool> deferred = ToolSearch.Deferred(AllowedBuiltIn, AllowedMcp, _appState.ActiveModelConfig?.DeferToolsAbove ?? _userSettings.DeferToolsAbove);
        deferredTools.Candidates = deferred;
        foreach (ITool tool in CurrentTools)
        {
            if (tool is ToolSearch || deferred.Contains(tool))
            {
                continue;
            }
            if (!IsToolActive(tool))
            {
                continue;
            }
            next.Add(new Tool { Type = tool.Definition.Type, Function = tool.Definition.Function });
        }
        if (deferred.Count > 0)
        {
            var search = ToolSearch.DefinitionFor(deferred);
            next.Add(new Tool { Type = search.Type, Function = search.Function });
            var deferredByName = ToolMap(deferred);
            foreach (string name in deferredTools.LoadedOrder)
            {
                if (deferredByName.TryGetValue(name, out var tool) && IsToolActive(tool))
                {
                    next.Add(new Tool { Type = tool.Definition.Type, Function = tool.Definition.Function });
                }
            }
        }
        _chatRequest.Tools = next;
        return ToolSignature(_chatRequest.Tools) != before;
    }

    private void ClearScreen()
    {
        var model = _catalog.Find(_appState.ActiveModel);
        _ui.ClearScreen();
        _ui.ShowWelcome(model?.Id, model?.Endpoint, _sessionData.WorkspaceRoot, _sessionData.GetCurrentSessionRiskSet!.SessionMode, _models.WelcomeContext);
        ShowDisabledTools();
    }

    private void ShowDisabledTools()
    {
        var builtIn = _toolsRegistry.Where(t => t is not ToolSearch).Select(t => t.Name).ToList();
        foreach (string line in DisabledTools.StartLines(_sessionData.DisabledTools.Sorted(), builtIn, _mcp?.Servers ?? []))
        {
            _ui.ShowInfo(line);
        }
    }

    private void ShowContextEstimate()
    {
        if (_contextHandler != null)
        {
            _ui.ShowContext(_contextHandler.EstimateUsed(), _models.DetailsPending ? 0 : _models.ContextSize);
        }
    }

    private async Task<bool> SetModelConfigAsync(CatalogModel model, CancellationToken ct, bool loaded = false)
    {
        if (!await _models.ApplyAsync(model, _chatRequest.Messages, ct, loaded))
        {
            return false;
        }
        if (!loaded)
        {
            _compaction.Reset();
        }

        _toolContext = new ToolContext(_settings, _sessionData, _toolHttpClient, _ui) { Catalog = _catalog, SavedOutputs = _savedOutputs, RunSubAgent = (request, token) => _launcher.RunAsync(request, CurrentMainModel(), token) };
        _chatRequest.Model = model.Id;
        _chatRequest.MaxTokens = _appState.ActiveModelConfig?.MaxTokens;
        _systemPrompt.SetContextSize(_models.ContextSize);

        _contextHandler = new ContextHandler(_settings, _chatRequest, _ui, _models.Inference, _models.Http!, _sessionData.Usage, _log)
        {
            HistoryRewritten = _sessionData.Skills.ClearLoaded,
            TurnStart = () => _turn.Start
        };
        int effectiveCompactAt = _appState.ActiveModelConfig?.CompactAt > 0 ? _appState.ActiveModelConfig.CompactAt : _userSettings.CompactAt;
        if (!_models.LoadPending && effectiveCompactAt > _contextHandler.Budget())
        {
            _ui.ShowWarning(Warning.CompactAtAboveBudget(model.Id, effectiveCompactAt, _contextHandler.Budget()).Message);
        }
        return true;
    }

    public async Task<string> ExecuteLoop(CancellationToken loopToken)
    {
        await StartSessionAsync(loopToken);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(loopToken, _sessionData.QuitToken);
        while (true)
        {
            if (stop.IsCancellationRequested)
            {
                return await EndSessionAsync();
            }
            string? message;
            bool agentsDone;
            bool fromTool;
            try
            {
                (message, agentsDone, fromTool) = await ReadOrAgentResultAsync(stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return await EndSessionAsync();
            }
            if (message == null && !agentsDone)
            {
                return await EndSessionAsync();
            }
            try
            {
                if (agentsDone)
                {
                    await RunAgentResultTurnAsync(stop.Token);
                }
                else if (!string.IsNullOrWhiteSpace(message))
                {
                    await HandleMessageAsync(message!, stop.Token, fromTool);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !stop.IsCancellationRequested)
            {
                RecoverFromCrash(e);
            }
        }
    }

    public async Task<HeadlessTurns> RunHeadlessAsync(string prompt, HeadlessBudget budget)
    {
        List<TurnMetrics> metrics = [];
        _headlessMetrics = metrics;
        bool crashed = false;
        try
        {
            await StartSessionAsync(budget.Token);
            budget.Resume();
            await HandleMessageAsync(prompt, budget.Token);
            budget.Pause();
            while (!budget.IsOver && (_agents.Running > 0 || _agents.HasResults))
            {
                if (!_agents.HasResults)
                {
                    await Task.WhenAny(_agents.WaitForResultAsync(budget.Token), Task.Delay(AgentPoll, budget.Token));
                    continue;
                }
                budget.Resume();
                await RunAgentResultTurnAsync(budget.Token);
                budget.Pause();
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !budget.IsOver)
        {
            crashed = true;
            RecoverFromCrash(e);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            budget.Pause();
        }
        await EndSessionAsync();
        string? answer = _chatRequest.Messages?.LastOrDefault(m => m.Role == Role.Assistant && !string.IsNullOrWhiteSpace(m.Content))?.Content;
        return new HeadlessTurns(answer, _lastTurnDone && !crashed, _stepLimitHit, metrics, _endedCutOff);
    }

    private void RecoverFromCrash(Exception e)
    {
        _report.Error($"Unexpected error: {e.Message}. The turn so far is kept; you can continue.", e);
        try
        {
            _turn.KeepAfterError();
            _session.Save(_appState.ActiveModel);
        }
        catch (Exception again)
        {
            _log.LogException(again);
        }
    }

    private async Task HandleMessageAsync(string message, CancellationToken loopToken, bool fromTool = false)
    {
        SyncMcpTools();
        SyncScheduleTool();
        SyncModeTools();
        if (fromTool)
        {
            await HandleToolPromptAsync(message, loopToken);
            return;
        }
        bool headless = _sessionData.Headless != null;
        if (message[0] is '!' && !headless)
        {
            await _userShell.RunAsync(message[1..].Trim(), _toolContext);
            return;
        }

        bool isSlash = message[0] is '/' && !ImageAttachment.StartsWithImagePath(message);
        var skillCall = isSlash ? FindSkillCall(message) : null;
        if (isSlash && skillCall == null && !headless)
        {
            await RunSlashCommandAsync(message);
            return;
        }

        if (!await PrepareModelAsync(loopToken))
        {
            return;
        }

        if (skillCall == null)
        {
            message = ExpandMentions(message);
        }
        _toolContext?.PathRefused = false;
        string imageText = message;
        if (skillCall is { } call)
        {
            if (!_sessionData.Skills.TryLoad(call.Skill, call.Text, _toolContext!.ReadFileMaxChars, out string skillText))
            {
                _ui.ShowError(skillText);
                return;
            }
            imageText = call.Text;
            _ui.StartTurn();
            message = $"Follow the skill {call.Skill.Name}:\n\n{skillText}";
        }
        var newImages = _images.Collect(imageText, _chatRequest.Messages!);
        if (_agents.TakeResults() is { Count: > 0 } finished)
        {
            _turn.AddUserMessage(ShowAgentResults(finished), []);
        }
        int imagesBefore = _turn.AddUserMessage(message, newImages);
        _userRequest = message;
        _sessionData.Skills.CommitLoad();
        if (!await RunUserTurnAsync())
        {
            RollBackTurn(message, imagesBefore);
        }
        _images.EndTurn();
        _session.Save(_appState.ActiveModel);
        _session.RequestTitleIfNeeded(_models.Http, _models.Inference, _models.Thinking, _classifier,
            vision: _appState.ActiveModelConfig?.Vision != false,
            parallelToolCalls: _sender.UseParallelToolCalls(_chatRequest));
    }

    private async Task HandleToolPromptAsync(string message, CancellationToken loopToken)
    {
        if (!await PrepareModelAsync(loopToken))
        {
            return;
        }
        _toolContext?.PathRefused = false;
        if (_agents.TakeResults() is { Count: > 0 } finished)
        {
            _turn.AddUserMessage(ShowAgentResults(finished), []);
        }
        int imagesBefore = _turn.AddUserMessage(message, []);
        if (!await RunUserTurnAsync(userTurn: false))
        {
            RollBackTurn(message, imagesBefore);
        }
        _images.EndTurn();
        _session.Save(_appState.ActiveModel);
    }

    private async Task<(string? Message, bool AgentsDone, bool FromTool)> ReadOrAgentResultAsync(CancellationToken stop)
    {
        SessionMode mode = _sessionData.GetCurrentSessionRiskSet!.SessionMode;
        if (!_ui.CanWake)
        {
            if (_sessionData.Scheduler.TakeDue() is { } dueNow)
            {
                return (ScheduledMessage(dueNow), false, dueNow.FromTool);
            }
            return (await _ui.ReadInputAsync(mode, stop, PromptTarget()), false, false);
        }
        if (_agents.HasResults)
        {
            return (null, true, false);
        }
        if (_sessionData.Scheduler.TakeDue() is { } due)
        {
            return (ScheduledMessage(due), false, due.FromTool);
        }
        using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task<string?> input = _ui.ReadInputAsync(mode, read.Token, PromptTarget());
        Task wake = _agents.WaitForResultAsync(read.Token);
        Task timer = _sessionData.Scheduler.WaitForDueAsync(read.Token);
        await Task.WhenAny(input, wake, timer);
        read.Cancel();
        try
        {
            return (await input, false, false);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            if (_agents.HasResults)
            {
                return (null, true, false);
            }
            return _sessionData.Scheduler.TakeDue() is { } fired ? (ScheduledMessage(fired), false, fired.FromTool) : (null, true, false);
        }
    }

    private string ScheduledMessage(Scheduler.Due due)
    {
        _ui.ShowInfo($"Scheduled ({due.Reason}): {due.Prompt}");
        if (due.Prompt.StartsWith('/') && !due.FromTool)
        {
            return due.Prompt;
        }
        _ui.StartTurn();
        string next = due.IsLoop && _sessionData.Scheduler.Loop is { Interval: null } loop
            ? $"\n\n[harness] This runs in a /loop. When done, call schedule_wakeup with delay_seconds and prompt \"{loop.Prompt}\" to run it again, or with stop: true when the loop has nothing left to do."
            : "";
        return $"[scheduled: {due.Reason}] {due.Prompt}{next}";
    }

    private async Task RunAgentResultTurnAsync(CancellationToken loopToken)
    {
        SyncMcpTools();
        SyncScheduleTool();
        SyncModeTools();
        IReadOnlyList<AgentResult> results = _agents.TakeResults();
        if (results.Count == 0)
        {
            return;
        }
        _ui.StartTurn();
        int imagesBefore = _turn.AddUserMessage(ShowAgentResults(results), []);
        if (!await PrepareModelAsync(loopToken))
        {
            return;
        }
        _toolContext?.PathRefused = false;
        if (!await RunUserTurnAsync(userTurn: false))
        {
            RollBackTurn("", imagesBefore);
        }
        _images.EndTurn();
        _session.Save(_appState.ActiveModel);
    }

    private string ShowAgentResults(IReadOnlyList<AgentResult> results)
    {
        foreach (AgentResult result in results)
        {
            _report.Info($"Sub-agent #{result.Number} ({result.Description}) finished.");
            _ui.ShowToolResult($"sub-agent #{result.Number} ({result.Description})", result.Text, ResultView.Summary);
        }
        return FormatAgentResults(results, SubAgent.TotalResultCapFor(_models.ContextSize));
    }

    public static string FormatAgentResults(IReadOnlyList<AgentResult> results, int totalCap)
    {
        if (results.Count == 0)
        {
            return "";
        }
        int separators = (results.Count - 1) * 2;
        int total = separators + results.Sum(r => r.Message.Length);
        if (total <= totalCap)
        {
            return string.Join("\n\n", results.Select(r => r.Message));
        }

        const string cutSuffix = "\n[cut to fit context]";
        int headers = separators + results.Sum(r => r.Message.Length - r.Text.Length);
        int bodyBudget = Math.Max(results.Count * (cutSuffix.Length + 50), totalCap - headers);
        int[] order = [.. Enumerable.Range(0, results.Count).OrderBy(i => results[i].Text.Length)];
        int[] caps = new int[results.Count];
        int remaining = bodyBudget;
        for (int k = 0; k < order.Length; k++)
        {
            int idx = order[k];
            int share = remaining / (order.Length - k);
            if (results[idx].Text.Length <= share)
            {
                caps[idx] = results[idx].Text.Length;
                remaining -= results[idx].Text.Length;
            }
            else
            {
                for (int j = k; j < order.Length; j++)
                {
                    caps[order[j]] = remaining / (order.Length - k);
                }
                break;
            }
        }

        var parts = new string[results.Count];
        for (int i = 0; i < results.Count; i++)
        {
            AgentResult r = results[i];
            if (r.Text.Length <= caps[i])
            {
                parts[i] = r.Message;
            }
            else
            {
                int take = Math.Max(0, caps[i] - cutSuffix.Length);
                parts[i] = $"Sub-agent #{r.Number} ({r.Description}) finished. Its result:\n{r.Text[..take]}{cutSuffix}";
            }
        }
        return string.Join("\n\n", parts);
    }

    private async Task StartSessionAsync(CancellationToken ct)
    {
        CatalogModel? startModel = _catalog.Find(_appState.ActiveModel);
        if (startModel != null)
        {
            await SetModelConfigAsync(startModel, ct);
            _classifier.StartWarmUp(_models.Http, startModel.Id, _sessionData.QuitToken, _models.Inference);
        }
        else if (!string.IsNullOrEmpty(_appState.ActiveModel))
        {
            _ui.ShowWarning(Warning.SavedModelNotAvailable(_appState.ActiveModel).Message);
        }
        string? resumed = null;
        if (_sessionData.PendingResume is { } record)
        {
            _sessionData.PendingResume = null;
            resumed = LoadSession(record);
        }
        else
        {
            ResetContext();
        }
        _ui.ShowWelcome(startModel?.Id, startModel?.Endpoint, _sessionData.WorkspaceRoot, _sessionData.GetCurrentSessionRiskSet!.SessionMode, _models.WelcomeContext);
        ShowDisabledTools();
        if (resumed != null)
        {
            _session.Replay();
            _ui.ShowInfo(resumed);
        }
        else
        {
            _session.ShowStart();
        }
        _systemPrompt.ShowHandoffNote();
    }

    private async Task<string> EndSessionAsync()
    {
        await _agents.StopAllAsync(StopWait);
        if (!_log.IsLogEnabled)
        {
            _agents.DeleteLogs();
        }
        if (_userSettings.Private)
        {
            SubAgentLauncher.DeleteSavedOutputs(_savedOutputs, _log);
        }
        _session.End();
        return Error.None.Message;
    }

    private string LoadSession(SessionRecord record)
    {
        string? workspaceNote = _session.UseWorkspaceOf(record);
        ResetContext(resumed: true);
        _session.Use(record, _appState.ActiveModel);
        ShowContextEstimate();

        if (!string.IsNullOrEmpty(record.Model) && record.Model != _appState.ActiveModel)
        {
            _ui.ShowWarning(_catalog.Find(record.Model) is null
                ? $"This session used the model {record.Model}, which is not available now. It continues with {_appState.ActiveModel ?? "no model"}."
                : $"This session used the model {record.Model}. It continues with {_appState.ActiveModel ?? "no model"}. Use /model {record.Model} to switch.");
        }
        if (_contextHandler != null && !_models.DetailsPending && _contextHandler.EstimateUsed() > _contextHandler.Budget())
        {
            _ui.ShowWarning("This session is larger than the model's context. Use /compact before your next message, or /reset to start fresh.");
        }

        string resumed = SessionHandler.ResumedLine(record);
        return workspaceNote == null ? resumed : $"{resumed}\n{workspaceNote}";
    }

    private (Skill Skill, string Text)? FindSkillCall(string message)
    {
        string command = message.Trim()[1..];
        int end = command.IndexOfAny([' ', '\t', '\r', '\n']);
        string name = end < 0 ? command : command[..end];
        if (_commandHandler.IsCommand(name) || _sessionData.Skills.Find(name) is not { } skill)
        {
            return null;
        }
        return (skill, end < 0 ? "" : command[end..].Trim());
    }

    private string ExpandMentions(string message)
    {
        if (_toolContext is null || _sessionData.WorkspaceRoot is not { } root || !message.Contains('@'))
        {
            return message;
        }
        var (text, warnings) = FileMentions.Expand(message, root, _toolContext.ResolveInWorkspace, _toolContext.ReadFileMaxChars);
        warnings.ForEach(_ui.ShowWarning);
        return text;
    }

    private async Task RunSlashCommandAsync(string message)
    {
        string result = _commandHandler.ExecuteCommand(message);
        if (_commandHandler.TakeReport() is { } report)
        {
            _ui.ShowReport(report);
        }
        else
        {
            _ui.ShowInfo(result);
        }
        _systemPrompt.ShowHandoffNote();
        if (_models.Changed)
        {
            ShowContextEstimate();
        }
        if (_shouldCompactContext)
        {
            _shouldCompactContext = false;
            CancellationToken ct = _ui.GetTurnToken();
            try
            {
                if (await PrepareModelAsync(ct))
                {
                    await _compaction.NowAsync(_compactFocus, ct);
                    _session.Save(_appState.ActiveModel);
                }
            }
            catch (OperationCanceledException)
            {
                _report.Info("Action canceled...");
            }
        }
        if (_commandHandler.TakeSetupRequest() is { } setupTarget && _commandHandler.RunSetup is { } runSetup)
        {
            string? modelBefore = _appState.ActiveModel;
            await runSetup(setupTarget.Length == 0 ? null : setupTarget, _ui.GetTurnToken());
            _models.Reload();
            if (_commandHandler.HoldModelForAgents(modelBefore) is { } held)
            {
                _ui.ShowInfo(held);
            }
            if (!ConversationStarted)
            {
                RefreshTools();
            }
            else if (AppendMissingTools(VisibleNonDeferredTools()))
            {
                _ui.ShowInfo("Tools were added to the request. The next request reads the whole prompt again (no cache).");
            }
        }
        if (_commandHandler.TakeMcpRequest() is { } mcpRequest && _commandHandler.RunMcp is { } runMcp)
        {
            await runMcp(mcpRequest, _ui.GetTurnToken());
            SyncMcpTools();
        }
        if (_commandHandler.TakeUpdateRequest() is { } nightly && _commandHandler.RunUpdate is { } runUpdate)
        {
            await runUpdate(nightly, _ui.GetTurnToken());
        }
        if (_commandHandler.TakeBtwRequest() is { } question)
        {
            try
            {
                using var turn = CancellationTokenSource.CreateLinkedTokenSource(_ui.GetTurnToken(), _sessionData.QuitToken);
                if (await PrepareModelAsync(turn.Token))
                {
                    await _btw.AnswerAsync(question, turn.Token);
                }
            }
            catch (OperationCanceledException)
            {
                _report.Info("Action canceled...");
            }
        }
    }

    private static bool IsSteering(string message)
    {
        bool isSlash = message.Length > 0 && message[0] is '/' && !ImageAttachment.StartsWithImagePath(message);
        return !isSlash || CommandHandler.BtwQuestion(message) != null;
    }

    private async Task<bool> PrepareModelAsync(CancellationToken ct)
    {
        if (_agents.Running == 0 && _commandHandler.ApplyPendingModel() is { } applied)
        {
            _ui.ShowInfo(applied);
        }
        if (_catalog.Find(_appState.ActiveModel) is null)
        {
            _ui.ShowError(Error.ModelNotConfigured.Message);
            string result = _commandHandler.ExecuteCommand(Commands.ModelSelect);
            _ui.ShowInfo(result);
            _ui.ShowInfo("use \"/model no.\" or  \"/model id\" to set one of the available models");
            return false;
        }

        if (_models.Changed)
        {
            bool modelChanged = _models.Model != _appState.ActiveModel;
            int? previousDefer = _appState.ActiveModelConfig?.DeferToolsAbove;
            CatalogModel? model = _catalog.Find(_appState.ActiveModel);
            if (model == null || !await SetModelConfigAsync(model, ct, loaded: !modelChanged && !_models.LoadPending))
            {
                _ui.ShowError(Error.ModelNotConfigured.Message);
                return false;
            }
            bool deferChanged = _appState.ActiveModelConfig?.DeferToolsAbove != previousDefer;
            if (!ConversationStarted)
            {
                _chatRequest.Messages![0].Content = _systemPrompt.Build();
                RefreshTools();
            }
            else if (modelChanged || deferChanged)
            {
                RefreshTools();
            }
            if (!_models.LoadPending)
            {
                _ui.ShowInfo($"Context: {_models.ContextLabel}");
            }
        }
        return true;
    }

    private async Task<bool> RunUserTurnAsync(bool userTurn = true)
    {
        _lastTurnDone = false;
        _turn.BeginTurn();
        _repeats.Reset();
        _outputRepeats.Reset();
        _launcher.BeginTurn(userTurn);
        _meter.Reset();
        _shellChecks.ShowWarning();
        try
        {
            using var turn = CancellationTokenSource.CreateLinkedTokenSource(_ui.GetTurnToken(), _sessionData.QuitToken);
            CancellationToken ct = turn.Token;
            await LoadModelDetailsAsync(ct);
            _lastTurnDone = await RunTurnAsync(ct);
            return _lastTurnDone;
        }
        catch (OperationCanceledException)
        {
            _report.Info("Action canceled...");
            _turn.KeepInterrupted();
            return false;
        }
        finally
        {
            TurnMetrics metrics = _meter.Result();
            if (metrics.Steps > 0)
            {
                _log.LogInfo(metrics.LogLine());
                _ui.ShowTurnMetrics(metrics);
                _headlessMetrics?.Add(metrics);
            }
            try
            {
                if (await _sessionData.ConfigGuard.CheckAsync(_ui, _sessionData.QuitToken) is { } note)
                {
                    _ui.ShowWarning(note);
                    _turn.Carry(note);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task LoadModelDetailsAsync(CancellationToken ct)
    {
        CatalogModel? model = _catalog.Find(_appState.ActiveModel);
        if (!_models.LoadPending || model == null)
        {
            return;
        }

        _ui.ShowBusy("Loading model");
        var request = new ChatRequest { Model = model.Id, MaxTokens = 1, Messages = [new Message { Role = Role.User, Content = "hi" }] };
        ChatResult result = await _models.Inference.SendChatAsync(_models.Http!, request, null, ct);
        if (result.Response != null)
        {
            CatalogModel refreshed = await _catalog.RefreshAsync(model, ct);
            await SetModelConfigAsync(refreshed, ct, loaded: true);
            _chatRequest.Messages![0].Content = _systemPrompt.Build();
            _ui.ShowInfo($"Context: {_models.ContextLabel}");
            ShowContextEstimate();
        }
        else
        {
            _log.LogError($"model load request failed: {result.Error}");
        }
        _ui.ShowBusy("Thinking");
    }

    private void RollBackTurn(string message, int imagesBefore)
    {
        if (_turn.RollBack(message, imagesBefore))
        {
            _compaction.Timings = null;
        }
    }

    private async Task<bool> RunTurnAsync(CancellationToken ct)
    {
        int cutOffs = 0;
        _compaction.NewTurn();
        for (int turn = 0; turn < MaxSteps; turn++)
        {
            await _compaction.AutoAsync(ct);
            ChatResponse? response = await _sender.SendAsync(ct);
            if (response is null)
            {
                return false;
            }

            Message reply = ShowResponse(response);
            _chatRequest.Messages!.Add(ToolCalls.WithValidArguments(reply));

            if (reply.ToolCalls is not { Count: > 0 })
            {
                if (_sessionData.Headless == null || !_turn.CutOff)
                {
                    return true;
                }
                _turn.CutOff = false;
                if (++cutOffs > MaxCutOffContinues)
                {
                    _endedCutOff = true;
                    _turn.Keep = true;
                    return false;
                }
                _chatRequest.Messages!.Add(new Message { Role = Role.User, Content = HeadlessCutOffNote });
                continue;
            }

            cutOffs = 0;
            await RunToolCallsAsync(reply.ToolCalls, ct);
            await TakeSteeringAsync(ct);
            if (_agents.TakeResults() is { Count: > 0 } finished)
            {
                _turn.AddAgentResults(ShowAgentResults(finished));
            }
            _session.Save(_appState.ActiveModel);
        }

        return await FinalAnswerAsync(ct);
    }

    private async Task RunToolCallsAsync(IReadOnlyList<ToolCall> calls, CancellationToken ct)
    {
        _meter.AddCalls(calls.Count);
        _shellChecks.StartEarly(calls, _toolsRegistry.OfType<RunShell>().FirstOrDefault()?.Name, _toolContext, CurrentCheckTarget(), ct);
        try
        {
            await RunEachToolCallAsync(calls, ct);
            AddContextUseNote();
        }
        finally
        {
            _shellChecks.ClearEarly();
            if (_sessionData.DeferredTools.TakeChanged())
            {
                AppendLoadedDeferredTools();
            }
        }
    }

    private void AppendLoadedDeferredTools()
    {
        var deferredByName = ToolMap(_sessionData.DeferredTools.Candidates);
        var loaded = new List<ITool>();
        foreach (string name in _sessionData.DeferredTools.LoadedOrder)
        {
            if (deferredByName.TryGetValue(name, out var tool) && !_sessionData.ToolRemoved(tool) && IsToolActive(tool))
            {
                loaded.Add(tool);
            }
        }
        AppendMissingTools(loaded);
    }

    private async Task RunEachToolCallAsync(IReadOnlyList<ToolCall> calls, CancellationToken ct)
    {
        foreach (ToolCall call in calls)
        {
            _ui.ShowToolCall(call.Function?.Name!, call.Function?.Arguments!);
            _toolContext!.ResultImages = _appState.ActiveModelConfig?.Vision == false ? null : [];
            string result = IsRepeated(call)
                ? RepeatGuard.Refusal(call.Function?.Name)
                : Secrets.Hide(await _runner.RunAsync(call, CurrentTools, _toolContext, _approval, null, _meter, ct));
            if (_outputRepeats.IsStuck(call, result))
            {
                _ui.ShowWarning($"The last {OutputRepeatGuard.MaxRepeats} shell commands gave the same output; the model was told it looks stuck.");
                result += $"\n\n{OutputRepeatGuard.Note}";
            }
            if (!_contextHandler!.ToolResultFits(result, _compaction.Used))
            {
                _sessionData.Skills.DropLoad();
                result = $"error: the tool ran, but its result ({result.Length} chars) is too large for the free context and was not added. Ask for a smaller part, for example read_file with start_line and end_line.";
            }
            var images = TakeResultImages(ref result);
            _ui.ShowToolResult(call.Function?.Name!, UntrustedInput.Unwrap(result), ResultViewFor(call));

            _chatRequest.Messages!.Add(new Message { Role = Role.Tool, ToolCallId = call.Id, Content = result, Images = images });
            _sessionData.Skills.CommitLoad();
        }
    }

    private void AddContextUseNote()
    {
        var messages = _chatRequest.Messages!;
        if (!_userSettings.ContextUseNote || _models.ContextSize <= 0 || _compaction.Used <= 0 || messages[^1].Role != Role.Tool)
        {
            return;
        }
        int used = _compaction.Used;
        int percent = (int)Math.Round(100.0 * used / _models.ContextSize);
        string advice = percent >= ContextUseWarnPercent ? " Context is getting full: read only the parts you need and keep results small." : "";
        string note = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[harness] context: {used:N0} / {_models.ContextSize:N0} tokens ({percent} %).{advice}");
        messages[^1] = messages[^1] with { Content = $"{messages[^1].Content}\n\n{note}" };
    }

    private IReadOnlyList<ImagePart>? TakeResultImages(ref string result)
    {
        var collected = _toolContext!.ResultImages;
        _toolContext.ResultImages = null;
        if (collected is not { Count: > 0 })
        {
            return null;
        }
        var fitting = _images.FitToolImages(collected, _chatRequest.Messages!);
        if (fitting.Count < collected.Count)
        {
            result += $"\n[{collected.Count - fitting.Count} of the images above were not sent: the request would be too large]";
        }
        return fitting.Count > 0 ? fitting : null;
    }

    private async Task TakeSteeringAsync(CancellationToken ct)
    {
        foreach (string steering in _ui.TakeSteering(IsSteering))
        {
            if (CommandHandler.BtwQuestion(steering) is { } question)
            {
                await _btw.AnswerAsync(question, ct);
                continue;
            }
            _ui.ShowUserMessage(steering);
            _sessionData.KnownUrls.AddFrom(steering);
            _chatRequest.Messages!.Add(new Message { Role = Role.User, Content = steering });
            _userRequest = steering;
        }
    }

    private async Task<bool> FinalAnswerAsync(CancellationToken ct)
    {
        _stepLimitHit = true;
        _ui.ShowWarning(Warning.ReachedMaxAgenticTurns(MaxSteps).Message);
        var limitNote = new Message { Role = Role.User, Content = "Tool limit reached. Answer now using only what you found so far. Do not call tools." };
        _chatRequest.Messages!.Add(limitNote);

        ChatResponse? lastResponse;
        try
        {
            _chatRequest.ToolChoice = _models.Inference.IsLocal ? null : "none";
            lastResponse = await _sender.SendAsync(ct);
        }
        finally
        {
            _chatRequest.ToolChoice = null;
        }

        if (lastResponse is null)
        {
            int note = _chatRequest.Messages.FindLastIndex(m => ReferenceEquals(m, limitNote));
            if (note >= 0)
            {
                _chatRequest.Messages.RemoveAt(note);
            }
            return false;
        }

        Message lastReply = ShowResponse(lastResponse);
        _chatRequest.Messages.Add(lastReply.ToolCalls is { Count: > 0 } ? lastReply with { ToolCalls = null, ResponseItems = WithoutCalls(lastReply.ResponseItems) } : lastReply);

        return true;
    }

    private Message ShowResponse(ChatResponse response)
    {
        Message reply = response.Choices![0].Message!;
        if (!string.IsNullOrEmpty(reply.ReasoningContent) && !_sender.ReasoningShown)
        {
            _ui.ShowReasoning(reply.ReasoningContent, _userSettings.ShowReasoning);
        }
        _ui.ShowReply(reply.Content ?? "");
        WarnIfCutOff(response);
        _compaction.Timings = (response.Timings ?? Compaction.FromUsage(response.Usage))!;
        _ui.ShowStats(WithTtft(_compaction.Timings, _sender.LastFirstTokenMs), _models.ContextSize);
        return reply;
    }

    private static Timings? WithTtft(Timings? timings, double? ttftMs)
    {
        return timings is null || ttftMs is null ? timings : timings with { TtftMs = ttftMs };
    }

    private static List<System.Text.Json.JsonElement>? WithoutCalls(IReadOnlyList<System.Text.Json.JsonElement>? items)
    {
        var kept = items?.Where(i => !(i.ValueKind == System.Text.Json.JsonValueKind.Object && i.TryGetProperty("type", out var type) && type.ValueKind == System.Text.Json.JsonValueKind.String && type.GetString() == "function_call")).ToList();
        return kept is { Count: > 0 } ? kept : null;
    }

    private bool IsRepeated(ToolCall call)
    {
        if (!_repeats.IsRepeated(call))
        {
            return false;
        }
        _ui.ShowWarning($"The model called {call.Function?.Name} with the same arguments {RepeatGuard.MaxRepeats} times in a row; the call was skipped and the model was told to change approach.");
        return true;
    }

    private ResultView ResultViewFor(ToolCall call)
    {
        if (ToolCalls.WantsFullView(call))
        {
            return ResultView.Full;
        }
        return _userSettings.ShowToolResponse ? ResultView.Capped : ResultView.Summary;
    }

    private void WarnIfCutOff(ChatResponse response)
    {
        bool cutOff = response.Choices?[0].FinishReason is "length" or "max_tokens";
        _turn.CutOff = cutOff;
        if (cutOff)
        {
            _ui.ShowWarning(Warning.ReplyCutOff(_chatRequest.MaxTokens).Message);
        }
    }

    private string? PromptTarget()
    {
        return _catalog.Find(_appState.ActiveModel)?.Id;
    }
}
