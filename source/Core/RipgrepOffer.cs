using System.Diagnostics;

using SolventiusHarness.Tools;
using SolventiusHarness.UI;

namespace SolventiusHarness.Core;

public sealed class RipgrepOffer(IUserInterface ui)
{
    public const string ManualHint = "Install it from https://github.com/BurntSushi/ripgrep#installation, then start solv again.";

    public Func<string?> Find { get; set; } = () => Ripgrep.Path;
    public Func<string?> Refresh { get; set; } = Ripgrep.Refresh;
    public Func<string, bool> OnPath { get; set; } = program => Ripgrep.FindOnPath(program) != null;
    public Func<string, IReadOnlyList<string>, CancellationToken, Task<int>> Run { get; set; } = RunVisible;
    public bool IsWindows { get; set; } = OperatingSystem.IsWindows();
    public bool IsMac { get; set; } = OperatingSystem.IsMacOS();

    public (string Exe, string[] Args)? InstallCommand()
    {
        if (IsWindows && OnPath("winget"))
        {
            return ("winget", ["install", "--id", "BurntSushi.ripgrep.MSVC", "--exact", "--accept-source-agreements", "--accept-package-agreements"]);
        }
        if (IsMac && OnPath("brew"))
        {
            return ("brew", ["install", "ripgrep"]);
        }
        return null;
    }

    public async Task OfferAsync(CancellationToken ct)
    {
        if (Find() != null)
        {
            return;
        }
        if (InstallCommand() is not var (exe, args))
        {
            ui.ShowInfo($"Tip: grep is much faster with ripgrep (rg). {(IsWindows || IsMac ? "" : "Install the ripgrep package with your package manager (for example sudo apt install ripgrep), or: ")}{ManualHint}");
            return;
        }

        string command = $"{exe} {string.Join(' ', args)}";
        var answer = await ui.AskChoiceAsync(
            "ripgrep (rg) is not installed. grep searches big projects much faster with it. Install it now?",
            [("Yes", $"run {command}"), ("No", "solv asks again after the next update")],
            false,
            ct);
        string reply = answer?.Trim() ?? "";
        if (reply != "1" && !reply.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        int exit;
        try
        {
            exit = await Run(exe, args, ct);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ui.ShowWarning($"Could not run {exe}: {e.Message}. {ManualHint}");
            return;
        }
        if (exit != 0)
        {
            ui.ShowWarning($"{command} failed (exit code {exit}). {ManualHint}");
            return;
        }
        ui.ShowInfo(Refresh() is { } path
            ? $"ripgrep installed: grep now uses {path}."
            : "ripgrep installed. Start solv again so grep can find it.");
    }

    private static async Task<int> RunVisible(string exe, IReadOnlyList<string> args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("the process did not start");
        await process.WaitForExitAsync(ct);
        return process.ExitCode;
    }
}
