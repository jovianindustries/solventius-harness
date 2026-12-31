using System.Text.Json;

using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public class ToolApproval
{
    public const string NotPreApproved = "refused: this needs the user's approval, and the user did not allow it for this sub-agent. Do not try another way; describe in your answer what you would do instead.";

    public const string NobodyToAsk = "refused: this needs the user's approval, and nobody is there to give it (non-interactive run). Do not try another way; describe in your answer what you would do instead.";

    private readonly SessionData _sessionData;
    private readonly IUserInterface _ui;
    private readonly Func<string, CancellationToken, Task<ShellVerdict>>? _classifyShell;

    public ToolApproval(SessionData sessionData, IUserInterface ui, Func<string, CancellationToken, Task<ShellVerdict>>? classifyShell = null)
    {
        _sessionData = sessionData;
        _ui = ui;
        _classifyShell = classifyShell;
    }

    public async Task<(bool isApproved, string message)> ResolveAsync(ITool tool, Dictionary<string, JsonElement> args, string functionArguments, ToolContext context, CancellationToken ct, string? asker = null, bool? preApproved = null)
    {
        SessionData.SessionRisk riskSet = _sessionData.GetCurrentSessionRiskSet!;
        Decision riskDecision = _sessionData.GetDecisionForRisk(tool is Memory && Memory.IsReadOnly(args) ? Risk.ReadOnly : tool.Risk);
        string? blockedMention = tool is RunShell ? RunShell.BlockedPathIn(args, context) : null;
        bool escalated = tool is RunShell && (context.PathRefused || blockedMention != null);
        if (riskDecision == Decision.Allow && escalated)
        {
            riskDecision = Decision.Ask;
        }
        string? untrusted = _sessionData.UntrustedSource is { } source && IsSink(tool, args, context) ? source : null;
        if (untrusted != null && riskSet.SessionMode == SessionMode.Full)
        {
            _ui.ShowWarning($"Untrusted content from {untrusted} is in the context, and {tool.Name} runs without asking (Full mode). /clear removes it.");
            untrusted = null;
        }
        if (riskDecision == Decision.Allow && untrusted != null)
        {
            riskDecision = Decision.Ask;
        }
        string? classifierReason = null;
        if (riskDecision == Decision.Allow && tool is RunShell && riskSet.SessionMode == SessionMode.Auto && !RunShell.IsReadOnlyCommand(args, context))
        {
            bool approved = ApprovalKey(tool, args) is { } key && IsApproved(key);
            ShellVerdict? verdict = !approved && _classifyShell != null && RunShell.CommandOf(args) is { Length: > 0 } command ? await _classifyShell(command, ct) : null;
            if (verdict is not { Allow: true })
            {
                riskDecision = Decision.Ask;
                classifierReason = verdict?.Reason;
                escalated = !string.IsNullOrEmpty(classifierReason);
            }
        }
        if (riskDecision == Decision.Allow && tool is WebFetch && riskSet.SessionMode is SessionMode.Manual or SessionMode.Plan)
        {
            riskDecision = Decision.Ask;
        }
        bool sendsOut = context.Settings.UserSettings.Private && tool is WebFetch or WebSearch or Mcp.McpTool;
        if (sendsOut && riskDecision == Decision.Allow)
        {
            riskDecision = Decision.Ask;
        }
        escalated |= sendsOut;
        bool globalSkill = WritesGlobalSkill(tool, args, context);
        if (riskDecision == Decision.Allow && globalSkill)
        {
            riskDecision = Decision.Ask;
        }
        bool steersLater = _sessionData.IsRestricted && SteersLaterSessions(tool, args, context);
        if (riskDecision == Decision.Allow && steersLater)
        {
            riskDecision = Decision.Ask;
        }

        switch (riskDecision)
        {
            case Decision.Block:
                return (false, $"blocked: {riskSet.SessionMode} is read-only. No changes are allowed! Do not try another tool to make this change; describe what you would change instead..");
            case Decision.Ask:
                string? approvalKey = globalSkill || sendsOut || steersLater || (untrusted != null && tool is WebFetch) ? null : ApprovalKey(tool, args);
                if (_sessionData.Headless is { } headless)
                {
                    return headless.AllowAll ? (true, string.Empty) : (false, NobodyToAsk);
                }
                if (preApproved is { } approved)
                {
                    return approved && !escalated && !globalSkill && !steersLater && untrusted == null ? (true, string.Empty) : (false, NotPreApproved);
                }
                if (approvalKey != null && IsApproved(approvalKey) && (untrusted == null || _sessionData.ApprovedWhileUntrusted.Contains(approvalKey)))
                {
                    return (true, string.Empty);
                }
                var description = tool.Describe(args, context) ?? functionArguments;
                if (globalSkill)
                {
                    description = $"global skill, loads in every project: {description}{GlobalSkillPreview(tool, args)}";
                }
                if (sendsOut)
                {
                    description = $"{description}\nprivate is on: this sends text out of your machine";
                }
                if (steersLater)
                {
                    description = $"{description}\nRestricted mode: this changes what the model reads in later sessions (memory, skills, AGENTS.md, HANDOFF.md)";
                }
                if (blockedMention != null)
                {
                    description = $"{description}\nmentions a path blocked by .solv/.ignore: {blockedMention}";
                }
                if (untrusted != null)
                {
                    description = $"{description}\nuntrusted content from {untrusted} is in the context and may have asked for this (/clear removes it)";
                }
                if (!string.IsNullOrEmpty(classifierReason))
                {
                    description = $"{description}\nclassifier: {classifierReason}";
                }
                if (!string.IsNullOrEmpty(asker))
                {
                    description = $"{asker}\n{description}";
                }
                ConfirmAnswer answer = await _ui.ConfirmAsync(TerminalText.Visible(description), tool.Risk, ct);
                if (!answer.IsAllowed())
                {
                    return (false, "cancelled: user declined");
                }
                if (answer == ConfirmAnswer.Always && approvalKey != null)
                {
                    _sessionData.Approvals.Add(approvalKey);
                    if (untrusted != null)
                    {
                        _sessionData.ApprovedWhileUntrusted.Add(approvalKey);
                    }
                }
                return (true, string.Empty);
            case Decision.Allow:
            default:
                return (true, string.Empty);
        }
    }

    public bool CouldAsk(IEnumerable<ITool> tools)
    {
        SessionMode mode = _sessionData.GetCurrentSessionRiskSet!.SessionMode;
        foreach (ITool tool in tools)
        {
            Decision decision = _sessionData.GetDecisionForRisk(tool.Risk);
            if (decision == Decision.Ask
                || decision == Decision.Allow && tool is RunShell && mode == SessionMode.Auto
                || decision == Decision.Allow && tool is WebFetch && mode is SessionMode.Manual or SessionMode.Plan)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsApproved(string key)
    {
        return _sessionData.Approvals.Contains(key);
    }

    private static bool WritesGlobalSkill(ITool tool, Dictionary<string, JsonElement> args, ToolContext context)
    {
        if (tool is not (CreateFile or EditFile or DeleteFileOrFolder))
        {
            return false;
        }
        var toolArgs = new ToolArgs(args);
        var path = toolArgs.OptionalString("path", "");
        return toolArgs.Error == null && context.TargetsGlobalSkills(path, orHoldsThem: tool is DeleteFileOrFolder);
    }

    private static readonly string[] SteeringFiles = ["AGENTS.md", "HANDOFF.md"];
    private static readonly string[][] SteeringFolders = [[".agents", "skills"], [AppFolder.ConfigFolder, MemoryStore.FolderName]];

    public static bool SteersLaterSessions(ITool tool, Dictionary<string, JsonElement> args, ToolContext context)
    {
        if (tool is Memory)
        {
            return !Memory.IsReadOnly(args);
        }
        if (tool is not (CreateFile or EditFile or DeleteFileOrFolder) || context.SessionData.WorkspaceRoot is not { } root)
        {
            return false;
        }
        if (WritesGlobalSkill(tool, args, context))
        {
            return true;
        }
        var toolArgs = new ToolArgs(args);
        var path = toolArgs.OptionalString("path", "");
        if (toolArgs.Error != null || path.Length == 0)
        {
            return false;
        }
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, path));
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException)
        {
            return false;
        }
        string rel = Path.GetRelativePath(root, full);
        string[] rawParts = rel.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string[] parts = [.. rawParts.Select(part => part == ".." ? part : part.TrimEnd('.', ' '))];
        if (parts.Length > 0 && SteeringFiles.Any(name => parts[^1].Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }
        if (parts.Length > 0 && parts[0] == "..")
        {
            return false;
        }
        return SteeringFolders.Any(folder => (tool is DeleteFileOrFolder || parts.Length >= folder.Length)
            && parts.Zip(folder).All(pair => pair.First.Equals(pair.Second, ToolContext.PathComparison)));
    }

    public static bool IsSink(ITool tool, Dictionary<string, JsonElement> args, ToolContext context)
    {
        return tool switch
        {
            RunShell => !RunShell.IsReadOnlyCommand(args, context),
            WebFetch => new ToolArgs(args).OptionalString("url", "") is not { Length: > 0 } url || !context.SessionData.KnownUrls.Contains(url),
            Mcp.McpTool mcp => !mcp.ReadOnlySetting,
            _ => SteersLaterSessions(tool, args, context)
        };
    }

    private static string GlobalSkillPreview(ITool tool, Dictionary<string, JsonElement> args)
    {
        var toolArgs = new ToolArgs(args);
        string preview;
        if (tool is CreateFile)
        {
            string content = toolArgs.OptionalString("content", "");
            if (toolArgs.Error != null)
            {
                return "";
            }
            preview = content.Length > 0 ? $"\n\n{content}" : "";
        }
        else if (tool is EditFile)
        {
            if (toolArgs.Has("edits"))
            {
                var items = toolArgs.Array("edits");
                if (toolArgs.Error != null)
                {
                    return "";
                }
                var parts = new List<string>(items.Count);
                foreach (var item in items)
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("old_string", out var oldEl) || oldEl.ValueKind != JsonValueKind.String
                        || !item.TryGetProperty("new_string", out var newEl) || newEl.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }
                    parts.Add($"\n\nreplace:\n{oldEl.GetString()}\n\nwith:\n{newEl.GetString()}");
                }
                preview = string.Concat(parts);
            }
            else
            {
                string oldText = toolArgs.OptionalString("old_string", "");
                string newText = toolArgs.OptionalString("new_string", "");
                if (toolArgs.Error != null)
                {
                    return "";
                }
                preview = oldText.Length > 0 ? $"\n\nreplace:\n{oldText}\n\nwith:\n{newText}" : "";
            }
        }
        else
        {
            return "";
        }
        return new string(preview.Where(c => c is '\n' or '\t' || !char.IsControl(c)).ToArray());
    }

    private static string? ApprovalKey(ITool tool, Dictionary<string, JsonElement> args)
    {
        if (tool is not RunShell)
        {
            return tool.Name;
        }
        return RunShell.CommandOf(args) is { Length: > 0 } command ? $"{tool.Name}: {command}" : null;
    }
}
