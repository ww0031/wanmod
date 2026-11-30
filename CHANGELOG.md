# Changelog

What changed in each release of UE MM, newest first: one short line per change.
The app shows this list (the **Changelog** link in the sidebar's update box), so
every release adds its section at the top, as `## <version> (<yyyy-mm-dd>)`.

## 3.7 (2026-11-30)
- When the game and the manager are on different drives, Settings now has "Move to the game's drive" under "Disk space": one click moves the manager's copies of that game's mods there, and from then on the big files of your mods take their space once. The manager does not have to be installed again

## 3.6 (2026-11-30)
- The big files of your mods no longer take their space twice: when the manager and the game are on the same drive, they take it once. For mods that were already on, click "Free up space" once in Settings, under "Disk space"
- Installing a pack that brings mods you also installed on their own: turning those mods off is now enough, you no longer have to uninstall them

## 3.5 (2026-11-26)
- Downloads now wait in line and run one at a time, so they no longer share the speed; the bottom right shows the order, and you can move one to the front
- A download can be paused and continued; one that failed stays in the list, and "Try again" goes on where it stopped, with no need to click on the site again
- Mods page: the new "Group by tag" puts the mods with the same tag together; a mod with no tag goes by its category on Nexus Mods
- Settings: a new switch, "Show adult content in Browse mods"; it is off by default and asks before it turns on

## 3.4 (2026-11-26)
- Black Myth: Wukong, WUCHANG: Fallen Feathers and Stellar Blade: installing UE4SS now takes the build made for the game. The general build, installed until now, closed these games right after they started
- If the general build is already in the game: click "Update to…" on the Loaders page, and the game's own build replaces it
- Black Myth: Wukong: "Launch game" now starts the game with -fileopenlog, which it needs to load mods, so you no longer enter it in Steam

## 3.3 (2026-11-20)
- Browse: the next mods load by themselves when you scroll to the end, with no click on "Load more"
- Browse: the order you chose last time is kept
- Drag the Nexus Mods link of a mod from your browser into the window, or copy it and press Ctrl+V in the window, and the import starts
- Changelog: this window opens once after every update. "Do not show again" holds for the current version only

## 3.2 (2026-11-20)
- Choose parts again: the window now ticks only the options that are in the game, not every option
- A mod that comes with its own copy of UE4SS is now installed as a mod and shows in the mod list. The UE4SS in it is left out, so the one in your game stays as it is, and the install window says so

## 3.1 (2026-11-20)
- Touch screens: swipe with a finger to scroll every list and page, which makes the app easier to use on a handheld PC
- Games the scan finds show their Chinese name when they have one
- Mod details: the new "Choose parts again" button lets you pick other options of a mod from Nexus after it is installed, such as another style
- A mod from Nexus with several options keeps its download, so choosing again needs no new download; the download is deleted once you uninstall or update the mod
- Report a problem: the new "Report on GitHub" button copies the report and opens the page where you post it to the author; this needs a GitHub account
- Fixed: on a small screen, the Save and Cancel buttons were out of view after clicking Edit in the mod details
- Fixed: "Copy report" sometimes said the clipboard is in use and copied nothing

## 3.0 (2026-11-19)
- Now manages the mods of every game, not only Phantom Blade Zero: the new game library finds the games of Steam and Epic by itself, with their covers and the last played first. Search them, or add a game by its folder
- Games made with Unreal Engine get everything the app does for Phantom Blade Zero; other games get a simple mode that puts a download into the game folder as it is, and takes it out again cleanly
- Each game finds its own page on Nexus by itself, so browsing, one-click install and updates work for it too
- Right-click a game to rename it, give it your own cover, or take it off the list
- A game without a cover finds one by itself in the Steam store
- The background now shows a picture of the game you opened
- Mod texts from Nexus can now also be translated by Tencent Translate, which works in mainland China. It is picked by itself there, and you can choose the service in Settings
- A new name, 万模 WanMod, and a new app icon
- Thank you for your support on afdian: 爱发电用户_fd470, 爱发电用户_f6ace, 爱发电用户_205bb

## 2.3 (2026-11-12)
- Fixed: when the .NET runtime on the PC was damaged, the app closed at once without a word. It now says so and offers to download Microsoft's repair

## 2.2 (2026-11-12)
- Mods you downloaded but did not install stay after a restart. They show on the Mods page: click Install to add one, or Delete if you no longer want it
- Fixed: after the PC was turned off and on again, the app sometimes did not open and said it "does not answer"
- Clicking the app several times while it opens no longer says it "does not answer"; the open window shows instead
- Opened straight from a zip or rar file, the app asks you to extract it first, or it stops opening after a restart

## 2.1 (2026-11-12)
- The Mods page shows each mod as a card with its picture and summary from Nexus, as the Browse page does; switch between Preview and Compact above the list
- Mods from Nexus are named in your language; an installed mod whose name is still the site's English name takes it too, and a name you chose stays
- The changelog opens by itself on first use and after each update, with a button to donate any amount on afdian; tick "Do not show again" to turn it off

## 2.0 (2026-11-11)
- New Browse mods page: browse, search and sort this game's Nexus mods, preview a mod and install it with one click; adult mods are never shown
- Mod names, summaries, descriptions and changelogs from Nexus are translated with a free online translator; switch back to the original text at any time
- Simpler layout: the mod loader offers and warnings moved to the new Loaders page, and the Mods and Home pages show less
- Donate to the author: a button in the sidebar and on the About page opens the afdian page of the author of this modified version

## 1.6.1.2 (2026-11-08)
- A file of the same name that the manager did not install, such as a mod copied in by hand, no longer stops an install or update: it moves to the backups first
- A download is kept until its mod is in: after a cancelled install window or a failed install, Update installs it without a new download

## 1.6.1.1 (2026-11-08)
- Modified version of UE MM 1.6.1 by KintaroModding and contributors, with a name of its own: 影之刃模组管理器
- Import a mod by pasting its Nexus Mods link
- Installed Nexus mods are checked for updates at start; update one mod or all of them with one click, and each keeps its name
- Nexus Mods API key in Settings; free accounts download with Mod Manager Download or Slow download on the mod page, which hands the file to the manager
- Downloads run in the background, with their progress at the bottom right; a finished download installs by itself and its file is then deleted
- The install window opens only when there is something to choose
- A missing Mods Menu or PBZModLoader gets a button to install it, right below the error
- No Donate or Discord buttons; app updates come from this version's own releases on GitHub

## 1.6.1 (2026-11-07)
- Open mod page in each mod's row and details, for a mod whose download kept the mod site's file name; the app reads the mod's number from that name, with no network
- Mods installed with an older version get the link too; other mods show "No mod page", and the mods on the card show neither
- A second download of the same file, whose name ends in (1), now also gets its name and version
- Not possible yet: a real update check. It needs access to the mod site's API, which still waits for approval, so Open mod page is the most the app can do for now

## 1.6.0 (2026-11-07)
- Mods Menu and PBZModLoader can be installed together: Mods Menu 0.9.0 and PBZModLoader 2.1.0 or newer run side by side
- A warning when a known older version of either would cause problems, and PBZModLoader's hid entry stays out beside Mods Menu
- Show files lists the files in the mods folder that the manager did not install
- The UE4SS window shows its note on which release to take only for a download by hand

## 1.5.9 (2026-11-07)
- Filter the mod list by All, Enabled or Disabled; Enabled hides the disabled mods
- Sort the list by Status, Type and Integrity too, not only by name and date
- Tag suggestions under the Tags field: your own tags and common ones, narrowed as you type; Tab completes

## 1.5.8 (2026-11-07)
- Same file names as an installed mod: the install window asks whether to update it or keep both
- Keep both puts the new mod in a folder of its own in ~mods, with a note that only one style may show
- Donate button above the Discord button: fully optional, and its X removes it for good (the About page keeps it)

## 1.5.7 (2026-11-06)
- Tags for your mods: add them at install or with the Add tag button, then filter the list with one click
- An X in the search boxes clears the text, and so does Esc
- Mods with loose files below the game's project folder install whole, such as the images of Quest Navigation
- Mods for PBZModLoader also install from a zip without the ProjectPBZ folder on top
- A .sig file goes with its pak, and a file such as license.json or notice.ini is no longer taken for a document
- The install window warns when a file stays out that the mod may need
- The install window warns about a mod with only a main.ts: PBZModLoader 2.0 cannot use it
- A clearer message when a download has no mod files

## 1.5.6 (2026-11-05)
- PBZModLoader on the recommended card: its own fix for pak mods, no UE4SS needed (thanks, LKF)
- UE4SS C++ BYPASS stays on the card as an extra download
- Upgrade from a PBZModLoader installed by hand: old files go to a backup, mods and settings stay
- Mods for PBZModLoader install, and a zip with a copy for two loaders installs only one copy
- A script mod waits until its loader is installed
- Mods Menu and PBZModLoader: only one of them at a time
- A mod that only shares a file with another mod no longer replaces it
- Scripts named like install.js or notice.js are no longer left out
- No more note before installing Game files or Exe files mods
- Install problems always stay in view; long file notes wrap

## 1.5.5 (2026-11-04)
- Script mods: files below Content/JavaScript now install, such as Mods Menu
- Refresh button on the Mods page, to check the mods folder again without a restart
- Game files and Exe files mods have a blue row, and a new one shows a short note before it installs
- The window no longer goes below its start size

## 1.5.4 (2026-11-04)
- Blue UPDATE on the Mods entry in the sidebar when the recommended mod has a new version

## 1.5.3 (2026-11-04)
- Recommended mod in its own card at the top of the Mods page, with an update check at every start
- One click installs it, and installs or updates UE4SS when the mod needs it
- First mod: UE4SS C++ BYPASS brings script-based pak mods back after the game's new script check (experimental)
- Technical notes on the card: how the mod works and where its source code is

## 1.5.2 (2026-11-03)
- Data, app updates and UE4SS downloads from Cloudflare first, GitHub as backup
- Remote box in the sidebar: where the data came from, with a short explanation
- "Try again" in that window when no data came at start
- Help reports name where the data and the update check came from
- Traditional Chinese: "Open exe folder" names the right folder (thanks, CooperZhuang)

## 1.5.1 (2026-11-02)
- Open folder links in the mod details: each folder of a mod opens in the game

## 1.5.0 (2026-11-02)
- Traditional Chinese (thanks, CooperZhuang)
- More natural Simplified Chinese texts (thanks, CooperZhuang)
- Traditional Chinese in a Taiwan font
- UE4SS log in tabs: UE4SS, Mods and Unnamed
- Known harmless UE4SS lines no longer count as errors
- Keep my version: a mod file changed outside the manager no longer blocks the mod
- Same title size on every page; long contributor lines wrap

## 1.4.1 (2026-11-01)
- Changelog link in the update box: what changed in each version
- A file another program holds gets a clear message, not an error (thanks, CooperZhuang)

## 1.4.0 (2026-11-01)
- Key binding and config files in the game's own folders (thanks, CooperZhuang)
- ReShade, RenoDX and other loader mods next to the game's exe
- The game's own files kept and put back; saves never touched
- A settings .txt next to a pak installs in any folder
- Install window shows where files go and names what it skips

## 1.3.2 (2026-11-01)
- Rename installed mods: blue Edit box in the mod details
- "Optional" hint translated

## 1.3.1 (2026-10-31)
- UE4SS mods with Scripts/config.json get the settings editor

## 1.3.0 (2026-10-31)
- Vietnamese
- Warning for an unofficial UE4SS build
- Mod names stay visible in a narrow window
- More natural Chinese texts

## 1.2.2 (2026-10-30)
- UE4SS folders without code install as they are, for mod settings pages

## 1.2.1 (2026-10-30)
- UE4SS mods with shared Lua libraries install completely
- File tree button for each mod
- Clear deletes the UE4SS log
- Update notes shown formatted

## 1.2.0 (2026-10-30)
- Mod details with every file a mod placed
- Mod sets: turn groups of mods on with one click
- Test the game without mods
- Restore a save backup
- Own settings editor with colours; a .txt next to a pak counts as settings
- UE4SS errors: note when the game closes, red mark in the list, log search
- Simplified Chinese (thanks, Null993)
- Window opens where it was; Ctrl+F and F5

## 1.1.1 (2026-10-29)
- Settings files next to a pak (.json, .ini and more) install with it
- Cleaner names for downloaded mods

## 1.1.0 (2026-10-29)
- First full release
- UE4SS for Phantom Blade Zero with one click
- UE4SS updates keep the settings you changed
- Finds the game's exe with another name, as on other stores

## 1.0.1 (2026-10-29)
- Folders of the released game (Steam)
- Save backups
- Locate game folder accepts only the game's folder

## 1.0.0 (2026-10-28)
- First pre-release
