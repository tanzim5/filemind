# File Mind 0.95.0 for Windows

[Download the Windows x64 release](https://github.com/tanzim5/filemind/releases/tag/v0.95.0) · [Getting started](../README.md) · [Privacy](../PRIVACY.md)

## What changed since 0.9.0

- Choose a theme and a folder on first launch. Pin important folders, browse by location, and open saved Spaces from Discover.
- Search with descriptions or local voice input. Revisit recent searches from the search field and refine results with colours, file types and sources.
- Preview files with Space, return to the same gallery position, and use the selection bar for batch actions. MOV playback uses a local H.264 preview. Large clips may time out.
- Library checks for files removed in Explorer and clears stale previews. An unavailable library root keeps its records.

## Install or upgrade

Use **FileMind-x64.msi** for automatic installation of future releases. If you use 0.9.0, quit it and install this release manually. For portable use, extract **FileMind-Windows.zip** to its own writable folder. Keep personal files outside it.

Both downloads support CPU and NVIDIA. First setup needs internet access for the model and runtime. Local search works offline after setup.

## Updates

Open **Settings → Updates** to check manually or disable automatic checks. With checks enabled, File Mind first checks about 20 seconds after launch if due, then every 12 hours. It requests the latest published GitHub release. Drafts and prereleases are skipped.

| Installation | When a newer version is available |
|---|---|
| MSI | Downloads and verifies the installer in the background. Quit fully to apply it, or restart from Settings. Hiding the window in the tray keeps the app running. |
| Portable ZIP | Start the update from Settings. The app verifies the archive and restarts. The previous folder remains alongside the updated copy with an .old- suffix and a unique ID. Remove the backup once you have verified the new copy. |

The updater checks SHA-256 against GitHub's asset digest or the accompanying checksum. If verification fails, download again from the release page. Builds are unsigned. A checksum checks file integrity and does not establish publisher identity.

To check a manual download, save the matching .sha256 file beside it and run this in PowerShell from that folder. Substitute FileMind-Windows.zip for the portable version.

~~~powershell
$file = 'FileMind-x64.msi'
(Get-FileHash $file -Algorithm SHA256).Hash -eq (Get-Content "$file.sha256" -Raw).Trim()
~~~

Proceed only if the result is True and you trust the download source.
