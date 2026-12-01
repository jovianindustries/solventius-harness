using SolventiusHarness.Core;

namespace SolventiusHarness.Backend;

public interface IChatStream
{
    void Reasoning(string delta);
    void Text(string delta);
    void ToolCall(string name, int argumentChars);
}

internal interface IStreamAssembler
{
    bool Add(SseEvent item);
    string? Error { get; }
    ChatResponse? Finish();
}
