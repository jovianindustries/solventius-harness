using SolventiusHarness.Core;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Tests;

public class SessionDataTests
{
    [Fact]
    public void Auto_mode_tells_the_model_that_web_and_mcp_results_make_commands_ask()
    {
        var auto = new SessionData().SessionRiskSets.Single(s => s.SessionMode == SessionMode.Auto);

        Assert.Contains("after web or MCP results", auto.ModelText);
        Assert.Contains("after web or MCP content", auto.Description);
    }

    [Fact]
    public void A_new_session_has_no_untrusted_input()
    {
        Assert.False(new SessionData().HasUntrustedInput);
    }

    [Fact]
    public void Shift_tab_cycling_never_leaves_restricted_mode()
    {
        var session = new SessionData();
        session.SetSessionMode(SessionMode.Restricted);

        Assert.Equal(SessionMode.Restricted, session.CycleMode());
        Assert.Equal(SessionMode.Restricted, session.GetCurrentSessionRiskSet!.SessionMode);
        Assert.DoesNotContain(SessionMode.Restricted, SessionData.CycleOrder);
    }

    [Fact]
    public void Restricted_mode_removes_only_the_shell_mcp_and_mode_tools()
    {
        ITool[] removed = [new RunShell(), new EnterPlanMode(), new ExitPlanMode()];
        ITool[] kept = [new ReadFile(), new EditFile(), new CreateFile(), new DeleteFileOrFolder(), new Grep(), new WebFetch(), new Memory()];

        Assert.All(removed, t => Assert.True(SessionData.RemovesTool(SessionMode.Restricted, t), t.Name));
        Assert.All(kept, t => Assert.False(SessionData.RemovesTool(SessionMode.Restricted, t), t.Name));
        Assert.All(removed, t => Assert.False(SessionData.RemovesTool(SessionMode.Auto, t), t.Name));
    }

    [Fact]
    public void Restricted_mode_allows_every_risk_like_auto()
    {
        var session = new SessionData();
        session.SetSessionMode(SessionMode.Restricted);

        Assert.All(Enum.GetValues<Risk>(), r => Assert.Equal(Decision.Allow, session.GetDecisionForRisk(r)));
    }

    [Fact]
    public void Restricted_can_be_the_default_mode()
    {
        var session = new SessionData();

        Assert.Null(session.ApplyDefaultMode("restricted"));
        Assert.True(session.IsRestricted);
    }

    [Fact]
    public void Leaving_restricted_mode_clears_scheduled_jobs()
    {
        var session = new SessionData();
        session.SetSessionMode(SessionMode.Restricted);
        session.Scheduler.StartLoop(TimeSpan.FromMinutes(10), "cat secrets");

        session.SetSessionMode(SessionMode.Restricted);
        Assert.NotNull(session.Scheduler.Loop);
        session.SetSessionMode(SessionMode.Auto);

        Assert.Null(session.Scheduler.Loop);
    }

    [Fact]
    public void Switching_between_other_modes_keeps_scheduled_jobs()
    {
        var session = new SessionData();
        session.SetSessionMode(SessionMode.Auto);
        session.Scheduler.StartLoop(TimeSpan.FromMinutes(10), "build");

        session.SetSessionMode(SessionMode.Edit);

        Assert.NotNull(session.Scheduler.Loop);
    }

    [Fact]
    public void Every_mode_has_a_description_and_a_text_for_the_model()
    {
        foreach (var riskSet in new SessionData().SessionRiskSets)
        {
            Assert.False(string.IsNullOrWhiteSpace(riskSet.Description), riskSet.SessionMode.ToString());
            Assert.False(string.IsNullOrWhiteSpace(riskSet.ModelText), riskSet.SessionMode.ToString());
        }
    }

    [Theory]
    [InlineData(SessionMode.Manual)]
    [InlineData(SessionMode.Plan)]
    public void Manual_and_plan_descriptions_say_web_pages_ask(SessionMode mode)
    {
        var riskSet = new SessionData().SessionRiskSets.Single(s => s.SessionMode == mode);

        Assert.Contains("web page", riskSet.Description);
        Assert.Contains("web_fetch", riskSet.ModelText);
    }

    [Fact]
    public void Auto_description_says_shell_commands_ask()
    {
        var auto = new SessionData().SessionRiskSets.Single(s => s.SessionMode == SessionMode.Auto);

        Assert.Contains("shell", auto.Description);
        Assert.Contains("shell", auto.ModelText);
    }

    [Fact]
    public void Approvals_start_empty()
    {
        Assert.Empty(new SessionData().Approvals);
    }

    [Fact]
    public void Default_mode_is_auto()
    {
        var session = new SessionData();

        Assert.Equal(SessionMode.Auto, session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Theory]
    [InlineData(SessionMode.Manual, Risk.ReadOnly, Decision.Allow)]
    [InlineData(SessionMode.Manual, Risk.Write, Decision.Ask)]
    [InlineData(SessionMode.Manual, Risk.Destructive, Decision.Ask)]
    [InlineData(SessionMode.Plan, Risk.ReadOnly, Decision.Allow)]
    [InlineData(SessionMode.Plan, Risk.Write, Decision.Block)]
    [InlineData(SessionMode.Plan, Risk.Destructive, Decision.Block)]
    [InlineData(SessionMode.Edit, Risk.ReadOnly, Decision.Allow)]
    [InlineData(SessionMode.Edit, Risk.Write, Decision.Allow)]
    [InlineData(SessionMode.Edit, Risk.Destructive, Decision.Ask)]
    [InlineData(SessionMode.Auto, Risk.ReadOnly, Decision.Allow)]
    [InlineData(SessionMode.Auto, Risk.Write, Decision.Allow)]
    [InlineData(SessionMode.Auto, Risk.Destructive, Decision.Allow)]
    [InlineData(SessionMode.Full, Risk.ReadOnly, Decision.Allow)]
    [InlineData(SessionMode.Full, Risk.Write, Decision.Allow)]
    [InlineData(SessionMode.Full, Risk.Destructive, Decision.Allow)]
    public void Mode_table_decides_every_risk(SessionMode mode, Risk risk, Decision expected)
    {
        var session = new SessionData();
        session.SetSessionMode(mode);

        Assert.Equal(expected, session.GetDecisionForRisk(risk));
    }

    [Fact]
    public void Every_mode_has_a_risk_set()
    {
        var session = new SessionData();

        foreach (var mode in Enum.GetValues<SessionMode>())
        {
            Assert.True(session.SetSessionMode(mode), $"{mode} has no risk set");
        }
    }

    [Fact]
    public void Changing_mode_raises_the_event()
    {
        var session = new SessionData();
        var raised = new List<SessionMode>();
        session.SessionModeChanged = raised.Add;

        session.SetSessionMode(SessionMode.Plan);
        session.SetSessionMode(SessionMode.Full);

        Assert.Equal([SessionMode.Plan, SessionMode.Full], raised);
    }

    [Theory]
    [InlineData("Manual", SessionMode.Manual)]
    [InlineData("plan", SessionMode.Plan)]
    [InlineData(" EDIT ", SessionMode.Edit)]
    [InlineData("Auto", SessionMode.Auto)]
    public void Default_mode_from_settings_is_applied(string value, SessionMode expected)
    {
        var session = new SessionData();

        Assert.Null(session.ApplyDefaultMode(value));
        Assert.Equal(expected, session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Missing_default_mode_starts_in_auto_without_warning(string? value)
    {
        var session = new SessionData();

        Assert.Null(session.ApplyDefaultMode(value));
        Assert.Equal(SessionMode.Auto, session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Theory]
    [InlineData("Full")]
    [InlineData("full")]
    public void Full_default_mode_is_refused_and_starts_in_auto(string value)
    {
        var session = new SessionData();

        var warning = session.ApplyDefaultMode(value);

        Assert.NotNull(warning);
        Assert.Contains("cannot be Full", warning.Message);
        Assert.Equal(SessionMode.Auto, session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Theory]
    [InlineData("Plna")]
    [InlineData("3")]
    [InlineData("99")]
    [InlineData("Plan,Full")]
    [InlineData("Plan,Edit")]
    [InlineData("Manual,Plan")]
    public void Unknown_default_mode_warns_and_starts_in_auto(string value)
    {
        var session = new SessionData();

        var warning = session.ApplyDefaultMode(value);

        Assert.NotNull(warning);
        Assert.Contains(value, warning.Message);
        Assert.Contains("Manual, Plan, Edit, Auto", warning.Message);
        Assert.DoesNotContain("Full.", warning.Message);
        Assert.Equal(SessionMode.Auto, session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Fact]
    public void Unknown_mode_is_rejected_without_event()
    {
        var session = new SessionData();
        var raised = false;
        session.SessionModeChanged = _ => raised = true;

        Assert.False(session.SetSessionMode((SessionMode)99));
        Assert.False(raised);
        Assert.Equal(SessionMode.Auto, session.GetCurrentSessionRiskSet!.SessionMode);
    }

    [Fact]
    public void Workspace_root_is_stored_without_trailing_separator()
    {
        var dir = Path.GetTempPath();
        var session = new SessionData { WorkspaceRoot = dir };

        Assert.Equal(Path.TrimEndingDirectorySeparator(dir), session.WorkspaceRoot);
    }

    [Fact]
    public void Workspace_root_is_stored_as_absolute_path()
    {
        var session = new SessionData { WorkspaceRoot = "." };

        Assert.Equal(Path.TrimEndingDirectorySeparator(Directory.GetCurrentDirectory()), session.WorkspaceRoot);
    }

    [Fact]
    public void Workspace_root_can_be_cleared()
    {
        var session = new SessionData { WorkspaceRoot = Path.GetTempPath() };

        session.WorkspaceRoot = null;

        Assert.Null(session.WorkspaceRoot);
    }
}
