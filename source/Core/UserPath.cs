using System.Runtime.InteropServices;

using Microsoft.Win32;

namespace SolventiusHarness.Core;

public sealed class UserPath
{
    public bool IsWindows { get; set; } = OperatingSystem.IsWindows();
    public bool IsMac { get; set; } = OperatingSystem.IsMacOS();
    public string ProcessPath { get; set; } = Environment.GetEnvironmentVariable("PATH") ?? "";
    public string? Shell { get; set; } = Environment.GetEnvironmentVariable("SHELL");
    public string Home { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public Func<string?> ReadWindowsUserPath { get; set; } = ReadRegistryPath;
    public Func<string?> ReadWindowsMachinePath { get; set; } = () => Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine);
    public Action<string> WriteWindowsUserPath { get; set; } = WriteRegistryPath;

    public string? EnsureOnPath(string folder)
    {
        try
        {
            return IsWindows ? EnsureOnWindowsPath(folder) : EnsureOnUnixPath(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return $"Could not add {folder} to your PATH ({e.Message}). Add it yourself to run solv from any folder.";
        }
    }

    private string? EnsureOnWindowsPath(string folder)
    {
        string? userPath = ReadWindowsUserPath();
        if (Contains(userPath ?? "", folder, true) || Contains(ReadWindowsMachinePath() ?? "", folder, true))
        {
            return null;
        }
        WriteWindowsUserPath(string.IsNullOrEmpty(userPath) ? folder : userPath.TrimEnd(';') + ";" + folder);
        return $"Added {folder} to your PATH. Open a new terminal to use it.";
    }

    private string? EnsureOnUnixPath(string folder)
    {
        if (Contains(ProcessPath, folder, false))
        {
            return null;
        }
        if (string.IsNullOrEmpty(Home))
        {
            return $"Could not add {folder} to your PATH (no home folder found). Add it yourself to run solv from any folder.";
        }
        string rc = Path.Combine(Home, RcFile(Shell, IsMac));
        string line = $"export PATH='{folder.Replace("'", @"'\''")}':\"$PATH\"";
        if (File.Exists(rc) && File.ReadAllLines(rc).Contains(line))
        {
            return null;
        }
        File.AppendAllText(rc, $"\n{line}\n");
        return $"Added {folder} to PATH in {rc}. Open a new terminal to use it.";
    }

    public static string RcFile(string? shell, bool isMac)
    {
        return Path.GetFileName(shell ?? "") switch
        {
            "zsh" => ".zshrc",
            "bash" => isMac ? ".bash_profile" : ".bashrc",
            _ => ".profile"
        };
    }

    public static bool Contains(string pathValue, string folder, bool windows)
    {
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string wanted = Normalize(folder, windows);
        return pathValue.Split(windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(entry => string.Equals(Normalize(windows ? Environment.ExpandEnvironmentVariables(entry.Trim('"')) : entry, windows), wanted, comparison));
    }

    private static string Normalize(string folder, bool windows)
    {
        string trimmed = windows ? folder.Replace('/', '\\').TrimEnd('\\') : folder.TrimEnd('/');
        return trimmed.Length == 0 ? folder : trimmed;
    }

    private static string? ReadRegistryPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        using var key = Registry.CurrentUser.OpenSubKey("Environment");
        return key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    private static void WriteRegistryPath(string value)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey("Environment", true);
        var kind = key.GetValueNames().Contains("Path", StringComparer.OrdinalIgnoreCase) ? key.GetValueKind("Path") : RegistryValueKind.ExpandString;
        key.SetValue("Path", value, kind == RegistryValueKind.String ? RegistryValueKind.String : RegistryValueKind.ExpandString);
        SendMessageTimeout(new IntPtr(0xffff), 0x001A, IntPtr.Zero, "Environment", 0x0002, 5000, out _);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
