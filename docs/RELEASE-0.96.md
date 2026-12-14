# File Mind 0.96.0

- Windows search history opens beneath the search field. Use the clock or Down arrow, then select a search or recent file. Escape dismisses the list. Clearing history also resets folder visit counts and retains pinned searches.
- Rapid image switching waits for both decoding and layout. Similar items stay in place while replacements load.
- Render sequences retain their frame rate across scans. The Windows viewer reports gaps and warns how many frames a deletion affects.
- Folder and source counts are cached until the index changes. Narrow searches consider rare file types before shortlisting matches.

## Install and update

Download from the [GitHub release](https://github.com/tanzim5/filemind/releases/tag/v0.96.0). On Windows x64 choose the MSI for updates on quit or extract the portable ZIP to a separate directory. Both support CPU and compatible NVIDIA GPUs. Use Settings → Updates to check manually. These Windows builds are unsigned. Compare the SHA-256 checksum on the release page using Get-FileHash before opening a download.

The Apple Silicon preview requires macOS 15 or later. Open the DMG and drag File Mind to Applications. The build is ad hoc signed and lacks Apple notarization. Gatekeeper may block it. See the [Mac preview guide](https://github.com/tanzim5/filemind/blob/feature/macos-native/native/FileMind.Mac/README.md) for supported features. The Windows Store test package is excluded from the release.
