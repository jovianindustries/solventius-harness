using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Mcp;

public sealed class StdioTransport : IMcpTransport
{
    private const int StderrLines = 5;

    private readonly Process _process;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly Queue<string> _lastErrors = new();
    private readonly Action<string>? _log;
    private readonly string _label;
    private volatile bool _closed;

    public string? ProtocolVersion { get; set; }
    public bool IsOpen => !_closed;

    private StdioTransport(Process process, string label, Action<string>? log)
    {
        _process = process;
        _label = label;
        _log = log;
        _ = Task.Run(ReadOutputAsync);
        _ = Task.Run(ReadErrorsAsync);
    }

    public static StdioTransport Start(string command, IReadOnlyList<string> args, IReadOnlyDictionary<string, string?> env, string workingDirectory, Action<string>? log)
    {
        string file = ResolveCommand(command, Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows());
        var psi = new ProcessStartInfo
        {
            FileName = file,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Environment.CurrentDirectory
        };
        if (OperatingSystem.IsWindows() && IsBatchFile(file))
        {
            if (file.IndexOfAny(['%', '"', '\r', '\n']) >= 0)
            {
                throw new McpTransportException($"the command '{file}' has a % or a quote, which a .cmd or .bat file cannot receive safely. Start the program directly (for example node with the script path)", delivered: false);
            }
            if (args.FirstOrDefault(a => a.IndexOfAny(['%', '"', '\r', '\n']) >= 0) is { } unsafeArg)
            {
                throw new McpTransportException($"the argument '{unsafeArg}' has a % or a quote, which a .cmd or .bat file cannot receive safely. Start the program directly (for example node with the script path)", delivered: false);
            }
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") is { Length: > 0 } shell ? shell : "cmd.exe";
            psi.Arguments = BatchArguments(file, args);
        }
        else
        {
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
        }
        foreach (var (name, value) in env)
        {
            if (value is null)
            {
                psi.Environment.Remove(name);
            }
            else
            {
                psi.Environment[name] = value;
            }
        }
        var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            process.Dispose();
            throw new McpTransportException($"could not start '{command}': {e.Message}", delivered: false, e);
        }
        return new StdioTransport(process, command, log);
    }

    public static bool IsBatchFile(string file)
    {
        return file.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
    }

    public static string BatchArguments(string file, IReadOnlyList<string> args)
    {
        return $"/d /s /c \"{string.Join(" ", new[] { file }.Concat(args).Select(QuoteForBatch))}\"";
    }

    private static string QuoteForBatch(string arg)
    {
        int slashes = arg.Length - arg.TrimEnd('\\').Length;
        return $"\"{arg}{new string('\\', slashes)}\"";
    }

    public static string ResolveCommand(string command, string? path, bool windows)
    {
        if (!windows || Path.HasExtension(command) || command.Contains('/') || command.Contains('\\'))
        {
            return command;
        }
        string[] extensions = [".exe", ".cmd", ".bat", ".com"];
        foreach (var folder in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var extension in extensions)
            {
                try
                {
                    string candidate = Path.Combine(folder.Trim('"'), command + extension);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                }
            }
        }
        return command;
    }

    public async Task<JsonObject> RequestAsync(JsonObject message, CancellationToken ct)
    {
        string id = JsonRpc.IdKey(message) ?? throw new ArgumentException("request without id");
        if (_closed)
        {
            throw new McpTransportException(ExitText(), delivered: false);
        }
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        if (_closed)
        {
            _pending.TryRemove(id, out _);
            throw new McpTransportException(ExitText(), delivered: false);
        }
        try
        {
            try
            {
                await WriteAsync(message, ct);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
            {
                throw new McpTransportException(ExitText(), delivered: false, e);
            }
            return await answer.Task.WaitAsync(ct);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task NotifyAsync(JsonObject message, CancellationToken ct)
    {
        if (_closed)
        {
            throw new McpTransportException(ExitText(), delivered: false);
        }
        try
        {
            await WriteAsync(message, ct);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw new McpTransportException(ExitText(), delivered: false, e);
        }
    }

    private async Task WriteAsync(JsonObject message, CancellationToken ct)
    {
        string line = message.ToJsonString();
        await _write.WaitAsync(ct);
        Task write = WriteLineAsync(line);
        try
        {
            await write.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            KillStuckServer();
            throw;
        }
    }

    private async Task WriteLineAsync(string line)
    {
        try
        {
            await _process.StandardInput.WriteAsync((line + "\n").AsMemory(), CancellationToken.None);
            await _process.StandardInput.FlushAsync(CancellationToken.None);
        }
        finally
        {
            _write.Release();
        }
    }

    private void KillStuckServer()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
    }

    private async Task ReadOutputAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0)
                {
                    continue;
                }
                var message = JsonRpc.ParseObject(line);
                if (message is null)
                {
                    _log?.Invoke($"MCP {_label} (not JSON): {Secrets.Hide(Cut(line))}");
                    continue;
                }
                if (JsonRpc.IsServerRequest(message))
                {
                    var reply = JsonRpc.AnswerServerRequest(message);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await WriteAsync(reply, CancellationToken.None);
                        }
                        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
                        {
                        }
                    });
                    continue;
                }
                if (JsonRpc.IsResponse(message) && JsonRpc.IdKey(message) is { } id && _pending.TryRemove(id, out var answer))
                {
                    answer.TrySetResult(message);
                    continue;
                }
                _log?.Invoke($"MCP {_label}: {Secrets.Hide(Cut(line))}");
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        _closed = true;
        try
        {
            if (!_process.WaitForExit(500))
            {
                _process.Refresh();
            }
        }
        catch (Exception e) when (e is InvalidOperationException or SystemException)
        {
        }
        var failure = new McpTransportException(ExitText(), delivered: true);
        foreach (var id in _pending.Keys.ToList())
        {
            if (_pending.TryRemove(id, out var answer))
            {
                answer.TrySetException(failure);
            }
        }
    }

    private async Task ReadErrorsAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync() is { } line)
            {
                if (line.Trim().Length == 0)
                {
                    continue;
                }
                string text = Secrets.Hide(Cut(line));
                lock (_lastErrors)
                {
                    _lastErrors.Enqueue(text);
                    while (_lastErrors.Count > StderrLines)
                    {
                        _lastErrors.Dequeue();
                    }
                }
                _log?.Invoke($"MCP {_label} stderr: {text}");
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private string ExitText()
    {
        string code;
        try
        {
            code = _process.HasExited ? $" (exit code {_process.ExitCode})" : "";
        }
        catch (InvalidOperationException)
        {
            code = "";
        }
        string errors;
        lock (_lastErrors)
        {
            errors = _lastErrors.Count > 0 ? ": " + string.Join(" | ", _lastErrors) : "";
        }
        return $"the server process ended{code}{errors}";
    }

    private static string Cut(string text)
    {
        return text.Length <= 300 ? text : text[..300] + "…";
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        try
        {
            if (!_process.HasExited)
            {
                try
                {
                    _process.StandardInput.Close();
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
                {
                }
                using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                try
                {
                    await _process.WaitForExitAsync(wait.Token);
                }
                catch (OperationCanceledException)
                {
                }
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
        }
        _process.Dispose();
    }
}
