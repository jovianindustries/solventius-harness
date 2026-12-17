namespace SolventiusHarness;

public static class Commands
{
    public const string Exit = "exit";
    public const string Quit = "quit";
    public const string ModelSelect = "model";
    public const string Help = "help";
    public const string Reset = "reset";
    public const string Clear = "clear";
    public const string SessionSelect = "session-mode";
    public const string SetWorkspace = "set-workspace";
    public const string Thinking = "thinking";
    public const string AutoCompact = "auto-compact";
    public const string Export = "export";
    public const string Cost = "cost";
    public const string Compact = "compact";
    public const string Context = "context";
    public const string Skills = "skills";
    public const string Setup = "setup";
    public const string Approvals = "approvals";
    public const string Revoke = "revoke";
    public const string Update = "update";
    public const string Resume = "resume";
    public const string Continue = "continue";
    public const string DeleteSession = "delete-session";
    public const string SaveDefaults = "save-defaults";
    public const string Loop = "loop";
    public const string Changelog = "changelog";
    public const string Btw = "btw";
    public const string AgentLog = "agent-log";
    public const string SubAgents = "sub-agents";
    public const string Restart = "restart";
    public const string Mcp = "mcp";
    public const string Tools = "tools";
}

public static class Arguments
{
    public const string ModelSelect = "--model";
    public const string Workspace = "--workspace";
    public const string Help = "--help";
    public const string SelfTest = "--selftest";
    public const string Version = "--version";
    public const string Setup = "--setup";
    public const string Update = "--update";
    public const string Resume = "--resume";
    public const string Continue = "--continue";
    public const string Prompt = "--prompt";
    public const string Approval = "--approval";
    public const string Quiet = "--quiet";
    public const string NoLog = "--no-log";
    public const string MaxSteps = "--max-steps";
    public const string Timeout = "--timeout";
    public const string WallTimeout = "--wall-timeout";
    public const string HeadlessSubAgents = "--sub-agents";
    public const string Json = "--json";
}