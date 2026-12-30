using System.ComponentModel;
using System.Diagnostics;

namespace SolventiusHarness.Core;

public static class Browser
{
    public static bool TryOpen(string url)
    {
        if (!IsWebUrl(url))
        {
            return false;
        }
        try
        {
            using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    public static bool IsWebUrl(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
    }
}
