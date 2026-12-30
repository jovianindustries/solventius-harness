using System.Text.Json;
using System.Text.Json.Nodes;

using SolventiusHarness.Core;

namespace SolventiusHarness.Tools;

public class DeleteFileOrFolder : ITool
{
    public Risk Risk { get; } = Risk.Destructive;
    public string Name => DeleteFileOrFolderDefinition.Function!.Name!;
    public Tool Definition => DeleteFileOrFolderDefinition;

    private static readonly Tool DeleteFileOrFolderDefinition = new()
    {
        Type = "function",
        Function = new()
        {
            Name = "delete_file_or_folder",
            Description = "Deletes an existing file or folder from disk. Folders are not deleted recursively.",
            Parameters = JsonNode
        .Parse(
            """
                    {
                    "type": "object",
                    "properties": {
                        "path":       {"type": "string", "description": "Path relative to the workspace root"},
                        "recursive": {"type": "boolean", "description": "delete the folder recursive or not, default false"}
                        },
                    "required": ["path"]
                    }
                    """
        )!
        .AsObject(),
        },
    };

    public async Task<string> RunTool(Dictionary<string, JsonElement> args, ToolContext context, CancellationToken ct)
    {
        await Task.Yield();
        var toolArgs = new ToolArgs(args);
        var relPath = toolArgs.String("path");
        var recursive = toolArgs.Bool("recursive", false);
        if (toolArgs.Error is { } error)
        {
            return error;
        }

        if (context.ResolveInWorkspace(relPath) is not { } path)
        {
            return context.RefusalError;
        }
        if (context.RefuseGitWrite(path) is { } gitError)
        {
            return gitError;
        }
        using var fileLock = await context.SessionData.FileLocks.AcquireAsync(path, ct);

        if (context.ContainsWorkspaceRoot(path))
        {
            return "error: cannot delete the workspace root or a folder that contains it";
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
                return context.WithSkillNote($"ok: file deleted at {relPath}", path);
            }

            if (Directory.Exists(path))
            {
                if (!recursive && (Directory.GetDirectories(path).Length > 0 || Directory.GetFiles(path).Length > 0))
                {
                    return $"error: folder is not empty, set recursive: true before calling directory delete";
                }
                if (recursive && HoldsProtectedEntry(path, context))
                {
                    return "error: the folder holds a path that file tools may not delete (blocked by .solv/.ignore, the block list itself, or a .git folder). Tell the user and let them delete it.";
                }
                Directory.Delete(path, recursive);
                return context.WithSkillNote($"ok: directory deleted at {relPath}", path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"error: {e.Message}";
        }

        return $"error: Path {relPath} does not exist";
    }

    public string? Describe(Dictionary<string, JsonElement> args, ToolContext context)
    {
        var toolArgs = new ToolArgs(args);
        var relPath = toolArgs.String("path");
        var recursive = toolArgs.Bool("recursive", false);
        if (toolArgs.Error != null)
        {
            return null;
        }

        if (context.ResolveInWorkspace(relPath) is not { } path)
        {
            return null;
        }

        if (File.Exists(path))
        {
            try
            {
                return $"delete file {relPath} ({FormatSize(new FileInfo(path).Length)})";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return $"delete file {relPath}";
            }
        }

        if (!Directory.Exists(path))
        {
            return null;
        }

        const int maxCounted = 10000;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        int files = 0;
        long bytes = 0;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
        {
            files++;
            bytes += file.Length;
            if (files >= maxCounted)
            {
                break;
            }
        }

        var capped = files >= maxCounted ? "+" : "";
        return files == 0
            ? $"delete empty folder {relPath}"
            : recursive
                ? $"delete folder {relPath} and everything in it ({files:N0}{capped} files, {FormatSize(bytes)}{capped})"
                : $"delete folder {relPath} (not empty: {files:N0}{capped} files, will fail without recursive)";
    }

    private static bool HoldsProtectedEntry(string folder, ToolContext context)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.SessionData.WorkspaceRoot ?? folder));
        var ignores = context.Ignores;
        bool checkRules = ignores is { Blocked.Count: > 0 };
        return new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options)
            .Any(entry => WorkspaceIgnores.IsControlFile(root, entry.FullName)
                || context.IsProtectedConfig(entry.FullName)
                || context.RefuseGitWrite(entry.FullName) != null
                || (checkRules && entry.FullName.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, ToolContext.PathComparison)
                    && ignores!.IsBlocked(Path.GetRelativePath(root, entry.FullName).Replace('\\', '/'), entry is DirectoryInfo)));
    }

    private static string FormatSize(long bytes)
    {
        return bytes < 1024 ? $"{bytes} B"
            : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB"
            : bytes < 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.#} MB"
            : $"{bytes / (1024.0 * 1024 * 1024):0.#} GB";
    }
}