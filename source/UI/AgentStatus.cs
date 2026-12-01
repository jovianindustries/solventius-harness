namespace SolventiusHarness.UI;

public enum AgentState
{
    Running,
    Queued,
    Waiting
}

public record AgentStatus(int Number, string Task, AgentState State, string? CurrentTool, DateTime Started, int? ContextPercent = null, long Tokens = 0);
