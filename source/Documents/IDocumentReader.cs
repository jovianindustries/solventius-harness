namespace SolventiusHarness.Documents;

public interface IDocumentReader
{
    bool CanRead(string extension);

    (string? Text, string? Error) Read(string path);
}
