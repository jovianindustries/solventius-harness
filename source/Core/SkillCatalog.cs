using System.Reflection;

using SolventiusHarness.Tools;

namespace SolventiusHarness.Core;

public record Skill(string Name, string Description, string Folder, string Root, string? BuiltInText = null, bool DescriptionCut = false)
{
    public bool IsBuiltIn => BuiltInText != null;
}

public class SkillCatalog
{
    public const string FileName = "SKILL.md";
    public const int MaxDescriptionChars = 1024;
    public const int MaxBodyChars = 6000;
    public const int MaxLineChars = 4000;
    public const int MaxListedSkills = 50;
    public const int ListBudgetPercent = 5;
    public const int CharsPerToken = 4;
    public const int MaxFileBytes = 1_000_000;
    private const string ArgumentsPlaceholder = "$ARGUMENTS";
    private const string GlobalSkillsPlaceholder = "$GLOBAL_SKILLS_FOLDER";
    private const string BuiltInPrefix = "SolventiusHarness.Skills.";
    private static readonly Lazy<List<Skill>> BuiltInSkills = new(LoadBuiltIns);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Skill> _skills = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _arguments = new(StringComparer.OrdinalIgnoreCase);
    private string? _pendingLoad;
    private string _globalRoot = "";
    private string _userRoot = "";

    public static IReadOnlyList<Skill> BuiltIns => BuiltInSkills.Value;

    public IReadOnlyList<string> ShortenedInPrompt { get; private set; } = [];
    public IReadOnlyList<string> DroppedFromPrompt { get; private set; } = [];

    public IReadOnlyList<Skill> All
    {
        get
        {
            lock (_lock)
            {
                return _skills.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    public Skill? Find(string name)
    {
        lock (_lock)
        {
            return _skills.GetValueOrDefault(name);
        }
    }

    public bool IsLoaded(Skill skill)
    {
        lock (_lock)
        {
            return _loaded.Contains(skill.Name);
        }
    }

    public void ClearLoaded()
    {
        lock (_lock)
        {
            _loaded.Clear();
            _pendingLoad = null;
        }
    }

    public IReadOnlyList<string> LoadedNames()
    {
        lock (_lock)
        {
            return [.. _loaded];
        }
    }

    public void RestoreLoaded(IReadOnlyList<string> names)
    {
        lock (_lock)
        {
            _loaded.Clear();
            _loaded.UnionWith(names.Where(_skills.ContainsKey));
            _pendingLoad = null;
        }
    }

    public void CommitLoad()
    {
        lock (_lock)
        {
            if (_pendingLoad != null)
            {
                _loaded.Add(_pendingLoad);
                _pendingLoad = null;
            }
        }
    }

    public void DropLoad()
    {
        lock (_lock)
        {
            _pendingLoad = null;
        }
    }

    public void RememberArguments(Skill skill, string arguments)
    {
        lock (_lock)
        {
            if (arguments.Length > 0)
            {
                _arguments[skill.Name] = arguments;
            }
        }
    }

    public List<string> Reload(SessionData session)
    {
        lock (_lock)
        {
            _arguments.Clear();
            ClearLoaded();
            return ScanAll(session);
        }
    }

    public string? Rescan(SessionData session, string changedPath)
    {
        lock (_lock)
        {
            if (SkillFolderOf(session, changedPath) is not { } folder)
            {
                return null;
            }

            var before = new Dictionary<string, Skill>(_skills, StringComparer.OrdinalIgnoreCase);
            var warnings = ScanAll(session);
            var notes = new List<string>();
            foreach (var skill in All.Where(s => !before.TryGetValue(s.Name, out var old) || old != s))
            {
                notes.Add($"skill {skill.Name} is ready: call use_skill with name {skill.Name}. The Skills list in the system prompt shows it after /reset.");
            }
            foreach (var name in before.Keys.Where(n => !_skills.ContainsKey(n)))
            {
                _loaded.Remove(name);
                _arguments.Remove(name);
                notes.Add($"skill {name} is no longer available.");
            }
            foreach (var skill in All.Where(s => !s.IsBuiltIn && Path.GetFullPath(s.Folder).Equals(folder, ToolContext.PathComparison)))
            {
                _loaded.Remove(skill.Name);
            }
            notes.AddRange(warnings.Where(w => w.Contains(folder, ToolContext.PathComparison)).Select(w => $"warning: {w} Fix the file."));
            return notes.Count == 0 ? null : string.Join("\n", notes);
        }
    }

    private static string? SkillFolderOf(SessionData session, string changedPath)
    {
        var roots = new List<string> { session.GlobalSkillsFolder, session.UserSkillsFolder };
        if (session.WorkspaceRoot is { } workspace)
        {
            roots.Add(Path.Combine(workspace, ".agents", "skills"));
        }

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(changedPath));
        foreach (string root in roots.Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))))
        {
            string boundary = root + Path.DirectorySeparatorChar;
            if (full.Equals(root, ToolContext.PathComparison))
            {
                return root;
            }
            if (full.StartsWith(boundary, ToolContext.PathComparison))
            {
                string first = full[boundary.Length..].Split(Path.DirectorySeparatorChar)[0];
                return Path.Combine(root, first);
            }
        }
        return null;
    }

    private List<string> ScanAll(SessionData session)
    {
        _skills.Clear();
        _globalRoot = session.GlobalSkillsFolder;
        _userRoot = session.UserSkillsFolder;
        var warnings = new List<string>();
        foreach (var skill in BuiltIns)
        {
            _skills[skill.Name] = skill;
        }
        string? workspaceSkills = session.WorkspaceRoot is { } root ? Path.Combine(root, ".agents", "skills") : null;
        if (workspaceSkills == null || !SamePath(workspaceSkills, _userRoot))
        {
            Scan(_userRoot, _userRoot, warnings);
        }
        Scan(_globalRoot, _globalRoot, warnings);
        if (session.WorkspaceRoot is { } workspace)
        {
            string agents = Path.Combine(workspace, ".agents");
            string skills = Path.Combine(agents, "skills");
            if (ToolContext.IsLink(agents) || ToolContext.IsLink(skills))
            {
                warnings.Add($"Skills skipped: {skills} is a link.");
            }
            else
            {
                Scan(skills, workspace, warnings);
            }
        }
        if (_skills.Count > MaxListedSkills)
        {
            warnings.Add($"Only the first {MaxListedSkills} of {_skills.Count} skills go in the prompt. Type /<skill-name> to reach the rest.");
        }
        return warnings;
    }

    private static bool SamePath(string a, string b)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), ToolContext.PathComparison);
    }

    private void Scan(string root, string trustedRoot, List<string> warnings)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        string[] folders;
        try
        {
            folders = Directory.GetDirectories(root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Skills skipped: cannot read {root}: {e.Message}");
            return;
        }

        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders.Order(StringComparer.Ordinal))
        {
            string file = Path.Combine(folder, FileName);
            if (ToolContext.IsLink(folder) || ToolContext.IsLink(file))
            {
                warnings.Add($"Skill skipped: {folder} is a link.");
                continue;
            }
            if (!File.Exists(file))
            {
                continue;
            }
            if (ReadSkill(folder, file, trustedRoot, warnings) is { } skill)
            {
                if (seen.TryGetValue(skill.Name, out string? first))
                {
                    warnings.Add($"Two skills in {root} have the name {skill.Name}: {first} and {folder}. solv uses the one in {folder}.");
                }
                else if (trustedRoot != _globalRoot && trustedRoot != _userRoot && _skills.TryGetValue(skill.Name, out var hidden))
                {
                    warnings.Add($"The workspace skill {skill.Name} ({file}) replaces the {(hidden.IsBuiltIn ? "built-in" : hidden.Root == _globalRoot ? "global" : hidden.Root == _userRoot ? "user" : "workspace")} skill of the same name.");
                }
                seen[skill.Name] = folder;
                _skills[skill.Name] = skill;
            }
        }
    }

    private static Skill? ReadSkill(string folder, string file, string trustedRoot, List<string> warnings)
    {
        string text;
        try
        {
            if (new FileInfo(file).Length > MaxFileBytes)
            {
                warnings.Add($"Skill skipped: {file} is larger than {MaxFileBytes} bytes.");
                return null;
            }
            text = File.ReadAllText(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Skill skipped: cannot read {file}: {e.Message}");
            return null;
        }

        if (!TryParse(text, out var fields, out _))
        {
            warnings.Add($"Skill skipped: {file} has no front matter between two --- lines.");
            return null;
        }

        string name = fields.GetValueOrDefault("name", "");
        string description = fields.GetValueOrDefault("description", "");
        if (name.Length == 0 || description.Length == 0)
        {
            warnings.Add($"Skill skipped: {file} needs a name and a description.");
            return null;
        }
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            warnings.Add($"Skill skipped: {file}: a name can use only letters, digits, - and _.");
            return null;
        }
        bool cut = description.Length > MaxDescriptionChars;
        if (cut)
        {
            description = description[..MaxDescriptionChars] + "…";
        }
        return new Skill(name, description, folder, trustedRoot, DescriptionCut: cut);
    }

    private static List<Skill> LoadBuiltIns()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var skills = new List<Skill>();
        foreach (string resource in assembly.GetManifestResourceNames().Where(r => r.StartsWith(BuiltInPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream == null)
            {
                continue;
            }
            using var reader = new StreamReader(stream);
            if (TryParse(reader.ReadToEnd(), out var fields, out string body)
                && fields.GetValueOrDefault("name", "") is { Length: > 0 } name
                && fields.GetValueOrDefault("description", "") is { Length: > 0 } description)
            {
                skills.Add(new Skill(name, description, "", "", body));
            }
        }
        return skills;
    }

    public static bool TryParse(string text, out Dictionary<string, string> fields, out string body)
    {
        fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        body = "";
        var lines = ToolContext.GetLines(text);
        if (lines.Count == 0 || lines[0].TrimEnd() != "---")
        {
            return false;
        }

        int end = lines.FindIndex(1, l => l.TrimEnd() == "---");
        if (end < 0)
        {
            return false;
        }

        string? key = null;
        for (int i = 1; i < end; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }
            if (char.IsWhiteSpace(line[0]))
            {
                if (key != null)
                {
                    fields[key] = $"{fields[key]} {line.Trim()}".Trim();
                }
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                key = null;
                continue;
            }
            key = line[..colon].Trim();
            string value = line[(colon + 1)..].Trim();
            fields[key] = value is ">" or "|" or ">-" or "|-" ? "" : Unquote(value);
        }

        body = string.Join("\n", lines.Skip(end + 1)).Trim();
        return true;
    }

    private static string Unquote(string value)
    {
        return value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\'' ? value[1..^1] : value;
    }

    public static int ListBudgetChars(int contextSize) => (int)((long)contextSize * CharsPerToken * ListBudgetPercent / 100);

    public string PromptList(int? contextSize = null)
    {
        lock (_lock)
        {
            ShortenedInPrompt = [];
            DroppedFromPrompt = [];
            if (_skills.Count == 0)
            {
                return "";
            }
            var listed = All.Take(MaxListedSkills).ToList();
            var descriptions = listed.ToDictionary(s => s.Name, s => s.Description);
            if (contextSize is { } size)
            {
                var dropped = new List<string>();
                ShortenedInPrompt = FitToBudget(listed, descriptions, ListBudgetChars(size), dropped);
                DroppedFromPrompt = dropped.Order(StringComparer.OrdinalIgnoreCase).ToList();
            }
            if (listed.Count == 0)
            {
                return "";
            }
            var lines = listed.Select(s => $"- {s.Name}: {descriptions[s.Name]}");
            return "\n\nSkills. Each line gives a name and when to use the skill. When a request matches a line, call use_skill with that name before you start, then follow the text it returns:\n"
                + string.Join("\n", lines);
        }
    }

    private static List<string> FitToBudget(List<Skill> listed, Dictionary<string, string> descriptions, int budget, List<string> dropped)
    {
        var shortened = new List<string>();
        int total = listed.Sum(s => LineLength(s.Name, descriptions[s.Name]));
        foreach (var skill in listed.OrderByDescending(s => s.Description.Length).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (total <= budget)
            {
                return shortened;
            }
            string shorter = ShortenDescription(skill.Description);
            if (shorter.Length >= skill.Description.Length)
            {
                continue;
            }
            total -= skill.Description.Length - shorter.Length;
            descriptions[skill.Name] = shorter;
            shortened.Add(skill.Name);
        }
        foreach (var skill in listed.OrderByDescending(s => LineLength(s.Name, descriptions[s.Name])).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (total <= budget)
            {
                break;
            }
            total -= LineLength(skill.Name, descriptions[skill.Name]);
            listed.Remove(skill);
            shortened.Remove(skill.Name);
            dropped.Add(skill.Name);
        }
        return shortened;
    }

    private static int LineLength(string name, string description) => name.Length + description.Length + 5;

    public static string ShortenDescription(string description)
    {
        var sentences = SplitSentences(description);
        if (sentences.Count <= 1)
        {
            return description;
        }
        string? trigger = sentences.Skip(1).FirstOrDefault(IsTrigger);
        if (IsTrigger(sentences[0]) || trigger == null)
        {
            return sentences[0];
        }
        return sentences[0] + " " + trigger;
    }

    private static bool IsTrigger(string sentence)
    {
        return sentence.StartsWith("Use ", StringComparison.OrdinalIgnoreCase) || sentence.Contains(" use when", StringComparison.OrdinalIgnoreCase)
            || sentence.StartsWith("Trigger", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> SplitSentences(string text)
    {
        var sentences = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length - 1; i++)
        {
            if (text[i] is '.' or '!' or '?' && char.IsWhiteSpace(text[i + 1]) && StartsSentence(text, i + 1) && !EndsWithAbbreviation(text[start..(i + 1)]))
            {
                AddSentence(sentences, text[start..(i + 1)]);
                start = i + 1;
            }
        }
        AddSentence(sentences, text[start..]);
        return sentences;
    }

    private static readonly string[] Abbreviations = ["e.g.", "i.e.", "etc.", "vs."];

    private static bool StartsSentence(string text, int from)
    {
        int next = from;
        while (next < text.Length && char.IsWhiteSpace(text[next]))
        {
            next++;
        }
        return next < text.Length && !char.IsLower(text[next]);
    }

    private static bool EndsWithAbbreviation(string sentence)
    {
        return Abbreviations.Any(a => sentence.EndsWith(" " + a, StringComparison.OrdinalIgnoreCase) || sentence.Equals(a, StringComparison.OrdinalIgnoreCase));
    }

    private static void AddSentence(List<string> sentences, string sentence)
    {
        sentence = sentence.Trim();
        if (sentence.Length > 0)
        {
            sentences.Add(sentence);
        }
    }

    public bool TryLoad(Skill skill, string arguments, int maxChars, out string text, ToolContext? context = null)
    {
        lock (_lock)
        {
            if (!skill.IsBuiltIn && context != null && ResolveFile(skill, FileName) is { } full && context.IsBlockedPath(full))
            {
                context.PathRefused = true;
                text = ToolContext.BlockedError;
                return false;
            }
            if (ReadText(skill, FileName, out string? error) is not { } body)
            {
                text = error!;
                return false;
            }

            _arguments[skill.Name] = arguments;
            string page = Page(skill, FileName, body, 1, Math.Min(MaxBodyChars, maxChars));
            bool hasPlaceholder = page.Contains(ArgumentsPlaceholder, StringComparison.Ordinal);
            text = page.Replace(ArgumentsPlaceholder, arguments) + (skill.IsBuiltIn ? "" : "\n\n[read extra files of this skill with use_skill and file]");
            if (!hasPlaceholder && arguments.Length > 0)
            {
                text += $"\n\nARGUMENTS: {arguments}";
            }
            _pendingLoad = skill.Name;
            return true;
        }
    }

    public string ReadPart(Skill skill, string relPath, int startLine, string arguments, int maxChars, ToolContext context)
    {
        lock (_lock)
        {
            if (skill.IsBuiltIn)
            {
                if (ReadText(skill, relPath, out string? builtInError) is not { } body)
                {
                    return builtInError!;
                }
                return Page(skill, FileName, body, startLine, maxChars).Replace(ArgumentsPlaceholder, arguments.Length > 0 ? arguments : _arguments.GetValueOrDefault(skill.Name, ""));
            }
            if (ResolveFile(skill, relPath) is not { } full)
            {
                context.PathRefused = true;
                return "error: file must be inside the skill folder and must not be a link. Do not use run_shell or another tool to reach it. Tell the user and ask how to continue.";
            }
            if (context.IsBlockedPath(full))
            {
                context.PathRefused = true;
                return ToolContext.BlockedError;
            }
            if (ReadText(skill, relPath, out string? error) is not { } text)
            {
                return error!;
            }

            string page = Page(skill, relPath, text, startLine, maxChars);
            if (!IsSkillFile(skill, relPath))
            {
                return page;
            }
            return page.Replace(ArgumentsPlaceholder, arguments.Length > 0 ? arguments : _arguments.GetValueOrDefault(skill.Name, ""));
        }
    }

    public static string? ResolveFile(Skill skill, string relPath)
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(skill.Folder));
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(folder, relPath));
        }
        catch (Exception e) when (e is ArgumentException or PathTooLongException)
        {
            return null;
        }

        if (!full.StartsWith(folder + Path.DirectorySeparatorChar, ToolContext.PathComparison))
        {
            return null;
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(skill.Root));
        string boundary = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(boundary, ToolContext.PathComparison))
        {
            return null;
        }

        string current = root;
        foreach (string part in full[boundary.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (ToolContext.IsLink(current))
            {
                return null;
            }
        }
        return full;
    }

    private static bool IsSkillFile(Skill skill, string relPath)
    {
        return ResolveFile(skill, relPath) is { } path
            && path.Equals(Path.GetFullPath(Path.Combine(skill.Folder, FileName)), ToolContext.PathComparison);
    }

    private string? ReadText(Skill skill, string relPath, out string? error)
    {
        error = null;
        if (skill.BuiltInText is { } builtIn)
        {
            if (!relPath.Equals(FileName, StringComparison.OrdinalIgnoreCase))
            {
                error = $"error: built-in skill {skill.Name} has no extra files; it has only {FileName}";
                return null;
            }
            return builtIn.Replace(GlobalSkillsPlaceholder, _globalRoot);
        }
        if (ResolveFile(skill, relPath) is not { } path)
        {
            error = $"error: cannot read {relPath} of skill {skill.Name}: it is outside the skill folder or behind a link";
            return null;
        }
        if (!File.Exists(path))
        {
            error = $"error: file is missing in skill {skill.Name}: {relPath}";
            return null;
        }

        try
        {
            if (new FileInfo(path).Length > MaxFileBytes)
            {
                error = $"error: {relPath} of skill {skill.Name} is larger than {MaxFileBytes} bytes";
                return null;
            }
            string text = File.ReadAllText(path);
            return IsSkillFile(skill, relPath) && TryParse(text, out _, out string body) ? body : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"error: cannot read {relPath} of skill {skill.Name}: {e.Message}";
            return null;
        }
    }

    private static IEnumerable<string> SplitLongLine(string line)
    {
        if (line.Length <= MaxLineChars)
        {
            yield return line;
            yield break;
        }
        int start = 0;
        while (start < line.Length)
        {
            int size = ChunkSize(line, start);
            yield return line.Substring(start, size);
            start += size;
        }
    }

    private static int ChunkSize(string line, int start)
    {
        if (line.Length - start <= MaxLineChars)
        {
            return line.Length - start;
        }

        int size = MaxLineChars;
        if (char.IsHighSurrogate(line[start + size - 1]))
        {
            size--;
        }
        int from = start + size - ArgumentsPlaceholder.Length + 1;
        int placeholder = line.IndexOf(ArgumentsPlaceholder, from, Math.Min(2 * ArgumentsPlaceholder.Length, line.Length - from), StringComparison.Ordinal);
        return placeholder >= 0 && placeholder < start + size ? placeholder - start : size;
    }

    private static string Page(Skill skill, string relPath, string text, int startLine, int maxChars)
    {
        var lines = ToolContext.GetLines(text).SelectMany(SplitLongLine).ToList();
        if (lines.Count == 0)
        {
            return $"ok: {relPath} is empty";
        }
        if (startLine > lines.Count)
        {
            return $"ok: {relPath} has {lines.Count} lines; nothing at start_line {startLine}";
        }

        var shown = new List<string>();
        int chars = 0;
        for (int i = startLine - 1; i < lines.Count; i++)
        {
            if (shown.Count > 0 && chars + lines[i].Length + 1 > maxChars)
            {
                int last = startLine + shown.Count - 1;
                return string.Join("\n", shown) + $"\n[{relPath} has {lines.Count} lines; showing {startLine}-{last}. Read on with use_skill, name {skill.Name}, file {relPath}, start_line {last + 1}]";
            }
            shown.Add(lines[i]);
            chars += lines[i].Length + 1;
        }
        return string.Join("\n", shown);
    }
}
