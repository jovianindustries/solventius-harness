using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class TurnHistory(ChatRequest chat, SessionData sessionData, TurnImages images, IUserInterface ui)
{
    private const string CutOffNote = "[harness] Your previous answer was cut off by the token limit. Keep answers shorter, or continue where it stopped if the user asks.";
    private const string InterruptedNote = "[harness] The user stopped your previous turn. Its steps so far are above; files it changed stay changed.";

    private readonly List<string> _carried = [];
    private readonly List<string> _results = [];
    private IReadOnlyList<string> _loadedBefore = [];
    private string? _imageNote;

    public int Start { get; private set; }
    public bool Keep { get; set; }
    public bool Summarized { get; private set; }
    public string? ModeNote { get; set; }
    public string? ToolsNote { get; set; }
    public string? SubAgentsNote { get; set; }
    public string? MemoryNote { get; set; }
    public bool CutOff { get; set; }
    public bool Interrupted { get; private set; }

    private List<Message> Messages => chat.Messages!;

    public void Reset()
    {
        ModeNote = null;
        ToolsNote = null;
        SubAgentsNote = null;
        MemoryNote = null;
        CutOff = false;
        Interrupted = false;
        _carried.Clear();
        _results.Clear();
        _imageNote = null;
    }

    public void Carry(string note)
    {
        _carried.Add(note);
    }

    public void BeginTurn()
    {
        Keep = false;
        Summarized = false;
        _results.Clear();
    }

    public int AddUserMessage(string message, IReadOnlyList<ImagePart> newImages)
    {
        _loadedBefore = sessionData.Skills.LoadedNames();
        sessionData.KnownUrls.AddFrom(message);
        _imageNote = newImages.Count > 0 ? AttachedImageNote(newImages) : null;
        if (_imageNote != null)
        {
            message = $"{_imageNote}\n\n{message}";
        }
        if (ModeNote != null)
        {
            message = $"{ModeNote}\n\n{message}";
            ModeNote = null;
        }
        if (ToolsNote != null)
        {
            message = $"{ToolsNote}\n\n{message}";
            ToolsNote = null;
        }
        if (SubAgentsNote != null)
        {
            message = $"{SubAgentsNote}\n\n{message}";
            SubAgentsNote = null;
        }
        if (MemoryNote != null)
        {
            message = $"{MemoryNote}\n\n{message}";
            MemoryNote = null;
        }
        if (CutOff)
        {
            message = $"{CutOffNote}\n\n{message}";
            CutOff = false;
        }
        if (Interrupted)
        {
            message = $"{InterruptedNote}\n\n{message}";
            Interrupted = false;
        }
        if (_carried.Count > 0)
        {
            message = $"{string.Join("\n\n", _carried)}\n\n{message}";
            _carried.Clear();
        }
        var history = Messages;
        if (history.Count > 1 && history[^1].Role == Role.User)
        {
            Start = history.Count - 1;
            var carriedImages = history[^1].Images ?? [];
            var merged = carriedImages.Concat(newImages).Take(ImageAttachment.MaxImages).ToList();
            if (merged.Count < carriedImages.Count + newImages.Count)
            {
                ui.ShowInfo($"Only {ImageAttachment.MaxImages} images are kept per message. The rest were dropped.");
            }
            history[^1] = history[^1] with { Content = $"{history[^1].Content}\n\n{message}", Images = merged.Count > 0 ? merged : null };
            return carriedImages.Count;
        }

        Start = history.Count;
        history.Add(new Message { Role = Role.User, Content = message, Images = newImages.Count > 0 ? newImages : null });
        return 0;
    }

    public void AddAgentResults(string text)
    {
        _results.Add(text);
        var history = Messages;
        if (history[^1].Role == Role.User)
        {
            history[^1] = history[^1] with { Content = $"{history[^1].Content}\n\n{text}" };
        }
        else
        {
            history.Add(new Message { Role = Role.User, Content = text });
        }
    }

    public bool RollBack(string message, int imagesBefore)
    {
        if (Keep)
        {
            return false;
        }

        sessionData.Skills.RestoreLoaded(_loadedBefore);
        _carried.AddRange(_results);
        _results.Clear();
        var history = Messages;
        var turnMessage = history[Start];
        string content = turnMessage.Content ?? "";
        if (Summarized)
        {
            content = ContextHandler.WithoutTurnSummary(content);
        }
        string fullMessage = _imageNote != null ? $"{_imageNote}\n\n{message}" : message;
        _imageNote = null;
        string carried = content.Length > fullMessage.Length && content.EndsWith(fullMessage, StringComparison.Ordinal)
            ? content[..^fullMessage.Length].TrimEnd()
            : "";
        int keepFrom = carried.Length > 0 ? Start + 1 : Start;
        history.RemoveRange(keepFrom, history.Count - keepFrom);
        if (carried.Length > 0)
        {
            history[Start] = turnMessage with { Content = carried, Images = imagesBefore > 0 ? turnMessage.Images?.Take(imagesBefore).ToList() : null };
        }
        images.Restore(history);
        return true;
    }

    public void KeepInterrupted()
    {
        Interrupted = true;
        KeepOpenTurn("cancelled: the user stopped the turn");
    }

    public void KeepAfterError()
    {
        KeepOpenTurn("error: the turn stopped on an unexpected error");
    }

    private void KeepOpenTurn(string unanswered)
    {
        Keep = true;
        sessionData.Skills.DropLoad();
        var history = Messages;
        int last = history.FindLastIndex(m => m.Role == Role.Assistant);
        if (last < Start || history[last].ToolCalls is not { Count: > 0 } calls)
        {
            return;
        }
        var answered = history.Skip(last + 1).Where(m => m.Role == Role.Tool).Select(m => m.ToolCallId).ToHashSet();
        foreach (ToolCall call in calls.Where(c => !answered.Contains(c.Id)))
        {
            history.Add(new Message { Role = Role.Tool, ToolCallId = call.Id, Content = unanswered });
        }
    }

    public bool Compacted(CompactOutcome? outcome, int countBefore)
    {
        if (outcome?.Changed != true)
        {
            return false;
        }
        if (outcome.InTurn)
        {
            Summarized = true;
        }
        else
        {
            Start = Math.Max(1, Start - (countBefore - Messages.Count));
        }
        return true;
    }

    public bool HasWorkAfterStart => Messages.Count > Start + 1;

    private static string AttachedImageNote(IReadOnlyList<ImagePart> images)
    {
        string names = string.Join(", ", images.Select(i => i.Name));
        return $"[harness] Attached {images.Count} image(s) ({names}); they are already visible in this message — do not call read_file on them.";
    }
}
