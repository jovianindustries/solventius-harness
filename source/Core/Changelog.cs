using System.Reflection;

namespace SolventiusHarness.Core;

public static class Changelog
{
    public const string ResourceName = "SolventiusHarness.CHANGELOG.md";
    public const string LastVersionFile = "last-version";
    private const string Unreleased = "Unreleased";

    public static string DefaultLastVersionPath => Path.Combine(AppFolder.Current, AppFolder.ConfigFolder, LastVersionFile);

    public static string CurrentVersion
    {
        get
        {
            string version = typeof(Changelog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
            int plus = version.IndexOf('+');
            return plus < 0 ? version : version[..plus];
        }
    }

    public static string? ReadEmbedded()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream == null)
        {
            return null;
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static bool RecordRun(string file, string current, bool existingInstall, out string? previous)
    {
        previous = null;
        try
        {
            if (File.Exists(file))
            {
                previous = File.ReadAllText(file).Trim();
            }
            if (previous == current)
            {
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, current);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (Updater.ParseVersion(current) is not { Pre: null })
        {
            return false;
        }
        if (previous == null)
        {
            return existingInstall;
        }
        if (Updater.ParseVersion(previous) is null || Updater.CompareVersions(current, previous) <= 0)
        {
            previous = null;
            return false;
        }
        return true;
    }

    public static string WhatsNew(string? text, string current, string? previous)
    {
        if (text == null)
        {
            return "The changelog is not part of this build.";
        }
        if (Updater.ParseVersion(current) is not { } parsed)
        {
            return $"Unknown version '{current}'; the changelog cannot be matched to it.";
        }
        var sections = Parse(text);
        bool stamped = sections.Any(s => s.Version == current);
        var matching = new List<(string Heading, string Body)>();
        foreach (var section in sections)
        {
            if (section.Body.Length == 0)
            {
                continue;
            }
            string heading = section.Heading;
            string? version = section.Version;
            if (version == Unreleased)
            {
                if (parsed.Pre == null && stamped)
                {
                    continue;
                }
                version = current;
                if (parsed.Pre == null)
                {
                    heading = $"## [{current}]";
                }
            }
            else if (version == null || Updater.ParseVersion(version) is null || Updater.CompareVersions(version, current) > 0)
            {
                continue;
            }
            if (previous != null && Updater.ParseVersion(previous) is not null && Updater.CompareVersions(version, previous) <= 0)
            {
                continue;
            }
            matching.Add((heading, section.Body));
            if (previous == null)
            {
                break;
            }
        }
        if (matching.Count == 0)
        {
            return $"The changelog lists no changes for {current}.";
        }
        return string.Join("\n\n", matching.Select(m => $"{m.Heading}\n{m.Body}"));
    }

    private static List<(string Heading, string? Version, string Body)> Parse(string text)
    {
        var sections = new List<(string Heading, string? Version, string Body)>();
        string? heading = null;
        var body = new List<string>();
        foreach (string line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith("## [", StringComparison.Ordinal))
            {
                Add();
                heading = line.TrimEnd();
                body.Clear();
            }
            else if (heading != null)
            {
                body.Add(line);
            }
        }
        Add();
        return sections;

        void Add()
        {
            if (heading == null)
            {
                return;
            }
            int end = heading.IndexOf(']');
            string? version = end > 4 ? heading[4..end] : null;
            sections.Add((heading, version, string.Join("\n", body).Trim()));
        }
    }
}
