using SolventiusHarness.Backend;
using SolventiusHarness.Logger;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public record MainModel(CatalogModel Model, HttpClient Http, IInferenceBackend Inference, int ContextSize, ModelThinking? Thinking, string? UserRequest);

public sealed class SubAgentLauncher(
    HarnessSettings settings,
    SessionData sessionData,
    ModelCatalog catalog,
    ModelSession models,
    IUserInterface ui,
    ILogger log,
    Classifier classifier,
    BackgroundAgents agents,
    ToolApproval approval,
    ToolRunner runner,
    ShellChecks checks,
    IReadOnlyList<ITool> tools,
    HttpClient toolHttp)
{
    private static readonly IReadOnlyList<(string Label, string Description)> SameMachineChoices =
    [
        ("Yes, I am sure", "run the sub-agent on this model"),
        ("Cancel", "do not run it"),
        ("Yes, and never ask again this session", "run it, and do not ask again until solv restarts")
    ];

    private int _startedThisRequest;
    private bool _userTurn = true;

    public void BeginTurn(bool userTurn)
    {
        _userTurn = userTurn;
        if (userTurn)
        {
            _startedThisRequest = 0;
        }
    }

    public async Task<string> RunAsync(SubAgentRequest request, MainModel? main, CancellationToken ct)
    {
        if (main == null)
        {
            return "error: no active model.";
        }
        if (!settings.UserSettings.SubAgents)
        {
            return "error: the user turned sub-agents off. Do the task yourself.";
        }
        if (agents.Running >= SubAgent.MaxRunning)
        {
            return $"error: {SubAgent.MaxRunning} sub-agents are already running. Wait for their results, or do this task yourself.";
        }
        bool userAsked = request.UserAsked && _userTurn;
        if (!userAsked && _startedThisRequest >= SubAgent.MaxPerTurn)
        {
            return _userTurn
                ? $"error: the limit of {SubAgent.MaxPerTurn} sub-agents you start on your own for this request is reached. Do the rest yourself, or answer with what you have. If the user asked for more sub-agents, set user_asked."
                : $"error: the limit of {SubAgent.MaxPerTurn} sub-agents you start on your own for this request is reached. user_asked does not count after a sub-agent result; ask the user if more are needed.";
        }
        CatalogModel active = main.Model;
        (CatalogModel? chosen, bool onClassifier, string? error) = ChooseModel(request, active, main.Http, main.Inference);
        if (chosen == null)
        {
            return error ?? "error: no model for the sub-agent.";
        }
        bool sameConcurrentBackend = chosen.Backend?.Settings.ConcurrentModels == true
            && active.Backend != null
            && Equals(chosen.Backend.HttpClient.BaseAddress, active.Backend.HttpClient.BaseAddress);
        if (request.Model != null && chosen.Id != active.Id && chosen.SameMachineAs(active) && !sameConcurrentBackend && !sessionData.SameMachineModelsAllowed)
        {
            if (sessionData.Headless != null)
            {
                return $"error: {chosen.Id} runs on the same machine as {active.Id} and could unload it; nobody is there to approve that (non-interactive run). Do the task with the current model.";
            }
            string question = $"The sub-agent would run on {chosen.Id}, on the same machine as {active.Id}. If the machine cannot run both at once, this unloads {active.Id} and can break the session. Run it anyway?";
            string? answer = (await ui.AskChoiceAsync(question, SameMachineChoices, false, ct))?.Trim();
            if (answer == "3")
            {
                sessionData.SameMachineModelsAllowed = true;
            }
            else if (answer != "1")
            {
                return $"error: the user cancelled: {chosen.Id} would replace {active.Id} on the same machine. Do the task with the current model, or ask the user.";
            }
        }

        HttpClient? ownClient = null;
        AgentLog? agentLog = null;
        bool started = false;
        try
        {
            SubAgentTarget target;
            if (chosen.Id == active.Id)
            {
                target = new SubAgentTarget(active.Id, main.Http, main.Inference, main.ContextSize, main.Thinking, MaxTokensFor(active, main.ContextSize));
            }
            else
            {
                HttpClient? http = chosen.Backend?.HttpClient;
                if (http == null)
                {
                    ownClient = ModelCatalog.ClientFor(chosen.UserModel?.Endpoint, settings.UserSettings.RequestTimeout);
                    http = ownClient;
                }
                if (http == null)
                {
                    return $"error: model '{chosen.Id}' has no usable endpoint.";
                }
                ContextResolution context = await catalog.ResolveContextAsync(chosen, ct);
                target = new SubAgentTarget(chosen.Id, http, chosen.Backend?.Inference ?? new GenericBackend(), context.Size, models.ThinkingFor(chosen.Id), MaxTokensFor(chosen, context.Size));
            }

            int number = agents.NextNumber;
            string label = $"sub-agent #{number} ({request.Description})";
            List<ITool> agentTools = [.. tools.Where(t => t is not (SpawnAgent or UseSkill or ToolSearch or AskUserQuestion or EnterPlanMode or ExitPlanMode or ScheduleWakeup or Cron or ReportFindings or Memory or GenerateImage) && !sessionData.ToolRemoved(t) && (t is not WebSearch || WebSearch.IsConfigured(settings)))];
            bool preApproved = await PreApproveAsync(label, target.Model, agentTools, ct);

            agentLog = settings.UserSettings.Private ? null : AgentLog.Open(AgentLog.FolderIn(Path.Combine(sessionData.AppFolder, sessionData.ConfigFolder)), sessionData.SessionId ?? "session", number, label, DateTime.Now);
            if (agentLog == null && !settings.UserSettings.Private)
            {
                log.LogError($"could not create the live log of {label}");
            }
            var backgroundUi = new BackgroundUi(log, label, agentLog);
            var prompt = new SystemPrompt(settings.UserSettings, sessionData, backgroundUi) { UseHandoff = false, UseSkills = false };
            prompt.SetContextSize(target.ContextSize);
            var savedOutputs = new List<string>();
            var subContext = new ToolContext(settings, sessionData, toolHttp, backgroundUi) { FixedContextSize = target.ContextSize, SavedOutputs = savedOutputs, SubAgent = true };
            var checkTarget = new ShellCheckTarget(main.Http, main.Inference, active.Id, main.UserRequest);
            var agentApproval = new ToolApproval(sessionData, backgroundUi, (command, token) => checks.CheckForSubAgentAsync(command, checkTarget, token));
            var agent = new SubAgent(request.Description, target, [.. agentTools.Select(t => new Tool { Type = t.Definition.Type, Function = t.Definition.Function })],
                (call, token) => runner.RunAsync(call, agentTools, subContext, agentApproval, preApproved, null, token), backgroundUi, sessionData.Usage)
            {
                TurnLimit = sessionData.Headless?.MaxSteps ?? Filters.MaxAgenticTurns,
                TimeLimit = sessionData.Headless?.Timeout,
                ResultCap = SubAgent.ResultCapFor(main.ContextSize),
                StillExists = path => subContext.ResolveInWorkspace(path) is { } full && (File.Exists(full) || Directory.Exists(full))
            };
            if (!userAsked)
            {
                _startedThisRequest++;
            }
            string systemPrompt = prompt.Build() + SubAgent.Instructions;
            HttpClient? toDispose = ownClient;
            agents.Start(request.Description, agent, onClassifier, async token =>
            {
                string text = await agent.RunAsync(systemPrompt, request.Prompt, token);
                agentLog?.Write("result", text);
                return text;
            }, () =>
            {
                toDispose?.Dispose();
                DeleteSavedOutputs(savedOutputs, log);
                agentLog?.Dispose();
            }, agentLog?.Path);
            started = true;
            string where = $"{target.Model}{(onClassifier ? " (classifier model)" : "")}";
            log.LogInfo($"{label} started on {where}{(preApproved ? ", approvals allowed" : "")}");
            ui.ShowInfo($"Started {label} on {where}.");
            log.LogInfo($"Started {label} on {where}.");
            string wait = ui.CanWake
                ? "Do not wait for it or check on it: go on with other work, or end your turn and tell the user it is running."
                : "Do not wait for it or check on it: go on with other work, or end your turn and tell the user it is running and that its result reaches you with their next message.";
            return $"ok: {label} started in the background on {where}. Its result arrives later as a message. {wait}";
        }
        finally
        {
            if (!started)
            {
                ownClient?.Dispose();
                if (agentLog != null)
                {
                    agentLog.Dispose();
                    AgentLog.Delete(agentLog.Path);
                }
            }
        }
    }

    public static int? MaxTokensFor(CatalogModel model, int contextSize)
    {
        return model.UserModel?.MaxTokens is { } maxTokens && maxTokens < contextSize ? maxTokens : null;
    }

    public static void DeleteSavedOutputs(List<string> saved, ILogger log)
    {
        lock (saved)
        {
            foreach (string path in saved)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.LogError($"could not delete the saved shell output {path}: {e.Message}");
                }
            }
            saved.Clear();
        }
    }

    private async Task<bool> PreApproveAsync(string label, string model, List<ITool> agentTools, CancellationToken ct)
    {
        if (sessionData.Headless is { } headless)
        {
            return headless.AllowAll;
        }
        SessionMode? mode = sessionData.GetCurrentSessionRiskSet?.SessionMode;
        if (sessionData.SubAgentsPreApproved && sessionData.SubAgentsPreApprovedMode == mode)
        {
            return true;
        }
        if (!approval.CouldAsk(agentTools))
        {
            return false;
        }
        string shell = !agentTools.Any(t => t is RunShell) ? ""
            : sessionData.GetCurrentSessionRiskSet?.SessionMode == SessionMode.Auto ? " The classifier still checks its shell commands."
            : " Its shell commands then run without asking.";
        string question = $"{label} runs in the background on {model}. It may edit files or run commands that need your approval. Allow those for this agent?{shell} (a = for every sub-agent this session; no = it describes them instead)";
        ConfirmAnswer answer = await ui.ConfirmAsync(TerminalText.Visible(question), Risk.Write, ct);
        if (answer == ConfirmAnswer.Always)
        {
            sessionData.SubAgentsPreApproved = true;
            sessionData.SubAgentsPreApprovedMode = mode;
        }
        return answer.IsAllowed();
    }

    private (CatalogModel? Model, bool OnClassifier, string? Error) ChooseModel(SubAgentRequest request, CatalogModel active, HttpClient mainHttp, IInferenceBackend mainInference)
    {
        if (request.Model != null)
        {
            (CatalogModel? named, string? error) = catalog.Resolve(request.Model);
            return (named, false, error);
        }
        if (request.Simple && classifier.SecondModel(active.Id, mainHttp, mainInference) != null
            && catalog.Find(classifier.ModelSetting) is { } small && small.Id != active.Id)
        {
            return (small, true, null);
        }
        return (active, false, null);
    }
}
