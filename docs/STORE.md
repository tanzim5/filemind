# File Mind for Windows · Store readiness

**Decision for v0.95.0 — hold submission.** File Mind is a Windows x64 desktop app. Microsoft accepts both MSIX and a direct MSI/EXE submission for PC. Choose one product route before reserving the listing. A WinGet manifest does not create a Store listing.

## Evidence from the Windows release

- The [versioned MSI](https://github.com/tanzim5/filemind/releases/download/v0.95.0/FileMind-x64.msi) and ZIP matched their GitHub digests. Windows reported the MSI as NotSigned. Both FileMind.exe files lack embedded signatures. Across the matching portable payload, 347 of 674 inspected EXE, DLL and PYD files lacked an embedded certificate. Presence alone does not establish trust.
- The WiX project embeds its payload and targets a per-user install. Silent installation, upgrades and removal still need clean-machine tests.
- The WinUI project currently targets unpackaged Windows x64. There is no Store MSIX to certify. Confirm the actual minimum Windows build with all bundled runtimes before advertising it.
- Four PNG files in docs (library, selection, setup and welcome-dark) measure 1386 × 893. They clear the [MSIX desktop screenshot minimum](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/screenshots-and-images). Review final screenshots for rights, legibility, private paths and accurate UI. Export separate logo assets for the selected route.

## Recommended route — Store MSIX

Use a separate package job so existing GitHub users retain the MSI and portable channels. Follow the [Store checklist](https://learn.microsoft.com/en-us/windows/apps/publish/store-readiness-checklist).

- [ ] Register the publisher, reserve the name and copy the assigned package identity, publisher and version into a Windows x64 manifest. Include the UI, local engine, runtime dependencies, assets and notices. Use a test certificate locally. Store distribution uses Microsoft signing.
- [ ] Document why the desktop process needs [runFullTrust](https://learn.microsoft.com/windows/apps/package-and-deploy/app-capability-declarations) for local folder access and starting the engine. Declare only required capabilities. Verify microphone consent, file picker access, clipboard, folder watching and loopback on a standard account.
- [ ] Keep writes out of the package directory. Test packaged data locations, runtime loading, startup opt-in, tray exit, uninstall and side-by-side installs. Explicitly disable external app updates for Store MSIX, including manual installation paths. Verify Store updates preserve user data.
- [ ] Prefer bundling the CPU runtime to reduce first-run dependency risk. Review downloaded executable modules and optional GPU support against [Store policy 10.2](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies). Keep model downloads separate from app updates.
- [ ] Run the Windows App Certification Kit on the final package, then test a private flight before general availability.

## Alternative — keep the MSI

[Microsoft's MSI requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements) apply to the installer and **every PE file**.

- [ ] Inventory the final payload, including native Python extensions and installer custom actions. Obtain trusted signed builds or sign where permitted, timestamp and verify trust. Sign the finished installer last. Fail CI on any untrusted PE. A SHA-256 checksum alone cannot satisfy this gate.
- [ ] On a clean offline VM test msiexec /i FileMind-x64.msi /qn /norestart with verbose logging. Confirm no installer UI, external downloads or automatic launch. Check exit codes and test silent upgrade and removal while the tray process is running.
- [ ] Publish a new signed version at a direct, permanent HTTPS URL. Verify anonymous download and redirects. Never replace submitted bytes or submit a moving latest URL. Supply each updated URL through Partner Center. Test the GitHub updater independently.

## Required review for either route

- [ ] Verify rights to distribute every binary, font, icon and model. Generate a versioned dependency inventory, notices and corresponding source where required. Review [PyMuPDF terms](https://pymupdf.readthedocs.io/en/latest/about.html), [FFmpeg build options](https://ffmpeg.org/legal.html), model terms and the app's own licence. A generic LGPL/GPL label does not identify the exact shipped build.
- [ ] Publish the reviewed [privacy policy](../PRIVACY.md) at a stable public URL and link it in the listing. Check [policy 10.5](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies) for disclosure, consent, cryptography, retention and deletion. Settings and SQLite are currently readable by the Windows user. Assess paths, OCR, transcripts, previews, logs and backups. Test complete erasure and explicitly explain any retained data. Provide a private contact for sensitive reports.
- [ ] Test first run on clean Windows 11 x64 and the minimum supported Windows version without developer tools, cached models or a GPU. Test CPU and NVIDIA, interrupted downloads, insufficient disk, no internet after setup, microphone denied, disconnected drives, external deletions, large libraries and MOV playback. Confirm failure messages offer recovery.
- [ ] Complete publisher verification, support details, market availability, pricing, age rating, category, system requirements, privacy declarations and certification notes. Verify every product claim against the exact submitted bits.

## Draft opening for the current download-based build

> Requires Windows x64 and internet for initial setup. File Mind downloads a search model (about 1.5 GB) and a CPU or NVIDIA runtime. NVIDIA setup requires a larger download and a compatible driver. Local voice recognition and transcription need an additional model on first use.
>
> Find photos, clips, documents and sounds by describing what you remember. Choose folders to index, narrow results by colour or source, and organise files into Spaces. Search runs on your PC after setup. Optional Windows speech may send audio to Microsoft.

Refresh sizes and dependencies before submission. Disclose dependencies at the beginning of the description under [policy 10.2.4](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies).

## Draft notes for certification

No File Mind account is required. Select CPU setup and allow the runtime and model downloads to complete. Add a folder containing a photo of a house and a short audio clip. Wait for indexing, search for “house”, open the photo, return to Library and verify folder filtering. Repeat offline after setup. Voice is optional. The engine runs on loopback. Closing the window can leave a tray process running, so use Quit to exit completely. Describe the final update channel, download hosts, disk requirements, optional NVIDIA driver and any capability requests in the submission.
