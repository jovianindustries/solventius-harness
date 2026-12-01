using System.Text;

namespace SolventiusHarness.Documents;

public sealed class PlainTextReader : IDocumentReader
{
    private static readonly (byte[] Bom, Encoding Encoding)[] Boms =
    [
        ([0xEF, 0xBB, 0xBF], new UTF8Encoding(false)),
        ([0xFF, 0xFE, 0x00, 0x00], new UTF32Encoding(false, false)),
        ([0x00, 0x00, 0xFE, 0xFF], new UTF32Encoding(true, false)),
        ([0xFF, 0xFE], new UnicodeEncoding(false, false)),
        ([0xFE, 0xFF], new UnicodeEncoding(true, false)),
    ];

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public bool CanRead(string extension) => true;

    public static (string Text, byte[] Bom, Encoding Encoding)? DecodeExact(byte[] bytes)
    {
        foreach (var (bom, encoding) in Boms)
        {
            if (bytes.AsSpan().StartsWith(bom))
            {
                return (encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length), bom, encoding);
            }
        }
        try
        {
            return (StrictUtf8.GetString(bytes), [], new UTF8Encoding(false));
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public (string? Text, string? Error) Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        foreach (var (bom, encoding) in Boms)
        {
            if (bytes.AsSpan().StartsWith(bom))
            {
                return (encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length), null);
            }
        }

        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return (null, $"{Path.GetFileName(path)} is not a text file");
        }
        return (Encoding.UTF8.GetString(bytes), null);
    }
}
