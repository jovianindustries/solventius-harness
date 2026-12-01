using System.ComponentModel;
using System.Diagnostics;

namespace SolventiusHarness.Core;

public static class LogViewer
{
    public const int TailLines = 200;

    private static readonly string[] LinuxTerminals = ["x-terminal-emulator", "gnome-terminal", "konsole", "xfce4-terminal", "kitty", "alacritty", "wezterm", "xterm"];

    public static bool TryOpen(string path, string title)
    {
        ProcessStartInfo? start = OperatingSystem.IsWindows() ? WindowsCommand(path, title)
            : OperatingSystem.IsMacOS() ? MacCommand(path)
            : OperatingSystem.IsLinux() && HasDisplay() ? LinuxCommand(path, FindOnPath)
            : null;
        if (start == null)
        {
            return false;
        }
        try
        {
            using var process = Process.Start(start);
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public static string FollowCommand(string path)
    {
        return OperatingSystem.IsWindows()
            ? $"Get-Content -LiteralPath '{PowerShellQuote(path)}' -Wait -Tail {TailLines}"
            : $"tail -n {TailLines} -f '{path.Replace("'", "'\\''")}'";
    }

    public static ProcessStartInfo WindowsCommand(string path, string title)
    {
        string script = $"$Host.UI.RawUI.WindowTitle = '{PowerShellQuote(title)}'; Get-Content -LiteralPath '{PowerShellQuote(path)}' -Wait -Tail {TailLines}";
        return new ProcessStartInfo("powershell.exe", $"-NoProfile -NoExit -Command \"{script.Replace("\"", "\\\"")}\"") { UseShellExecute = true };
    }

    public static string PowerShellQuote(string text)
    {
        var quoted = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            quoted.Append(c);
            if (c is '\'' or '‘' or '’' or '‚' or '‛')
            {
                quoted.Append(c);
            }
        }
        return quoted.ToString();
    }

    public static ProcessStartInfo MacCommand(string path)
    {
        string shell = $"tail -n {TailLines} -f '{path.Replace("'", "'\\''")}'";
        string apple = shell.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var start = new ProcessStartInfo("osascript") { UseShellExecute = false };
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add($"tell application \"Terminal\" to do script \"{apple}\"");
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add("tell application \"Terminal\" to activate");
        return start;
    }

    public static ProcessStartInfo? LinuxCommand(string path, Func<string, bool> exists)
    {
        string? terminal = LinuxTerminals.FirstOrDefault(exists);
        if (terminal == null)
        {
            return null;
        }
        var start = new ProcessStartInfo(terminal) { UseShellExecute = false };
        string[] before = terminal switch
        {
            "gnome-terminal" => ["--"],
            "wezterm" => ["start", "--"],
            "xfce4-terminal" => ["-x"],
            "kitty" => [],
            _ => ["-e"]
        };
        foreach (string arg in before)
        {
            start.ArgumentList.Add(arg);
        }
        start.ArgumentList.Add("tail");
        start.ArgumentList.Add("-n");
        start.ArgumentList.Add(TailLines.ToString());
        start.ArgumentList.Add("-f");
        start.ArgumentList.Add(path);
        return start;
    }

    private static bool HasDisplay()
    {
        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
    }

    private static bool FindOnPath(string name)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        return path != null && path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Any(dir => File.Exists(Path.Combine(dir, name)));
    }
}
