# File Mind 0.99.3 for Windows

- Search and file activity recording now requires opt-in. Existing lists and pins remain. Windows Recent Files and automatic GitHub checks default to off for new installs. Saved update preferences carry over. Use Settings > Updates > Check now to check manually.
- Reduced diagnostic logging, removed raw Quick Search error text and disabled model library telemetry. See the [privacy policy](https://github.com/tanzim5/filemind/blob/main/PRIVACY.md) for local storage, setup downloads and optional Windows speech.
- Use Ctrl + Page Up or Page Down to navigate months in Newest view. Filters start preparing on hover or keyboard focus. First launch shortens home folder paths.
- Watch the silent walkthroughs attached below. All library examples use generated illustrations.

## Test coverage and limitations

392 Python and 155 .NET tests passed. The keyboard regression test reached the intended End tile after jumping across the gallery. The automated name check covered Library, Folders, Discover, Spaces, Duplicates, Viewer and Settings. This does not certify Narrator or high-DPI behavior.

In a 50-round Filters and Settings exercise, private memory measured 234 MiB at round 10, 254 MiB at round 40 and 248 MiB at round 50. This short test cannot exclude long-running leaks. All 28 visible thumbnails were available at the end of the month drag. The first Filters opening can still hitch under load. The navigation test recorded a 503 ms longest frame while packaging.

## Installation

Quit File Mind from the tray before running the Windows x64 MSI. For portable use, extract the entire ZIP into a new folder. These builds are unsigned. Compare the SHA-256 checksum with the matching file before installation. See [Apple Silicon preview 0.99.0](https://github.com/tanzim5/filemind/releases/tag/v0.99.0) for macOS.
