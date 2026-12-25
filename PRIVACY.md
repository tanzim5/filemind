# File Mind privacy policy

Last updated: 25 December 2026

**File Mind collects nothing.** No accounts, no sign-in, no analytics, no telemetry, no ads, no crash reports. Nothing about you or your files is sent anywhere, and nothing ever will be. There is no server to send it to: your index, your thumbnails and your settings are files on this PC, and searching happens here.

Finding and showing your files only reads them. They change when you do something to them, such as renaming or deleting, or if you turn on “Write tags into the files” in Settings (off by default): your tags are then stored inside your JPEG and PNG files, and anyone you give a file to can read them. File Mind never uploads your files, never copies them anywhere but this PC, and never sends their names, their contents or what you search for.

## The few times anything leaves this PC

**Downloading the models, once.** On first run File Mind downloads the model it searches with from Hugging Face (huggingface.co). Voice search and transcription download a Whisper model from there the first time you use them. The Windows build also downloads the PyTorch runtime from PyTorch's download server (download.pytorch.org); choosing the NVIDIA engine downloads the GPU version. These are plain file downloads, the same as saving a file from a website: nothing about you or your files goes with them.

**Checking for a new version.** Installed and portable copies ask GitHub every 12 hours whether there is a newer release. Turn it off in Settings > Updates. Microsoft Store copies are updated by the Store instead.

**Windows speech, only if you turn it on.** Voice search uses Whisper on this PC. If you switch to Windows speech in Settings, Windows' own speech service handles your voice and may send the audio to Microsoft, under Microsoft's privacy statement. That is the one feature that sends anything about you off this PC, and it is off unless you choose it.

Like any download, each of these tells that service your IP address, because that is how the internet works. None of them is told who you are or what is on your PC.

## What stays on this PC

Your folder paths, recent searches and settings are kept in File Mind's own folder so the app can remember them between runs. They never leave. Clear recent searches from the history menu in the search bar; Settings > Storage shows everything File Mind keeps and lets you remove it.

**Contact** Open an issue on GitHub: https://github.com/tanzim5/filemind/issues

Last updated: 25 December 2026
