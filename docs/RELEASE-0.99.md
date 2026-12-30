# File Mind 0.99.0

Windows x64 is unsigned. Compare the published SHA-256 before installing. Install future updates manually until you have a signed copy. The separate Apple Silicon preview uses MLX on macOS 15 or later and is ad hoc signed without notarization. The new features below apply to Windows.

## Organise a project

- Right-click a folder or a Discover project to pin it below Colours. Right-click a pin to change its icon or colour. Folder pins are real destinations. Drag files to copy or hold Shift to move after confirmation. A Discover project is a saved view.
- Open Filters > Customise sidebar to show file types and individual refinement groups. Right-click a folder to exclude it from indexing.
- Open the layout menu to group Newest results by month or Monday-based week. Drag the date rail to jump between months.
- On drive connection, choose the device above Settings. Index the entire drive or open its separate catalogue to choose specific folders. Only use trusted media.

## What to try

- Press F6 in Library to move between search, Filters and the first visible format. Escape closes Settings and returns focus. In the viewer, Ctrl+Shift+M opens XMP keywords and rating. Export writes a new sidecar, using a .filemind.xmp suffix if the standard sidecar exists. Move or rename the exported copy before another export. Keyword import is additive. Ratings stay in XMP.
- Settings > Search & voice offers TinyASR and Windows speech. Choose one of the five bundled TinyASR languages per session. Restart to apply a language change to audio transcription.
- Settings > Privacy exports a local JSON report containing the app version, Windows build, scale and memory totals. Inspect it before sharing. Never attach your database or raw logs to a public report.
- Settings > Folders can back up the catalogue now. The app also checks for a daily snapshot while running and keeps three in data/backups. These contain sensitive metadata. They share the same drive and cannot recover lost media or survive disk failure.
- Connect a trusted writable drive and open its separate catalogue from the prompt or Settings > Folders. Select a folder to identify the drive, then add folders in the new window. Data is stored under .filemind-catalogue. Avoid indexing these folders in your main library. Existing local entries and backups remain until removed. Windows and other apps may retain traces. The catalogue is unencrypted.
- Quit the drive window before ejecting. Reopen the existing catalogue after a drive letter changes. Relinking retains file IDs and updates sequence directories. Prior file moves can no longer be undone after relinking. Keep the catalogue on its original drive.
- Battery mode slows indexing. Closing the main window keeps Quick Search available when tray mode is enabled. The separate drive window exits on close.


- In Library, expand File types. Eight formats fit in four rows. Show more reveals the rest. Show less folds the extra rows. Click the heading to fold the entire section. A selected format hides matching files from the gallery. Click it again to restore them. These controls leave originals in place.
- Search by a remembered detail, then narrow the results with a source, colour or date. Search suggestions are optional. Use the history control in the search box for past queries.
- Discover groups supported media types and utilities. Check the results before taking action. Source labels are inferred from filenames and folders.
- Try a render sequence, a short video and a multilingual document from a copy of a project. Compare the preview with the source application before delivery. Match scores and previews are aids for retrieval.

## Before upgrading

1. Back up original projects separately. Quit File Mind from the tray and confirm that both FileMind.exe processes have stopped.
2. Copy the entire %LOCALAPPDATA%\File Mind folder to a private destination outside indexed folders. This includes settings, data\index.db, its companion files and caches. For a custom data location, include it too. Keep the copy until your projects and labels are verified.
3. Keep the previous installer. Check the downloaded file with Get-FileHash -Algorithm SHA256 and compare the full value with its matching .sha256 file. For a signed public build, check the publisher in Windows before running it.
4. Use the MSI for per-user installation or extract the portable ZIP in a separate directory. The portable app can still use the same local catalogue. First setup needs internet and disk space for the model and runtime. See [setup](../README.md#get-started).
5. After the upgrade, confirm folder counts, spaces, labels, hidden formats and search on a known file. Check one item on each external drive.

## Recovery

If items appear missing, check filters and drive letters first. Avoid reindexing or removing roots while diagnosing. Quit fully, preserve a separate copy of the current app data, and keep the originals unchanged. To roll back, uninstall the newer MSI if necessary, reinstall the previous version without opening it, and restore the complete matching app-data copy with the app stopped. Keep newer changes separately. Never mix database files from two versions. Check a known space and several tags after startup. This manual procedure still needs an upgrade rehearsal.

For support, [open an issue](https://github.com/tanzim5/filemind/issues) with the version, installation method, Windows build, CPU or GPU, file format, expected result and steps to reproduce. Remove identifying paths, filenames, transcripts and thumbnails from examples. Never attach the catalogue or unredacted logs.
