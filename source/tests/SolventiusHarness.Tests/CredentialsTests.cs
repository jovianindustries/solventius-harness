using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

[CollectionDefinition(nameof(SecretsCollection), DisableParallelization = true)]
public class SecretsCollection;

[Collection(nameof(SecretsCollection))]
public class CredentialsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"solv-cred-{Guid.NewGuid():N}");
    private string FilePath => Path.Combine(_folder, ".solv", Credentials.FileName);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_not_overwritten()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{ not json");

        Assert.Throws<IOException>(() => Credentials.Save(FilePath, "gemini", "key-1"));

        Assert.Equal("{ not json", File.ReadAllText(FilePath));
    }

    [Fact]
    public void No_temp_or_lock_file_is_left_behind()
    {
        Credentials.Save(FilePath, "gemini", "key-1");

        Assert.Equal([Credentials.FileName], Directory.GetFiles(Path.GetDirectoryName(FilePath)!).Select(Path.GetFileName));
    }

    [Fact]
    public void Saved_key_is_read_back_ignoring_the_case_of_the_id()
    {
        Credentials.Save(FilePath, "Gemini", "key-1");

        Assert.Equal("key-1", Credentials.Read(FilePath, "gemini"));
    }

    [Fact]
    public void Missing_file_or_id_reads_as_null()
    {
        Assert.Null(Credentials.Read(FilePath, "gemini"));
        Credentials.Save(FilePath, "gemini", "key-1");
        Assert.Null(Credentials.Read(FilePath, "claude"));
        Assert.Null(Credentials.Read(FilePath, null));
    }

    [Fact]
    public void Saving_again_replaces_the_key_and_keeps_the_others()
    {
        Credentials.Save(FilePath, "gemini", "old");
        Credentials.Save(FilePath, "claude", "c");

        Credentials.Save(FilePath, "GEMINI", "new");

        Assert.Equal("new", Credentials.Read(FilePath, "gemini"));
        Assert.Equal("c", Credentials.Read(FilePath, "claude"));
        Assert.DoesNotContain("old", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Saving_null_removes_the_key()
    {
        Credentials.Save(FilePath, "gemini", "key-1");

        Credentials.Save(FilePath, "gemini", null);

        Assert.Null(Credentials.Read(FilePath, "gemini"));
    }

    [Fact]
    public void Broken_file_reads_as_empty()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{ not json");

        Assert.Null(Credentials.Read(FilePath, "gemini"));
    }

    [Fact]
    public void File_is_readable_only_by_the_user_on_unix()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes only");
        Credentials.Save(FilePath, "gemini", "key-1");

#pragma warning disable CA1416
        Assert.Equal(OwnerOnly.Mode, File.GetUnixFileMode(FilePath));
#pragma warning restore CA1416
    }

    [Fact]
    public void Key_with_a_plus_sign_is_written_as_it_is()
    {
        Credentials.Save(FilePath, "gemini", "abc+def/ghi=123");

        Assert.Contains("abc+def/ghi=123", File.ReadAllText(FilePath));
    }

    [Fact]
    public void Every_saved_key_is_hidden_after_registering_even_one_never_loaded()
    {
        string key = "old-key-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, $"{{\"removed-backend\":\"{key}\"}}");

        Credentials.RegisterSecrets(FilePath);

        Assert.DoesNotContain(key, Secrets.Hide(File.ReadAllText(FilePath)));
    }

    [Fact]
    public void File_is_hidden_and_can_be_saved_again_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only: Unix hides it by the leading dot");
        Credentials.Save(FilePath, "gemini", "key-1");

        Credentials.Save(FilePath, "gemini", "key-2");

        Assert.True(File.GetAttributes(FilePath).HasFlag(FileAttributes.Hidden));
        Assert.Equal("key-2", Credentials.Read(FilePath, "gemini"));
    }

    [Fact]
    public void File_name_starts_with_a_dot_and_has_no_extension()
    {
        Assert.Equal(".credentials", Credentials.FileName);
        Assert.EndsWith(Path.Combine(".solv", ".credentials"), Credentials.DefaultPath);
    }

    [Fact]
    public void No_temp_file_is_left_behind()
    {
        Credentials.Save(FilePath, "gemini", "key-1");

        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void File_is_owner_only_on_windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows ACL test");
        Credentials.Save(FilePath, "gemini", "key-1");

        Assert.True(OwnerOnly.IsOwnerOnlyFile(FilePath));
    }
}
