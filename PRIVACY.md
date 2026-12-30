# File Mind privacy policy

Last updated: 30 December 2026

**File Mind collects nothing.** No accounts, no sign-in, no analytics, no telemetry, no ads, no crash reports. Nothing about you or your files is sent anywhere, and nothing ever will be. There is no server to send it to: your index, your thumbnails and your settings are files on this PC, and searching happens here.

Finding and showing your files only reads them. They change when you do something to them, such as renaming or deleting, or if you turn on “Write tags into the files” in Settings (off by default): your tags are then stored inside your JPEG and PNG files, and anyone you give a file to can read them. File Mind never uploads your files, never copies them anywhere but this PC, and never sends their names, their contents or what you search for.

## The few times anything leaves this PC

**Downloading the models, once.** On first run File Mind downloads the model it searches with from Hugging Face (huggingface.co). The Windows build also downloads the PyTorch runtime from PyTorch's download server (download.pytorch.org); choosing the NVIDIA engine downloads the GPU version. These are plain file downloads, the same as saving a file from a website: nothing about you or your files goes with them.

**Checking for a new version.** Installed and portable copies ask GitHub at startup and every six hours whether there is a newer release. Turn it off in Settings > Updates. Microsoft Store copies are updated by the Store instead.

**Windows speech, only if you turn it on.** TinyASR processes voice on this PC. TinyASR is bundled. If you approve a repair, File Mind downloads only missing or damaged model data from GitHub and verifies its checksum. No recordings are uploaded for repair. If you switch to Windows speech in Settings, Windows' own speech service handles your voice and may send the audio to Microsoft, under Microsoft's privacy statement. That is the one feature that sends anything about you off this PC, and it is off unless you choose it.

Like any download, each of these tells that service your IP address, because that is how the internet works. None of them is told who you are or what is on your PC.

## What stays on this PC

Clear recent searches from the history menu in the search bar. Drive catalogues keep their database, thumbnails, vectors, settings and logs on the selected drive. Existing local entries remain. Windows, clipboard data, exports and other apps can leave traces. Daily and manual database snapshots keep the latest three copies, including older metadata about removed files. Diagnostics export contains app and Windows build numbers, display scale and memory totals only.

**Contact** Open an issue on GitHub: https://github.com/tanzim5/filemind/issues

Last updated: 30 December 2026
