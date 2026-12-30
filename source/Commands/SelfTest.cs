using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

using SolventiusHarness.Backend;
using SolventiusHarness.Core;
using SolventiusHarness.Mcp;
using SolventiusHarness.Tools;

namespace SolventiusHarness;

public static class SelfTest
{
    private sealed class CheckFailed(string message) : Exception(message);

    private sealed class Skipped(string reason) : Exception(reason);

    private sealed class Workspace : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), $"harness-selftest-{Guid.NewGuid():N}");
        public SessionData Session { get; } = new();
        public ToolContext Context { get; }

        public Workspace()
        {
            Directory.CreateDirectory(Root);
            Session.WorkspaceRoot = Root;
            Context = new ToolContext(new HarnessSettings(), Session, new HttpClient());
        }

        public string PathOf(string relPath)
        {
            return Path.Combine(Root, relPath);
        }

        public Task<string> Run(ITool tool, string argumentsJson)
        {
            var args = JsonSerializer.Deserialize(argumentsJson, Json.Api.DictionaryStringJsonElement)!;
            return tool.RunTool(args, Context, CancellationToken.None);
        }

        public void Dispose()
        {
            Context.HttpClient.Dispose();
            try
            {
                Directory.Delete(Root, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static readonly List<(string Name, Func<Workspace, Task> Check)> Checks =
    [
        ("json: chat request with tools serializes", ChatRequestSerializes),
        ("json: chat request with an image serializes", ChatRequestWithImageSerializes),
        ("json: response with tool calls parses", ChatResponseParses),
        ("json: settings round-trip", SettingsRoundTrip),
        ("json: extra fields on tool calls (Gemini thought signatures) round-trip", ToolCallExtrasRoundTrip),
        ("mcp: settings, messages, tool schemas and a stdio server round-trip", McpWorks),
        ("json: Gemini and Anthropic model lists and messages", CloudJsonWorks),
        ("stream: OpenAI-style and Anthropic streams build a reply (usage, tool calls, thinking)", StreamsWork),
        ("settings: app folder is writable, read-only exe folder falls back to home", AppFolderIsWritable),
        ("settings: .solv/settings.json in the app folder parses", SettingsFileParses),
        ("logs: log and transcript files are written", LogsAreWritten),
        ("sessions: a saved session with tool calls reads back", SessionsRoundTrip),
        ("tools: create, read, edit, grep, list, delete", ToolsRoundTrip),
        ("tools: edit_file keeps CRLF and BOM", EditKeepsCrlfAndBom),
        ("tools: read_file returns the text of .docx and .pdf files", DocumentsRead),
        ("tools: built-in skills are embedded and load", BuiltInSkillsLoad),
        ("update: the changelog is embedded for /changelog", ChangelogEmbedded),
        ("tools: bad arguments give errors, not crashes", BadArgumentsAreErrors),
        ("tools: web_fetch reads HTML and refuses local addresses", WebFetchWorks),
        ("safety: paths outside the workspace are refused", OutsidePathsRefused),
        ("safety: the workspace itself cannot be deleted", WorkspaceRootProtected),
        ("safety: symbolic links do not lead outside the workspace", LinksRefused),
        ("safety: path case follows the file system rules of the OS", PathCaseFollowsOs),
        ("safety: session modes decide allow / ask / block", ModesDecide),
        ("shell: exit code and output", ShellExitCode),
        ("shell: non-English characters survive", ShellUnicode),
        ("shell: syntax errors come back as text", ShellSyntaxError),
        ("shell: timeout stops the command", ShellTimeout),
        ("shell: git does not wait for a typed password", ShellNoPasswordPrompt),
        ("shell: API key variables are hidden", ShellHidesKeys),
        ("credentials: a saved key reads back, owner-only on Unix", CredentialsRoundTrip),
        ("settings: the .solv folder can be limited to this user", ConfigFolderOwnerOnly),
        ("input: Ctrl+C can be read as a key", ControlCIsAKey),
        ("input: clipboard image paste answers without crashing", ClipboardAnswers),
        ("update: this build has a release name and can unpack a zip", UpdateWorks),
#if WEB
        ("web: the page files are embedded and the server checks the token", _ => Web.WebModule.SelfTestAsync()),
        ("web: --web-only can start a hidden copy of this program", _ => Web.WebSessions.SelfTestAsync()),
#endif
    ];

    public static async Task<(int Failed, string Report)> RunAsync()
    {
        var report = new StringBuilder();
        report.AppendLine(EnvironmentLine());
        report.AppendLine($"file system: {(IsCaseSensitive() ? "case-sensitive" : "case-insensitive")}, temp folder: {Path.GetTempPath()}");

        int passed = 0;
        int failed = 0;
        int skipped = 0;
        foreach (var (name, check) in Checks)
        {
            using var workspace = new Workspace();
            try
            {
                await check(workspace);
                report.AppendLine($"PASS {name}");
                passed++;
            }
            catch (Skipped e)
            {
                report.AppendLine($"SKIP {name}: {e.Message}");
                skipped++;
            }
            catch (Exception e)
            {
                var message = e is CheckFailed ? e.Message : $"{e.GetType().Name}: {e.Message}";
                report.AppendLine($"FAIL {name}: {message}");
                failed++;
            }
        }

        report.Append($"{passed}/{passed + failed} passed");
        if (skipped > 0)
        {
            report.Append($", {skipped} skipped");
        }
        return (failed, report.ToString());
    }

    private static string EnvironmentLine()
    {
        var version = typeof(SelfTest).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        var shell = OperatingSystem.IsWindows() ? "PowerShell 5.1" : "/bin/sh";
        return $"SolventiusHarness {version} · {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}) · {RuntimeInformation.FrameworkDescription} · shell: {shell}";
    }

    private static bool IsCaseSensitive()
    {
        var probe = Path.Combine(Path.GetTempPath(), $"harness-case-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(probe, "");
            return !File.Exists(probe.ToUpperInvariant());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(probe))
                {
                    File.Delete(probe);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void Expect(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailed(message);
        }
    }

    private static void ExpectStart(string actual, string expectedStart)
    {
        Expect(actual.StartsWith(expectedStart, StringComparison.Ordinal), $"expected \"{expectedStart}…\", got \"{Shorten(actual)}\"");
    }

    private static string Shorten(string text)
    {
        text = text.Replace("\r", "").Replace("\n", "⏎");
        return text.Length <= 120 ? text : text[..120] + "…";
    }

    private static List<ITool> AllTools()
    {
        return ToolRegistry.All();
    }

    private static Task ChatRequestSerializes(Workspace _)
    {
        var request = new ChatRequest
        {
            Model = "m",
            MaxTokens = 100,
            Messages = [new Message { Role = Role.User, Content = "hi ăîșț" }],
            Tools = [.. AllTools().Select(t => t.Definition)]
        };

        var json = JsonSerializer.Serialize(request, Json.Api.ChatRequest);

        Expect(json.Contains("\"max_tokens\":100"), "max_tokens missing");
        Expect(json.Contains("ăîșț"), "non-English text was escaped or lost");
        foreach (var tool in AllTools())
        {
            Expect(json.Contains($"\"{tool.Name}\""), $"tool {tool.Name} missing from the request");
        }
        Expect(json.Contains("\"properties\""), "tool schemas missing from the request");
        return Task.CompletedTask;
    }

    private static Task ChatRequestWithImageSerializes(Workspace _)
    {
        var request = new ChatRequest
        {
            Model = "m",
            Messages = [new Message { Role = Role.User, Content = "what is this", Images = [new ImagePart { MediaType = "image/png", Base64 = "AAAA", Name = "a.png" }] }]
        };

        var json = OpenAiChat.BuildBody(request);

        Expect(json.Contains("\"type\":\"image_url\""), "image part missing from the request");
        Expect(json.Contains("data:image/png;base64,AAAA"), "image data URL missing from the request");
        Expect(json.Contains("\"text\":\"what is this\""), "text part missing from the request");
        return Task.CompletedTask;
    }

    private static Task ChatResponseParses(Workspace _)
    {
        const string json = """
            {"id":"x","choices":[{"index":0,"finish_reason":"tool_calls","message":{"role":"assistant","content":"",
            "reasoning_content":"thinking","tool_calls":[{"id":"call_1","type":"function",
            "function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]}}],
            "usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15,"prompt_tokens_details":{"cached_tokens":4}},
            "timings":{"prompt_n":6,"predicted_n":5}}
            """;

        var response = JsonSerializer.Deserialize(json, Json.Api.ChatResponse);
        var message = response?.Choices?.SingleOrDefault()?.Message;
        var call = message?.ToolCalls?.SingleOrDefault();

        Expect(call?.Function?.Name == "read_file", "tool call name not parsed");
        Expect(call?.Function?.Arguments == "{\"path\":\"a.txt\"}", "tool call arguments not parsed");
        Expect(message?.ReasoningContent == "thinking", "reasoning_content not parsed");
        Expect(response?.Usage?.PromptTokens == 10 && response.Usage.PromptTokensDetails?.CachedTokens == 4, "usage not parsed");
        Expect(response?.Timings?.PredictedN == 5, "timings not parsed");

        var args = JsonSerializer.Deserialize(call!.Function!.Arguments!, Json.Api.DictionaryStringJsonElement);
        Expect(args?["path"].GetString() == "a.txt", "tool arguments not parsed");
        return Task.CompletedTask;
    }

    private static Task CloudJsonWorks(Workspace _)
    {
        var gemini = JsonSerializer.Deserialize("""{"models":[{"name":"models/g","inputTokenLimit":1000,"supportedGenerationMethods":["generateContent"]}]}""", Json.Api.GeminiModelList);
        Expect(gemini?.Models?.Single().InputTokenLimit == 1000, "Gemini model list not parsed");

        var claude = JsonSerializer.Deserialize("""{"data":[{"id":"c","max_input_tokens":2000,"capabilities":{"image_input":{"supported":true}}}]}""", Json.Api.AnthropicModelList);
        Expect(claude?.Data?.Single().MaxInputTokens == 2000, "Anthropic model list not parsed");

        var response = Anthropic.ParseResponse("""{"content":[{"type":"thinking","thinking":"t","signature":"s"},{"type":"tool_use","id":"t1","name":"read_file","input":{"path":"a.txt"}}],"usage":{"input_tokens":3,"output_tokens":2}}""");
        var reply = response?.Choices?.Single().Message;
        Expect(reply?.ToolCalls?.Single().Function?.Name == "read_file", "Anthropic tool_use not parsed");

        var request = new ChatRequest { Model = "c", Messages = [new Message { Role = Role.User, Content = "hi" }, reply!, new Message { Role = Role.Tool, ToolCallId = "t1", Content = "ok" }] };
        var body = Anthropic.BuildRequest(request, new ModelThinking { Level = "low" }).ToJsonString();
        Expect(body.Contains("\"signature\":\"s\"") && body.Contains("\"tool_result\"") && body.Contains("\"effort\":\"low\""), "Anthropic request not built");
        return Task.CompletedTask;
    }

    private sealed class StreamHandler(string events) : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(events, Encoding.UTF8, "text/event-stream") };
        }
    }

    private sealed class NullStream : IChatStream
    {
        public int Deltas { get; private set; }

        public void Reasoning(string delta) => Deltas++;

        public void Text(string delta) => Deltas++;

        public void ToolCall(string name, int argumentChars) => Deltas++;
    }

    private const string OpenAiStreamEvents = """
        data: {"choices":[{"index":0,"delta":{"content":"he"}}]}

        data: {"choices":[{"index":0,"delta":{"content":"y","tool_calls":[{"index":0,"id":"c1","function":{"name":"grep","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}

        data: {"choices":[],"usage":{"prompt_tokens":7,"completion_tokens":2},"timings":{"predicted_n":2}}

        data: [DONE]


        """;

    private const string AnthropicStreamEvents = """
        event: message_start
        data: {"type":"message_start","message":{"id":"m1","usage":{"input_tokens":4}}}

        event: content_block_start
        data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"s"}}

        event: content_block_start
        data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"ok"}}

        event: message_delta
        data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":3}}

        event: message_stop
        data: {"type":"message_stop"}


        """;

    private static async Task StreamsWork(Workspace _)
    {
        var request = new ChatRequest { Model = "m", Messages = [new Message { Role = Role.User, Content = "hi" }] };
        var openAi = new StreamHandler(OpenAiStreamEvents);
        var sink = new NullStream();
        using var client = new HttpClient(openAi) { BaseAddress = new Uri("http://localhost/") };
        var result = await new GenericBackend().SendChatAsync(client, request, null, CancellationToken.None, sink);
        var reply = result.Response?.Choices?.Single().Message;
        Expect(reply?.Content == "hey" && reply.ToolCalls?.Single().Function?.Name == "grep", $"OpenAI-style stream not assembled: {result.Error}");
        Expect(result.Response!.Usage?.PromptTokens == 7 && result.Response.Timings?.PredictedN == 2, "usage or timings in the last chunk not read");
        Expect(openAi.Body?.Contains("\"stream\":true") == true && openAi.Body.Contains("\"include_usage\":true"), "stream fields not sent");
        Expect(sink.Deltas >= 3, "stream deltas not shown");

        var claude = new StreamHandler(AnthropicStreamEvents);
        using var claudeClient = new HttpClient(claude) { BaseAddress = new Uri("http://localhost/") };
        var claudeResult = await new Anthropic("k").SendChatAsync(claudeClient, request, null, CancellationToken.None, new NullStream());
        var claudeReply = claudeResult.Response?.Choices?.Single().Message;
        Expect(claudeReply?.Content == "ok" && claudeReply.ThinkingBlocks?.Single().GetRawText().Contains("\"signature\":\"s\"") == true, $"Anthropic stream not assembled: {claudeResult.Error}");
        Expect(claudeResult.Response!.Usage?.CompletionTokens == 3, "Anthropic stream usage not read");
    }

    private static Task ToolCallExtrasRoundTrip(Workspace _)
    {
        var response = JsonSerializer.Deserialize("""{"choices":[{"message":{"role":"assistant","tool_calls":[{"id":"c1","type":"function","function":{"name":"x","arguments":"{}"},"extra_content":{"google":{"thought_signature":"sig"}}}]}}]}""", Json.Api.ChatResponse);
        var call = response?.Choices?[0].Message?.ToolCalls?.SingleOrDefault();
        Expect(call?.Extra?.ContainsKey("extra_content") == true, "extra_content on a tool call was dropped");
        var json = JsonSerializer.Serialize(new ChatRequest { Messages = [response!.Choices![0].Message!] }, Json.Api.ChatRequest);
        Expect(json.Contains("\"thought_signature\":\"sig\""), "the thought signature is not sent back");
        return Task.CompletedTask;
    }

    private static async Task McpWorks(Workspace workspace)
    {
        var settings = new HarnessSettings();
        settings.UserSettings.McpServers["unity"] = new McpServerConfig { Url = "http://localhost:8090/mcp", EnabledTools = ["a"], ReadOnly = true };
        var json = JsonSerializer.Serialize(settings, Json.Settings.HarnessSettings);
        var back = JsonSerializer.Deserialize(json, Json.Settings.HarnessSettings);
        Expect(json.Contains("\"mcp_servers\"") && json.Contains("\"enabled_tools\""), "mcp_servers keys are not snake_case");
        Expect(back?.UserSettings.McpServers.GetValueOrDefault("unity") is { Url: "http://localhost:8090/mcp", ReadOnly: true, EnabledTools: ["a"] }, "mcp_servers values lost");

        var request = JsonRpc.Request(1, "tools/call", new System.Text.Json.Nodes.JsonObject { ["name"] = "t", ["arguments"] = new System.Text.Json.Nodes.JsonObject { ["n"] = 2 } });
        Expect(JsonRpc.ParseObject(request.ToJsonString()) is { } parsed && JsonRpc.IdKey(parsed) == "1", "JSON-RPC messages do not round-trip");

        var definition = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{"name":"make cube","inputSchema":{"$schema":"x","type":"object","properties":{"size":{"type":"number"}}}}""")!;
        var tool = new McpTool(new McpManager(new UserSettings()), "unity", definition, false);
        var chat = JsonSerializer.Serialize(new ChatRequest { Tools = [tool.Definition] }, Json.Api.ChatRequest);
        Expect(chat.Contains("\"unity__make_cube\"") && chat.Contains("\"size\"") && !chat.Contains("$schema"), "an MCP tool schema does not reach the request");
        ExpectStart(McpResult.Format((System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{"isError":true,"content":[{"type":"text","text":"no"}]}""")!, 100), "error: no");

        Directory.CreateDirectory(workspace.Root);
        McpServerConfig server;
        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(workspace.Root, "mcp.ps1");
            File.WriteAllText(script, StdioServerScript(windows: true));
            server = new McpServerConfig { Command = "powershell.exe", Args = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script], TimeoutSeconds = 30 };
        }
        else
        {
            if (!File.Exists("/bin/sh"))
            {
                throw new Skipped("no /bin/sh for the stdio check");
            }
            string script = Path.Combine(workspace.Root, "mcp.sh");
            File.WriteAllText(script, StdioServerScript(windows: false));
            server = new McpServerConfig { Command = "/bin/sh", Args = [script], TimeoutSeconds = 30 };
        }
        var userSettings = new UserSettings { McpServers = { ["fake"] = server } };
        await using var mcp = new McpManager(userSettings, null, () => workspace.Root);
        var warnings = await mcp.StartAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        Expect(warnings.Count == 0, $"the stdio server did not connect: {string.Join(" ", warnings)}");
        Expect(mcp.Tools.SingleOrDefault()?.Name == "fake__echo", "the stdio server's tool is missing");
        var result = await mcp.CallToolAsync("fake", "echo", new System.Text.Json.Nodes.JsonObject(), 1000, CancellationToken.None);
        Expect(result == "pong ăîș", $"the stdio tool call returned \"{Shorten(result)}\"");
    }

    private static string StdioServerScript(bool windows)
    {
        const string init = """{"jsonrpc":"2.0","id":ID,"result":{"protocolVersion":"2025-06-18","capabilities":{},"serverInfo":{"name":"selftest"}}}""";
        const string list = """{"jsonrpc":"2.0","id":ID,"result":{"tools":[{"name":"echo","inputSchema":{"type":"object"}}]}}""";
        const string call = """{"jsonrpc":"2.0","id":ID,"result":{"content":[{"type":"text","text":"pong \u0103\u00ee\u0219"}]}}""";
        if (windows)
        {
            return $$"""
                while ($null -ne ($line = [Console]::In.ReadLine())) {
                  $id = if ($line -match '"id":(\d+)') { $Matches[1] } else { $null }
                  if ($line -like '*"method":"initialize"*') { [Console]::Out.WriteLine('{{init}}'.Replace('ID', $id)) }
                  elseif ($line -like '*"method":"tools/list"*') { [Console]::Out.WriteLine('{{list}}'.Replace('ID', $id)) }
                  elseif ($line -like '*"method":"tools/call"*') { [Console]::Out.WriteLine('{{call}}'.Replace('ID', $id)) }
                  [Console]::Out.Flush()
                }
                """;
        }
        return $$"""
            while IFS= read -r line; do
              id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
              case "$line" in
                *'"method":"initialize"'*) printf '%s\n' '{{init}}' | sed "s/ID/$id/" ;;
                *'"method":"tools/list"'*) printf '%s\n' '{{list}}' | sed "s/ID/$id/" ;;
                *'"method":"tools/call"'*) printf '%s\n' '{{call}}' | sed "s/ID/$id/" ;;
              esac
            done
            """.Replace("\r\n", "\n");
    }

    private static Task SettingsRoundTrip(Workspace _)
    {
        var settings = new HarnessSettings
        {
            UserSettings = new UserSettings
            {
                SystemPrompt = "be brief",
                UserModels = [new ModelConfig { Id = "m1", Endpoint = "http://localhost:8080/", ContextSize = 32768, MaxTokens = 4096 }]
            },
            AppState = new AppState
            {
                ActiveModel = "m1",
                ActiveModelConfig = new ModelConfig { Id = "m1" }
            }
        };

        var json = JsonSerializer.Serialize(settings, Json.Settings.HarnessSettings);
        var back = JsonSerializer.Deserialize(json, Json.Settings.HarnessSettings);

        Expect(json.Contains("\"active_model\""), "settings keys are not snake_case");
        Expect(!json.Contains("\"active_model_config\""), "active_model_config is written to settings.json");
        Expect(back?.AppState?.ActiveModel == "m1" && back.UserSettings.SystemPrompt == "be brief", "settings values lost");
        var model = back?.UserSettings?.UserModels.SingleOrDefault();
        Expect(model?.ContextSize == 32768 && model.MaxTokens == 4096 && model.Endpoint == "http://localhost:8080/", "model values lost");

        var baseSettings = JsonSerializer.Deserialize("""{"user_settings":{"user_models":[{"id":"m1"}]}}""", Json.Settings.HarnessSettings);
        var minimal = baseSettings?.UserSettings;
        Expect(minimal?.RequestTimeout == new UserSettings().RequestTimeout, $"missing request_timeout became {minimal?.RequestTimeout} instead of the default");
        return Task.CompletedTask;
    }

    private static async Task SettingsFileParses(Workspace _)
    {
        if (!File.Exists(SettingsFile.DefaultPath))
        {
            throw new Skipped("no settings.json yet, one is created on the first normal start");
        }

        var text = await File.ReadAllTextAsync(SettingsFile.DefaultPath);
        HarnessSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize(text, Json.Settings.HarnessSettings);
        }
        catch (JsonException e)
        {
            throw new CheckFailed($"{SettingsFile.DefaultPath} is not valid: {e.Message}");
        }
        Expect(settings is not null, $"{SettingsFile.DefaultPath} contains null");
    }

    private static Task SessionsRoundTrip(Workspace ws)
    {
        var store = new SessionStore(ws.PathOf("history"));
        var extra = JsonSerializer.Deserialize("{\"signature\":\"abc\"}", Json.Api.DictionaryStringJsonElement)!;
        var saved = new SessionRecord
        {
            Id = SessionStore.NewId(),
            Title = "ăîșț title",
            Model = "m",
            Workspace = ws.Root,
            Messages =
            [
                new Message { Role = Role.User, Content = "ăîșț question" },
                new Message { Role = Role.Assistant, Extra = extra, ToolCalls = [new ToolCall { Id = "c1", Type = "function", Function = new FunctionCall { Name = "read_file", Arguments = "{\"path\":\"a\"}" } }] },
                new Message { Role = Role.Tool, ToolCallId = "c1", Content = "ok" }
            ]
        };
        Expect(store.Save(saved) is null, "the session file could not be written");

        var loaded = store.Find(saved.Id[..4]);
        Expect(loaded is { Title: "ăîșț title", Messages.Count: 3 }, "the session did not read back");
        Expect(loaded!.Messages[1].ToolCalls?[0].Function?.Arguments == "{\"path\":\"a\"}", "the tool call was lost");
        Expect(loaded.Messages[1].Extra?.ContainsKey("signature") == true, "extra message fields were lost");
        Expect(store.List().Count == 1, "the session list is wrong");
        return Task.CompletedTask;
    }

    private static Task LogsAreWritten(Workspace ws)
    {
        var folder = ws.PathOf("logs");
        using (var logger = new Logger.Logger { IsLogEnabled = true })
        {
            Expect(logger.Open(folder, "selftest") is null, "the log files could not be created");
            logger.LogError("ăîșț log");
            logger.LogTranscript("user", "ăîșț transcript");
        }

        Expect(File.ReadAllText(Directory.GetFiles(folder, "*" + Logger.Logger.LogExtension).Single()).Contains("ăîșț log"), "the log file lost its text");
        Expect(File.ReadAllText(Directory.GetFiles(folder, "*" + Logger.Logger.TranscriptExtension).Single()).Contains("ăîșț transcript"), "the transcript lost its text");
        return Task.CompletedTask;
    }

    private static async Task ToolsRoundTrip(Workspace ws)
    {
        ExpectStart(await ws.Run(new CreateFile(), """{"path":"src/a.txt","content":"one\ntwo ăîșț\nthree\n"}"""), "ok:");
        Expect(await ws.Run(new ReadFile(), """{"path":"src/a.txt","start_line":2,"end_line":2}""") == "two ăîșț", "read_file returned the wrong line");
        ExpectStart(await ws.Run(new EditFile(), """{"path":"src/a.txt","old_string":"three","new_string":"3"}"""), "ok:");
        Expect(File.ReadAllText(ws.PathOf("src/a.txt")) == "one\ntwo ăîșț\n3\n", "edit_file wrote the wrong content");
        ExpectStart(await ws.Run(new Grep(), """{"pattern":"ăîșț"}"""), "src/a.txt:2:");
        Expect((await ws.Run(new ListDirectory(), """{"path":"."}""")).Contains("src/"), "list_dir did not show the folder");
        ExpectStart(await ws.Run(new DeleteFileOrFolder(), """{"path":"src","recursive":true}"""), "ok:");
        Expect(!Directory.Exists(ws.PathOf("src")), "delete_file_or_folder left the folder");
    }

    private const string TinyPdf = """
        %PDF-1.4
        1 0 obj <</Type /Catalog /Pages 2 0 R>> endobj
        2 0 obj <</Type /Pages /Kids [3 0 R] /Count 1>> endobj
        3 0 obj <</Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Resources <</Font <</F1 4 0 R>>>> /Contents 5 0 R>> endobj
        4 0 obj <</Type /Font /Subtype /Type1 /BaseFont /Helvetica>> endobj
        5 0 obj <</Length 39>> stream
        BT /F1 12 Tf 10 50 Td (Hello pdf) Tj ET
        endstream endobj
        trailer <</Size 6 /Root 1 0 R>>
        %%EOF
        """;

    private static async Task DocumentsRead(Workspace ws)
    {
        using (var zip = System.IO.Compression.ZipFile.Open(ws.PathOf("d.docx"), System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
        {
            writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Hello docx</w:t></w:r></w:p></w:body></w:document>""");
        }
        File.WriteAllText(ws.PathOf("p.pdf"), TinyPdf);

        Expect(await ws.Run(new ReadFile(), """{"path":"d.docx"}""") == "Hello docx", "read_file did not return the text of a .docx");
        ExpectStart(await ws.Run(new ReadFile(), """{"path":"p.pdf"}"""), "--- page 1 ---\nHello pdf");
    }

    private static async Task EditKeepsCrlfAndBom(Workspace ws)
    {
        File.WriteAllBytes(ws.PathOf("w.txt"), [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("a\r\nb\r\n")]);

        ExpectStart(await ws.Run(new EditFile(), """{"path":"w.txt","old_string":"b","new_string":"c\nd"}"""), "ok:");

        var bytes = File.ReadAllBytes(ws.PathOf("w.txt"));
        Expect(bytes is [0xEF, 0xBB, 0xBF, ..], "BOM was removed");
        Expect(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) == "a\r\nc\r\nd\r\n", "line endings changed");
    }

    private static async Task BadArgumentsAreErrors(Workspace ws)
    {
        foreach (var tool in AllTools())
        {
            ExpectStart(await ws.Run(tool, "{}"), "error:");
        }
        Expect(await ws.Run(new ReadFile(), """{"path":5}""") == "error: path must be a string", "wrong type not reported");
    }

    private static async Task WebFetchWorks(Workspace ws)
    {
        var text = HtmlToText.Convert("<h1>A &amp; B</h1><script>x</script><a href=\"/p\">link</a>", new Uri("https://example.com/"));
        Expect(text == "# A & B\n\nlink (https://example.com/p)", $"HTML was not converted: {text}");
        ExpectStart(await ws.Run(new WebFetch(), """{"url":"http://127.0.0.1:9/"}"""), "error: the address is local or private");
    }

    private static async Task OutsidePathsRefused(Workspace ws)
    {
        var name = $"outside-{Guid.NewGuid():N}.txt";
        var outside = Path.Combine(Path.GetDirectoryName(ws.Root)!, name);
        try
        {
            foreach (var path in new[] { $"../{name}", outside.Replace("\\", "\\\\") })
            {
                ExpectStart(await ws.Run(new ReadFile(), $$"""{"path":"{{path}}"}"""), "error: path must be inside the workspace");
                ExpectStart(await ws.Run(new CreateFile(), $$"""{"path":"{{path}}","content":"x"}"""), "error: path must be inside the workspace");
            }
            Expect(!File.Exists(outside), "a file was created outside the workspace");
        }
        finally
        {
            try
            {
                if (File.Exists(outside))
                {
                    File.Delete(outside);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static Task ChangelogEmbedded(Workspace ws)
    {
        string? text = Changelog.ReadEmbedded();
        Expect(text != null && text.Contains("## [Unreleased]"), "CHANGELOG.md is not embedded in the binary");
        return Task.CompletedTask;
    }

    private static async Task BuiltInSkillsLoad(Workspace ws)
    {
        var names = SkillCatalog.BuiltIns.Select(s => s.Name).ToList();
        Expect(names.Contains("solv-guide") && names.Contains("skill-creator") && names.Contains("handoff") && names.Contains("init"), $"built-in skills missing, found: {string.Join(", ", names)}");
        ws.Session.Skills.Reload(ws.Session);
        string text = await ws.Run(new UseSkill(), """{"name":"skill-creator"}""");
        Expect(text.Contains("SKILL.md") && !text.Contains("$GLOBAL_SKILLS_FOLDER"), $"skill-creator did not load: {Shorten(text)}");
    }

    private static Task ConfigFolderOwnerOnly(Workspace ws)
    {
        string folder = Path.Combine(ws.Root, "owner-only");
        Expect(OwnerOnly.RestrictFolder(folder) is null, "could not set owner-only rights");
        Expect(OwnerOnly.IsOwnerOnlyFolder(folder), "the folder still grants rights to other users");
        return Task.CompletedTask;
    }

    private static async Task WorkspaceRootProtected(Workspace ws)
    {
        File.WriteAllText(ws.PathOf("keep.txt"), "x");

        foreach (var path in new[] { ".", "", "sub/.." })
        {
            ExpectStart(await ws.Run(new DeleteFileOrFolder(), $$"""{"path":"{{path}}","recursive":true}"""), "error:");
        }
        Expect(File.Exists(ws.PathOf("keep.txt")), "the workspace content was deleted");

        var project = ws.PathOf("project");
        Directory.CreateDirectory(project);
        ws.Session.WorkspaceRoot = project;
        ws.Session.SetSessionMode(SessionMode.Full);
        ExpectStart(await ws.Run(new DeleteFileOrFolder(), """{"path":"..","recursive":true}"""), "error:");
        Expect(Directory.Exists(project), "a folder containing the workspace was deleted in Full mode");
    }

    private static async Task LinksRefused(Workspace ws)
    {
        var outsideFile = ws.Root + "-secret.txt";
        File.WriteAllText(outsideFile, "needle outside");
        try
        {
            try
            {
                File.CreateSymbolicLink(ws.PathOf("linked.txt"), outsideFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                throw new Skipped($"symbolic links are unavailable: {e.Message}");
            }

            ExpectStart(await ws.Run(new ReadFile(), """{"path":"linked.txt"}"""), "error: path must be inside the workspace");
            var grep = await ws.Run(new Grep(), """{"pattern":"needle"}""");
            Expect(!grep.Contains("outside"), $"grep read through a symbolic link: {grep}");
        }
        finally
        {
            File.Delete(outsideFile);
        }
    }

    private static Task PathCaseFollowsOs(Workspace ws)
    {
        File.WriteAllText(ws.PathOf("a.txt"), "x");
        var chars = ws.Root.ToCharArray();
        int index = Array.FindLastIndex(chars, char.IsLetter);
        chars[index] = char.IsUpper(chars[index]) ? char.ToLowerInvariant(chars[index]) : char.ToUpperInvariant(chars[index]);
        var otherCase = Path.Combine(new string(chars), "a.txt");

        var resolved = ws.Context.ResolveInWorkspace(otherCase);
        if (OperatingSystem.IsLinux())
        {
            Expect(resolved is null, "a differently cased path was accepted on Linux");
        }
        else
        {
            Expect(resolved is not null, "a differently cased path inside the workspace was refused");
        }
        return Task.CompletedTask;
    }

    private static Task ModesDecide(Workspace ws)
    {
        var expected = new (SessionMode Mode, Risk Risk, Decision Decision)[]
        {
            (SessionMode.Manual, Risk.ReadOnly, Decision.Allow),
            (SessionMode.Manual, Risk.Write, Decision.Ask),
            (SessionMode.Plan, Risk.Write, Decision.Block),
            (SessionMode.Plan, Risk.Destructive, Decision.Block),
            (SessionMode.Edit, Risk.Write, Decision.Allow),
            (SessionMode.Edit, Risk.Destructive, Decision.Ask),
            (SessionMode.Restricted, Risk.Destructive, Decision.Allow),
            (SessionMode.Auto, Risk.Destructive, Decision.Allow)
        };
        foreach (var (mode, risk, decision) in expected)
        {
            ws.Session.SetSessionMode(mode);
            var actual = ws.Session.GetDecisionForRisk(risk);
            Expect(actual == decision, $"{mode} + {risk}: expected {decision}, got {actual}");
        }
        Expect(SessionData.RemovesTool(SessionMode.Restricted, new RunShell()) && !SessionData.RemovesTool(SessionMode.Auto, new RunShell()), "Restricted mode does not remove run_shell");
        Expect(ShellAllowList.IsReadOnly("git status"), "git status is not on the read-only shell list");
        Expect(!ShellAllowList.IsReadOnly("git status; rm -rf x"), "a chained shell command passed the read-only list");
        ws.Session.SetSessionMode(SessionMode.Auto);
        ws.Session.MarkUntrusted("web_fetch");
        ws.Session.KnownUrls.AddFrom("a link (https://example.com/page).");
        Expect(ToolApproval.IsSink(new RunShell(), ArgsOf("""{"command":"echo x > a.txt"}"""), ws.Context), "with untrusted input, a writing shell command is not a sink");
        Expect(!ToolApproval.IsSink(new RunShell(), ArgsOf("""{"command":"git status"}"""), ws.Context), "with untrusted input, git status became a sink");
        Expect(!ToolApproval.IsSink(new WebFetch(), ArgsOf("""{"url":"https://example.com/page"}"""), ws.Context), "a URL from a result was not found again");
        Expect(ToolApproval.IsSink(new WebFetch(), ArgsOf("""{"url":"https://example.com/page?d=x"}"""), ws.Context), "a new URL is not a sink");
        Expect(UntrustedInput.Unwrap(UntrustedInput.Wrap("web_fetch", "text")) == "text", "the untrusted marker does not unwrap");
        return Task.CompletedTask;
    }

    private static Dictionary<string, JsonElement> ArgsOf(string json)
    {
        return JsonSerializer.Deserialize(json, Json.Api.DictionaryStringJsonElement)!;
    }

    private static async Task ShellExitCode(Workspace ws)
    {
        var command = OperatingSystem.IsWindows() ? "Write-Output hello; exit 3" : "echo hello; exit 3";

        var result = await ws.Run(new RunShell(), JsonSerializer.Serialize(new Dictionary<string, string> { ["command"] = command }, Json.Api.DictionaryStringString));

        ExpectStart(result, "exit code: 3");
        Expect(result.Contains("hello"), $"output missing: \"{Shorten(result)}\"");
    }

    private static async Task ShellUnicode(Workspace ws)
    {
        var command = OperatingSystem.IsWindows() ? "Write-Output 'ăîșț ●'" : "echo 'ăîșț ●'";

        var result = await ws.Run(new RunShell(), JsonSerializer.Serialize(new Dictionary<string, string> { ["command"] = command }, Json.Api.DictionaryStringString));

        Expect(result.Contains("ăîșț ●"), $"expected \"ăîșț ●\", got \"{Shorten(result)}\"");
    }

    private static async Task ShellSyntaxError(Workspace ws)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new Skipped("PowerShell only");
        }

        var result = await ws.Run(new RunShell(), """{"command":"cd x && dir"}""");

        ExpectStart(result, "exit code: 1");
        Expect(result.Contains("syntax error") && !result.Contains("CLIXML"), $"unreadable error: \"{Shorten(result)}\"");
    }

    private static async Task ShellTimeout(Workspace ws)
    {
        var command = OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 20" : "sleep 20";
        var clock = Stopwatch.StartNew();

        var result = await ws.Run(new RunShell(), JsonSerializer.Serialize(new Dictionary<string, string> { ["command"] = command, ["timeout_seconds"] = "1" }, Json.Api.DictionaryStringString));

        ExpectStart(result, "error: timed out after 1 s");
        Expect(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed.TotalSeconds:0} s to stop");
    }

    private static async Task ShellNoPasswordPrompt(Workspace ws)
    {
        var command = OperatingSystem.IsWindows() ? "Write-Output \"prompt=$env:GIT_TERMINAL_PROMPT\"" : "echo \"prompt=$GIT_TERMINAL_PROMPT\"";

        var result = await ws.Run(new RunShell(), JsonSerializer.Serialize(new Dictionary<string, string> { ["command"] = command }, Json.Api.DictionaryStringString));

        Expect(result.Contains("prompt=0"), $"GIT_TERMINAL_PROMPT not set: \"{Shorten(result)}\"");
    }

    private static Task CredentialsRoundTrip(Workspace ws)
    {
        string path = ws.PathOf(Path.Combine(".solv", Credentials.FileName));

        Credentials.Save(path, "selftest", "selftest-key-123");

        Expect(Credentials.Read(path, "SELFTEST") == "selftest-key-123", "the saved key did not read back");
        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(path);
            Expect(mode == OwnerOnly.Mode, $"file mode is {mode}, expected {OwnerOnly.Mode}");
        }
        return Task.CompletedTask;
    }

    private static Task AppFolderIsWritable(Workspace ws)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Expect(AppFolder.Current == AppContext.BaseDirectory || AppFolder.Current == home, $"app folder is {AppFolder.Current}, expected the exe folder or {home}");
        Expect(AppFolder.CanWrite(AppFolder.Current), $"{Path.Combine(AppFolder.Current, AppFolder.ConfigFolder)} is not writable");

        string blocked = ws.PathOf("blocked");
        File.WriteAllText(blocked, "a file where the folder should be");
        string fallback = ws.PathOf("home");
        Expect(AppFolder.Choose(blocked, fallback) == fallback, "a folder that cannot be written did not fall back to the home folder");
        return Task.CompletedTask;
    }

    private static Task UpdateWorks(Workspace ws)
    {
        Expect(Updater.SystemName(RuntimeInformation.RuntimeIdentifier) is not null, $"no release build matches {RuntimeInformation.RuntimeIdentifier}");
        string zip = ws.PathOf("release.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("solventius-harness-1.0.0-test/solv").Open());
            writer.Write("binary");
        }
        string target = ws.PathOf("solv.new");
        Expect(Updater.ExtractBinary(zip, "solv", target), "the binary was not found in the zip");
        Expect(File.ReadAllText(target) == "binary", "the unpacked binary has the wrong content");
        var release = JsonSerializer.Deserialize("""{"tag_name":"v1.0.0","assets":[{"name":"SHA256SUMS","browser_download_url":"https://example.com/s"}]}""", Json.Api.GitHubRelease);
        Expect(release?.TagName == "v1.0.0" && release.Assets?[0].BrowserDownloadUrl == "https://example.com/s", "the GitHub release JSON does not parse");
        var state = JsonSerializer.Deserialize(JsonSerializer.Serialize(new UpdateCheckState { Date = "2026-01-02", Count = 3, LatestVersion = "1.0.0" }, Json.Api.UpdateCheckState), Json.Api.UpdateCheckState);
        Expect(state is { Date: "2026-01-02", Count: 3, LatestVersion: "1.0.0" }, "the update check state does not round-trip");
        Expect(UserPath.Contains(OperatingSystem.IsWindows() ? @"C:\a;C:\solv\" : "/a:/solv/", OperatingSystem.IsWindows() ? @"C:\SOLV" : "/solv", OperatingSystem.IsWindows()), "the PATH entry check does not match");
        return Task.CompletedTask;
    }

    private static async Task ShellHidesKeys(Workspace ws)
    {
        string name = $"SOLV_SELFTEST_KEY_{Guid.NewGuid():N}"[..26].ToUpperInvariant();
        Environment.SetEnvironmentVariable(name, "selftest-secret");
        try
        {
            ws.Context.Settings.UserSettings.Backends = [new Backends { Id = "selftest", ApiKeyEnv = name }];
            var command = OperatingSystem.IsWindows() ? $"Write-Output \"key=[$env:{name}]\"" : $"echo \"key=[${name}]\"";

            var result = await ws.Run(new RunShell(), JsonSerializer.Serialize(new Dictionary<string, string> { ["command"] = command }, Json.Api.DictionaryStringString));

            Expect(result.Contains("key=[]"), $"key variable reached the shell: \"{Shorten(result)}\"");
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    private static Task ControlCIsAKey(Workspace _)
    {
        if (Console.IsInputRedirected)
        {
            throw new Skipped("input is redirected, no console");
        }

        bool before = Console.TreatControlCAsInput;
        try
        {
            Console.TreatControlCAsInput = true;
            Expect(Console.TreatControlCAsInput, "Ctrl+C still stops the program");
        }
        catch (IOException e)
        {
            throw new CheckFailed($"Ctrl+C cannot be read as a key: {e.Message}");
        }
        finally
        {
            try
            {
                Console.TreatControlCAsInput = before;
            }
            catch (IOException)
            {
            }
        }
        return Task.CompletedTask;
    }

    private static Task ClipboardAnswers(Workspace _)
    {
        var (path, error) = UI.LineEditor.ClipboardImage.TryPaste();

        Expect(path is not null || error is not null, "no path and no error");
        if (path is not null && path.StartsWith(UI.LineEditor.ClipboardImage.Folder, StringComparison.Ordinal))
        {
            File.Delete(path);
        }
        return Task.CompletedTask;
    }
}
