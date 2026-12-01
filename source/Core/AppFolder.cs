namespace SolventiusHarness.Core;

public static class AppFolder
{
    public const string ConfigFolder = ".solv";

    public static readonly string Current = Choose(AppContext.BaseDirectory, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string Choose(string exeFolder, string homeFolder)
    {
        if (CanWrite(exeFolder) || string.IsNullOrEmpty(homeFolder))
        {
            return exeFolder;
        }
        return homeFolder;
    }

    public static bool CanWrite(string folder)
    {
        try
        {
            string config = Path.Combine(folder, ConfigFolder);
            Directory.CreateDirectory(config);
            string probe = Path.Combine(config, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
