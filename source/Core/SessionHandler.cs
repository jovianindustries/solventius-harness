using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Logger;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public class SessionHandler
{
    private readonly SessionData _sessionData;
    private readonly ChatRequest _chatRequest;
    private readonly IUserInterface _ui;
    private readonly UserSettings _userSettings;
    private readonly ILogger _log;

    private bool _saved;
    private bool _titleRequested;
    private bool _saveFailed;
    private const int MaxTitleChars = 60;
    private static readonly TimeSpan TitleTimeout = TimeSpan.FromSeconds(60);
    private const string TitlePrompt = "[harness] Reply with only a short title of 3 to 6 words for this conversation. No quotes, no tools, no explanation.";

    public Task? TitleTask { get; private set; }

    public SessionHandler(SessionData sessionData, ChatRequest chatRequest, IUserInterface ui, UserSettings userSettings, ILogger log)
    {
        _sessionData = sessionData;
        _chatRequest = chatRequest;
        _ui = ui;
        _userSettings = userSettings;
        _log = log;
    }

    public void NewIfSaved()
    {
        if (!_saved)
        {
            return;
        }
        _sessionData.NewSession();
        _saved = false;
        _titleRequested = false;
    }

    public void ShowStart()
    {
        if (_sessionData.History != null && (!_userSettings.SaveSessions || _userSettings.Private))
        {
            _ui.ShowInfo(_userSettings.Private ? "Private: this conversation is not saved, no logs are written, and web and MCP tools ask first." : "This conversation is not saved (save_sessions is off).");
        }
        else if (_sessionData.History != null)
        {
            _ui.ShowInfo($"Conversation {_sessionData.SessionId} (saved after each answer; continue it later with solv --resume {_sessionData.SessionId})");
        }
    }

    public void End()
    {
        if (_saved && _sessionData.History != null)
        {
            _ui.ShowInfo($"Session saved. Resume it with: solv --resume {_sessionData.SessionId}");
        }
        _sessionData.End();
    }

    public void Save(string? activeModel)
    {
        var store = _sessionData.History;
        var history = _chatRequest.Messages;
        if (store == null || history == null || !_userSettings.SaveSessions || _userSettings.Private)
        {
            return;
        }
        if (!history.Skip(1).Any(m => m.Role == Role.User))
        {
            if (_saved && _sessionData.SessionId is { } id)
            {
                if (store.Delete(id) is { } deleteError)
                {
                    _log.LogError($"Could not delete empty session {id}: {deleteError}");
                }
                else
                {
                    _saved = false;
                }
            }
            return;
        }

        var record = new SessionRecord
        {
            Id = _sessionData.SessionId!,
            Title = _sessionData.SessionTitle,
            Created = _sessionData.SessionCreated,
            Updated = DateTimeOffset.UtcNow,
            Model = _chatRequest.Model ?? activeModel,
            Workspace = _sessionData.WorkspaceRoot,
            Untrusted = _sessionData.HasUntrustedInput,
            Messages = history.Skip(1).Select(ForSaving).ToList()
        };
        if (store.Save(record) is { } error)
        {
            if (!_saveFailed)
            {
                _ui.ShowWarning($"Could not save the session to {store.Folder}: {error}");
            }
            _saveFailed = true;
            return;
        }
        _saveFailed = false;
        _saved = true;
    }

    private static Message ForSaving(Message message)
    {
        message = message with
        {
            Content = message.Content == null ? null : Secrets.Hide(message.Content),
            ReasoningContent = message.ReasoningContent == null ? null : Secrets.Hide(message.ReasoningContent),
            ToolCalls = message.ToolCalls?.Select(c => c.Function?.Arguments == null ? c : c with { Function = c.Function with { Arguments = Secrets.Hide(c.Function.Arguments) } }).ToList()
        };
        return message.Images is { Count: > 0 } images
            ? message with { Content = $"{message.Content}\n[{images.Count} image(s) were attached here; images are not saved with the session]" }
            : message;
    }

    public string? UseWorkspaceOf(SessionRecord record)
    {
        if (string.IsNullOrEmpty(record.Workspace) || record.Workspace == _sessionData.WorkspaceRoot)
        {
            return null;
        }
        if (!Directory.Exists(record.Workspace))
        {
            _ui.ShowWarning($"The session's workspace {record.Workspace} does not exist. The workspace stays {_sessionData.WorkspaceRoot}.");
            return null;
        }
        _sessionData.WorkspaceRoot = record.Workspace;
        return $"Workspace set to {record.Workspace} (the session's workspace).";
    }

    public void Use(SessionRecord record, string? activeModel)
    {
        _sessionData.UseSession(record.Id, record.Title, record.Created);
        _chatRequest.Messages!.AddRange(record.Messages);
        var toolNames = new Dictionary<string, string>();
        foreach (var message in record.Messages)
        {
            if (message.Role == Role.Assistant && message.ToolCalls != null)
            {
                foreach (var call in message.ToolCalls)
                {
                    if (call.Id != null && call.Function?.Name != null)
                    {
                        toolNames[call.Id] = call.Function.Name;
                    }
                }
            }
            else if (message.Role == Role.User)
            {
                _sessionData.KnownUrls.AddFrom(message.Content);
            }
            else if (message.Role == Role.Tool
                && message.ToolCallId != null
                && toolNames.TryGetValue(message.ToolCallId, out var toolName)
                && toolName is "web_fetch" or "web_search")
            {
                string unwrapped = UntrustedInput.Unwrap(message.Content ?? "");
                if (!ToolRunner.IsErrorOutput(unwrapped))
                {
                    _sessionData.KnownUrls.AddFrom(unwrapped);
                }
            }
        }
        _sessionData.ConfigGuard.Snapshot();
        if (record.Untrusted || UntrustedInput.UsedIn(record.Messages))
        {
            _sessionData.MarkUntrusted("the resumed session");
        }
        _saved = true;
        _titleRequested = record.Title != null;
    }

    public static string ResumedLine(SessionRecord record)
    {
        return $"Resumed session {record.Id}: {record.Title ?? FallbackTitle(record.Messages)} ({record.Messages.Count} messages). The first reply reads the whole conversation again; on a local model this can take a while.";
    }

    public void Replay()
    {
        var toolNames = new Dictionary<string, string>();
        foreach (var message in _chatRequest.Messages!.Skip(1))
        {
            if (message.Role == Role.User)
            {
                string? content = message.Content;
                if (content?.StartsWith("[Summary of", StringComparison.Ordinal) == true)
                {
                    _ui.ShowInfo("The earlier part of this conversation was compacted into a summary.");
                    int end = content.IndexOf($"\n\n{ContextHandler.SummaryEnd}\n\n", StringComparison.Ordinal);
                    if (end < 0)
                    {
                        continue;
                    }
                    content = content[(end + ContextHandler.SummaryEnd.Length + 4)..];
                }
                string text = UserText(content);
                if (text.Length > 0)
                {
                    _ui.ShowUserMessage(text);
                }
            }
            else if (message.Role == Role.Assistant)
            {
                if (!string.IsNullOrEmpty(message.ReasoningContent))
                {
                    _ui.ShowReasoning(message.ReasoningContent, _userSettings.ShowReasoning);
                }
                if (!string.IsNullOrWhiteSpace(message.Content))
                {
                    _ui.ShowReply(message.Content);
                }
                foreach (var call in message.ToolCalls ?? [])
                {
                    string name = call.Function?.Name ?? "tool";
                    if (call.Id != null)
                    {
                        toolNames[call.Id] = name;
                    }
                    _ui.ShowToolCall(name, call.Function?.Arguments ?? "");
                }
            }
            else if (message.Role == Role.Tool)
            {
                string name = message.ToolCallId != null && toolNames.TryGetValue(message.ToolCallId, out var known) ? known : "tool";
                _ui.ShowToolResult(name, UntrustedInput.Unwrap(message.Content ?? ""), _userSettings.ShowToolResponse ? ResultView.Capped : ResultView.Summary);
            }
        }
    }

    public string Export(string? fileName)
    {
        var messages = _chatRequest.Messages?.Skip(1).ToList() ?? [];
        if (!messages.Any(m => m.Role == Role.User))
        {
            return "Nothing to export yet.";
        }

        string defaultName = $"solv-{_sessionData.SessionId}.md";
        string name = string.IsNullOrWhiteSpace(fileName) ? defaultName : fileName.Trim().Trim('"');
        string path;
        try
        {
            path = Path.GetFullPath(name, _sessionData.WorkspaceRoot ?? Directory.GetCurrentDirectory());
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return $"Invalid file name: {name}";
        }
        if (Path.GetDirectoryName(path) is null || Directory.Exists(path))
        {
            return $"Invalid file name: {name} is a folder.";
        }
        if (name != defaultName && File.Exists(path))
        {
            return $"{path} exists. Pick another name, or delete it first.";
        }

        string title = _sessionData.SessionTitle ?? FallbackTitle(messages);
        string text = Secrets.Hide(ToMarkdown(messages, title, _sessionData.SessionId, _chatRequest.Model, _sessionData.WorkspaceRoot, DateTimeOffset.Now));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Could not write {path}: {e.Message}";
        }
        return $"Conversation exported to {path}";
    }

    private const int MaxExportedToolArguments = 300;
    private const int MaxExportedToolResult = 1500;

    public static string ToMarkdown(IEnumerable<Message> messages, string title, string? sessionId, string? model, string? workspace, DateTimeOffset exported)
    {
        var text = new System.Text.StringBuilder();
        text.Append($"# {title}\n\n");
        text.Append($"Session `{sessionId}` · model `{model ?? "unknown"}` · workspace `{workspace}` · exported {exported:yyyy-MM-dd HH:mm}\n");
        foreach (var message in messages)
        {
            if (message.Role == Role.User)
            {
                if (message.Content?.StartsWith("[Summary of", StringComparison.Ordinal) == true)
                {
                    text.Append($"\n## Summary of the earlier conversation\n\n{message.Content}\n");
                    continue;
                }
                string user = UserText(message.Content);
                if (user.Length > 0)
                {
                    text.Append($"\n## You\n\n{user}\n");
                }
            }
            else if (message.Role == Role.Assistant)
            {
                text.Append("\n## Assistant\n");
                if (!string.IsNullOrWhiteSpace(message.ReasoningContent))
                {
                    text.Append($"\n<details><summary>Reasoning</summary>\n\n{message.ReasoningContent.Trim()}\n\n</details>\n");
                }
                if (!string.IsNullOrWhiteSpace(message.Content))
                {
                    text.Append($"\n{message.Content.Trim()}\n");
                }
                foreach (var call in message.ToolCalls ?? [])
                {
                    string arguments = Cut(OneLine(call.Function?.Arguments ?? ""), MaxExportedToolArguments);
                    text.Append($"\n**Tool call** `{call.Function?.Name ?? "tool"}` `{arguments}`\n");
                }
            }
            else if (message.Role == Role.Tool)
            {
                string result = Cut(message.Content ?? "", MaxExportedToolResult);
                text.Append($"\n<details><summary>Tool result</summary>\n\n~~~~\n{result}\n~~~~\n\n</details>\n");
            }
        }
        return text.ToString();
    }

    private static string OneLine(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace('`', '\'');
    }

    private static string Cut(string text, int max)
    {
        return text.Length <= max ? text : $"{text[..max]}\n… ({text.Length - max:N0} more characters)";
    }

    private static string UserText(string? content)
    {
        var parts = (content ?? "").Split("\n\n").Where(p => !p.StartsWith("[harness]", StringComparison.Ordinal));
        string text = string.Join("\n\n", parts).Trim();
        return text.StartsWith("Follow the skill ", StringComparison.Ordinal) ? text.Split('\n')[0].TrimEnd(':') : text;
    }

    public void RequestTitleIfNeeded(HttpClient? http, IInferenceBackend inference, ModelThinking? thinking, Classifier? classifier = null, bool vision = true, bool parallelToolCalls = false)
    {
        if (!_saved || _titleRequested)
        {
            return;
        }
        _titleRequested = true;
        var store = _sessionData.History;
        var history = _chatRequest.Messages;
        if (store == null || history == null || http == null)
        {
            return;
        }

        string id = _sessionData.SessionId!;
        string fallback = FallbackTitle(history.Skip(1));
        var messages = history
            .Select(m => vision ? m : ContextHandler.WithoutImages(m))
            .Select(m => m.Extra is null ? m : m with { Extra = new Dictionary<string, JsonElement>(m.Extra) })
            .ToList();
        messages.Add(new Message { Role = Role.User, Content = TitlePrompt });
        var request = new ChatRequest
        {
            Model = _chatRequest.Model,
            MaxTokens = _chatRequest.MaxTokens,
            Tools = _chatRequest.Tools,
            ToolChoice = inference.IsLocal ? null : "none",
            ParallelToolCalls = inference.IsLocal && parallelToolCalls ? true : null,
            Messages = messages
        };
        ClassifierTarget? second = classifier?.SecondModel(_chatRequest.Model, http, inference);
        ChatRequest? shortRequest = second == null ? null : Classifier.TitleRequest(second.Model, TitlePrompt, FirstUserText(history), FirstReplyText(history));
        store.SetTitle(id, fallback);
        TitleTask = Task.Run(async () =>
        {
            string? title = null;
            if (second != null && shortRequest != null)
            {
                title = await ShortTitleAsync(second, shortRequest, classifier!);
            }
            if (title == null)
            {
                title = fallback;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionData.QuitToken);
                    timeout.CancelAfter(TitleTimeout);
                    ChatResult result = await inference.SendChatAsync(http, request, thinking, timeout.Token);
                    if (result.Response != null)
                    {
                        _sessionData.Usage.Add(request.Model, result.Response.Usage);
                        title = CleanTitle(result.Response.Choices?[0].Message?.Content) ?? fallback;
                    }
                }
                catch (Exception e)
                {
                    _log.LogException(e);
                }
            }
            if (_sessionData.SessionId == id)
            {
                _sessionData.SessionTitle = title;
            }
            store.SetTitle(id, title);
        });
    }

    private async Task<string?> ShortTitleAsync(ClassifierTarget target, ChatRequest request, Classifier classifier)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_sessionData.QuitToken);
            timeout.CancelAfter(TitleTimeout);
            ChatResult result = await target.Inference.SendChatAsync(target.Http, request, null, timeout.Token);
            if (result.Response == null)
            {
                if (result.Exception is not OperationCanceledException && result.Error != BackendHttp.TimedOut)
                {
                    classifier.Fail(result.Error ?? "no reply");
                }
                return null;
            }
            _sessionData.Usage.Add(target.Model, result.Response.Usage);
            return CleanTitle(result.Response.Choices?.FirstOrDefault()?.Message?.Content);
        }
        catch (OperationCanceledException) when (_sessionData.QuitToken.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            _log.LogInfo("classifier title request timed out");
            return null;
        }
        catch (Exception e)
        {
            _log.LogException(e);
            classifier.Fail(e.Message);
            return null;
        }
    }

    private static string? FirstUserText(List<Message> history)
    {
        return UserText(history.Skip(1).FirstOrDefault(m => m.Role == Role.User)?.Content);
    }

    private static string? FirstReplyText(List<Message> history)
    {
        return history.Skip(1).SkipWhile(m => m.Role != Role.User).FirstOrDefault(m => m.Role == Role.Assistant && !string.IsNullOrWhiteSpace(m.Content))?.Content;
    }

    public static string? CleanTitle(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return null;
        }
        int thinkEnd = reply.IndexOf("</think>", StringComparison.Ordinal);
        if (thinkEnd >= 0)
        {
            reply = reply[(thinkEnd + "</think>".Length)..];
        }
        string? line = reply.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        if (line == null)
        {
            return null;
        }
        line = line.Trim('"', '\'', '`', '*', '#', ' ').TrimEnd('.', ' ');
        if (line.StartsWith("title:", StringComparison.OrdinalIgnoreCase))
        {
            line = line["title:".Length..].Trim().Trim('"', '\'');
        }
        return line.Length == 0 ? null : Shorten(line);
    }

    public static string FallbackTitle(IEnumerable<Message> messages)
    {
        string? first = messages.FirstOrDefault(m => m.Role == Role.User)?.Content;
        var parts = (first ?? "").Split("\n\n").Where(p => !p.StartsWith("[harness]", StringComparison.Ordinal));
        string text = string.Join(' ', string.Join(' ', parts).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? "Untitled" : Shorten(text);
    }

    private static string Shorten(string text)
    {
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= MaxTitleChars ? text : text[..(MaxTitleChars - 1)].TrimEnd() + "…";
    }
}
