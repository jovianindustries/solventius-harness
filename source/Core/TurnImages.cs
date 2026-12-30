using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class TurnImages(SessionData sessionData, AppState appState, IUserInterface ui)
{
    private readonly List<(Message Pruned, Message Original)> _pruned = [];

    public IReadOnlyList<ImagePart> Collect(string message, List<Message> history)
    {
        _pruned.Clear();
        if (sessionData.WorkspaceRoot == null)
        {
            return [];
        }

        var imageResult = ImageAttachment.Parse(message, sessionData.WorkspaceRoot, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        foreach (var error in imageResult.Errors)
        {
            ui.ShowError(error);
        }
        if (imageResult.Images.Count == 0)
        {
            return [];
        }

        if (appState.ActiveModelConfig?.Vision == false)
        {
            ui.ShowInfo($"Current model {appState.ActiveModel} does not seem to have Vision support or it is disabled in the harness settings");
            return [];
        }

        return Attach(imageResult.Images, history, "image attached");
    }

    public IReadOnlyList<ImagePart> FitToolImages(IReadOnlyList<ImagePart> images, List<Message> history)
    {
        return Attach(images, history, "image from the tool");
    }

    private List<ImagePart> Attach(IReadOnlyList<ImagePart> incoming, List<Message> history, string label)
    {
        var eligible = new List<ImagePart>();
        foreach (var image in incoming)
        {
            if (image.Bytes > ImageAttachment.MaxTotalBytes)
            {
                ui.ShowError($"image skipped, the request would exceed {ImageAttachment.MaxTotalBytes / (1024 * 1024)} MB of images: {image.Name}");
                continue;
            }
            if (eligible.Count >= ImageAttachment.MaxHistoryImages)
            {
                ui.ShowError($"image skipped, only the last {ImageAttachment.MaxHistoryImages} images stay in the conversation: {image.Name}");
                continue;
            }
            eligible.Add(image);
        }
        if (eligible.Count == 0)
        {
            return [];
        }

        PruneOld(eligible, history);
        var fitting = FitBudget(eligible, history);
        foreach (var image in fitting)
        {
            ui.ShowInfo($"{label}: {image.Name} {image.Width}x{image.Height}");
        }
        return fitting;
    }

    public void Restore(List<Message> history)
    {
        for (int i = _pruned.Count - 1; i >= 0; i--)
        {
            var (pruned, original) = _pruned[i];
            int index = history.FindIndex(m => ReferenceEquals(m, pruned));
            if (index >= 0)
            {
                history[index] = original;
            }
        }
        _pruned.Clear();
    }

    public void EndTurn()
    {
        _pruned.Clear();
    }

    private void PruneOld(IReadOnlyList<ImagePart> incoming, List<Message> history)
    {
        int prunedBefore = _pruned.Count;
        int count = history.Sum(m => m.Images?.Count ?? 0) + incoming.Count;
        long bytes = history.Sum(m => m.Images?.Sum(i => (long)i.Bytes) ?? 0) + incoming.Sum(i => (long)i.Bytes);

        for (int i = 0; i < history.Count; i++)
        {
            int remove = 0;
            foreach (var image in history[i].Images ?? [])
            {
                if (count <= ImageAttachment.MaxHistoryImages && bytes <= ImageAttachment.MaxTotalBytes)
                {
                    break;
                }
                remove++;
                count--;
                bytes -= image.Bytes;
            }
            if (remove > 0)
            {
                var original = history[i];
                history[i] = ContextHandler.WithoutImages(original, remove);
                _pruned.Add((history[i], original));
            }
        }

        if (_pruned.Count > prunedBefore)
        {
            ui.ShowInfo($"Older images were replaced by a text note. Only the last {ImageAttachment.MaxHistoryImages} images stay in the conversation, up to {ImageAttachment.MaxTotalBytes / (1024 * 1024)} MB. The next request reads the whole prompt again (no cache).");
        }
    }

    private List<ImagePart> FitBudget(IReadOnlyList<ImagePart> images, List<Message> history)
    {
        long used = history.Sum(m => m.Images?.Sum(i => (long)i.Bytes) ?? 0);
        var fitting = new List<ImagePart>();
        foreach (var image in images)
        {
            if (used + image.Bytes > ImageAttachment.MaxTotalBytes)
            {
                ui.ShowError($"image skipped, the request would exceed {ImageAttachment.MaxTotalBytes / (1024 * 1024)} MB of images: {image.Name}");
                continue;
            }
            used += image.Bytes;
            fitting.Add(image);
        }
        return fitting;
    }
}
