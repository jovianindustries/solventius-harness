using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace SolventiusHarness.Documents;

public static class ZipXml
{
    public const long MaxEntryBytes = 32L * 1024 * 1024;
    public const int MaxDepth = 256;

    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    public static bool IsZip(string path) => DocumentReaders.StartsWith(path, "PK"u8);

    public static XDocument? Load(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName);
        if (entry is null)
        {
            return null;
        }

        using var data = ReadLimited(entry);
        using (var check = XmlReader.Create(new MemoryStream(data.GetBuffer(), 0, (int)data.Length, false), Settings))
        {
            while (check.Read())
            {
                if (check.Depth > MaxDepth)
                {
                    throw new InvalidDataException($"{entryName} is nested deeper than {MaxDepth} levels");
                }
            }
        }
        using var reader = XmlReader.Create(new MemoryStream(data.GetBuffer(), 0, (int)data.Length, false), Settings);
        return XDocument.Load(reader);
    }

    private static MemoryStream ReadLimited(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        var data = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (data.Length + read > MaxEntryBytes)
            {
                data.Dispose();
                throw new InvalidDataException($"{entry.FullName} unpacks to more than {MaxEntryBytes / 1024 / 1024} MB");
            }
            data.Write(chunk, 0, read);
        }
        return data;
    }

    public static string NotValid(string path, string kind) => $"{Path.GetFileName(path)} is not a valid {kind} file";
}
