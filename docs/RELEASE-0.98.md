# File Mind 0.98.0

[All downloads and checksums](https://github.com/tanzim5/filemind/releases/tag/v0.98.0)

This release is about speed. Everything below was measured on a library of 17,628 files.

## Search answers while you type

Quick Search was rebuilt. It now runs two passes at once: a name match that comes back in about 11 ms without touching the model, and the meaning search behind it. You see real files immediately and the footer says *Looking deeper…* until the model catches up.

Each result shows a preview and the folder it lives in. **Ctrl+K**, or right-click, opens actions: Open, Show in folder, Open in File Mind, Copy file, Copy path.

Two parsing bugs are fixed. *"Searching my files from October 10th"* used to search for the meaning of *"searching my files from"*; lead-ins like **search for**, **find**, **show me**, **where is** and **do I have** are now understood and stripped, and trailing punctuation no longer stops the trim.

File Mind also no longer indexes its own installation folder. That removed 89 junk results such as `_internal/numpy-2.5.3.dist-info`.

## The model is ready sooner

The model used to load from inside the startup housekeeping pass, which sleeps and then sweeps the whole database first. It now starts loading the moment the engine does.

- Engine answering: **1.1 s**
- Model ready: **8.4 s** (was closer to 16 s)
- A new search once ready: **58–82 ms**
- The same search again: **10 ms**
- Browsing 300 files: **53 ms**, no model involved

Browsing, filtering and folders never wake the model. `/api/status` now reports `model_loaded` and `model_ready` so the app can say what it is waiting for.

## Copy the text out of a picture

Right-click any image and choose **Copy text**. File Mind uses the OCR built into Windows — the one behind Snipping Tool — so nothing is downloaded and nothing leaves your computer. Recognised lines are drawn over the picture so you can select the part you want.

## Motion and flicker

- Switching from file to file in the viewer no longer jumps or flashes.
- Discover no longer repopulates itself while you are reading it.
- Tiles lift 3 px under the pointer and settle back.
- Icon motion has an on/off switch under **Settings → Appearance**.

## Licence and notices

File Mind is **MIT** licensed. The app ships `LICENSE` and `THIRD-PARTY-NOTICES.md` beside the executable, covering 83 Python packages and the bundled components, and **Settings → About** can show both. The Windows download also contains GPL FFmpeg; the bundled FFmpeg and ffprobe binaries report GPL-3.0-or-later. The original Windows notices incorrectly said GPL-2.0-or-later.

PyMuPDF was replaced with pypdfium2, which is permissively licensed. PDF text and covers are unchanged and covers now render in 4.6 ms instead of 10.5 ms.

## Known

Scrolling a large gallery still produces occasional long frames. They are measured and real; the cause is not yet isolated.

The [0.98.0 Apple Silicon preview](https://github.com/tanzim5/filemind/releases/download/v0.98.0/FileMind-AppleSilicon.dmg) requires macOS 15 or later. It is ad hoc signed and has no Apple notarization.

## Install and update

Download from the [GitHub release](https://github.com/tanzim5/filemind/releases/tag/v0.98.0). On Windows x64 choose the MSI for updates on quit, or extract the portable ZIP into its own folder. Both support CPU and compatible NVIDIA GPUs. File Mind checks for updates every 12 hours; **Settings → Updates** checks on demand. These Windows builds are unsigned — compare the SHA-256 checksum on the release page with `Get-FileHash` before opening a download.
