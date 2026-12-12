# File Mind privacy policy

Last updated: 12 December 2026

File Mind processes your files, previews, search index and searches on your PC. Whisper processes voice locally. Optional Windows speech has separate privacy implications described below.

Workspace history and the tray live in memory for the session. Pinned phrases and folder paths persist in local settings. Indexing preferences are saved in indexing.json. Excluding a folder skips future scans and retains existing index entries. Video previews are cached on disk and periodically trimmed. Transcript search reads previously generated local transcripts.

There are no accounts, no analytics, no telemetry and no ads. File Mind does not collect or send information about you or about how you use it.

## When File Mind uses the internet

- **AI models, once.** On first run File Mind downloads the AI model it searches with from Hugging Face (huggingface.co). The first time you use voice search with Whisper, or ask what is said in a video or sound, it downloads that model from Hugging Face too. The Windows build also downloads the PyTorch runtime from PyTorch's download server (download.pytorch.org); choosing the NVIDIA engine downloads the GPU version. These are file downloads: nothing about your files is sent.
- **Updates.** File Mind asks GitHub (api.github.com) for the latest release shortly after start-up and then every 12 hours, and downloads new versions from GitHub Releases. You can turn this off in Settings > Updates; "Check for updates" then only runs when you press it. If File Mind was installed with winget, updating runs winget.
- **Windows speech, only if you choose it.** Voice search uses Whisper, on this PC, unless you pick Windows speech in Settings. With Windows speech, Windows' own speech service handles your voice and may send the audio to Microsoft, under Microsoft's privacy statement.

Each download sends what any web request sends (such as your IP address) to that service, under its own privacy policy.

## Contact

Open an issue on GitHub: https://github.com/tanzim5/filemind/issues
