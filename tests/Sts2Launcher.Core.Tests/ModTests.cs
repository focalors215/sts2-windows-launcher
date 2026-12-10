using Sts2Launcher.Core.Mods;
using Sts2Launcher.Core.State;

namespace Sts2Launcher.Core.Tests;

public class ModManifestTests
{
    [Fact]
    public void ReadsAliasesAuthorsAndMixedDependencies()
    {
        var manifest = ModManifest.TryParse("""
            { "mod_id": "Foo", "display_name": "Foo Mod", "mod_version": "2.1",
              "author_list": [{"name": "A"}, "B"],
              "dependencies": ["BaseLib", {"id": "RitsuLib", "min_version": "1.2"}, "baselib"] }
            """);
        Assert.NotNull(manifest);
        Assert.Equal("Foo", manifest!.Id);
        Assert.Equal("Foo Mod", manifest.Name);
        Assert.Equal("2.1", manifest.Version);
        Assert.Equal("A, B", manifest.Author);
        Assert.Equal(2, manifest.Dependencies.Count);
        Assert.Equal("1.2", manifest.Dependencies[1].MinVersion);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"name\": \"no id\"}")]
    [InlineData("not json")]
    public void IgnoresNonManifests(string json)
    {
        Assert.Null(ModManifest.TryParse(json));
    }
}

public class ModLibraryTests
{
    private static (TempDir temp, ModLibrary library) NewLibrary()
    {
        var temp = new TempDir();
        return (temp, new ModLibrary(new LauncherPaths(temp.Sub("data"))));
    }

    [Fact]
    public void ImportsSeveralModsFromZipWithSubfolders()
    {
        var (temp, library) = NewLibrary();
        using var _ = temp;
        string src = temp.Sub("src");
        TestFiles.Mod(Path.Combine(src, "A"), "ModA");
        TestFiles.Mod(Path.Combine(src, "nested", "B"), "ModB");
        File.WriteAllText(Path.Combine(temp.Sub("src", "A", "assets"), "data.txt"), "asset");
        string zip = TestFiles.Zip(src, Path.Combine(temp.Path, "mods.zip"));

        var result = library.Import(zip, replaceExisting: false);

        Assert.Equal(new[] { "ModA", "ModB" }, result.Imported.Select(m => m.Id).Order().ToArray());
        Assert.Equal(new[] { "ModA", "ModB" }, library.List().Select(m => m.Id).ToArray());
        Assert.True(File.Exists(Path.Combine(library.Root, "ModA", "assets", "data.txt")));
        Assert.False(Directory.Exists(Path.Combine(library.Root, "ModA", "nested")));
    }

    [Fact]
    public void SplitsModsSharingOneFolderByFileName()
    {
        var (temp, library) = NewLibrary();
        using var _ = temp;
        string src = temp.Sub("src");
        TestFiles.Mod(src, "ModA");
        TestFiles.Mod(src, "ModB");
        File.WriteAllText(Path.Combine(src, "readme.txt"), "x");

        library.Import(src, replaceExisting: false);

        Assert.Equal(new[] { "ModA.dll", "ModA.json" }, Directory.GetFiles(Path.Combine(library.Root, "ModA")).Select(Path.GetFileName).Order().ToArray());
    }

    [Fact]
    public void SkipsExistingUnlessReplacing()
    {
        var (temp, library) = NewLibrary();
        using var _ = temp;
        string v1 = TestFiles.Mod(temp.Sub("v1"), "ModA", "1.0");
        string v2 = TestFiles.Mod(temp.Sub("v2"), "ModA", "2.0");
        library.Import(v1, false);

        var skipped = library.Import(v2, false);
        Assert.Single(skipped.SkippedExisting);
        Assert.Equal("1.0", library.Find("ModA")!.Manifest.Version);

        library.Import(v2, true);
        Assert.Equal("2.0", library.Find("ModA")!.Manifest.Version);
    }

    [Fact]
    public void ImportsFromOneSelectedFile()
    {
        var (temp, library) = NewLibrary();
        using var _ = temp;
        string src = TestFiles.Mod(temp.Sub("downloads"), "ModA");
        TestFiles.Mod(src, "Other");

        var result = library.Import(Path.Combine(src, "ModA.dll"), false);

        Assert.Equal("ModA", Assert.Single(result.Imported).Id);
    }

    [Fact]
    public void RejectsIdsThatAreNotFolderNames()
    {
        var (temp, library) = NewLibrary();
        using var _ = temp;
        string src = temp.Sub("src");
        File.WriteAllText(Path.Combine(src, "mod_manifest.json"), """{"id": "..\\evil", "has_dll": true}""");

        Assert.Throws<ModImportException>(() => library.Import(src, false));
        Assert.Empty(library.List());
    }

    [Fact]
    public void ReportsFoldersWithoutManifest()
    {
        var (temp, library) = NewLibrary();
        using var _ = temp;
        string src = temp.Sub("src");
        File.WriteAllText(Path.Combine(src, "Something.dll"), "x");

        Assert.Throws<ModImportException>(() => library.Import(src, false));
    }
}
