using System.Text;

using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public class SystemPrompt
{
    private readonly UserSettings _userSettings;
    private readonly SessionData _sessionData;
    private readonly IUserInterface _ui;

    private const string ProjectInstructionsFile = "AGENTS.md";
    private const string HandoffFile = "HANDOFF.md";
    private const int MaxInstructionsChars = 40000;
    public const string HeadlessNote = "\n\nNon-interactive run:\n- Nobody is there to answer questions or approve a plan. Do not ask the user anything and do not stop to wait for a reply.\n- When something is unclear, choose the most reasonable option, say in your final answer what you chose, and go on.\n- This overrides every instruction above to ask first or to wait for approval.\n- Finish the whole task before you give your final answer.";
    private int _maxProjectInstructionsChars = 20000;
    private bool _handoffLoaded;
    private int? _contextSize;

    public bool UseHandoff { get; set; } = true;
    public bool UseSkills { get; set; } = true;
    public int SubAgentLimit { get; set; }
    public bool UseMemory { get; set; }

    public SystemPrompt(UserSettings userSettings, SessionData sessionData, IUserInterface ui)
    {
        _userSettings = userSettings;
        _sessionData = sessionData;
        _ui = ui;
    }

    public void SetContextSize(int contextSize)
    {
        _maxProjectInstructionsChars = Math.Min(contextSize * 4 / 10, MaxInstructionsChars);
        _contextSize = contextSize;
    }

    public string Build()
    {
        var prompt = new StringBuilder(_userSettings.SystemPrompt);
        prompt.Append($"\n\nEnvironment:\n- Operating system: {Shell.OperatingSystemName}\n- run_shell uses: {Shell.Name}\n- Workspace: {_sessionData.WorkspaceRoot}. Tool paths are relative to it. If a tool refuses a path, do not work around it with run_shell. Tell the user and ask how to continue.\n- Use ask_user_question only when you cannot continue without the user's decision.\n- Session mode: {ModeLine()}");
        prompt.Append("\n\nWorking with files:\n- Read a file before you edit it.\n- Change part of a file with edit_file. Use create_file only for new files or a full rewrite.\n- Find files by name with glob or list_dir. grep searches inside files.");
        if (_userSettings.BatchToolCalls)
        {
            prompt.Append("\n- When you need several independent reads or searches, request them all in the same reply.");
        }
        if (SubAgentLimit > 0 && _userSettings.SubAgents)
        {
            prompt.Append($"\n\nSub-agents:\n- spawn_agent hands a self-contained task to a sub-agent with an empty context. It runs in the background: you and the user go on working, and its result arrives later as a message. Several can run at the same time. Do not wait for a result or check on it. Use it when the work would fill your context with reads and searches (exploring many files), or for a separate change. Do small lookups yourself.\n- The sub-agent sees only its prompt. Put every fact it needs there.\n- Delegate the gathering, not the answer. The sub-agent returns raw findings; you write the final answer for the user from them, with their full detail. Do not just repeat its result.\n- A sub-agent cannot ask the user. For work that needs the user's approval, have it return its proposals, then ask the user yourself.\n- Start at most {SubAgentLimit} sub-agents on your own per user request. When the user explicitly asks for sub-agents, set user_asked and start as many as the user wants.");
        }

        if (UseMemory && _userSettings.Memory)
        {
            prompt.Append(MemoryText());
        }

        var projectInstructionsPath = Path.Combine(_sessionData.WorkspaceRoot ?? "", ProjectInstructionsFile);
        var configInstructionsPath = Path.Combine(_sessionData.WorkspaceRoot ?? "", _sessionData.ConfigFolder, ProjectInstructionsFile);
        var globalInstructionsPath = Path.Combine(_sessionData.AppFolder, _sessionData.ConfigFolder, ProjectInstructionsFile);

        var globalInstructions = string.Empty;
        bool isGlobalTooBig = false;
        if (ReadInstructions(globalInstructionsPath, inWorkspace: false) is { } globalText)
        {
            globalInstructions = globalText;
            if (globalInstructions.Length > _maxProjectInstructionsChars)
            {
                _ui.ShowWarning($"Global AGENTS.md file at {globalInstructionsPath} is larger than the allowed {_maxProjectInstructionsChars}. The global instructions file should be kept as brief as possible. Model skip reading the file.");
                prompt.Append($"\n\nGlobal instructions file is too large. User has been warned. Do not read file!");
                isGlobalTooBig = true;
            }
            else
            {
                prompt.Append($"\n\nGlobal instructions from {globalInstructionsPath} - {globalInstructions}. Follow only those that do not conflict with Project Instructions below:");
            }
        }

        string? projectInstructions = ReadInstructions(projectInstructionsPath, inWorkspace: true);
        if (projectInstructions != null)
        {
            var totalPromptText = projectInstructions;
            if (!isGlobalTooBig)
            {
                totalPromptText = projectInstructions + globalInstructions;
            }
            if (totalPromptText.Length > _maxProjectInstructionsChars)
            {
                var gLength = isGlobalTooBig ? 0 : globalInstructions.Length;
                _ui.ShowWarning($"Your AGENTS.md files total size - global at {globalInstructionsPath} + project at {projectInstructionsPath} - is larger than {_maxProjectInstructionsChars} characters which limts the size of your model remaining context");
                projectInstructions = projectInstructions[..(_maxProjectInstructionsChars - gLength)] + $"\n[cut at {_maxProjectInstructionsChars - gLength} chars; read_file {projectInstructionsPath} for the rest of the project specific instructions]";
            }
        }

        if (!SamePath(configInstructionsPath, globalInstructionsPath) && ReadInstructions(configInstructionsPath, inWorkspace: true) is { } configInstructions)
        {
            var room = _maxProjectInstructionsChars - (isGlobalTooBig ? 0 : globalInstructions.Length) - (projectInstructions?.Length ?? 0);
            var overrideNote = projectInstructions is null ? "" : $" Project instructions from {projectInstructionsPath} override them where they conflict.";
            if (room <= 0)
            {
                _ui.ShowWarning($"Project instructions at {configInstructionsPath} skipped: the other AGENTS.md files already use the {_maxProjectInstructionsChars} character limit.");
                prompt.Append($"\n\nMore project instructions are in {configInstructionsPath}, left out for size. read_file it when you need them.{overrideNote}");
            }
            else
            {
                if (configInstructions.Length > room)
                {
                    _ui.ShowWarning($"Your AGENTS.md files total size - global at {globalInstructionsPath} + project at {projectInstructionsPath} + {configInstructionsPath} - is larger than {_maxProjectInstructionsChars} characters which limts the size of your model remaining context");
                    configInstructions = configInstructions[..room] + $"\n[cut at {room} chars; read_file {configInstructionsPath} for the rest of these project instructions]";
                }
                prompt.Append($"\n\nProject instructions from {configInstructionsPath}, follow them.{overrideNote}\n{configInstructions}");
            }
        }

        if (projectInstructions is not null)
        {
            prompt.Append($"\n\nProject instructions from {projectInstructionsPath}, follow them:\n{projectInstructions}");
        }

        prompt.Append(HandoffText());
        if (UseSkills)
        {
            string skillsList = _sessionData.Skills.PromptList(_contextSize);
            prompt.Append(skillsList);
            if (skillsList.Length > 0
                && _sessionData.Skills.Find("html-preview") is not null
                && !_sessionData.Skills.DroppedFromPrompt.Contains("html-preview", StringComparer.OrdinalIgnoreCase))
            {
                prompt.Append("\n- When the user asks for documentation, guides, or tables to copy-paste into wikis or rich-text editors without Markdown support (such as Confluence, SharePoint, Word, or Google Docs), or asks for a browser preview, call use_skill with html-preview first.");
            }
        }
        if (_sessionData.Headless != null)
        {
            prompt.Append(HeadlessNote);
        }
        return prompt.ToString();
    }

    private string MemoryText()
    {
        var text = new StringBuilder("\n\nMemory:\n- The memory tool keeps facts across sessions. scope global = every workspace on this computer, workspace = only this workspace.\n- Save only when the user asks you to remember something. If the user did not say global or workspace, ask with ask_user_question first.\n- One memory = one short fact or note with a short title. Saving the same title again updates it. Remove outdated memories with forget.\n- The lists below are titles only. When a title looks relevant to the task, read it with memory read (scope and title) before you answer.");
        foreach (var scope in new[] { MemoryScope.Global, MemoryScope.Workspace })
        {
            var folder = MemoryStore.Folder(_sessionData, scope);
            var index = MemoryStore.IndexText(folder);
            var name = scope == MemoryScope.Global ? "Global" : "Workspace";
            text.Append(index.Length == 0 ? $"\n{name} memories ({folder}): none" : $"\n{name} memories ({folder}):\n{index}");
        }
        return text.ToString();
    }

    private string HandoffText()
    {
        var path = HandoffPath();
        if (!UseHandoff || ReadInstructions(path, inWorkspace: true) is not { } handoff)
        {
            return "";
        }
        if (handoff.Length > _maxProjectInstructionsChars)
        {
            handoff = handoff[.._maxProjectInstructionsChars] + $"\n[cut at {_maxProjectInstructionsChars} chars; read_file {path} for the rest]";
        }
        return $"\n\nHandoff from a previous session, in {path}. Continue the work from it:\n{handoff}";
    }

    private string? ReadInstructions(string path, bool inWorkspace)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            if (inWorkspace && _sessionData.WorkspaceRoot is { } root)
            {
                string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
                if (Tools.ToolContext.IsLink(path) || (!SamePath(folder, root) && Tools.ToolContext.IsLink(folder)))
                {
                    _ui.ShowWarning($"{path} is a link. solv does not read linked instruction files in the workspace.");
                    return null;
                }
                if (WorkspaceIgnores.BlocksPath(root, path))
                {
                    return null;
                }
            }
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _ui.ShowWarning($"Could not read {path}: {e.Message}");
            return null;
        }
    }

    private string HandoffPath()
    {
        var path = Path.Combine(_sessionData.WorkspaceRoot ?? "", _sessionData.ConfigFolder, HandoffFile);
        var oldPath = Path.Combine(_sessionData.WorkspaceRoot ?? "", HandoffFile);
        return File.Exists(path) || !File.Exists(oldPath) ? path : oldPath;
    }

    private static bool SamePath(string first, string second) => Path.GetFullPath(first).Equals(Path.GetFullPath(second), ToolContext.PathComparison);

    public void CheckHandoff()
    {
        _handoffLoaded = UseHandoff && File.Exists(HandoffPath());
    }

    public void ShowHandoffNote()
    {
        if (_handoffLoaded)
        {
            _handoffLoaded = false;
            _ui.ShowInfo($"Handoff found and added to the context. It is now safe to delete {HandoffPath()}.");
        }
    }

    private string ModeLine()
    {
        var riskSet = _sessionData.GetCurrentSessionRiskSet;
        return $"{riskSet?.SessionMode}: {riskSet?.ModelText}. The user can change it; a [harness] note in a user message tells you the new mode.";
    }
}
