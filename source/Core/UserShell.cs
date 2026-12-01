using System.Text.Json;

using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class UserShell(HarnessSettings settings, SessionData sessionData, HttpClient toolHttp, TurnHistory turn, IUserInterface ui)
{
    public async Task RunAsync(string command, ToolContext? toolContext)
    {
        if (command.Length == 0)
        {
            ui.ShowInfo("!<command> runs the command in the workspace shell. The output goes into the context with your next message.");
            return;
        }
        if (sessionData.GetCurrentSessionRiskSet?.SessionMode == SessionMode.Plan)
        {
            ui.ShowWarning("Plan mode is read-only, so !commands do not run. Switch with /session-mode.");
            return;
        }
        if (sessionData.IsRestricted && !await ConfirmRestrictedAsync(command))
        {
            ui.ShowInfo("Command not run.");
            return;
        }

        using var commandJson = JsonDocument.Parse($"\"{JsonEncodedText.Encode(command)}\"");
        var args = new Dictionary<string, JsonElement>
        {
            ["command"] = commandJson.RootElement.Clone()
        };
        var context = toolContext ?? new ToolContext(settings, sessionData, toolHttp, ui);
        string result;
        try
        {
            result = Secrets.Hide(await new RunShell().RunTool(args, context, ui.GetTurnToken()));
        }
        catch (OperationCanceledException)
        {
            ui.ShowInfo("Command stopped.");
            return;
        }
        catch (Exception e)
        {
            ui.ShowError($"The command could not run: {e.Message}");
            return;
        }
        ui.ShowToolResult("run_shell", result, ResultView.Full);
        string output = string.Join('\n', result.Split('\n').Where(line => line.Trim().Length > 0));
        turn.Carry($"[harness] The user ran this command themselves: {command}\n{output}");
    }

    private async Task<bool> ConfirmRestrictedAsync(string command)
    {
        try
        {
            var answer = await ui.ConfirmAsync($"Restricted mode: the output of this command goes to the model.\n{TerminalText.Visible(command)}", Risk.Destructive, ui.GetTurnToken());
            return answer.IsAllowed();
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
