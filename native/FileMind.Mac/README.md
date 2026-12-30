# File Mind for Apple Silicon

Development preview for M-series Macs on macOS 15 or newer. The Mac disk image is built and tested separately from the Windows installers.

## Try the preview

1. Download [FileMind-AppleSilicon.dmg](https://github.com/tanzim5/filemind/releases/download/v0.99.0/FileMind-AppleSilicon.dmg) and open the disk image. Compare its SHA-256 with the checksum on the [release page](https://github.com/tanzim5/filemind/releases/tag/v0.99.0).
2. Drag File Mind to Applications. Preview builds are ad hoc signed and have no Apple notarization. Gatekeeper may prevent launch. Use a development build from a trusted checkout if needed.
3. On first launch, choose an appearance, download the [6-bit MLX model](https://huggingface.co/mlx-community/embeddinggemma-2-6bit), then pick a small folder with a mix of photos, short clips, documents and audio. File Mind works locally after model setup.
4. Search with descriptions. Click a thumbnail for Quick Look. Control-click to reveal an original in Finder or add it to a Space. Create Spaces under Discover.
5. Quit from the menu bar to stop the engine. Settings offers a CPU option for the next launch. Local files live under ~/Library/Application Support/File Mind. The Mac index is independent of the Windows index.

## Mac Studio checks

- Confirm the folder permission prompt and look for errors under Settings after indexing. Check image, video, audio and document searches offline.
- Verify a second launch reuses the model and saved library. Try a folder containing spaces and non-English characters.
- Test duplicate groups, Finder drag, Quick Look, appearance changes and the menu bar. Check idle CPU and memory in Activity Monitor after indexing settles.
- Keep the original files and private engine log on your Mac. Report macOS version, chip, memory and any error message without personal paths.

## Build from source

Use an arm64 Mac with Xcode, uv and npm. From the repository root run the Swift compiler command in .github/workflows/macos.yml, then run GITHUB_ENV=/dev/null bash packaging/macos/build.sh. The app includes a relocatable Python runtime, FFmpeg and FFprobe. Models are stored separately. The workflow tests a temporary library with generated media before uploading the DMG.

The preview does not include the Windows batch editor, updater, OCR, global keyboard launcher or microphone search. The shared engine now uses bundled TinyASR for English audio transcripts. This build is intended for internal testing.
