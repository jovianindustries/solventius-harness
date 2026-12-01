namespace SolventiusHarness.Core;

public class HeadlessOptions
{
    public const string AllowAllValue = "allow-all";
    public const int DefaultTimeoutMinutes = 20;
    public const string StdinPrompt = "-";

    private static readonly string[] ValueArguments = [Arguments.Prompt, Arguments.Approval, Arguments.MaxSteps, Arguments.Timeout, Arguments.WallTimeout, Arguments.Json, Arguments.ModelSelect, Arguments.Workspace];
    private static readonly string[] FlagArguments = [Arguments.Quiet, Arguments.NoLog, Arguments.HeadlessSubAgents];

    public string Prompt { get; private set; } = "";
    public SessionMode Mode { get; private set; } = SessionMode.Auto;
    public bool AllowAll { get; private set; }
    public bool Quiet { get; private set; }
    public bool NoLog { get; private set; }
    public int MaxSteps { get; private set; } = Filters.MaxAgenticTurns;
    public TimeSpan Timeout { get; private set; } = TimeSpan.FromMinutes(DefaultTimeoutMinutes);
    public TimeSpan? WallTimeout { get; private set; }
    public bool SubAgents { get; private set; }
    public string? JsonPath { get; private set; }

    public static string ApprovalValues => string.Join("|", Enum.GetNames<SessionMode>().Select(n => n.ToLowerInvariant()).Append(AllowAllValue));

    public static bool IsRequested(string[] args)
    {
        return args.Contains(Arguments.Prompt) && !args.Contains(Arguments.Help);
    }

    public static (HeadlessOptions? Options, string? Error) Parse(string[] args, Func<string> readStdin)
    {
        var options = new HeadlessOptions();
        string? approval = null;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            if (FlagArguments.Contains(name))
            {
                options.Quiet |= name == Arguments.Quiet;
                options.NoLog |= name == Arguments.NoLog;
                options.SubAgents |= name == Arguments.HeadlessSubAgents;
                continue;
            }
            if (!ValueArguments.Contains(name))
            {
                return (null, $"{name} cannot be used with {Arguments.Prompt}. See solv {Arguments.Help} headless.");
            }
            if (i + 1 >= args.Length)
            {
                return (null, $"{name} needs a value. See solv {Arguments.Help} headless.");
            }
            string value = args[++i];
            string? error = name switch
            {
                Arguments.Prompt => options.SetPrompt(value, readStdin),
                Arguments.Approval => SetText(value, v => approval = v),
                Arguments.MaxSteps => options.SetSteps(value),
                Arguments.Timeout => Minutes(name, value, m => options.Timeout = m),
                Arguments.WallTimeout => Minutes(name, value, m => options.WallTimeout = m),
                Arguments.Json => SetText(value, v => options.JsonPath = v),
                _ => null
            };
            if (error != null)
            {
                return (null, error);
            }
        }
        if (approval == null)
        {
            return (null, $"{Arguments.Prompt} needs {Arguments.Approval} <{ApprovalValues}>: it decides what the model may do without asking, because nobody is there to answer.");
        }
        if (approval.Equals(AllowAllValue, StringComparison.OrdinalIgnoreCase))
        {
            options.AllowAll = true;
            options.Mode = SessionMode.Full;
        }
        else if (Enum.TryParse(approval, true, out SessionMode mode) && Enum.IsDefined(mode) && !int.TryParse(approval, out _))
        {
            options.Mode = mode;
        }
        else
        {
            return (null, $"Unknown {Arguments.Approval} value: {approval}. Use one of {ApprovalValues}.");
        }
        if (string.IsNullOrWhiteSpace(options.Prompt))
        {
            return (null, $"{Arguments.Prompt} is empty. Give the task as text, or {StdinPrompt} to read it from stdin.");
        }
        return (options, null);
    }

    private string? SetPrompt(string value, Func<string> readStdin)
    {
        Prompt = value == StdinPrompt ? readStdin() : value;
        return null;
    }

    private string? SetSteps(string value)
    {
        if (!int.TryParse(value, out int steps) || steps < 1)
        {
            return $"{Arguments.MaxSteps} needs a whole number of 1 or more, not {value}.";
        }
        MaxSteps = steps;
        return null;
    }

    private static string? SetText(string value, Action<string> set)
    {
        set(value);
        return null;
    }

    private static string? Minutes(string name, string value, Action<TimeSpan> set)
    {
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double minutes) || !(minutes > 0 && minutes <= 7 * 24 * 60))
        {
            return $"{name} needs a number of minutes greater than 0, not {value}.";
        }
        set(TimeSpan.FromMinutes(minutes));
        return null;
    }
}
