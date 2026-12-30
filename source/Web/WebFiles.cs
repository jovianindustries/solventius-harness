using System.Buffers;
using System.Text;
using System.Text.Json;

using SolventiusHarness.Documents;
using SolventiusHarness.Tools;

namespace SolventiusHarness.Web;

public static class WebFiles
{
    public const int MaxChars = 512 * 1024;
    public const long MaxImageBytes = 32L * 1024 * 1024;

    private static readonly Lock Gate = new();

    public static string PathOf(string link, ToolContext? context = null)
    {
        var path = link.Trim();
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            path = path[5..].TrimStart('/');
            try
            {
                path = Uri.UnescapeDataString(path);
            }
            catch (UriFormatException)
            {
            }
            if (!(path.Length > 1 && path[1] == ':'))
            {
                path = "/" + path;
            }
        }
        var cut = path.IndexOfAny(['#', '?']);
        if (cut > 0 && !ExistsInWorkspace(path, context))
        {
            path = path[..cut];
        }
        return path;
    }

    private static bool ExistsInWorkspace(string path, ToolContext? context)
    {
        if (context is null)
        {
            return false;
        }
        lock (Gate)
        {
            return context.ResolveInWorkspace(path) is { } full && File.Exists(full);
        }
    }

    public static (int Status, string Json) Json(ToolContext context, string link)
    {
        var path = PathOf(link, context);
        if (path.Length == 0)
        {
            return (400, ErrorJson("No file was named."));
        }

        string? full;
        bool blocked;
        lock (Gate)
        {
            full = context.ResolveInWorkspace(path);
            blocked = context.LastPathBlocked;
        }
        if (full is null)
        {
            return (403, ErrorJson(blocked ? "This file is blocked in .solv/.ignore." : "Only files inside the workspace can be shown."));
        }
        if (Directory.Exists(full))
        {
            return (400, ErrorJson("This is a folder, not a file."));
        }
        if (!File.Exists(full))
        {
            return (404, ErrorJson("The file does not exist."));
        }

        var (text, error) = DocumentReaders.Read(full);
        if (text is null)
        {
            return (415, ErrorJson(error ?? "The file could not be read."));
        }

        var truncated = text.Length > MaxChars;
        if (truncated)
        {
            text = text[..MaxChars];
        }

        var root = context.SessionData.WorkspaceRoot is { } r ? Path.GetFullPath(r) : "";
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("path", root.Length > 0 ? Path.GetRelativePath(root, full).Replace('\\', '/') : full);
            writer.WriteString("name", Path.GetFileName(full));
            writer.WriteString("language", Path.GetExtension(full).TrimStart('.').ToLowerInvariant());
            writer.WriteString("text", text);
            writer.WriteBoolean("truncated", truncated);
            writer.WriteEndObject();
        }
        return (200, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    public static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    public static (int Status, string Type, byte[] Bytes) Image(ToolContext context, string link)
    {
        var path = PathOf(link, context);
        if (!ImageTypes.TryGetValue(Path.GetExtension(path), out var type))
        {
            return (400, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not an image."));
        }

        string? full;
        lock (Gate)
        {
            full = context.ResolveInWorkspace(path);
        }
        if (full is null || !File.Exists(full))
        {
            return (404, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("No such image in the workspace."));
        }
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (memory.Length + read > MaxImageBytes)
                {
                    return (413, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes($"The image is larger than {MaxImageBytes / (1024 * 1024)} MB."));
                }
                memory.Write(buffer, 0, read);
            }
            return (200, type, memory.ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (500, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("The image could not be read."));
        }
    }

    private static string ErrorJson(string message)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("error", message);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
