namespace SolventiusHarness.Documents;

public static class DocumentReaders
{
    public const long MaxDocumentBytes = 200L * 1024 * 1024;
    public const long MaxTextBytes = 50L * 1024 * 1024;

    private static readonly IDocumentReader[] Readers = [new DocxReader(), new XlsxReader(), new OdfReader(), new PdfReader()];
    private static readonly PlainTextReader PlainText = new();

    public static (string? Text, string? Error) Read(string path)
    {
        var name = Path.GetFileName(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return (null, $"{name} not found");
            }
            var extension = Path.GetExtension(path).ToLowerInvariant();
            IDocumentReader reader = Readers.FirstOrDefault(r => r.CanRead(extension)) ?? PlainText;
            long maxBytes = reader == PlainText ? MaxTextBytes : MaxDocumentBytes;
            if (info.Length > maxBytes)
            {
                return (null, $"{name} is larger than {maxBytes / 1024 / 1024} MB");
            }

            var (text, error) = reader.Read(path);
            if (text is null)
            {
                return (null, error);
            }
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            return (text.EndsWith('\n') ? text[..^1] : text, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, $"could not read {name}: {e.Message}");
        }
        catch (Exception e)
        {
            return (null, $"{name} could not be read as a document: {e.Message}");
        }
    }

    public static bool StartsWith(string path, ReadOnlySpan<byte> magic)
    {
        using var stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[magic.Length];
        return stream.ReadAtLeast(head, head.Length, false) == head.Length && head.SequenceEqual(magic);
    }
}
