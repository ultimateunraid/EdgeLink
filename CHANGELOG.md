# Changelog

Each version's section becomes the notes of its GitHub release, and EdgeLink shows those notes on the Edge before you upgrade. Keep the heading format `## <version>`.

## Unreleased

### New
- **EdgeLink finds World of Warcraft on any drive.** It now looks at the running game, the registry, Battle.net's own records, Windows' installed apps and common folders on every fixed drive, not just Program Files.
- **WoW folder page in setup:** shows the folder it found, or asks you to browse to it when there is none. Folders without WoW in them are refused, and you can skip the addon.
- **Choose WoW folder...** in the tray menu. Your choice is remembered for updates and uninstalling.

### Fixed
- Setup no longer finishes quietly when the addon could not be installed: it tells you, and after a silent update the tray icon does.

## 1.9.2

### Fixed
- **Item icons now come from WoW Forever's own item data.** Forever-only items (Warding Candle, Basic Campfire Kit, Waylaid Crates, farm seeds and so on) showed initials instead of an icon, and some older items could show their Classic-era icon. EdgeLink now asks for Forever's data first, then Classic, then retail. The icon cache is cleared once on first start so every icon is fetched again; this happens in the background as you open tabs.

## 1.9.1

### New
- **Item icons for gathering nodes on the map:** herb and ore nodes now show the herb or ore itself (Peacebloom, Copper Ore and so on) instead of a coloured dot, with a green or copper border so herbs and ore still stand apart. The addon learns the item from what each node drops; nodes you learned before this version use a built-in list of Classic, Burning Crusade and Wrath herbs and ores until you gather them again. Fishing spots and treasure keep their symbols.
- **Check for updates** in the tray menu: asks GitHub right away and always answers — it offers the new version with its notes, says you're up to date, or tells you why the check failed. Works even with `CheckUpdates=false`.
- **Brightness, contrast and gamma check:** WoW applies these to the whole picture, so anything but the defaults changes the strip's colours and the Edge stops updating. The addon now warns in chat when they aren't at their defaults, and `/edgelink picture reset` puts them back.

### Changed
- Diagnostics are calmer and more accurate: a strip that looks off for a moment (loading screen, `/reload`, UI fading) is re-checked before EdgeLink blames a colour filter, and the advice now points at in-game filters and injectors instead of Windows HDR or night light (tested: Windows display settings don't affect EdgeLink); "no strip read for…" counts from when WoW started, not from an earlier session; an unchanged result is logged three times and then checked every 30 minutes; and Windows refusing a capture while the screen is locked is logged as harmless.

## 1.9.0

### Security
- **Updates fail closed:** EdgeLink installs an update only when GitHub published its SHA-256, the setup program is code-signed, and it is signed by the same publisher as the running copy (revocation is checked too). Unsigned copies of EdgeLink no longer install updates themselves; they open the download page instead.
- **You approve every upgrade:** tapping **Upgrade now** on the Edge opens a confirmation on your main screen. Nothing downloads until you click Yes.
- **Local bridge hardened:** EdgeLink only answers requests addressed to `localhost`, `127.0.0.1` or `[::1]` on its own port (blocks DNS-rebinding attacks), and other websites can no longer read your character data.
- **Removed `UpdateToken`** (the repository is public). `UpdateFeed` must now be an `https` address.
- **Release builds:** signing runs in separate jobs that never execute test or build code, all GitHub Actions are pinned, and a version tag fails instead of publishing unsigned unless `ALLOW_UNSIGNED_RELEASE` is set.

### New
- **Save diagnostic report** (tray menu): saves a folder with `report.txt` and images of the four strip corners, ready to send when EdgeLink can't read the game. The report covers your displays (scaling, HDR), the WoW window, where the addon is installed, and the recent log.
- **The tray says why it's waiting:** instead of only "waiting for the EdgeLink addon", the status now names the likely cause when EdgeLink can find one, for example "WoW's picture can't be captured", "strip colours changed (HDR?)" or "no strip on screen".

### Changed
- `edgelink.log` now records what's needed to diagnose a problem: Windows version, DPI awareness, each monitor's scaling and HDR state, the WoW window it found (client folder, size, monitor, windowed or fullscreen), whether the addon is in that client and was added after WoW started, read errors per minute, and a capture check that runs when nothing has been read for a while. Each item is logged on a change or at most once a minute.
- When the log reaches 1 MB, it's kept as `edgelink.old.log` instead of being deleted.
- Installing the addon now logs every folder searched and warns when the running WoW isn't in one of them.

### Fixed
- `/edgelink` help is readable again: WoW was treating the `|` between options as colour, texture and newline codes, which ate parts of the command list. The help is now one command per line and shows which corner the strip is in.

### Note for existing installs
Copies installed from unsigned releases cannot update themselves any more. Install the first signed release by hand once; updates after that are automatic again.

## 1.8.0

### New
- **Updates from the Edge:** when a new version is out, tap the gold version tag to see what changed in every version since yours, then choose **Upgrade now**, **Later** or **Skip**. EdgeLink downloads the setup program from GitHub, checks it against GitHub's checksum, installs it and restarts by itself. Type `/reload` in WoW afterwards to load the new addon.
- **Version tag:** the panel shows which version you are running. Tap it to see the widget, companion and addon versions; it turns amber if they don't match.
- **Friends on the map:** group members show as class-coloured dots you can route to, and online friends and Battle.net friends are counted on the zone they are in. `/edgelink friends off` turns it off.

### Changed
- The tray menu's "Update available" item now shows the notes and can install the update too.

## 1.7.0

### New
- Trainers and services from Polestar on the map, with a **Trainer** button per profession and **Buy from** for missing reagents.
- Auction values from Auctioneer as well as Auctionator.
- Header chips: Hearthstone cooldown, rested XP, new mail, repair estimate; **Auto tabs** switch to the matching tab when a vendor, bank, profession window or flight map opens.
- `/edgelink corner` moves the pixel strip to another corner of the game window.
- Gathering loop for learned herb and ore nodes; quests ready to hand in grouped at the top.
