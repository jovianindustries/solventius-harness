using System.Reflection;

namespace SolventiusHarness.UI;

public static class AppVersion
{
    public static bool IsDev => IsDevVersion(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "");

    public static bool IsDevVersion(string version)
    {
        var plus = version.IndexOf('+');
        return (plus < 0 ? version : version[..plus]).Contains('-');
    }

    public static string Text
    {
        get
        {
            var version = typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
            var plus = version.IndexOf('+');
            if (plus < 0)
            {
                return version;
            }

            var commit = version[(plus + 1)..];
            return $"{version[..plus]} ({commit[..Math.Min(7, commit.Length)]})";
        }
    }
}
