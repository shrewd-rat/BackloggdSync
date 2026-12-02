# BackloggdSync

A [Playnite](https://playnite.link/) extension that syncs your library with [Backloggd](https://backloggd.com/): view and update your game statuses directly from within Playnite.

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

## Requirements

- [Playnite](https://playnite.link/) 6.x
- A [Backloggd](https://backloggd.com/) account

## Installation

### From the Playnite Addon Browser (recommended)

1. Open Playnite and go to **Main Menu → Add-ons…**
2. Search for **BackloggdSync** under the Generic section.
3. Click **Install**.

### Manual install

1. Download the `.pext` file from the [Releases](https://github.com/shrewd-sage/BackloggdSync/releases) page.
2. Drag the file onto the Playnite window, or open it with Playnite, to install.

## Getting Started

### 1. Sign in

Open the extension settings (**Main Menu → Extensions → BackloggdSync**) and click **Sign In**. A browser window will open — log into your Backloggd account and the window will close automatically.

### 2. Link a game to Backloggd

Right-click any game in your library and choose **BackloggdSync → Link to Backloggd…**. A search dialog will appear with results from Backloggd. Select the correct entry to link it.

### 3. Update status

Right-click a linked game and use the **BackloggdSync** submenu to set or change its status. Status changes are applied to Backloggd in real time (allow a few seconds for each change).

## Playnite Completion status syncing

Open the extension settings and enable **Status Mapping**. Use the table to pick what each Playnite Completion Status should set on Backloggd — for example, map "Playing" to `Playing: On`, `Backlog: Unchanged`, `Wishlist: Off`. Once configured, changing a linked game's Completion Status in Playnite automatically updates the Backloggd Status (this can be turned off), or you can review and apply it to your whole library at once with **Apply Mappings Now**.

To sync the other direction, use **Pull from Backloggd**: map each Backloggd status to a Completion Status, then click **Pull from Backloggd Now** to update Playnite from your current Backloggd state.

## Settings

| Setting | Description |
| --- | --- |
| Sign In / Sign Out | Authenticate with your Backloggd account |
| Sync All | Refresh Backloggd status for every linked game |
| Sync on Startup | Automatically sync all games when Playnite opens |
| Mapped Games | List of all linked games with their current status |
| Status Mapping | Per Completion Status, set the desired Playing / Backlog / Wishlist / Played state on Backloggd |
| Automatically apply mappings | When enabled, pushes the mapped status to Backloggd as soon as a linked game's Completion Status changes |
| Apply Mappings Now | Previews, then pushes, status mappings to every linked game in one pass |
| Pull from Backloggd | Map each Backloggd status to a Playnite Completion Status |
| Pull from Backloggd Now | Previews, then pulls, Backloggd status into Playnite's Completion Status for every linked game |
| Enable debug logging | Also shows a before/after report after Apply Mappings Now / Pull from Backloggd Now completes |

## Known Limitations

- Games must be linked to Backloggd manually; there is no automatic title matching.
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
