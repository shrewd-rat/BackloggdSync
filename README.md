# BackloggdSync

A [Playnite](https://playnite.link/) extension that syncs your library with [Backloggd](https://backloggd.com/): view and update your game statuses, and sync your playtime, directly from within Playnite.

BackloggdSync started as a fork of [Backloggd Status](https://github.com/reubensinha/PlayniteBackloggdStatus) by reubensinha (MIT). It's a separate add-on with its own ID, so the two can't conflict — but you should only keep one of them enabled. On first start, BackloggdSync offers to import your existing game links and status mappings from Backloggd Status.

> **Not affiliated with Backloggd.** Backloggd has no public API; this add-on works by using the website in a hidden browser signed in as you.

## Screenshots

*Taken with version 0.6.0. Later versions may look slightly different.*

| Context menu | Search dialog | Settings |
| --- | --- | --- |
| ![Context menu](docs/img/v0.6.0/context_menu.png) | ![Search dialog](docs/img/v0.6.0/search_dialog.png) | ![Settings page](docs/img/v0.6.0/settings.png) |

## Features

- Link any Playnite game to its Backloggd page via a built-in search dialog
- Set or unset **Playing**, **Backlog**, and **Wishlist** statuses from the game context menu
- Set a **Played** sub-status: Played, Completed, Retired, Shelved, or Abandoned
- Remove a Played sub-status
- **Refresh Status** for a single game, or **Refresh All Statuses** to re-read the current Backloggd state for your whole library
- Active statuses are marked with ✓ in the context menu
- Optional auto-sync on Playnite startup
- **Status Mapping**: Map Playnite's built-in completion Status to Backloggd's
- **Playtime sync**: set the Time Played of a game's CURRENT Backloggd log to exactly Playnite's playtime, after closing a game or on demand

## Requirements

- [Playnite](https://playnite.link/) 10
- A [Backloggd](https://backloggd.com/) account

## Installation

1. Download the latest `.pext` file from the [Releases](https://github.com/slick-rat/BackloggdSync/releases) page.
2. Double-click it, or drag it onto the Playnite window, to install.

BackloggdSync isn't listed in Playnite's built-in add-on browser yet.

**Switching from Backloggd Status?** Install BackloggdSync. On first start it offers to import your game links and status mappings. Then disable Backloggd Status in **Add-ons → Installed → Generic**, so the two don't both update Backloggd.

## Getting Started

### 1. Sign in

Open the extension settings (**Main Menu → Add-ons… → Extensions settings → Generic → BackloggdSync → Account**) and click **Sign In**. A browser window will open — log into your Backloggd account and the window will close automatically.

### 2. Link a game to Backloggd

Right-click any game in your library and choose **BackloggdSync → Link to Backloggd…**. A search dialog will appear with results from Backloggd. Select the correct entry to link it.

### 3. Update status

Right-click a linked game and use the **BackloggdSync** submenu to set or change its status. Status changes are applied to Backloggd in real time (allow a few seconds for each change).

## Playnite Completion status syncing

Open the extension settings at **Sync to Backloggd**. Use the table to pick what each Playnite Completion Status should set on Backloggd — for example, map "Playing" to `Playing: On`, `Backlog: Unchanged`, `Wishlist: Off`. Once configured, changing a linked game's Completion Status in Playnite automatically updates the Backloggd Status (this can be turned off), or you can review and apply it to your whole library at once with **Apply Mappings Now**.

To sync the other direction, use **Sync from Backloggd**: map each Backloggd status to a Completion Status, then click **Pull from Backloggd Now** to update Playnite from your current Backloggd state.

## Playtime syncing

BackloggdSync sets the **Time Played** of a game's **CURRENT** log on Backloggd (the one the log editor marks as CURRENT) to exactly the playtime Playnite has recorded, to the minute. It syncs, it doesn't add: if Playnite has less time than Backloggd, the Backloggd time goes down.

- **After closing a game**: BackloggdSync asks whether to sync the new playtime (with a *Never ask again* option). Choose *Always ask*, *Sync playtime automatically* or *Off* in **Settings → Playtime**. Sessions shorter than a minute are ignored. A notification confirms each sync; you can turn that off in the same place (failed syncs are always notified).
- **One game**: right-click it → **BackloggdSync → Push playtime to Backloggd**.
- **All linked games**: **Main Menu → Extensions → BackloggdSync → Push playtime for all linked games**, or the button in **Settings → Playtime**. It checks every game first and shows what would change, including any games whose time would go down, before saving anything.

**Games with no log on Backloggd yet** (nothing logged, or only a status like Backlog or Wishlist): BackloggdSync asks before creating one. *Push playtime for all linked games* lists them in its preview instead. The new log is called **Playnite**, its *Started on* date is the day it's created, and it gets the game's Playnite playtime. Its platform comes from Playnite: if the game was released on that platform, it's set as the log's **Platform**, otherwise as **Played on** (e.g. an emulated game). The game's Backloggd status is then set by your **Sync to Backloggd** rule for its Playnite Completion Status (whether or not *Apply automatically* is on). Without a rule for that Completion Status, the status stays as it was.

Skipped games:
- **Logs with "Sync sessions" on.** Their time is the sum of their journal days, and BackloggdSync only writes a log's total time, not journal days. Turn off Sync sessions for that log on Backloggd if you want BackloggdSync to manage it.
- **Games with no playtime in Playnite.**

For games from launchers like Steam, Playnite imports the playtime from the launcher, so the synced time matches what the launcher counted.

## Settings

Settings are split into tabs, with sections listed on the left.

| Tab → Section | Setting | Description |
| --- | --- | --- |
| BackloggdSync → Account | Sign In / Sign Out | Authenticate with your Backloggd account. Explains how the login is used. |
| BackloggdSync → Sync to Backloggd | Status mapping | Per Completion Status, set the desired Playing / Backlog / Wishlist / Played state on Backloggd |
| BackloggdSync → Sync to Backloggd | Apply automatically | Push the mapped status to Backloggd as soon as a linked game's Completion Status changes |
| BackloggdSync → Sync to Backloggd | Apply Mappings Now | Previews, then pushes, status mappings to every linked game |
| BackloggdSync → Sync from Backloggd | Refresh statuses on Playnite startup | Re-read the Backloggd status of every linked game when Playnite opens |
| BackloggdSync → Sync from Backloggd | Refresh All Now | The same, right now |
| BackloggdSync → Sync from Backloggd | Completion Status from Backloggd | Map each Backloggd status to a Playnite Completion Status |
| BackloggdSync → Sync from Backloggd | Pull from Backloggd Now | Previews, then pulls, Backloggd status into Playnite for every linked game |
| BackloggdSync → Playtime | After closing a game | *Always ask*, *Sync playtime automatically* or *Off* |
| BackloggdSync → Playtime | Show a notification after playtime is synced | Confirmation after a sync when a game closes (failures are always shown) |
| BackloggdSync → Playtime | Push Playtime for All Linked Games | Previews, then pushes, playtime for every linked game |
| Linked games | Linked games | All linked games with their current status; unlink from here |
| Debug → Logging | Enable debug logging | More detail in `extensions.log`; also shows a before/after report after applying or pulling mappings |
| Debug → Diagnostics | Collect Diagnostics | Checks the connection to Backloggd and your sign-in |

## How your login is used

- You sign in on Backloggd's own sign-in page, shown inside Playnite. BackloggdSync doesn't read or store your password.
- After you sign in, Playnite's built-in browser keeps your Backloggd session (a login cookie) on your PC, the same way a web browser remembers that you're signed in.
- BackloggdSync uses that session only to talk to backloggd.com: to read your games' statuses and logs, and to save the changes you make.
- Your login and your Backloggd data are never sent to any other server or shared with anyone.
- **Sign Out** (Settings → Account) removes the session from your PC.

## What the status refresh does

**Refresh statuses on Playnite startup** and **Refresh All Now** (Settings → Sync from Backloggd) re-read the Backloggd status (Playing, Backlog, Wishlist, Played) of every linked game. This keeps the checkmarks in the BackloggdSync menu and the Linked games list current, for example after you changed something on the Backloggd website. A refresh only reads: it doesn't change anything on Backloggd or in Playnite. Links to games you've removed from Playnite are cleaned up along the way. It takes a few seconds per game. On startup, it runs in the background.

## Known Limitations

- Games must be linked to Backloggd manually; there is no automatic title matching.
- Each status update makes a live request to Backloggd and takes approximately 3–6 seconds; applying a mapping that changes multiple dimensions (Playing/Backlog/Wishlist/Played) makes one request per dimension. So large libraries can take a long time when applying changes.

## Development

### Building

You need Windows with:
- Visual Studio 2022 or newer (Community is fine) with the **.NET desktop development** workload
- the **.NET Framework 4.6.2 Developer Pack**. Playnite add-ons target 4.6.2. If Visual Studio offers to retarget the project to a newer .NET Framework, decline: install the developer pack instead.

Open `BackloggdStatus.sln`, choose the **Release** configuration and build. The add-on ends up in `bin\Release`. For a quick test, copy that folder's contents into `%AppData%\Playnite\Extensions\BackloggdSync` while Playnite is closed.

(The solution and project files keep the original add-on's file names; the built add-on is `BackloggdSync.dll`.)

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
2. Move `master` up to `dev` and tag it:
   ```
   git checkout master && git pull
   git merge --ff-only dev
   git push
   git tag -a vX.Y.Z -m "BackloggdSync X.Y.Z"
   git push origin vX.Y.Z
   git checkout dev
   ```
3. On Windows, check out `master`, **Rebuild** the Release configuration, and package it with Playnite's Toolbox:
   ```
   & "$env:LOCALAPPDATA\Playnite\Toolbox.exe" pack "<repo>\bin\Release" "$HOME\Desktop"
   ```
   Rename the result to `BackloggdSync_v_X_Y_Z.pext`. The store manifest expects exactly that name.
4. Create a GitHub Release for tag `vX.Y.Z`, attach the `.pext`, and publish.

## Contributing

Pull requests are welcome.

## License

[MIT](LICENSE.txt)
