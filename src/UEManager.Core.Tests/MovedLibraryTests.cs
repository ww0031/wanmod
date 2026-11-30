using UEManager.Core.Games;
using UEManager.Core.Mods;
using UEManager.Core.Storage;

namespace UEManager.Core.Tests;

/// <summary>
/// The manager's copies of a game's mods can move to another folder, as onto the game's drive when the manager is on
/// another one. The test folder is one drive, so the move itself is tested here and the choice of the folder by drive
/// is not: on one drive there is nothing to move.
/// </summary>
public class MovedLibraryTests : IDisposable
{
    private readonly TestFolder folder = new();
    private readonly AppPaths paths;
    private readonly ModManager manager;
    private readonly GameInstall game;

    public MovedLibraryTests()
    {
        game = GameLocator.Resolve(TestFolder.Profile(), folder.Game(), GameStore.Manual)!;
        paths = new AppPaths(folder.Combine("Data"));
        manager = new ModManager(game, paths, _ => false);
    }

    public void Dispose() => folder.Dispose();

    private static string Big(char fill) => new(fill, (int)ModManager.LinkFromSize);

    private string Elsewhere => folder.Combine("Elsewhere");

    private string Deployed(string file) => Path.Combine(game.ModsPath, file);

    private string Library(ModRecord mod, string file) => Path.Combine(manager.LibraryFolderOf(mod), file);

    /// <summary>A mod with a big pak and a small one, named after the mod.</summary>
    private ModRecord Install(string name)
    {
        folder.File($@"Downloads\{name}\{name}_P.pak", Big('a'));
        folder.File($@"Downloads\{name}\{name}Small_P.pak", "small");
        using var preview = manager.Inspect(folder.Combine("Downloads", name));
        return manager.Install(preview, preview.Packages.ToList(), name, null);
    }

    /// <summary>
    /// Puts a copy of its own in a file's place: what the game holds when the manager's copies are on another drive.
    /// </summary>
    private static void Unlink(string path)
    {
        File.Copy(path, path + ".copy");
        File.Move(path + ".copy", path, overwrite: true);
    }

    [Fact]
    public void On_one_drive_there_is_nothing_to_move()
    {
        var mod = Install("Skin");

        Assert.Null(manager.LibraryFolderOnGameDrive);
        Assert.Equal(0, manager.MoveLibraryToGameDrive());
        Assert.Equal(paths.LibraryDir(game.Profile.Id), manager.LibraryFolder);
        Assert.True(File.Exists(Library(mod, "Skin_P.pak")));
    }

    [Fact]
    public void The_move_links_the_big_file_of_a_mod_that_is_on_and_copies_the_rest()
    {
        var skin = Install("Skin");
        Unlink(Deployed("Skin_P.pak"));
        var hat = Install("Hat");
        manager.SetEnabled(hat.Id, false);
        var before = manager.LibraryFolder;

        Assert.Equal(ModManager.LinkFromSize, manager.MoveLibrary(Elsewhere));

        Assert.Equal(Elsewhere, manager.LibraryFolder);
        Assert.StartsWith(Elsewhere, manager.LibraryFolderOf(skin));
        Assert.False(Directory.Exists(before));
        Assert.True(FileSystem.IsSameFile(Library(skin, "Skin_P.pak"), Deployed("Skin_P.pak")));
        Assert.Equal("small", File.ReadAllText(Library(skin, "SkinSmall_P.pak")));
        Assert.False(FileSystem.IsSameFile(Library(skin, "SkinSmall_P.pak"), Deployed("SkinSmall_P.pak")));
        Assert.Equal(Big('a'), File.ReadAllText(Library(hat, "Hat_P.pak")));
        Assert.Equal(ModIntegrity.Intact, ModManager.Integrity(skin));
        // The place is saved with the mod list.
        Assert.Equal(Elsewhere, new ModManager(game, paths, _ => false).LibraryFolder);
    }

    [Fact]
    public void Mods_are_turned_on_and_off_and_uninstalled_from_the_new_place()
    {
        var skin = Install("Skin");
        manager.MoveLibrary(Elsewhere);

        manager.SetEnabled(skin.Id, false);
        Assert.False(File.Exists(Deployed("Skin_P.pak")));
        manager.SetEnabled(skin.Id, true);
        Assert.True(FileSystem.IsSameFile(Library(skin, "Skin_P.pak"), Deployed("Skin_P.pak")));

        var hat = Install("Hat");
        Assert.StartsWith(Elsewhere, manager.LibraryFolderOf(hat));
        Assert.True(File.Exists(Library(hat, "Hat_P.pak")));

        manager.Uninstall(skin.Id);
        Assert.False(File.Exists(Deployed("Skin_P.pak")));
        Assert.False(Directory.Exists(manager.LibraryFolderOf(skin)));
    }

    [Fact]
    public void A_file_that_was_changed_in_the_game_is_copied_from_the_managers_copy()
    {
        var skin = Install("Skin");
        Unlink(Deployed("Skin_P.pak"));
        File.WriteAllText(Deployed("Skin_P.pak"), Big('b'));

        Assert.Equal(0, manager.MoveLibrary(Elsewhere));

        Assert.Equal(Big('a'), File.ReadAllText(Library(skin, "Skin_P.pak")));
        Assert.Equal(Big('b'), File.ReadAllText(Deployed("Skin_P.pak")));
    }

    [Fact]
    public void A_move_that_fails_changes_nothing()
    {
        var skin = Install("Skin");
        var hat = Install("Hat");
        var before = manager.LibraryFolder;
        // A file where the second mod's folder has to go.
        folder.File($@"Elsewhere\{hat.Id}", "in the way");

        Assert.ThrowsAny<IOException>(() => manager.MoveLibrary(Elsewhere));

        Assert.Equal(before, manager.LibraryFolder);
        Assert.Equal(before, new ModManager(game, paths, _ => false).LibraryFolder);
        Assert.False(Directory.Exists(Path.Combine(Elsewhere, skin.Id)));
        Assert.True(FileSystem.IsSameFile(Library(skin, "Skin_P.pak"), Deployed("Skin_P.pak")));
        Assert.Equal(Big('a'), File.ReadAllText(Library(hat, "Hat_P.pak")));
        manager.SetEnabled(hat.Id, false);
        manager.SetEnabled(hat.Id, true);
    }

    [Fact]
    public void The_copies_can_move_back_into_the_managers_data()
    {
        var skin = Install("Skin");
        var own = manager.LibraryFolder;
        manager.MoveLibrary(Elsewhere);

        manager.MoveLibrary(own);

        Assert.Equal(own, manager.LibraryFolder);
        Assert.Equal(own, new ModManager(game, paths, _ => false).LibraryFolder);
        Assert.False(Directory.Exists(Elsewhere));
        Assert.True(FileSystem.IsSameFile(Library(skin, "Skin_P.pak"), Deployed("Skin_P.pak")));
    }

    [Fact]
    public void Nothing_moves_while_the_game_runs()
    {
        var skin = Install("Skin");
        var running = new ModManager(game, paths, _ => true);

        Assert.Throws<ModException>(() => running.MoveLibrary(Elsewhere));

        Assert.False(Directory.Exists(Elsewhere));
        Assert.True(File.Exists(Library(skin, "Skin_P.pak")));
    }
}
