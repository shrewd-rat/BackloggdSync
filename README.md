# BackloggdSync

A [Playnite](https://playnite.link/) extension that syncs your library with [Backloggd](https://backloggd.com/): view and update your game statuses, and sync your playtime, directly from within Playnite.

BackloggdSync started as a fork of [Backloggd Status](https://github.com/reubensinha/PlayniteBackloggdStatus) by reubensinha (MIT). It's a separate add-on with its own ID, so the two can't conflict — but you should only keep one of them enabled. On first start, BackloggdSync offers to import your existing game links and status mappings from Backloggd Status.

> **Not affiliated with Backloggd.** Backloggd has no public API; this add-on works by using the website in a hidden browser signed in as you.

## Screenshots

| Context menu | Search dialog | Settings |
| --- | --- | --- |
| ![Context menu](docs/img/context_menu.png) | ![Search dialog](docs/img/search_dialog.png) | ![Settings page](docs/img/settings.png) |

## Features

- Link any Playnite game to its Backloggd page via a built-in search dialog
- Set or unset **Playing**, **Backlog**, and **Wishlist** statuses from the game context menu
- Set a **Played** sub-status: Played, Completed, Retired, Shelved, or Abandoned
- Remove a Played sub-status
- **Refresh Status** for a single game, or **Sync All** to pull current Backloggd state for your entire library
- Active statuses are marked with ✓ in the context menu
- Optional auto-sync on Playnite startup
- **Status Mapping**: Map Playnite's built-in completion Status to Backloggd's
- **Playtime sync**: set the Time Played of a game's CURRENT Backloggd log to exactly Playnite's playtime, after closing a game or on demand

## Requirements

- [Playnite](https://playnite.link/) 6.x
- A [Backloggd](https://backloggd.com/) account

## Installation

### From the Playnite Addon Browser (recommended)

1. Open Playnite and go to **Main Menu → Add-ons…**
2. Search for **BackloggdSync** under the Generic section.
3. Click **Install**.

### Manual install

1. Download the `.pext` file from the [Releases](https://github.com/slick-rat/BackloggdSync/releases) page.
2. Drag the file onto the Playnite window, or open it with Playnite, to install.

## Getting Started

### 1. Sign in

Open the extension settings (**Main Menu → Add-ons… → Extensions settings → Generic → BackloggdSync → Account**) and click **Sign In**. A browser window will open — log into your Backloggd account and the window will close automatically.

### 2. Link a game to Backloggd

Right-click any game in your library and choose **BackloggdSync → Link to Backloggd…**. A search dialog will appear with results from Backloggd. Select the correct entry to link it.

### 3. Update status

Right-click a linked game and use the **BackloggdSync** submenu to set or change its status. Status changes are applied to Backloggd in real time (allow a few seconds for each change).

## Playnite Completion status syncing

Open the extension settings and enable **Status Mapping**. Use the table to pick what each Playnite Completion Status should set on Backloggd — for example, map "Playing" to `Playing: On`, `Backlog: Unchanged`, `Wishlist: Off`. Once configured, changing a linked game's Completion Status in Playnite automatically updates the Backloggd Status (this can be turned off), or you can review and apply it to your whole library at once with **Apply Mappings Now**.

To sync the other direction, use **Pull from Backloggd**: map each Backloggd status to a Completion Status, then click **Pull from Backloggd Now** to update Playnite from your current Backloggd state.

## Playtime syncing

BackloggdSync sets the **Time Played** of a game's **CURRENT** log on Backloggd (the one the log editor marks as CURRENT) to exactly the playtime Playnite has recorded, to the minute. It syncs, it doesn't add: if Playnite has less time than Backloggd, the Backloggd time goes down.

- **After closing a game**: BackloggdSync asks whether to sync the new playtime (with a *Never ask again* option). Choose *Always ask*, *Sync playtime automatically* or *Off* in **Settings → Playtime**. Sessions shorter than a minute are ignored.
- **One game**: right-click it → **BackloggdSync → Push playtime to Backloggd**.
- **All linked games**: **Main Menu → Extensions → BackloggdSync → Push playtime for all linked games**, or the button in **Settings → Playtime**. It checks every game first and shows what would change, including any games whose time would go down, before saving anything.

Skipped games:
- **Logs with "Sync sessions" on.** Their time is the sum of their journal days, and BackloggdSync only writes a log's total time, not journal days. Turn off Sync sessions for that log on Backloggd if you want BackloggdSync to manage it.
- **Games with no log on Backloggd yet.** Create a log on Backloggd first.
- **Games with no playtime in Playnite.**

For games from launchers like Steam, Playnite imports the playtime from the launcher, so the synced time matches what the launcher counted.

## Settings

Settings are split into tabs, with sections listed on the left.

| Tab → Section | Setting | Description |
| --- | --- | --- |
| BackloggdSync → Account | Sign In / Sign Out | Authenticate with your Backloggd account. Explains how the login is used. |
| BackloggdSync → Sync | Sync status on Playnite startup | Read the Backloggd status of every linked game when Playnite opens (read-only) |
| BackloggdSync → Sync | Sync All Now | The same, right now |
| BackloggdSync → Status → Backloggd | Status mapping | Per Completion Status, set the desired Playing / Backlog / Wishlist / Played state on Backloggd |
| BackloggdSync → Status → Backloggd | Automatically apply | Push the mapped status to Backloggd as soon as a linked game's Completion Status changes |
| BackloggdSync → Status → Backloggd | Apply Mappings Now | Previews, then pushes, status mappings to every linked game |
| BackloggdSync → Backloggd → Status | Pull mapping | Map each Backloggd status to a Playnite Completion Status |
| BackloggdSync → Backloggd → Status | Pull from Backloggd Now | Previews, then pulls, Backloggd status into Playnite for every linked game |
| BackloggdSync → Playtime | After closing a game | *Always ask*, *Sync playtime automatically* or *Off* |
| BackloggdSync → Playtime | Push Playtime for All Linked Games | Previews, then pushes, playtime for every linked game |
| Linked games | Linked games | All linked games with their current status; unlink from here |
| Debug → Logging | Enable debug logging | More detail in `extensions.log`; also shows a before/after report after applying or pulling mappings |
| Debug → Diagnostics | Collect Diagnostics | Checks the connection to Backloggd and your sign-in |

## Known Limitations

- Games must be linked to Backloggd manually; there is no automatic title matching.
- Playtime sync can't create a new log yet: games need an existing log on Backloggd.
- Each status update makes a live request to Backloggd and takes approximately 3–6 seconds; applying a mapping that changes multiple dimensions (Playing/Backlog/Wishlist/Played) makes one request per dimension. So large libraries can take a long time when applying changes.

## Development

### Branches

| Branch | Purpose |
| --- | --- |
| `master` | Released code only. Every commit on `master` is a tagged release. |
| `dev` | Day-to-day work. Feature branches (e.g. `feature/playtime`) branch off `dev` and merge back into it. |

### Versioning

Versions use `MAJOR.MINOR.PATCH` (e.g. `0.4.0`) and continue from the original Backloggd Status releases (`v0.1.0` … `v0.3.0`), so BackloggdSync starts at `0.4.0`.

- **PATCH** (`0.4.0` → `0.4.1`): bug fixes only.
- **MINOR** (`0.4.0` → `0.5.0`): new features, e.g. play-time sync.
- **MAJOR**: stays `0` until the add-on is considered stable; `1.0.0` after that.

The version lives in **one place**: the `Version:` line in [extension.yaml](extension.yaml). The build reads it and stamps it into the DLL (`StampVersionFromExtensionYaml` in the `.csproj`), so don't set `AssemblyVersion` in `AssemblyInfo.cs`.

### Releasing `X.Y.Z`

1. On `dev`: set `Version: X.Y.Z` in `extension.yaml` and add a new entry at the top of `Packages` in [manifests/Generic_BackloggdSync.yaml](manifests/Generic_BackloggdSync.yaml) (version, date, changelog, `PackageUrl` ending in `vX.Y.Z/BackloggdSync_v_X_Y_Z.pext`). Commit.
2. Merge `dev` into `master` (pull request on GitHub).
3. Tag the merge on `master` and push the tag:
   ```
   git checkout master && git pull
   git tag -a vX.Y.Z -m "BackloggdSync X.Y.Z"
   git push origin vX.Y.Z
   ```
4. Build Release on Windows, zip the `bin/Release` output as `BackloggdSync_v_X_Y_Z.pext`, and attach it to a GitHub Release for tag `vX.Y.Z`.

## Contributing

Pull requests are welcome.

## License

[MIT](LICENSE.txt)
