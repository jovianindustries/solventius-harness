namespace SolventiusHarness.UI;

public enum ConfirmAnswer
{
    No,
    Yes,
    Always
}

public static class ConfirmAnswers
{
    public const string Prompt = "Allow? [y/N/a]";
    public const string Choices = "[y/N/a]";

    public static ConfirmAnswer Parse(string? typed)
    {
        return typed?.Trim().ToLowerInvariant() switch
        {
            "y" or "yes" => ConfirmAnswer.Yes,
            "a" or "always" => ConfirmAnswer.Always,
            _ => ConfirmAnswer.No
        };
    }

    public static bool IsAllowed(this ConfirmAnswer answer)
    {
        return answer != ConfirmAnswer.No;
    }

    public static string Label(this ConfirmAnswer answer)
    {
        return answer switch
        {
            ConfirmAnswer.Yes => "allowed",
            ConfirmAnswer.Always => "allowed for this session",
            _ => "denied"
        };
    }
}
