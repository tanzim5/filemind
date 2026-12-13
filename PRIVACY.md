# File Mind privacy policy

Last updated: 12 December 2026

File Mind processes your files, previews, search index and searches on your PC. Whisper processes voice locally. Optional Windows speech has separate privacy implications described below.

History keeps the most recent 20 Library searches and 20 opened file paths in local settings, along with folder visit counts. Use the clock in the Library search bar to clear those records. Pinned phrases and folders remain until unpinned. The drag tray lasts for the session. Indexing preferences are saved in indexing.json. Exclusions skip future scans and retain existing index entries. File Mind trims cached video previews periodically and searches transcripts locally.

There are no accounts, no analytics, no telemetry and no ads. File Mind does not collect or send information about you or about how you use it.

## When File Mind uses the internet

- **AI models, once.** On first run File Mind downloads the AI model it searches with from Hugging Face (huggingface.co). The first time you use voice search with Whisper, or ask what is said in a video or sound, it downloads that model from Hugging Face too. The Windows build also downloads the PyTorch runtime from PyTorch's download server (download.pytorch.org); choosing the NVIDIA engine downloads the GPU version. These are file downloads: nothing about your files is sent.
- **Updates.** Installed MSI and portable copies can check GitHub for new versions every 12 hours. Turn this off in Settings > Updates to check manually. WindowsApps copies use the Store. WinGet-managed portable copies can use the WinGet command.
- **Windows speech, only if you choose it.** Voice search uses Whisper, on this PC, unless you pick Windows speech in Settings. With Windows speech, Windows' own speech service handles your voice and may send the audio to Microsoft, under Microsoft's privacy statement.

Each download sends what any web request sends (such as your IP address) to that service, under its own privacy policy.

## Contact

Open an issue on GitHub: https://github.com/tanzim5/filemind/issues
