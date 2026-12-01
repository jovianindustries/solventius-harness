using System.Diagnostics;

namespace SolventiusHarness.Core;

public static class Restart
{
    public static List<string> Arguments(IReadOnlyList<string> args, string? sessionId, string? workspace = null)
    {
        var result = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == SolventiusHarness.Arguments.Resume)
            {
                if (i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    i++;
                }
                continue;
            }
            if (args[i] == SolventiusHarness.Arguments.Workspace && workspace != null)
            {
                i++;
                continue;
            }
            if (args[i] == SolventiusHarness.Arguments.ModelSelect)
            {
                i++;
                continue;
            }
            if (args[i] == SolventiusHarness.Arguments.Continue)
            {
                continue;
            }
            if (args[i] == SolventiusHarness.Arguments.Setup)
            {
                if (i + 1 < args.Count && FirstRunSetup.IsTarget(args[i + 1]))
                {
                    i++;
                }
                continue;
            }
            result.Add(args[i]);
        }
        if (workspace != null)
        {
            result.Add(SolventiusHarness.Arguments.Workspace);
            result.Add(workspace);
        }
        if (sessionId != null)
        {
            result.Add(SolventiusHarness.Arguments.Resume);
            result.Add(sessionId);
        }
        return result;
    }

    public static ProcessStartInfo StartInfo(IReadOnlyList<string> args)
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("the path of this program is unknown");
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            WorkingDirectory = Directory.GetCurrentDirectory()
        };
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        }
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        return start;
    }

    public static int Run(IReadOnlyList<string> args, string? sessionId, string? workspace)
    {
        Console.CancelKeyPress += (_, e) => e.Cancel = true;
        try
        {
            using var child = Process.Start(StartInfo(Arguments(args, sessionId, workspace)));
            if (child is null)
            {
                Console.Error.WriteLine("Restart failed: solv did not start.");
                return 1;
            }
            child.WaitForExit();
            return child.ExitCode;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            Console.Error.WriteLine($"Restart failed: {e.Message}");
            return 1;
        }
    }
}
