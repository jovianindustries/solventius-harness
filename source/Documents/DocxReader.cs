using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace SolventiusHarness.Documents;

public sealed class DocxReader : IDocumentReader
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public bool CanRead(string extension) => extension is ".docx" or ".docm";

    public (string? Text, string? Error) Read(string path)
    {
        if (!ZipXml.IsZip(path))
        {
            return (null, ZipXml.NotValid(path, "Word"));
        }

        using var zip = ZipFile.OpenRead(path);
        var body = ZipXml.Load(zip, "word/document.xml")?.Root?.Element(W + "body");
        if (body is null)
        {
            return (null, ZipXml.NotValid(path, "Word"));
        }

        var lines = new List<string>();
        AddBlocks(body, lines);
        return (string.Join("\n", lines), null);
    }

    private static void AddBlocks(XElement parent, List<string> lines)
    {
        foreach (var element in parent.Elements())
        {
            if (element.Name == W + "p")
            {
                lines.Add(ParagraphText(element));
            }
            else if (element.Name == W + "tbl")
            {
                foreach (var row in element.Elements(W + "tr"))
                {
                    var cells = row.Elements(W + "tc").Select(c => string.Join(" ", c.Descendants(W + "p").Select(ParagraphText)).Trim());
                    lines.Add(string.Join(" | ", cells));
                }
            }
            else
            {
                AddBlocks(element, lines);
            }
        }
    }

    private static string ParagraphText(XElement paragraph)
    {
        var text = new StringBuilder();
        foreach (var node in paragraph.Descendants())
        {
            if (node.Name == W + "t")
            {
                text.Append(node.Value);
            }
            else if (node.Name == W + "tab")
            {
                text.Append('\t');
            }
            else if (node.Name == W + "br" || node.Name == W + "cr")
            {
                text.Append('\n');
            }
        }
        return text.ToString();
    }
}
