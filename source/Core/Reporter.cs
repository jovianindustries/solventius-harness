using SolventiusHarness.Logger;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class Reporter(IUserInterface ui, ILogger log)
{
    public void Error(string message)
    {
        ui.ShowError(message);
        log.LogError(message);
    }

    public void Error(string message, Exception e)
    {
        ui.ShowError(message);
        log.LogException(e);
    }

    public void Info(string message)
    {
        ui.ShowInfo(message);
        log.LogInfo(message);
    }

    public void Outcome(CompactOutcome outcome)
    {
        if (outcome.Exception != null)
        {
            Error(outcome.Error!, outcome.Exception);
        }
        else
        {
            Error(outcome.Error!);
        }
    }
}
