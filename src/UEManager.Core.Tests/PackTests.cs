using UEManager.Core.Games;
using UEManager.Core.Mods;
using UEManager.Core.Storage;

namespace UEManager.Core.Tests;

/// <summary>A pack that brings mods which are also installed on their own, as a weapon pack with a library mod.</summary>
public class PackTests : IDisposable
{
    private readonly TestFolder folder = new();
    private readonly ModManager manager;
    private readonly GameInstall game;

    public PackTests()
    {
        game = GameLocator.Resolve(TestFolder.Profile(), folder.Game(), GameStore.Manual)!;
        manager = new ModManager(game, new AppPaths(folder.Combine("Data")), _ => false);
    }

    public void Dispose() => folder.Dispose();

    private string Deployed(string pak) => Path.Combine(game.ModsPath, pak + "_P.pak");

    private InstallPreview Download(string name, params string[] paks)
    {
        foreach (var pak in paks)
            folder.File($@"Downloads\{name}\{pak}_P.pak", $"{pak} of {name}");
        return manager.Inspect(folder.Combine("Downloads", name));
    }

    private ModRecord Install(string name, params string[] paks)
    {
        using var preview = Download(name, paks);
        var parts = preview.Packages.ToList();
        return manager.Install(preview, parts, name, null, manager.Check(preview, parts).Replaces is not null);
    }

    private static readonly string[] Pack = ["Library", "Grip", "Blade", "Menu", "Wine"];

    [Fact]
    public void With_the_mods_it_brings_turned_off_the_pack_installs_as_a_mod_of_its_own()
    {
        var library = Install("Library", "Library");
        var grip = Install("Grip", "Grip");
        manager.SetEnabled(library.Id, false);
        manager.SetEnabled(grip.Id, false);

        using (var preview = Download("Pack", Pack))
        {
            var check = manager.Check(preview, preview.Packages.ToList());
            Assert.Empty(check.Problems);
            Assert.Null(check.Replaces);
        }
        Install("Pack", Pack);

        Assert.Equal(["Library", "Grip", "Pack"], manager.Mods.Select(m => m.Name));
        Assert.Equal("Library of Pack", File.ReadAllText(Deployed("Library")));
        // While the pack is on, a mod it brings stays off: both would be one file in the game.
        var refusal = Assert.Throws<ModException>(() => manager.SetEnabled(library.Id, true));
        Assert.Contains("\"Library\" uses the same files as \"Pack\"", refusal.Message);
    }

    [Fact]
    public void A_mod_the_pack_brings_that_is_still_on_is_named_and_turning_it_off_is_enough()
    {
        Install("Library", "Library");
        var grip = Install("Grip", "Grip");
        manager.SetEnabled(grip.Id, false);

        using var preview = Download("Pack", Pack);
        var check = manager.Check(preview, preview.Packages.ToList());

        Assert.Equal("\"Library\" uses the same files. Disable or uninstall it first.", Assert.Single(check.Problems).ToString());
    }

    [Fact]
    public void The_next_version_of_the_pack_updates_the_pack_and_not_a_mod_it_brings()
    {
        var library = Install("Library", "Library");
        manager.SetEnabled(library.Id, false);
        var grip = Install("Grip", "Grip");
        manager.SetEnabled(grip.Id, false);
        var pack = Install("Pack", Pack);

        using (var preview = Download("Pack 2", Pack))
        {
            var check = manager.Check(preview, preview.Packages.ToList());
            Assert.Empty(check.Problems);
            Assert.Equal(pack.Id, check.Replaces?.Id);
        }
        Install("Pack 2", Pack);

        Assert.Equal(["Library", "Grip", "Pack 2"], manager.Mods.Select(m => m.Name));
        Assert.Equal("Blade of Pack 2", File.ReadAllText(Deployed("Blade")));
    }

    /// <summary>A download of UE4SS Lua mods, each in its folder below ue4ss/Mods.</summary>
    private InstallPreview LuaDownload(string name, params string[] mods)
    {
        foreach (var mod in mods)
        {
            folder.File($@"Downloads\{name}\platform\steam\ue4ss\Mods\{mod}\Scripts\main.lua", $"-- {mod} of {name}");
            folder.File($@"Downloads\{name}\platform\steam\ue4ss\Mods\{mod}\enabled.txt", "");
        }
        return manager.Inspect(folder.Combine("Downloads", name));
    }

    [Fact]
    public void Lua_mods_that_a_pack_brings_only_have_to_be_off_too()
    {
        File.WriteAllText(Path.Combine(game.BinariesPath, "dwmapi.dll"), "proxy");
        folder.File(Path.Combine(game.BinariesPath, "ue4ss", "UE4SS.dll"), "runtime");
        foreach (var mod in new[] { "SharedExecutions", "OneHandGrip" })
        {
            using var single = LuaDownload(mod, mod);
            manager.SetEnabled(manager.Install(single, single.Packages.ToList(), mod, null).Id, false);
        }

        using var preview = LuaDownload("Pack", "SharedExecutions", "OneHandGrip", "SuperBlade", "WindmillF", "Menu", "Wine");
        var parts = preview.Packages.ToList();
        Assert.Equal(6, parts.Count);
        Assert.Empty(manager.Check(preview, parts).Problems);
        manager.Install(preview, parts, "Pack", null);

        Assert.Equal(["SharedExecutions", "OneHandGrip", "Pack"], manager.Mods.Select(m => m.Name));
        Assert.Equal("-- SharedExecutions of Pack",
            File.ReadAllText(Path.Combine(Ue4ssRuntime.Detect(game).ModsPath, "SharedExecutions", "Scripts", "main.lua")));
    }
}
