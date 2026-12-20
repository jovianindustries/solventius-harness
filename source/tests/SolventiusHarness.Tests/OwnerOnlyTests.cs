using SolventiusHarness.Core;

namespace SolventiusHarness.Tests;

public sealed class OwnerOnlyTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "solv-owner-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }

    [Fact]
    public void A_new_folder_becomes_owner_only()
    {
        Assert.Null(OwnerOnly.RestrictFolder(_folder));

        Assert.True(OwnerOnly.IsOwnerOnlyFolder(_folder));
    }

    [Fact]
    public void An_existing_folder_and_its_files_become_owner_only()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "logs"));
        File.WriteAllText(Path.Combine(_folder, "settings.json"), "{}");
        Assert.False(OwnerOnly.IsOwnerOnlyFolder(_folder));

        Assert.Null(OwnerOnly.RestrictFolder(_folder));

        Assert.True(OwnerOnly.IsOwnerOnlyFolder(_folder));
        Assert.Equal("{}", File.ReadAllText(Path.Combine(_folder, "settings.json")));
    }

    [Fact]
    public void Restricting_twice_is_harmless()
    {
        OwnerOnly.RestrictFolder(_folder);

        Assert.Null(OwnerOnly.RestrictFolder(_folder));
        Assert.True(OwnerOnly.IsOwnerOnlyFolder(_folder));
    }

    [Fact]
    public void A_restricted_file_is_owner_only()
    {
        Directory.CreateDirectory(_folder);
        string file = Path.Combine(_folder, "secret.txt");
        File.WriteAllText(file, "x");

        OwnerOnly.Restrict(file);

        Assert.True(OwnerOnly.IsOwnerOnlyFile(file));
    }
}
