using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using UEManager.Core;
using UEManager.Core.Games;
using UEManager.Core.Mods;
using UEManager.Core.Storage;
using UEManager.Core.Updates;
using UEManager.UI.Services;

namespace UEManager.UI.ViewModels;

/// <param name="ActionText">A button in the toast, such as "Show log"; null for none.</param>
public sealed record ToastMessage(string Text, bool IsError, string? ActionText = null)
{
    public string Tone => IsError ? "bad" : "good";
}

/// <summary>A save backup in Settings: its file, and when it was made and how big it is.</summary>
public sealed record SaveBackupItem(string Path, string Text);

public sealed partial class MainViewModel : LocalizedObservableObject
{
    private readonly AppPaths paths;
    private readonly AppSettings settings;
    private readonly DispatcherTimer toastTimer = new();
    private Action? toastAction;

    /// <summary>Looks every few seconds whether the game runs, to read UE4SS's log once it closed.</summary>
    private readonly DispatcherTimer gameWatch = new() { Interval = TimeSpan.FromSeconds(5) };
    private DateTime? gameRunningSince;
    private bool watching;

    /// <summary>
    /// The app's only connection: the UE4SS manifest and the update check at start, the openmods
    /// lists and covers when the openmods page opens, and the downloads the user starts.
    /// </summary>
    private static readonly HttpClient Http = CreateHttpClient();
    private ModManager? manager;
    private Ue4ssRuntime? ue4ss;
    private string? installedUe4ssVersion;
    private Ue4ssRelease? latestUe4ss;

    /// <summary>A test copy of the UE4SS manifest given on the command line; null reads the game profile's copies.</summary>
    private readonly string? ue4ssManifestUrl;

    /// <summary>
    /// Where the UE4SS manifest is read, in order: a test copy given on the command line, else the game profile's
    /// copies; an Unreal game without its own reads Phantom Blade Zero's, which lists the games UE4SS knows.
    /// </summary>
    private IReadOnlyList<string> Ue4ssManifestUrls =>
        ue4ssManifestUrl is not null ? [ue4ssManifestUrl]
        : Profile.Ue4ssManifestUrls.Count > 0 || Profile.Generic ? Profile.Ue4ssManifestUrls
        : GameLibrary.BuiltIn.FirstOrDefault(p => p.Id == ArtGameId)?.Ue4ssManifestUrls ?? [];

    /// <summary>
    /// The installed UE4SS files that differ from every official build; empty for an official build, null while
    /// unknown: no manifest list yet, or no UE4SS.
    /// </summary>
    private IReadOnlyList<string>? unofficialUe4ssFiles;

    /// <summary>The build before a game update the player has not confirmed yet; null when there is none.</summary>
    private string? previousBuild;

    /// <param name="catalogUrl">Another openmods games list, such as a test copy; used only while the catalog is switched on.</param>
    /// <param name="updateUrl">Another release list for the update check, such as a test copy.</param>
    /// <param name="ue4ssManifestUrl">Another UE4SS manifest, such as a test copy.</param>
    public MainViewModel(GameProfile profile, AppPaths paths, ArtSet art, string? catalogUrl = null, string? updateUrl = null,
        string? ue4ssManifestUrl = null)
    {
        Profile = profile;
        this.paths = paths;
        this.ue4ssManifestUrl = ue4ssManifestUrl;
        Art = art;
        settings = AppSettings.Load(paths);
        CreateCatalog(catalogUrl);
        // Releases keep Phantom Blade Zero's file name, which every earlier version looks for.
        Update = new AppUpdateViewModel(this, Http, paths, updateUrl is null ? AppInfo.LatestReleaseUrls : [updateUrl],
            $"{AppInfo.ReleaseFilePrefix}_{ArtGameId}_");
        Ue4ssLogPanel = new Ue4ssLogViewModel(this);
        ModsView = CollectionViewSource.GetDefaultView(Mods);
        ModsView.Filter = item => item is ModItemViewModel mod && mod.Matches(SearchText) && ModTags.Has(mod.Record, SelectedTag)
            && StateFilter switch
            {
                ModStateFilter.Enabled => mod.Enabled,
                ModStateFilter.Disabled => !mod.Enabled,
                _ => true,
            };
        stateFilter = Enum.TryParse<ModStateFilter>(settings.ModsState, out var state) ? state : ModStateFilter.All;
        sortField = Enum.TryParse<ModSortField>(settings.ModsSort, out var field) ? field : ModSortField.Name;
        sortDescending = settings.ModsSortDescending;
        ApplySort();
        toastTimer.Tick += (_, _) => DismissToast();
        gameWatch.Tick += async (_, _) => await WatchGameAsync();
    }

    /// <summary>
    /// One look at the game: when it ran and runs no more, however it was started, UE4SS's log of that game start
    /// is read, and errors that name a mod the manager installed are reported, with the way to the log.
    /// </summary>
    private async Task WatchGameAsync()
    {
        if (watching || Game is not { } game)
            return;
        watching = true;
        try
        {
            var running = await Task.Run(() => GameProcess.IsRunning(game));
            if (running)
                gameRunningSince ??= DateTime.Now;
            else if (gameRunningSince is { } since)
            {
                gameRunningSince = null;
                await ReportUe4ssErrorsAsync(game, since);
            }
        }
        finally
        {
            watching = false;
        }
    }

    private async Task ReportUe4ssErrorsAsync(GameInstall game, DateTime since)
    {
        if (await ReadUe4ssErrorsAsync(game) is not { } read)
            return;
        var (log, named) = read;
        // A log older than this game start comes from another one: UE4SS did not run this time.
        if (log.WrittenAt < since.AddMinutes(-1) || named.Count == 0)
            return;
        var mods = string.Join(", ", manager!.Mods.Where(m => Ue4ssFolders(m).Any(named.Contains)).Select(m => m.Name));
        Log.Info($"After the game closed, UE4SS's log names these mods in errors: {mods}.");
        ShowToast(L.F($"The game closed, and UE4SS reported errors in these mods: {mods}."), isError: true,
            L.T("Show log"), () =>
            {
                Ue4ssLogPanel.Tab = Ue4ssLogSource.Mod;
                SelectedPage = "Ue4ss";
            });
        if (SelectedPage == "Ue4ss")
            await RefreshUe4ssLogAsync();
    }

    /// <summary>
    /// The UE4SS mod folders that errors named in UE4SS's log of the last game start, and when UE4SS last wrote
    /// that log; null before the log was read, or without one.
    /// </summary>
    private (IReadOnlySet<string> Folders, DateTime WrittenAt)? ue4ssErrors;

    /// <summary>
    /// Reads UE4SS's log for errors that name a UE4SS mod the manager installed, and marks those mods in the list.
    /// UE4SS's own mods, such as BPModLoaderMod, are not ours to mark.
    /// </summary>
    /// <returns>The log and the folders its errors name; null without a log, or when it could not be read.</returns>
    private async Task<(Ue4ssLog Log, IReadOnlySet<string> Named)?> ReadUe4ssErrorsAsync(GameInstall game)
    {
        if (manager is null || Ue4ssRuntime.Detect(game) is not { Installed: true } runtime)
            return null;
        var folders = manager.Mods.SelectMany(Ue4ssFolders).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Count == 0)
            return null;
        Ue4ssLog? log;
        IReadOnlySet<string> named;
        try
        {
            (log, named) = await Task.Run(() =>
            {
                var read = Ue4ssLog.Read(runtime.LogPath, runtime.ModFolders());
                return (read, (IReadOnlySet<string>)(read?.ModsNamedInErrors(folders) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"UE4SS.log could not be read for the mods' errors: {ex.Message}");
            return null;
        }
        // Another game was chosen meanwhile.
        if (Game != game)
            return null;
        var marked = ue4ssErrors is { Folders.Count: > 0 };
        // Without a log, as after Clear on the UE4SS page, no mod is marked.
        ue4ssErrors = log is null ? null : (named, log.WrittenAt);
        if (marked || named.Count > 0)
            RefreshMods();
        return log is null ? null : (log, named);
    }

    /// <summary>The folders a mod placed in UE4SS's Mods folder; none for a pak mod. The shared folder is UE4SS's.</summary>
    private static IEnumerable<string> Ue4ssFolders(ModRecord mod) => mod.Files
        .Where(f => f.Target == DeployTarget.Ue4ssMods && !f.IsShared)
        .Select(f => f.FileName.Split('/')[0])
        .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether UE4SS reported errors in this enabled mod at the last game start. A mod installed or updated after
    /// that start is not marked: the errors came from what it replaced.
    /// </summary>
    internal bool HadUe4ssErrors(ModRecord mod) =>
        mod.Enabled && ue4ssErrors is { } errors && mod.InstalledAt.LocalDateTime <= errors.WrittenAt
        && Ue4ssFolders(mod).Any(errors.Folders.Contains);

    /// <summary>The UE4SS page, with the Mods tab of the log searched for the mod's folder, so its errors show with its other lines.</summary>
    internal void ShowUe4ssErrors(ModRecord mod)
    {
        Ue4ssLogPanel.SearchText = Ue4ssFolders(mod).FirstOrDefault(folder => ue4ssErrors?.Folders.Contains(folder) == true) ?? "";
        Ue4ssLogPanel.OnlyProblems = false;
        Ue4ssLogPanel.Tab = Ue4ssLogSource.Mod;
        SelectedPage = "Ue4ss";
    }

    // Hooks for the catalog, implemented in Catalog\MainViewModel.Catalog.cs. While the catalog is
    // switched off (AppInfo.IsCatalogOn), there is no catalog view model, so they do nothing.
    partial void CreateCatalog(string? catalogUrl);

    /// <summary>The installed mods or UE4SS changed.</summary>
    partial void OnModsChanged();

    public GameProfile Profile { get; private set; }

    public string GameDisplayName => CurrentGame is { } game ? NameOf(game)
        : hasLibrary ? L.T("No game chosen")
        : L.T(Profile.DisplayName);

    /// <summary>The profile's line on Home; a game without one shows Phantom Blade Zero's, which says what the manager does.</summary>
    public string GameTagline => L.T(Profile.Tagline ?? GameLibrary.BuiltIn.FirstOrDefault(p => p.Id == ArtGameId)?.Tagline ?? "");

    public IReadOnlyList<LanguageOption> Languages => L.Current.Languages;

    public string SelectedLanguage
    {
        get => L.Current.Language;
        set
        {
            if (value == L.Current.Language || Languages.All(language => language.Code != value))
                return;
            settings.Language = value;
            L.Current.SetLanguage(value);
            SaveSettings();
            _ = LoadLocalNamesAsync();
        }
    }

    protected override void RefreshLanguage()
    {
        DismissToast();
        OnModsChanged();
        ModsView.Refresh();
        RefreshTagFilters();
        base.RefreshLanguage();
    }

    public ArtSet Art { get; }

    public IReadOnlyList<LicenseNotice> Licenses { get; } = LicenseNotices.Load();

    /// <summary>The app's own license (GPL-3.0) and its additional terms.</summary>
    public IReadOnlyList<LicenseNotice> OwnLicenses { get; } = LicenseNotices.LoadOwn();

    /// <summary>The version check at start, and the update window.</summary>
    public AppUpdateViewModel Update { get; }

    /// <summary>The UE4SS log on the UE4SS page.</summary>
    public Ue4ssLogViewModel Ue4ssLogPanel { get; }

    [ObservableProperty]
    private GameInstall? game;

    [ObservableProperty]
    private string selectedPage = "Games";

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string busyText = "";

    [ObservableProperty]
    private bool isDragOver;

    [ObservableProperty]
    private ToastMessage? toast;

    [ObservableProperty]
    private InstallDialogViewModel? installDialog;

    [ObservableProperty]
    private Ue4ssGuideViewModel? ue4ssGuide;

    [ObservableProperty]
    private ConfirmViewModel? confirm;

    [ObservableProperty]
    private HelpReportViewModel? helpDialog;

    [ObservableProperty]
    private SettingsEditorViewModel? settingsEditor;

    [ObservableProperty]
    private ModDetailsViewModel? modDetails;

    [ObservableProperty]
    private ModSetsViewModel? modSets;

    [ObservableProperty]
    private ResetModdingViewModel? resetDialog;

    [ObservableProperty]
    private string searchText = "";

    /// <summary>The tag whose mods the list shows; null for all mods.</summary>
    [ObservableProperty]
    private string? selectedTag;

    /// <summary>The buttons above the list: all mods, then each tag of the player's own mods. None without a tag.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTagFilters))]
    private IReadOnlyList<TagFilterItem> tagFilters = [];

    public bool HasTagFilters => TagFilters.Count > 0;

    /// <summary>The mods the list shows by their state; the choice stays after a restart.</summary>
    [ObservableProperty]
    private ModStateFilter stateFilter;

    /// <summary>The buttons All, Enabled and Disabled above the list, each with its count.</summary>
    [ObservableProperty]
    private IReadOnlyList<TagFilterItem> stateFilters = [];

    /// <summary>The row of filter buttons shows once there is a mod in the list.</summary>
    public bool HasFilterRow => Mods.Count > 0;

    [ObservableProperty]
    private int unmanagedCount;

    public ObservableCollection<ModItemViewModel> Mods { get; } = [];

    public ICollectionView ModsView { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameSortGlyph), nameof(InstalledSortGlyph), nameof(StatusSortGlyph), nameof(TypeSortGlyph), nameof(IntegritySortGlyph),
        nameof(GroupByTag))]
    private ModSortField sortField;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameSortGlyph), nameof(InstalledSortGlyph), nameof(StatusSortGlyph), nameof(TypeSortGlyph), nameof(IntegritySortGlyph))]
    private bool sortDescending;

    /// <summary>The glyph next to each sortable column header.</summary>
    public string NameSortGlyph => SortGlyph(ModSortField.Name);

    public string InstalledSortGlyph => SortGlyph(ModSortField.Installed);

    public string StatusSortGlyph => SortGlyph(ModSortField.Status);

    public string TypeSortGlyph => SortGlyph(ModSortField.Type);

    public string IntegritySortGlyph => SortGlyph(ModSortField.Integrity);

    public string AppName => AppInfo.Name;

    public string ProjectUrl => AppInfo.ProjectUrl;

    public string ForkUrl => AppInfo.ForkUrl;

    public string DonateUrl => AppInfo.DonateUrl;

    public IReadOnlyList<string> Supporters => AppInfo.Supporters;

    /// <summary>The taskbar title; the game tells builds for different games apart.</summary>
    public string WindowTitle => $"{AppInfo.Name} · {GameDisplayName}";

    public string AppVersionText => $"{AppInfo.Name} {AppInfo.Version}";

    /// <summary>A pre-release build: the yellow box below About, which explains what that means.</summary>
    public bool IsPreRelease => AppInfo.IsPreRelease;

    [ObservableProperty]
    private bool isPreReleaseDialogOpen;

    /// <summary>Where the remote data (the UE4SS manifest) came from at this start, shown in the sidebar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteText), nameof(RemoteTone), nameof(RemoteStateBefore), nameof(RemoteStateHost),
        nameof(RemoteStateAfter), nameof(RemoteHostTone), nameof(CanRetryRemote))]
    private RemoteSource remote = RemoteSource.Checking;

    /// <summary>The remote data for a help report, in English: a host name, never an address.</summary>
    private string RemoteReportText => Remote switch
    {
        RemoteSource.Cloudflare => "Cloudflare",
        RemoteSource.GitHub => "GitHub",
        RemoteSource.Other => "a test copy",
        RemoteSource.Offline => "offline",
        _ => "still checking",
    };

    /// <summary>No copy answered at start: "Try again" reads the data and checks for updates again, without a restart.</summary>
    public bool CanRetryRemote => Remote == RemoteSource.Offline;

    /// <summary>The sidebar box. It stays English in every language, as "Changelog" does: short, and known everywhere.</summary>
    public string RemoteText => Remote switch
    {
        RemoteSource.Cloudflare => "REMOTE CLOUDFLARE",
        RemoteSource.GitHub => "REMOTE GITHUB",
        RemoteSource.Other => "REMOTE TEST COPY",
        RemoteSource.Offline => "REMOTE OFFLINE",
        _ => "REMOTE …",
    };

    public string RemoteTone => Remote switch
    {
        RemoteSource.Cloudflare or RemoteSource.GitHub => "good",
        RemoteSource.Other => "accent",
        RemoteSource.Offline => "warn",
        _ => "",
    };

    /// <summary>
    /// The line under the explanation, in capitals: "CURRENT DATA RETRIEVED FROM CLOUDFLARE", the host (or "OFFLINE")
    /// in its own colour. Before, host and after, so a language may put that word anywhere in its sentence.
    /// </summary>
    private (string Before, string Host, string After) RemoteState => Remote switch
    {
        RemoteSource.Cloudflare => Around(L.T("Current data retrieved from {0}"), "CLOUDFLARE"),
        RemoteSource.GitHub => Around(L.T("Current data retrieved from {0}"), "GITHUB"),
        RemoteSource.Other => Around(L.T("Current data retrieved from {0}"), Capitals(L.T("a test copy"))),
        RemoteSource.Offline => Around(L.T("No current data retrieved: the app works {0}"), Capitals(L.T("offline"))),
        _ => (Capitals(L.T("Retrieving current data…")), "", ""),
    };

    /// <summary>A sentence in capitals, split around its {0}, which <paramref name="word"/> fills.</summary>
    private static (string Before, string Word, string After) Around(string sentence, string word)
    {
        var at = sentence.IndexOf("{0}", StringComparison.Ordinal);
        return at < 0 ? (Capitals(sentence) + " ", word, "") : (Capitals(sentence[..at]), word, Capitals(sentence[(at + 3)..]));
    }

    private static string Capitals(string text) => text.ToUpper(System.Globalization.CultureInfo.CurrentUICulture);

    public string RemoteStateBefore => RemoteState.Before;

    public string RemoteStateHost => RemoteState.Host;

    public string RemoteStateAfter => RemoteState.After;

    public string RemoteHostTone => Remote switch
    {
        RemoteSource.Cloudflare => "cloudflare",
        RemoteSource.GitHub => "github",
        RemoteSource.Other => "accent",
        RemoteSource.Offline => "bad",
        _ => "",
    };

    [ObservableProperty]
    private bool isRemoteInfoOpen;

    public bool IsGameFound => Game is not null;

    public string GameStatusText => IsGameFound ? L.T("Game connected") : L.T("Game not found");

    public string NotFoundHint =>
        L.F($"{GameDisplayName} was not found in Steam or the Epic Games Launcher. Choose its install folder, or search again.");

    public string StoreText => Game?.Store switch
    {
        GameStore.Steam => "Steam",
        GameStore.Epic => "Epic Games",
        GameStore.Manual => L.T("Folder"),
        _ => "—",
    };

    public string BuildText => Game?.BuildId ?? "—";

    /// <summary>Save backups need the game profile to name the save folder; see <see cref="SaveBackups.IsAvailable"/>.</summary>
    public bool SaveBackupsAvailable => SaveBackups.IsAvailable(Profile);

    /// <summary>Why the Save backups card is off; null while it is on.</summary>
    public string? SaveBackupsHint => SaveBackupsAvailable
        ? null
        : L.F($"Coming in the next update. Save backups need the exact save folder of {GameDisplayName}, which is not known for sure yet.");

    /// <summary>Where the saves are: the player's choice, else the game profile's; null while save backups are not available.</summary>
    private string? SaveFolder => SaveBackups.Folder(Profile, Game, settings.SaveFolders.GetValueOrDefault(Profile.Id));

    public string SaveFolderText => SaveFolder ?? (SaveBackupsAvailable ? L.T("Not found yet") : L.T("Not known yet"));

    public string SaveFolderDetail => SaveFolder switch
    {
        null when SaveBackupsAvailable => L.F($"It is in the game folder. Locate {GameDisplayName} first."),
        null => L.T("Save backups come in the next update, once this folder is known for sure."),
        var folder when !Directory.Exists(folder) => L.T("This folder does not exist yet. The game makes it at its first save."),
        _ when settings.SaveFolders.ContainsKey(Profile.Id) => L.T("Chosen by hand"),
        _ => L.T("From the game profile"),
    };

    public string SaveFolderTone => SaveFolder is { } folder && !Directory.Exists(folder) ? "warn" : "";

    public bool BackUpSavesOnLaunch
    {
        get => settings.BackUpSavesOnLaunch;
        set
        {
            settings.BackUpSavesOnLaunch = value;
            SaveSettings();
            OnPropertyChanged();
        }
    }

    /// <summary>The save backups, newest first, for Restore in Settings.</summary>
    public IReadOnlyList<SaveBackupItem> SaveBackupList => SaveBackups.List(paths.SaveBackupDir(Profile.Id))
        .Select(path => new SaveBackupItem(path, $"{File.GetLastWriteTime(path):G}  ·  {Format.Size(new FileInfo(path).Length)}"))
        .ToList();

    public string SaveBackupsText
    {
        get
        {
            var backups = SaveBackups.List(paths.SaveBackupDir(Profile.Id));
            return backups.Count == 0
                ? L.T("None yet")
                : L.F($"{backups.Count} of {SaveBackups.Keep} kept  ·  newest {File.GetLastWriteTime(backups[0]):g}");
        }
    }

    public bool IsGameUpdated => previousBuild is not null;

    public string GameUpdatedText => L.Join(
        Game?.Store == GameStore.Epic
            ? L.F($"{GameDisplayName} was updated from version {previousBuild} to {Game?.BuildId}.")
            : L.F($"{GameDisplayName} was updated from build {previousBuild} to {Game?.BuildId}."),
        L.T("A game update can break mods until their authors update them. If the game crashes or acts strangely, disable mods one by one to find the one that needs an update."));

    public string GamePath => Game?.RootPath ?? L.T("Not set");

    public string ModsPath => Game?.ModsPath ?? "—";

    public string PaksPath => Game?.PaksPath ?? "—";

    public string LogicModsPath => Game?.LogicModsPath ?? "—";

    /// <summary>The game's real exe, which UE4SS is installed next to.</summary>
    public string GameExeText => Game is null ? "—" : Game.FindShippingExecutable() ?? L.F($"Not found in {Game.BinariesPath}");

    /// <summary>The version the manager installed is exact; otherwise the one UE4SS wrote into its log.</summary>
    public string Ue4ssText => ue4ss switch
    {
        null => "—",
        { Installed: false } => L.T("Not installed"),
        _ when (installedUe4ssVersion ?? ue4ss.Version) is { } version => L.F($"Installed  ·  {version}"),
        _ => L.T("Installed"),
    };

    public bool IsUe4ssInstalled => ue4ss is { Installed: true };

    /// <summary>The manifest names a UE4SS release other than the installed one (or the installed one is unknown).</summary>
    public bool IsUe4ssUpdateAvailable => IsUe4ssInstalled && Ue4ssManifest.IsUpdate(installedUe4ssVersion, latestUe4ss);

    public string Ue4ssUpdateText => latestUe4ss is null ? "" : L.F($"Update to {latestUe4ss.Version}");

    /// <summary>What one-click install uses: the manifest's release, else the fixed one in the game profile.</summary>
    public Ue4ssRelease? AvailableUe4ss => latestUe4ss
        ?? (string.IsNullOrWhiteSpace(Profile.Ue4ssPackageUrl)
            ? null
            : new Ue4ssRelease(Profile.Ue4ssPackageVersion ?? Ue4ssManifest.VersionFromFileName(Profile.Ue4ssPackageUrl) ?? "",
                Profile.Ue4ssPackageUrl, Profile.Ue4ssPackageSha256));

    public string Ue4ssModsPath => ue4ss switch
    {
        null => "—",
        { Installed: false } => L.T("UE4SS is not installed"),
        _ => ue4ss.ModsPath,
    };

    public string Ue4ssFolderPath => ue4ss is { Installed: true } ? ue4ss.Folder : "—";

    /// <summary>How many installed mods are Lua, C++ or Blueprint mods, which only run with UE4SS.</summary>
    public string Ue4ssModsText
    {
        get
        {
            var needing = AllMods.Count(m => m.NeedsUe4ss);
            var enabled = AllMods.Count(m => m.NeedsUe4ss && m.Enabled);
            return needing == 0
                ? L.T("None of your installed mods needs UE4SS.")
                : L.Plural(needing, "{0} installed mod needs UE4SS; {1} enabled.", "{0} installed mods need UE4SS; {1} enabled.", enabled);
        }
    }

    public string ProjectText => Game switch
    {
        null => "—",
        { ProjectFolder: null } => L.T("Not used by this profile"),
        _ when string.Equals(Game.ProjectFolder, Profile.ProjectFolder, StringComparison.OrdinalIgnoreCase) => Game.ProjectFolder,
        _ => L.F($"{Game.ProjectFolder}  (detected; the profile says \"{Profile.ProjectFolder}\")"),
    };

    public string DataPath => paths.Root;

    /// <summary>The player's own mods: mod sets leave the recommended one as it is.</summary>
    private List<ModRecord> OwnMods => manager!.Mods.Where(m => !m.Recommended).ToList();

    /// <summary>Every installed mod: the player's own, and the ones on the card, which the Mods page shows apart.</summary>
    private IEnumerable<ModItemViewModel> AllMods => Mods.Concat(RecommendedItems);

    public int InstalledCount => AllMods.Count();

    public string EnabledText => L.F($"{AllMods.Count(m => m.Enabled)} enabled");

    public string ModsCountText => L.F($"{ModsView.Cast<object>().Count()} of {Mods.Count} shown");

    public bool ShowEmpty => ModsView.IsEmpty;

    public string EmptyTitle => Mods.Count == 0 ? L.T("No mods installed yet") : L.T("No mods match the search");

    public string EmptyHint => Mods.Count == 0
        ? L.T("Drop a download anywhere on this window, or install from an archive or a folder.")
        : L.T("Try another name, version or file name.");

    public bool HasUnmanaged => UnmanagedCount > 0;

    /// <summary>Both script loaders are in the game, and a known version of one is too old to run beside the other.</summary>
    public bool HasOldScriptLoader => manager is { HasOldScriptLoader: true };

    /// <summary>How many mods a test without mods turned off; 0 when no such test is on.</summary>
    public int TestOffCount => manager?.OffForTest.Count ?? 0;

    public bool IsTestingWithoutMods => TestOffCount > 0;

    public bool CanTestWithoutMods => !IsTestingWithoutMods && AllMods.Any(m => m.Enabled);

    public string TestText => L.Plural(TestOffCount,
        "Testing without mods: {0} mod is turned off.", "Testing without mods: {0} mods are turned off.");

    /// <summary>Turns every mod off and remembers which ones, to see whether the game runs without them.</summary>
    [RelayCommand]
    private async Task TestWithoutMods()
    {
        if (!EnsureGame())
            return;
        var count = 0;
        if (await RunAsync(L.T("Turning mods off…"), async () => count = await Task.Run(manager!.TurnOffForTest)))
            ShowToast(L.Plural(count, "{0} mod is off. Start the game to test it without mods.", "{0} mods are off. Start the game to test it without mods."));
        RefreshMods();
    }

    /// <summary>Turns the mods a test without mods turned off on again.</summary>
    [RelayCommand]
    private async Task TurnModsBackOn()
    {
        if (!EnsureGame())
            return;
        var count = 0;
        if (await RunAsync(L.T("Turning mods back on…"), async () => count = await Task.Run(manager!.TurnBackOn)))
            ShowToast(L.Plural(count, "{0} mod is on again.", "{0} mods are on again."));
        RefreshMods();
    }

    /// <summary>The game is known but UE4SS is not in it, so the install guide is offered.</summary>
    public bool IsUe4ssMissing => ue4ss is { Installed: false };

    public string UnmanagedText => L.Plural(UnmanagedCount,
        "{0} file in the mods folder was not installed by the manager", "{0} files in the mods folder were not installed by the manager");

    public async Task InitializeAsync(IReadOnlyList<string> downloads)
    {
        if (settings.Language is null && L.Current.Offer() is { } offered)
            await OfferLanguageAsync(offered);
        ModManager.ClearStaging(paths);
        await LoadLibraryAsync();
        gameWatch.Start();
        _ = Update.CheckAsync();
        if (downloads.Count > 0)
            await InstallAsync(downloads);
        _ = Update.OpenChangelogAtStartAsync();
    }

    /// <summary>
    /// Asks a player who chose no language yet whether to switch to the language of Windows. The question is in
    /// that language and in English; Yes and No stay English, which everyone reads. Either answer is saved, so
    /// the question comes once.
    /// </summary>
    internal async Task OfferLanguageAsync(LanguageOption offered)
    {
        var accepted = await AskAsync(L.Both(offered, "Language", "  ·  "),
            L.Both(offered, "Switch the app to {0}?") + "\n\n" + L.Both(offered, "You can change this later in Settings ▸ Language."),
            "Yes", "No");
        if (accepted)
        {
            SelectedLanguage = offered.Code;
            return;
        }
        settings.Language = L.English;
        SaveSettings();
    }

    /// <summary>Installs downloads one after another, each through the review dialog.</summary>
    public async Task InstallAsync(IEnumerable<string> sources)
    {
        if (IsBusy || InstallDialog is not null)
        {
            ShowToast(L.T("Finish the current step first, then try again."), isError: true);
            return;
        }
        if (!EnsureGame())
            return;
        foreach (var source in sources)
        {
            if (NexusMods.IsNxm(source))
            {
                await InstallNxmAsync(source);
                continue;
            }
            if (!ArchiveStager.IsSupported(source))
            {
                ShowToast(L.F($"'{Path.GetFileName(source)}' is not a mod file this manager can install."), isError: true);
                continue;
            }

            InstallPreview? preview = null;
            await RunAsync(L.F($"Reading {Path.GetFileName(source)}…"),
                async () => preview = await Task.Run(() => manager!.Inspect(source)));
            if (preview is null)
                continue;

            // UE4SS itself, dropped like a mod: offer to install it where it belongs.
            if (preview.ContainsUe4ssRuntime)
            {
                preview.Dispose();
                if (await AskAsync(L.T("Install UE4SS"),
                        L.F($"\"{Path.GetFileName(source)}\" is UE4SS itself, not a mod. Install it into {GameDisplayName}? Your existing UE4SS settings are kept."), L.T("Install UE4SS")))
                    await InstallUe4ssAsync(source);
                continue;
            }

            using (preview)
            {
                if (!await CleanOldModLoaderAsync(preview, null))
                    continue;
                var choice = await ReviewAsync(preview, catalog: null);
                if (choice is not null)
                    await InstallChoiceAsync(preview, choice, showMods: true);
            }
        }
    }

    internal async Task SetEnabledAsync(ModItemViewModel item, bool enabled)
    {
        await RunAsync(enabled ? L.T("Enabling…") : L.T("Disabling…"), () => Task.Run(() => manager!.SetEnabled(item.Id, enabled)));
        RefreshMods();
    }

    internal async Task UninstallAsync(ModItemViewModel item)
    {
        if (!await AskAsync(L.T("Uninstall mod"),
                L.Join(L.F($"Remove \"{item.Name}\" from the game and from the manager's library? The original download is not touched."),
                    item.HasSettings ? L.T("Settings you changed are backed up first.") : null),
                L.T("Uninstall")))
            return;
        string? backup = null;
        if (await RunAsync(L.T("Uninstalling…"), async () => backup = await Task.Run(() => manager!.Uninstall(item.Id))))
            ShowToast(backup is null
                ? L.F($"Uninstalled \"{item.Name}\".")
                : L.F($"Uninstalled \"{item.Name}\". The settings you changed were backed up to {backup}."));
        RefreshMods();
    }

    /// <summary>Opens the mod's settings files in the game in the app's own settings editor.</summary>
    internal void EditSettings(ModItemViewModel item)
    {
        if (item.DeployedSettingsFiles is { Count: > 0 } files)
            SettingsEditor = new SettingsEditorViewModel(this, item.Name, files);
    }

    internal void CloseSettingsEditor() => SettingsEditor = null;

    /// <summary>Shows a mod's details: where it came from, and each file with its place in the game and its state.</summary>
    /// <param name="addTag">Open only to add a tag, as the button in the mod's row does.</param>
    internal void ShowModDetails(ModRecord mod, bool addTag = false)
    {
        if (manager is null || Game is null)
            return;
        var changed = ModManager.ChangedFiles(mod, ModDetailsViewModel.ChecksumUpTo);
        var files = mod.Files.Select(file =>
        {
            var path = file.DeployedPath ?? Path.Combine(manager.TargetFolder(file.Target), file.FileName.Replace('/', Path.DirectorySeparatorChar));
            var (state, tone) = ModDetailsViewModel.StateOf(mod, file, changed.Contains(file));
            return new ModFileItem(Path.GetRelativePath(Game.RootPath, path), path, Format.Size(file.Size), state, tone);
        }).ToList();
        ModDetails = new ModDetailsViewModel(this, mod, files, changed.Select(f => SettingsFiles.Name(f.FileName)).ToList(), Game.RootPath);
        if (addTag)
            ModDetails.OpenToAddTag();
    }

    /// <summary>
    /// Keeps the player's version of the files of these mods that were changed outside the manager, so they can be
    /// turned off, updated and uninstalled again; see <see cref="ModManager.KeepChangedFiles"/>.
    /// </summary>
    /// <param name="details">The mod whose details are open, shown again with the new states.</param>
    internal async Task KeepChangedFilesAsync(IReadOnlyList<string> modIds, ModRecord? details = null)
    {
        IReadOnlyList<string> kept = [];
        var done = await RunAsync(L.T("Keeping your version…"),
            async () => kept = await Task.Run(() => modIds.SelectMany(manager!.KeepChangedFiles).ToList()));
        RefreshMods();
        if (details is not null && ModDetails is not null)
            ShowModDetails(details);
        if (done)
            ShowToast(kept.Count == 0
                ? L.T("No file of this mod was changed outside the manager.")
                : L.F($"Your version of {string.Join(", ", kept.Select(SettingsFiles.Name))} is kept. The mod can be turned off, updated and uninstalled again."));
    }

    internal void CloseModDetails() => ModDetails = null;

    /// <summary>Gives a mod another name, version and tags; the list sorts it anew.</summary>
    /// <param name="tags">The tags as the player typed them.</param>
    /// <returns>Whether they were saved.</returns>
    internal async Task<bool> RenameModAsync(ModRecord mod, string name, string version, string tags)
    {
        if (manager is null)
            return false;
        var saved = await RunAsync(L.T("Saving…"), () => Task.Run(() => manager.Rename(mod.Id, name, version, ModTags.Parse(tags))));
        RefreshMods();
        return saved;
    }

    /// <summary>Opens the player's mod sets.</summary>
    [RelayCommand]
    private void ShowModSets()
    {
        if (!EnsureGame())
            return;
        ModSets = new ModSetsViewModel(this);
        ModSets.Load(manager!.Sets, OwnMods);
    }

    internal void CloseModSets() => ModSets = null;

    /// <summary>Saves the mods that are on now as a set, in place of a set with the same name.</summary>
    /// <returns>Whether the set was saved.</returns>
    internal async Task<bool> SaveModSetAsync(string name)
    {
        ModSet? set = null;
        var saved = await RunAsync(L.T("Saving the set…"), async () => set = await Task.Run(() => manager!.SaveSet(name)));
        if (saved)
            ShowToast(L.F($"Set \"{set!.Name}\" saved."));
        ModSets?.Load(manager!.Sets, OwnMods);
        return saved;
    }

    /// <summary>Turns on exactly the mods of a set and closes the sets.</summary>
    internal async Task ApplyModSetAsync(string name)
    {
        (int On, int Off) changed = default;
        if (await RunAsync(L.F($"Turning on the set \"{name}\"…"), async () => changed = await Task.Run(() => manager!.ApplySet(name))))
        {
            ModSets = null;
            ShowToast(changed is (0, 0)
                ? L.F($"Set \"{name}\" was already in use.")
                : L.F($"Set \"{name}\" is in use. Turned on: {changed.On}. Turned off: {changed.Off}."));
        }
        RefreshMods();
        ModSets?.Load(manager!.Sets, OwnMods);
    }

    internal async Task DeleteModSetAsync(string name)
    {
        await RunAsync(L.T("Deleting the set…"), () => Task.Run(() => manager!.DeleteSet(name)));
        ModSets?.Load(manager!.Sets, OwnMods);
    }

    internal async Task ResetSettingsAsync(ModItemViewModel item)
    {
        if (!await AskAsync(L.T("Reset settings"),
                L.F($"Put back the settings \"{item.Name}\" came with? The settings you changed are backed up first.\n\nClose the game first."),
                L.T("Reset settings")))
            return;
        string? backup = null;
        var reset = await RunAsync(L.T("Resetting settings…"), async () => backup = await Task.Run(() => manager!.ResetSettings(item.Id)));
        RefreshMods();
        if (reset)
            ShowToast(backup is null
                ? L.F($"The settings of \"{item.Name}\" are already the ones it came with.")
                : L.F($"Reset the settings of \"{item.Name}\". Your version was backed up to {backup}."));
    }

    /// <summary>Shows the install review and waits for the user; null when cancelled.</summary>
    /// <param name="ask">Shows it also when it would ask nothing new, as for a mod whose parts the player chooses again.</param>
    private async Task<InstallChoice?> ReviewAsync(InstallPreview preview, CatalogSource? catalog, bool ask = false)
    {
        var dialog = new InstallDialogViewModel(manager!, preview, ShowUe4ssGuide, catalog, InstallLoader);
        if (!ask && dialog.AutoChoice() is { } auto)
            return auto;
        if (ask)
            dialog.SelectInstalled();
        InstallDialog = dialog;
        var choice = await dialog.Result;
        InstallDialog = null;
        return choice;
    }

    /// <summary>
    /// The downloads in the background, shown at the bottom right of the window, in the order of their turns: one runs
    /// at a time, so each has the whole connection, and the others wait.
    /// </summary>
    public ObservableCollection<DownloadItemViewModel> Downloads { get; } = [];

    /// <summary>Gives the first download that waits its turn when none runs, and tells the others their places.</summary>
    internal void PumpDownloads()
    {
        if (!Downloads.Any(d => d.State == DownloadState.Running))
            Downloads.FirstOrDefault(d => d.State == DownloadState.Waiting)?.Start();
        var place = 0;
        foreach (var waiting in Downloads.Where(d => d.State == DownloadState.Waiting))
            waiting.ShowPlace(++place);
    }

    /// <summary>Puts a download that waits before the others that wait, so it is the next to start.</summary>
    internal void MoveDownloadFirst(DownloadItemViewModel item)
    {
        var first = Downloads.FirstOrDefault(d => d.State == DownloadState.Waiting);
        if (item.State != DownloadState.Waiting || first is null || first == item)
            return;
        Downloads.Move(Downloads.IndexOf(item), Downloads.IndexOf(first));
        PumpDownloads();
    }

    /// <summary>Finished downloads install one at a time.</summary>
    private readonly SemaphoreSlim installTurn = new(1, 1);

    /// <summary>A download stays here until its mod is in, so another try needs no new download, also after a restart.</summary>
    private string DownloadsDir => paths.DownloadsDir;

    /// <summary>The download of an installed mod with parts to choose from stays here, so choosing again needs no new download.</summary>
    private string PackagesDir => paths.PackagesDir(Profile.Id);

    /// <summary>Downloads on their way into the game now; the kept downloads leave them out.</summary>
    private readonly HashSet<string> installingDownloads = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Downloads whose install was cancelled or failed, shown on the Mods page until installed or deleted.</summary>
    public ObservableCollection<KeptDownloadViewModel> KeptDownloads { get; } = [];

    public bool HasKeptDownloads => KeptDownloads.Count > 0;

    public string KeptDownloadsText => L.Plural(KeptDownloads.Count,
        "{0} download is not installed yet", "{0} downloads are not installed yet");

    private void RefreshKeptDownloads()
    {
        KeptDownloads.Clear();
        try
        {
            if (Directory.Exists(DownloadsDir))
            {
                foreach (var file in new DirectoryInfo(DownloadsDir).EnumerateFiles().OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (!file.Name.EndsWith(FileDownloader.PartExtension, StringComparison.OrdinalIgnoreCase) && !installingDownloads.Contains(file.FullName))
                        KeptDownloads.Add(new KeptDownloadViewModel(this, file.FullName, file.Length));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The downloads folder could not be read: {ex.Message}");
        }
        OnPropertyChanged(nameof(HasKeptDownloads));
        OnPropertyChanged(nameof(KeptDownloadsText));
    }

    /// <summary>
    /// Installs a kept download without downloading it again. One from Nexus Mods goes the way of its first try, so it
    /// updates the mod it came for and keeps a name the player chose; any other goes through the install review.
    /// </summary>
    internal async Task InstallKeptAsync(KeptDownloadViewModel kept)
    {
        if (!EnsureGame())
            return;
        if (!File.Exists(kept.Path))
        {
            RefreshKeptDownloads();
            return;
        }
        if (NexusGame is { } game && NexusMods.DownloadIds(kept.Path) is var (modId, fileId))
        {
            NexusModInfo? info = null;
            if (!await RunAsync(L.T("Reading the mod on Nexus Mods…"), async () => info = await NexusMods.GetModAsync(Http, new NexusModRef(game, modId))))
                return;
            if (info!.Files.FirstOrDefault(f => f.FileId == fileId) is { } file
                && string.Equals(KeptDownload(NexusMods.DownloadFileName(info.Ref, file, "")), kept.Path, StringComparison.OrdinalIgnoreCase))
            {
                await InstallNexusFileAsync(info, file, InstalledFrom(info, file), nxm: null);
                return;
            }
        }
        await InstallAsync([kept.Path]);
        if (manager?.Mods.Any(m => string.Equals(m.SourceFileName, Path.GetFileName(kept.Path), StringComparison.OrdinalIgnoreCase)) == true)
            TryDeleteFile(kept.Path);
        RefreshKeptDownloads();
    }

    internal void DeleteKept(KeptDownloadViewModel kept)
    {
        TryDeleteFile(kept.Path);
        RefreshKeptDownloads();
    }

    /// <summary>
    /// The download kept from before with this file name, without its extension: one whose install did not finish, or
    /// else the one of an installed mod with parts to choose from. Null when there is none.
    /// </summary>
    internal string? KeptDownload(string name)
    {
        var safe = Path.GetFileName(FileDownloader.PathIn(DownloadsDir, name));
        return new[] { DownloadsDir, PackagesDir }.Where(Directory.Exists).SelectMany(Directory.EnumerateFiles)
            .FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), safe, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Deletes the stored downloads of mods that were uninstalled or updated.</summary>
    private void SweepPackages()
    {
        if (manager is null)
            return;
        try
        {
            StoredPackages.Sweep(PackagesDir, manager.Mods);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The stored downloads could not be read: {ex.Message}");
        }
    }

    /// <summary>
    /// One click on a mod's release: download the file in the background, when its turn in the line comes, check its
    /// size and checksum, and install it. A download that was paused or had a problem stays in the line with what has
    /// arrived, and goes on after it; a new click on the same file continues it, with the newer link.
    /// A download that needs a choice or a look first opens the install review instead: variants, warnings, a mod
    /// installed by hand that it would replace, or settings the player changed. The download is deleted once the mod
    /// is in, unless the mod has parts to choose from: then it is stored for choosing again. A cancelled review or a
    /// failed install keeps it for the next try.
    /// </summary>
    /// <param name="id">What the mod is known by, as its repo.</param>
    /// <param name="urls">Where the file can be downloaded, in order.</param>
    /// <param name="shownSize">The size shown while downloading when <paramref name="size"/> is not known; not checked.</param>
    internal async Task InstallFromReleaseAsync(string id, string name, string version, IReadOnlyList<string> urls, string fileName, long size, string? sha256,
        long shownSize = 0)
    {
        if (!EnsureGame())
            return;
        if (Downloads.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) is { } queued)
        {
            if (queued.CanContinue && queued.FileName == fileName)
            {
                if (urls.Count > 0)
                    queued.Urls = urls;
                queued.ContinueCommand.Execute(null);
            }
            else
                ShowToast(L.F($"{name} is already downloading."));
            return;
        }
        var download = FileDownloader.PathIn(DownloadsDir, fileName);
        if (!File.Exists(download) && FileDownloader.PathIn(PackagesDir, fileName) is var stored && File.Exists(stored))
            download = stored;
        if (File.Exists(download) && (size <= 0 || new FileInfo(download).Length == size))
            Log.Info($"Installing '{download}', downloaded before.");
        else
        {
            var item = new DownloadItemViewModel(id, name, fileName, size > 0 ? size : shownSize, PumpDownloads, MoveDownloadFirst) { Urls = urls };
            Downloads.Add(item);
            PumpDownloads();
            try
            {
                while (true)
                {
                    await item.WaitForTurnAsync();
                    var transfer = item.TransferToken;
                    try
                    {
                        download = await FileDownloader.DownloadAsync(Http, item.Urls, fileName, size, sha256, DownloadsDir, name,
                            new Progress<double>(item.Report), transfer, resume: true);
                        break;
                    }
                    catch (Exception ex) when (ex is ModException or IOException or UnauthorizedAccessException)
                    {
                        item.Token.ThrowIfCancellationRequested();
                        // A pause ends the transfer too; anything else is a problem, and the download waits for another try.
                        if (!transfer.IsCancellationRequested)
                        {
                            Log.Warn(ex.Message);
                            item.Fail(ex is ModException mod ? L.Message(mod) : L.F($"Something went wrong: {ex.Message}"));
                        }
                    }
                    PumpDownloads();
                }
            }
            catch (OperationCanceledException)
            {
                TryDeleteFile(FileDownloader.PathIn(DownloadsDir, fileName) + FileDownloader.PartExtension);
                ShowToast(L.F($"Stopped downloading {name}."));
                return;
            }
            finally
            {
                Downloads.Remove(item);
                PumpDownloads();
            }
        }

        installingDownloads.Add(download);
        await installTurn.WaitAsync();
        try
        {
            while (IsBusy || InstallDialog is not null || Confirm is not null)
                await Task.Delay(250);
            // Gone when another click on the same update installed it meanwhile.
            if (File.Exists(download))
            {
                var end = await InstallDownloadAsync(id, name, version, download, fileName);
                if (end == DownloadEnd.Store)
                    StorePackage(download);
                else if (end == DownloadEnd.Delete)
                    TryDeleteFile(download);
            }
        }
        finally
        {
            installTurn.Release();
            installingDownloads.Remove(download);
            RefreshKeptDownloads();
        }
    }

    /// <summary>What becomes of a download after its install was tried.</summary>
    private enum DownloadEnd
    {
        /// <summary>The review was cancelled or the install failed: it stays for the next try.</summary>
        TryAgain,

        /// <summary>Its mod is in, or it cannot be read.</summary>
        Delete,

        /// <summary>Its mod is in and has parts to choose from: it stays for choosing again.</summary>
        Store,
    }

    private void StorePackage(string download)
    {
        try
        {
            StoredPackages.Store(download, PackagesDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"'{download}' could not be stored for choosing again: {ex.Message}");
            TryDeleteFile(download);
        }
    }

    private async Task<DownloadEnd> InstallDownloadAsync(string id, string name, string version, string download, string fileName)
    {
        InstallPreview? preview = null;
        await RunAsync(L.F($"Reading {fileName}…"), async () => preview = await Task.Run(() => manager!.Inspect(download)));
        if (preview is null)
            return DownloadEnd.Delete;

        using (preview)
        {
            if (!await CleanOldModLoaderAsync(preview, id))
                return DownloadEnd.TryAgain;
            // A loader's other entries are no choice to ask about, unless the player took one before.
            var parts = preview.Packages.Where(p => !p.IsAlternate).ToList();
            var check = manager!.Check(preview, parts, id);
            if (preview.Packages.FirstOrDefault(p => p.IsAlternate && p.Variant == check.Replaces?.Variant) is { } taken)
            {
                parts = [taken];
                check = manager.Check(preview, parts, id);
            }
            // A mod of the card may have several parts, such as PBZModLoader's DLL and its start file: all of them go.
            var ours = string.Equals(id, RecommendedMain.Mod?.Repo, StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, RecommendedExtra.Mod?.Repo, StringComparison.OrdinalIgnoreCase);
            var again = chosenAgain.Contains(Path.GetFileNameWithoutExtension(fileName));
            var direct = !again && (parts.Count == 1 || ours) && check.CanInstall && check.Warnings.Count == 0 && !check.HasEditedSettings
                && (check.Replaces is null || string.Equals(check.Replaces.CatalogId, id, StringComparison.OrdinalIgnoreCase));
            var choice = direct
                ? new InstallChoice(parts, name, version, check.Replaces is not null, id)
                : await ReviewAsync(preview, new CatalogSource(id, name, version), ask: again);
            if (choice is null || !await InstallChoiceAsync(preview, choice, showMods: false))
                return DownloadEnd.TryAgain;
            // "Choose parts again" in the mod's details is for mods from Nexus Mods.
            return !ours && preview.Packages.Count(p => !p.IsAlternate) > 1 && NexusMods.DownloadIds(fileName) is not null
                ? DownloadEnd.Store
                : DownloadEnd.Delete;
        }
    }

    /// <param name="showMods">Switch to the Mods page afterwards; the openmods page stays where it is.</param>
    /// <returns>Whether the mod is in.</returns>
    private async Task<bool> InstallChoiceAsync(InstallPreview preview, InstallChoice choice, bool showMods)
    {
        ModRecord? installed = null;
        var movedAside = 0;
        await RunAsync(L.F($"Installing {choice.Name}…"), async () => installed = await Task.Run(() =>
        {
            movedAside = manager!.Check(preview, choice.Packages, choice.CatalogId, choice.OwnFolder).InTheWay?.Count ?? 0;
            return manager.Install(preview, choice.Packages, choice.Name, choice.Version, choice.Replace, choice.CatalogId, choice.KeepSettings, choice.Tags is null ? null : ModTags.Parse(choice.Tags), choice.OwnFolder);
        }));
        if (installed is null)
            return false;
        RefreshMods();
        if (showMods)
            SelectedPage = "Mods";
        var done = !choice.Replace ? L.F($"Installed \"{installed.Name}\".")
            : installed.Version is null ? L.F($"Updated \"{installed.Name}\".")
            : L.F($"Updated \"{installed.Name}\" to version {installed.Version}.");
        if (movedAside > 0)
            ShowToast(L.Join(done, L.Plural(movedAside,
                    "A file of the same name that the manager did not install was in the way. It is in the backups now.",
                    "{0} files of the same name that the manager did not install were in the way. They are in the backups now.")),
                actionText: L.T("Open the backups"), action: OpenBackups);
        else
            ShowToast(done);
        return true;
    }

    internal void OpenPath(string path) => TryOpen(path);

    internal void CloseUe4ssGuide() => Ue4ssGuide = null;

    internal async Task InstallUe4ssFromFileAsync()
    {
        if (!EnsureGame())
            return;
        var dialog = new OpenFileDialog
        {
            Title = L.T("Choose the downloaded UE4SS release"),
            Filter = L.T("UE4SS release (*.zip, *.7z)|*.zip;*.7z"),
        };
        if (dialog.ShowDialog() == true)
            await InstallUe4ssAsync(dialog.FileName);
    }

    /// <summary>Downloads the available UE4SS release (manifest first, game profile second), checks it, and installs it.</summary>
    internal async Task DownloadAndInstallUe4ssAsync()
    {
        if (!EnsureGame() || AvailableUe4ss is not { } release)
            return;
        var folder = Path.Combine(paths.StagingDir, "download-" + Guid.NewGuid().ToString("N"));
        Ue4ssInstallResult? result = null;
        try
        {
            await RunAsync(L.T("Downloading UE4SS…"), async () =>
            {
                var progress = new Progress<double>(share => BusyText = L.F($"Downloading UE4SS…  {share:P0}"));
                var file = await Ue4ssDownloader.DownloadAsync(Http, release.Urls, release.Sha256, folder, progress);
                BusyText = L.T("Installing UE4SS…");
                var version = string.IsNullOrEmpty(release.Version) ? null : release.Version;
                result = await Task.Run(() => manager!.InstallUe4ss(file, version));
            });
        }
        finally
        {
            TryDeleteFolder(folder);
        }
        if (result is not null)
            Ue4ssInstalled(result);
    }

    private async Task InstallUe4ssAsync(string package)
    {
        Ue4ssInstallResult? result = null;
        await RunAsync(L.T("Installing UE4SS…"), async () => result = await Task.Run(() => manager!.InstallUe4ss(package)));
        if (result is not null)
            Ue4ssInstalled(result);
    }

    /// <summary>Reads the online manifest once per start. Offline or failing, it stays quiet.</summary>
    private async Task CheckUe4ssManifestAsync()
    {
        if (Profile.Generic)
            return;
        var urls = Ue4ssManifestUrls;
        if (urls.Count == 0)
        {
            Remote = RemoteSource.Offline;
            return;
        }
        var profile = Profile;
        var answer = await Ue4ssManifest.FetchAsync(Http, urls, profile.Ue4ssGameId ?? profile.Id);
        // Only the UE4SS build is taken for a game known by another name there: the mods the manifest recommends for it are not offered.
        if (profile.Ue4ssGameId is not null && answer is not null)
            answer = answer with { Recommended = null };
        // Another game was opened meanwhile: its own check runs.
        if (profile != Profile)
            return;
        Remote = answer is null ? RemoteSource.Offline : RemoteSources.Of(answer.Url);
        latestUe4ss = answer?.Release;
        if (answer is not null)
            _ = ReadRecommendedAsync(answer);
        if (latestUe4ss is null)
            return;
        OnModsChanged();
        OnPropertyChanged(string.Empty);
        await CheckUe4ssBuildAsync();
    }

    /// <summary>The box on Home: UE4SS files differ from the official build.</summary>
    public bool HasUnofficialUe4ss => IsUe4ssInstalled && unofficialUe4ssFiles is { Count: > 0 };

    /// <summary>
    /// Compares the installed UE4SS with the official builds the manifest lists, off the UI thread: UE4SS.dll alone
    /// is several megabytes. Without the manifest's list, or without UE4SS, nothing is said.
    /// </summary>
    private async Task CheckUe4ssBuildAsync()
    {
        IReadOnlyList<string>? differing = null;
        if (Game is { } game && latestUe4ss?.Files is { } official && Ue4ssRuntime.Detect(game).Installed)
        {
            try
            {
                differing = await Task.Run(() => Ue4ssBuild.DifferingFiles(game.BinariesPath, official));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"The UE4SS files could not be compared with the official build: {ex.Message}");
            }
            // Another game was chosen meanwhile.
            if (Game != game)
                return;
            if (differing is { Count: > 0 })
                Log.Info($"UE4SS differs from the official build in: {string.Join(", ", differing)}.");
        }
        unofficialUe4ssFiles = differing;
        OnPropertyChanged(nameof(HasUnofficialUe4ss));
    }

    /// <summary>The box on Home: which UE4SS files differ from the official build, and the way to the official one.</summary>
    [RelayCommand]
    private async Task ShowUnofficialUe4ss()
    {
        const int shown = 8;
        var files = unofficialUe4ssFiles ?? [];
        var list = string.Join("\n", files.Take(shown).Select(file => "•  " + file));
        if (files.Count > shown)
            list += "\n" + L.Plural(files.Count - shown, "…and {0} more file", "…and {0} more files");
        if (await AskAsync(L.T("Unofficial UE4SS build"),
                L.F($"These UE4SS files differ from the official build for {GameDisplayName}:\n\n{list}\n\nMods are made and tested with the official build, so some may not work with this one. Installing the official build replaces these files. Your UE4SS settings and your mods stay."),
                L.T("Install the official build"), L.T("Close")))
            await DownloadAndInstallUe4ssAsync();
    }

    [RelayCommand]
    private Task UpdateUe4ss() => DownloadAndInstallUe4ssAsync();

    [RelayCommand]
    private async Task RemoveUe4ss()
    {
        if (!EnsureGame() || !await AskAsync(L.T("Remove UE4SS"),
                L.F($"This removes UE4SS from {GameDisplayName} completely: dwmapi.dll and the whole ue4ss folder, with UE4SS's settings and every mod inside it, also mods installed by hand.\n\nMods in your list that need UE4SS are disabled. Their copies stay in the library, so you can enable them again after installing UE4SS.\n\nClose the game first."),
                L.T("Remove UE4SS")))
            return;
        Ue4ssRemoveResult? result = null;
        await RunAsync(L.T("Removing UE4SS…"), async () => result = await Task.Run(() => manager!.RemoveUe4ss()));
        unofficialUe4ssFiles = null;
        RefreshMods();
        if (result is not null)
            ShowToast(result.DisabledMods switch
            {
                0 => L.T("UE4SS removed."),
                1 => L.T("UE4SS removed. 1 mod was disabled and stays in the library."),
                var count => L.F($"UE4SS removed. {count} mods were disabled and stay in the library."),
            });
    }

    /// <summary>
    /// Takes the game back to its original files after a question that shows what changes. The player may
    /// also delete the mods from the manager, and reset the app's settings, after which the app starts again.
    /// </summary>
    [RelayCommand]
    private async Task ResetModding()
    {
        if (!EnsureGame())
            return;
        ResetPreview? preview = null;
        if (!await RunAsync(L.T("Looking at the game…"), async () => preview = await Task.Run(() => manager!.PreviewReset())))
            return;
        var dialog = new ResetModdingViewModel(GameDisplayName, preview!);
        ResetDialog = dialog;
        var accepted = await dialog.Result;
        ResetDialog = null;
        if (!accepted)
            return;

        ResetResult? result = null;
        var done = await RunAsync(L.T("Resetting modding…"), async () => result = await Task.Run(() => manager!.ResetModding(dialog.DeleteMods)));
        RefreshMods();
        if (!done)
            return;
        if (dialog.ResetSettings)
        {
            ResetAppSettings();
            return;
        }
        var parts = new List<string>();
        if (result!.ModsTurnedOff > 0)
            parts.Add(L.Plural(result.ModsTurnedOff, "{0} mod turned off", "{0} mods turned off"));
        if (result.Ue4ssRemoved)
            parts.Add(L.T("UE4SS removed"));
        if (result.FilesMovedAside > 0)
            parts.Add(L.Plural(result.FilesMovedAside, "{0} other file moved to a backup folder", "{0} other files moved to a backup folder"));
        if (result.ModsDeleted > 0)
            parts.Add(L.Plural(result.ModsDeleted, "{0} mod deleted from the manager", "{0} mods deleted from the manager"));
        ShowToast(parts.Count == 0
            ? L.F($"{GameDisplayName} had no mods to remove.")
            : L.F($"Modding reset: {string.Join(", ", parts)}. {GameDisplayName} is back to its original files."));
    }

    /// <summary>Puts every app setting back to its default and starts the app again, so nothing of the old ones stays.</summary>
    private void ResetAppSettings()
    {
        try
        {
            File.Delete(paths.SettingsFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("The app's settings could not be reset.", ex);
            ShowToast(L.F($"Modding is reset, but the app's settings could not be reset: {ex.Message}"), isError: true);
            return;
        }
        Log.Info("Reset the app's settings; starting again.");
        if (!App.Restart())
            ShowToast(L.T("Modding and the app's settings are reset. Close the app and start it again."));
    }

    private void Ue4ssInstalled(Ue4ssInstallResult result)
    {
        Ue4ssGuide = null;
        RefreshMods();
        _ = CheckUe4ssBuildAsync();
        ShowToast(L.Join(
            result.Updated ? L.T("UE4SS updated.") : L.T("UE4SS installed."),
            result.RemovedFiles.Count == 0 ? null : L.Plural(result.RemovedFiles.Count, "{0} old file was removed.", "{0} old files were removed."),
            result.KeptFiles.Count == 0 ? null : L.Plural(result.KeptFiles.Count, "{0} existing file was kept.", "{0} existing files were kept."),
            installedUe4ssVersion is null ? L.T("Start the game once to show its version.") : null));
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"UEModManager/{AppInfo.Version}");
        return http;
    }

    internal static void TryDeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Folder '{folder}' could not be removed: {ex.Message}");
        }
    }

    private static void TryDeleteFile(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"File '{file}' could not be removed: {ex.Message}");
        }
    }

    /// <summary>Looks for UE4SS again after the user installed it by hand.</summary>
    internal void CheckUe4ss()
    {
        RefreshMods();
        if (ue4ss is { Installed: true })
        {
            Ue4ssGuide = null;
            ShowToast(ue4ss.Version is null ? L.T("UE4SS found.") : L.F($"UE4SS found: {ue4ss.Version}."));
        }
        else if (Game is not null)
        {
            ShowToast(L.F($"UE4SS was not found yet. UE4SS.dll belongs in {Path.Combine(Game.BinariesPath, "ue4ss")}."), isError: true);
        }
    }

    [RelayCommand]
    private void OpenUe4ssFolder()
    {
        if (ue4ss is { Installed: true })
            TryOpen(ue4ss.Folder);
    }

    /// <summary>Clear on the UE4SS page: deletes UE4SS's log, so its old lines, and the marks they caused, are gone.</summary>
    internal async Task ClearUe4ssLogAsync()
    {
        if (!EnsureGame())
            return;
        var game = Game!;
        await RunAsync(L.T("Clearing the log…"), () => Task.Run(() => manager!.ClearUe4ssLog()));
        await RefreshUe4ssLogAsync();
        await ReadUe4ssErrorsAsync(game);
    }

    /// <summary>Looks for UE4SS again and reads its log, as when the UE4SS page opens.</summary>
    internal Task RefreshUe4ssLogAsync()
    {
        ue4ss = Game is null ? null : Ue4ssRuntime.Detect(Game);
        return Ue4ssLogPanel.LoadAsync(ue4ss);
    }

    /// <summary>F5: checks the mods' files in the game again, and on the UE4SS page reads its log again.</summary>
    internal async Task ReloadAsync()
    {
        RefreshMods();
        await CheckUe4ssBuildAsync();
        if (SelectedPage == "Ue4ss")
            await RefreshUe4ssLogAsync();
    }

    /// <summary>The button for F5, as the player may have changed the mods folder by hand.</summary>
    [RelayCommand]
    private Task Refresh() => ReloadAsync();

    partial void OnSelectedPageChanged(string? oldValue, string newValue)
    {
        if (newValue == "Ue4ss")
            _ = RefreshUe4ssLogAsync();
    }

    [RelayCommand]
    private void ShowUe4ssGuide()
    {
        if (Game is not null)
            Ue4ssGuide = new Ue4ssGuideViewModel(this, Game, AvailableUe4ss);
    }

    [RelayCommand]
    private async Task InstallFromArchive()
    {
        if (!EnsureGame())
            return;
        var dialog = new OpenFileDialog
        {
            Title = L.T("Choose mod archives"),
            Filter = L.T("Archives (*.7z, *.zip, *.rar)|*.7z;*.zip;*.rar"),
            Multiselect = true,
        };
        if (dialog.ShowDialog() == true)
            await InstallAsync(dialog.FileNames);
    }

    [RelayCommand]
    private async Task InstallFromFolder()
    {
        if (!EnsureGame())
            return;
        var dialog = new OpenFolderDialog
        {
            Title = L.T("Choose extracted mod folders"),
            Multiselect = true,
        };
        if (dialog.ShowDialog() == true)
            await InstallAsync(dialog.FolderNames);
    }

    [RelayCommand]
    private async Task LocateGame()
    {
        if (CurrentGame is not { } entry)
        {
            await AddGame();
            return;
        }
        var dialog = new OpenFolderDialog { Title = L.F($"Choose the {GameDisplayName} install folder") };
        if (dialog.ShowDialog() != true)
            return;
        var install = GameLibrary.BuiltIn.Contains(Profile)
            ? GameLocator.FromFolder(Profile, dialog.FolderName)
            : GameScanner.FromFolder(dialog.FolderName) is { } found ? Relocated(entry, found) : null;
        if (install is null)
        {
            var folders = Profile.ProjectFolder is { Length: > 0 } project ? L.F($"the Engine and {project} folders") : L.T("the Engine folder");
            ShowToast(L.F($"This does not look like the {GameDisplayName} install folder. Choose the game's main folder, the one that holds {folders}."),
                isError: true);
            return;
        }
        if (!await SetGameAsync(install, L.F($"Using {install.RootPath}.")))
            return;
        entry.RootPath = install.RootPath;
        library.TrySave(paths);
    }

    /// <summary>The game in another folder the player picked: what that folder holds replaces what the entry knew.</summary>
    private GameInstall? Relocated(LibraryGame entry, FoundGame found)
    {
        entry.RootPath = found.RootPath;
        entry.Unreal = found.Unreal;
        entry.ProjectFolder = found.ProjectFolder;
        Profile = entry.ToProfile();
        return entry.Locate();
    }

    [RelayCommand]
    private async Task DetectGame()
    {
        if (CurrentGame is not { } entry)
        {
            await ScanGamesAsync(quiet: false);
            return;
        }
        GameInstall? found = null;
        if (GameLibrary.BuiltIn.Contains(Profile))
            await RunAsync(L.T("Searching Steam and Epic…"), async () => found = await Task.Run(() => GameLocator.Discover(Profile)));
        else
        {
            FoundGame? scanned = null;
            await RunAsync(L.T("Searching Steam and Epic…"), async () => scanned = await Task.Run(() => FindAgain(entry)));
            found = scanned is null ? null : Relocated(entry, scanned);
        }
        if (found is null)
        {
            ShowToast(L.F($"{GameDisplayName} was not found automatically. Choose its folder by hand."), isError: true);
            return;
        }
        var store = found.Store == GameStore.Epic ? "Epic Games" : "Steam";
        if (!await SetGameAsync(found, L.F($"Found {GameDisplayName} through {store}.")))
            return;
        entry.RootPath = found.RootPath;
        library.TrySave(paths);
    }

    /// <summary>Where Steam or Epic has a game of the library now, by the store's id or name.</summary>
    private static FoundGame? FindAgain(LibraryGame entry) =>
        GameScanner.Scan().FirstOrDefault(g =>
            (entry.SteamAppId is not null && g.SteamAppId == entry.SteamAppId)
            || (entry.Store == GameStore.Epic && g.Store == GameStore.Epic && string.Equals(g.Name, entry.Name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Backs up the saves first, when the player wants that and the save folder is known. Without
    /// saves yet there is nothing to back up; when the backup fails, the player decides whether to play.
    /// </summary>
    [RelayCommand]
    private async Task LaunchGame()
    {
        if (!EnsureGame())
            return;
        string? note = null;
        if (settings.BackUpSavesOnLaunch && SaveFolder is { } saves)
        {
            string? backupError = null;
            try
            {
                IsBusy = true;
                BusyText = L.T("Backing up your saves…");
                var backup = await Task.Run(() => SaveBackups.HasSaves(saves)
                    ? SaveBackups.Create(saves, paths.SaveBackupDir(Profile.Id), DateTime.Now)
                    : null);
                if (backup is null)
                    note = L.T("There are no saves to back up yet.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Log.Warn($"The save backup failed: {ex.Message}");
                backupError = ex.Message;
            }
            finally
            {
                IsBusy = false;
            }
            OnPropertyChanged(nameof(SaveBackupsText));
            if (backupError is not null && !await AskAsync(L.T("Saves not backed up"),
                    L.F($"Your saves could not be backed up: {backupError}\n\nStart {GameDisplayName} anyway?"), L.T("Start anyway")))
                return;
        }
        try
        {
            Game!.Launch();
            if (CurrentGame is { } entry)
            {
                entry.LastLaunched = DateTimeOffset.Now;
                library.TrySave(paths);
            }
            ShowToast(L.Join(L.F($"Starting {GameDisplayName}…"), note));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"Launch failed: {ex.Message}");
            ShowToast(L.F($"The game could not be started: {ex.Message}"), isError: true);
        }
    }

    [RelayCommand]
    private void ChooseSaveFolder()
    {
        var dialog = new OpenFolderDialog { Title = L.F($"Choose the folder that holds your {GameDisplayName} saves") };
        if (SaveFolder is { } current && Directory.Exists(current))
            dialog.InitialDirectory = current;
        if (dialog.ShowDialog() != true)
            return;
        settings.SaveFolders[Profile.Id] = dialog.FolderName;
        SaveSettings();
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void OpenSaveFolder()
    {
        if (SaveFolder is { } folder && Directory.Exists(folder))
            TryOpen(folder);
        else
            ShowToast(L.T("The save folder was not found. Choose it first."), isError: true);
    }

    [RelayCommand]
    private void OpenSaveBackups()
    {
        var folder = paths.SaveBackupDir(Profile.Id);
        Directory.CreateDirectory(folder);
        TryOpen(folder);
    }

    [RelayCommand]
    private async Task BackUpSavesNow()
    {
        if (SaveFolder is not { } saves)
        {
            ShowToast(L.F($"Save backups are not available for {GameDisplayName} yet."), isError: true);
            return;
        }
        string? backup = null;
        if (await RunAsync(L.T("Backing up your saves…"),
                async () => backup = await Task.Run(() => SaveBackups.Create(saves, paths.SaveBackupDir(Profile.Id), DateTime.Now))))
            ShowToast(L.F($"Saves backed up to {backup}."));
        OnPropertyChanged(nameof(SaveBackupsText));
        OnPropertyChanged(nameof(SaveBackupList));
    }

    /// <summary>Puts a save backup back, after a question; the saves of now are backed up first.</summary>
    [RelayCommand]
    private async Task RestoreSaveBackup(string backup)
    {
        if (!EnsureGame() || SaveFolder is not { } saves)
            return;
        if (GameProcess.IsRunning(Game!))
        {
            ShowToast(L.F($"{GameDisplayName} is running. Close the game first, then try again."), isError: true);
            return;
        }
        var made = File.GetLastWriteTime(backup);
        if (!await AskAsync(L.T("Restore saves"),
                L.F($"Put back the saves of {made:G}? Your saves of now are backed up first, so you can go back to them.\n\nIf Steam then asks about a conflict with its cloud saves, choose the files on this PC."),
                L.T("Restore saves")))
            return;
        if (await RunAsync(L.T("Restoring your saves…"),
                () => Task.Run(() => SaveBackups.Restore(backup, saves, paths.SaveBackupDir(Profile.Id), DateTime.Now))))
            ShowToast(L.F($"The saves of {made:G} are back."));
        OnPropertyChanged(nameof(SaveBackupsText));
        OnPropertyChanged(nameof(SaveBackupList));
    }

    [RelayCommand]
    private void OpenModFolder()
    {
        if (!EnsureGame())
            return;
        Directory.CreateDirectory(Game!.ModsPath);
        TryOpen(Game.ModsPath);
    }

    [RelayCommand]
    private void OpenGameFolder()
    {
        if (EnsureGame())
            TryOpen(Game!.RootPath);
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        Directory.CreateDirectory(paths.Root);
        TryOpen(paths.Root);
    }

    [RelayCommand]
    private void OpenLogs()
    {
        Directory.CreateDirectory(paths.LogsDir);
        TryOpen(paths.LogsDir);
    }

    /// <summary>Opens "Report a problem" with the facts about the game, UE4SS and the mods.</summary>
    [RelayCommand]
    private async Task ShowHelpDialog()
    {
        var current = manager;
        var facts = new HelpFacts(Profile, Game, Game is null ? null : Ue4ssRuntime.Detect(Game), installedUe4ssVersion,
            current?.Mods ?? [], [], current?.OtherInstallRoot, paths.LogsDir, IsUe4ssInstalled ? unofficialUe4ssFiles : null,
            RemoteReportText, Update.ReportText);
        string? collected = null;
        await RunAsync(L.T("Collecting the facts…"), async () => collected = await Task.Run(() =>
            HelpReport.Collect(facts with { Unmanaged = current?.UnmanagedFiles() ?? [] })));
        if (collected is not null)
            HelpDialog = new HelpReportViewModel(this, collected);
    }

    internal void CloseHelpDialog() => HelpDialog = null;

    [RelayCommand]
    private void ShowPreRelease() => IsPreReleaseDialogOpen = true;

    [RelayCommand]
    private void ClosePreRelease() => IsPreReleaseDialogOpen = false;

    [RelayCommand]
    private void ShowRemoteInfo() => IsRemoteInfoOpen = true;

    [RelayCommand]
    private void CloseRemoteInfo() => IsRemoteInfoOpen = false;

    /// <summary>Reads the remote data and checks for an app update again, as at start, such as after the connection came up.</summary>
    [RelayCommand]
    private async Task RetryRemote()
    {
        Remote = RemoteSource.Checking;
        await Task.WhenAll(CheckUe4ssManifestAsync(), Update.CheckAsync());
    }

    [RelayCommand]
    private void OpenProjectPage() => TryOpen(AppInfo.ProjectUrl);

    [RelayCommand]
    private void OpenForkPage() => TryOpen(AppInfo.ForkUrl);

    [RelayCommand]
    private void OpenDonatePage() => TryOpen(AppInfo.DonateUrl);

    [RelayCommand]
    private void OpenBackups()
    {
        var folder = paths.BackupDir(Profile.Id);
        Directory.CreateDirectory(folder);
        TryOpen(folder);
    }

    /// <summary>
    /// Settings > Disk space: links the big files of the mods that are on to the manager's copies, for mods turned on
    /// before the manager did that itself; see <see cref="ModManager.FreeSpace"/>.
    /// </summary>
    [RelayCommand]
    private async Task FreeSpace()
    {
        if (!EnsureGame())
            return;
        long? freed = 0;
        if (!await RunAsync(L.T("Freeing up space…"), async () => freed = await Task.Run(manager!.FreeSpace)))
            return;
        ShowToast(freed switch
        {
            null => L.T("No space could be freed: the game's drive cannot keep a file once for two places. That takes a drive formatted as NTFS, which memory cards and portable drives often are not."),
            0 => L.T("Nothing to free: no big mod file takes its space twice."),
            _ => L.F($"Freed {Format.Size(freed.Value)}. The mods work as before."),
        }, isError: freed is null);
    }

    /// <summary>
    /// Settings > Disk space: whether the manager's copies of this game's mods are on another drive than the game.
    /// Then no file can take its space once, and the card offers to move the copies instead of freeing space.
    /// </summary>
    public bool CanMoveLibrary => manager?.LibraryFolderOnGameDrive is not null;

    /// <summary>Settings > Disk space, while <see cref="CanMoveLibrary"/>: what the two drives cost and what the button does.</summary>
    public string? MoveLibraryText => manager is { LibraryFolderOnGameDrive: { } folder }
        ? L.F($"This game is on drive {DriveOf(manager.Game.RootPath)}, and the manager keeps its copies of the mods on drive {DriveOf(manager.LibraryFolder)}, so every mod you turn on takes its space twice. The button moves the copies to {folder}: the manager stays where it is, and your mods do not change.")
        : null;

    /// <summary>Settings > Disk space: where the copies of this game's mods are once they were moved out of the data folder; null while they are in it.</summary>
    public string? LibraryPlaceText => manager is not null && !manager.LibraryFolder.StartsWith(paths.Root, StringComparison.OrdinalIgnoreCase)
        ? L.F($"The manager's copies of this game's mods are in {manager.LibraryFolder}.")
        : null;

    private static string DriveOf(string path) => Path.GetPathRoot(path)!.TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>
    /// Settings > Disk space: moves the manager's copies of this game's mods onto the game's drive, where the big
    /// files of the mods that are on take their space once; see <see cref="ModManager.MoveLibraryToGameDrive"/>.
    /// </summary>
    [RelayCommand]
    private async Task MoveLibrary()
    {
        if (!EnsureGame() || manager!.LibraryFolderOnGameDrive is not { } folder)
            return;
        long freed = 0;
        var moved = await RunAsync(L.T("Moving the mods' copies to the game's drive. With many mods this takes a few minutes…"),
            async () => freed = await Task.Run(manager.MoveLibraryToGameDrive));
        // The mods show where their copies are, and the card what it offers now.
        RefreshMods();
        if (moved)
            ShowToast(L.F($"Moved the mods' copies to {folder}. Freed {Format.Size(freed)}; the mods work as before."));
    }

    /// <summary>
    /// A click on the column the list is already sorted by reverses the order. A new column starts with names A to Z,
    /// the newest installation first, enabled mods first, types A to Z, or problems first.
    /// </summary>
    [RelayCommand]
    private void SortBy(ModSortField field)
    {
        if (field == SortField)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortField = field;
            SortDescending = field == ModSortField.Installed;
        }
        ApplySort();
        settings.ModsSort = SortField.ToString();
        settings.ModsSortDescending = SortDescending;
        SaveSettings();
    }

    [RelayCommand]
    private void DismissToast()
    {
        toastTimer.Stop();
        Toast = null;
        toastAction = null;
    }

    /// <summary>The toast's button, such as Show log.</summary>
    [RelayCommand]
    private void ToastAction()
    {
        var action = toastAction;
        DismissToast();
        action?.Invoke();
    }

    partial void OnSearchTextChanged(string value) => RefreshModsFilter();

    partial void OnSelectedTagChanged(string? value)
    {
        RefreshModsFilter();
        RefreshTagFilters();
    }

    partial void OnStateFilterChanged(ModStateFilter value)
    {
        settings.ModsState = value == ModStateFilter.All ? null : value.ToString();
        SaveSettings();
        RefreshModsFilter();
        RefreshTagFilters();
    }

    private void RefreshModsFilter()
    {
        ModsView.Refresh();
        OnPropertyChanged(nameof(ModsCountText));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
    }

    /// <summary>
    /// Builds the buttons above the list anew, with their counts. A tag no mod has any more shows all mods again; a click
    /// on the active state or tag does too.
    /// </summary>
    internal void RefreshTagFilters()
    {
        var enabled = Mods.Count(mod => mod.Enabled);
        TagFilterItem State(string label, ModStateFilter state)
        {
            var active = StateFilter == state;
            return new TagFilterItem(label, active, new RelayCommand(() => StateFilter = active ? ModStateFilter.All : state));
        }
        StateFilters = [State(L.F($"All ({Mods.Count})"), ModStateFilter.All), State(L.F($"Enabled ({enabled})"), ModStateFilter.Enabled),
            State(L.F($"Disabled ({Mods.Count - enabled})"), ModStateFilter.Disabled)];
        OnPropertyChanged(nameof(HasFilterRow));
        var tags = ModTags.Count(Mods.Select(mod => mod.Record));
        if (SelectedTag is not null && !tags.Any(entry => entry.Tag.Equals(SelectedTag, StringComparison.OrdinalIgnoreCase)))
            SelectedTag = null;
        TagFilterItem Filter(string label, string? tag)
        {
            var active = string.Equals(tag, SelectedTag, StringComparison.OrdinalIgnoreCase);
            return new TagFilterItem(label, active, new RelayCommand(() => SelectedTag = active ? null : tag));
        }
        TagFilters = tags.Count == 0 ? [] : [Filter(L.T("All tags"), null), .. tags.Select(entry => Filter($"{entry.Tag} ({entry.Count})", entry.Tag))];
    }

    /// <summary>By tag, each group of mods also gets a heading; a tag is one group however it is written, as for the tag buttons.</summary>
    private void ApplySort()
    {
        var view = (ListCollectionView)ModsView;
        view.CustomSort = new ModOrder(SortField, SortDescending);
        if (SortField != ModSortField.Tag)
            view.GroupDescriptions.Clear();
        else if (view.GroupDescriptions.Count == 0)
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ModItemViewModel.GroupName), null, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>An arrow on the sorted column; a quiet dash on the other one, so it reads as sortable too.</summary>
    private string SortGlyph(ModSortField field) =>
        field != SortField ? "" : SortDescending ? "" : "";

    /// <summary>
    /// Connects to an install. When enabled mods are still in another install of the game, the
    /// player first moves them here, or keeps the install they are in.
    /// </summary>
    /// <param name="connectedText">Shown once connected, unless mods were moved.</param>
    /// <returns>False when the other install was kept.</returns>
    private async Task<bool> SetGameAsync(GameInstall? install, string? connectedText = null)
    {
        ModManager? next = null;
        if (install is not null && !await RunAsync(L.T("Reading the mod list…"), async () => next = await Task.Run(() => new ModManager(install, paths))))
            return false;
        if (next?.OtherInstallRoot is { } other)
        {
            if (!await MoveModsAsync(next, other))
            {
                // Nothing is connected yet at start, so the install that holds the mods is used from now on.
                if (manager is null && GameLocator.FromFolder(Profile, other) is { } holding)
                {
                    Connect(new ModManager(holding, paths));
                    if (CurrentGame is { } entry)
                    {
                        entry.RootPath = holding.RootPath;
                        library.TrySave(paths);
                    }
                    ShowToast(L.F($"Using {holding.RootPath}, where your mods are."));
                }
                return false;
            }
            connectedText = null;
        }
        Connect(next);
        if (connectedText is not null)
            ShowToast(connectedText);
        return true;
    }

    /// <summary>Asks whether to move the enabled mods from the other install, and moves them.</summary>
    /// <returns>False when the player declined or the move failed; nothing changed then.</returns>
    private async Task<bool> MoveModsAsync(ModManager next, string other)
    {
        var count = next.ModsInOtherInstall.Count;
        if (!await AskAsync(L.T("Move your mods"),
                L.Plural(count,
                    "{0} enabled mod is still installed in another folder of {1}:\n\n{2}\n\nMove it to {3}? The mod files are removed from the other folder and installed in this one. Close the game first.\n\nKeep the other folder to go on using it.",
                    "{0} enabled mods are still installed in another folder of {1}:\n\n{2}\n\nMove them to {3}? The mod files are removed from the other folder and installed in this one. Close the game first.\n\nKeep the other folder to go on using it.",
                    GameDisplayName, other, next.Game.RootPath),
                L.T("Move mods"), L.T("Keep the other folder")))
            return false;
        IReadOnlyList<ModRecord> stayed = [];
        if (!await RunAsync(L.T("Moving mods…"), async () => stayed = await Task.Run(next.MoveHere)))
            return false;
        var moved = L.Plural(count, "Moved {0} mod to {1}.", "Moved {0} mods to {1}.", next.Game.RootPath);
        ShowToast(stayed.Count == 0
                ? moved
                : L.Join(moved, L.F($"{string.Join(", ", stayed.Select(m => $"\"{m.Name}\""))} stayed disabled, because another file of the same name is in the way.")),
            isError: stayed.Count > 0);
        return true;
    }

    private void Connect(ModManager? next)
    {
        manager = next;
        Game = next?.Game;
        Log.Info(Game is null
            ? $"{Profile.DisplayName} was not found."
            : $"{Profile.DisplayName} at '{Game.RootPath}' ({Game.Store}); mods folder '{Game.ModsPath}'.");
        CheckGameBuild();
        ue4ssErrors = null;
        unofficialUe4ssFiles = null;
        RefreshMods();
        if (Game is { } game)
        {
            _ = ReadUe4ssErrorsAsync(game);
            _ = CheckUe4ssBuildAsync();
        }
    }

    /// <summary>
    /// Notices a game update by the store's build id. With mods enabled, Home says so until the player
    /// confirms; otherwise the new build is just remembered.
    /// </summary>
    private void CheckGameBuild()
    {
        previousBuild = null;
        if (Game?.BuildId is not { } build || !settings.GameBuilds.TryGetValue(Profile.Id, out var known) || known == build
            || manager is null || !manager.Mods.Any(m => m.Enabled))
        {
            RememberBuild();
            return;
        }
        previousBuild = known;
        Log.Info($"{Profile.DisplayName} was updated from '{known}' to '{build}'.");
    }

    [RelayCommand]
    private void DismissGameUpdate()
    {
        previousBuild = null;
        RememberBuild();
        OnPropertyChanged(nameof(IsGameUpdated));
    }

    private void RememberBuild()
    {
        if (Game?.BuildId is not { } build
            || (settings.GameBuilds.TryGetValue(Profile.Id, out var known) && known == build))
            return;
        settings.GameBuilds[Profile.Id] = build;
        SaveSettings();
    }

    private void RefreshMods()
    {
        Mods.Clear();
        var marked = new List<ModItemViewModel>();
        if (manager is not null)
        {
            if (isRecommendedKnown)
                manager.MarkRecommended(RecommendedWanted());
            foreach (var mod in manager.Mods)
            {
                var item = new ModItemViewModel(this, mod, manager.LibraryFolderOf(mod));
                if (mod.Recommended)
                    marked.Add(item);
                else
                    Mods.Add(item);
            }
        }
        PlaceRecommended(marked);
        RefreshTagFilters();
        try
        {
            UnmanagedCount = manager?.UnmanagedFiles().Count ?? 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The mods folder could not be read: {ex.Message}");
            UnmanagedCount = 0;
        }
        RefreshKeptDownloads();
        SweepPackages();
        ue4ss = Game is null ? null : Ue4ssRuntime.Detect(Game);
        installedUe4ssVersion = manager?.InstalledUe4ssVersion;
        OnModsChanged();
        // Every summary on every page derives from the game and the mod list.
        OnPropertyChanged(string.Empty);
    }

    internal bool EnsureGame()
    {
        if (Game is not null && manager is not null)
            return true;
        ShowToast(L.F($"Locate {GameDisplayName} first: Settings > Locate game folder."), isError: true);
        return false;
    }

    /// <summary>Runs work behind the busy overlay. A failure becomes a message instead of a crash.</summary>
    internal async Task<bool> RunAsync(string text, Func<Task> action)
    {
        BusyText = text;
        IsBusy = true;
        try
        {
            await action();
            return true;
        }
        catch (ChangedFilesException ex)
        {
            Log.Warn(ex.Message);
            ShowToast(L.Message(ex), isError: true, L.T("Keep my version"), () => _ = KeepChangedFilesAsync(ex.ModIds));
        }
        catch (ModException ex)
        {
            Log.Warn(ex.Message);
            ShowToast(L.Message(ex), isError: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Error(text, ex);
            ShowToast(L.F($"Something went wrong: {ex.Message}"), isError: true);
        }
        finally
        {
            IsBusy = false;
        }
        return false;
    }

    private async Task<bool> AskAsync(string title, string message, string confirmText, string? cancelText = null, double width = 480)
    {
        Confirm = new ConfirmViewModel(title, message, confirmText, cancelText ?? L.T("Cancel"), width);
        var accepted = await Confirm.Result;
        Confirm = null;
        return accepted;
    }

    /// <summary>Asks for a text in the themed overlay; null when the player cancels.</summary>
    private async Task<string?> AskTextAsync(string title, string message, string confirmText, string text)
    {
        Confirm = new ConfirmViewModel(title, message, confirmText, L.T("Cancel"), input: text);
        var accepted = await Confirm.Result;
        var answer = Confirm.InputText;
        Confirm = null;
        return accepted ? answer : null;
    }

    /// <summary>A dialog, the busy screen or the drop target covers the window.</summary>
    internal bool HasOverlay => IsBusy || IsDragOver || InstallDialog is not null || Ue4ssGuide is not null
        || Confirm is not null || HelpDialog is not null || ResetDialog is not null || SettingsEditor is not null || ModDetails is not null
        || ModSets is not null || Update.IsDialogOpen || Update.IsChangelogOpen || IsPreReleaseDialogOpen || IsRemoteInfoOpen || RecommendedNotes is not null || RecommendedThanks is not null || UnmanagedRows is not null;

    /// <summary>The newest app version the banner at start announced; see <see cref="AppSettings.AnnouncedUpdate"/>.</summary>
    internal string? AnnouncedUpdate
    {
        get => settings.AnnouncedUpdate;
        set
        {
            settings.AnnouncedUpdate = value;
            SaveSettings();
        }
    }

    /// <summary>See <see cref="AppSettings.ShownChangelog"/>.</summary>
    internal string? ShownChangelog
    {
        get => settings.ShownChangelog;
        set
        {
            settings.ShownChangelog = value;
            SaveSettings();
        }
    }

    /// <summary>See <see cref="AppSettings.HideChangelog"/>.</summary>
    internal bool HideChangelog
    {
        get => settings.HideChangelog;
        set
        {
            settings.HideChangelog = value;
            SaveSettings();
        }
    }

    /// <summary>
    /// See <see cref="AppSettings.ShowAdultContent"/>; the box in Settings. Turning it on asks first, and it stays off
    /// unless the player confirms.
    /// </summary>
    public bool ShowAdultContent
    {
        get => settings.ShowAdultContent;
        set
        {
            if (value != settings.ShowAdultContent)
                _ = SetAdultContentAsync(value);
        }
    }

    private async Task SetAdultContentAsync(bool show)
    {
        if (!show || await AskAsync(L.T("Show adult content?"),
                L.T("When this is on, Browse mods also lists the mods that Nexus Mods marks as adult content.\n\nTurn it on only when all of this is true:\n•  You are 18 or older.\n•  You are not in mainland China, and the law where you live allows you to view such content.\n•  You know this content comes from Nexus Mods and not from this app, and you alone answer for viewing it.\n\nIn mainland China, leave this off. You can turn it off again in Settings at any time."),
                L.T("I confirm, turn it on"), width: 560))
        {
            settings.ShowAdultContent = show;
            SaveSettings();
            browse?.AdultContentChanged();
        }
        OnPropertyChanged(nameof(ShowAdultContent));
    }

    /// <summary>See <see cref="AppSettings.BrowseSort"/>.</summary>
    internal NexusSort BrowseSort
    {
        get => settings.BrowseSort;
        set
        {
            settings.BrowseSort = value;
            SaveSettings();
        }
    }

    /// <param name="actionText">A button in the toast, which runs <paramref name="action"/>; the toast then stays longer.</param>
    internal void ShowToast(string text, bool isError = false, string? actionText = null, Action? action = null)
    {
        Toast = new ToastMessage(text, isError, action is null ? null : actionText);
        toastAction = action;
        toastTimer.Stop();
        toastTimer.Interval = TimeSpan.FromSeconds(action is not null ? 30 : isError ? 12 : 6);
        toastTimer.Start();
    }

    private void TryOpen(string path)
    {
        try
        {
            Shell.Open(path);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            ShowToast(L.F($"'{path}' could not be opened: {ex.Message}"), isError: true);
        }
    }

    /// <summary>Where the window was when it last closed; see <see cref="AppSettings.Window"/>.</summary>
    internal WindowPlacement? WindowPlacement => settings.Window;

    /// <summary>Remembers where the window is as the app closes. A failure is only logged: no one would see a note.</summary>
    internal void RememberWindow(WindowPlacement placement)
    {
        settings.Window = placement;
        try
        {
            settings.Save(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The window's place could not be saved: {ex.Message}");
        }
    }

    private void SaveSettings()
    {
        try
        {
            settings.Save(paths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Settings could not be saved.", ex);
            ShowToast(L.F($"Settings could not be saved: {ex.Message}"), isError: true);
        }
    }
}
