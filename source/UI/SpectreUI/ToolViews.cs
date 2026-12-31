using System.Text.Json;

using Spectre.Console;
using Spectre.Console.Rendering;

namespace SolventiusHarness.UI
{
    public static class ToolViews
    {
        public enum DiffOpKind
        {
            Context,
            Remove,
            Add,
            Gap,
        }

        private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
        {
            [".cs"] = "C#",
            [".csx"] = "C#",
            [".json"] = "JSON",
            [".md"] = "Markdown",
            [".xml"] = "XML",
            [".csproj"] = "XML",
            [".ps1"] = "PowerShell",
            [".sh"] = "Shell",
            [".bash"] = "Shell",
            [".py"] = "Python",
            [".js"] = "JavaScript",
            [".mjs"] = "JavaScript",
            [".ts"] = "TypeScript",
            [".yml"] = "YAML",
            [".yaml"] = "YAML",
        };

        public static IRenderable? TryBuild(string? toolName, string? arguments, string? workspaceRoot = null)
        {
            if (toolName is null || string.IsNullOrEmpty(arguments))
            {
                return null;
            }

            try
            {
                using var doc = JsonDocument.Parse(arguments);
                if (doc.RootElement.ValueKind is not JsonValueKind.Object
                    || doc.RootElement.TryGetProperty("path", out var pathEl) is not true
                    || pathEl.ValueKind is not JsonValueKind.String)
                {
                    return null;
                }

                var path = pathEl.GetString()!;
                return toolName switch
                {
                    "create_file" => GetString(doc.RootElement, "content") is { } content
                        ? CreatePanel(path, content)
                        : null,
                    "edit_file" => ParseEditArgs(doc.RootElement) is { Count: > 0 } edits
                        ? EditPanel(path, edits, workspaceRoot)
                        : null,
                    _ => null,
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static IReadOnlyList<(string OldText, string NewText)>? ParseEditArgs(JsonElement root)
        {
            if (root.TryGetProperty("edits", out var editsEl) && editsEl.ValueKind == JsonValueKind.Array)
            {
                var list = new List<(string, string)>();
                foreach (var item in editsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object || GetString(item, "old_string") is not { } oldText)
                    {
                        return null;
                    }
                    list.Add((oldText, GetString(item, "new_string") ?? ""));
                }
                return list.Count > 0 ? list : null;
            }

            if (GetString(root, "old_string") is { } singleOld)
            {
                return [(singleOld, GetString(root, "new_string") ?? "")];
            }
            return null;
        }

        public static string ToolLine(string toolName, string? arguments)
        {
            var title = $"[{UiTheme.ToolBullet}]●[/] [bold]{Markup.Escape(toolName)}[/]";
            if (string.IsNullOrWhiteSpace(arguments))
            {
                return title;
            }

            try
            {
                using var doc = JsonDocument.Parse(arguments);
                if (doc.RootElement.ValueKind is not JsonValueKind.Object)
                {
                    return $"{title} [{UiTheme.ToolArgs}]{Markup.Escape(OneLine(arguments))}[/]";
                }

                if (toolName == "run_shell" && GetString(doc.RootElement, "command") is { } command)
                {
                    var lines = SyntaxHighlighter.HighlightLines(Core.TerminalText.Visible(command.TrimEnd()), "sh");
                    return title + "\n" + string.Join("\n", lines.Select((l, i) => $"  [{UiTheme.ToolArgs}]{(i == 0 ? "$" : " ")}[/] {l}"));
                }

                var parts = new List<string>();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (toolName is "create_file" or "edit_file" && prop.Name is not "path")
                    {
                        continue;
                    }

                    var value = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() ?? "" : prop.Value.GetRawText();
                    value = OneLine(value);
                    parts.Add(prop.Name is "path" or "pattern" or "query" or "command"
                        ? $"[{UiTheme.ToolMainArg}]{Markup.Escape(value)}[/]"
                        : $"[{UiTheme.ToolArgs}]{Markup.Escape(prop.Name)}=[/]{Markup.Escape(value)}");
                }
                return parts.Count == 0 ? title : $"{title}  {string.Join("  ", parts)}";
            }
            catch (JsonException)
            {
                return $"{title} [{UiTheme.ToolArgs}]{Markup.Escape(OneLine(arguments))}[/]";
            }
        }

        private static string OneLine(string text)
        {
            text = Core.TerminalText.Visible(text.Replace("\r\n", "\n").Replace('\n', '⏎'));
            return Truncate(text, 100);
        }

        internal static string Truncate(string text, int maxChars)
        {
            if (text.Length <= maxChars)
            {
                return text;
            }
            int cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            {
                cut--;
            }
            return text[..cut] + "…";
        }

        public static (string Text, string Color) ResultSummary(string toolName, string result)
        {
            var normalized = result.Replace("\r\n", "\n");
            var lines = normalized.Trim('\n').Split('\n');
            var first = Core.TerminalText.Visible(lines[0].Trim());

            if (first.StartsWith("error:"))
            {
                return (Shorten(first), UiTheme.ToolFailed);
            }
            if (first.StartsWith("blocked:") || first.StartsWith("cancelled:"))
            {
                return (Shorten(first), UiTheme.ToolRefused);
            }
            if (first.StartsWith("ok: "))
            {
                return (Shorten(first[4..]), UiTheme.ToolOk);
            }

            var body = lines.Where(l => !l.StartsWith('…') && !l.StartsWith("(skipped")).ToArray();
            switch (toolName)
            {
                case "run_shell" when first.StartsWith("exit code: "):
                    var code = first["exit code: ".Length..];
                    var output = lines.Skip(1).Count(l => l.Length > 0);
                    return ($"exit {code} · {Count(output, "line")}", code == "0" ? UiTheme.ToolOk : UiTheme.ToolFailed);
                case "grep":
                    return (first.StartsWith("no matches") ? "no matches" : Count(body.Length, "match", "matches"), UiTheme.ToolOk);
                case "glob":
                    return (first == "no matches" ? "no matches" : Count(body.Length, "file"), UiTheme.ToolOk);
                case "list_dir":
                    return (first == "(empty directory)" ? "empty" : Count(body.Length, "entry", "entries"), UiTheme.ToolOk);
                case "web_search":
                    return (first == "no results" ? "no results" : Count(normalized.Split("\n\n").Length, "result"), UiTheme.ToolOk);
                default:
                    return (Count(result.Length == 0 ? 0 : lines.Length, "line"), UiTheme.ToolOk);
            }
        }

        private static readonly string[] MainArgs = ["pattern", "query", "command", "url", "path", "name"];

        public static string OneLineCall(string toolName, string? arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments))
            {
                return toolName;
            }
            try
            {
                using var doc = JsonDocument.Parse(arguments);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var name in MainArgs)
                    {
                        if (GetString(doc.RootElement, name) is { Length: > 0 } value)
                        {
                            return $"{toolName}  {OneLine(value)}";
                        }
                    }
                }
                return toolName;
            }
            catch (JsonException)
            {
                return toolName;
            }
        }

        private static (string Verb, string One, string Many) Group(string toolName)
        {
            return toolName switch
            {
                "read_file" => ("read", "file", "files"),
                "list_dir" => ("listed", "folder", "folders"),
                "grep" or "glob" => ("searched", "pattern", "patterns"),
                "run_shell" => ("ran", "command", "commands"),
                "web_search" => ("ran", "web search", "web searches"),
                "web_fetch" => ("fetched", "page", "pages"),
                "use_skill" => ("used", "skill", "skills"),
                _ => ("called", "tool", "tools")
            };
        }

        public static string RunSummary(IReadOnlyList<(string Name, string? Color)> calls)
        {
            var groups = new List<((string Verb, string One, string Many) Key, int Count)>();
            foreach (var (name, _) in calls)
            {
                var key = Group(name);
                int index = groups.FindIndex(g => g.Key == key);
                if (index < 0)
                {
                    groups.Add((key, 1));
                }
                else
                {
                    groups[index] = (key, groups[index].Count + 1);
                }
            }

            var parts = groups.Select(g => $"[{UiTheme.ToolArgs}]{g.Key.Verb} {Count(g.Count, g.Key.One, g.Key.Many)}[/]").ToList();
            int failed = calls.Count(c => c.Color == UiTheme.ToolFailed);
            int refused = calls.Count(c => c.Color == UiTheme.ToolRefused);
            if (failed > 0)
            {
                parts.Add($"[{UiTheme.ToolFailed}]{failed} failed[/]");
            }
            if (refused > 0)
            {
                parts.Add($"[{UiTheme.ToolRefused}]{refused} refused[/]");
            }
            return $"[{UiTheme.ToolBullet}]●[/] {string.Join($"[{UiTheme.ToolArgs}] · [/]", parts)}";
        }

        private static string Count(int n, string one, string? many = null)
        {
            return $"{n} {(n == 1 ? one : many ?? one + "s")}";
        }

        private static string Shorten(string text)
        {
            return text.Length > UiTheme.ToolSummaryMaxChars ? Truncate(text, UiTheme.ToolSummaryMaxChars - 1) : text;
        }

        public static string? LanguageFor(string path)
        {
            return Languages.TryGetValue(Path.GetExtension(path), out var lang) ? lang : null;
        }

        public static IReadOnlyList<(DiffOpKind Kind, string Text)> DiffLines(string oldText, string newText)
        {
            var oldLines = Lines(oldText);
            var newLines = Lines(newText);

            int n = oldLines.Count, m = newLines.Count;
            int prefix = 0;
            while (prefix < n && prefix < m && oldLines[prefix] == newLines[prefix])
            {
                prefix++;
            }
            int suffix = 0;
            while (suffix < n - prefix && suffix < m - prefix
                   && oldLines[n - 1 - suffix] == newLines[m - 1 - suffix])
            {
                suffix++;
            }

            int oInner = n - prefix - suffix;
            int nInner = m - prefix - suffix;

            var inner = (long)oInner * nInner <= LcsCellLimit
                ? LcsDiff(oldLines, prefix, oInner, newLines, prefix, nInner)
                : CoarseDiff(oldLines, prefix, oInner, newLines, prefix, nInner);

            var ops = new List<(DiffOpKind, string)>(n + m);
            for (int i = 0; i < prefix; i++)
            {
                ops.Add((DiffOpKind.Context, oldLines[i]));
            }
            ops.AddRange(inner);
            for (int i = n - suffix; i < n; i++)
            {
                ops.Add((DiffOpKind.Context, oldLines[i]));
            }
            return CompressContext(ops);
        }

        public static IRenderable CodePanel(string code, string? language, string? header, bool lineNumbers, int maxLines = 0)
        {
            code = code.Replace("\t", "    ").Replace("\r\n", "\n").TrimEnd('\n');
            var lines = SyntaxHighlighter.HighlightLines(code, language);
            var hidden = 0;
            if (maxLines > 0 && lines.Count > maxLines)
            {
                hidden = lines.Count - maxLines;
                lines = lines.Take(maxLines).ToList();
            }

            var width = (lines.Count + hidden).ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
            var body = new List<string>(lines.Count + 1);
            for (var i = 0; i < lines.Count; i++)
            {
                body.Add(lineNumbers
                    ? $"[{UiTheme.LineNumber}]{(i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width)} │[/] {lines[i]}"
                    : lines[i]);
            }
            if (hidden > 0)
            {
                body.Add($"[{UiTheme.Rule}]… {hidden} more lines[/]");
            }

            var panel = new Panel(new Markup(string.Join("\n", body)))
            {
                Border = UiTheme.PanelBorder,
                BorderStyle = new Style(UiTheme.CodePanelBorder),
            };
            if (!string.IsNullOrEmpty(header))
            {
                var safeHeader = Core.TerminalText.Visible(header);
                panel.Header = new PanelHeader($"[{UiTheme.CodePanelHeader}]{Markup.Escape(safeHeader)}[/]");
                var raw = code.Split('\n').Take(lines.Count).Select(l => l.Length).DefaultIfEmpty(0).Max();
                FitHeader(panel, raw + (lineNumbers ? width + 3 : 0), safeHeader.Length);
            }
            return panel;
        }

        private static IRenderable CreatePanel(string path, string content)
        {
            var count = Lines(content).Count;
            return CodePanel(content, SyntaxHighlighter.LanguageForPath(path),
                HeaderText(path, $"{count} {(count == 1 ? "line" : "lines")}"), true, UiTheme.CreatePreviewLines);
        }

        private static IRenderable? EditPanel(string path, IReadOnlyList<(string OldText, string NewText)> edits, string? workspaceRoot)
        {
            var language = SyntaxHighlighter.LanguageForPath(path);
            var fileText = TryReadWorkspaceFile(workspaceRoot, path);
            var sections = new List<(IReadOnlyList<(DiffOpKind Kind, string Text)> Ops, IReadOnlyList<string> OldMarkup, IReadOnlyList<string> NewMarkup, int? StartLine)>(edits.Count);
            int totalAdded = 0, totalRemoved = 0, totalOps = 0, maxLineNum = 0;

            foreach (var (rawOld, rawNew) in edits)
            {
                var startLine = FindStartLine(fileText, rawOld);
                var oldText = Core.TerminalText.Visible(rawOld.Replace("\t", "    "));
                var newText = Core.TerminalText.Visible(rawNew.Replace("\t", "    "));
                var ops = DiffLines(oldText, newText);
                if (ops.All(o => o.Kind is DiffOpKind.Context or DiffOpKind.Gap))
                {
                    continue;
                }
                var oldLines = Lines(oldText);
                var newLines = Lines(newText);
                var oldMarkup = SyntaxHighlighter.HighlightLines(string.Join("\n", oldLines), language);
                var newMarkup = SyntaxHighlighter.HighlightLines(string.Join("\n", newLines), language);
                sections.Add((ops, oldMarkup, newMarkup, startLine));
                totalOps += ops.Count;
                if (startLine is { } sl)
                {
                    maxLineNum = Math.Max(maxLineNum, sl + Math.Max(oldLines.Count, newLines.Count) - 1);
                }
            }

            if (sections.Count == 0)
            {
                return null;
            }

            int gutterWidth = maxLineNum > 0 ? maxLineNum.ToString(System.Globalization.CultureInfo.InvariantCulture).Length : 0;
            int maxLines = UiTheme.EditPreviewLines;
            int width = Math.Min(
                sections.SelectMany(s => s.Ops).Max(o => o.Kind == DiffOpKind.Gap ? 0 : o.Text.Length) + 1,
                UiTheme.DiffMaxPadWidth);

            var body = new List<string>(Math.Min(totalOps, maxLines > 0 ? maxLines : totalOps) + sections.Count + 1);
            int emitted = 0;
            int hidden = 0;
            string blankGutter = gutterWidth > 0 ? $"[{UiTheme.LineNumber}]{new string(' ', gutterWidth)}[/] " : "";

            for (int s = 0; s < sections.Count; s++)
            {
                var (ops, oldMarkup, newMarkup, startLine) = sections[s];
                if (s > 0 && (maxLines <= 0 || emitted < maxLines))
                {
                    body.Add($"{blankGutter}[{UiTheme.Rule}]  ··· edit {s + 1}/{sections.Count}[/]");
                }

                var paired = PairInlineDiffs(ops);
                int oi = 0, ni = 0;
                for (int index = 0; index < ops.Count; index++)
                {
                    var (kind, text) = ops[index];
                    bool emit = maxLines <= 0 || emitted < maxLines;
                    if (emit)
                    {
                        emitted++;
                    }
                    else
                    {
                        hidden++;
                    }
                    var pad = emit ? new string(' ', Math.Max(0, width - text.Length)) : "";
                    switch (kind)
                    {
                        case DiffOpKind.Remove:
                            if (emit)
                            {
                                string gutter = LineGutter(startLine, oi, gutterWidth);
                                string content = paired.TryGetValue(index, out var span)
                                    ? EmphasizeSpan(text, span.Start, span.Length, UiTheme.DiffRemovedBackground, UiTheme.DiffRemovedEmphasis, pad)
                                    : $"[on {UiTheme.DiffRemovedBackground}]{At(oldMarkup, oi)}{pad}[/]";
                                body.Add($"{gutter}[{UiTheme.DiffRemoved} on {UiTheme.DiffRemovedBackground}]- [/]{content}");
                            }
                            oi++;
                            totalRemoved++;
                            break;
                        case DiffOpKind.Add:
                            if (emit)
                            {
                                string gutter = LineGutter(startLine, ni, gutterWidth);
                                string content = paired.TryGetValue(index, out var span)
                                    ? EmphasizeSpan(text, span.Start, span.Length, UiTheme.DiffAddedBackground, UiTheme.DiffAddedEmphasis, pad)
                                    : $"[on {UiTheme.DiffAddedBackground}]{At(newMarkup, ni)}{pad}[/]";
                                body.Add($"{gutter}[{UiTheme.DiffAdded} on {UiTheme.DiffAddedBackground}]+ [/]{content}");
                            }
                            ni++;
                            totalAdded++;
                            break;
                        case DiffOpKind.Gap:
                            var skipped = int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
                            oi += skipped;
                            ni += skipped;
                            if (emit)
                            {
                                body.Add($"{blankGutter}[{UiTheme.Rule}]  … {text} unchanged[/]");
                            }
                            break;
                        default:
                            if (emit)
                            {
                                string gutter = LineGutter(startLine, ni, gutterWidth);
                                body.Add($"{gutter}  {At(newMarkup, ni)}");
                            }
                            oi++;
                            ni++;
                            break;
                    }
                }
            }
            if (hidden > 0)
            {
                body.Add($"{blankGutter}[{UiTheme.Rule}]… {hidden} more lines[/]");
            }

            string editBadge = sections.Count > 1 ? $"[{UiTheme.CodePanelHeader}]· {sections.Count} edits[/] " : "";
            return new CodeBlock(body,
                $"[{UiTheme.CodePanelHeader}]{Markup.Escape(Core.TerminalText.Visible(HeaderText(path, null)))}[/] " +
                editBadge +
                $"[{UiTheme.DiffAdded}]+{totalAdded}[/] [{UiTheme.DiffRemoved}]-{totalRemoved}[/]");
        }

        private static string LineGutter(int? startLine, int offset, int width)
        {
            if (width <= 0)
            {
                return "";
            }
            if (startLine is not { } sl)
            {
                return $"[{UiTheme.LineNumber}]{new string(' ', width)}[/] ";
            }
            return $"[{UiTheme.LineNumber}]{(sl + offset).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(width)}[/] ";
        }

        private static string? TryReadWorkspaceFile(string? workspaceRoot, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(workspaceRoot) || string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }
            try
            {
                var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
                var boundary = Path.EndsInDirectorySeparator(rootFull) ? rootFull : rootFull + Path.DirectorySeparatorChar;
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(rootFull, relativePath)));
                var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!full.StartsWith(boundary, comparison) || HasWindowsStreamOrShortName(full) || !File.Exists(full))
                {
                    return null;
                }
                if (IsProtectedSolvPath(rootFull, full, comparison) || Core.WorkspaceIgnores.IsControlFile(rootFull, full) || Core.WorkspaceIgnores.BlocksPath(rootFull, full))
                {
                    return null;
                }
                string current = rootFull;
                foreach (string part in full[boundary.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
                {
                    current = Path.Combine(current, part);
                    FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
                    if (info.LinkTarget != null)
                    {
                        return null;
                    }
                }
                var fileInfo = new FileInfo(full);
                if ((fileInfo.Attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0 || fileInfo.Length > 2 * 1024 * 1024)
                {
                    return null;
                }
                return File.ReadAllText(full).Replace("\r\n", "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        private static bool HasWindowsStreamOrShortName(string fullPath)
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }
            string rest = fullPath[(Path.GetPathRoot(fullPath)?.Length ?? 0)..];
            return rest.Contains(':') || rest.Split(Path.DirectorySeparatorChar).Any(part =>
            {
                int tilde = part.IndexOf('~');
                return tilde > 0 && tilde + 1 < part.Length && char.IsAsciiDigit(part[tilde + 1]);
            });
        }

        private static bool IsProtectedSolvPath(string rootFull, string fullPath, StringComparison comparison)
        {
            if (IsClosedConfigFolder(Path.Combine(rootFull, Core.AppFolder.ConfigFolder), fullPath, comparison))
            {
                return true;
            }
            if (IsClosedConfigFolder(Path.Combine(Core.AppFolder.Current, Core.AppFolder.ConfigFolder), fullPath, comparison))
            {
                return true;
            }
            string credentials = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Core.Credentials.DefaultPath));
            return fullPath.Equals(credentials, comparison) || fullPath.StartsWith(credentials + ".", comparison);
        }

        private static bool IsClosedConfigFolder(string configFolder, string fullPath, StringComparison comparison)
        {
            string config = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configFolder));
            if (!fullPath.Equals(config, comparison) && !fullPath.StartsWith(config + Path.DirectorySeparatorChar, comparison))
            {
                return false;
            }
            string first = fullPath.Length > config.Length ? fullPath[(config.Length + 1)..].Split(Path.DirectorySeparatorChar)[0] : "";
            return !first.Equals("skills", comparison) && !first.Equals("temp", comparison) && !first.Equals("images", comparison);
        }

        public static int? FindStartLine(string? fileText, string oldText)
        {
            if (string.IsNullOrEmpty(fileText) || string.IsNullOrEmpty(oldText))
            {
                return null;
            }
            string needle = oldText.Replace("\r\n", "\n");
            int pos = fileText.IndexOf(needle, StringComparison.Ordinal);
            if (pos < 0)
            {
                return null;
            }
            int line = 1;
            for (int i = 0; i < pos; i++)
            {
                if (fileText[i] == '\n')
                {
                    line++;
                }
            }
            return line;
        }

        public static (int OldStart, int OldLength, int NewStart, int NewLength)? InlineDiffRange(string oldLine, string newLine)
        {
            if (oldLine == newLine || oldLine.Length == 0 || newLine.Length == 0)
            {
                return null;
            }
            int minLen = Math.Min(oldLine.Length, newLine.Length);
            int prefix = 0;
            while (prefix < minLen && oldLine[prefix] == newLine[prefix])
            {
                prefix++;
            }
            if (prefix > 0 && char.IsHighSurrogate(oldLine[prefix - 1]))
            {
                prefix--;
            }
            int suffix = 0;
            while (suffix < minLen - prefix && oldLine[oldLine.Length - 1 - suffix] == newLine[newLine.Length - 1 - suffix])
            {
                suffix++;
            }
            if (suffix > 0 && char.IsLowSurrogate(oldLine[oldLine.Length - suffix]))
            {
                suffix--;
            }
            if (prefix == 0 && suffix == 0)
            {
                return null;
            }
            int oldLen = oldLine.Length - prefix - suffix;
            int newLen = newLine.Length - prefix - suffix;
            if (oldLen <= 0 && newLen <= 0)
            {
                return null;
            }
            return (prefix, oldLen, prefix, newLen);
        }

        private static Dictionary<int, (int Start, int Length)> PairInlineDiffs(IReadOnlyList<(DiffOpKind Kind, string Text)> ops)
        {
            var result = new Dictionary<int, (int Start, int Length)>();
            int i = 0;
            while (i < ops.Count)
            {
                if (ops[i].Kind != DiffOpKind.Remove)
                {
                    i++;
                    continue;
                }
                int remStart = i;
                while (i < ops.Count && ops[i].Kind == DiffOpKind.Remove)
                {
                    i++;
                }
                int remCount = i - remStart;
                int addStart = i;
                while (i < ops.Count && ops[i].Kind == DiffOpKind.Add)
                {
                    i++;
                }
                int addCount = i - addStart;
                if (remCount != addCount)
                {
                    continue;
                }
                for (int k = 0; k < remCount; k++)
                {
                    if (InlineDiffRange(ops[remStart + k].Text, ops[addStart + k].Text) is { } range)
                    {
                        if (range.OldLength > 0)
                        {
                            result[remStart + k] = (range.OldStart, range.OldLength);
                        }
                        if (range.NewLength > 0)
                        {
                            result[addStart + k] = (range.NewStart, range.NewLength);
                        }
                    }
                }
            }
            return result;
        }

        private static string EmphasizeSpan(string text, int start, int length, string bg, string emphasisBg, string pad)
        {
            var before = Markup.Escape(text[..start]);
            var changed = Markup.Escape(text.Substring(start, length));
            var after = Markup.Escape(text[(start + length)..]);
            return $"[on {bg}]{before}[/][bold on {emphasisBg}]{changed}[/][on {bg}]{after}{pad}[/]";
        }

        public static Panel FitHeader(Panel panel, int contentWidth, int headerWidth)
        {
            if (headerWidth + 2 > contentWidth)
            {
                panel.Width = headerWidth + 6;
            }
            return panel;
        }

        private static string At(IReadOnlyList<string> lines, int index)
        {
            return index < lines.Count ? lines[index] : "";
        }

        private static string HeaderText(string path, string? extra)
        {
            var parts = new[] { path, LanguageFor(path), extra }.Where(p => p is not null);
            return string.Join(" · ", parts);
        }

        private static string? GetString(JsonElement root, string name)
        {
            return root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
                ? el.GetString()
                : null;
        }

        private const long LcsCellLimit = 1_000_000;

        private static List<(DiffOpKind, string)> LcsDiff(
            IReadOnlyList<string> oldLines, int oStart, int oLen,
            IReadOnlyList<string> newLines, int nStart, int nLen)
        {
            var c = new int[oLen + 1, nLen + 1];
            for (int i = oLen - 1; i >= 0; i--)
            {
                for (int j = nLen - 1; j >= 0; j--)
                {
                    c[i, j] = oldLines[oStart + i] == newLines[nStart + j]
                        ? c[i + 1, j + 1] + 1
                        : Math.Max(c[i + 1, j], c[i, j + 1]);
                }
            }

            var ops = new List<(DiffOpKind, string)>(oLen + nLen);
            int oi = 0, ni = 0;
            while (oi < oLen && ni < nLen)
            {
                if (oldLines[oStart + oi] == newLines[nStart + ni])
                {
                    ops.Add((DiffOpKind.Context, oldLines[oStart + oi]));
                    oi++;
                    ni++;
                }
                else if (c[oi + 1, ni] >= c[oi, ni + 1])
                {
                    ops.Add((DiffOpKind.Remove, oldLines[oStart + oi]));
                    oi++;
                }
                else
                {
                    ops.Add((DiffOpKind.Add, newLines[nStart + ni]));
                    ni++;
                }
            }
            while (oi < oLen)
            {
                ops.Add((DiffOpKind.Remove, oldLines[oStart + oi++]));
            }
            while (ni < nLen)
            {
                ops.Add((DiffOpKind.Add, newLines[nStart + ni++]));
            }
            return ops;
        }

        private static List<(DiffOpKind, string)> CoarseDiff(
            IReadOnlyList<string> oldLines, int oStart, int oLen,
            IReadOnlyList<string> newLines, int nStart, int nLen)
        {
            var ops = new List<(DiffOpKind, string)>(oLen + nLen);
            for (int i = 0; i < oLen; i++)
            {
                ops.Add((DiffOpKind.Remove, oldLines[oStart + i]));
            }
            for (int j = 0; j < nLen; j++)
            {
                ops.Add((DiffOpKind.Add, newLines[nStart + j]));
            }
            return ops;
        }

        private static IReadOnlyList<(DiffOpKind, string)> CompressContext(List<(DiffOpKind, string)> ops)
        {
            int keep = Math.Max(0, UiTheme.DiffContextLines);
            var outOps = new List<(DiffOpKind, string)>(ops.Count);
            var run = new List<string>();
            var seenChange = false;

            void Flush(bool changeFollows)
            {
                if (run.Count == 0)
                {
                    return;
                }

                int head = seenChange ? keep : 0;
                int tail = changeFollows ? keep : 0;
                if (run.Count <= head + tail)
                {
                    foreach (var line in run)
                    {
                        outOps.Add((DiffOpKind.Context, line));
                    }
                }
                else
                {
                    for (int i = 0; i < head; i++)
                    {
                        outOps.Add((DiffOpKind.Context, run[i]));
                    }
                    outOps.Add((DiffOpKind.Gap, (run.Count - head - tail).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    for (int i = run.Count - tail; i < run.Count; i++)
                    {
                        outOps.Add((DiffOpKind.Context, run[i]));
                    }
                }
                run.Clear();
            }

            foreach (var (kind, text) in ops)
            {
                if (kind == DiffOpKind.Context)
                {
                    run.Add(text);
                }
                else
                {
                    Flush(true);
                    seenChange = true;
                    outOps.Add((kind, text));
                }
            }
            Flush(false);
            return outOps;
        }

        private static List<string> Lines(string s)
        {
            var lines = new List<string>();
            if (s.Length == 0)
            {
                return lines;
            }

            s = s.Replace("\r\n", "\n");
            lines.AddRange(s.Split('\n'));
            if (s.EndsWith('\n'))
            {
                lines.RemoveAt(lines.Count - 1);
            }
            return lines;
        }
    }
}
