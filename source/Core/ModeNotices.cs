using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public static class ModeNotices
{
    public static void Show(SessionMode mode, IUserInterface ui)
    {
        switch (mode)
        {
            case SessionMode.Full:
                ui.ShowWarning("Full control: the model can read, change and delete files anywhere on this computer, without asking.");
                break;
            case SessionMode.Auto:
                ui.ShowWarning("Auto mode: the model can read, change and delete files in this workspace without asking. A classifier model checks shell commands and asks you about risky ones.");
                break;
            case SessionMode.Edit:
                ui.ShowInfo("Accept Edit mode: The model is allowed to edit files without asking.");
                break;
            case SessionMode.Manual:
                ui.ShowInfo("Manual mode: the model can read the workspace, but requires user approval for modifications.");
                break;
            case SessionMode.Restricted:
                ui.ShowInfo("Restricted mode: no shell, no MCP tools, and the model cannot change the mode. File tools stay in the workspace and skip what .solv/.ignore blocks. Writes to memory, skills, AGENTS.md and HANDOFF.md ask first. Leave with /session-mode.");
                break;
            case SessionMode.Plan:
                ui.ShowInfo("Plan mode: during the plan mode, the entire workspace is in readonly mode.");
                break;
        }
    }
}
