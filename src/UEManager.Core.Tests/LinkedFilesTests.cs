using UEManager.Core.Games;
using UEManager.Core.Mods;
using UEManager.Core.Storage;

namespace UEManager.Core.Tests;

/// <summary>
/// A big mod file is in the game as a hard link to the manager's copy, so it takes its space once. The test folder
/// holds the game and the manager's data on one drive, as linking needs.
/// </summary>
public class LinkedFilesTests : IDisposable
{
    private readonly TestFolder folder = new();
    private readonly ModManager manager;
    private readonly GameInstall game;

    public LinkedFilesTests()
    {
        game = GameLocator.Resolve(TestFolder.Profile(), folder.Game(), GameStore.Manual)!;
        manager = new ModManager(game, new AppPaths(folder.Combine("Data")), _ => false);
    }

    public void Dispose() => folder.Dispose();

    private static string Big(char fill) => new(fill, (int)ModManager.LinkFromSize);

    private string Deployed(string file) => Path.Combine(game.ModsPath, file);

    private string Library(ModRecord mod, string file) => Path.Combine(manager.LibraryFolderOf(mod), file);

    /// <summary>A skin with a big pak, a small one, and a big settings file next to them.</summary>
    private ModRecord Install(string name = "Skin")
    {
        folder.File($@"Downloads\{name}\Skin_P.pak", Big('a'));
        folder.File($@"Downloads\{name}\Small_P.pak", "small");
        folder.File($@"Downloads\{name}\Skin.json", Big(' '));
        using var preview = manager.Inspect(folder.Combine("Downloads", name));
        return manager.Install(preview, preview.Packages.ToList(), name, null);
    }

    /// <summary>Puts a copy of its own in a file's place, as a version of the manager that did not link left it.</summary>
    private static void Unlink(string path)
    {
        File.Copy(path, path + ".copy");
        File.Move(path + ".copy", path, overwrite: true);
    }

    [Fact]
    public void A_big_file_is_linked_and_a_small_one_or_a_settings_file_is_copied()
    {
        var mod = Install();

        Assert.True(FileSystem.IsSameFile(Library(mod, "Skin_P.pak"), Deployed("Skin_P.pak")));
        Assert.False(FileSystem.IsSameFile(Library(mod, "Small_P.pak"), Deployed("Small_P.pak")));
        Assert.True(mod.Files.Single(f => f.FileName == "Skin.json").IsSettingsFile);
        Assert.False(FileSystem.IsSameFile(Library(mod, "Skin.json"), Deployed("Skin.json")));
        Assert.Equal(ModIntegrity.Intact, ModManager.Integrity(mod));
    }

    [Fact]
    public void Turning_the_mod_off_takes_the_file_out_of_the_game_only()
    {
        var mod = Install();

        manager.SetEnabled(mod.Id, false);
        Assert.False(File.Exists(Deployed("Skin_P.pak")));
        Assert.Equal(Big('a'), File.ReadAllText(Library(mod, "Skin_P.pak")));

        manager.SetEnabled(mod.Id, true);
        Assert.True(FileSystem.IsSameFile(Library(mod, "Skin_P.pak"), Deployed("Skin_P.pak")));

        manager.Uninstall(mod.Id);
        Assert.False(File.Exists(Deployed("Skin_P.pak")));
        Assert.False(Directory.Exists(manager.LibraryFolderOf(mod)));
    }

    [Fact]
    public void A_linked_file_that_was_overwritten_in_the_game_can_be_kept_as_the_players_version()
    {
        var mod = Install();
        // Written into the file as it is, as Explorer does when a file is dropped over one of the same name: the
        // manager's copy is the same file, so it changes too.
        File.WriteAllText(Deployed("Skin_P.pak"), "the player's own pak");
        Assert.Throws<ChangedFilesException>(() => manager.SetEnabled(mod.Id, false));

        Assert.Equal(["Skin_P.pak"], manager.KeepChangedFiles(mod.Id));

        manager.SetEnabled(mod.Id, false);
        Assert.False(File.Exists(Deployed("Skin_P.pak")));
        manager.SetEnabled(mod.Id, true);
        Assert.Equal("the player's own pak", File.ReadAllText(Deployed("Skin_P.pak")));
        // A file the player changes is a copy from now on.
        Assert.False(FileSystem.IsSameFile(Library(mod, "Skin_P.pak"), Deployed("Skin_P.pak")));
    }

    [Fact]
    public void Freeing_space_links_the_files_that_were_copied_before()
    {
        var mod = Install();
        Unlink(Deployed("Skin_P.pak"));
        Assert.False(FileSystem.IsSameFile(Library(mod, "Skin_P.pak"), Deployed("Skin_P.pak")));

        Assert.Equal(ModManager.LinkFromSize, manager.FreeSpace());

        Assert.True(FileSystem.IsSameFile(Library(mod, "Skin_P.pak"), Deployed("Skin_P.pak")));
        Assert.False(FileSystem.IsSameFile(Library(mod, "Small_P.pak"), Deployed("Small_P.pak")));
        Assert.Equal(Big('a'), File.ReadAllText(Deployed("Skin_P.pak")));
        Assert.Equal(0, manager.FreeSpace());
    }

    [Fact]
    public void Freeing_space_leaves_a_file_that_was_changed_in_the_game()
    {
        var mod = Install();
        Unlink(Deployed("Skin_P.pak"));
        File.WriteAllText(Deployed("Skin_P.pak"), Big('b'));

        Assert.Equal(0, manager.FreeSpace());

        Assert.Equal(Big('b'), File.ReadAllText(Deployed("Skin_P.pak")));
        Assert.Equal(Big('a'), File.ReadAllText(Library(mod, "Skin_P.pak")));
    }
}
