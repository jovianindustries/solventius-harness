using System.Text;

using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace SolventiusHarness.Documents;

public sealed class PdfReader : IDocumentReader
{
    public const int MaxChars = 8 * 1024 * 1024;

    private static readonly (string Ligature, string Letters)[] Ligatures =
        [("ﬀ", "ff"), ("ﬁ", "fi"), ("ﬂ", "fl"), ("ﬃ", "ffi"), ("ﬄ", "ffl"), ("ﬅ", "st"), ("ﬆ", "st")];

    public bool CanRead(string extension) => extension == ".pdf";

    public (string? Text, string? Error) Read(string path)
    {
        var name = Path.GetFileName(path);
        if (!DocumentReaders.StartsWith(path, "%PDF"u8))
        {
            return (null, $"{name} is not a valid PDF file");
        }

        try
        {
            using var document = PdfDocument.Open(path);
            var text = new StringBuilder();
            bool anyText = false;
            foreach (var page in document.GetPages())
            {
                var pageText = ContentOrderTextExtractor.GetText(page);
                anyText |= !string.IsNullOrWhiteSpace(pageText);
                string header = $"--- page {page.Number} ---\n";
                string body = pageText.TrimEnd();
                if (text.Length + header.Length + body.Length + 1 > MaxChars)
                {
                    text.Append("[PDF is too large; remaining pages omitted]\n");
                    break;
                }
                text.Append(header).Append(body).Append('\n');
            }
            if (!anyText)
            {
                return (null, $"no text found in {name} (scanned PDF? OCR is not supported)");
            }

            foreach (var (ligature, letters) in Ligatures)
            {
                text.Replace(ligature, letters);
            }
            return (text.ToString(), null);
        }
        catch (PdfDocumentEncryptedException)
        {
            return (null, $"{name} is encrypted");
        }
    }
}
