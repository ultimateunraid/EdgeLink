# Changelog

Each version's section becomes the notes of its GitHub release, and EdgeLink shows those notes on the Edge before you upgrade. Keep the heading format `## <version>`.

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
