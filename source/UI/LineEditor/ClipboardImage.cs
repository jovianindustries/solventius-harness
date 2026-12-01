using System.Diagnostics;

using SolventiusHarness.Core;

namespace SolventiusHarness.UI.LineEditor;

public static class ClipboardImage
{
    private const int TimeoutMs = 15000;
    private const UnixFileMode FolderMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47];

    public static string Folder => Path.Combine(Path.GetTempPath(), "solventius-harness");

    public static (string? Path, string? Error) TryPaste()
    {
        try
        {
            CreateFolder();
            DeleteOld();
            var target = Path.Combine(Folder, $"clipboard-{DateTime.Now:yyyyMMdd-HHmmss-fff}.png");
            if (OperatingSystem.IsMacOS())
            {
                return FromMac(target);
            }
            if (OperatingSystem.IsWindows())
            {
                return FromWindows(target);
            }
            return FromLinux(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (null, $"could not read the clipboard: {e.Message}");
        }
    }

    public static bool IsImagePath(string path)
    {
        return ImageAttachment.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());
    }

    public static (string? Path, string? Error) SaveUpload(byte[] bytes, string extension)
    {
        try
        {
            CreateFolder();
            DeleteOld();
            var target = Path.Combine(Folder, $"clipboard-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}"[..40] + extension);
            File.WriteAllBytes(target, bytes);
            return (target, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"could not save the image: {e.Message}");
        }
    }

    public static string ForInput(string path)
    {
        return path.Contains(' ') ? $"\"{path}\" " : path + " ";
    }

    private static (string?, string?) FromMac(string target)
    {
        var (code, output) = Run("osascript", ["-e", "POSIX path of (the clipboard as «class furl»)"]);
        var copied = System.Text.Encoding.UTF8.GetString(output).Trim();
        if (code == 0 && copied.Length > 0 && File.Exists(copied))
        {
            return IsImagePath(copied) ? (copied, null) : (null, $"the copied file is not an image: {Path.GetFileName(copied)}");
        }

        var escaped = target.Replace("\\", "\\\\").Replace("\"", "\\\"");
        (code, _) = Run("osascript",
        [
            "-e", "set png to (the clipboard as «class PNGf»)",
            "-e", $"set fh to open for access (POSIX file \"{escaped}\") with write permission",
            "-e", "write png to fh",
            "-e", "close access fh"
        ]);
        return Saved(target, code);
    }

    private static (string?, string?) FromWindows(string target)
    {
        var escaped = target.Replace("'", "''");
        var script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; Add-Type -AssemblyName System.Windows.Forms; Add-Type -AssemblyName System.Drawing; "
                     + "$files = [Windows.Forms.Clipboard]::GetFileDropList(); if ($files.Count -gt 0) { Write-Output $files[0]; exit 0 }; "
                     + "$image = [Windows.Forms.Clipboard]::GetImage(); if ($image) { $image.Save('" + escaped + "', [Drawing.Imaging.ImageFormat]::Png); exit 0 }; exit 1";
        var (code, output) = Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-STA", "-Command", script]);
        var copied = System.Text.Encoding.UTF8.GetString(output).Trim();
        if (code == 0 && copied.Length > 0 && File.Exists(copied))
        {
            return IsImagePath(copied) ? (copied, null) : (null, $"the copied file is not an image: {Path.GetFileName(copied)}");
        }
        return Saved(target, code);
    }

    private static (string?, string?) FromLinux(string target)
    {
        var wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var (tool, args) = wayland
            ? ("wl-paste", new[] { "--type", "image/png" })
            : ("xclip", new[] { "-selection", "clipboard", "-t", "image/png", "-o" });
        int code;
        byte[] output;
        try
        {
            (code, output) = Run(tool, args);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (null, $"pasting images needs {tool} (install it with your package manager)");
        }

        if (code == 0 && output.AsSpan().StartsWith(PngMagic))
        {
            File.WriteAllBytes(target, output);
        }
        return Saved(target, code);
    }

    private static void CreateFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Folder);
            return;
        }
        Directory.CreateDirectory(Folder, FolderMode);
        File.SetUnixFileMode(Folder, FolderMode);
    }

    private static void DeleteOld()
    {
        foreach (var file in Directory.EnumerateFiles(Folder, "clipboard-*").Where(IsImagePath))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > KeepFor)
                {
                    File.Delete(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static (string?, string?) Saved(string target, int code)
    {
        if (code == 0 && File.Exists(target) && new FileInfo(target).Length > 0)
        {
            return (target, null);
        }
        if (File.Exists(target))
        {
            File.Delete(target);
        }
        return (null, "no image in the clipboard");
    }

    private static (int Code, byte[] Output) Run(string file, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"{file} did not start");
        process.StandardInput.Close();
        using var output = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        _ = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeoutMs))
        {
            process.Kill(true);
            return (-1, []);
        }
        copy.Wait(1000);
        return (process.ExitCode, output.ToArray());
    }
}
