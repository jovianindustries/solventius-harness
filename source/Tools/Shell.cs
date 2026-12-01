using System.Diagnostics;
using System.Text;

namespace SolventiusHarness.Tools;

public static class Shell
{
    public static string Name => OperatingSystem.IsWindows()
        ? "Windows PowerShell 5.1 (separate commands with ; because && and || do not exist; use PowerShell cmdlets, not cmd or bash syntax)"
        : "/bin/sh (POSIX shell)";

    public static string OperatingSystemName => OperatingSystem.IsWindows() ? "Windows"
        : OperatingSystem.IsMacOS() ? "macOS"
        : OperatingSystem.IsLinux() ? "Linux"
        : "unknown";

    public static ProcessStartInfo Start(string command, string workingDirectory, IEnumerable<string>? hiddenVariables = null)
    {
        var psi = new ProcessStartInfo()
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "never";
        if (!psi.Environment.ContainsKey("GIT_SSH_COMMAND"))
        {
            psi.Environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";
        }
        psi.Environment.Remove("SOLV_DETACHED");
        foreach (string name in hiddenVariables ?? [])
        {
            psi.Environment.Remove(name);
        }

        if (OperatingSystem.IsWindows())
        {
            psi.FileName = "powershell.exe";
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-EncodedCommand");
            // 5.1 quirks: OEM code page on stdout; with stderr redirected, progress + errors arrive as CLIXML on stderr;
            // -Command returns 0/1, not the native exit code. So: UTF-8, no progress, errors folded into stdout as text,
            // exit = native code if any, else 1 if a PowerShell error occurred, else 0.
            var encodedCommand = Convert.ToBase64String(Encoding.UTF8.GetBytes(command));
            var script = "$ProgressPreference = 'SilentlyContinue'; [Console]::OutputEncoding = [Text.Encoding]::UTF8; "
                       + "try { $harnessCommand = [ScriptBlock]::Create([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + encodedCommand + "'))) } "
                       + "catch { $e = $_.Exception; if ($e.InnerException) { $e = $e.InnerException }; Write-Output ('syntax error: ' + $e.Message); exit 1 }; "
                       + "& $harnessCommand 2>&1 | Out-String -Stream; "
                       + "if ($LASTEXITCODE) { exit $LASTEXITCODE }; if ($Error.Count) { exit 1 }; exit 0";
            psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        }
        else
        {
            psi.FileName = "/bin/sh";
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
        }

        return psi;
    }
}