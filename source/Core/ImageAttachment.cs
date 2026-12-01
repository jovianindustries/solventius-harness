using System.Text.RegularExpressions;

namespace SolventiusHarness.Core;

public record ImageAttachmentResult(IReadOnlyList<ImagePart> Images, IReadOnlyList<string> Errors);

public static class ImageAttachment
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxImages = 5;
    public const int MaxHistoryImages = 5;
    public const int MaxTotalBytes = 14 * 1024 * 1024;

    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".gif"];

    private static readonly Regex FencedBlock = new(
        @"^[ \t]*(`{3,}|~{3,})[^\n]*\n.*?^[ \t]*\1[`~]*[ \t]*\r?$",
        RegexOptions.CultureInvariant | RegexOptions.Multiline | RegexOptions.Singleline);

    private static readonly Regex CandidatePattern = new(
        """(?<![^\s&])"(?<q>[^"]+)"|(?<![^\s&])'(?<s>[^']+)'|(?<u>file://\S+)|(?<p>(?:\\ |\S)+)""",
        RegexOptions.CultureInvariant);

    private static readonly Regex Word = new(@"\S+", RegexOptions.CultureInvariant);

    private static readonly char[] TrailingPunctuation = [',', '.', ';', ':', '!', '?', ')', ']', '"', '\''];

    private record Candidate(string Raw, bool Strict, bool Joined = false);

    private record JoinedPath(string Raw, int End, bool Exists);

    public static ImageAttachmentResult Parse(string text, string workspaceRoot, string homeFolder)
    {
        var images = new List<ImagePart>();
        var errors = new List<string>();
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var skipped = 0;

        foreach (var candidate in FindCandidates(FencedBlock.Replace(text, ""), workspaceRoot, homeFolder))
        {
            var path = Normalize(candidate.Raw, workspaceRoot, homeFolder);
            if (path == null)
            {
                if (candidate.Strict)
                {
                    errors.Add($"image path not understood: {candidate.Raw}");
                }
                continue;
            }

            if (!File.Exists(path))
            {
                if (candidate.Strict)
                {
                    errors.Add(candidate.Joined ? $"image not found: {path}. Put a path with spaces in quotes." : $"image not found: {path}");
                }
                continue;
            }

            if (!seen.Add(path))
            {
                continue;
            }

            if (WorkspaceIgnores.BlocksPath(workspaceRoot, path))
            {
                errors.Add($"image not attached: {path} is blocked by .solv/.ignore");
                continue;
            }

            if (images.Count >= MaxImages)
            {
                skipped++;
                continue;
            }

            var image = Validate(path, out var error);
            if (image != null)
            {
                images.Add(image);
            }
            else
            {
                errors.Add(error!);
            }
        }

        if (skipped > 0)
        {
            errors.Add($"only the first {MaxImages} images are attached; {skipped} more ignored");
        }

        return new ImageAttachmentResult(images, errors);
    }

    public static bool StartsWithImagePath(string text)
    {
        string baseFolder = AppContext.BaseDirectory;
        return FindCandidates(CandidatePattern.Match(text).Value, baseFolder, baseFolder).Count > 0
            || FindJoinedPath(text, 0, baseFolder, baseFolder)?.Exists == true;
    }

    private static List<Candidate> FindCandidates(string text, string workspaceRoot, string homeFolder)
    {
        var candidates = new List<Candidate>();
        int joinedEnd = 0;
        foreach (Match match in CandidatePattern.Matches(text))
        {
            if (match.Index < joinedEnd)
            {
                continue;
            }

            if (match.Groups["q"].Success)
            {
                Add(candidates, match.Groups["q"].Value.Trim(), true);
            }
            else if (match.Groups["s"].Success)
            {
                Add(candidates, match.Groups["s"].Value.Trim(), true);
            }
            else if (match.Groups["u"].Success)
            {
                Add(candidates, match.Groups["u"].Value.TrimEnd(TrailingPunctuation), true);
            }
            else
            {
                var value = match.Groups["p"].Value;
                var opened = value.TrimStart('(', '[');
                var token = opened.TrimEnd(TrailingPunctuation);
                if (!OperatingSystem.IsWindows())
                {
                    token = token.Replace("\\ ", " ");
                }

                bool absolute = token.StartsWith('~') || Path.IsPathRooted(token);
                if (absolute && !HasImageExtension(token))
                {
                    int start = match.Index + value.Length - opened.Length;
                    if (FindJoinedPath(text, start, workspaceRoot, homeFolder) is { } joined)
                    {
                        candidates.Add(new Candidate(joined.Raw, true, true));
                        joinedEnd = joined.End;
                        continue;
                    }
                }
                Add(candidates, token, absolute);
            }
        }
        return candidates;
    }

    private static JoinedPath? FindJoinedPath(string text, int start, string workspaceRoot, string homeFolder)
    {
        int lineEnd = text.IndexOfAny(['\r', '\n'], start);
        string line = lineEnd < 0 ? text : text[..lineEnd];
        JoinedPath? missing = null;

        foreach (Match word in Word.Matches(line, start))
        {
            if (word.Index == start)
            {
                continue;
            }
            if (word.Value.Contains('"') || word.Value.StartsWith('\'') || Path.IsPathRooted(word.Value))
            {
                break;
            }

            int end = word.Index + word.Length;
            string raw = line[start..end].TrimEnd(TrailingPunctuation);
            if (!OperatingSystem.IsWindows())
            {
                raw = raw.Replace("\\ ", " ");
            }
            if (!HasImageExtension(raw))
            {
                continue;
            }

            string? path = Normalize(raw, workspaceRoot, homeFolder);
            if (path != null && File.Exists(path))
            {
                return new JoinedPath(raw, end, true);
            }
            if (missing == null && path != null && StartsInRealFolder(Word.Match(line, start).Value, workspaceRoot, homeFolder))
            {
                missing = new JoinedPath(raw, end, false);
            }
        }
        return missing;
    }

    private static bool StartsInRealFolder(string firstWord, string workspaceRoot, string homeFolder)
    {
        if (firstWord.LastIndexOfAny(['/', '\\']) <= 0)
        {
            return false;
        }

        string? full = Normalize(firstWord, workspaceRoot, homeFolder);
        string? folder = full == null ? null : Path.GetDirectoryName(full);
        return folder != null && Directory.Exists(folder);
    }

    private static bool HasImageExtension(string raw)
    {
        return Extensions.Any(e => raw.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    private static void Add(List<Candidate> candidates, string raw, bool strict)
    {
        if (HasImageExtension(raw))
        {
            candidates.Add(new Candidate(raw, strict));
        }
    }

    private static string? Normalize(string raw, string workspaceRoot, string homeFolder)
    {
        try
        {
            if (raw.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.IsFile ? Path.GetFullPath(uri.LocalPath) : null;
            }
            if (raw == "~" || raw.StartsWith("~/") || raw.StartsWith("~\\"))
            {
                return Path.GetFullPath(Path.Combine(homeFolder, raw[1..].TrimStart('/', '\\')));
            }
            return Path.GetFullPath(raw, workspaceRoot);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static ImagePart? Validate(string path, out string? error)
    {
        error = null;
        byte[] bytes;
        try
        {
            if (new FileInfo(path).Length > MaxBytes)
            {
                error = $"image larger than {MaxBytes / (1024 * 1024)} MB: {path}";
                return null;
            }
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"image cannot be read: {path} ({e.Message})";
            return null;
        }

        var image = FromBytes(bytes, Path.GetFileName(path));
        if (image == null)
        {
            error = $"not a supported image (png, jpg, webp, gif): {path}";
        }
        return image;
    }

    public static ImagePart? FromBytes(byte[] bytes, string name)
    {
        var info = ReadHeader(bytes);
        if (info == null)
        {
            return null;
        }

        return new ImagePart
        {
            MediaType = info.Value.MediaType,
            Base64 = Convert.ToBase64String(bytes),
            Name = name,
            Bytes = bytes.Length,
            Width = info.Value.Width,
            Height = info.Value.Height
        };
    }

    private static (string MediaType, int Width, int Height)? ReadHeader(byte[] b)
    {
        if (IsPng(b))
        {
            return ("image/png", Be32(b, 16), Be32(b, 20));
        }
        if (IsGif(b))
        {
            return ("image/gif", Le16(b, 6), Le16(b, 8));
        }
        if (IsJpeg(b))
        {
            var size = JpegSize(b);
            return size == null ? null : ("image/jpeg", size.Value.Width, size.Value.Height);
        }
        if (IsWebp(b))
        {
            var size = WebpSize(b);
            return size == null ? null : ("image/webp", size.Value.Width, size.Value.Height);
        }
        return null;
    }

    private static bool IsPng(byte[] b) => b.Length >= 24 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

    private static bool IsGif(byte[] b) => b.Length >= 10 && (Ascii(b, 0, 6) == "GIF87a" || Ascii(b, 0, 6) == "GIF89a");

    private static bool IsJpeg(byte[] b) => b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    private static bool IsWebp(byte[] b) => b.Length >= 21 && Ascii(b, 0, 4) == "RIFF" && Ascii(b, 8, 4) == "WEBP";

    private static (int Width, int Height)? JpegSize(byte[] b)
    {
        var pos = 2;
        while (pos + 4 <= b.Length)
        {
            if (b[pos] != 0xFF)
            {
                return null;
            }
            var marker = b[pos + 1];
            if (marker == 0xFF)
            {
                pos++;
                continue;
            }
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD9)
            {
                pos += 2;
                continue;
            }
            var length = (b[pos + 2] << 8) | b[pos + 3];
            if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
            {
                return pos + 9 <= b.Length ? ((b[pos + 7] << 8) | b[pos + 8], (b[pos + 5] << 8) | b[pos + 6]) : null;
            }
            if (marker == 0xDA)
            {
                return null;
            }
            pos += 2 + length;
        }
        return null;
    }

    private static (int Width, int Height)? WebpSize(byte[] b)
    {
        switch (Ascii(b, 12, 4))
        {
            case "VP8X":
                return b.Length < 30 ? null : (1 + Le24(b, 24), 1 + Le24(b, 27));
            case "VP8 ":
                return b.Length >= 30 && b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A ? (Le16(b, 26) & 0x3FFF, Le16(b, 28) & 0x3FFF) : null;
            case "VP8L":
                if (b.Length < 25 || b[20] != 0x2F)
                {
                    return null;
                }
                var bits = b[21] | (b[22] << 8) | (b[23] << 16) | (b[24] << 24);
                return (1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF));
            default:
                return null;
        }
    }

    private static string Ascii(byte[] b, int offset, int count) => System.Text.Encoding.ASCII.GetString(b, offset, count);

    private static int Be32(byte[] b, int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

    private static int Le16(byte[] b, int o) => b[o] | (b[o + 1] << 8);

    private static int Le24(byte[] b, int o) => b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
}
