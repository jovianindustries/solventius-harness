using SolventiusHarness.Core;

namespace SolventiusHarness.Logger;

public interface ILogger
{
    public bool IsLogEnabled { get; set; }
    public void LogInfo(Info i);
    public void LogInfo(string s);
    public void LogWarning(Warning w);
    public void LogError(Error e);
    public void LogError(string s);
    public void LogException(Exception e);
    public void LogTranscript(string kind, string text);
}
