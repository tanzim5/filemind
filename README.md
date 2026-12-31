<h1 align="center">File Mind</h1>
<p align="center"><strong>Find a file by what you remember.</strong><br>
Search photos, videos, sounds and documents on your computer. No account or uploads required.</p>

<p align="center">
  <a href="https://github.com/tanzim5/filemind/releases/download/v0.99.3/FileMind-Tour.mp4"><img src="docs/first-run.gif" width="720" alt="First launch, theme selection and browsing the month rail in File Mind."></a>
</p>

<p align="center">
  <a href="https://github.com/tanzim5/filemind/releases/download/v0.99.3/FileMind-Tour.mp4"><strong>▶ Watch the Windows tour</strong></a> &nbsp; · &nbsp;
  <a href="docs/RELEASE-0.99.3.md">What’s new in 0.99.3</a>
</p>

<p align="center">
  <a href="https://github.com/tanzim5/filemind/releases/download/v0.99.3/FileMind-x64.msi"><strong>Windows x64 · MSI</strong></a> &nbsp; · &nbsp;
  <a href="https://github.com/tanzim5/filemind/releases/download/v0.99.3/FileMind-Windows.zip">Portable ZIP</a> &nbsp; · &nbsp;
  <a href="https://github.com/tanzim5/filemind/releases/download/v0.99.0/FileMind-AppleSilicon.dmg"><strong>Apple Silicon · Preview</strong></a>
</p>

<p align="center">
  <a href="#features">Features</a> &nbsp; · &nbsp; <a href="#get-started">Setup</a> &nbsp; · &nbsp;
  <a href="#privacy">Privacy</a> &nbsp; · &nbsp; <a href="#build-and-run-from-source">Build from source</a> &nbsp; · &nbsp;
  <a href="https://github.com/tanzim5/filemind/releases/tag/v0.99.3">Checksums</a>
</p>

[Windows 0.99 notes and recovery](docs/RELEASE-0.99.md) · [Release checks](docs/V1-READINESS.md)

## Search your library

Choose a folder and describe a detail you remember, like *a red logo on black* or *an astronaut in space*. File Mind uses Google’s [EmbeddingGemma 2](https://huggingface.co/google/embeddinggemma-2) locally. Once setup downloads the model, you can search offline.

![A sample art library with four pinned project folders and the right-hand month rail](docs/calendar.jpg)

**Pick up a project.** Pin a folder to keep it below Colours. In the Newest view, use the right edge to jump through months or press **Ctrl + Page Up / Page Down**. Use **Group by month** to see date dividers. [Watch month navigation](https://github.com/tanzim5/filemind/releases/download/v0.99.3/FileMind-Months.mp4).

The features below describe the Windows app. See the [Mac preview guide](https://github.com/tanzim5/filemind/blob/feature/macos-native/native/FileMind.Mac/README.md) for the features available on Apple Silicon.

## Features

### 🔎 Find anything
- **Search in plain language.** Stack several searches as tags to narrow down.
- **Search by voice.** Press the microphone and speak. New Windows profiles use local TinyASR. Choose English, Bengali, Spanish, Italian or Portuguese under Settings > Search & voice. Set **Pause before searching** from 0.8 to 5 seconds (default 1.5). Windows speech remains optional.
- **Search with a reference.** Open any image, video or audio file and choose *Search with this file*, optionally adding words.
- **Search from memory.** Type or say everything you remember in one go. Dates and colours normally lift likely matches, while “only red photos” and manually chosen filters narrow the results. Every search is a new one; Back returns to the last.
- **Find by details.** "4K videos of motorcycles", "vertical clips under 30 seconds", "images larger than 20 MB": media details become exact filters, the rest searches by meaning.
- **Search the way you remember.** "That red picture from about 2 weeks ago", "a pdf about taxes from around March", "something with a dog, last summer, probably on my desktop": vague times, colours beside other words and folder places rank matching files first instead of hiding the rest.
- **Find moments.** Search inside videos and sounds and open the result at the matching time.
- **More like this.** Keep following similar files, endlessly.
- **Automatic tags and colours** on every file. Choose a colour in the sidebar or open Filters for the full palette. On short windows the sidebar hides the colour shortcuts to keep navigation fixed. You can also filter by type, source tool, date or size.
- **Quick search from anywhere.** Press **Ctrl+Shift+Space** for a launcher with results, a preview and file details.
- **Favourites and colour labels.** Star files, or give them a Finder-style colour label (red to grey) from the right-click menu, then filter or sort by label. A small dot on the tile shows it.
- **Folders.** Open Folders under Library to browse a thumbnail gallery of every directory with indexed files, including subfolders. Each card counts only files directly inside that directory. Choose one to search within it. Ctrl+1 through Ctrl+4 open Library, Folders, Discover and Duplicates in order.

### 🧭 Explore your library
- **Discover** visual themes (architecture, products, illustrations…) or start from a suggested question.
- **Discover > Spaces.** Group files into collections. *Live* spaces keep matching files added later; *snapshots* stay fixed. **Auto-group** suggests named collections for you to review.
- **Discover > People.** Pick a few pictures of someone and give them a name; File Mind offers more that look alike and you say yes or no. It compares whole pictures and does not recognise faces, so it is a helper, not automatic sorting.
- **Review duplicates**: byte-identical copies and visually similar matches. The last scan is remembered, so the page opens instantly; Scan again only re-reads files that changed. Nothing is deleted for you.
- **Image sequences as one clip.** A folder of numbered frames (`render_0001.png`… PNG, JPG, TIFF, EXR, DPX, TGA) shows as one item with its frame count, searchable by a few sample frames and playable as a video with a speed menu. Delete, copy and move act on every frame. The render layers of one shot (diffuse, shadow, depth…) stack into a single tile.
- **Hide small pictures.** Settings > Library can leave out anything under 256 to 1080 px. Nothing is deleted.
- **See where your data is.** Settings > Storage lists everything File Mind keeps (index, previews, models, engine, logs), what it is for, how big it is, and lets you clear the safe parts.
- **Updates.** Opt in to GitHub checks at startup and every six hours in Settings > Updates. A banner links to the release. Install this unsigned build manually and verify its SHA-256. Store-managed WindowsApps copies leave updates to Microsoft Store.

### 🖱️ Work with your files

- **Select a batch.** Tick a thumbnail to open the floating toolbar. Favourite, label, add to a space, copy, move, export or delete selected items. The white trash icon on red identifies Delete.
- **Say what to do with the results.** Search by voice, then say *put them in a space called Farm* (or *egula farm name ekta space e rakho*). File Mind asks before it adds a whole list.
- **Work without a mouse.** Arrow keys walk through the gallery, Enter opens, Space previews. Every control has a name for screen readers, and Windows' contrast themes are followed.
- **Tags other programs can read.** Settings > Search & voice > *Write tags into the files* (off by default) stores your tags as standard keywords inside JPEG and PNG files. The picture data stays byte for byte the same; signed files are left alone.
- **Keep the Library current.** When you delete a file in Explorer, File Mind checks for missing items and updates the grid and counts. It clears related thumbnails, labels, tags, space memberships and cached results. Offline roots and excluded subfolders keep their entries. Checks resume when you return to Library or indexing finishes.
- **Play MOV files locally.** File Mind prepares a compatible H.264 preview on this PC and keeps the original intact. Large movies can take time or exceed the preview timeout. Use Open to play the original in another app.

![Light theme with four files selected and the batch toolbar](docs/selection.png)

- **Right-click a tile** in the Library for a menu: open, show in folder, copy the file or its path, favourite, find similar, add to a space, delete. Over several ticked files it acts on all of them. Right-click in the viewer for copy, show in Explorer, export and previous or next file.
- **Look closely.** Double-click a picture to zoom in on that spot (again to zoom out), drag to move around while zoomed in, and use the wheel with **Ctrl** to zoom. In full screen the wheel goes to the previous or next picture.
- **Pick several similar files.** In the viewer's *More like this*, Ctrl-click or right-click to select several, then copy, favourite, add to a space or delete them together.
- **Drag originals into other apps**: Photoshop, After Effects, Explorer and more. Drag a tile, or select several and drag them together.
- **Copy a video frame** as a PNG straight from the viewer.
- **Export.** Save part of a video or sound as its own clip (mark the start with **I** and the end with **O**), turn files into MP4, WebM, GIF, MP3, WAV, JPG, PNG or WebP, shrink them to fit under a size, pull the sound out of a video, or make a contact sheet. Exports are always new files; the original is never changed. Select several files in the Library to export them together.
- **Audio playback and transcripts**: play and scrub a waveform right on its tile, then transcribe speech on your device in the detected language.
- **Previews for documents too**: PDFs open as whole pages in one smooth scroll (fit width or whole page), text and Word files show a text card, and each opens in a viewer.
- **File actions**: copy or move the original, or send it to the Recycle Bin. Copy and move never overwrite.
- **Preview renames** before anything on disk changes; commits can be undone.

### 🎨 Make it yours
- Choose Dark, Light, Full Dark, AMOLED, Pure White or Match Windows. New installations start in AMOLED with Glass. Turn Glass off for solid black. Match Windows follows the Windows app colour mode.
- Choose from 16 accent colours or follow the system accent. Adjust transparency and optional pointer lighting. Switch between Masonry, Rows, Contact sheet and Story, then tune tile size and spacing.
- File Mind stays in the notification area after you close the window so the quick-search shortcut keeps working. You can turn that off in Settings.


## Local workspace on Windows

Open **…** next to search or press **Ctrl+J** in the Library.

- Collect a selection in the **Tray**, then drag the originals together. Select two photos or videos for **Compare**. Zoom is linked. Videos can start together muted, with no frame-sync guarantee.
- **History** (the clock inside the Library search bar) can remember up to 20 recent searches and 20 opened files. Enable activity history in Settings > Search & voice. New activity recording and Windows Recent Files access default to off. Pin a phrase to keep it when clearing history. Clearing also resets folder open counts.
- **Folders** puts pinned locations first, then the ones you are working in: files made or changed over several days, or opened lately. Folders that came with a program go to the end. The gallery filters by name or path and sorts by file count, name, most recently modified file or opens in File Mind. Pinned folders stay first. Right-click a card to pin it. **Discover** previews your spaces above visual themes.
- **Search transcripts** looks through existing audio transcripts and opens matching timestamps. Transcribe an audio file first.
- **Version stacks** uses filename endings like v2, rev3 and final within a folder. **Suggested projects** looks for mixed media and related production subfolders. Both leave files in place.
- **Leave a folder out.** Right-click a folder card or a file and choose *Leave a folder out*, for example a plugin folder with thousands of icons. Nothing on disk changes. Settings > Folders lists what is left out, brings it back, and can keep one folder inside it.
- **Indexing and exclusions** lets you skip folder names on subsequent scans and pause embedding batches during high CPU use. Already indexed items remain searchable.

Press **Space** to preview a selected or hovered file and again to return. Hover across a video to sample up to 12 positions. In Settings, choose Full Dark, AMOLED or Pure White, or enable Glass in any theme. Changing themes preserves your Glass preference. The thumbnail budget estimates cached image memory. Visible media, model weights and other process memory are separate.

## Get started

**Apple Silicon preview** · [Download the macOS 15+ DMG](https://github.com/tanzim5/filemind/releases/download/v0.99.0/FileMind-AppleSilicon.dmg) · [Setup and limitations](https://github.com/tanzim5/filemind/blob/feature/macos-native/native/FileMind.Mac/README.md)

The native Mac preview uses MLX on M-series chips. It is ad hoc signed and not notarized. Gatekeeper may prevent launch. The current Apple Silicon preview is 0.99.0.


### Windows x64

Python and FFmpeg are bundled. Initial setup downloads the model and runtime. Local search works offline after setup.

| Personalise the workspace | Choose folders |
|---|---|
| ![Theme and pointer choices](docs/theme.jpg) | ![Select folders to index](docs/choose.jpg) |

1. Follow the animated introduction or select **Skip to folders**.
2. Select the folders you want to include. Check the count and choose **Index**. Subfolders are included. Originals stay in place.
3. Browse while indexing runs. Try a description like **a sunset over mountains** or choose **Add folder** to include another location.

| Your computer | Download | First launch also downloads |
|---|---|---|
| **Windows 10/11** (64-bit) | `FileMind-x64.msi`: double-click to install (no admin prompt); a portable `FileMind-Windows.zip` is also published. One app for every PC; on first run it picks CPU or NVIDIA PyTorch automatically | AI model (~1.5 GB), plus GPU support (~2.8 GB) on NVIDIA cards |

**Quick search anywhere:** press **Ctrl+Shift+Space** for the Raycast-style launcher. Change the shortcut in Settings.

**Keyboard:** in the viewer, **Space** plays or pauses, **Left/Right** skip 5 seconds (or step between pictures), **Ctrl+Left/Right** go to the previous or next file, **Up/Down** change the volume, **M** mutes, **[** and **]** change the speed, **,** and **.** step one frame, **I** and **O** mark a clip, **E** exports, **F** fills the screen (then the wheel changes pictures), double-click zooms, drag pans and **Esc** goes back. In the Library, right-click a tile for its menu, **Ctrl+C** copies the selected files, **Ctrl+Shift+C** copies their paths and **Enter** opens the selected file.

➡ Get them from the **[latest release](https://github.com/tanzim5/filemind/releases/latest)**.

<details>
<summary><b>Windows steps</b></summary>

1. Run `FileMind-x64.msi` (or unzip the portable zip anywhere and double-click **`FileMind.exe`**).
2. The 0.99 Windows builds are unsigned. Install subsequent versions manually until you have a trusted signed build. Compare the download with its published SHA-256 before running it. See [verification and updates](docs/RELEASE-0.99.md).
3. While it reads your files, the banner shows what it runs on (for example *on NVIDIA GeForce RTX 3060 (CUDA)* or *on CPU*). To watch the card work, open Task Manager → Performance → your NVIDIA GPU and switch a graph from *3D* to *Cuda*.

**Requirements:** Windows 10/11 (64-bit), 8 GB RAM; 16 GB is comfortable next to other heavy apps. No graphics card needed. File Mind itself uses about 2.5 GB with an NVIDIA card (plus 1.6 GB on the card) and about 4.5 GB without one while it reads new files. Search speed depends on the library, hardware and whether the model has loaded. Reading a new library is a one-time job of a few seconds per photo (more for videos), you can keep using the app meanwhile, and it resumes where it left off.

**Uninstall:** Quit File Mind. For the MSI, use Windows Settings → Apps. For a portable copy, remove the extracted application folder after saving any personal files there.


</details>

## Privacy

- File Mind does not collect usage analytics or send crash reports. File search and TinyASR run locally. A searchable library needs a local catalogue, thumbnails and vectors. Backups may retain earlier records.
- Workspace tools run locally. Model and runtime setup can require downloads. Automatic update checks default to off on new installs. Existing update choices carry over. Choose TinyASR for local voice recognition. Optional Windows speech may send audio to Microsoft. See [Privacy](PRIVACY.md).
- Indexing only reads your folders. Your tags are written into JPEG and PNG files only if you turn that on. Staged renames and moves happen when you press commit and can be undone. Copy, Move and Delete act immediately; deleted files go to the Recycle Bin.
- Installed builds store the index under %LOCALAPPDATA%\File Mind\data. Source checkouts use the repository’s data folder by default. Forgetting a folder removes its index entries and cached thumbnails. Originals stay on disk.


## Build and run from source

File Mind is a native Windows app (WinUI 3, .NET 9) that starts a local Python engine (FastAPI) for the AI work.

**You need:** Windows 10/11, the .NET 9 SDK, Python 3.12, and **ffmpeg** (`winget install Gyan.FFmpeg`) for videos, sounds and voice search.

```bash
git clone https://github.com/tanzim5/filemind.git
cd filemind
python -m venv .venv
.venv\Scripts\python.exe -m pip install -r requirements.txt
# NVIDIA card: replace the CPU PyTorch with the CUDA build
.venv\Scripts\python.exe -m pip install --force-reinstall --no-deps torch==2.11.0+cu128 torchvision==0.26.0+cu128 --index-url https://download.pytorch.org/whl/cu128
# Windows x64 with Rust stable (MSVC), C++ Build Tools and Git
pwsh -File packaging/tinyasr.ps1
cd native
dotnet build FileMind.WinUI -c Release -p:Platform=x64
```

Run `native\FileMind.WinUI\bin\x64\Release\net9.0-windows10.0.22621.0\win-x64\FileMind.exe`. Next to a source checkout it starts `filemind.py` from `.venv` by itself. The first run downloads the model once.

Tests: `.venv\Scripts\python.exe -m unittest discover -s tests` and `dotnet test native/FileMind.Core.Tests`.

<details>
<summary><b>Audio transcription and other details</b></summary>

**Audio transcription.** EmbeddingGemma 2 understands audio for search without turning speech into text. The optional **Transcribe audio** action uses a separate multilingual speech model for a copyable, timestamped transcript. It uses bundled TinyASR. Restart after changing the transcription language. Music and sound effects may have no usable transcript.

Set `FILEMIND_MODELS` to put the model elsewhere and `FILEMIND_DATA` for the index. You can also place model files in `models/embeddinggemma-2/` yourself.

**Speed.** An NVIDIA GPU is used automatically when it works (Settings → Engine shows what runs where). Preparing files (decoding, thumbnails, video frames) always uses the CPU; Settings → Library → Indexing speed trades speed for a quieter PC.

**Building the app.** See `packaging/build_windows.py`. GitHub Actions builds the Windows download for every `v*` tag, checks the archive's contents and smoke-tests the engine. You can also run the **Release builds** workflow manually; to publish from a manual run, give it an existing `v*` tag.
</details>

## Licence

File Mind is MIT licensed — see [LICENSE](LICENSE). © 2026 Tanzim.

The Windows download also carries other people's work under their own terms. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) lists every one of them, generated from the versions the build actually ships. The part worth knowing: **FFmpeg is the GPL build** (it includes libx264), so the download as a whole carries GPL obligations even though File Mind's own code is MIT, and the notices say where to get that FFmpeg's source. The EmbeddingGemma 2 weights are Google's, under the licence on their model card.

---

<p align="center">Made with care by <b>Tanzim</b> — questions, ideas, or something you found with it?<br>
<a href="https://x.com/tanzim31"><b>Say hi on X → @tanzim31</b></a></p>
