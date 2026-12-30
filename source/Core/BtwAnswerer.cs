using SolventiusHarness.Backend;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class BtwAnswerer(ChatRequest chat, ModelSession models, AppState appState, SessionUsage usage, Func<ContextHandler?> context, IUserInterface ui, Reporter report)
{
    public Func<ChatRequest, bool>? UseParallelToolCalls { get; init; }
    private const string Prompt = "[harness] Side question from the user. Answer it briefly from what you already know in this conversation. Do not call tools. Your answer is shown on the side and is not kept in the conversation, so do not continue your current task here.";

    public async Task AnswerAsync(string question, CancellationToken ct)
    {
        if (question.Length == 0)
        {
            ui.ShowInfo("Usage: /btw <question>");
            return;
        }
        if (chat.Messages == null || models.Http == null)
        {
            ui.ShowInfo("No model is set. Pick one with /model.");
            return;
        }

        var messages = appState.ActiveModelConfig?.Vision == false
            ? chat.Messages.Select(m => ContextHandler.WithoutImages(m)).ToList()
            : [.. chat.Messages];
        messages.Add(new Message { Role = Role.User, Content = $"{Prompt}\n\n{question}" });
        var request = chat with
        {
            MaxTokens = context()?.ReplyMaxTokens() ?? appState.ActiveModelConfig?.MaxTokens,
            ToolChoice = models.Inference.IsLocal ? null : "none",
            Messages = messages
        };
        if (models.Inference.IsLocal && UseParallelToolCalls?.Invoke(request) == true)
        {
            request = request with { ParallelToolCalls = true };
        }

        ChatResult result = await RateLimit.SendAsync(models.Inference, models.Http, request, models.Thinking, ui, "Answering /btw", ct);
        if (result.Response == null)
        {
            report.Error($"/btw failed: {result.Error}");
            return;
        }
        usage.Add(request.Model, result.Response.Usage);
        string answer = result.Response.Choices?[0].Message?.Content?.Trim() ?? "";
        ui.ShowBtw(question, answer.Length > 0 ? answer : "(no answer)");
    }
}
