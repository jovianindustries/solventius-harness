using System.IO.Compression;
using System.Text;

using SolventiusHarness.Documents;

using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace SolventiusHarness.Tests;

public sealed class DocumentReadersTests : IDisposable
{
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    private const string S = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
    private const string R = "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
    private const string Rels = "xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"";
    private const string Odf = "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\"";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "solv-docs-" + Guid.NewGuid().ToString("N"));

    public DocumentReadersTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    private string WriteBytes(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string WriteZip(string name, params (string Entry, string Content)[] entries)
    {
        var path = Path.Combine(_dir, name);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (entry, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return path;
    }

    private string WriteXlsx(string name, string sheet1, string? sheet2 = null, string sharedStrings = "", string styles = "", string workbookPr = "")
    {
        var sheets = $"<sheet name=\"First\" sheetId=\"1\" r:id=\"rId1\"/>{(sheet2 is null ? "" : "<sheet name=\"Second\" sheetId=\"2\" r:id=\"rId2\"/>")}";
        var entries = new List<(string, string)>
        {
            ("xl/workbook.xml", $"<workbook {S} {R}>{workbookPr}<sheets>{sheets}</sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", $"<Relationships {Rels}><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Target=\"/xl/worksheets/sheet2.xml\"/></Relationships>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet {S}><sheetData>{sheet1}</sheetData></worksheet>"),
            ("xl/sharedStrings.xml", $"<sst {S}>{sharedStrings}</sst>"),
            ("xl/styles.xml", $"<styleSheet {S}>{styles}</styleSheet>"),
        };
        if (sheet2 is not null)
        {
            entries.Add(("xl/worksheets/sheet2.xml", $"<worksheet {S}><sheetData>{sheet2}</sheetData></worksheet>"));
        }
        return WriteZip(name, [.. entries]);
    }

    private string WriteOdf(string name, string body) =>
        WriteZip(name, ("content.xml", $"<office:document-content {Odf}><office:body>{body}</office:body></office:document-content>"));

    private string WritePdf(string name, params string[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            if (text.Length > 0)
            {
                page.AddText(text, 12, new PdfPoint(25, 700), font);
            }
        }
        return WriteBytes(name, builder.Build());
    }

    [Fact]
    public void Plain_text_reads_utf16_with_a_bom_and_keeps_latin1_with_replacement_characters()
    {
        var utf16 = WriteBytes("u.txt", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("ăș\r\nok\r\n")]);
        var latin = WriteBytes("l.txt", [0x41, 0xE9, 0x42]);

        Assert.Equal(("ăș\nok", null), DocumentReaders.Read(utf16));
        Assert.Equal(("A�B", null), DocumentReaders.Read(latin));
    }

    [Fact]
    public void Plain_text_refuses_binary_and_turns_lone_carriage_returns_into_new_lines()
    {
        var binary = WriteBytes("a.bin", [0x41, 0x00, 0x42]);
        var mac = WriteBytes("m.txt", "a\rb\n\n"u8.ToArray());

        Assert.Equal("a.bin is not a text file", DocumentReaders.Read(binary).Error);
        Assert.Equal(("a\nb\n", null), DocumentReaders.Read(mac));
    }

    [Fact]
    public void Missing_files_and_broken_documents_give_errors()
    {
        var notZip = WriteBytes("a.docx", "hello"u8.ToArray());
        var brokenZip = WriteBytes("b.xlsx", "PK garbage"u8.ToArray());
        var notPdf = WriteBytes("c.pdf", "hello"u8.ToArray());

        Assert.Equal("x.pdf not found", DocumentReaders.Read(Path.Combine(_dir, "x.pdf")).Error);
        Assert.Equal("a.docx is not a valid Word file", DocumentReaders.Read(notZip).Error);
        Assert.StartsWith("b.xlsx could not be read as a document:", DocumentReaders.Read(brokenZip).Error);
        Assert.Equal("c.pdf is not a valid PDF file", DocumentReaders.Read(notPdf).Error);
    }

    [Fact]
    public void Docx_gives_one_line_per_paragraph_with_tabs_breaks_and_table_rows()
    {
        var path = WriteZip("a.docx", ("word/document.xml", $"""
            <w:document {W}><w:body>
              <w:p><w:r><w:t>Hello </w:t></w:r><w:r><w:t>world</w:t><w:tab/><w:t>x</w:t></w:r></w:p>
              <w:p><w:r><w:t>one</w:t><w:br/><w:t>two</w:t><w:delText>gone</w:delText></w:r></w:p>
              <w:tbl><w:tr><w:tc><w:p><w:r><w:t>a</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>b</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
              <w:sdt><w:sdtContent><w:p><w:r><w:t>inside</w:t></w:r></w:p></w:sdtContent></w:sdt>
            </w:body></w:document>
            """));

        Assert.Equal(("Hello world\tx\none\ntwo\na | b\ninside", null), DocumentReaders.Read(path));
    }

    [Fact]
    public void Docx_without_a_document_part_is_not_valid()
    {
        var path = WriteZip("a.docx", ("other.xml", "<x/>"));

        Assert.Equal("a.docx is not a valid Word file", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void Xlsx_reads_strings_numbers_booleans_dates_and_keeps_column_gaps()
    {
        var path = WriteXlsx("a.xlsx",
            """
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="C1" t="inlineStr"><is><t>inline</t></is></c></row>
            <row r="2"><c r="A2"><v>3.5</v></c><c r="B2" t="b"><v>1</v></c><c r="C2" s="1"><v>45000</v></c><c r="D2" s="2"><v>45000.5</v></c></row>
            <row r="3"><c r="A3" t="str"><v>formula</v></c><c r="B3" s="0"><v>45000</v></c></row>
            <row r="4"><c r="A4" t="s"/></row>
            """,
            sheet2: """<row r="1"><c r="B1" t="s"><v>1</v></c></row>""",
            sharedStrings: "<si><t>Name</t></si><si><r><t>rich </t></r><r><t>text</t></r><rPh><t>skip</t></rPh></si>",
            styles: """<numFmts><numFmt numFmtId="164" formatCode="dd/mm/yyyy hh:mm"/></numFmts><cellXfs><xf numFmtId="0"/><xf numFmtId="14"/><xf numFmtId="164"/></cellXfs>""");

        var expected = "--- sheet: First ---\nName\t\tinline\n3.5\tTRUE\t2023-03-15\t2023-03-15 12:00:00\nformula\t45000\n--- sheet: Second ---\n\trich text";
        Assert.Equal((expected, null), DocumentReaders.Read(path));
    }

    [Fact]
    public void Xlsx_uses_the_1904_date_system_when_the_workbook_says_so()
    {
        var path = WriteXlsx("a.xlsx", """<row r="1"><c r="A1" s="1"><v>0</v></c></row>""",
            styles: """<cellXfs><xf numFmtId="0"/><xf numFmtId="14"/></cellXfs>""",
            workbookPr: """<workbookPr date1904="1"/>""");

        Assert.Equal(("--- sheet: First ---\n1904-01-01", null), DocumentReaders.Read(path));
    }

    [Fact]
    public void Xlsx_stops_after_the_row_cap_with_a_note()
    {
        var rows = string.Concat(Enumerable.Range(1, XlsxReader.MaxRows + 5).Select(i => $"<row r=\"{i}\"><c r=\"A{i}\"><v>{i}</v></c></row>"));
        var path = WriteXlsx("a.xlsx", rows);

        var lines = DocumentReaders.Read(path).Text!.Split('\n');

        Assert.Equal(XlsxReader.MaxRows + 2, lines.Length);
        Assert.Equal(XlsxReader.MaxRows.ToString(), lines[^2]);
        Assert.Equal($"[sheet has more rows; showing the first {XlsxReader.MaxRows}]", lines[^1]);
    }

    [Theory]
    [InlineData("yyyy-mm-dd", true)]
    [InlineData("h:mm AM/PM", true)]
    [InlineData("[$-409]d-mmm", true)]
    [InlineData("General", false)]
    [InlineData("#,##0.00", false)]
    [InlineData("0 \"days\"", false)]
    [InlineData("[Red]-0.00", false)]
    public void Xlsx_detects_date_formats(string formatCode, bool isDate)
    {
        Assert.Equal(isDate, XlsxReader.IsDateFormat(formatCode));
    }

    [Fact]
    public void Odt_reads_headings_paragraphs_spaces_tabs_and_tables()
    {
        var path = WriteOdf("a.odt", """
            <office:text>
              <text:h>Title</text:h>
              <text:p>a<text:s text:c="3"/>b<text:tab/>c<text:line-break/>d<text:span> e</text:span><office:annotation><text:p>note</text:p></office:annotation></text:p>
              <text:list><text:list-item><text:p>item</text:p></text:list-item></text:list>
              <table:table><table:table-row><table:table-cell><text:p>x</text:p></table:table-cell><table:table-cell><text:p>y</text:p></table:table-cell></table:table-row></table:table>
            </office:text>
            """);

        Assert.Equal(("Title\na   b\tc\nd e\nitem\nx | y", null), DocumentReaders.Read(path));
    }

    [Fact]
    public void Ods_caps_the_cells_of_a_row_made_of_many_repeated_cells()
    {
        var cells = string.Concat(Enumerable.Repeat("<table:table-cell table:number-columns-repeated=\"1000\"><text:p>x</text:p></table:table-cell>", 100));
        var path = WriteOdf("big.ods", $"""
            <office:spreadsheet>
              <table:table table:name="Data">
                <table:table-row>{cells}</table:table-row>
              </table:table>
            </office:spreadsheet>
            """);

        var (text, error) = DocumentReaders.Read(path);

        Assert.Null(error);
        Assert.Equal(XlsxReader.MaxColumns, text!.Split('\n')[1].Split('\t').Length);
    }

    [Fact]
    public void Ods_expands_repeats_and_drops_trailing_empty_cells_and_rows()
    {
        var path = WriteOdf("a.ods", """
            <office:spreadsheet>
              <table:table table:name="Data">
                <table:table-row>
                  <table:table-cell><text:p>a</text:p></table:table-cell>
                  <table:table-cell table:number-columns-repeated="2"/>
                  <table:table-cell table:number-columns-repeated="2" office:value-type="float" office:value="7"><text:p>7</text:p></table:table-cell>
                  <table:table-cell table:number-columns-repeated="16378"/>
                </table:table-row>
                <table:table-row table:number-rows-repeated="2"><table:table-cell office:value-type="date" office:date-value="2024-05-01"/></table:table-row>
                <table:table-row table:number-rows-repeated="1048570"><table:table-cell table:number-columns-repeated="16384"/></table:table-row>
              </table:table>
            </office:spreadsheet>
            """);

        Assert.Equal(("--- sheet: Data ---\na\t\t\t7\t7\n2024-05-01\n2024-05-01", null), DocumentReaders.Read(path));
    }

    [Fact]
    public void Odf_without_text_or_spreadsheet_body_is_not_valid()
    {
        var path = WriteOdf("a.odt", "<office:presentation/>");

        Assert.Equal("a.odt is not a valid OpenDocument text or spreadsheet file", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void Pdf_gives_the_text_of_every_page_with_page_markers()
    {
        var path = WritePdf("a.pdf", "First page", "", "Third page");

        Assert.Equal(("--- page 1 ---\nFirst page\n--- page 2 ---\n\n--- page 3 ---\nThird page", null), DocumentReaders.Read(path));
    }

    [Fact]
    public void Pdf_without_any_text_says_so()
    {
        var path = WritePdf("scan.pdf", "");

        Assert.Equal("no text found in scan.pdf (scanned PDF? OCR is not supported)", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void Broken_pdf_gives_an_error_instead_of_throwing()
    {
        var path = WriteBytes("a.pdf", "%PDF-1.7\ngarbage"u8.ToArray());

        Assert.StartsWith("a.pdf could not be read as a document:", DocumentReaders.Read(path).Error);
    }

    private string WriteSized(string name, long bytes)
    {
        var path = Path.Combine(_dir, name);
        using var stream = File.Create(path);
        stream.SetLength(bytes);
        return path;
    }

    [Fact]
    public void A_text_file_over_50_mb_is_refused()
    {
        var path = WriteSized("big.txt", DocumentReaders.MaxTextBytes + 1);

        Assert.Equal("big.txt is larger than 50 MB", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void A_document_over_50_mb_is_not_refused_for_its_size()
    {
        var path = WriteSized("big.pdf", DocumentReaders.MaxTextBytes + 1);

        Assert.DoesNotContain("larger than", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void A_document_over_200_mb_is_refused()
    {
        var path = WriteSized("huge.docx", DocumentReaders.MaxDocumentBytes + 1);

        Assert.Equal("huge.docx is larger than 200 MB", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void A_deeply_nested_docx_gives_an_error_instead_of_a_crash()
    {
        const int depth = 100_000;
        var xml = new StringBuilder($"<w:document {W}><w:body>");
        xml.Insert(xml.Length, "<w:sdt>", depth).Append("<w:p><w:r><w:t>x</w:t></w:r></w:p>").Insert(xml.Length, "</w:sdt>", depth);
        xml.Append("</w:body></w:document>");
        var path = WriteZip("deep.docx", ("word/document.xml", xml.ToString()));

        var (text, error) = DocumentReaders.Read(path);

        Assert.Null(text);
        Assert.Contains("nested deeper than", error);
    }

    [Fact]
    public void A_deeply_nested_odt_gives_an_error_instead_of_a_crash()
    {
        const int depth = 100_000;
        var body = new StringBuilder("<office:text><text:p>");
        body.Insert(body.Length, "<text:span>", depth).Append('x').Insert(body.Length, "</text:span>", depth).Append("</text:p></office:text>");
        var path = WriteOdf("deep.odt", body.ToString());

        Assert.Contains("nested deeper than", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void An_entry_that_unpacks_too_large_is_refused()
    {
        var big = new string('a', (int)ZipXml.MaxEntryBytes);
        var path = WriteXlsx("bomb.xlsx", "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row>", sharedStrings: $"<si><t>{big}</t></si>");

        Assert.True(new FileInfo(path).Length < 1024 * 1024);
        Assert.Contains("unpacks to more than", DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void A_doctype_is_refused()
    {
        var path = WriteZip("dtd.docx", ("word/document.xml", $"<!DOCTYPE d [<!ENTITY a \"aaaa\">]><w:document {W}><w:body><w:p><w:r><w:t>&a;</w:t></w:r></w:p></w:body></w:document>"));

        Assert.NotNull(DocumentReaders.Read(path).Error);
    }

    [Fact]
    public void A_cell_past_the_last_excel_column_does_not_fill_the_row()
    {
        var path = WriteXlsx("wide.xlsx", "<row r=\"1\"><c r=\"AAAAAA1\" t=\"inlineStr\"><is><t>x</t></is></c></row>");

        var (text, error) = DocumentReaders.Read(path);

        Assert.Null(error);
        Assert.True(text!.Length < 100, $"row has {text.Length} chars");
    }

    [Fact]
    public void Xlsx_with_nan_date_bad_numFmtId_duplicate_rels_and_relative_target_reads_cleanly()
    {
        var path = WriteZip("edge.xlsx",
            ("xl/workbook.xml", $"<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"S1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"./worksheets\\sheet1.xml\"/><Relationship Id=\"rId1\" Target=\"worksheets/dup.xml\"/></Relationships>"),
            ("xl/styles.xml", "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><numFmts><numFmt numFmtId=\"bad\" formatCode=\"yyyy-mm-dd\"/></numFmts><cellXfs><xf numFmtId=\"14\"/><xf numFmtId=\"nope\"/></cellXfs></styleSheet>"),
            ("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"b1\" t=\"inlineStr\"><is><t>second</t></is></c><c r=\"a1\" s=\"0\"><v>NaN</v></c></row></sheetData></worksheet>"));

        var (text, error) = DocumentReaders.Read(path);

        Assert.Null(error);
        Assert.Contains("NaN\tsecond", text);
    }

    [Fact]
    public void Xlsx_shared_string_amplification_is_capped()
    {
        string big = new('a', 50_000);
        var rows = new System.Text.StringBuilder();
        for (int i = 1; i <= 250; i++)
        {
            rows.Append($"<row r=\"{i}\"><c r=\"A{i}\" t=\"s\"><v>0</v></c></row>");
        }
        var path = WriteZip("big.xlsx",
            ("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"S1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
            ("xl/sharedStrings.xml", $"<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>{big}</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", $"<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>{rows}</sheetData></worksheet>"));

        var (text, error) = DocumentReaders.Read(path);

        Assert.Null(error);
        Assert.Contains("[workbook is too large;", text);
        Assert.True(text!.Length <= XlsxReader.MaxWorkbookChars + 500);
    }

    [Fact]
    public void Ods_large_empty_column_repeat_does_not_overflow()
    {
        var path = WriteZip("overflow.ods",
            ("content.xml",
                "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\">" +
                "<office:body><office:spreadsheet><table:table table:name=\"S\"><table:table-row>" +
                "<table:table-cell table:number-columns-repeated=\"2000000000\"/>" +
                "<table:table-cell table:number-columns-repeated=\"2000000000\"/>" +
                "<table:table-cell><text:p>ok</text:p></table:table-cell>" +
                "</table:table-row></table:table></office:spreadsheet></office:body></office:document-content>"));

        var (text, error) = DocumentReaders.Read(path);

        Assert.Null(error);
        Assert.Contains("ok", text);
    }
}
