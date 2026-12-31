using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;
using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Tests;

public sealed class FakeUi : IUserInterface
{
    private readonly Queue<string?> _inputs;
    private int _turns;
    private CancellationTokenSource? _confirmCancel;

    public FakeUi(params string?[] inputs)
    {
        _inputs = new Queue<string?>(inputs);
    }

    public bool ConfirmAnswer { get; set; }
    public bool ConfirmAlways { get; set; }
    public bool CancelOnConfirm { get; set; }
    public string? AskAnswer { get; set; }
    public List<string> Asks { get; } = [];
    public TimeSpan? CancelFirstTurnAfter { get; set; }
    public int CancelTurn { get; set; } = 1;
    public List<string> Confirms { get; } = [];
    public List<string> Replies { get; } = [];
    public List<string> Infos { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Errors { get; } = [];
    public List<(string Name, string Arguments)> ToolCalls { get; } = [];
    public List<(string Name, string Result)> ToolResults { get; } = [];
    public List<ResultView> ToolResultViews { get; } = [];
    public List<string> Events { get; } = [];
    public List<(string Text, bool Expanded)> Reasonings { get; } = [];
    public List<SessionMode> PromptModes { get; } = [];
    public List<Risk> ConfirmRisks { get; } = [];
    public (string? Model, string? Endpoint, string? Workspace, SessionMode Mode)? Welcome { get; private set; }

    public CancellationToken GetTurnToken()
    {
        _turns++;
        if (_turns == CancelTurn && CancelFirstTurnAfter is { } delay)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cts.CancelAfter(delay);
            return cts.Token;
        }
        if (CancelOnConfirm && _confirmCancel == null)
        {
            _confirmCancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            return _confirmCancel.Token;
        }
        return TestContext.Current.CancellationToken;
    }

    public List<string?> PromptTargets { get; } = [];
    public Action<string?>? BeforeInput { get; set; }

    public async Task<string?> ReadInputAsync(SessionMode mode, CancellationToken ct, string? target = null)
    {
        PromptModes.Add(mode);
        PromptTargets.Add(target);
        if (_inputs.Count > 0)
        {
            var input = _inputs.Dequeue();
            BeforeInput?.Invoke(input);
            return input;
        }
        if (CanWake)
        {
            while (AgentsRunning)
            {
                await Task.Delay(10, ct);
            }
            await Task.Delay(100, ct);
        }
        return null;
    }

    public bool CanWake { get; set; }
    public int StartedTurns { get; private set; }

    public void StartTurn()
    {
        StartedTurns++;
        Events.Add("start-turn");
    }

    private bool AgentsRunning
    {
        get
        {
            lock (AgentPanels)
            {
                return AgentPanels.Count > 0 && AgentPanels[^1].Count > 0;
            }
        }
    }

    public Queue<List<string>> Steering { get; } = new();

    public IReadOnlyList<string> TakeSteering(Func<string, bool> accept)
    {
        if (Steering.Count == 0)
        {
            return [];
        }
        var batch = Steering.Peek();
        var taken = batch.TakeWhile(accept).ToList();
        batch.RemoveRange(0, taken.Count);
        if (batch.Count == 0)
        {
            Steering.Dequeue();
        }
        return taken;
    }

    public List<(string Question, string Answer)> Btws { get; } = [];

    public void ShowBtw(string question, string answer)
    {
        Btws.Add((question, answer));
        Events.Add("btw");
    }

    public List<string> UserMessages { get; } = [];

    public void ShowUserMessage(string text)
    {
        UserMessages.Add(text);
        Events.Add("user");
    }

    public string? ThrowOnReply { get; set; }

    public void ShowReply(string text)
    {
        if (ThrowOnReply != null && text == ThrowOnReply)
        {
            ThrowOnReply = null;
            throw new InvalidOperationException("drawing failed");
        }
        Replies.Add(text);
        Events.Add("reply");
    }

    public void ShowWelcome(string? model, string? endpoint, string? workspace, SessionMode mode, string? context = null)
    {
        Welcome = (model, endpoint, workspace, mode);
        WelcomeContext = context;
        WelcomeCount++;
    }

    public int WelcomeCount { get; private set; }
    public string? WelcomeContext { get; private set; }

    public void ShowReasoning(string text, bool expanded)
    {
        Reasonings.Add((text, expanded));
        Events.Add("reasoning");
    }

    public List<string> ReplyProgress { get; } = [];
    public List<string> ReasoningProgress { get; } = [];
    public List<string> ReasoningStream { get; } = [];

    public void ShowReasoningProgress(string latestLine)
    {
        ReasoningProgress.Add(latestLine);
    }

    public void ShowReasoningStream(string textSoFar)
    {
        ReasoningStream.Add(textSoFar);
    }

    public void ShowReplyProgress(string textSoFar)
    {
        ReplyProgress.Add(textSoFar);
    }

    public void StopReplyProgress()
    {
        Events.Add("reply_stopped");
    }

    public void ShowToolCall(string name, string arguments)
    {
        ToolCalls.Add((name, arguments));
    }

    public List<IReadOnlyList<AgentStatus>> AgentPanels { get; } = [];
    public string? StopAgentAtTool { get; set; }
    public Action<int>? StopAgent { get; set; }
    public Action<int>? OpenAgentLog { get; set; }

    public Action<IReadOnlyList<AgentStatus>>? BeforeAgentPanel { get; set; }

    public void ShowAgents(IReadOnlyList<AgentStatus> agents)
    {
        BeforeAgentPanel?.Invoke(agents);
        lock (AgentPanels)
        {
            AgentPanels.Add(agents);
        }
        if (StopAgentAtTool != null && agents.Any(a => a.CurrentTool == StopAgentAtTool))
        {
            StopAgent?.Invoke(1);
        }
    }

    public void ShowToolResult(string name, string result, ResultView view)
    {
        ToolResults.Add((name, result));
        ToolResultViews.Add(view);
    }

    public List<int> ContextSizes { get; } = [];
    public List<Timings?> StatsTimings { get; } = [];

    public void ShowStats(Timings? timings, int contextSize)
    {
        ContextSizes.Add(contextSize);
        StatsTimings.Add(timings);
    }

    public List<TurnMetrics> Metrics { get; } = [];

    public void ShowTurnMetrics(TurnMetrics metrics)
    {
        Metrics.Add(metrics);
    }

    public List<(int Used, int ContextSize)> Contexts { get; } = [];

    public void ShowContext(int used, int contextSize)
    {
        Contexts.Add((used, contextSize));
    }

    public int ScreenClearedCount { get; private set; }

    public void ClearScreen()
    {
        ScreenClearedCount++;
        Events.Add("clear");
    }

    public void ShowInfo(string message)
    {
        lock (Infos)
        {
            Infos.Add(message);
        }
    }

    public List<Report> Reports { get; } = [];

    public void ShowReport(Report report)
    {
        Reports.Add(report);
        ShowInfo(report.Text);
    }

    public List<string> Busies { get; } = [];

    public void ShowBusy(string label)
    {
        Busies.Add(label);
    }

    public void ShowWarning(string message)
    {
        Warnings.Add(message);
    }

    public void ShowError(string message)
    {
        Errors.Add(message);
    }

    public Task<UI.ConfirmAnswer> ConfirmAsync(string description, Risk risk, CancellationToken ct)
    {
        Confirms.Add(description);
        ConfirmRisks.Add(risk);
        if (CancelOnConfirm && _confirmCancel != null)
        {
            _confirmCancel.Cancel();
            ct.ThrowIfCancellationRequested();
        }
        return Task.FromResult(!ConfirmAnswer ? UI.ConfirmAnswer.No : ConfirmAlways ? UI.ConfirmAnswer.Always : UI.ConfirmAnswer.Yes);
    }

    public Queue<string?> Answers { get; } = new();
    public List<string> SecretAsks { get; } = [];

    public string? CancelOnAsk { get; set; }

    public Task<string?> AskAsync(string question, CancellationToken ct)
    {
        Asks.Add(question);
        if (CancelOnAsk is not null && question.Contains(CancelOnAsk))
        {
            throw new OperationCanceledException();
        }
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : AskAnswer);
    }

    public List<(string Question, int Options, bool Multi)> ChoiceAsks { get; } = [];

    public Task<string?> AskChoiceAsync(string question, IReadOnlyList<(string Label, string Description)> options, bool multiSelect, CancellationToken ct)
    {
        ChoiceAsks.Add((question, options.Count, multiSelect));
        return AskAsync(AskUserQuestion.Prompt(question, options, multiSelect), ct);
    }

    public Task<string?> AskSecretAsync(string question, CancellationToken ct)
    {
        SecretAsks.Add(question);
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : null);
    }
}

public sealed class FakeModelServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly ConcurrentQueue<(int Status, string Body, TimeSpan Delay)> _responses = new();
    private readonly ConcurrentQueue<(int Status, string Body, TimeSpan Delay)> _subResponses = new();
    private readonly ConcurrentQueue<(int Status, string Body, TimeSpan Delay)> _noToolResponses = new();
    private ConcurrentQueue<(int Status, string Body, TimeSpan Delay)> _target;
    private readonly Task _loop;
    private int _callIds;

    public string Endpoint { get; }
    public List<JsonNode> Requests { get; } = [];
    public List<JsonNode> SubRequests { get; } = [];
    public List<JsonNode> MainRequests { get; } = [];
    public string? ModelsJson { get; set; }
    public string? ModelsJsonAfterChat { get; set; }

    public FakeModelServer()
    {
        _target = _responses;
        for (var attempt = 0; ; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            probe.Dispose();

            var listener = new HttpListener();
            Endpoint = $"http://localhost:{port}/";
            listener.Prefixes.Add(Endpoint);
            try
            {
                listener.Start();
                _listener = listener;
                break;
            }
            catch (HttpListenerException) when (attempt < 10)
            {
                ((IDisposable)listener).Dispose();
            }
        }

        _loop = Task.Run(Serve);
    }

    public FakeModelServer ReplyWithReasoning(string content, string reasoning)
    {
        var message = new JsonObject { ["role"] = "assistant", ["content"] = content, ["reasoning_content"] = reasoning };
        return Enqueue(200, Wrap(message), TimeSpan.Zero);
    }

    public FakeModelServer Reply(string content, TimeSpan delay = default)
    {
        var message = new JsonObject { ["role"] = "assistant", ["content"] = content };
        return Enqueue(200, Wrap(message), delay);
    }

    public FakeModelServer CallTool(string name, object arguments)
    {
        return CallTools((name, arguments));
    }

    public FakeModelServer CallTools(params (string Name, object Arguments)[] calls)
    {
        return CallToolsRaw(calls.Select(c => (c.Name, JsonSerializer.Serialize(c.Arguments))).ToArray());
    }

    public FakeModelServer CallToolRaw(string name, string arguments)
    {
        return CallToolsRaw((name, arguments));
    }

    public FakeModelServer CallToolAfter(TimeSpan delay, string name, object arguments)
    {
        return CallToolsRaw(delay, (name, JsonSerializer.Serialize(arguments)));
    }

    private FakeModelServer CallToolsRaw(params (string Name, string Arguments)[] calls)
    {
        return CallToolsRaw(TimeSpan.Zero, calls);
    }

    private FakeModelServer CallToolsRaw(TimeSpan delay, params (string Name, string Arguments)[] calls)
    {
        var toolCalls = new JsonArray();
        foreach (var (name, arguments) in calls)
        {
            toolCalls.Add(new JsonObject
            {
                ["id"] = $"call_{_callIds++}",
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments }
            });
        }

        var message = new JsonObject { ["role"] = "assistant", ["content"] = "", ["tool_calls"] = toolCalls };
        return Enqueue(200, Wrap(message), delay);
    }

    public FakeModelServer ReplyRaw(string body)
    {
        return Enqueue(200, body, TimeSpan.Zero);
    }

    public FakeModelServer Fail(int status, string body)
    {
        return Enqueue(status, body, TimeSpan.Zero);
    }

    public JsonArray MessagesOf(int request)
    {
        lock (Requests)
        {
            return Requests[request]["messages"]!.AsArray();
        }
    }

    private FakeModelServer Enqueue(int status, string body, TimeSpan delay)
    {
        _target.Enqueue((status, body, delay));
        return this;
    }

    public FakeModelServer Sub(Action<FakeModelServer> script)
    {
        return Scripted(_subResponses, script);
    }

    public FakeModelServer NoTools(Action<FakeModelServer> script)
    {
        return Scripted(_noToolResponses, script);
    }

    private FakeModelServer Scripted(ConcurrentQueue<(int Status, string Body, TimeSpan Delay)> queue, Action<FakeModelServer> script)
    {
        var before = _target;
        _target = queue;
        try
        {
            script(this);
        }
        finally
        {
            _target = before;
        }
        return this;
    }

    private static bool IsSubAgent(JsonNode request)
    {
        return ((string?)request["messages"]?[0]?["content"] ?? "").Contains("You are a sub-agent.", StringComparison.Ordinal);
    }

    private static string Wrap(JsonObject message)
    {
        return new JsonObject
        {
            ["choices"] = new JsonArray { new JsonObject { ["index"] = 0, ["finish_reason"] = "stop", ["message"] = message } }
        }.ToJsonString();
    }

    private async Task Serve()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or ArgumentException)
            {
                return;
            }

            if (ctx.Request.HttpMethod == "GET")
            {
                var found = ModelsJson != null && ctx.Request.Url!.AbsolutePath == "/v1/models";
                _ = Respond(ctx, found ? 200 : 404, found ? ModelsJson! : "not found", TimeSpan.Zero);
                continue;
            }

            JsonNode request;
            try
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync();
                request = JsonNode.Parse(body)!;
                lock (Requests)
                {
                    Requests.Add(request);
                    (IsSubAgent(request) ? SubRequests : MainRequests).Add(request);
                }
            }
            catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
            {
                continue;
            }

            ModelsJson = ModelsJsonAfterChat ?? ModelsJson;

            var queue = IsSubAgent(request) && !_subResponses.IsEmpty ? _subResponses
                : request["tools"] == null && !_noToolResponses.IsEmpty ? _noToolResponses
                : _responses;
            var (status, responseBody, delay) = queue.TryDequeue(out var next) ? next : (500, "no more fake responses", TimeSpan.Zero);
            bool sse = Sse && status == 200 && (bool?)request["stream"] == true && SseChunks(responseBody) is not null;
            _ = sse ? RespondSse(ctx, SseChunks(responseBody)!, delay) : Respond(ctx, status, responseBody, delay);
        }
    }

    public bool Sse { get; set; } = true;

    public static List<string>? SseChunks(string body)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
        if ((root?["choices"] as JsonArray)?.FirstOrDefault() is not JsonObject choice || choice["message"] is not JsonObject message)
        {
            return null;
        }
        var chunks = new List<string>();
        void Delta(JsonObject delta, string? finish = null)
        {
            chunks.Add(new JsonObject { ["id"] = "chatcmpl-fake", ["choices"] = new JsonArray { new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish } } }.ToJsonString());
        }
        Delta(new JsonObject { ["role"] = "assistant" });
        foreach (var piece in Pieces((string?)message["reasoning_content"]))
        {
            Delta(new JsonObject { ["reasoning_content"] = piece });
        }
        foreach (var piece in Pieces((string?)message["content"]))
        {
            Delta(new JsonObject { ["content"] = piece });
        }
        int index = 0;
        foreach (var call in message["tool_calls"] as JsonArray ?? [])
        {
            Delta(new JsonObject { ["tool_calls"] = new JsonArray { new JsonObject { ["index"] = index, ["id"] = call?["id"]?.DeepClone(), ["type"] = "function", ["function"] = new JsonObject { ["name"] = call?["function"]?["name"]?.DeepClone(), ["arguments"] = "" } } } });
            foreach (var piece in Pieces((string?)call?["function"]?["arguments"]))
            {
                Delta(new JsonObject { ["tool_calls"] = new JsonArray { new JsonObject { ["index"] = index, ["function"] = new JsonObject { ["arguments"] = piece } } } });
            }
            index++;
        }
        Delta(new JsonObject(), (string?)choice["finish_reason"] ?? "stop");
        var tail = new JsonObject { ["id"] = "chatcmpl-fake", ["choices"] = new JsonArray() };
        foreach (var key in new[] { "usage", "timings" })
        {
            if (root[key] is { } value)
            {
                tail[key] = value.DeepClone();
            }
        }
        chunks.Add(tail.ToJsonString());
        chunks.Add("[DONE]");
        return chunks;
    }

    private static IEnumerable<string> Pieces(string? text)
    {
        for (int i = 0; i < (text?.Length ?? 0); i += 3)
        {
            yield return text!.Substring(i, Math.Min(3, text.Length - i));
        }
    }

    private static async Task RespondSse(HttpListenerContext ctx, List<string> chunks, TimeSpan delay)
    {
        try
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/event-stream";
            ctx.Response.SendChunked = true;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay);
            }
            foreach (var chunk in chunks)
            {
                await ctx.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes($"data: {chunk}\n\n"));
            }
            ctx.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException)
        {
        }
    }

    private static async Task Respond(HttpListenerContext ctx, int status, string body, TimeSpan delay)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay);
            }
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException)
        {
        }
    }

    public void Dispose()
    {
        try
        {
            _listener.Stop();
            _listener.Close();
        }
        catch (HttpListenerException)
        {
        }

        _loop.Wait(TimeSpan.FromSeconds(5));
    }
}
