using SolventiusHarness.Tools;

namespace SolventiusHarness.Core;

public enum SessionMode
{
    Manual,
    Plan,
    Edit,
    Auto,
    Full,
    Restricted
}

public enum Decision
{
    Allow,
    Ask,
    Block
}

public class SessionData
{
    private SessionRisk? _currentSessionRiskSet;
    private string? _wokspaceRoot;

    public readonly string ConfigFolder = Core.AppFolder.ConfigFolder;
    public string AppFolder { get; set; } = Core.AppFolder.Current;
    public string GlobalSkillsFolder => Path.Combine(AppFolder, ConfigFolder, "skills");
    public string UserSkillsFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agents", "skills");
    public Action<SessionMode>? SessionModeChanged;
    public SessionMode? ModeBeforePlan { get; set; }

    private readonly CancellationTokenSource _quit = new();

    public SessionData()
    {
        ConfigGuard = new ConfigGuard(this);
    }

    public ConfigGuard ConfigGuard { get; }

    public string? SessionId { get; private set; } = SessionStore.NewId();
    public string? SessionTitle { get; set; }
    public DateTimeOffset SessionCreated { get; private set; } = DateTimeOffset.UtcNow;
    public SessionStore? History { get; set; }
    public SessionRecord? PendingResume { get; set; }
    public CancellationToken QuitToken => _quit.Token;
    public bool QuitRequested => _quit.IsCancellationRequested;
    public event Action? Ended;
    public event Action<string?>? WorkspaceChanged;
    public SessionUsage Usage { get; } = new();
    public SkillCatalog Skills { get; } = new();
    public Tools.DeferredTools DeferredTools { get; } = new();
    public DisabledTools DisabledTools { get; } = new();
    public Scheduler Scheduler { get; } = new();
    public SessionApprovals Approvals { get; } = new();
    public FileLocks FileLocks { get; } = new();
    public HeadlessOptions? Headless { get; set; }
    public bool SameMachineModelsAllowed { get; set; }
    public bool SubAgentsPreApproved { get; set; }
    public SessionMode? SubAgentsPreApprovedMode { get; set; }
    public string? WorkspaceRoot
    {
        get => _wokspaceRoot;
        set
        {
            var root = value == null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            if (root == _wokspaceRoot)
            {
                return;
            }
            _wokspaceRoot = root;
            WorkspaceChanged?.Invoke(root);
        }
    }

    public SessionRisk? GetCurrentSessionRiskSet
    {
        get => _currentSessionRiskSet ?? _sessionRiskSets.FirstOrDefault(m => m.SessionMode == SessionMode.Auto);
    }

    public IReadOnlyList<SessionRisk> SessionRiskSets => _sessionRiskSets;

    private readonly List<SessionRisk> _sessionRiskSets =
    [
        new()
        {
            SessionMode = SessionMode.Manual,
            ModelText = "you may read freely; every file change, shell command and web_fetch waits for the user's approval, and a declined call returns \"cancelled: user declined\"",
            Description = "reads freely, asks before every change, command or web page",
            BlocksDict = new Dictionary<Risk, Decision>
            {
                { Risk.ReadOnly, Decision.Allow },
                { Risk.Write, Decision.Ask },
                { Risk.Destructive, Decision.Ask }
            }
        },
        new()
        {
            SessionMode = SessionMode.Plan,
            ModelText = "read-only; tools that change files or run commands are blocked, and web_fetch asks the user. Look around and propose a plan, do not try to make changes",
            Description = "reads only, blocks every change and command, asks before a web page; for looking around and proposing",
            BlocksDict = new Dictionary<Risk, Decision>
            {
                { Risk.ReadOnly, Decision.Allow },
                { Risk.Write, Decision.Block },
                { Risk.Destructive, Decision.Block }
            }
        },
        new()
        {
            SessionMode = SessionMode.Edit,
            ModelText = "you may read, create and edit files freely; deleting files and shell commands wait for the user's approval",
            Description = "creates and edits files freely, asks before deleting or running commands",
            BlocksDict = new Dictionary<Risk, Decision>
            {
                { Risk.ReadOnly, Decision.Allow },
                { Risk.Write, Decision.Allow },
                { Risk.Destructive, Decision.Ask }
            }
        },
        new()
        {
            SessionMode = SessionMode.Auto,
            ModelText = "tools run without asking; file tools stay inside the workspace; a classifier model checks shell commands that are not plainly read-only, and risky ones wait for the user's approval; after web or MCP results enter the conversation, such commands, new web addresses and memory writes wait for the user's approval",
            Description = "changes files in the workspace without asking; a classifier model checks shell commands and asks you about risky ones; after web or MCP content, commands ask (default)",
            BlocksDict = new Dictionary<Risk, Decision>
            {
                { Risk.ReadOnly, Decision.Allow },
                { Risk.Write, Decision.Allow },
                { Risk.Destructive, Decision.Allow }
            }
        },
        new()
        {
            SessionMode = SessionMode.Full,
            ModelText = "tools run without asking; you may use paths outside the workspace when the task needs it",
            Description = "like Auto, and file tools may also work outside the workspace",
            BlocksDict = new Dictionary<Risk, Decision>
            {
                { Risk.ReadOnly, Decision.Allow },
                { Risk.Write, Decision.Allow },
                { Risk.Destructive, Decision.Allow }
            }
        },
        new()
        {
            SessionMode = SessionMode.Restricted,
            ModelText = "tools run without asking, but run_shell, MCP tools and session mode changes are not available; file tools stay inside the workspace, and writes to memory, skills, AGENTS.md and HANDOFF.md wait for the user's approval",
            Description = "like Auto without the shell, MCP tools or mode changes by the model; for files that must stay private (leave with /session-mode)",
            BlocksDict = new Dictionary<Risk, Decision>
            {
                { Risk.ReadOnly, Decision.Allow },
                { Risk.Write, Decision.Allow },
                { Risk.Destructive, Decision.Allow }
            }
        }
    ];

    public bool IsRestricted => GetCurrentSessionRiskSet?.SessionMode == SessionMode.Restricted;

    private string? _untrustedSource;

    public KnownUrls KnownUrls { get; } = new();
    public SessionApprovals ApprovedWhileUntrusted { get; } = new();

    public string? UntrustedSource => Volatile.Read(ref _untrustedSource);
    public bool HasUntrustedInput => UntrustedSource != null;

    public void MarkUntrusted(string source)
    {
        Interlocked.CompareExchange(ref _untrustedSource, source, null);
    }

    public void ClearUntrusted()
    {
        Volatile.Write(ref _untrustedSource, null);
        ApprovedWhileUntrusted.Clear();
    }

    public static bool RemovesTool(SessionMode mode, ITool tool)
    {
        return mode == SessionMode.Restricted && tool is RunShell or Mcp.McpTool or EnterPlanMode or ExitPlanMode;
    }

    public bool ToolRemoved(ITool tool)
    {
        return RemovesTool(GetCurrentSessionRiskSet?.SessionMode ?? SessionMode.Auto, tool)
            || Headless != null && tool is AskUserQuestion or EnterPlanMode or ExitPlanMode or ScheduleWakeup or Cron
            || DisabledTools.Contains(tool.Name);
    }

    public bool SetSessionMode(SessionMode mode)
    {
        var riskSet = _sessionRiskSets.FirstOrDefault(s => s.SessionMode == mode);
        if (riskSet == null)
        {
            return false;
        }

        bool leavesRestricted = IsRestricted && mode != SessionMode.Restricted;
        _currentSessionRiskSet = riskSet;
        if (leavesRestricted)
        {
            Scheduler.Clear();
        }
        SessionModeChanged?.Invoke(mode);
        return true;
    }

    public Warning? ApplyDefaultMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        string? name = Enum.GetNames<SessionMode>().FirstOrDefault(n => string.Equals(n, value.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name == null)
        {
            return Warning.DefaultModeUnknown(value, string.Join(", ", Enum.GetNames<SessionMode>().Where(n => n != nameof(SessionMode.Full))));
        }
        var mode = Enum.Parse<SessionMode>(name);
        if (mode == SessionMode.Full)
        {
            return Warning.DefaultModeFullNotAllowed;
        }
        SetSessionMode(mode);
        return null;
    }

    public void NewSession()
    {
        UseSession(SessionStore.NewId(), null, DateTimeOffset.UtcNow);
    }

    public void UseSession(string id, string? title, DateTimeOffset created)
    {
        SessionId = id;
        SessionTitle = title;
        SessionCreated = created;
    }

    public void RequestQuit()
    {
        _quit.Cancel();
    }

    public void End()
    {
        Ended?.Invoke();
    }

    public static readonly SessionMode[] CycleOrder = [SessionMode.Manual, SessionMode.Edit, SessionMode.Auto, SessionMode.Plan];

    public SessionMode CycleMode()
    {
        var current = GetCurrentSessionRiskSet?.SessionMode ?? SessionMode.Auto;
        if (current == SessionMode.Restricted)
        {
            return current;
        }
        int index = Array.IndexOf(CycleOrder, current);
        var next = CycleOrder[(index + 1) % CycleOrder.Length];
        SetSessionMode(next);
        return next;
    }

    public Decision GetDecisionForRisk(Risk risk)
    {
        return GetCurrentSessionRiskSet?.BlocksDict?[risk] ?? throw new ArgumentNullException(risk.ToString());
    }

    public class SessionRisk
    {
        public SessionMode SessionMode;
        public string Description = "";
        public string ModelText = "";
        public Dictionary<Risk, Decision>? BlocksDict = new();
    }
}