using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace SolventiusHarness.Tools;

public static class Ripgrep
{
    private const int MaxEvents = 20000;

    public static string? Path { get; set; } = FindOnPath("rg");

    public static string? Refresh()
    {
        return Path = FindOnPath("rg");
    }

    public sealed record Match(string File, int Line, string Text, int ByteStart, int ByteEnd);

    public sealed record Result(List<Match> Matches, bool StoppedEarly, bool Capped);

    public static async Task<Result?> SearchAsync(string exe, string folder, string pattern, bool regex, bool ignoreCase, int maxPerFile, long maxFileBytes, TimeSpan timeout, CancellationToken ct, IEnumerable<string>? excludeFolders = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = folder
        };
        foreach (var arg in new[] { "--json", "--no-config", "--hidden", "--no-require-git", "--no-ignore-global", "--no-ignore-parent", "--no-ignore-exclude", "--max-count", maxPerFile.ToString(), "--max-filesize", maxFileBytes.ToString() })
        {
            psi.ArgumentList.Add(arg);
        }
        foreach (var excluded in excludeFolders ?? [])
        {
            psi.ArgumentList.Add("--glob");
            psi.ArgumentList.Add($"!{excluded}/");
        }
        if (ignoreCase)
        {
            psi.ArgumentList.Add("--ignore-case");
        }
        else
        {
            psi.ArgumentList.Add("--case-sensitive");
        }
        if (!regex)
        {
            psi.ArgumentList.Add("--fixed-strings");
        }
        psi.ArgumentList.Add("--regexp");
        psi.ArgumentList.Add(pattern);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(".");

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
        if (process is null)
        {
            return null;
        }

        using (process)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(timeout);
            var matches = new List<Match>();
            bool stopped = false;
            bool capped = false;
            var errors = process.StandardError.ReadToEndAsync(timer.Token);
            bool aborted = false;
            try
            {
                while (await process.StandardOutput.ReadLineAsync(timer.Token) is { } line)
                {
                    if (ReadMatch(line, folder) is { } match)
                    {
                        matches.Add(match);
                        if (matches.Count >= MaxEvents)
                        {
                            capped = true;
                            aborted = true;
                            break;
                        }
                    }
                }
                if (!capped)
                {
                    await process.WaitForExitAsync(timer.Token);
                    await errors;
                }
            }
            catch (OperationCanceledException)
            {
                aborted = true;
                KillProcess(process);
                ct.ThrowIfCancellationRequested();
                stopped = true;
            }
            finally
            {
                if (aborted)
                {
                    KillProcess(process);
                }
            }

            if (stopped || capped)
            {
                return new Result(matches, stopped, capped);
            }
            return process.ExitCode is 0 or 1 ? new Result(matches, false, false) : null;
        }
    }

    private static void KillProcess(Process process)
    {
        if (process.HasExited)
        {
            return;
        }
        try
        {
            process.Kill(true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }

    private static Match? ReadMatch(string line, string folder)
    {
        if (!line.Contains("\"type\":\"match\"", StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(line);
            var data = doc.RootElement.GetProperty("data");
            if (!data.GetProperty("path").TryGetProperty("text", out var path) || !data.GetProperty("lines").TryGetProperty("text", out var text))
            {
                return null;
            }
            int start = 0;
            int end = 0;
            if (data.TryGetProperty("submatches", out var subs) && subs.GetArrayLength() > 0)
            {
                start = subs[0].GetProperty("start").GetInt32();
                end = subs[0].GetProperty("end").GetInt32();
            }
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, path.GetString()!));
            return new Match(full, data.GetProperty("line_number").GetInt32(), text.GetString()!.TrimEnd('\r', '\n'), start, end);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public static int CharIndex(string text, int byteOffset)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Encoding.UTF8.GetCharCount(bytes, 0, Math.Clamp(byteOffset, 0, bytes.Length));
    }

    public static string? FindOnPath(string program)
    {
        string name = OperatingSystem.IsWindows() ? program + ".exe" : program;
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (path is null)
        {
            return null;
        }
        foreach (var dir in path.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = System.IO.Path.Combine(dir.Trim('"'), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
            }
        }
        return null;
    }
}
