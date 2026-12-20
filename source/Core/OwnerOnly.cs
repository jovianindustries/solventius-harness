namespace SolventiusHarness.Core;

public static class OwnerOnly
{
    public const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static FileStream Create(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.Read };
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, options);
        }
        options.UnixCreateMode = Mode;
        var stream = new FileStream(path, options);
        try
        {
            File.SetUnixFileMode(path, Mode);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
        return stream;
    }

    public const UnixFileMode FolderMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static string? RestrictFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            if (OperatingSystem.IsWindows())
            {
                RestrictWindowsFolder(folder);
            }
            else
            {
                File.SetUnixFileMode(folder, FolderMode);
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException or System.Security.SecurityException)
        {
            return $"Could not limit {folder} to your user: {e.Message}";
        }
    }

    public static bool IsOwnerOnlyFolder(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (File.GetUnixFileMode(folder) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) == 0;
        }
        return IsOwnerOnlyWindowsFolder(folder);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsOwnerOnlyWindowsFolder(string folder)
    {
        var security = new DirectoryInfo(folder).GetAccessControl();
        var allowed = AllowedSids();
        return security.AreAccessRulesProtected
            && security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                .Cast<System.Security.AccessControl.FileSystemAccessRule>()
                .All(r => allowed.Contains((System.Security.Principal.SecurityIdentifier)r.IdentityReference));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static System.Security.Principal.SecurityIdentifier[] AllowedSids()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return [identity.User!, new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null)];
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RestrictWindowsFolder(string folder)
    {
        if (IsOwnerOnlyWindowsFolder(folder))
        {
            return;
        }
        var security = new System.Security.AccessControl.DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in AllowedSids())
        {
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        }
        new DirectoryInfo(folder).SetAccessControl(security);
    }

    public static bool IsOwnerOnlyFile(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (File.GetUnixFileMode(path) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) == 0;
        }
        return IsOwnerOnlyWindowsFile(path);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsOwnerOnlyWindowsFile(string path)
    {
        var security = new FileInfo(path).GetAccessControl();
        var allowed = AllowedSids();
        return security.AreAccessRulesProtected
            && security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                .Cast<System.Security.AccessControl.FileSystemAccessRule>()
                .All(r => allowed.Contains((System.Security.Principal.SecurityIdentifier)r.IdentityReference));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RestrictWindowsFile(string path)
    {
        if (IsOwnerOnlyWindowsFile(path))
        {
            return;
        }
        var security = new System.Security.AccessControl.FileSecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in AllowedSids())
        {
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));
        }
        new FileInfo(path).SetAccessControl(security);
    }

    public static void Restrict(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                RestrictWindowsFile(path);
            }
            else
            {
                File.SetUnixFileMode(path, Mode);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException or System.Security.SecurityException)
        {
        }
    }
}
