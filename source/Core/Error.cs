namespace SolventiusHarness.Core;

public record Error(string Message)
{
    public static Error None => new("");
    public static Error ModelNotConfigured => new("Model misconfigured in the settings.json");
    public static Error NoModelsAvailable => new("No models available in settings.json. Add at least one!");
    public static Error ModelEnpointNotConfigured => new("Model endpoint misconfigured in settings.json");
    public static Error MaxTokensLargerThanContext => new("max_tokens must be smaller than context_size in settings.json; ignoring max_tokens");
    public static Error InvalidSettingsFile(string path, string details) => new($"Settings file {path} is not valid JSON, fix it and start again: {details}");
    internal static Error UnauthorizedAccess(string path, string message) => new($"Unable to access {path} : {message}");
}

public record Warning(string Message)
{
    public static Warning None => new("");
    public static Warning ReachedMaxAgenticTurns(int steps) => new($"Reached {steps} agent turns, asking for a final answer...");
    public static Warning HeadlessNoSettings(string path) => new($"solv has no settings yet. Run solv once without {Arguments.Prompt} to set it up, or create and edit {path} by hand.");
    public static Warning HeadlessAllowAll => new($"{Arguments.Approval} {HeadlessOptions.AllowAllValue}: every tool runs without approval, also shell commands that name blocked paths, tools that send text out while private is on, and writes to global skills.");
    public static Warning ReplyCutOff(int? maxTokens) => new($"The answer was cut off at the token limit{(maxTokens is { } max ? $" (max_tokens {max})" : "")}. Ask the model to continue, or raise max_tokens in settings.json.");
    public static Warning SettingsFileCreated(string path) => new($"Settings file is missing, creating one with default values: {path}");
    public static Warning BackendEndpointInvalid(string? name) => new($"Backend '{name}' in settings.json has no valid endpoint; it is skipped.");
    public static Warning BackendNotAnswering(string? name, int seconds) => new($"Backend '{name}' did not answer within {seconds} s; its models are not available.");
    public static Warning DuplicateModelId(string id, string? kept, string? hidden) => new($"Model '{id}' is on backends '{kept}' and '{hidden}'; solv uses the one on '{kept}'. Rename it on one server to use both.");
    public static Warning BackendHasNoModels(string? name, string? reason = null) => new(string.IsNullOrWhiteSpace(reason) ? $"Backend '{name}' lists no models (server down or empty)." : $"Backend '{name}' lists no models: {reason}");
    public static Warning BackendNotDetected(string? name) => new($"Backend '{name}' could not be detected (server down, or not a known type); only models from user_models can be used.");
    public static Warning CompactionRepeats(int trigger) => new($"Compaction ran on two steps in a row and the conversation is still above {trigger} tokens; automatic compaction is paused until your next message. Use /compact or /clear if needed.");
    public static Warning CompactAtAboveBudget(string model, int compactAt, int budget) => new($"Model '{model}': compact_at {compactAt} leaves too little room for an answer; compaction will start at {budget} tokens instead.");
    public static Warning ContextSizeMismatch(string model, int settings, int server) => new($"Model '{model}': context_size {settings} in settings.json differs from the server's {server}; using {settings}.");
    public static Warning SavedModelNotAvailable(string model) => new($"The saved model '{model}' is not available now (server down or model removed); pick one with /model.");
    public static Warning ApiKeyMissing(string? name, string? variable) => new($"Backend '{name}': no API key found{(string.IsNullOrWhiteSpace(variable) ? "" : $" (the environment variable {variable} is not set)")}; requests will be rejected. Add one with /setup or --setup.");
    public static Warning ApiKeyInvalid(string? name) => new($"Backend '{name}': API key contains invalid HTTP header characters; skipping the Authorization header.");
    public static Warning KeyCommandFailed(string? name, string reason) => new($"Backend '{name}': key_command failed: {reason}.");
    public static Warning UnknownBackendType(string? id, string type, string validTypes) => new($"Backend '{id}' in settings.json has an unknown type '{type}'. Valid types: {validTypes}. Detecting the type instead.");
    public static Warning DefaultModeUnknown(string value, string validModes) => new($"default_session_mode '{value}' in settings.json is not a known mode. Valid modes: {validModes}. Starting in Auto.");
    public static Warning DefaultModeFullNotAllowed => new("default_session_mode cannot be Full; switch to Full with /session-mode full. Starting in Auto.");
    public static Warning LogFilesNotWritable(string folder, string reason) => new($"enable_logging is on, but the log files cannot be written in {folder}: {reason} This session runs without logs.");
}

public record Info(string Message)
{
    public static Info None => new("");
}