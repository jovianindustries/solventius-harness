using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class RunShell : ITool
{
    public Risk Risk { get; } = Risk.Destructive;
    public string Name => RunShellDefinition.Function?.Name!;
    public Tool Definition => RunShellDefinition;

    private const int MaxOutputChars = 8000;

    private static string Truncate(string text, ToolContext ctx)
    {
        int maxChars = ctx.SmallContext ? MaxOutputChars / 2 : MaxOutputChars;
        if (text.Length <= maxChars)
        {
            return text;
        }

        var savedTo = ctx.SaveShellOutput(text, ctx.SessionData.WorkspaceRoot!);
        string rest = savedTo == null ? "the full text was not saved" : $"full text saved to {savedTo}, use grep or read_file on it";
        return $"[output is {text.Length} chars; {rest}. Showing the end:]\n{text[^maxChars..]}";
    }

    private static readonly Tool RunShellDefinition = new()
    {
        Type = "function",
        Function = new FunctionDefinition
        {
            Name = "run_shell",
            Description = "executes a shell command, based on the detected operating system",
            Parameters = JsonNode
                .Parse(
                    """
                    {
                    "type": "object",
                    "properties": {
                        "command": {"type": "string",  "description": "The command to run. Windows: PowerShell 5.1, use ; not &&. Linux/macOS: /bin/sh"},
                        "timeout_seconds": {"type": "integer", "description": "Max seconds to wait. Default to 120, max 600. Set higher for builds, downloads, test suites and other processes that might need it."}
                        },
                    "required": ["command"]
                    }
                    """
                )!
                .AsObject()
        }
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext ctx, CancellationToken ct)
    {
        var toolArgs = new ToolArgs(args);
        string query = toolArgs.String("command");
        int timeoutSeconds = GetTimeout(toolArgs);
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (string.IsNullOrEmpty(query))
        {
            return "error: command must not be empty";
        }

        ProcessStartInfo processStartInfo = Shell.Start(query, ctx.SessionData.WorkspaceRoot!, ctx.HiddenVariables);
        Process? process;
        try
        {
            process = Process.Start(processStartInfo);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return $"error: command could not be run: {e.Message}";
        }
        using (process)
        {
            if (process == null)
            {
                return "error: command could not be run, process failed to spawn";
            }
            process.StandardInput.Close();

            using CancellationTokenSource readStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var stdout = new CappedOutput();
            var stderr = new CappedOutput();
            Task readers = Task.WhenAll(stdout.ReadAsync(process.StandardOutput, readStop.Token), stderr.ReadAsync(process.StandardError, readStop.Token));

            using CancellationTokenSource timeOut = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeOut.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            try
            {
                await process.WaitForExitAsync(timeOut.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(true);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                }
                await FinishReading(readers, readStop);
                if (ct.IsCancellationRequested)
                {
                    throw;
                }

                return $"error: timed out after {timeoutSeconds} s\n{Truncate(stdout.Text, ctx)}";
            }

            bool complete = await FinishReading(readers, readStop);
            string err = stderr.Text;
            string body = err.Length == 0 ? stdout.Text : $"{stdout.Text}\nstderr:\n{err}";
            string note = complete ? "" : "\n[a process started by the command still holds the output open; stopped reading it]";
            return $"exit code: {process.ExitCode}\n{Truncate(body, ctx)}{note}";
        }
    }

    private static async Task<bool> FinishReading(Task readers, CancellationTokenSource readStop)
    {
        try
        {
            await readers.WaitAsync(ReadGrace);
            return true;
        }
        catch (TimeoutException)
        {
            await readStop.CancelAsync();
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static readonly TimeSpan ReadGrace = TimeSpan.FromSeconds(2);    public const int MaxCapturedChars = 4_000_000;

    private sealed class CappedOutput
    {
        private readonly System.Text.StringBuilder _text = new();
        private long _dropped;

        public string Text
        {
            get
            {
                lock (_text)
                {
                    int extra = Math.Max(0, _text.Length - MaxCapturedChars);
                    return _dropped + extra == 0 ? _text.ToString() : $"[first {_dropped + extra} chars not kept]\n{_text.ToString(extra, _text.Length - extra)}";
                }
            }
        }

        public async Task ReadAsync(StreamReader reader, CancellationToken ct)
        {
            var buffer = new char[8192];
            try
            {
                int read;
                while ((read = await reader.ReadAsync(buffer, ct)) > 0)
                {
                    lock (_text)
                    {
                        _text.Append(buffer, 0, read);
                        if (_text.Length > 2 * MaxCapturedChars)
                        {
                            int drop = _text.Length - MaxCapturedChars;
                            _text.Remove(0, drop);
                            _dropped += drop;
                        }
                    }
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }
    }

    public string? Describe(Dictionary<string, JsonElement> args, ToolContext context)
    {
        var toolArgs = new ToolArgs(args);
        string query = toolArgs.String("command");
        int timeoutSeconds = GetTimeout(toolArgs);
        if (toolArgs.Error != null)
        {
            return null;
        }
        return $"run: {query} (timeout {timeoutSeconds} s)";
    }

    public static string? CommandOf(Dictionary<string, JsonElement> args)
    {
        var toolArgs = new ToolArgs(args);
        string query = toolArgs.String("command");
        return toolArgs.Error == null ? query.Trim() : null;
    }

    private static readonly char[] TokenSeparators = [' ', '\t', '\r', '\n', '|', ';', '&', '<', '>', '(', ')', '{', '}', '`', '\'', '"', '\u2018', '\u2019', '\u201C', '\u201D', '=', ','];
    private static readonly char[] GlobChars = ['*', '?', '['];

    public static string? BlockedPathIn(Dictionary<string, JsonElement> args, ToolContext context)
    {
        if (CommandOf(args) is not { Length: > 0 } command)
        {
            return null;
        }
        foreach (string token in command.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(t => t.LastIndexOf(':') is >= 0 and var colon && !(colon == 1 && char.IsAsciiLetter(t[0])) ? new[] { t, t[(colon + 1)..] } : [t]))
        {
            string path = token;
            bool devicePrefix = path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal);
            int glob = path.IndexOfAny(GlobChars, devicePrefix ? 4 : 0);
            if (glob >= 0)
            {
                path = path[..Math.Max(0, path[..glob].LastIndexOfAny(['/', '\\']))];
            }
            path = path.TrimEnd('/', '\\');
            if (path.Length == 0 || path.StartsWith('-') || path == ".")
            {
                continue;
            }
            if (context.IsBlockedPath(devicePrefix ? path : path.Replace('\\', '/')))
            {
                return token;
            }
        }
        return null;
    }

    public static bool IsReadOnlyCommand(Dictionary<string, JsonElement> args, ToolContext? context = null)
    {
        if (CommandOf(args) is not { } query || !ShellAllowList.IsReadOnly(query, context == null ? null : context.IsInsideWorkspace))
        {
            return false;
        }
        if (context != null && ShellAllowList.IsGitReadCommand(query))
        {
            if (!ShellAllowList.HasSafeGitConfig(context.SessionData.WorkspaceRoot))
            {
                return false;
            }
            if (ShellAllowList.IsGitContentCommand(query) && context.Ignores?.Blocked.Count > 0)
            {
                return false;
            }
        }
        return true;
    }

    public const int MaxTimeoutSeconds = 600;

    private static int GetTimeout(ToolArgs toolArgs)
    {
        int timeoutSeconds = toolArgs.Int("timeout_seconds", 120);
        return timeoutSeconds > 0 ? Math.Min(timeoutSeconds, MaxTimeoutSeconds) : 120;
    }
}